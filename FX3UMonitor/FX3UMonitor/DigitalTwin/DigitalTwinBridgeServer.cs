using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FX3UMonitor.Question2;

namespace FX3UMonitor.DigitalTwin;

public sealed record DigitalTwinWorkpieceState(
    bool HasPart,
    string Color,
    string Posture);

public sealed record DigitalTwinCountsState(
    int Red,
    int Black,
    int Total);

public sealed record DigitalTwinLampsState(
    bool Rl,
    bool Yl,
    bool Gl);

public sealed record DigitalTwinSourceTrace(
    string? File,
    int Line);

public sealed record DigitalTwinVisionState(
    bool Active,
    string Label,
    double Confidence,
    string LampAction);

/// <summary>
/// 3D 數位孿生（虛實同動）即時狀態快照，序列化後透過 WebSocket (/ws) 與 HTTP (/api/state) 傳送至瀏覽器。
/// </summary>
public sealed record DigitalTwinStateSnapshot(
    string Type,
    string Timestamp,
    bool Connected,
    string ConnectionLabel,
    bool IsSimulated,
    string Authority,
    string RunState,
    string ActiveFlowMode,
    string? ActiveStepId,
    string StepName,
    bool IsAtHome,
    bool IsEmsActive,
    bool RequiresHomeReturn,
    bool[] X,
    bool[] Y,
    DigitalTwinWorkpieceState Workpiece,
    DigitalTwinCountsState Counts,
    DigitalTwinLampsState Lamps,
    DigitalTwinSourceTrace? SourceTrace = null,
    DigitalTwinVisionState? Vision = null)
{
    public static DigitalTwinStateSnapshot CreateDefault()
    {
        return new DigitalTwinStateSnapshot(
            Type: "state",
            Timestamp: DateTimeOffset.UtcNow.ToString("O"),
            Connected: false,
            ConnectionLabel: "未連線",
            IsSimulated: false,
            Authority: ControlAuthority.MonitorOnly.ToString(),
            RunState: Station2RunState.Disconnected.ToString(),
            ActiveFlowMode: FlowMonitorMode.None.ToString(),
            ActiveStepId: null,
            StepName: "未連線",
            IsAtHome: false,
            IsEmsActive: false,
            RequiresHomeReturn: false,
            X: new bool[16],
            Y: new bool[16],
            Workpiece: new DigitalTwinWorkpieceState(false, "none", "none"),
            Counts: new DigitalTwinCountsState(0, 0, 0),
            Lamps: new DigitalTwinLampsState(false, false, false),
            SourceTrace: new DigitalTwinSourceTrace("Station2Controller.cs", 0),
            Vision: new DigitalTwinVisionState(false, "NULL", 0, "未啟動"));
    }

    public static DigitalTwinStateSnapshot FromController(
        Station2Controller controller,
        bool connected,
        string connectionLabel,
        bool isSimulated,
        bool[]? currentX = null,
        bool[]? currentY = null)
    {
        Station2IoSnapshot io = controller.LatestSnapshot;
        bool[] x = currentX is { Length: 16 } ? (bool[])currentX.Clone() : (bool[])io.X.Clone();
        bool[] y = currentY is { Length: 16 } ? (bool[])currentY.Clone() : (bool[])io.Y.Clone();

        var effectiveIo = new Station2IoSnapshot(x, y);
        bool hasPart = effectiveIo.HasPart;
        bool partInTransit = effectiveIo.VacuumGripped || !effectiveIo.GripperOpen;

        WorkpieceColor effectiveColor = hasPart
            ? effectiveIo.DetectedColor
            : (partInTransit ? controller.ActiveWorkpieceColor : WorkpieceColor.None);

        WorkpiecePosture effectivePosture = hasPart
            ? effectiveIo.DetectedPosture
            : (partInTransit ? controller.ActiveWorkpiecePosture : WorkpiecePosture.None);

        string colorText = effectiveColor switch
        {
            WorkpieceColor.Red => "red",
            WorkpieceColor.Black => "black",
            _ => "none"
        };

        string postureText = effectivePosture switch
        {
            WorkpiecePosture.OpeningUp => "up",
            WorkpiecePosture.OpeningDown => "down",
            _ => "none"
        };

        return new DigitalTwinStateSnapshot(
            Type: "state",
            Timestamp: DateTimeOffset.UtcNow.ToString("O"),
            Connected: connected,
            ConnectionLabel: string.IsNullOrWhiteSpace(connectionLabel) ? "未連線" : connectionLabel,
            IsSimulated: isSimulated,
            Authority: controller.Authority.ToString(),
            RunState: controller.RunState.ToString(),
            ActiveFlowMode: controller.ActiveFlowMode.ToString(),
            ActiveStepId: controller.ActiveStepId,
            StepName: controller.StepName,
            IsAtHome: effectiveIo.IsAtMechanicalHome,
            IsEmsActive: controller.IsEmergencyStopActive,
            RequiresHomeReturn: controller.RequiresHomeReturn,
            X: x,
            Y: y,
            Workpiece: new DigitalTwinWorkpieceState(hasPart, colorText, postureText),
            Counts: new DigitalTwinCountsState(controller.RedCount, controller.BlackCount, controller.TotalCount),
            Lamps: new DigitalTwinLampsState(effectiveIo.RedLampOn, effectiveIo.YellowLampOn, effectiveIo.GreenLampOn),
            SourceTrace: new DigitalTwinSourceTrace(
                controller.ActiveSourceFileName ?? "Station2Controller.cs",
                controller.ActiveSourceLine),
            Vision: new DigitalTwinVisionState(
                controller.IsVisionModeActive,
                controller.VisionLabelText,
                controller.VisionConfidence,
                controller.IsVisionModeActive ? controller.VisionLampAction : "未啟動"));
    }
}

/// <summary>
/// 由瀏覽器 3D 數位孿生頁面透過 WebSocket 傳入的控制指令。
/// </summary>
public sealed record DigitalTwinCommand(
    string Action,
    string? Color = null,
    string? Posture = null,
    bool? IsRed = null,
    bool? OpeningUp = null,
    string? Mode = null,
    string? Label = null,
    double? Confidence = null,
    string? Authority = null);

/// <summary>
/// 輕量級本機 HTTP + WebSocket 橋接伺服器（純 .NET 內建 HttpListener，零額外 NuGet 套件）。
/// 提供 wwwroot 靜態網頁、GET /api/state 即時狀態與 /ws WebSocket 雙向虛實同動通訊。
/// </summary>
public sealed class DigitalTwinBridgeServer : IDisposable
{
    private const int DefaultPort = 5088;
    private const int MaxIncomingMessageBytes = 64 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        WriteIndented = false
    };

    private static readonly Dictionary<string, string> MimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8",
        [".htm"] = "text/html; charset=utf-8",
        [".js"] = "application/javascript; charset=utf-8",
        [".mjs"] = "application/javascript; charset=utf-8",
        [".css"] = "text/css; charset=utf-8",
        [".svg"] = "image/svg+xml",
        [".json"] = "application/json; charset=utf-8",
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".ico"] = "image/x-icon"
    };

    private readonly string _webRootFullPath;
    private readonly ConcurrentDictionary<Guid, WebSocketClient> _clients = new();
    private readonly object _stateSync = new();

    private HttpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoopTask;
    private string _latestStateJson;
    private bool _disposed;

    public int Port { get; }
    public string BaseUrl => $"http://localhost:{Port}/";
    public bool IsRunning => _listener is { IsListening: true };
    public int ConnectedClientCount => _clients.Count;

    public event Action<DigitalTwinCommand>? CommandReceived;
    public event Action<string>? ServerLogged;

    public DigitalTwinBridgeServer(int port = DefaultPort, string? webRootPath = null)
    {
        if (port is <= 0 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port));
        }

        Port = port;
        string root = string.IsNullOrWhiteSpace(webRootPath)
            ? Path.Combine(AppContext.BaseDirectory, "wwwroot")
            : webRootPath;
        _webRootFullPath = Path.GetFullPath(root);
        _latestStateJson = SerializeState(DigitalTwinStateSnapshot.CreateDefault());
    }

    public static string SerializeState(DigitalTwinStateSnapshot state)
    {
        return JsonSerializer.Serialize(state, JsonOptions);
    }

    public string GetLatestStateJson()
    {
        lock (_stateSync)
        {
            return _latestStateJson;
        }
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (IsRunning)
        {
            return;
        }

        var listener = new HttpListener();
        listener.Prefixes.Add(BaseUrl);
        listener.Start();

        _listener = listener;
        _cts = new CancellationTokenSource();
        _acceptLoopTask = Task.Run(() => AcceptLoopAsync(listener, _cts.Token));
        Log($"3D 數位孿生橋接伺服器已啟動：{BaseUrl}（WebSocket: ws://localhost:{Port}/ws）");
    }

    public void Stop()
    {
        CancellationTokenSource? cts = _cts;
        HttpListener? listener = _listener;
        _cts = null;
        _listener = null;

        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
        }

        if (listener is not null)
        {
            try
            {
                if (listener.IsListening)
                {
                    listener.Stop();
                }
                listener.Close();
            }
            catch
            {
                // 忽略關閉時的競態例外
            }
        }

        foreach (var pair in _clients.ToArray())
        {
            if (_clients.TryRemove(pair.Key, out WebSocketClient? client))
            {
                client.Dispose();
            }
        }

        cts?.Dispose();
    }

    /// <summary>
    /// 更新最新狀態快照並以非同步方式廣播至所有已連線的 WebSocket 用戶端（不阻塞呼叫端）。
    /// </summary>
    public void BroadcastState(DigitalTwinStateSnapshot state)
    {
        if (_disposed)
        {
            return;
        }

        _ = BroadcastStateAsync(state);
    }

    /// <summary>
    /// 更新最新狀態快照並等待廣播至所有已連線的 WebSocket 用戶端完成。
    /// </summary>
    public async Task BroadcastStateAsync(DigitalTwinStateSnapshot state, CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            return;
        }

        string json = SerializeState(state);
        lock (_stateSync)
        {
            _latestStateJson = json;
        }

        if (_clients.IsEmpty)
        {
            return;
        }

        byte[] payload = Encoding.UTF8.GetBytes(json);
        var tasks = new List<Task>(_clients.Count);
        foreach (var pair in _clients)
        {
            tasks.Add(SendToClientSafeAsync(pair.Key, pair.Value, payload, cancellationToken));
        }

        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    private async Task AcceptLoopAsync(HttpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (HttpListenerException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception ex)
            {
                Log($"HTTP 監聽例外：{ex.Message}");
                continue;
            }

            _ = Task.Run(() => HandleContextAsync(context, ct), CancellationToken.None);
        }
    }

    private async Task HandleContextAsync(HttpListenerContext context, CancellationToken ct)
    {
        try
        {
            string rawPath = context.Request.Url?.AbsolutePath ?? "/";
            string normalizedPath = rawPath.TrimEnd('/');
            if (string.IsNullOrEmpty(normalizedPath))
            {
                normalizedPath = "/";
            }

            if (string.Equals(normalizedPath, "/ws", StringComparison.OrdinalIgnoreCase))
            {
                if (!context.Request.IsWebSocketRequest)
                {
                    await WriteTextResponseAsync(context.Response, HttpStatusCode.BadRequest, "WebSocket upgrade required.").ConfigureAwait(false);
                    return;
                }

                await HandleWebSocketAsync(context, ct).ConfigureAwait(false);
                return;
            }

            if (string.Equals(normalizedPath, "/api/state", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.Equals(context.Request.HttpMethod, "GET", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteTextResponseAsync(context.Response, HttpStatusCode.MethodNotAllowed, "Method not allowed.").ConfigureAwait(false);
                    return;
                }

                await HandleApiStateAsync(context.Response).ConfigureAwait(false);
                return;
            }

            if (string.Equals(normalizedPath, "/api/source", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.Equals(context.Request.HttpMethod, "GET", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteTextResponseAsync(context.Response, HttpStatusCode.MethodNotAllowed, "Method not allowed.").ConfigureAwait(false);
                    return;
                }

                await HandleApiSourceAsync(context.Request, context.Response).ConfigureAwait(false);
                return;
            }

            await HandleStaticFileAsync(context.Request, context.Response, rawPath).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpListenerException or IOException or ObjectDisposedException)
        {
            // 用戶端主動中斷連線
        }
        catch (Exception ex)
        {
            Log($"處理請求異常：{ex.Message}");
            try
            {
                context.Response.StatusCode = (int)HttpStatusCode.InternalServerError;
                context.Response.Close();
            }
            catch
            {
                // 忽略回應已關閉
            }
        }
    }

    private async Task HandleApiSourceAsync(HttpListenerRequest request, HttpListenerResponse response)
    {
        string requested = request.QueryString["file"] ?? "Station2Controller.cs";
        string? filePath = requested switch
        {
            "Station2Controller.cs" => Station2Controller.ControllerSourceFilePath,
            "app.js" => Path.Combine(_webRootFullPath, "app.js"),
            _ => null
        };

        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            await WriteTextResponseAsync(response, HttpStatusCode.NotFound, "Source file not found.").ConfigureAwait(false);
            return;
        }

        string content = await File.ReadAllTextAsync(filePath, Encoding.UTF8).ConfigureAwait(false);
        byte[] bytes = Encoding.UTF8.GetBytes(content);

        response.StatusCode = (int)HttpStatusCode.OK;
        response.ContentType = "text/plain; charset=utf-8";
        response.Headers["Cache-Control"] = "no-store";
        response.Headers["Access-Control-Allow-Origin"] = "*";
        response.ContentLength64 = bytes.Length;

        await response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
        response.OutputStream.Close();
    }

    private async Task HandleApiStateAsync(HttpListenerResponse response)
    {
        string json = GetLatestStateJson();
        byte[] bytes = Encoding.UTF8.GetBytes(json);

        response.StatusCode = (int)HttpStatusCode.OK;
        response.ContentType = "application/json; charset=utf-8";
        response.Headers["Cache-Control"] = "no-store";
        response.Headers["Access-Control-Allow-Origin"] = "*";
        response.ContentLength64 = bytes.Length;

        await response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
        response.OutputStream.Close();
    }

    private async Task HandleStaticFileAsync(HttpListenerRequest request, HttpListenerResponse response, string rawPath)
    {
        if (!string.Equals(request.HttpMethod, "GET", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(request.HttpMethod, "HEAD", StringComparison.OrdinalIgnoreCase))
        {
            await WriteTextResponseAsync(response, HttpStatusCode.MethodNotAllowed, "Method not allowed.").ConfigureAwait(false);
            return;
        }

        string relative = Uri.UnescapeDataString(rawPath).TrimStart('/');
        if (string.IsNullOrEmpty(relative))
        {
            relative = "index.html";
        }

        string candidatePath = Path.GetFullPath(Path.Combine(_webRootFullPath, relative));
        string rootWithSeparator = _webRootFullPath.EndsWith(Path.DirectorySeparatorChar)
            ? _webRootFullPath
            : _webRootFullPath + Path.DirectorySeparatorChar;

        if (!candidatePath.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(candidatePath, _webRootFullPath, StringComparison.OrdinalIgnoreCase))
        {
            await WriteTextResponseAsync(response, HttpStatusCode.Forbidden, "Forbidden.").ConfigureAwait(false);
            return;
        }

        if (!File.Exists(candidatePath))
        {
            await WriteTextResponseAsync(response, HttpStatusCode.NotFound, "Not found.").ConfigureAwait(false);
            return;
        }

        string ext = Path.GetExtension(candidatePath);
        string contentType = MimeTypes.TryGetValue(ext, out string? mime)
            ? mime
            : "application/octet-stream";

        byte[] content = await File.ReadAllBytesAsync(candidatePath).ConfigureAwait(false);
        response.StatusCode = (int)HttpStatusCode.OK;
        response.ContentType = contentType;
        response.Headers["Cache-Control"] = "no-cache";
        response.ContentLength64 = content.Length;

        if (string.Equals(request.HttpMethod, "GET", StringComparison.OrdinalIgnoreCase))
        {
            await response.OutputStream.WriteAsync(content).ConfigureAwait(false);
        }

        response.OutputStream.Close();
    }

    private async Task HandleWebSocketAsync(HttpListenerContext context, CancellationToken ct)
    {
        HttpListenerWebSocketContext wsContext = await context.AcceptWebSocketAsync(subProtocol: null).ConfigureAwait(false);
        Guid clientId = Guid.NewGuid();
        var client = new WebSocketClient(wsContext.WebSocket);
        _clients[clientId] = client;

        try
        {
            // 新連線建立後立即推播一次目前狀態
            byte[] initialBytes = Encoding.UTF8.GetBytes(GetLatestStateJson());
            await SendToClientSafeAsync(clientId, client, initialBytes, ct).ConfigureAwait(false);

            await ReceiveLoopAsync(clientId, client, ct).ConfigureAwait(false);
        }
        finally
        {
            if (_clients.TryRemove(clientId, out WebSocketClient? removed))
            {
                removed.Dispose();
            }
        }
    }

    private async Task ReceiveLoopAsync(Guid clientId, WebSocketClient client, CancellationToken ct)
    {
        byte[] buffer = new byte[4096];
        using var ms = new MemoryStream();

        while (!ct.IsCancellationRequested && client.Socket.State == WebSocketState.Open)
        {
            WebSocketReceiveResult result;
            try
            {
                result = await client.Socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (WebSocketException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            if (result.MessageType == WebSocketMessageType.Close)
            {
                try
                {
                    if (client.Socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                    {
                        await client.Socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Closing", CancellationToken.None).ConfigureAwait(false);
                    }
                }
                catch
                {
                    // 忽略關閉例外
                }
                break;
            }

            if (result.MessageType != WebSocketMessageType.Text)
            {
                continue;
            }

            if (ms.Length + result.Count > MaxIncomingMessageBytes)
            {
                ms.SetLength(0);
                continue;
            }

            ms.Write(buffer, 0, result.Count);
            if (!result.EndOfMessage)
            {
                continue;
            }

            string text = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
            ms.SetLength(0);

            TryDispatchCommand(text);
        }
    }

    private void TryDispatchCommand(string json)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            if (!TryGetStringProperty(root, "type", out string? msgType) ||
                !string.Equals(msgType, "command", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (!TryGetStringProperty(root, "action", out string? action) ||
                string.IsNullOrWhiteSpace(action))
            {
                return;
            }

            TryGetStringProperty(root, "color", out string? color);
            TryGetStringProperty(root, "posture", out string? posture);
            TryGetStringProperty(root, "mode", out string? mode);
            TryGetBoolProperty(root, "isRed", out bool? isRed);
            TryGetBoolProperty(root, "openingUp", out bool? openingUp);
            TryGetStringProperty(root, "label", out string? label);
            TryGetDoubleProperty(root, "confidence", out double? confidence);
            TryGetStringProperty(root, "authority", out string? authority);

            var command = new DigitalTwinCommand(
                Action: action.Trim(),
                Color: color,
                Posture: posture,
                IsRed: isRed,
                OpeningUp: openingUp,
                Mode: mode,
                Label: label,
                Confidence: confidence,
                Authority: authority);

            CommandReceived?.Invoke(command);
        }
        catch (JsonException)
        {
            // 忽略無效 JSON
        }
    }

    private async Task SendToClientSafeAsync(Guid clientId, WebSocketClient client, byte[] payload, CancellationToken ct)
    {
        if (client.Socket.State != WebSocketState.Open)
        {
            RemoveClient(clientId);
            return;
        }

        bool acquired = false;
        try
        {
            await client.SendLock.WaitAsync(ct).ConfigureAwait(false);
            acquired = true;

            if (client.Socket.State != WebSocketState.Open)
            {
                RemoveClient(clientId);
                return;
            }

            await client.Socket.SendAsync(
                new ArraySegment<byte>(payload),
                WebSocketMessageType.Text,
                endOfMessage: true,
                cancellationToken: ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException or IOException or OperationCanceledException)
        {
            RemoveClient(clientId);
        }
        finally
        {
            if (acquired)
            {
                try { client.SendLock.Release(); } catch (ObjectDisposedException) { }
            }
        }
    }

    private void RemoveClient(Guid clientId)
    {
        if (_clients.TryRemove(clientId, out WebSocketClient? removed))
        {
            removed.Dispose();
        }
    }

    private static async Task WriteTextResponseAsync(HttpListenerResponse response, HttpStatusCode statusCode, string message)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(message);
        response.StatusCode = (int)statusCode;
        response.ContentType = "text/plain; charset=utf-8";
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
        response.OutputStream.Close();
    }

    private static bool TryGetStringProperty(JsonElement obj, string name, out string? value)
    {
        foreach (JsonProperty prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value.ValueKind == JsonValueKind.String ? prop.Value.GetString() : null;
                return value is not null;
            }
        }

        value = null;
        return false;
    }

    private static bool TryGetBoolProperty(JsonElement obj, string name, out bool? value)
    {
        foreach (JsonProperty prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                if (prop.Value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    value = prop.Value.GetBoolean();
                    return true;
                }
            }
        }

        value = null;
        return false;
    }

    private static bool TryGetDoubleProperty(JsonElement obj, string name, out double? value)
    {
        foreach (JsonProperty prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetDouble(out double d))
                {
                    value = d;
                    return true;
                }
            }
        }

        value = null;
        return false;
    }

    private void Log(string message)
    {
        ServerLogged?.Invoke(message);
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

    private sealed class WebSocketClient(WebSocket socket) : IDisposable
    {
        private int _disposed;

        public WebSocket Socket { get; } = socket;
        public SemaphoreSlim SendLock { get; } = new(1, 1);

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            try { Socket.Abort(); } catch { }
            try { Socket.Dispose(); } catch { }
            try { SendLock.Dispose(); } catch { }
        }
    }
}
