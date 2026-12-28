using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Storage;
using MeshCoreTracker.MeshCore;
using MeshCoreTracker.Models;
using MeshCoreTracker.Services;

namespace MeshCoreTracker;

public partial class MainPage : ContentPage
{
    private readonly MeshCoreTransport _transport = new();
    private readonly CsvSessionLogger _csv = new();
    private readonly Dictionary<string, MeshContact> _contacts = new(StringComparer.Ordinal);
    private readonly Dictionary<byte, MeshChannel> _channels = new();
    private readonly Dictionary<string, CheckBox> _pollChecks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CheckBox> _mapChecks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<TrackPoint>> _tracks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TelemetryPoint> _latest = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ImportedGpxOverlay> _importedGpx = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CheckBox> _importedGpxChecks = new(StringComparer.Ordinal);
    private const int MaxImportedGpxFiles = 3;
    private const int MaxLiveMapPoints = 12000;

    private readonly SemaphoreSlim _protocolCommandGate = new(1, 1);
    private readonly SemaphoreSlim _mapScriptGate = new(1, 1);
    private readonly HashSet<string> _mapInitializedLiveTracks = new(StringComparer.Ordinal);
    private int _trackGeneration;
    private readonly List<ChatMessage> _chatMessages = [];
    private readonly Dictionary<string, int> _unreadByConversation = new(StringComparer.Ordinal);
    private bool _refreshingChatPicker;
    private const int MaxChatHistoryMessages = 1000;
    private CancellationTokenSource? _messageCts;
    private Task? _messageDrainTask;
    private TaskCompletionSource<byte[]>? _messageSyncTcs;
    private TaskCompletionSource<byte[]>? _channelInfoTcs;
    private TaskCompletionSource<byte[]>? _channelSendTcs;
    private int _maxChannels = 8;
    private int _messageDrainRunning;
    private bool _chatSidebarCollapsed;
    private CancellationTokenSource? _pollCts;
    private Task? _pollTask;
    private CancellationTokenSource? _selfPositionCts;
    private Task? _selfPositionTask;
    private MeshContact? _currentPollContact;
    private TaskCompletionSource<SentResponse>? _sentTcs;
    private TaskCompletionSource<TelemetryResponse>? _telemetryTcs;
    private TaskCompletionSource<int>? _errorTcs;
    private TaskCompletionSource<SelfInfo>? _selfInfoTcs;
    private SelfInfo? _selfInfo;
    private DateTimeOffset? _selfPositionTimestamp;
    private bool _initialSelfInfoHandled;
    private bool _mapReady;
    private int _telemetryPacketCount;
    private bool _telemetryDiagnosticsExpanded;
    private int _shutdownStarted;
    private bool _sidebarCollapsed;
    private bool _logoCompact;
    private bool _sidebarScrollbarConfigured;
    private double _sidebarThumbDragStartScrollY;
#if WINDOWS
    private bool _sidebarNativePointerAttached;
    private bool _sidebarNativeThumbDragging;
    private double _sidebarNativeThumbStartPointerY;
    private double _sidebarNativeThumbStartScrollY;
#endif

    public MainPage()
    {
        InitializeComponent();
        _transport.FrameReceived += frame =>
        {
            if (Volatile.Read(ref _shutdownStarted) != 0)
                return;
            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (Volatile.Read(ref _shutdownStarted) == 0)
                    _ = HandleFrameAsync(frame);
            });
        };
        _transport.Error += message =>
        {
            if (Volatile.Read(ref _shutdownStarted) != 0)
                return;
            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (Volatile.Read(ref _shutdownStarted) != 0)
                    return;

                SetStatus($"Errore MeshCore: {message}");

                if (_transport.ActiveKind == MeshCoreConnectionKind.Ble)
                    BleStatusLabel.Text = "Errore BLE";
                else
                    UsbStatusLabel.Text = "Errore USB";

                UpdateConnectionUi();
                UpdateChatComposerState();
            });
        };

        _transport.Log += message => Debug.WriteLine(message);

        MapProviderPicker.SelectedIndex = 0;
        RefreshChatContactPicker();
        UpdateUnreadCounter();
        UpdateChatComposerState();
        _ = RefreshPortsAsync(false);
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await RefreshPortsAsync(false);
        UpdateConnectionUi();
    }

    private async void OnSidebarToggleClicked(object sender, EventArgs e)
    {
        try
        {
            _sidebarCollapsed = !_sidebarCollapsed;

            if (_sidebarCollapsed)
            {
                SidebarColumn.Width = new GridLength(54);
                SidebarScrollView.IsVisible = false;
                LogoBorder.IsVisible = false;
                SidebarToggleButton.Text = "▶";
                SidebarToggleButton.WidthRequest = 42;
                SidebarToggleButton.HeightRequest = 38;
                SidebarHeaderBorder.HeightRequest = 52;
            }
            else
            {
                SidebarColumn.Width = new GridLength(360);
                SidebarScrollView.IsVisible = true;
                LogoBorder.IsVisible = true;
                SidebarToggleButton.Text = "◀";
                SidebarToggleButton.WidthRequest = 38;
                UpdateStickyLogo(SidebarScrollView.ScrollY);
            }

            // Leaflet deve ricalcolare la dimensione dopo la variazione della sidebar.
            await Task.Delay(120);
            if (_mapReady)
            {
                try
                {
                    await EvaluateMapScriptAsync("map.invalidateSize();");
                }
                catch
                {
                    // La mappa potrebbe essere ancora in caricamento: non è un errore fatale.
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Sidebar toggle: {ex}");
            SetStatus($"Errore interfaccia sidebar: {ex.Message}");
        }
    }

    private async void OnChatSidebarToggleClicked(object sender, EventArgs e)
    {
        try
        {
            _chatSidebarCollapsed = !_chatSidebarCollapsed;

            if (_chatSidebarCollapsed)
            {
                ChatSidebarColumn.Width = new GridLength(48);
                ChatSidebarBody.IsVisible = false;
                ChatSidebarTitleLabel.IsVisible = false;
                ChatHeaderCountLabel.IsVisible = false;
                ChatSidebarToggleButton.Text = "◀";
                ChatSidebarToggleButton.HorizontalOptions = LayoutOptions.Center;
            }
            else
            {
                ChatSidebarColumn.Width = new GridLength(380);
                ChatSidebarBody.IsVisible = true;
                ChatSidebarTitleLabel.IsVisible = true;
                ChatHeaderCountLabel.IsVisible = true;
                ChatSidebarToggleButton.Text = "▶";
                MarkSelectedConversationRead();
                RenderChatMessages();
            }

            await Task.Delay(100);
            if (_mapReady)
            {
                try { await EvaluateMapScriptAsync("map.invalidateSize();"); }
                catch { }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Chat sidebar toggle: {ex}");
            SetStatus($"Errore barra messaggi: {ex.Message}");
        }
    }

    private void OnSidebarThumbLoaded(object sender, EventArgs e)
    {
#if WINDOWS
        // PanGestureRecognizer non è affidabile con il mouse desktop in questo scenario.
        // Su Windows usiamo direttamente gli eventi Pointer di WinUI.
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            await Task.Delay(30);
            TryAttachNativeSidebarThumbPointer();
        });
#endif
    }

#if WINDOWS
    private void TryAttachNativeSidebarThumbPointer()
    {
        if (_sidebarNativePointerAttached)
            return;

        if (SidebarScrollThumb.Handler?.PlatformView is not
            Microsoft.UI.Xaml.FrameworkElement nativeThumb)
            return;

        if (SidebarScrollRail.Handler?.PlatformView is not
            Microsoft.UI.Xaml.FrameworkElement nativeRail)
            return;

        nativeThumb.IsHitTestVisible = true;
        nativeRail.IsHitTestVisible = true;

        nativeThumb.PointerPressed += OnNativeSidebarThumbPointerPressed;
        nativeThumb.PointerMoved += OnNativeSidebarThumbPointerMoved;
        nativeThumb.PointerReleased += OnNativeSidebarThumbPointerReleased;
        nativeThumb.PointerCanceled += OnNativeSidebarThumbPointerCanceled;
        nativeThumb.PointerCaptureLost += OnNativeSidebarThumbPointerCaptureLost;

        _sidebarNativePointerAttached = true;
    }

    private void OnNativeSidebarThumbPointerPressed(
        object sender,
        Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        try
        {
            if (sender is not Microsoft.UI.Xaml.FrameworkElement nativeThumb)
                return;

            if (SidebarScrollRail.Handler?.PlatformView is not
                Microsoft.UI.Xaml.FrameworkElement nativeRail)
                return;

            var point = e.GetCurrentPoint(nativeRail);

            // Avvia il drag solo con il tasto sinistro.
            if (!point.Properties.IsLeftButtonPressed)
                return;

            _sidebarNativeThumbDragging = true;
            _sidebarNativeThumbStartPointerY = point.Position.Y;
            _sidebarNativeThumbStartScrollY = SidebarScrollView.ScrollY;

            nativeThumb.CapturePointer(e.Pointer);
            e.Handled = true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Sidebar native pointer pressed: {ex}");
        }
    }

    private async void OnNativeSidebarThumbPointerMoved(
        object sender,
        Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (!_sidebarNativeThumbDragging)
            return;

        try
        {
            if (SidebarScrollRail.Handler?.PlatformView is not
                Microsoft.UI.Xaml.FrameworkElement nativeRail)
                return;

            var point = e.GetCurrentPoint(nativeRail);

            // Se per qualunque motivo il pulsante non è più premuto, termina il drag.
            if (!point.Properties.IsLeftButtonPressed)
            {
                _sidebarNativeThumbDragging = false;
                return;
            }

            var viewportHeight = SidebarScrollView.Height;
            var contentHeight = SidebarScrollView.Content?.Height ?? 0;
            var railHeight = Math.Max(0, SidebarScrollRail.Height - 8);
            var thumbHeight = SidebarScrollThumb.Height > 0
                ? SidebarScrollThumb.Height
                : SidebarScrollThumb.HeightRequest;

            var maxScroll = Math.Max(0, contentHeight - viewportHeight);
            var maxThumbTravel = Math.Max(0, railHeight - thumbHeight);

            if (maxScroll <= 0 || maxThumbTravel <= 0)
                return;

            var deltaPointerY = point.Position.Y - _sidebarNativeThumbStartPointerY;
            var scrollPerThumbPixel = maxScroll / maxThumbTravel;

            var targetY = Math.Clamp(
                _sidebarNativeThumbStartScrollY + deltaPointerY * scrollPerThumbPixel,
                0,
                maxScroll);

            await SidebarScrollView.ScrollToAsync(0, targetY, false);

            e.Handled = true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Sidebar native pointer moved: {ex}");
        }
    }

    private void OnNativeSidebarThumbPointerReleased(
        object sender,
        Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        try
        {
            _sidebarNativeThumbDragging = false;

            if (sender is Microsoft.UI.Xaml.FrameworkElement nativeThumb)
                nativeThumb.ReleasePointerCapture(e.Pointer);

            UpdateCustomSidebarScrollbar();
            e.Handled = true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Sidebar native pointer released: {ex}");
        }
    }

    private void OnNativeSidebarThumbPointerCanceled(
        object sender,
        Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        _sidebarNativeThumbDragging = false;
        UpdateCustomSidebarScrollbar();
    }

    private void OnNativeSidebarThumbPointerCaptureLost(
        object sender,
        Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        _sidebarNativeThumbDragging = false;
        UpdateCustomSidebarScrollbar();
    }
#endif

    private async void OnSidebarThumbPanUpdated(object sender, PanUpdatedEventArgs e)
    {
#if WINDOWS
        // Windows usa gli eventi Pointer nativi sopra: evita doppia gestione.
        await Task.CompletedTask;
        return;
#else
        try
        {
            var viewportHeight = SidebarScrollView.Height;
            var contentHeight = SidebarScrollView.Content?.Height ?? 0;
            var railHeight = Math.Max(0, SidebarScrollRail.Height - 8);
            var thumbHeight = SidebarScrollThumb.Height > 0
                ? SidebarScrollThumb.Height
                : SidebarScrollThumb.HeightRequest;

            var maxScroll = Math.Max(0, contentHeight - viewportHeight);
            var maxThumbTravel = Math.Max(0, railHeight - thumbHeight);

            if (maxScroll <= 0 || maxThumbTravel <= 0)
                return;

            switch (e.StatusType)
            {
                case GestureStatus.Started:
                    _sidebarThumbDragStartScrollY = SidebarScrollView.ScrollY;
                    break;

                case GestureStatus.Running:
                    var scrollPerThumbPixel = maxScroll / maxThumbTravel;
                    var targetY = Math.Clamp(
                        _sidebarThumbDragStartScrollY + (e.TotalY * scrollPerThumbPixel),
                        0,
                        maxScroll);

                    await SidebarScrollView.ScrollToAsync(0, targetY, false);
                    break;

                case GestureStatus.Completed:
                case GestureStatus.Canceled:
                    UpdateCustomSidebarScrollbar();
                    break;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Sidebar thumb drag: {ex}");
        }
#endif
    }

    private void OnSidebarScrolled(object sender, ScrolledEventArgs e)
    {
        try
        {
            UpdateCustomSidebarScrollbar();

            if (!_sidebarCollapsed)
                UpdateStickyLogo(e.ScrollY);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Sidebar scroll: {ex}");
        }
    }

    private void UpdateStickyLogo(double scrollY)
    {
        // Il logo è esterno allo ScrollView; si compatta ma rimane sempre visibile.
        var compact = scrollY > 24;
        if (_logoCompact == compact)
            return;

        _logoCompact = compact;
        SidebarHeaderBorder.HeightRequest = compact ? 40 : 58;
        LogoImage.HeightRequest = compact ? 22 : 32;
        LogoImage.WidthRequest = compact ? 82 : 119;
        SidebarToggleButton.HeightRequest = compact ? 30 : 38;
        SidebarToggleButton.WidthRequest = compact ? 34 : 38;
        SidebarToggleButton.FontSize = compact ? 13 : 16;
    }

    private void OnUsbSectionTapped(object sender, TappedEventArgs e) =>
        ToggleSectionSafe(UsbSectionBody, UsbSectionArrow, "MESHCORE USB");

    private void OnBleSectionTapped(object sender, TappedEventArgs e) =>
        ToggleSectionSafe(BleSectionBody, BleSectionArrow, "MESHCORE BLE");

    private void OnContactsSectionTapped(object sender, TappedEventArgs e) =>
        ToggleSectionSafe(ContactsSectionBody, ContactsSectionArrow, "CONTATTI DA INTERROGARE");

    private void OnPollingSectionTapped(object sender, TappedEventArgs e) =>
        ToggleSectionSafe(PollingSectionBody, PollingSectionArrow, "POLLING / REGISTRAZIONE");

    private void OnTracksSectionTapped(object sender, TappedEventArgs e) =>
        ToggleSectionSafe(TracksSectionBody, TracksSectionArrow, "TRACCE VISIBILI");

    private void OnMapSectionTapped(object sender, TappedEventArgs e) =>
        ToggleSectionSafe(MapSectionBody, MapSectionArrow, "MAPPA");

    private async void OnTelemetryDiagnosticsToggleClicked(object sender, TappedEventArgs e)
    {
        _telemetryDiagnosticsExpanded = !_telemetryDiagnosticsExpanded;
        TelemetryDiagnosticsBody.IsVisible = _telemetryDiagnosticsExpanded;
        TelemetryDiagnosticsArrow.Text = _telemetryDiagnosticsExpanded ? "▼" : "▶";

        // Leaflet must recalculate its viewport after the map height changes.
        if (_mapReady)
        {
            try
            {
                await Task.Delay(80);
                await EvaluateMapScriptAsync("map.invalidateSize();");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Ridimensionamento mappa dopo diagnostica: {ex.Message}");
            }
        }
    }

    private void ToggleSectionSafe(VisualElement body, Label arrow, string title)
    {
        try
        {
            var makeVisible = !body.IsVisible;
            body.IsVisible = makeVisible;
            arrow.Text = makeVisible ? "▼" : "▶";

            MainThread.BeginInvokeOnMainThread(async () =>
            {
                await Task.Delay(60);
                UpdateCustomSidebarScrollbar();
            });
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Toggle section {title}: {ex}");
            SetStatus($"Errore apertura/chiusura {title}: {ex.Message}");
        }
    }

    private async void OnSidebarScrollLoaded(object sender, EventArgs e)
    {
        if (_sidebarScrollbarConfigured)
            return;

        try
        {
            await ConfigureSidebarScrollbarOnceAsync();
        }
        catch (Exception ex)
        {
            // La scrollbar MAUI resta comunque visibile grazie a VerticalScrollBarVisibility=Always.
            Debug.WriteLine($"Configurazione scrollbar: {ex}");
        }
    }

    private async Task ConfigureSidebarScrollbarOnceAsync()
    {
        if (_sidebarScrollbarConfigured)
            return;

        _sidebarScrollbarConfigured = true;

        // Il binario e il thumb sono normali controlli MAUI, quindi restano visibili
        // indipendentemente dai VisualState e dall'auto-hide della ScrollBar WinUI.
        SidebarScrollView.SizeChanged += (_, _) => UpdateCustomSidebarScrollbar();
        SidebarScrollRail.SizeChanged += (_, _) => UpdateCustomSidebarScrollbar();

        if (SidebarScrollView.Content is not null)
            SidebarScrollView.Content.SizeChanged += (_, _) => UpdateCustomSidebarScrollbar();

        await Task.Delay(50);
        UpdateCustomSidebarScrollbar();
#if WINDOWS
        TryAttachNativeSidebarThumbPointer();
#endif
    }

    private void UpdateCustomSidebarScrollbar()
    {
        try
        {
            var viewportHeight = SidebarScrollView.Height;
            var contentHeight = SidebarScrollView.Content?.Height ?? 0;
            var railHeight = Math.Max(0, SidebarScrollRail.Height - 8); // padding top/bottom

            if (viewportHeight <= 0 || railHeight <= 0)
                return;

            if (contentHeight <= 0)
            {
                SidebarScrollThumb.HeightRequest = Math.Max(42, Math.Min(80, railHeight));
                SidebarScrollThumb.TranslationY = 0;
                return;
            }

            if (contentHeight <= viewportHeight + 1)
            {
                SidebarScrollThumb.HeightRequest = railHeight;
                SidebarScrollThumb.TranslationY = 0;
                return;
            }

            var visibleRatio = Math.Clamp(viewportHeight / contentHeight, 0.0, 1.0);
            var thumbHeight = Math.Clamp(
                railHeight * visibleRatio,
                42.0,
                railHeight);

            var maxScroll = Math.Max(1.0, contentHeight - viewportHeight);
            var normalized = Math.Clamp(
                SidebarScrollView.ScrollY / maxScroll,
                0.0,
                1.0);

            var maxTravel = Math.Max(0.0, railHeight - thumbHeight);

            SidebarScrollThumb.HeightRequest = thumbHeight;
            SidebarScrollThumb.TranslationY = normalized * maxTravel;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Custom sidebar scrollbar: {ex}");
        }
    }

    private async Task RefreshPortsAsync(bool userRequested)
    {
        var previous = PortPicker.SelectedItem as string;
        RefreshPortsButton.IsEnabled = false;
        var originalText = RefreshPortsButton.Text;
        RefreshPortsButton.Text = "Ricerca…";

        try
        {
            if (userRequested)
                SetStatus("Aggiornamento porte seriali COM…");

            string[] ports = [];
            var attempts = userRequested ? 5 : 1;
            for (var attempt = 0; attempt < attempts; attempt++)
            {
                ports = SerialTransport.GetPortNames();
                if (attempt + 1 < attempts)
                    await Task.Delay(400);
            }

            // Forza il Picker a ricostruire la lista anche su Windows 10.
            PortPicker.ItemsSource = null;
            await Task.Yield();
            PortPicker.ItemsSource = ports;

            if (ports.Length == 0)
            {
                PortPicker.SelectedIndex = -1;
                SetStatus("Nessuna porta seriale rilevata.");
                return;
            }

            var index = previous is null ? -1 : Array.FindIndex(ports,
                p => string.Equals(p, previous, StringComparison.OrdinalIgnoreCase));
            PortPicker.SelectedIndex = index >= 0 ? index : 0;
            if (userRequested)
                SetStatus($"Porte seriali rilevate: {string.Join(", ", ports)}");
        }
        finally
        {
            RefreshPortsButton.Text = originalText;
            RefreshPortsButton.IsEnabled = true;
        }
    }

    private async void OnRefreshPortsClicked(object sender, EventArgs e) => await RefreshPortsAsync(true);

    private async void OnConnectClicked(object sender, EventArgs e)
    {
        if (PortPicker.SelectedItem is not string portName ||
            string.IsNullOrWhiteSpace(portName))
        {
            await DisplayAlert("MeshCore", "Selezionare una porta seriale.", "OK");
            return;
        }

        try
        {
            StopSelfPositionLoop();
            _initialSelfInfoHandled = false;
            _selfInfo = null;
            _selfPositionTimestamp = null;

            await _transport.ConnectUsbAsync(portName, 115200);

            StopMessageSync();
            _messageCts = new CancellationTokenSource();

            UsbStatusLabel.Text = $"Connesso: {portName}";
            BleStatusLabel.Text = "BLE non utilizzato";
            UpdateConnectionUi();

            SetStatus("USB connessa. Inizializzazione MeshCore…");
            UpdateChatComposerState();

            await _transport.SendAsync(MeshCoreProtocol.BuildAppStart());
        }
        catch (Exception ex)
        {
            SetStatus($"Connessione USB fallita: {ex.Message}");
            await DisplayAlert("Errore USB", ex.Message, "OK");
            UpdateConnectionUi();
        }
    }

    private async void OnScanBleClicked(object sender, EventArgs e)
    {
        if (_transport.IsConnected)
        {
            await DisplayAlert(
                "MeshCore BLE",
                "Disconnettere prima il collegamento MeshCore attivo.",
                "OK");
            return;
        }

        try
        {
            ScanBleButton.IsEnabled = false;
            ConnectBleButton.IsEnabled = false;
            BleStatusLabel.Text = "Scansione BLE in corso…";
            SetStatus(
                "Scansione MeshCore BLE: attendo dispositivi che pubblicizzano il servizio Companion…");

            var devices = await _transport.ScanBleAsync(
                TimeSpan.FromSeconds(6));

            BleDevicePicker.ItemsSource = devices.ToList();
            BleDevicePicker.SelectedIndex = devices.Count > 0 ? 0 : -1;

            if (devices.Count == 0)
            {
                BleStatusLabel.Text = "Nessun MeshCore BLE trovato";
                SetStatus("Nessun dispositivo MeshCore BLE rilevato.");
            }
            else
            {
                BleStatusLabel.Text = $"{devices.Count} dispositivo/i MeshCore BLE trovato/i";
                SetStatus(
                    $"MeshCore BLE rilevati: {string.Join(", ", devices.Select(d => d.Name))}");
            }
        }
        catch (Exception ex)
        {
            BleStatusLabel.Text = "Errore scansione BLE";
            SetStatus($"Scansione BLE fallita: {ex.Message}");
            await DisplayAlert("Errore BLE", ex.Message, "OK");
        }
        finally
        {
            UpdateConnectionUi();
        }
    }

    private void OnBleDeviceSelected(object sender, EventArgs e)
    {
        if (!_transport.IsConnected)
            UpdateConnectionUi();
    }

    private async void OnConnectBleClicked(object sender, EventArgs e)
    {
        if (BleDevicePicker.SelectedItem is not BleDeviceInfo device)
        {
            await DisplayAlert(
                "MeshCore BLE",
                "Eseguire la scansione e selezionare un dispositivo MeshCore BLE.",
                "OK");
            return;
        }

        try
        {
            StopSelfPositionLoop();
            _initialSelfInfoHandled = false;
            _selfInfo = null;
            _selfPositionTimestamp = null;

            BleStatusLabel.Text = $"Connessione a {device.Name}…";
            SetStatus($"Connessione BLE a {device.Name}…");

            await _transport.ConnectBleAsync(device);

            StopMessageSync();
            _messageCts = new CancellationTokenSource();

            BleStatusLabel.Text = $"Connesso: {device.Name}";
            UsbStatusLabel.Text = "USB non utilizzata";
            UpdateConnectionUi();

            SetStatus("BLE connesso. Inizializzazione MeshCore…");
            UpdateChatComposerState();

            // BLE usa direttamente il frame Companion, senza il framing USB <len>.
            await _transport.SendAsync(MeshCoreProtocol.BuildAppStart());
        }
        catch (Exception ex)
        {
            BleStatusLabel.Text = "BLE non connesso";
            SetStatus($"Connessione BLE fallita: {ex.Message}");
            await DisplayAlert("Errore BLE", ex.Message, "OK");
            UpdateConnectionUi();
        }
    }

    private async void OnDisconnectBleClicked(object sender, EventArgs e)
    {
        await DisconnectActiveTransportAsync("BLE");
    }

    private async void OnDisconnectClicked(object sender, EventArgs e)
    {
        await DisconnectActiveTransportAsync(
            _transport.ActiveKind == MeshCoreConnectionKind.Ble ? "BLE" : "USB");
    }

    private async Task DisconnectActiveTransportAsync(string label)
    {
        StopPolling();
        StopSelfPositionLoop();

        var messageTask = _messageDrainTask;
        StopMessageSync();
        await AwaitTaskQuietlyAsync(messageTask, TimeSpan.FromSeconds(4));

        try
        {
            SetStatus($"Disconnessione {label} in corso…");
            await _transport.DisconnectAsync();

            UsbStatusLabel.Text = "USB non connessa";
            BleStatusLabel.Text = "Bluetooth non connesso";
            UpdateConnectionUi();
            UpdateChatComposerState();

            SetStatus($"{label} disconnessa.");
        }
        catch (Exception ex)
        {
            SetStatus($"Disconnessione {label} fallita: {ex.Message}");
            await DisplayAlert("Errore disconnessione", ex.Message, "OK");
        }
    }

    private void UpdateConnectionUi()
    {
        var active = _transport.ActiveKind;
        var connected = _transport.IsConnected;
        var usbActive = active == MeshCoreConnectionKind.Usb;
        var bleActive = active == MeshCoreConnectionKind.Ble;

        PortPicker.IsEnabled = !connected;
        RefreshPortsButton.IsEnabled = !connected;
        ConnectButton.IsEnabled = !connected;
        DisconnectButton.IsEnabled = usbActive && connected;

        BleDevicePicker.IsEnabled = !connected;
        ScanBleButton.IsEnabled = !connected;
        ConnectBleButton.IsEnabled =
            !connected && BleDevicePicker.SelectedItem is BleDeviceInfo;
        DisconnectBleButton.IsEnabled = bleActive && connected;

        if (!connected)
        {
            if (UsbStatusLabel.Text?.StartsWith("Connesso:", StringComparison.OrdinalIgnoreCase) == true)
                UsbStatusLabel.Text = "USB non connessa";

            if (BleStatusLabel.Text?.StartsWith("Connesso:", StringComparison.OrdinalIgnoreCase) == true)
                BleStatusLabel.Text = "Bluetooth non connesso";
        }
    }

    private async Task HandleFrameAsync(byte[] frame)
    {
        if (frame.Length == 0)
            return;

        try
        {
            switch (frame[0])
            {
                case MeshCoreProtocol.RespSelfInfo:
                    var selfInfo = MeshCoreProtocol.DecodeSelfInfo(frame);
                    _selfInfo = selfInfo;
                    _selfPositionTimestamp = DateTimeOffset.Now;
                    await RenderUsbNodePositionAsync();
                    UpdateCoordinatesStatus();
                    _selfInfoTcs?.TrySetResult(selfInfo);

                    if (!_initialSelfInfoHandled)
                    {
                        _initialSelfInfoHandled = true;
                        await _transport.SendAsync(MeshCoreProtocol.BuildDeviceQuery());
                        var epoch = (uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                        await _transport.SendAsync(MeshCoreProtocol.BuildSetDeviceTime(epoch));
                        await _transport.SendAsync(MeshCoreProtocol.BuildGetContacts());
                        StartSelfPositionLoop();
                        SetStatus("MeshCore inizializzato. Lettura contatti…");
                    }
                    break;

                case MeshCoreProtocol.RespContactsStart:
                    _contacts.Clear();
                    _channels.Clear();
                    _pollChecks.Clear();
                    _mapChecks.Clear();
                    ContactsPanel.Children.Clear();
                    TracksPanel.Children.Clear();
                    break;

                case MeshCoreProtocol.RespContact:
                    AddContact(MeshCoreProtocol.DecodeContact(frame));
                    break;

                case MeshCoreProtocol.RespDeviceInfo:
                    try
                    {
                        var deviceInfo = MeshCoreProtocol.DecodeDeviceInfo(frame);
                        _maxChannels = Math.Clamp(deviceInfo.MaxChannels, 1, 8);
                    }
                    catch
                    {
                        _maxChannels = 8;
                    }
                    break;

                case MeshCoreProtocol.RespEndOfContacts:
                    SetStatus($"Contatti caricati: {_contacts.Count}. Lettura canali MeshCore…");
                    RefreshChatContactPicker();
                    await LoadChannelsAsync();
                    RefreshChatContactPicker();
                    SetStatus($"Rubrica: {_contacts.Count} contatti · {_channels.Count} canali");
                    StartMessageDrain();
                    break;

                case MeshCoreProtocol.RespContactMessage:
                case MeshCoreProtocol.RespContactMessageV3:
                    var contactMessage = MeshCoreProtocol.DecodeContactTextMessage(frame);
                    AddIncomingChatMessage(contactMessage);
                    _messageSyncTcs?.TrySetResult(frame);
                    break;

                case MeshCoreProtocol.RespChannelInfo:
                    _channelInfoTcs?.TrySetResult(frame);
                    break;

                case MeshCoreProtocol.RespChannelMessage:
                case MeshCoreProtocol.RespChannelMessageV3:
                    var channelMessage = MeshCoreProtocol.DecodeChannelTextMessage(frame);
                    AddIncomingChannelMessage(channelMessage);
                    _messageSyncTcs?.TrySetResult(frame);
                    break;

                case MeshCoreProtocol.RespNoMoreMessages:
                    _messageSyncTcs?.TrySetResult(frame);
                    break;

                case MeshCoreProtocol.PushMessagesWaiting:
                    StartMessageDrain();
                    break;

                case MeshCoreProtocol.RespSent:
                    _sentTcs?.TrySetResult(MeshCoreProtocol.DecodeSentResponse(frame));
                    _channelSendTcs?.TrySetResult(frame);
                    break;

                case MeshCoreProtocol.RespOk:
                    _channelSendTcs?.TrySetResult(frame);
                    break;

                case MeshCoreProtocol.RespError:
                    _errorTcs?.TrySetResult(frame.Length > 1 ? frame[1] : -1);
                    _messageSyncTcs?.TrySetResult(frame);
                    _channelInfoTcs?.TrySetResult(frame);
                    _channelSendTcs?.TrySetResult(frame);
                    break;

                case MeshCoreProtocol.PushTelemetryResponse:
                    var response = MeshCoreProtocol.DecodeTelemetryResponse(frame);
                    await ProcessTelemetryAsync(response);
                    if (_currentPollContact is not null && PrefixEquals(_currentPollContact.Prefix, response.PublicKeyPrefix))
                        _telemetryTcs?.TrySetResult(response);
                    break;
            }
        }
        catch (Exception ex)
        {
            SetStatus($"Errore frame 0x{frame[0]:X2}: {ex.Message}");
        }
    }

    private async Task LoadChannelsAsync()
    {
        _channels.Clear();

        if (!_transport.IsConnected)
            return;

        var token = _messageCts?.Token ?? CancellationToken.None;
        var count = Math.Clamp(_maxChannels, 1, 8);

        try
        {
            await _protocolCommandGate.WaitAsync(token);
            try
            {
                for (byte index = 0; index < count; index++)
                {
                    token.ThrowIfCancellationRequested();

                    _channelInfoTcs = NewTcs<byte[]>();
                    await _transport.SendAsync(MeshCoreProtocol.BuildGetChannelInfo(index), token);

                    var timeout = Task.Delay(TimeSpan.FromMilliseconds(1400), token);
                    var completed = await Task.WhenAny(_channelInfoTcs.Task, timeout);

                    if (completed != _channelInfoTcs.Task)
                    {
                        token.ThrowIfCancellationRequested();
                        continue;
                    }

                    var frame = await _channelInfoTcs.Task;
                    if (frame.Length == 0 || frame[0] != MeshCoreProtocol.RespChannelInfo)
                        continue;

                    var info = MeshCoreProtocol.DecodeChannelInfo(frame);

                    // Il canale pubblico 0 è sempre utilizzabile.
                    // Gli altri slot vengono mostrati solo se configurati.
                    if (info.ChannelIndex == 0 || info.IsConfigured)
                    {
                        _channels[info.ChannelIndex] = new MeshChannel(
                            info.ChannelIndex,
                            info.Name,
                            info.IsConfigured,
                            info.IsPublic);
                    }
                }
            }
            finally
            {
                _channelInfoTcs = null;
                _protocolCommandGate.Release();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Debug.WriteLine($"Caricamento canali: {ex}");
            SetStatus($"Canali MeshCore: {ex.Message}");
        }
    }

    private static string ConversationKeyForContact(string keyHex) =>
        $"contact:{keyHex}";

    private static string ConversationKeyForChannel(byte channelIndex) =>
        $"channel:{channelIndex}";

    private void RefreshChatContactPicker()
    {
        var previousConversationKey =
            (ChatContactPicker.SelectedItem as ChatContactOption)?.ConversationKey;

        var contactOptions = _contacts.Values
            .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .Select(c => new ChatContactOption(
                c.KeyHex,
                c.Name,
                GetUnreadCount(ConversationKeyForContact(c.KeyHex))))
            .ToList();

        var channelOptions = _channels.Values
            .OrderBy(c => c.Index)
            .Select(c => new ChatContactOption(
                null,
                c.DisplayName,
                GetUnreadCount(c.ConversationKey),
                c.Index))
            .ToList();

        var options = new List<ChatContactOption>
        {
            // Vista aggregata; non azzera i non letti.
            new(null, "Tutti i messaggi")
        };

        // Manteniamo prima i contatti, poi i canali riconoscibili dal prefisso "#".
        options.AddRange(contactOptions);
        options.AddRange(channelOptions);

        _refreshingChatPicker = true;
        try
        {
            ChatContactPicker.ItemsSource = options;

            var selectedIndex = -1;
            if (!string.IsNullOrWhiteSpace(previousConversationKey))
            {
                selectedIndex = options.FindIndex(o =>
                    string.Equals(
                        o.ConversationKey,
                        previousConversationKey,
                        StringComparison.Ordinal));
            }

            if (selectedIndex < 0)
                selectedIndex = options.Count > 1 ? 1 : 0;

            ChatContactPicker.SelectedIndex = options.Count > 0 ? selectedIndex : -1;
        }
        finally
        {
            _refreshingChatPicker = false;
        }

        if ((_contacts.Count > 0 || _channels.Count > 0) && _chatSidebarCollapsed)
        {
            _chatSidebarCollapsed = false;
            ChatSidebarColumn.Width = new GridLength(380);
            ChatSidebarBody.IsVisible = true;
            ChatSidebarTitleLabel.IsVisible = true;
            ChatHeaderCountLabel.IsVisible = true;
            ChatSidebarToggleButton.Text = "▶";
        }

        UpdateUnreadCounter();
        UpdateChatMessageLengthLabel();
        UpdateChatComposerState();
        RenderChatMessages();
    }

    private int GetUnreadCount(string contactKey) =>
        _unreadByConversation.TryGetValue(contactKey, out var count) ? count : 0;

    private int GetTotalUnreadCount() =>
        _unreadByConversation.Values.Sum();

    private void UpdateUnreadCounter()
    {
        var unread = GetTotalUnreadCount();

        ChatHeaderCountLabel.Text = unread.ToString(CultureInfo.InvariantCulture);
        ChatHeaderCountLabel.TextColor = unread > 0
            ? Color.FromArgb("#D32F2F")
            : Color.FromArgb("#4B5563");
    }

    private bool IsConversationCurrentlyRead(string conversationKey)
    {
        if (_chatSidebarCollapsed || !ChatSidebarBody.IsVisible)
            return false;

        if (ChatContactPicker.SelectedItem is not ChatContactOption option || option.IsAll)
            return false;

        return string.Equals(
            option.ConversationKey,
            conversationKey,
            StringComparison.Ordinal);
    }

    private void IncrementUnread(string contactKey)
    {
        _unreadByConversation[contactKey] = GetUnreadCount(contactKey) + 1;
        RefreshChatContactPicker();
    }

    private void MarkConversationRead(string? contactKey)
    {
        if (string.IsNullOrWhiteSpace(contactKey))
            return;

        if (GetUnreadCount(contactKey) <= 0)
            return;

        _unreadByConversation.Remove(contactKey);
        RefreshChatContactPicker();
    }

    private void MarkSelectedConversationRead()
    {
        if (ChatContactPicker.SelectedItem is ChatContactOption option && !option.IsAll)
            MarkConversationRead(option.ConversationKey);
    }

    private void OnChatContactChanged(object sender, EventArgs e)
    {
        if (_refreshingChatPicker)
            return;

        // Se l'operatore apre la conversazione di un contatto,
        // tutti i messaggi pendenti di quel contatto diventano letti.
        if (ChatContactPicker.SelectedItem is ChatContactOption option && !option.IsAll)
            MarkConversationRead(option.ConversationKey);

        UpdateChatMessageLengthLabel();
        RenderChatMessages();
        UpdateChatComposerState();
    }

    private void OnChatMessageTextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateChatMessageLengthLabel();
        UpdateChatComposerState();
    }

    private int GetSelectedMessageByteLimit()
    {
        if (ChatContactPicker.SelectedItem is ChatContactOption option && option.IsChannel)
        {
            // MeshCore riserva nel messaggio di canale spazio per advert_name + separatori.
            // Se SELF_INFO è disponibile, calcoliamo il limite reale.
            if (_selfInfo is not null)
            {
                var advertNameBytes = Encoding.UTF8.GetByteCount(_selfInfo.Name ?? string.Empty);
                return Math.Clamp(160 - advertNameBytes - 2, 1, 160);
            }

            // Fallback prudenziale finché SELF_INFO non è noto.
            return 133;
        }

        return 160;
    }

    private void UpdateChatMessageLengthLabel()
    {
        var bytes = Encoding.UTF8.GetByteCount(ChatMessageEditor?.Text ?? string.Empty);
        var limit = GetSelectedMessageByteLimit();

        ChatMessageLengthLabel.Text = $"{bytes} / {limit} byte";
        ChatMessageLengthLabel.TextColor = bytes > limit
            ? Color.FromArgb("#B91C1C")
            : Color.FromArgb("#6B7280");
    }

    private void UpdateChatComposerState()
    {
        if (ChatContactPicker is null || ChatMessageEditor is null || ChatSendButton is null)
            return;

        var option = ChatContactPicker.SelectedItem as ChatContactOption;
        var bytes = Encoding.UTF8.GetByteCount(ChatMessageEditor.Text ?? string.Empty);
        var limit = GetSelectedMessageByteLimit();

        var canSend = _transport.IsConnected &&
                      Volatile.Read(ref _shutdownStarted) == 0 &&
                      option is not null &&
                      !option.IsAll &&
                      bytes > 0 &&
                      bytes <= limit;

        ChatMessageEditor.IsEnabled =
            _transport.IsConnected && option is not null && !option.IsAll;
        ChatSendButton.IsEnabled = canSend;

        ChatConnectionLabel.Text = !_transport.IsConnected
            ? "Connettere MeshCore USB"
            : (_contacts.Count == 0 && _channels.Count == 0)
                ? "Attesa caricamento contatti e canali MeshCore..."
                : option is null || option.IsAll
                    ? "Vista di tutti i messaggi — selezionare un contatto o canale per rispondere"
                    : option.IsChannel
                        ? $"Canale selezionato: # {option.DisplayName} (CH {option.ChannelIndex})"
                        : $"Destinatario selezionato: {option.DisplayName}";
    }

    private void AddIncomingChatMessage(ContactTextMessage message)
    {
        var contact = FindContactByPrefix(message.PublicKeyPrefix);
        var contactKey = contact?.KeyHex ?? Convert.ToHexString(message.PublicKeyPrefix).ToLowerInvariant();
        var contactName = contact?.Name ?? $"[{Convert.ToHexString(message.PublicKeyPrefix)}]";

        DateTimeOffset timestamp;
        try
        {
            timestamp = message.SenderTimestamp > 0
                ? DateTimeOffset.FromUnixTimeSeconds(message.SenderTimestamp).ToLocalTime()
                : DateTimeOffset.Now;
        }
        catch
        {
            timestamp = DateTimeOffset.Now;
        }

        var conversationKey = ConversationKeyForContact(contactKey);
        var isAlreadyVisibleToOperator = IsConversationCurrentlyRead(conversationKey);

        AddChatMessage(new ChatMessage(
            conversationKey,
            contactName,
            false,
            timestamp,
            message.Text,
            message.Snr));

        if (!isAlreadyVisibleToOperator)
            IncrementUnread(conversationKey);
        else
            UpdateUnreadCounter();

        SetStatus(isAlreadyVisibleToOperator
            ? $"Messaggio ricevuto da {contactName}"
            : $"Nuovo messaggio non letto da {contactName}");
    }

    private void AddIncomingChannelMessage(ChannelTextMessage message)
    {
        if (!_channels.TryGetValue(message.ChannelIndex, out var channel))
        {
            // Se il firmware ci consegna un messaggio da un canale che non abbiamo
            // ancora letto con GET_CHANNEL, lo aggiungiamo comunque alla UI.
            channel = new MeshChannel(
                message.ChannelIndex,
                message.ChannelIndex == 0 ? "Public" : $"Canale {message.ChannelIndex}",
                true,
                message.ChannelIndex == 0);

            _channels[message.ChannelIndex] = channel;
            RefreshChatContactPicker();
        }

        DateTimeOffset timestamp;
        try
        {
            timestamp = message.SenderTimestamp > 0
                ? DateTimeOffset.FromUnixTimeSeconds(message.SenderTimestamp).ToLocalTime()
                : DateTimeOffset.Now;
        }
        catch
        {
            timestamp = DateTimeOffset.Now;
        }

        var conversationKey = channel.ConversationKey;
        var conversationName = $"# {channel.DisplayName}";
        var isAlreadyVisibleToOperator = IsConversationCurrentlyRead(conversationKey);

        AddChatMessage(new ChatMessage(
            conversationKey,
            conversationName,
            false,
            timestamp,
            message.Text,
            message.Snr));

        if (!isAlreadyVisibleToOperator)
            IncrementUnread(conversationKey);
        else
            UpdateUnreadCounter();

        SetStatus(isAlreadyVisibleToOperator
            ? $"Messaggio ricevuto da {conversationName}"
            : $"Nuovo messaggio non letto da {conversationName}");
    }

    private void AddChatMessage(ChatMessage message)
    {
        _chatMessages.Add(message);
        if (_chatMessages.Count > MaxChatHistoryMessages)
            _chatMessages.RemoveRange(0, _chatMessages.Count - MaxChatHistoryMessages);

        // Il contatore superiore NON rappresenta lo storico:
        // viene aggiornato esclusivamente dalla gestione dei messaggi non letti.
        RenderChatMessages();
    }

    private async void RenderChatMessages()
    {
        if (ChatMessagesPanel is null)
            return;

        var selected = ChatContactPicker.SelectedItem as ChatContactOption;
        IEnumerable<ChatMessage> query = _chatMessages;

        if (selected is not null && !selected.IsAll)
            query = query.Where(m => string.Equals(
                m.ContactKey,
                selected.ConversationKey,
                StringComparison.Ordinal));

        var visible = query.TakeLast(250).ToList();

        ChatMessagesPanel.Children.Clear();
        ChatEmptyLabel.IsVisible = visible.Count == 0;

        foreach (var message in visible)
        {
            var headerText = selected?.IsAll != false
                ? $"{(message.IsOutgoing ? "A" : "Da")} {message.ContactName} · {message.Timestamp:HH:mm:ss}"
                : $"{(message.IsOutgoing ? "Tu" : message.ContactName)} · {message.Timestamp:HH:mm:ss}";

            if (message.Snr.HasValue && !message.IsOutgoing)
                headerText += $" · SNR {message.Snr.Value:0.0} dB";

            var bubbleContent = new VerticalStackLayout { Spacing = 3 };
            bubbleContent.Children.Add(new Label
            {
                Text = headerText,
                FontSize = 10,
                TextColor = Color.FromArgb("#4B5563")
            });
            bubbleContent.Children.Add(new Label
            {
                Text = message.Text,
                FontSize = 13,
                TextColor = Color.FromArgb("#111827"),
                LineBreakMode = LineBreakMode.WordWrap
            });

            var bubble = new Border
            {
                Content = bubbleContent,
                Padding = new Thickness(9, 7),
                BackgroundColor = message.IsOutgoing
                    ? Color.FromArgb("#DDEEFF")
                    : Color.FromArgb("#EEF0F3"),
                Stroke = new SolidColorBrush(Color.FromArgb("#D2D8E0")),
                StrokeThickness = 1,
                MaximumWidthRequest = 315,
                HorizontalOptions = message.IsOutgoing
                    ? LayoutOptions.End
                    : LayoutOptions.Start
            };

            ChatMessagesPanel.Children.Add(bubble);
        }

        try
        {
            await Task.Delay(30);
            if (visible.Count > 0)
                await ChatMessagesScroll.ScrollToAsync(0, double.MaxValue, false);
        }
        catch { }
    }

    private async void OnSendMessageClicked(object sender, EventArgs e)
    {
        if (!_transport.IsConnected)
        {
            await DisplayAlert("Messaggi", "Connettere prima MeshCore USB.", "OK");
            return;
        }

        if (ChatContactPicker.SelectedItem is not ChatContactOption option || option.IsAll)
        {
            await DisplayAlert(
                "Messaggi",
                "Selezionare un contatto oppure un canale destinatario.",
                "OK");
            return;
        }

        var text = (ChatMessageEditor.Text ?? string.Empty).Trim();
        var byteCount = Encoding.UTF8.GetByteCount(text);
        var byteLimit = GetSelectedMessageByteLimit();

        if (byteCount == 0)
            return;

        if (byteCount > byteLimit)
        {
            await DisplayAlert(
                "Messaggi",
                $"Il messaggio supera il limite disponibile di {byteLimit} byte UTF-8.",
                "OK");
            return;
        }

        var token = _messageCts?.Token ?? CancellationToken.None;

        try
        {
            await _protocolCommandGate.WaitAsync(token);
            try
            {
                var timestamp = (uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds();

                if (option.IsChannel)
                {
                    var channelIndex = option.ChannelIndex!.Value;

                    if (!_channels.TryGetValue(channelIndex, out var channel))
                        throw new InvalidOperationException("Il canale selezionato non è più disponibile.");

                    _channelSendTcs = NewTcs<byte[]>();
                    _errorTcs = NewTcs<int>();

                    SetStatus($"Invio messaggio → # {channel.DisplayName}");
                    await _transport.SendAsync(
                        MeshCoreProtocol.BuildChannelTextMessage(
                            channelIndex,
                            text,
                            timestamp),
                        token);

                    var outcome = await WaitForChannelSendOrErrorAsync(
                        TimeSpan.FromSeconds(6),
                        token);

                    if (outcome.ErrorCode.HasValue)
                        throw new InvalidOperationException($"MeshCore ERR {outcome.ErrorCode.Value}");
                    if (!outcome.Success)
                        throw new TimeoutException("Nessuna conferma invio dal nodo USB.");

                    AddChatMessage(new ChatMessage(
                        channel.ConversationKey,
                        $"# {channel.DisplayName}",
                        true,
                        DateTimeOffset.Now,
                        text,
                        null));

                    SetStatus($"Messaggio inviato a # {channel.DisplayName}");
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(option.KeyHex) ||
                        !_contacts.TryGetValue(option.KeyHex, out var contact))
                    {
                        throw new InvalidOperationException(
                            "Il contatto selezionato non è più disponibile.");
                    }

                    _sentTcs = NewTcs<SentResponse>();
                    _errorTcs = NewTcs<int>();

                    SetStatus($"Invio messaggio → {contact.Name}");
                    await _transport.SendAsync(
                        MeshCoreProtocol.BuildDirectTextMessage(
                            contact.Prefix,
                            text,
                            timestamp),
                        token);

                    var outcome = await WaitForSentOrErrorAsync(
                        TimeSpan.FromSeconds(6),
                        token);

                    if (outcome.ErrorCode.HasValue)
                        throw new InvalidOperationException($"MeshCore ERR {outcome.ErrorCode.Value}");
                    if (outcome.Sent is null)
                        throw new TimeoutException(
                            "Nessuna conferma RESP_CODE_SENT dal nodo USB.");

                    AddChatMessage(new ChatMessage(
                        ConversationKeyForContact(contact.KeyHex),
                        contact.Name,
                        true,
                        DateTimeOffset.Now,
                        text,
                        null));

                    SetStatus($"Messaggio inviato a {contact.Name}");
                }

                ChatMessageEditor.Text = string.Empty;
            }
            finally
            {
                _sentTcs = null;
                _channelSendTcs = null;
                _errorTcs = null;
                _protocolCommandGate.Release();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            SetStatus($"Invio messaggio fallito: {ex.Message}");
            await DisplayAlert("Messaggio non inviato", ex.Message, "OK");
        }
        finally
        {
            UpdateChatMessageLengthLabel();
            UpdateChatComposerState();
        }
    }

    private async Task<(bool Success, int? ErrorCode)> WaitForChannelSendOrErrorAsync(
        TimeSpan timeout,
        CancellationToken ct)
    {
        var timeoutTask = Task.Delay(timeout, ct);
        var completed = await Task.WhenAny(
            _channelSendTcs!.Task,
            _errorTcs!.Task,
            timeoutTask);

        if (completed == _channelSendTcs.Task)
        {
            var frame = await _channelSendTcs.Task;
            return (frame.Length > 0 &&
                    (frame[0] == MeshCoreProtocol.RespSent ||
                     frame[0] == MeshCoreProtocol.RespOk),
                    null);
        }

        if (completed == _errorTcs.Task)
            return (false, await _errorTcs.Task);

        ct.ThrowIfCancellationRequested();
        return (false, null);
    }

    private void StartMessageDrain()
    {
        if (!_transport.IsConnected ||
            Volatile.Read(ref _shutdownStarted) != 0 ||
            _messageCts is null ||
            _messageCts.IsCancellationRequested)
            return;

        if (_messageDrainTask is { IsCompleted: false })
            return;

        _messageDrainTask = DrainMessageQueueAsync(_messageCts.Token);
    }

    private async Task DrainMessageQueueAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _messageDrainRunning, 1) != 0)
            return;

        try
        {
            await _protocolCommandGate.WaitAsync(cancellationToken);
            try
            {
                // Limite prudenziale per evitare un loop infinito in caso di firmware anomalo.
                for (var i = 0; i < 100; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    _messageSyncTcs = NewTcs<byte[]>();

                    await _transport.SendAsync(MeshCoreProtocol.BuildSyncNextMessage(), cancellationToken);

                    var timeoutTask = Task.Delay(TimeSpan.FromMilliseconds(1800), cancellationToken);
                    var completed = await Task.WhenAny(_messageSyncTcs.Task, timeoutTask);
                    if (completed != _messageSyncTcs.Task)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        break; // firmware che non risponde quando la coda è vuota
                    }

                    var frame = await _messageSyncTcs.Task;
                    if (frame.Length == 0 ||
                        frame[0] == MeshCoreProtocol.RespNoMoreMessages ||
                        frame[0] == MeshCoreProtocol.RespError)
                        break;

                    // Contact/channel message: HandleFrameAsync lo ha già processato.
                }
            }
            finally
            {
                _messageSyncTcs = null;
                _protocolCommandGate.Release();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Debug.WriteLine($"Message queue sync: {ex}");
        }
        finally
        {
            Interlocked.Exchange(ref _messageDrainRunning, 0);
        }
    }

    private void StopMessageSync()
    {
        var cts = _messageCts;
        var task = _messageDrainTask;

        try { cts?.Cancel(); } catch { }
        try { _messageSyncTcs?.TrySetCanceled(); } catch { }
        try { _channelInfoTcs?.TrySetCanceled(); } catch { }
        try { _channelSendTcs?.TrySetCanceled(); } catch { }

        _messageCts = null;
        _messageDrainTask = null;
        _messageSyncTcs = null;
        _channelInfoTcs = null;
        _channelSendTcs = null;

        if (cts is null)
            return;

        if (task is null || task.IsCompleted)
        {
            try { cts.Dispose(); } catch { }
        }
        else
        {
            _ = task.ContinueWith(_ =>
            {
                try { cts.Dispose(); } catch { }
            }, TaskScheduler.Default);
        }
    }

    private void AddContact(MeshContact contact)
    {
        _contacts[contact.KeyHex] = contact;

        var pollCheck = new CheckBox { IsChecked = false };
        var pollLabel = new Label { Text = contact.Name, VerticalOptions = LayoutOptions.Center, TextColor = Color.FromArgb("#111827") };
        var pollRow = new HorizontalStackLayout { Spacing = 6 };
        pollRow.Children.Add(pollCheck);
        pollRow.Children.Add(pollLabel);
        ContactsPanel.Children.Add(pollRow);
        _pollChecks[contact.KeyHex] = pollCheck;

        var mapCheck = new CheckBox { IsChecked = true };
        var mapLabel = new Label { Text = contact.Name, VerticalOptions = LayoutOptions.Center, TextColor = Color.FromArgb("#111827") };
        var mapRow = new HorizontalStackLayout { Spacing = 6 };
        mapRow.Children.Add(mapCheck);
        mapRow.Children.Add(mapLabel);
        TracksPanel.Children.Add(mapRow);
        _mapChecks[contact.KeyHex] = mapCheck;

        mapCheck.CheckedChanged += async (_, e) =>
        {
            await SetMapTrackVisibilityAsync(contact.Name, e.Value);
        };
    }

    private async void OnStartClicked(object sender, EventArgs e)
    {
        if (!_transport.IsConnected)
        {
            await DisplayAlert("Polling", "Connettere prima il dispositivo MeshCore USB.", "OK");
            return;
        }

        if (GetSelectedContacts().Count == 0)
        {
            await DisplayAlert("Polling", "Selezionare almeno un contatto.", "OK");
            return;
        }

        var intPing = GetIntPingSeconds();
        IntPingEntry.Text = intPing.ToString(CultureInfo.InvariantCulture);
        _csv.NewSession();
        _pollCts = new CancellationTokenSource();
        StartButton.IsEnabled = false;
        StopButton.IsEnabled = true;
        IntPingEntry.IsEnabled = false;
        _pollTask = PollingLoopAsync(_pollCts.Token);
    }

    private void OnStopClicked(object sender, EventArgs e) => StopPolling();

    private void StopPolling()
    {
        var cts = _pollCts;
        var task = _pollTask;

        try { cts?.Cancel(); } catch { }
        _pollCts = null;
        _pollTask = null;

        _currentPollContact = null;
        _sentTcs?.TrySetCanceled();
        _telemetryTcs?.TrySetCanceled();
        _errorTcs?.TrySetCanceled();

        // Non fare Dispose del CTS prima che il task abbia osservato la cancellazione.
        if (cts is not null)
        {
            if (task is null || task.IsCompleted)
            {
                try { cts.Dispose(); } catch { }
            }
            else
            {
                _ = task.ContinueWith(_ =>
                {
                    try { cts.Dispose(); } catch { }
                }, TaskScheduler.Default);
            }
        }

        StartButton.IsEnabled = true;
        StopButton.IsEnabled = false;
        IntPingEntry.IsEnabled = true;
    }

    private async Task PollingLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var cycleStart = Stopwatch.GetTimestamp();
                var selected = await MainThread.InvokeOnMainThreadAsync(GetSelectedContacts);
                if (selected.Count == 0)
                {
                    await MainThread.InvokeOnMainThreadAsync(StopPolling);
                    return;
                }

                var intPingSeconds = await MainThread.InvokeOnMainThreadAsync(GetIntPingSeconds);
                await SetStatusAsync($"Nuovo ciclo: {selected.Count} contatti — IntPing {intPingSeconds} s");

                foreach (var contact in selected)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await PollContactAsync(contact, cancellationToken);
                    await Task.Delay(300, cancellationToken);
                }

                _currentPollContact = null;
                var elapsed = Stopwatch.GetElapsedTime(cycleStart);
                var target = TimeSpan.FromSeconds(intPingSeconds);
                var delay = target - elapsed;
                if (delay < TimeSpan.FromMilliseconds(250))
                    delay = TimeSpan.FromMilliseconds(250);

                await SetStatusAsync($"Ciclo completato. Prossimo ciclo tra {delay.TotalSeconds:0.0} s");
                await Task.Delay(delay, cancellationToken);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            await SetStatusAsync($"Polling interrotto: {ex.Message}");
            await MainThread.InvokeOnMainThreadAsync(StopPolling);
        }
    }

    private async Task PollContactAsync(MeshContact contact, CancellationToken cancellationToken)
    {
        await _protocolCommandGate.WaitAsync(cancellationToken);
        try
        {
            _currentPollContact = contact;
    
            for (var attempt = 0; attempt < 2; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                _sentTcs = NewTcs<SentResponse>();
                _telemetryTcs = NewTcs<TelemetryResponse>();
                _errorTcs = NewTcs<int>();
    
                await SetStatusAsync($"Richiesta posizione → {contact.Name}{(attempt == 0 ? "" : " — retry 1")}");
                await _transport.SendAsync(MeshCoreProtocol.BuildTelemetryRequest(contact.PublicKey), cancellationToken);
    
                var sentOutcome = await WaitForSentOrErrorAsync(TimeSpan.FromMilliseconds(2500), cancellationToken);
                if (sentOutcome.ErrorCode.HasValue)
                {
                    if (attempt == 0)
                    {
                        await SetStatusAsync($"{contact.Name}: MeshCore ERR {sentOutcome.ErrorCode}; nuovo tentativo…");
                        await Task.Delay(1000, cancellationToken);
                        continue;
                    }
    
                    await SetStatusAsync($"{contact.Name}: MeshCore ERR {sentOutcome.ErrorCode} dopo retry; passo al successivo");
                    return;
                }
    
                if (sentOutcome.Sent is null)
                {
                    if (attempt == 0)
                    {
                        await SetStatusAsync($"{contact.Name}: timeout RESP_CODE_SENT; nuovo tentativo…");
                        await Task.Delay(750, cancellationToken);
                        continue;
                    }
    
                    await SetStatusAsync($"{contact.Name}: nessuna risposta dopo 2 tentativi; passo al successivo");
                    return;
                }
    
                var waitMs = Math.Clamp((long)sentOutcome.Sent.SuggestedTimeoutMs + 1500L, 2500L, 60000L);
                await SetStatusAsync($"{contact.Name}: richiesta inviata, attesa max {waitMs / 1000.0:0.0} s");
    
                var telemOutcome = await WaitForTelemetryOrErrorAsync(TimeSpan.FromMilliseconds(waitMs), cancellationToken);
                if (telemOutcome.Telemetry is not null)
                {
                    if (telemOutcome.Telemetry.Decoded.HasGps)
                        await SetStatusAsync($"{contact.Name}: {telemOutcome.Telemetry.Decoded.Latitude:0.00000}, {telemOutcome.Telemetry.Decoded.Longitude:0.00000}");
                    else
                        await SetStatusAsync($"{contact.Name}: telemetria ricevuta senza GPS");
                    return;
                }
    
                if (attempt == 0)
                {
                    await SetStatusAsync(telemOutcome.ErrorCode.HasValue
                        ? $"{contact.Name}: MeshCore ERR {telemOutcome.ErrorCode}; nuovo tentativo…"
                        : $"{contact.Name}: timeout telemetria; nuovo tentativo…");
                    await Task.Delay(750, cancellationToken);
                    continue;
                }
    
                await SetStatusAsync($"{contact.Name}: nessuna telemetria dopo 2 tentativi; passo al successivo");
                return;
            }
        }
        finally
        {
            if (ReferenceEquals(_currentPollContact, contact))
                _currentPollContact = null;
            _protocolCommandGate.Release();
        }
    }

    private async Task<(SentResponse? Sent, int? ErrorCode)> WaitForSentOrErrorAsync(TimeSpan timeout, CancellationToken ct)
    {
        var timeoutTask = Task.Delay(timeout, ct);
        var completed = await Task.WhenAny(_sentTcs!.Task, _errorTcs!.Task, timeoutTask);
        if (completed == _sentTcs.Task)
            return (await _sentTcs.Task, null);
        if (completed == _errorTcs.Task)
            return (null, await _errorTcs.Task);
        ct.ThrowIfCancellationRequested();
        return (null, null);
    }

    private async Task<(TelemetryResponse? Telemetry, int? ErrorCode)> WaitForTelemetryOrErrorAsync(TimeSpan timeout, CancellationToken ct)
    {
        var timeoutTask = Task.Delay(timeout, ct);
        var completed = await Task.WhenAny(_telemetryTcs!.Task, _errorTcs!.Task, timeoutTask);
        if (completed == _telemetryTcs.Task)
            return (await _telemetryTcs.Task, null);
        if (completed == _errorTcs.Task)
            return (null, await _errorTcs.Task);
        ct.ThrowIfCancellationRequested();
        return (null, null);
    }

    private async Task ProcessTelemetryAsync(TelemetryResponse response)
    {
        var contact = FindContactByPrefix(response.PublicKeyPrefix);
        UpdateTelemetryDiagnostics(response, contact);

        if (contact is null)
        {
            SetStatus($"0x8B da contatto sconosciuto: {Convert.ToHexString(response.PublicKeyPrefix)}");
            return;
        }

        var gps = response.Decoded;
        if (!gps.HasGps)
        {
            SetStatus($"{contact.Name}: telemetria ricevuta senza GPS; controlla la diagnostica 0x8B.");
            return;
        }

        var now = DateTimeOffset.Now;
        var point = new TelemetryPoint(
            now,
            contact.Name,
            gps.Latitude!.Value,
            gps.Longitude!.Value,
            gps.AltitudeM,
            gps,
            Convert.ToHexString(response.LppPayload).ToLowerInvariant());

        var trackGeneration = Volatile.Read(ref _trackGeneration);

        if (!_tracks.TryGetValue(contact.Name, out var track))
        {
            track = [];
            _tracks[contact.Name] = track;
        }
        var liveTrackPoint = new TrackPoint(point.Latitude, point.Longitude, point.AltitudeM, now);
        track.Add(liveTrackPoint);
        _latest[contact.Name] = point;

        // Data logging must never depend on WebView rendering success.
        var path = await _csv.AppendAsync(point);
        UpdateCoordinatesStatus();
        try
        {
            await AppendLiveMapPointAsync(contact, liveTrackPoint, trackGeneration);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Aggiornamento mappa {contact.Name}: {ex}");
            _mapInitializedLiveTracks.Remove(contact.Name);
        }

        SetStatus($"{contact.Name}: {point.Latitude:0.00000}, {point.Longitude:0.00000} — CSV {Path.GetFileName(path)}");
    }


    private void UpdateTelemetryDiagnostics(TelemetryResponse response, MeshContact? contact)
    {
        _telemetryPacketCount++;
        var decoded = response.Decoded;
        var receivedAt = DateTimeOffset.Now;
        var contactName = contact?.Name ?? $"sconosciuto ({Convert.ToHexString(response.PublicKeyPrefix)})";

        TelemetryDiagnosticsCountLabel.Text = $"Pacchetti: {_telemetryPacketCount}";
        TelemetryDiagnosticsSummaryLabel.Text =
            $"{receivedAt:dd/MM/yyyy HH:mm:ss.fff} | 0x8B | {contactName} | frame {response.RawFrame.Length} byte | LPP {response.LppPayload.Length} byte";

        TelemetryDiagnosticsFrameHexLabel.Text = FormatHexForDiagnostics(response.RawFrame);
        TelemetryDiagnosticsLppHexLabel.Text = response.LppPayload.Length == 0
            ? "Payload LPP vuoto"
            : FormatHexForDiagnostics(response.LppPayload);

        TelemetryDiagnosticsStandardGpsLabel.Text = decoded.HasStandardGps
            ? $"Latitudine: {FormatCoordinate(decoded.StandardLatitude)}   |   Longitudine: {FormatCoordinate(decoded.StandardLongitude)}"
              + (decoded.AltitudeM.HasValue ? $"   |   Altitudine: {decoded.AltitudeM.Value:0.00} m" : "")
            : "Campo GPS standard 0x88 assente nel pacchetto.";

        var latChannel = DescribeGps5Channel(250, decoded.HasGpsLatitudeCorrectionChannel,
            decoded.GpsLatitudeCorrectionRaw, decoded.GpsLatitudeCorrectionUnits, decoded.IsGpsLatitudeCorrectionValid);
        var lonChannel = DescribeGps5Channel(251, decoded.HasGpsLongitudeCorrectionChannel,
            decoded.GpsLongitudeCorrectionRaw, decoded.GpsLongitudeCorrectionUnits, decoded.IsGpsLongitudeCorrectionValid);
        var gps5State = decoded.HasGpsHighPrecision
            ? "ESTENSIONE GPS5 APPLICATA"
            : "GPS5 NON APPLICATO: servono entrambi i canali validi e il GPS standard";
        TelemetryDiagnosticsGps5Label.Text = $"{latChannel}{Environment.NewLine}{lonChannel}{Environment.NewLine}{gps5State}";

        TelemetryDiagnosticsFinalGpsLabel.Text = decoded.HasGps
            ? $"{FormatCoordinate(decoded.Latitude)} , {FormatCoordinate(decoded.Longitude)}"
              + (decoded.HasGpsHighPrecision ? "   (GPS5)" : "   (GPS standard / 4 decimali)")
            : "Coordinate finali non disponibili: il pacchetto non contiene una posizione GPS valida.";

        var fieldLines = decoded.DecodedFields.Count > 0
            ? string.Join(Environment.NewLine, decoded.DecodedFields)
            : "Nessun campo CayenneLPP riconosciuto.";
        if (decoded.Unknown.Count > 0)
            fieldLines += Environment.NewLine + "NON RICONOSCIUTI: " + string.Join(" | ", decoded.Unknown);
        TelemetryDiagnosticsFieldsLabel.Text = fieldLines;

        TelemetryDiagnosticsWarningsLabel.Text = decoded.DecodeWarnings.Count > 0
            ? "AVVISI DECODER: " + string.Join(" | ", decoded.DecodeWarnings)
            : "";
    }

    private static string DescribeGps5Channel(byte channel, bool present, short? raw, double? units, bool valid)
    {
        if (!present)
            return $"CH {channel}: ASSENTE";
        if (!raw.HasValue || !units.HasValue)
            return $"CH {channel}: presente, valore non disponibile";
        return valid
            ? $"CH {channel}: presente | analog={units.Value:0.##} unità 1e-5° | signed16={raw.Value} (0x{unchecked((ushort)raw.Value):X4})"
            : $"CH {channel}: presente ma NON VALIDO | analog={units.Value:0.##} | signed16={raw.Value}";
    }

    private static string FormatCoordinate(double? value) =>
        value?.ToString("0.00000", CultureInfo.CurrentCulture) ?? "—";

    private static string FormatHexForDiagnostics(byte[] bytes, int bytesPerLine = 24)
    {
        if (bytes.Length == 0)
            return "—";

        var lines = new List<string>();
        for (var offset = 0; offset < bytes.Length; offset += bytesPerLine)
        {
            var count = Math.Min(bytesPerLine, bytes.Length - offset);
            lines.Add(BitConverter.ToString(bytes, offset, count).Replace('-', ' '));
        }
        return string.Join(Environment.NewLine, lines);
    }

    private MeshContact? FindContactByPrefix(byte[] prefix) =>
        _contacts.Values.FirstOrDefault(c => PrefixEquals(c.Prefix, prefix));

    private static bool PrefixEquals(byte[] a, byte[] b) => a.AsSpan().SequenceEqual(b);

    private List<MeshContact> GetSelectedContacts() =>
        _contacts.Values
            .Where(c => _pollChecks.TryGetValue(c.KeyHex, out var box) && box.IsChecked)
            .ToList();

    private int GetIntPingSeconds()
    {
        if (!int.TryParse(IntPingEntry.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds))
            seconds = 15;
        return Math.Clamp(seconds, 5, 3600);
    }

    private async Task RenderTrackAsync(MeshContact contact, int? expectedGeneration = null)
    {
        if (!_mapReady || !_tracks.TryGetValue(contact.Name, out var points) || points.Count == 0)
            return;

        var visible = _mapChecks.TryGetValue(contact.KeyHex, out var check) && check.IsChecked;
        var mapPoints = DownsampleLiveTrackForMap(points);
        var dto = mapPoints.Select(p => new
        {
            lat = p.Lat,
            lon = p.Lon,
            alt = p.Alt,
            time = p.Timestamp.ToString("HH:mm:ss"),
            timestamp = p.Timestamp.ToString("O")
        });

        var nameJson = JsonSerializer.Serialize(contact.Name);
        var pointsJson = JsonSerializer.Serialize(dto);
        var visibleJson = visible ? "true" : "false";
        var generation = expectedGeneration ?? Volatile.Read(ref _trackGeneration);

        var rendered = await EvaluateTrackMapScriptAsync(
            $"upsertTrack({nameJson},{pointsJson},{visibleJson});",
            generation);

        if (rendered)
            _mapInitializedLiveTracks.Add(contact.Name);
    }

    private async Task SetMapTrackVisibilityAsync(string name, bool visible)
    {
        if (!_mapReady)
            return;
        await EvaluateMapScriptAsync($"setTrackVisible({JsonSerializer.Serialize(name)},{(visible ? "true" : "false")});");
    }

    private async Task<string?> EvaluateMapScriptAsync(string script, CancellationToken cancellationToken = default)
    {
        await _mapScriptGate.WaitAsync(cancellationToken);
        try
        {
            return await MapWebView.EvaluateJavaScriptAsync(script);
        }
        finally
        {
            _mapScriptGate.Release();
        }
    }

    private async Task<bool> EvaluateTrackMapScriptAsync(
        string script,
        int expectedGeneration,
        CancellationToken cancellationToken = default)
    {
        await _mapScriptGate.WaitAsync(cancellationToken);
        try
        {
            // Se l'operatore ha premuto "Azzera tracce" mentre un aggiornamento
            // era in attesa del WebView, il vecchio aggiornamento viene scartato.
            if (expectedGeneration != Volatile.Read(ref _trackGeneration))
                return false;

            await MapWebView.EvaluateJavaScriptAsync(script);
            return true;
        }
        finally
        {
            _mapScriptGate.Release();
        }
    }

    private static List<TrackPoint> DownsampleLiveTrackForMap(IReadOnlyList<TrackPoint> points)
    {
        if (points.Count <= MaxLiveMapPoints)
            return points.ToList();

        var sampled = new List<TrackPoint>(MaxLiveMapPoints);
        var step = (points.Count - 1d) / (MaxLiveMapPoints - 1d);
        var lastIndex = -1;
        for (var i = 0; i < MaxLiveMapPoints; i++)
        {
            var index = i == MaxLiveMapPoints - 1
                ? points.Count - 1
                : (int)Math.Round(i * step, MidpointRounding.AwayFromZero);
            index = Math.Clamp(index, 0, points.Count - 1);
            if (index == lastIndex)
                continue;
            sampled.Add(points[index]);
            lastIndex = index;
        }
        return sampled;
    }

    private async Task AppendLiveMapPointAsync(MeshContact contact, TrackPoint point, int expectedGeneration)
    {
        if (!_mapReady)
            return;

        if (!_mapInitializedLiveTracks.Contains(contact.Name))
        {
            await RenderTrackAsync(contact, expectedGeneration);
            return;
        }

        var visible = _mapChecks.TryGetValue(contact.KeyHex, out var check) && check.IsChecked;
        var pointDto = new
        {
            lat = point.Lat,
            lon = point.Lon,
            alt = point.Alt,
            time = point.Timestamp.ToString("HH:mm:ss"),
            timestamp = point.Timestamp.ToString("O")
        };

        await EvaluateTrackMapScriptAsync(
            $"appendTrackPoint({JsonSerializer.Serialize(contact.Name)},{JsonSerializer.Serialize(pointDto)},{(visible ? "true" : "false")},{MaxLiveMapPoints});",
            expectedGeneration);
    }

    private void UpdateCoordinatesStatus()
    {
        var parts = new List<string>();
        if (_selfInfo?.Latitude is double selfLat && _selfInfo.Longitude is double selfLon)
            parts.Add($"USB {_selfInfo.Name}: {selfLat:0.000000}, {selfLon:0.000000}");

        parts.AddRange(_latest.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
            .Select(x => $"{x.Key}: {x.Value.Latitude:0.00000}, {x.Value.Longitude:0.00000} " +
                         (x.Value.Telemetry.HasGpsHighPrecision ? "[GPS5]" : "[GPS standard]")));

        CoordinatesLabel.Text = parts.Count == 0
            ? "Coordinate dispositivi: —"
            : "Coordinate dispositivi: " + string.Join("  |  ", parts);
    }

    private void StartSelfPositionLoop()
    {
        StopSelfPositionLoop();
        if (!_transport.IsConnected || Volatile.Read(ref _shutdownStarted) != 0)
            return;

        _selfPositionCts = new CancellationTokenSource();
        _selfPositionTask = SelfPositionLoopAsync(_selfPositionCts.Token);
    }

    private void StopSelfPositionLoop()
    {
        try { _selfPositionCts?.Cancel(); } catch { }
        try { _selfInfoTcs?.TrySetCanceled(); } catch { }
        _selfInfoTcs = null;
        try { _selfPositionCts?.Dispose(); } catch { }
        _selfPositionCts = null;
        _selfPositionTask = null;
    }

    private async Task SelfPositionLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
            while (await timer.WaitForNextTickAsync(cancellationToken))
                await RequestSelfPositionAsync(cancellationToken);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            await SetStatusAsync($"Posizione nodo USB: {ex.Message}");
        }
    }

    private async Task RequestSelfPositionAsync(CancellationToken cancellationToken)
    {
        await _protocolCommandGate.WaitAsync(cancellationToken);
        try
        {
            _selfInfoTcs = NewTcs<SelfInfo>();
            await _transport.SendAsync(MeshCoreProtocol.BuildAppStart(), cancellationToken);

            var timeoutTask = Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
            var completed = await Task.WhenAny(_selfInfoTcs.Task, timeoutTask);
            if (completed == _selfInfoTcs.Task)
            {
                var info = await _selfInfoTcs.Task;
                if (info.Latitude.HasValue && info.Longitude.HasValue)
                    await SetStatusAsync($"Nodo USB {info.Name}: {info.Latitude:0.000000}, {info.Longitude:0.000000}");
                else
                    await SetStatusAsync($"Nodo USB {info.Name}: posizione non disponibile");
            }
            else
            {
                cancellationToken.ThrowIfCancellationRequested();
                await SetStatusAsync("Nodo USB: timeout richiesta posizione");
            }
        }
        finally
        {
            _selfInfoTcs = null;
            _protocolCommandGate.Release();
        }
    }

    private async Task RenderUsbNodePositionAsync()
    {
        if (!_mapReady || _selfInfo?.Latitude is not double lat || _selfInfo.Longitude is not double lon)
            return;

        var nameJson = JsonSerializer.Serialize(_selfInfo.Name);
        var timeJson = JsonSerializer.Serialize((_selfPositionTimestamp ?? DateTimeOffset.Now).ToString("HH:mm:ss"));
        await EvaluateMapScriptAsync(
            $"setUsbNodePosition({nameJson},{lat.ToString(CultureInfo.InvariantCulture)},{lon.ToString(CultureInfo.InvariantCulture)},{timeJson});");
    }

    private async void OnMapNavigated(object sender, WebNavigatedEventArgs e)
    {
        if (e.Result != WebNavigationResult.Success)
            return;
        _mapReady = true;
        _mapInitializedLiveTracks.Clear();
        await SetMapProviderAsync(MapProviderPicker.SelectedIndex);
        await RenderUsbNodePositionAsync();
        foreach (var contact in _contacts.Values)
            await RenderTrackAsync(contact);
        foreach (var overlay in _importedGpx.Values)
            await RenderImportedGpxAsync(overlay);
    }

    private async void OnMapProviderChanged(object sender, EventArgs e)
    {
        if (_mapReady)
            await SetMapProviderAsync(MapProviderPicker.SelectedIndex);
    }

    private async Task SetMapProviderAsync(int index)
    {
        var provider = index switch { 1 => "topo", 2 => "esri", _ => "osm" };
        await EvaluateMapScriptAsync($"setBaseLayer('{provider}');");
    }

    private async void OnImportGpxClicked(object sender, EventArgs e)
    {
        var remaining = MaxImportedGpxFiles - _importedGpx.Count;
        if (remaining <= 0)
        {
            await DisplayAlert("Importa GPX", "Sono già caricati 3 file GPX. Rimuovine uno prima di importarne un altro.", "OK");
            return;
        }

        try
        {
            var selected = await FilePicker.Default.PickMultipleAsync(new PickOptions
            {
                PickerTitle = $"Seleziona fino a {remaining} file GPX"
            });

            if (selected is null)
                return;

            var imported = 0;
            var skipped = new List<string>();
            var errors = new List<string>();

            foreach (var file in selected)
            {
                if (_importedGpx.Count >= MaxImportedGpxFiles)
                {
                    skipped.Add(file.FileName);
                    continue;
                }

                if (!Path.GetExtension(file.FileName).Equals(".gpx", StringComparison.OrdinalIgnoreCase))
                {
                    skipped.Add(file.FileName);
                    continue;
                }

                try
                {
                    var overlay = await GpxImporter.ImportAsync(file);
                    _importedGpx[overlay.Id] = overlay;
                    AddImportedGpxRow(overlay);
                    await RenderImportedGpxAsync(overlay);
                    imported++;
                    if (overlay.WasSimplified)
                        SetStatus($"{overlay.DisplayName}: {overlay.OriginalPointCount} punti, {overlay.PointCount} visualizzati per stabilità mappa.");
                }
                catch (Exception ex)
                {
                    errors.Add($"{file.FileName}: {ex.Message}");
                }
            }

            UpdateImportedGpxCount();
            if (imported > 0 && _mapReady)
                await EvaluateMapScriptAsync("fitVisibleTracks();");

            SetStatus(imported > 0
                ? $"GPX importati: {imported}. Totale {_importedGpx.Count}/3."
                : "Nessun GPX importato.");

            if (skipped.Count > 0 || errors.Count > 0)
            {
                var message = new List<string>();
                if (skipped.Count > 0)
                    message.Add("Ignorati (limite 3 o estensione non GPX):\n" + string.Join("\n", skipped));
                if (errors.Count > 0)
                    message.Add("Errori:\n" + string.Join("\n", errors));
                await DisplayAlert("Importazione GPX", string.Join("\n\n", message), "OK");
            }
        }
        catch (Exception ex)
        {
            await DisplayAlert("Importa GPX", ex.Message, "OK");
            SetStatus($"Errore importazione GPX: {ex.Message}");
        }
    }

    private void AddImportedGpxRow(ImportedGpxOverlay overlay)
    {
        var check = new CheckBox { IsChecked = true, VerticalOptions = LayoutOptions.Center };
        var label = new Label
        {
            Text = overlay.WasSimplified
                ? $"GPX: {overlay.DisplayName} ({overlay.PointCount}/{overlay.OriginalPointCount} pt)"
                : $"GPX: {overlay.DisplayName} ({overlay.PointCount} pt)",
            VerticalOptions = LayoutOptions.Center,
            LineBreakMode = LineBreakMode.TailTruncation,
            TextColor = Color.FromArgb("#B00000")
        };
        var remove = new Button
        {
            Text = "×",
            WidthRequest = 34,
            HeightRequest = 30,
            Padding = 0,
            Margin = 0,
            FontSize = 17
        };
        ToolTipProperties.SetText(remove, "Rimuovi GPX");

        var row = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Auto }
            },
            ColumnSpacing = 5
        };
        row.Add(check, 0, 0);
        row.Add(label, 1, 0);
        row.Add(remove, 2, 0);
        ImportedGpxPanel.Children.Add(row);
        _importedGpxChecks[overlay.Id] = check;

        check.CheckedChanged += async (_, e) =>
        {
            await SetImportedGpxVisibilityAsync(overlay.Id, e.Value);
        };
        remove.Clicked += async (_, _) =>
        {
            await RemoveImportedGpxAsync(overlay.Id, row);
        };
    }

    private async Task RenderImportedGpxAsync(ImportedGpxOverlay overlay)
    {
        if (!_mapReady)
            return;

        var visible = _importedGpxChecks.TryGetValue(overlay.Id, out var check) && check.IsChecked;
        var segmentsDto = overlay.Segments.Select(segment => segment.Select(p => new
        {
            lat = p.Lat,
            lon = p.Lon,
            alt = p.Alt,
            time = p.Timestamp == DateTimeOffset.MinValue ? "" : p.Timestamp.ToString("HH:mm:ss")
        }));

        await EvaluateMapScriptAsync(
            $"upsertImportedGpx({JsonSerializer.Serialize(overlay.Id)},{JsonSerializer.Serialize(overlay.DisplayName)},{JsonSerializer.Serialize(segmentsDto)},{(visible ? "true" : "false")});");
    }

    private async Task SetImportedGpxVisibilityAsync(string id, bool visible)
    {
        if (!_mapReady)
            return;
        await EvaluateMapScriptAsync(
            $"setImportedGpxVisible({JsonSerializer.Serialize(id)},{(visible ? "true" : "false")});");
    }

    private async Task RemoveImportedGpxAsync(string id, View row)
    {
        _importedGpx.Remove(id);
        _importedGpxChecks.Remove(id);
        ImportedGpxPanel.Children.Remove(row);
        UpdateImportedGpxCount();
        if (_mapReady)
            await EvaluateMapScriptAsync($"removeImportedGpx({JsonSerializer.Serialize(id)});");
        SetStatus($"GPX rimossi/caricati: {_importedGpx.Count}/3.");
    }

    private void UpdateImportedGpxCount() =>
        ImportedGpxCountLabel.Text = $"GPX importati: {_importedGpx.Count}/{MaxImportedGpxFiles}";

    private async void OnFitTracksClicked(object sender, EventArgs e)
    {
        if (_mapReady)
            await EvaluateMapScriptAsync("fitVisibleTracks();");
    }

    private async void OnLoadGeoTiffClicked(object sender, EventArgs e)
    {
        try
        {
            var file = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "Seleziona GeoTIFF (.tif/.tiff)" });
            if (file is null)
                return;
            var extension = Path.GetExtension(file.FileName);
            if (!extension.Equals(".tif", StringComparison.OrdinalIgnoreCase) &&
                !extension.Equals(".tiff", StringComparison.OrdinalIgnoreCase))
            {
                await DisplayAlert("GeoTIFF", "Selezionare un file .tif o .tiff.", "OK");
                return;
            }

            SetStatus($"Caricamento GeoTIFF {file.FileName}…");
            await using var stream = await file.OpenReadAsync();
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms);
            var base64 = Convert.ToBase64String(ms.ToArray());

            // Chunked transfer avoids one huge EvaluateJavaScriptAsync command.
            await EvaluateMapScriptAsync($"beginGeoTiffUpload({JsonSerializer.Serialize(file.FileName)});");
            const int chunkSize = 240_000;
            for (var i = 0; i < base64.Length; i += chunkSize)
            {
                var chunk = base64.Substring(i, Math.Min(chunkSize, base64.Length - i));
                await EvaluateMapScriptAsync($"appendGeoTiffChunk({JsonSerializer.Serialize(chunk)});");
            }
            await EvaluateMapScriptAsync("finishGeoTiffUpload();");
            SetStatus("GeoTIFF: elaborazione raster…");
            for (var attempt = 0; attempt < 120; attempt++)
            {
                await Task.Delay(250);
                var result = await EvaluateMapScriptAsync("getGeoTiffStatus();");
                result = result?.Trim().Trim('"') ?? "";
                if (result.StartsWith("OK ", StringComparison.Ordinal))
                {
                    SetStatus($"GeoTIFF: {result}");
                    break;
                }
                if (result.StartsWith("ERROR ", StringComparison.Ordinal))
                    throw new InvalidOperationException(result[6..]);
            }
        }
        catch (Exception ex)
        {
            await DisplayAlert("GeoTIFF", ex.Message, "OK");
            SetStatus($"Errore GeoTIFF: {ex.Message}");
        }
    }

    private async void OnResetTracksClicked(object sender, EventArgs e)
    {
        var livePointCount = _tracks.Values.Sum(t => t.Count);

        if (livePointCount == 0)
        {
            await DisplayAlert(
                "Azzera tracce",
                "Non ci sono tracce live registrate da azzerare.",
                "OK");
            return;
        }

        var confirmed = await DisplayAlert(
            "Azzera tutte le tracce?",
            $"Verranno rimossi dalla memoria e dalla mappa {livePointCount} punti registrati nella sessione corrente.\n\n"
            + "I file CSV già salvati NON verranno cancellati e i GPX importati resteranno visibili.\n"
            + "La registrazione potrà continuare immediatamente da zero.",
            "Azzera",
            "Annulla");

        if (!confirmed)
            return;

        try
        {
            // Invalida immediatamente tutti gli aggiornamenti mappa live già in coda.
            Interlocked.Increment(ref _trackGeneration);

            _tracks.Clear();
            _latest.Clear();
            _mapInitializedLiveTracks.Clear();

            // Da questo momento i nuovi punti vengono scritti in una nuova sessione CSV.
            // I file precedenti restano intatti sul disco.
            _csv.NewSession();

            UpdateCoordinatesStatus();

            if (_mapReady)
            {
                // La chiamata è serializzata con tutti gli altri accessi al WebView.
                // Eventuali append appartenenti alla generazione precedente vengono
                // scartati da EvaluateTrackMapScriptAsync.
                await EvaluateMapScriptAsync("clearLiveTracks();");
            }

            SetStatus("Tracce live azzerate. Nuova registrazione avviata da zero.");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Reset tracce: {ex}");
            await DisplayAlert(
                "Azzera tracce",
                $"Errore durante l'azzeramento delle tracce:\n{ex.Message}",
                "OK");
        }
    }

    private async void OnExportGpxClicked(object sender, EventArgs e)
    {
        if (_tracks.Values.All(x => x.Count == 0))
        {
            await DisplayAlert("GPX", "Non ci sono tracce da esportare.", "OK");
            return;
        }

        try
        {
            var path = await GpxSaveService.SaveAsync(_tracks);
            if (string.IsNullOrWhiteSpace(path))
            {
                SetStatus("Esportazione GPX annullata.");
                return;
            }

            SetStatus($"GPX salvato: {path}");
            await DisplayAlert("GPX salvato", $"File salvato in:{path}", "OK");
        }
        catch (Exception ex)
        {
            await DisplayAlert("GPX", ex.Message, "OK");
            SetStatus($"Errore esportazione GPX: {ex.Message}");
        }
    }

    private void OnSelectAllPollClicked(object sender, EventArgs e)
    {
        foreach (var box in _pollChecks.Values) box.IsChecked = true;
    }

    private void OnSelectNonePollClicked(object sender, EventArgs e)
    {
        foreach (var box in _pollChecks.Values) box.IsChecked = false;
    }

    private void OnShowAllTracksClicked(object sender, EventArgs e)
    {
        foreach (var box in _mapChecks.Values) box.IsChecked = true;
        foreach (var box in _importedGpxChecks.Values) box.IsChecked = true;
    }

    private void OnHideAllTracksClicked(object sender, EventArgs e)
    {
        foreach (var box in _mapChecks.Values) box.IsChecked = false;
        foreach (var box in _importedGpxChecks.Values) box.IsChecked = false;
    }

    private void SetStatus(string message)
    {
        if (Volatile.Read(ref _shutdownStarted) == 0)
            OperationStatusLabel.Text = message;
    }

    private Task SetStatusAsync(string message)
    {
        if (Volatile.Read(ref _shutdownStarted) != 0)
            return Task.CompletedTask;
        return MainThread.InvokeOnMainThreadAsync(() => SetStatus(message));
    }

    /// <summary>
    /// Chiamato quando l'utente preme X / Alt+F4 su Windows.
    /// La chiusura della finestra è già stata annullata da AppWindow.Closing:
    /// qui fermiamo attività e seriale mantenendo il popup visibile.
    /// </summary>
    public async Task<bool> PrepareForCloseAsync()
    {
        if (Interlocked.CompareExchange(ref _shutdownStarted, 1, 0) != 0)
            return !_transport.IsPortOpen;

        var transportWasOpen = _transport.IsPortOpen;
        var transportKind = _transport.ActiveKind;
        CancellationTokenSource? pollCts = _pollCts;
        CancellationTokenSource? selfCts = _selfPositionCts;
        CancellationTokenSource? messageCts = _messageCts;
        Task? pollTask = _pollTask;
        Task? selfTask = _selfPositionTask;
        Task? messageTask = _messageDrainTask;

        try
        {
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                ShutdownOverlay.IsVisible = transportWasOpen;
                ShutdownActivity.IsRunning = transportWasOpen;
                ShutdownMessageLabel.Text = transportWasOpen
                    ? transportKind == MeshCoreConnectionKind.Ble
                        ? "Arresto polling e chiusura della comunicazione BLE. Attendere..."
                        : "Arresto polling e chiusura della comunicazione USB. Attendere..."
                    : "Chiusura applicazione...";
            });

            // Lascia un frame UI al popup prima di iniziare lo shutdown.
            if (transportWasOpen)
                await Task.Delay(120);

            try { pollCts?.Cancel(); } catch { }
            try { selfCts?.Cancel(); } catch { }
            try { messageCts?.Cancel(); } catch { }
            try { _messageSyncTcs?.TrySetCanceled(); } catch { }
            try { _channelInfoTcs?.TrySetCanceled(); } catch { }
            try { _channelSendTcs?.TrySetCanceled(); } catch { }
            try { _selfInfoTcs?.TrySetCanceled(); } catch { }
            try { _sentTcs?.TrySetCanceled(); } catch { }
            try { _telemetryTcs?.TrySetCanceled(); } catch { }
            try { _errorTcs?.TrySetCanceled(); } catch { }
            _currentPollContact = null;

            if (transportWasOpen)
            {
                await UpdateShutdownMessageAsync("Attendo la fine delle richieste MeshCore in corso...");
            }

            await AwaitTaskQuietlyAsync(pollTask, TimeSpan.FromSeconds(5));
            await AwaitTaskQuietlyAsync(selfTask, TimeSpan.FromSeconds(5));
            await AwaitTaskQuietlyAsync(messageTask, TimeSpan.FromSeconds(5));

            if (transportWasOpen)
            {
                await UpdateShutdownMessageAsync(transportKind == MeshCoreConnectionKind.Ble
                    ? "Chiusura della comunicazione BLE..."
                    : "Chiusura della comunicazione USB...");
            }

            var transportClosedCleanly = await _transport.DisconnectAsync();

            // Dopo DisconnectAsync la porta deve essere realmente non aperta.
            var closed = transportClosedCleanly && !_transport.IsPortOpen;
            if (!closed)
            {
                Volatile.Write(ref _shutdownStarted, 0);
                await MainThread.InvokeOnMainThreadAsync(async () =>
                {
                    ShutdownActivity.IsRunning = false;
                    ShutdownOverlay.IsVisible = false;
                    await DisplayAlert(
                        "Comunicazione ancora aperta",
                        "La comunicazione MeshCore non risulta chiusa correttamente. "
                        + "L'applicazione NON verrà terminata per sicurezza. "
                        + "Premere Disconnetti e riprovare.",
                        "OK");
                });
                return false;
            }

            if (transportWasOpen)
            {
                await UpdateShutdownMessageAsync(
                    transportKind == MeshCoreConnectionKind.Ble
                        ? "Comunicazione BLE chiusa. Chiusura dell'applicazione..."
                        : "Comunicazione USB chiusa. Chiusura dell'applicazione...");
                await Task.Delay(350);
            }

            try { pollCts?.Dispose(); } catch { }
            try { selfCts?.Dispose(); } catch { }
            try { messageCts?.Dispose(); } catch { }

            _pollCts = null;
            _pollTask = null;
            _selfPositionCts = null;
            _selfPositionTask = null;
            _messageCts = null;
            _messageDrainTask = null;
            _messageSyncTcs = null;

            return true;
        }
        catch (Exception ex)
        {
            Volatile.Write(ref _shutdownStarted, 0);
            await ReportCloseFailureAsync(ex.Message);
            return false;
        }
    }

    private async Task UpdateShutdownMessageAsync(string message)
    {
        await MainThread.InvokeOnMainThreadAsync(() =>
        {
            ShutdownOverlay.IsVisible = true;
            ShutdownActivity.IsRunning = true;
            ShutdownMessageLabel.Text = message;
        });
        await Task.Delay(30);
    }

    private static async Task AwaitTaskQuietlyAsync(Task? task, TimeSpan timeout)
    {
        if (task is null || task.IsCompleted)
            return;

        try
        {
            await Task.WhenAny(task, Task.Delay(timeout));
        }
        catch
        {
            // Lo shutdown prosegue comunque verso la chiusura esplicita della seriale.
        }
    }

    public async Task ReportCloseFailureAsync(string message)
    {
        Volatile.Write(ref _shutdownStarted, 0);
        await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            ShutdownActivity.IsRunning = false;
            ShutdownOverlay.IsVisible = false;
            await DisplayAlert(
                "Chiusura non completata",
                "La comunicazione MeshCore non è stata chiusa in sicurezza. "
                + "L'applicazione resta aperta.\n\nDettaglio: " + message,
                "OK");
        });
    }

    /// <summary>
    /// Fallback sincrono per distruzioni che non passano da AppWindow.Closing.
    /// </summary>
    public void ShutdownForExit()
    {
        if (Interlocked.Exchange(ref _shutdownStarted, 1) != 0)
            return;

        try
        {
            _pollCts?.Cancel();
            _selfPositionCts?.Cancel();
            _messageCts?.Cancel();
            _messageSyncTcs?.TrySetCanceled();
            _channelInfoTcs?.TrySetCanceled();
            _channelSendTcs?.TrySetCanceled();
            _selfInfoTcs?.TrySetCanceled();
            _currentPollContact = null;
            _sentTcs?.TrySetCanceled();
            _telemetryTcs?.TrySetCanceled();
            _errorTcs?.TrySetCanceled();
        }
        catch { }

        try
        {
            _ = _transport.DisconnectForExit();
        }
        catch { }

        try
        {
            _pollCts?.Dispose();
            _pollCts = null;
            _pollTask = null;
            _selfPositionCts?.Dispose();
            _selfPositionCts = null;
            _selfPositionTask = null;
            _messageCts?.Dispose();
            _messageCts = null;
            _messageDrainTask = null;
            _messageSyncTcs = null;
        }
        catch { }
    }

    private static TaskCompletionSource<T> NewTcs<T>() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);
}
