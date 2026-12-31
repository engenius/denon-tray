using System.Net.Sockets;
using System.Text;

namespace DenonTray;

// Single persistent telnet connection to the receiver (Denon allows only one
// telnet client at a time). Used for both sending commands and receiving
// unsolicited MV/MU events, so external volume changes are reflected live.
sealed class DenonClient : IDisposable
{
    public event Action<double>? VolumeChanged;   // absolute scale, 0..MaxVolume
    public event Action<bool>? MuteChanged;
    public event Action<bool>? ConnectionChanged;

    public double Volume { get; private set; }
    public double MaxVolume { get; private set; } = 98;
    public bool Muted { get; private set; }
    public bool Connected { get; private set; }

    readonly string _host;
    readonly int _port;
    TcpClient? _tcp;
    NetworkStream? _stream;
    readonly SemaphoreSlim _sendLock = new(1, 1);
    readonly CancellationTokenSource _cts = new();
    bool _muteQueryStartedForConnection;
    volatile bool _muteStatusReceivedForConnection;

    public DenonClient(string host, int port = 23)
    {
        _host = host;
        _port = port;
    }

    public void Start()
    {
        _ = Task.Run(RunAsync);
    }

    async Task RunAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                _tcp = new TcpClient();
                await _tcp.ConnectAsync(_host, _port, _cts.Token);
                _stream = _tcp.GetStream();
                Connected = true;
                ConnectionChanged?.Invoke(true);

                _muteQueryStartedForConnection = false;
                _muteStatusReceivedForConnection = false;
                await SendAsync("MV?");

                var buf = new byte[512];
                var line = new StringBuilder();
                while (true)
                {
                    int n = await _stream.ReadAsync(buf, _cts.Token);
                    if (n == 0) break;
                    for (int i = 0; i < n; i++)
                    {
                        char c = (char)buf[i];
                        if (c == '\r')
                        {
                            HandleLine(line.ToString());
                            line.Clear();
                        }
                        else if (c != '\n')
                        {
                            line.Append(c);
                        }
                    }
                }
            }
            catch
            {
                // fall through to reconnect
            }

            _stream = null;
            _tcp?.Dispose();
            if (Connected)
            {
                Connected = false;
                ConnectionChanged?.Invoke(false);
            }
            if (_cts.IsCancellationRequested) break;
            try { await Task.Delay(3000, _cts.Token); } catch { break; }
        }
    }

    void HandleLine(string line)
    {
        if (line.StartsWith("MVMAX", StringComparison.Ordinal))
        {
            if (TryParseVolume(line.AsSpan(5), out double max)) MaxVolume = max;
        }
        else if (line.StartsWith("MV", StringComparison.Ordinal))
        {
            if (TryParseVolume(line.AsSpan(2), out double v))
            {
                Volume = v;
                VolumeChanged?.Invoke(v);
                if (!_muteQueryStartedForConnection)
                {
                    _muteQueryStartedForConnection = true;
                    if (_stream is NetworkStream stream)
                        _ = QueryMuteStatusAsync(stream);
                }
            }
        }
        else if (line == "MUON")
        {
            Muted = true;
            _muteStatusReceivedForConnection = true;
            MuteChanged?.Invoke(true);
        }
        else if (line == "MUOFF")
        {
            Muted = false;
            _muteStatusReceivedForConnection = true;
            MuteChanged?.Invoke(false);
        }
    }

    async Task QueryMuteStatusAsync(NetworkStream stream)
    {
        try
        {
            for (int attempt = 0; attempt < 5 && ReferenceEquals(_stream, stream)
                && !_muteStatusReceivedForConnection; attempt++)
            {
                await SendAsync("MU?");
                await Task.Delay(500, _cts.Token);
            }
        }
        catch (OperationCanceledException)
        {
            // Shutdown cancels any outstanding status retries.
        }
        catch (ObjectDisposedException)
        {
            // Shutdown may dispose the send lock while a retry is pending.
        }
    }

    // Denon volume wire format: "60" = 60, "605" = 60.5
    static bool TryParseVolume(ReadOnlySpan<char> s, out double value)
    {
        value = 0;
        s = s.Trim();
        if (s.Length is < 1 or > 3) return false;
        foreach (char c in s)
            if (!char.IsAsciiDigit(c)) return false;
        int n = int.Parse(s);
        value = s.Length == 3 ? n / 10.0 : n;
        return true;
    }

    public Task VolumeUp() => SendAsync("MVUP");
    public Task VolumeDown() => SendAsync("MVDOWN");
    public async Task SetMute(bool on)
    {
        await SendAsync(on ? "MUON" : "MUOFF");
        await SendAsync("MU?");
    }

    public Task SetVolume(double volume)
    {
        double v = Math.Clamp(Math.Round(volume * 2) / 2, 0, MaxVolume);
        string arg = v % 1 == 0 ? ((int)v).ToString("00") : ((int)(v * 10)).ToString("000");
        return SendAsync("MV" + arg);
    }

    async Task SendAsync(string command)
    {
        var stream = _stream;
        if (stream is null) return;
        var bytes = Encoding.ASCII.GetBytes(command + "\r");
        await _sendLock.WaitAsync();
        try { await stream.WriteAsync(bytes); }
        catch { /* read loop will notice the broken connection */ }
        finally { _sendLock.Release(); }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _tcp?.Dispose();
        _sendLock.Dispose();
    }
}
