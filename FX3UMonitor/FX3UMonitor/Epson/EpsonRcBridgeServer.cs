using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FX3UMonitor.Epson;

public sealed record EpsonPlacePartRequest(
    bool IsRed,
    bool OpeningUp,
    string RawColor,
    string RawPosture);

public sealed record EpsonPlacePartResult(
    bool Accepted,
    bool AutoStarted,
    string Message);

public sealed record EpsonReadyStatus(
    bool IsReady,
    string Reason);

public sealed record EpsonCycleDoneStatus(
    bool IsDone,
    int RedCount,
    int BlackCount,
    int TotalCount,
    string StepName);

/// <summary>
/// Epson RC+ 7.0 SPEL+ TCP/IP 橋接伺服器（預設監聽 Port 6001，CRLF 行協定）。
/// 支援指令：
/// - HELLO[,ProjectName]
/// - PING
/// - QUERY_READY
/// - PLACE_PART,&lt;RED|BLACK&gt;,&lt;UP|DOWN&gt;
/// - CLEAR_PART
/// - QUERY_DONE
/// - POSE,...
/// </summary>
public sealed class EpsonRcBridgeServer : IDisposable
{
    public const int DefaultPort = 6001;

    private readonly object _lifecycleSync = new();
    private readonly ConcurrentDictionary<Guid, TcpClient> _clients = new();

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoopTask;
    private bool _disposed;

    public int Port { get; private set; }
    public bool AllowRemoteConnections { get; }
    public bool IsRunning => _listener is not null;
    public int ConnectedClientCount => _clients.Count;

    public Func<EpsonReadyStatus>? ReadyStatusProvider { get; set; }
    public Func<EpsonPlacePartRequest, Task<EpsonPlacePartResult>>? PlacePartHandler { get; set; }
    public Func<Task<bool>>? ClearPartHandler { get; set; }
    public Func<EpsonCycleDoneStatus>? CycleDoneStatusProvider { get; set; }

    public event Action<string>? BridgeLogged;
    public event Action<int>? ClientCountChanged;

    public EpsonRcBridgeServer(int port = DefaultPort, bool allowRemoteConnections = true)
    {
        if (port < 0 || port > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port), "Port 必須介於 0 ~ 65535。");
        }

        Port = port;
        AllowRemoteConnections = allowRemoteConnections;
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_lifecycleSync)
        {
            if (_listener is not null)
            {
                return;
            }

            IPAddress bindAddr = AllowRemoteConnections ? IPAddress.Any : IPAddress.Loopback;
            var listener = new TcpListener(bindAddr, Port);
            listener.Start();

            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            _cts = new CancellationTokenSource();
            _listener = listener;
            _acceptLoopTask = Task.Run(() => AcceptLoopAsync(listener, _cts.Token));

            string scope = AllowRemoteConnections ? "0.0.0.0" : "127.0.0.1";
            Log($"Epson RC+ 7.0 TCP Bridge 已啟動：{scope}:{Port}");
        }
    }

    public void Stop()
    {
        TcpListener? listenerToStop;
        CancellationTokenSource? ctsToCancel;

        lock (_lifecycleSync)
        {
            listenerToStop = _listener;
            ctsToCancel = _cts;
            _listener = null;
            _cts = null;
        }

        try { ctsToCancel?.Cancel(); } catch { }
        try { listenerToStop?.Stop(); } catch { }

        foreach (var kv in _clients.ToArray())
        {
            if (_clients.TryRemove(kv.Key, out TcpClient? client))
            {
                try { client.Close(); } catch { }
                client.Dispose();
            }
        }

        ctsToCancel?.Dispose();
        ClientCountChanged?.Invoke(0);
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                Guid id = Guid.NewGuid();
                _clients[id] = client;
                string remote = client.Client.RemoteEndPoint?.ToString() ?? "unknown";
                Log($"Epson RC+ 7.0 已連線：{remote}（目前連線數：{_clients.Count}）");
                ClientCountChanged?.Invoke(_clients.Count);

                _ = Task.Run(() => HandleClientAsync(id, client, remote, ct), ct);
            }
        }
        catch (OperationCanceledException)
        {
            // 正常停止
        }
        catch (ObjectDisposedException)
        {
            // 正常停止
        }
        catch (SocketException)
        {
            // Listener 已關閉
        }
        catch (Exception ex)
        {
            Log($"Epson TCP Accept 異常：{ex.Message}");
        }
    }

    private async Task HandleClientAsync(Guid id, TcpClient client, string remote, CancellationToken ct)
    {
        try
        {
            using NetworkStream stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: true);
            using var writer = new StreamWriter(stream, new UTF8Encoding(false), bufferSize: 1024, leaveOpen: true)
            {
                NewLine = "\r\n",
                AutoFlush = true
            };

            while (!ct.IsCancellationRequested)
            {
                string? rawLine = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (rawLine is null)
                {
                    break;
                }

                string line = rawLine.Trim();
                if (string.IsNullOrEmpty(line))
                {
                    continue;
                }

                string reply = await ProcessCommandAsync(line).ConfigureAwait(false);
                await writer.WriteLineAsync(reply.AsMemory(), ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // 正常中斷
        }
        catch (IOException)
        {
            // 用戶端關閉連線
        }
        catch (Exception ex)
        {
            Log($"Epson 用戶端 ({remote}) 處理異常：{ex.Message}");
        }
        finally
        {
            if (_clients.TryRemove(id, out TcpClient? removed))
            {
                try { removed.Close(); } catch { }
                removed.Dispose();
                Log($"Epson RC+ 7.0 已斷線：{remote}（目前連線數：{_clients.Count}）");
                ClientCountChanged?.Invoke(_clients.Count);
            }
        }
    }

    internal async Task<string> ProcessCommandAsync(string line)
    {
        string[] parts = line.Split(',', StringSplitOptions.TrimEntries);
        string cmd = parts[0].ToUpperInvariant();

        switch (cmd)
        {
            case "HELLO":
            {
                string project = parts.Length > 1 ? parts[1] : "Unknown";
                Log($"收到 Epson 握手：HELLO ({project})");
                return "OK,HELLO,FX3UMonitor";
            }

            case "PING":
                return "PONG";

            case "QUERY_READY":
            {
                EpsonReadyStatus status = ReadyStatusProvider?.Invoke()
                    ?? new EpsonReadyStatus(false, "NO_HANDLER");
                return status.IsReady
                    ? "READY,1"
                    : $"READY,0,{SanitizeField(status.Reason)}";
            }

            case "PLACE_PART":
            {
                if (parts.Length < 3)
                {
                    return "ERR,USAGE_PLACE_PART_COLOR_POSTURE";
                }

                string rawColor = parts[1].ToUpperInvariant();
                string rawPosture = parts[2].ToUpperInvariant();

                bool isRed;
                if (rawColor is "RED" or "R" or "1")
                {
                    isRed = true;
                }
                else if (rawColor is "BLACK" or "B" or "0")
                {
                    isRed = false;
                }
                else
                {
                    return $"ERR,INVALID_COLOR_{SanitizeField(rawColor)}";
                }

                bool openingUp;
                if (rawPosture is "UP" or "U" or "1")
                {
                    openingUp = true;
                }
                else if (rawPosture is "DOWN" or "D" or "0")
                {
                    openingUp = false;
                }
                else
                {
                    return $"ERR,INVALID_POSTURE_{SanitizeField(rawPosture)}";
                }

                if (PlacePartHandler is null)
                {
                    return "ERR,NO_PLACE_HANDLER";
                }

                var req = new EpsonPlacePartRequest(isRed, openingUp, isRed ? "RED" : "BLACK", openingUp ? "UP" : "DOWN");
                EpsonPlacePartResult res = await PlacePartHandler(req).ConfigureAwait(false);
                if (!res.Accepted)
                {
                    return $"ERR,{SanitizeField(res.Message)}";
                }

                return $"OK,PLACED,{req.RawColor},{req.RawPosture},AUTOSTART={(res.AutoStarted ? 1 : 0)}";
            }

            case "CLEAR_PART":
            {
                if (ClearPartHandler is null)
                {
                    return "ERR,NO_CLEAR_HANDLER";
                }

                bool cleared = await ClearPartHandler().ConfigureAwait(false);
                return cleared ? "OK,CLEARED" : "ERR,CLEAR_FAILED";
            }

            case "QUERY_DONE":
            {
                EpsonCycleDoneStatus done = CycleDoneStatusProvider?.Invoke()
                    ?? new EpsonCycleDoneStatus(true, 0, 0, 0, "IDLE");
                return done.IsDone
                    ? $"DONE,1,RED={done.RedCount},BLACK={done.BlackCount},TOTAL={done.TotalCount}"
                    : $"DONE,0,{SanitizeField(done.StepName)}";
            }

            case "POSE":
                return "OK,POSE";

            default:
                Log($"收到未支援的 Epson 指令：{line}");
                return $"ERR,UNKNOWN_CMD_{SanitizeField(cmd)}";
        }
    }

    private static string SanitizeField(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "NONE";
        }

        return text.Replace(',', '_').Replace('\r', ' ').Replace('\n', ' ').Trim();
    }

    private void Log(string message)
    {
        BridgeLogged?.Invoke(message);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
    }
}
