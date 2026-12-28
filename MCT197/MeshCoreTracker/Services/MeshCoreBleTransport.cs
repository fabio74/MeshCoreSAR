using Plugin.BLE;
using Plugin.BLE.Abstractions;
using Plugin.BLE.Abstractions.Contracts;
using Plugin.BLE.Abstractions.EventArgs;
using MeshCoreTracker.Models;

namespace MeshCoreTracker.Services;

public sealed class MeshCoreBleTransport : IAsyncDisposable
{
    public static readonly Guid ServiceUuid =
        Guid.Parse("6E400001-B5A3-F393-E0A9-E50E24DCCA9E");

    public static readonly Guid RxCharacteristicUuid =
        Guid.Parse("6E400002-B5A3-F393-E0A9-E50E24DCCA9E");

    public static readonly Guid TxCharacteristicUuid =
        Guid.Parse("6E400003-B5A3-F393-E0A9-E50E24DCCA9E");

    private readonly IBluetoothLE _bluetooth = CrossBluetoothLE.Current;
    private readonly IAdapter _adapter = CrossBluetoothLE.Current.Adapter;
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly SemaphoreSlim _connectionGate = new(1, 1);
    private readonly Dictionary<string, IDevice> _knownDevices =
        new(StringComparer.OrdinalIgnoreCase);

    private IDevice? _device;
    private IService? _service;
    private ICharacteristic? _rx;
    private ICharacteristic? _tx;
    private bool _disconnecting;
    private bool _connected;

    public MeshCoreBleTransport()
    {
        _adapter.DeviceConnectionLost += OnDeviceConnectionLost;
    }

    public event Action<byte[]>? FrameReceived;
    public event Action<string>? Error;
    public event Action<string>? Log;

    public bool IsConnected =>
        !_disconnecting &&
        _connected &&
        _device is not null;

    public bool IsOpen => IsConnected;

    public async Task<IReadOnlyList<BleDeviceInfo>> ScanAsync(
        TimeSpan duration,
        CancellationToken cancellationToken = default)
    {
        if (_bluetooth.State == BluetoothState.Off)
            throw new InvalidOperationException(
                "Il Bluetooth del computer è disattivato.");

        var discovered = new Dictionary<string, BleDeviceInfo>(
            StringComparer.OrdinalIgnoreCase);

        EventHandler<DeviceEventArgs>? handler = null;
        handler = (_, args) =>
        {
            try
            {
                var device = args.Device;
                var id = device.Id.ToString();
                var name = string.IsNullOrWhiteSpace(device.Name)
                    ? "MeshCore BLE"
                    : device.Name.Trim();

                _knownDevices[id] = device;
                discovered[id] = new BleDeviceInfo(id, name);
            }
            catch (Exception ex)
            {
                Log?.Invoke($"BLE discovery: {ex.Message}");
            }
        };

        _adapter.DeviceDiscovered += handler;

        using var scanCts = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken);

        try
        {
            scanCts.CancelAfter(duration);

            var options = new ScanFilterOptions
            {
                ServiceUuids = [ServiceUuid]
            };

            Log?.Invoke("BLE: avvio scansione MeshCore…");

            try
            {
                await _adapter.StartScanningForDevicesAsync(
                    options,
                    null,
                    false,
                    scanCts.Token);
            }
            catch (OperationCanceledException) when (
                scanCts.IsCancellationRequested)
            {
                // Fine scansione prevista.
            }
        }
        finally
        {
            _adapter.DeviceDiscovered -= handler;
            try { await _adapter.StopScanningForDevicesAsync(); } catch { }
        }

        Log?.Invoke($"BLE: trovati {discovered.Count} dispositivi MeshCore.");
        return discovered.Values
            .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public async Task ConnectAsync(
        BleDeviceInfo deviceInfo,
        CancellationToken cancellationToken = default)
    {
        await _connectionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (IsConnected)
                return;

            _disconnecting = false;

            if (!_knownDevices.TryGetValue(deviceInfo.Id, out var device))
                throw new InvalidOperationException(
                    "Dispositivo BLE non disponibile nella scansione corrente. Eseguire nuovamente la scansione.");

            // Plugin.BLE 3.2.1: per un dispositivo già ottenuto dalla scansione
            // usiamo direttamente ConnectToDeviceAsync, evitando le differenze
            // di overload di ConnectToKnownDeviceAsync tra i target.
            var connectParameters = new ConnectParameters(false, true);
            await _adapter.ConnectToDeviceAsync(
                device,
                connectParameters,
                cancellationToken);

            await device.GetServicesAsync();

            var service = await device.GetServiceAsync(ServiceUuid);
            if (service is null)
                throw new InvalidOperationException(
                    "Servizio MeshCore Companion BLE non trovato.");

            var rx = await service.GetCharacteristicAsync(RxCharacteristicUuid);
            var tx = await service.GetCharacteristicAsync(TxCharacteristicUuid);

            if (rx is null || tx is null)
                throw new InvalidOperationException(
                    "Caratteristiche RX/TX MeshCore Companion non trovate.");

            if (!tx.CanUpdate)
                throw new InvalidOperationException(
                    "La caratteristica TX MeshCore non supporta le notifiche.");

            if (!rx.CanWrite)
                throw new InvalidOperationException(
                    "La caratteristica RX MeshCore non supporta la scrittura.");

            tx.ValueUpdated += OnTxValueUpdated;
            await tx.StartUpdatesAsync();

            _device = device;
            _service = service;
            _rx = rx;
            _tx = tx;
            _connected = true;

            Log?.Invoke($"BLE connesso: {deviceInfo.Name} ({deviceInfo.Id})");
        }
        catch
        {
            try
            {
                if (_device is not null)
                    await _adapter.DisconnectDeviceAsync(_device);
            }
            catch { }

            _device = null;
            _service = null;
            _rx = null;
            _tx = null;
            _connected = false;
            throw;
        }
        finally
        {
            _connectionGate.Release();
        }
    }

    private void OnDeviceConnectionLost(object? sender, DeviceEventArgs args)
    {
        try
        {
            if (_disconnecting ||
                _device is null ||
                args.Device.Id != _device.Id)
                return;

            _connected = false;
            Error?.Invoke(
                $"Connessione BLE persa: {args.Device.Name ?? "MeshCore"}.");
        }
        catch (Exception ex)
        {
            Error?.Invoke($"Errore stato connessione BLE: {ex.Message}");
        }
    }

    private void OnTxValueUpdated(object? sender, CharacteristicUpdatedEventArgs args)
    {
        try
        {
            var value = args.Characteristic.Value;
            if (value.Length == 0 || !_connected)
                return;

            var frame = value.ToArray();
            Log?.Invoke($"BLE RX {Convert.ToHexString(frame)}");
            FrameReceived?.Invoke(frame);
        }
        catch (Exception ex)
        {
            Error?.Invoke($"Errore ricezione BLE: {ex.Message}");
        }
    }

    public async Task SendAsync(
        byte[] payload,
        CancellationToken cancellationToken = default)
    {
        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_connected || _rx is null)
                throw new InvalidOperationException(
                    "Nessun dispositivo MeshCore collegato via BLE.");

            // Plugin.BLE richiede che le scritture GATT siano serializzate.
            // Eseguiamo la WriteAsync sul thread UI per compatibilità Windows/macOS.
            await MainThread.InvokeOnMainThreadAsync(
                () => _rx.WriteAsync(payload));

            Log?.Invoke($"BLE TX {Convert.ToHexString(payload)}");
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task<bool> DisconnectAsync()
    {
        await _connectionGate.WaitAsync().ConfigureAwait(false);
        try
        {
            return await DisconnectCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _connectionGate.Release();
        }
    }

    private async Task<bool> DisconnectCoreAsync()
    {
        _disconnecting = true;
        var success = true;

        try
        {
            var tx = _tx;
            var device = _device;

            if (tx is not null)
            {
                try
                {
                    tx.ValueUpdated -= OnTxValueUpdated;
                    await tx.StopUpdatesAsync();
                }
                catch
                {
                    success = false;
                }
            }

            if (device is not null)
            {
                try
                {
                    await _adapter.DisconnectDeviceAsync(device);
                }
                catch
                {
                    success = false;
                }

                // DisconnectDeviceAsync rilascia il collegamento GATT.
                // Non conserviamo l'istanza per la sessione successiva.
            }

            return success;
        }
        finally
        {
            _device = null;
            _service = null;
            _rx = null;
            _tx = null;
            _connected = false;
            _disconnecting = false;
        }
    }

    public bool DisconnectForExit()
    {
        try
        {
            return DisconnectAsync().GetAwaiter().GetResult();
        }
        catch
        {
            return false;
        }
    }

    public ValueTask DisposeAsync()
    {
        try { _adapter.DeviceConnectionLost -= OnDeviceConnectionLost; } catch { }
        _ = DisconnectForExit();
        return ValueTask.CompletedTask;
    }
}
