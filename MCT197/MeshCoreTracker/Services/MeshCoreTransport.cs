using MeshCoreTracker.Models;

namespace MeshCoreTracker.Services;

public enum MeshCoreConnectionKind
{
    None,
    Usb,
    Ble
}

public sealed class MeshCoreTransport : IAsyncDisposable
{
    private readonly SerialTransport _serial = new();
    private readonly MeshCoreBleTransport _ble = new();

    private MeshCoreConnectionKind _activeKind = MeshCoreConnectionKind.None;

    public event Action<byte[]>? FrameReceived;
    public event Action<string>? Error;
    public event Action<string>? Log;

    public MeshCoreConnectionKind ActiveKind => _activeKind;

    public bool IsConnected =>
        _activeKind switch
        {
            MeshCoreConnectionKind.Usb => _serial.IsConnected,
            MeshCoreConnectionKind.Ble => _ble.IsConnected,
            _ => false
        };

    /// <summary>
    /// Per la logica di chiusura dell'app:
    /// USB = porta COM fisicamente aperta;
    /// BLE = collegamento GATT ancora attivo.
    /// </summary>
    public bool IsPortOpen =>
        _activeKind switch
        {
            MeshCoreConnectionKind.Usb => _serial.IsPortOpen,
            MeshCoreConnectionKind.Ble => _ble.IsOpen,
            _ => false
        };

    public MeshCoreTransport()
    {
        _serial.FrameReceived += OnFrameReceived;
        _serial.Error += message => Error?.Invoke($"USB: {message}");
        _serial.Log += message => Log?.Invoke(message);

        _ble.FrameReceived += OnFrameReceived;
        _ble.Error += message => Error?.Invoke($"BLE: {message}");
        _ble.Log += message => Log?.Invoke(message);
    }

    private void OnFrameReceived(byte[] frame) =>
        FrameReceived?.Invoke(frame);

    public static string[] GetPortNames() =>
        SerialTransport.GetPortNames();

    public async Task<IReadOnlyList<BleDeviceInfo>> ScanBleAsync(
        TimeSpan duration,
        CancellationToken cancellationToken = default)
    {
        return await _ble.ScanAsync(duration, cancellationToken);
    }

    public async Task ConnectUsbAsync(
        string portName,
        int baudRate = 115200,
        CancellationToken cancellationToken = default)
    {
        await DisconnectIfNeededAsync(cancellationToken);
        await _serial.ConnectAsync(portName, baudRate);
        _activeKind = MeshCoreConnectionKind.Usb;
    }

    public async Task ConnectBleAsync(
        BleDeviceInfo device,
        CancellationToken cancellationToken = default)
    {
        await DisconnectIfNeededAsync(cancellationToken);
        await _ble.ConnectAsync(device, cancellationToken);
        _activeKind = MeshCoreConnectionKind.Ble;
    }

    public async Task SendAsync(
        byte[] payload,
        CancellationToken cancellationToken = default)
    {
        switch (_activeKind)
        {
            case MeshCoreConnectionKind.Usb:
                await _serial.SendAsync(payload, cancellationToken);
                break;

            case MeshCoreConnectionKind.Ble:
                await _ble.SendAsync(payload, cancellationToken);
                break;

            default:
                throw new InvalidOperationException(
                    "Nessun collegamento MeshCore attivo.");
        }
    }

    public async Task<bool> DisconnectAsync()
    {
        var kind = _activeKind;
        var success = true;

        try
        {
            switch (kind)
            {
                case MeshCoreConnectionKind.Usb:
                    success = await _serial.DisconnectAsync();
                    break;

                case MeshCoreConnectionKind.Ble:
                    success = await _ble.DisconnectAsync();
                    break;
            }
        }
        finally
        {
            _activeKind = MeshCoreConnectionKind.None;
        }

        return success;
    }

    public bool DisconnectForExit()
    {
        var kind = _activeKind;

        try
        {
            return kind switch
            {
                MeshCoreConnectionKind.Usb => _serial.DisconnectForExit(),
                MeshCoreConnectionKind.Ble => _ble.DisconnectForExit(),
                _ => true
            };
        }
        finally
        {
            _activeKind = MeshCoreConnectionKind.None;
        }
    }

    private async Task DisconnectIfNeededAsync(CancellationToken cancellationToken)
    {
        if (_activeKind == MeshCoreConnectionKind.None)
            return;

        await DisconnectAsync().WaitAsync(cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        try { await _ble.DisposeAsync(); } catch { }
        try { await _serial.DisposeAsync(); } catch { }
        _activeKind = MeshCoreConnectionKind.None;
    }
}
