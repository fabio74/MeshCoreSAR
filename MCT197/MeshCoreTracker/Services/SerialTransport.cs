using System.IO.Ports;
using MeshCoreTracker.MeshCore;

namespace MeshCoreTracker.Services;

public sealed class SerialTransport : IAsyncDisposable
{
    private readonly object _stateGate = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly SemaphoreSlim _disconnectGate = new(1, 1);
    private readonly UsbFrameParser _parser = new();

    private SerialPort? _port;
    private CancellationTokenSource? _readCts;
    private Task? _readTask;
    private bool _disconnecting;

    public event Action<byte[]>? FrameReceived;
    public event Action<string>? Error;
    public event Action<string>? Log;

    public bool IsConnected
    {
        get
        {
            lock (_stateGate)
                return !_disconnecting && _port?.IsOpen == true;
        }
    }

    /// <summary>
    /// Stato fisico della porta, indipendente dal flag _disconnecting.
    /// Usato durante la chiusura dell'app per verificare che la COM sia realmente chiusa.
    /// </summary>
    public bool IsPortOpen
    {
        get
        {
            lock (_stateGate)
            {
                try { return _port?.IsOpen == true; }
                catch { return false; }
            }
        }
    }

    public static string[] GetPortNames()
    {
        var ports = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            foreach (var name in SerialPort.GetPortNames())
            {
                if (!string.IsNullOrWhiteSpace(name))
                    ports.Add(name.Trim());
            }
        }
        catch { }

#if WINDOWS
        // SerialPort.GetPortNames() su alcuni Windows 10 può aggiornarsi in ritardo
        // dopo l'inserimento USB. Il registro SERIALCOMM è una seconda sorgente
        // utile per forzare un refresh reale della lista COM.
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DEVICEMAP\SERIALCOMM");
            if (key is not null)
            {
                foreach (var valueName in key.GetValueNames())
                {
                    if (key.GetValue(valueName) is string portName && !string.IsNullOrWhiteSpace(portName))
                        ports.Add(portName.Trim());
                }
            }
        }
        catch { }
#endif

        return ports
            .OrderBy(PortSortKey, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string PortSortKey(string portName)
    {
        if (portName.StartsWith("COM", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(portName.AsSpan(3), out var number))
            return $"COM{number:00000}";
        return portName;
    }

    public Task ConnectAsync(string portName, int baudRate = 115200)
    {
        lock (_stateGate)
        {
            if (_port?.IsOpen == true)
                return Task.CompletedTask;
            if (_disconnecting)
                throw new InvalidOperationException("Disconnessione seriale in corso.");
        }

        var port = new SerialPort(portName, baudRate)
        {
            ReadTimeout = 200,
            WriteTimeout = 1000,
            Handshake = Handshake.None,
            // Manteniamo i segnali già usati nelle versioni che comunicano correttamente
            // con il Companion MeshCore; la correzione riguarda l'ordine di shutdown.
            DtrEnable = true,
            RtsEnable = true
        };

        port.Open();
        try { port.DiscardInBuffer(); } catch { }
        _parser.Reset();

        var cts = new CancellationTokenSource();
        Task readTask;
        lock (_stateGate)
        {
            _port = port;
            _readCts = cts;
            _disconnecting = false;
            readTask = Task.Run(() => ReadLoop(port, cts.Token));
            _readTask = readTask;
        }

        return Task.CompletedTask;
    }

    public async Task SendAsync(byte[] payload, CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            SerialPort? port;
            lock (_stateGate)
            {
                if (_disconnecting)
                    throw new OperationCanceledException("Disconnessione seriale in corso.", cancellationToken);
                port = _port;
            }

            if (port?.IsOpen != true)
                throw new InvalidOperationException("Porta seriale non connessa.");

            var packet = MeshCoreProtocol.EncodeUsbFrame(payload);

            // Scrittura sincrona intenzionale: il frame MeshCore è piccolo e in questo modo
            // non lasciamo operazioni BaseStream.WriteAsync pendenti durante la chiusura.
            port.Write(packet, 0, packet.Length);
            Log?.Invoke($"TX {Convert.ToHexString(payload)}");
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private void ReadLoop(SerialPort port, CancellationToken cancellationToken)
    {
        var buffer = new byte[4096];
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    // ReadTimeout = 200 ms: il reader torna periodicamente al loop e vede
                    // subito la richiesta di stop, senza dover chiudere la porta sotto un I/O async.
                    var count = port.Read(buffer, 0, buffer.Length);
                    if (count <= 0)
                        continue;

                    foreach (var frame in _parser.Feed(buffer.AsSpan(0, count)))
                    {
                        if (cancellationToken.IsCancellationRequested)
                            break;
                        Log?.Invoke($"RX {Convert.ToHexString(frame)}");
                        FrameReceived?.Invoke(frame);
                    }
                }
                catch (TimeoutException)
                {
                    // Normale: serve per poter controllare il token di cancellazione.
                }
            }
        }
        catch (InvalidOperationException) when (cancellationToken.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (cancellationToken.IsCancellationRequested) { }
        catch (IOException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!cancellationToken.IsCancellationRequested)
                Error?.Invoke(ex.Message);
        }
    }

    public async Task<bool> DisconnectAsync()
    {
        await _disconnectGate.WaitAsync().ConfigureAwait(false);
        try
        {
            return await Task.Run(DisconnectCore).ConfigureAwait(false);
        }
        finally
        {
            _disconnectGate.Release();
        }
    }

    /// <summary>
    /// Fallback sincrono per Window.Destroying.
    /// Se una disconnessione asincrona è già in corso, attende che termini prima di tornare.
    /// </summary>
    public bool DisconnectForExit()
    {
        _disconnectGate.Wait();
        try
        {
            return DisconnectCore();
        }
        finally
        {
            _disconnectGate.Release();
        }
    }

    /// <summary>
    /// Shutdown seriale ordinato:
    /// 1) blocca nuove scritture; 2) cancella il reader; 3) attende il reader;
    /// 4) attende eventuale write; 5) chiude e dispose la SerialPort.
    /// </summary>
    private bool DisconnectCore()
    {
        SerialPort? port;
        CancellationTokenSource? cts;
        Task? readTask;

        lock (_stateGate)
        {
            _disconnecting = true;
            port = _port;
            cts = _readCts;
            readTask = _readTask;
        }

        var success = true;

        try
        {
            try { cts?.Cancel(); } catch { }

            // ReadTimeout=200 ms: normalmente il reader finisce molto prima.
            if (readTask is not null && !readTask.IsCompleted)
            {
                try
                {
                    if (!readTask.Wait(TimeSpan.FromSeconds(4)))
                        success = false;
                }
                catch
                {
                    success = false;
                }
            }

            var writeLockTaken = false;
            try
            {
                writeLockTaken = _writeLock.Wait(TimeSpan.FromSeconds(3));
                if (!writeLockTaken)
                    success = false;

                if (port is not null)
                {
                    try
                    {
                        if (port.IsOpen)
                            port.Close();
                    }
                    catch
                    {
                        success = false;
                    }

                    try
                    {
                        port.Dispose();
                    }
                    catch
                    {
                        success = false;
                    }
                }
            }
            finally
            {
                if (writeLockTaken)
                    _writeLock.Release();
            }

            // Piccola attesa per consentire al driver USB/CDC di completare la chiusura.
            Thread.Sleep(250);

            if (port is not null)
            {
                try
                {
                    if (port.IsOpen)
                        success = false;
                }
                catch
                {
                    // Dopo Dispose alcuni driver sollevano eccezione leggendo IsOpen:
                    // è compatibile con un oggetto già chiuso/disposto.
                }
            }

            return success;
        }
        finally
        {
            try { cts?.Dispose(); } catch { }
            _parser.Reset();

            lock (_stateGate)
            {
                if (ReferenceEquals(_port, port)) _port = null;
                if (ReferenceEquals(_readCts, cts)) _readCts = null;
                if (ReferenceEquals(_readTask, readTask)) _readTask = null;
                _disconnecting = false;
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        _ = DisconnectForExit();
        return ValueTask.CompletedTask;
    }
}
