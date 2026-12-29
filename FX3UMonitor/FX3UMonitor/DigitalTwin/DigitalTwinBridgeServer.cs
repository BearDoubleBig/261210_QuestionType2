using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using FX3UMonitor.Ollama;
using FX3UMonitor.Question2;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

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
/// 3D 數位孿生（虛實同動）即時狀態快照，序列化後透過 WebSocket (/ws) 與 HTTP/HTTPS (/api/state) 傳送至瀏覽器。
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
/// 由瀏覽器 3D 數位孿生或 AI 視覺頁面透過 WebSocket 傳入的控制指令。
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
/// 內建 Kestrel Web Server（純 .NET 內建 Microsoft.AspNetCore.App，無需系統管理員權限）。
/// 支援 HTTP + HTTPS (TLS 自簽憑證)、區域網路遠端連線 (0.0.0.0)、靜態網頁 (wwwroot)、
/// GET /api/state、GET /api/server-info、Ollama RESTful API 代理 (/api/ollama/tags、/api/ollama/generate、/api/ollama/chat) 與 /ws (ws:// 與 wss://) 雙向虛實同動通訊。
/// </summary>
public sealed class DigitalTwinBridgeServer : IDisposable
{
    public const int DefaultPort = 5088;
    public const int DefaultHttpsPort = 5443;
    private const int MaxIncomingMessageBytes = 64 * 1024;
    private const int MaxApiRequestBodyBytes = 1024 * 1024;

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
    private readonly OllamaClient _ollamaClient;
    private readonly bool _ownsOllamaClient;
    private readonly ConcurrentDictionary<Guid, WebSocketClient> _clients = new();
    private readonly object _stateSync = new();
    private readonly object _lifecycleSync = new();

    private WebApplication? _app;
    private X509Certificate2? _httpsCertificate;
    private string? _customCertPath;
    private string _latestStateJson;
    private bool _disposed;

    public int Port { get; private set; }
    public int HttpsPort { get; private set; }
    public bool EnableHttps { get; private set; }
    public bool AllowRemoteConnections { get; private set; }
    public OllamaClient OllamaClient => _ollamaClient;

    public string BaseUrl => $"http://localhost:{Port}/";
    public string HttpsBaseUrl => $"https://localhost:{HttpsPort}/";
    public string PreferredUrl => EnableHttps ? HttpsBaseUrl : BaseUrl;
    public bool IsRunning => _app is not null;
    public int ConnectedClientCount => _clients.Count;
    public string? CertificateThumbprint => _httpsCertificate?.Thumbprint;
    public string CertificateFilePath => string.IsNullOrWhiteSpace(_customCertPath)
        ? SelfSignedCertificateProvider.DefaultCertificatePath
        : _customCertPath;

    public event Action<DigitalTwinCommand>? CommandReceived;
    public event Action<string>? ServerLogged;
    public event Action? StatusChanged;

    public DigitalTwinBridgeServer(
        int port = DefaultPort,
        string? webRootPath = null,
        int httpsPort = DefaultHttpsPort,
        bool enableHttps = false,
        bool allowRemoteConnections = false,
        string? certificatePath = null,
        OllamaClient? ollamaClient = null)
    {
        ValidatePorts(port, httpsPort, enableHttps);

        Port = port;
        HttpsPort = httpsPort;
        EnableHttps = enableHttps;
        AllowRemoteConnections = allowRemoteConnections;
        _customCertPath = certificatePath;

        if (ollamaClient is null)
        {
            _ollamaClient = new OllamaClient();
            _ownsOllamaClient = true;
        }
        else
        {
            _ollamaClient = ollamaClient;
            _ownsOllamaClient = false;
        }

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

    /// <summary>
    /// 更新 Web Server 埠號、HTTPS 與區網連線設定；若伺服器正在執行中會自動安全重啟。
    /// </summary>
    public void Configure(
        int httpPort,
        int httpsPort,
        bool enableHttps,
        bool allowRemoteConnections,
        string? certificatePath = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ValidatePorts(httpPort, httpsPort, enableHttps);

        bool wasRunning = IsRunning;
        if (wasRunning)
        {
            Stop();
        }

        Port = httpPort;
        HttpsPort = httpsPort;
        EnableHttps = enableHttps;
        AllowRemoteConnections = allowRemoteConnections;
        if (certificatePath is not null)
        {
            _customCertPath = certificatePath;
        }

        if (wasRunning)
        {
            Start();
        }
        else
        {
            StatusChanged?.Invoke();
        }
    }

    /// <summary>
    /// 強制重新產生包含目前所有本機 LAN IP 的自簽 HTTPS 憑證；若伺服器正在執行中會自動重啟套用。
    /// </summary>
    public void RegenerateCertificate()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        bool wasRunning = IsRunning;
        if (wasRunning)
        {
            Stop();
        }

        using X509Certificate2 cert = SelfSignedCertificateProvider.GetOrCreateCertificate(CertificateFilePath, forceRegenerate: true);
        Log($"已重新產生 HTTPS 自簽憑證（Thumbprint: {cert.Thumbprint}）");

        if (wasRunning)
        {
            Start();
        }
        else
        {
            StatusChanged?.Invoke();
        }
    }

    /// <summary>
    /// 取得目前所有可連線的 URL（包含 localhost 與所有啟用中的區域網路 IPv4）。
    /// </summary>
    public IReadOnlyList<string> GetAccessibleUrls(string? relativePath = null)
    {
        string suffix = string.IsNullOrWhiteSpace(relativePath) ? string.Empty : relativePath.TrimStart('/');
        var urls = new List<string>();

        if (EnableHttps)
        {
            urls.Add($"https://localhost:{HttpsPort}/{suffix}");
        }
        urls.Add($"http://localhost:{Port}/{suffix}");

        if (AllowRemoteConnections)
        {
            foreach (IPAddress ip in SelfSignedCertificateProvider.GetLocalLanIpv4Addresses())
            {
                if (EnableHttps)
                {
                    urls.Add($"https://{ip}:{HttpsPort}/{suffix}");
                }
                urls.Add($"http://{ip}:{Port}/{suffix}");
            }
        }

        return urls;
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_lifecycleSync)
        {
            if (_app is not null)
            {
                return;
            }

            X509Certificate2? cert = null;
            WebApplication? app = null;

            try
            {
                if (EnableHttps)
                {
                    cert = SelfSignedCertificateProvider.GetOrCreateCertificate(CertificateFilePath);
                }

                WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
                builder.Logging.ClearProviders();

                IPAddress bindAddress = AllowRemoteConnections ? IPAddress.Any : IPAddress.Loopback;
                builder.WebHost.ConfigureKestrel(kestrel =>
                {
                    kestrel.AddServerHeader = false;
                    kestrel.Listen(bindAddress, Port);

                    if (EnableHttps && cert is not null)
                    {
                        kestrel.Listen(bindAddress, HttpsPort, listenOptions =>
                        {
                            listenOptions.UseHttps(cert);
                        });
                    }
                });

                app = builder.Build();
                app.UseWebSockets(new WebSocketOptions
                {
                    KeepAliveInterval = TimeSpan.FromSeconds(20)
                });

                app.Run(HandleRequestAsync);
                app.StartAsync().GetAwaiter().GetResult();

                _httpsCertificate = cert;
                _app = app;

                string scopeLabel = AllowRemoteConnections ? "本機 + 區域網路 (0.0.0.0)" : "僅本機 (127.0.0.1)";
                if (EnableHttps)
                {
                    Log($"Web Server 已啟動 [{scopeLabel}]：HTTP {BaseUrl} | HTTPS {HttpsBaseUrl}");
                }
                else
                {
                    Log($"Web Server 已啟動 [{scopeLabel}]：HTTP {BaseUrl}");
                }
            }
            catch
            {
                try { app?.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { }
                cert?.Dispose();
                throw;
            }
        }

        StatusChanged?.Invoke();
    }

    public void Stop()
    {
        WebApplication? appToStop;
        X509Certificate2? certToDispose;

        lock (_lifecycleSync)
        {
            appToStop = _app;
            certToDispose = _httpsCertificate;
            _app = null;
            _httpsCertificate = null;
        }

        foreach (var pair in _clients.ToArray())
        {
            if (_clients.TryRemove(pair.Key, out WebSocketClient? client))
            {
                client.Dispose();
            }
        }

        if (appToStop is not null)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                appToStop.StopAsync(cts.Token).GetAwaiter().GetResult();
            }
            catch
            {
                // 忽略關閉逾時或中斷例外
            }

            try
            {
                appToStop.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
            catch
            {
                // 忽略釋放例外
            }

            Log("Web Server 已停止");
        }

        certToDispose?.Dispose();
        StatusChanged?.Invoke();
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

    private async Task HandleRequestAsync(HttpContext context)
    {
        try
        {
            string rawPath = context.Request.Path.Value ?? "/";
            string normalizedPath = rawPath.TrimEnd('/');
            if (string.IsNullOrEmpty(normalizedPath))
            {
                normalizedPath = "/";
            }

            if (string.Equals(normalizedPath, "/ws", StringComparison.OrdinalIgnoreCase))
            {
                if (!context.WebSockets.IsWebSocketRequest)
                {
                    await WriteTextResponseAsync(context.Response, StatusCodes.Status400BadRequest, "WebSocket upgrade required.").ConfigureAwait(false);
                    return;
                }

                await HandleWebSocketAsync(context).ConfigureAwait(false);
                return;
            }

            if (string.Equals(normalizedPath, "/api/state", StringComparison.OrdinalIgnoreCase))
            {
                if (!HttpMethods.IsGet(context.Request.Method))
                {
                    await WriteTextResponseAsync(context.Response, StatusCodes.Status405MethodNotAllowed, "Method not allowed.").ConfigureAwait(false);
                    return;
                }

                await HandleApiStateAsync(context.Response).ConfigureAwait(false);
                return;
            }

            if (string.Equals(normalizedPath, "/api/source", StringComparison.OrdinalIgnoreCase))
            {
                if (!HttpMethods.IsGet(context.Request.Method))
                {
                    await WriteTextResponseAsync(context.Response, StatusCodes.Status405MethodNotAllowed, "Method not allowed.").ConfigureAwait(false);
                    return;
                }

                await HandleApiSourceAsync(context.Request, context.Response).ConfigureAwait(false);
                return;
            }

            if (HttpMethods.IsOptions(context.Request.Method) &&
                normalizedPath.StartsWith("/api/", StringComparison.OrdinalIgnoreCase))
            {
                SetCorsHeaders(context.Response);
                context.Response.StatusCode = StatusCodes.Status204NoContent;
                return;
            }

            if (string.Equals(normalizedPath, "/api/server-info", StringComparison.OrdinalIgnoreCase))
            {
                if (!HttpMethods.IsGet(context.Request.Method))
                {
                    await WriteTextResponseAsync(context.Response, StatusCodes.Status405MethodNotAllowed, "Method not allowed.").ConfigureAwait(false);
                    return;
                }

                await HandleApiServerInfoAsync(context.Response).ConfigureAwait(false);
                return;
            }

            if (string.Equals(normalizedPath, "/api/ollama/config", StringComparison.OrdinalIgnoreCase))
            {
                if (!HttpMethods.IsGet(context.Request.Method))
                {
                    await WriteJsonErrorAsync(context.Response, StatusCodes.Status405MethodNotAllowed, "Method not allowed. Use GET.").ConfigureAwait(false);
                    return;
                }

                await HandleApiOllamaConfigAsync(context.Response).ConfigureAwait(false);
                return;
            }

            if (string.Equals(normalizedPath, "/api/ollama/tags", StringComparison.OrdinalIgnoreCase))
            {
                if (!HttpMethods.IsGet(context.Request.Method))
                {
                    await WriteJsonErrorAsync(context.Response, StatusCodes.Status405MethodNotAllowed, "Method not allowed. Use GET.").ConfigureAwait(false);
                    return;
                }

                await HandleApiOllamaTagsAsync(context.Response, context.RequestAborted).ConfigureAwait(false);
                return;
            }

            if (string.Equals(normalizedPath, "/api/ollama/generate", StringComparison.OrdinalIgnoreCase))
            {
                if (!HttpMethods.IsPost(context.Request.Method))
                {
                    await WriteJsonErrorAsync(context.Response, StatusCodes.Status405MethodNotAllowed, "Method not allowed. Use POST.").ConfigureAwait(false);
                    return;
                }

                await HandleApiOllamaGenerateAsync(context.Request, context.Response, context.RequestAborted).ConfigureAwait(false);
                return;
            }

            if (string.Equals(normalizedPath, "/api/ollama/chat", StringComparison.OrdinalIgnoreCase))
            {
                if (!HttpMethods.IsPost(context.Request.Method))
                {
                    await WriteJsonErrorAsync(context.Response, StatusCodes.Status405MethodNotAllowed, "Method not allowed. Use POST.").ConfigureAwait(false);
                    return;
                }

                await HandleApiOllamaChatAsync(context.Request, context.Response, context.RequestAborted).ConfigureAwait(false);
                return;
            }

            await HandleStaticFileAsync(context.Request, context.Response, rawPath).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 用戶端主動中斷連線
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // 用戶端連線中斷
        }
        catch (Exception ex)
        {
            Log($"處理請求異常：{ex.Message}");
            if (!context.Response.HasStarted)
            {
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            }
        }
    }

    private async Task HandleApiServerInfoAsync(HttpResponse response)
    {
        var info = new
        {
            isRunning = IsRunning,
            httpPort = Port,
            httpsPort = HttpsPort,
            httpsEnabled = EnableHttps,
            allowRemoteConnections = AllowRemoteConnections,
            connectedClients = ConnectedClientCount,
            certificateThumbprint = CertificateThumbprint,
            urls = GetAccessibleUrls(),
            visionUrls = GetAccessibleUrls("vision.html"),
            ollamaUrls = GetAccessibleUrls("ollama.html"),
            ollamaBaseUrl = _ollamaClient.BaseUrl
        };

        string json = JsonSerializer.Serialize(info, JsonOptions);
        response.StatusCode = StatusCodes.Status200OK;
        response.ContentType = "application/json; charset=utf-8";
        response.Headers.CacheControl = "no-store";
        SetCorsHeaders(response);
        await response.WriteAsync(json, Encoding.UTF8).ConfigureAwait(false);
    }

    private async Task HandleApiOllamaConfigAsync(HttpResponse response)
    {
        var payload = new
        {
            baseUrl = _ollamaClient.BaseUrl,
            defaultModel = OllamaClient.DefaultModel,
            timeoutSeconds = (int)_ollamaClient.Timeout.TotalSeconds,
            endpoints = new[]
            {
                new { method = "GET", path = "/api/ollama/tags", upstream = "/api/tags" },
                new { method = "POST", path = "/api/ollama/generate", upstream = "/api/generate" },
                new { method = "POST", path = "/api/ollama/chat", upstream = "/api/chat" }
            }
        };

        string json = JsonSerializer.Serialize(payload, JsonOptions);
        response.StatusCode = StatusCodes.Status200OK;
        response.ContentType = "application/json; charset=utf-8";
        response.Headers.CacheControl = "no-store";
        SetCorsHeaders(response);
        await response.WriteAsync(json, Encoding.UTF8).ConfigureAwait(false);
    }

    private async Task HandleApiOllamaTagsAsync(HttpResponse response, CancellationToken ct)
    {
        OllamaApiResult result = await _ollamaClient.GetTagsRawAsync(ct).ConfigureAwait(false);
        await WriteOllamaResultAsync(response, result).ConfigureAwait(false);
    }

    private async Task HandleApiOllamaGenerateAsync(HttpRequest request, HttpResponse response, CancellationToken ct)
    {
        var (ok, body, errorCode, errorMessage) = await ReadBoundedBodyAsync(request, ct).ConfigureAwait(false);
        if (!ok)
        {
            await WriteJsonErrorAsync(response, errorCode, errorMessage!).ConfigureAwait(false);
            return;
        }

        if (!TryNormalizeGenerateRequest(body!, out string? normalizedJson, out string? validationError))
        {
            await WriteJsonErrorAsync(response, StatusCodes.Status400BadRequest, validationError!).ConfigureAwait(false);
            return;
        }

        OllamaApiResult result = await _ollamaClient.PostJsonAsync("/api/generate", normalizedJson!, ct).ConfigureAwait(false);
        await WriteOllamaResultAsync(response, result).ConfigureAwait(false);
    }

    private async Task HandleApiOllamaChatAsync(HttpRequest request, HttpResponse response, CancellationToken ct)
    {
        var (ok, body, errorCode, errorMessage) = await ReadBoundedBodyAsync(request, ct).ConfigureAwait(false);
        if (!ok)
        {
            await WriteJsonErrorAsync(response, errorCode, errorMessage!).ConfigureAwait(false);
            return;
        }

        if (!TryNormalizeChatRequest(body!, out string? normalizedJson, out string? validationError))
        {
            await WriteJsonErrorAsync(response, StatusCodes.Status400BadRequest, validationError!).ConfigureAwait(false);
            return;
        }

        OllamaApiResult result = await _ollamaClient.PostJsonAsync("/api/chat", normalizedJson!, ct).ConfigureAwait(false);
        await WriteOllamaResultAsync(response, result).ConfigureAwait(false);
    }

    private static async Task<(bool Ok, string? Body, int ErrorCode, string? ErrorMessage)> ReadBoundedBodyAsync(
        HttpRequest request,
        CancellationToken ct)
    {
        if (request.ContentLength is > MaxApiRequestBodyBytes)
        {
            return (false, null, StatusCodes.Status413PayloadTooLarge, $"請求內容超過上限（{MaxApiRequestBodyBytes / 1024} KB）。");
        }

        using var ms = new MemoryStream();
        byte[] buffer = new byte[8192];
        int totalRead = 0;

        while (true)
        {
            int read = await request.Body.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            totalRead += read;
            if (totalRead > MaxApiRequestBodyBytes)
            {
                return (false, null, StatusCodes.Status413PayloadTooLarge, $"請求內容超過上限（{MaxApiRequestBodyBytes / 1024} KB）。");
            }

            ms.Write(buffer, 0, read);
        }

        string body = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
        if (string.IsNullOrWhiteSpace(body))
        {
            return (false, null, StatusCodes.Status400BadRequest, "請求內容不可為空白 JSON。");
        }

        return (true, body, StatusCodes.Status200OK, null);
    }

    private static bool TryNormalizeGenerateRequest(string rawJson, out string? normalizedJson, out string? error)
    {
        normalizedJson = null;
        error = null;

        if (!TryParseOllamaBaseObject(rawJson, out JsonObject? obj, out error))
        {
            return false;
        }

        if (!TryGetCaseInsensitiveProperty(obj!, "prompt", out string? promptKey, out JsonNode? promptNode) ||
            promptNode is not JsonValue pv ||
            !pv.TryGetValue(out string? prompt) ||
            string.IsNullOrWhiteSpace(prompt))
        {
            error = "請提供非空白的 prompt 字串欄位。";
            return false;
        }

        _ = promptKey;
        normalizedJson = obj!.ToJsonString(OllamaClient.JsonOptions);
        return true;
    }

    private static bool TryNormalizeChatRequest(string rawJson, out string? normalizedJson, out string? error)
    {
        normalizedJson = null;
        error = null;

        if (!TryParseOllamaBaseObject(rawJson, out JsonObject? obj, out error))
        {
            return false;
        }

        if (!TryGetCaseInsensitiveProperty(obj!, "messages", out _, out JsonNode? messagesNode) ||
            messagesNode is not JsonArray messages ||
            messages.Count == 0)
        {
            error = "請提供非空的 messages 陣列（例如 system / user 訊息）。";
            return false;
        }

        foreach (JsonNode? item in messages)
        {
            if (item is not JsonObject msgObj ||
                !TryGetCaseInsensitiveProperty(msgObj, "role", out _, out JsonNode? roleNode) ||
                roleNode is not JsonValue rv || !rv.TryGetValue(out string? role) || string.IsNullOrWhiteSpace(role) ||
                !TryGetCaseInsensitiveProperty(msgObj, "content", out _, out JsonNode? contentNode) ||
                contentNode is not JsonValue cv || !cv.TryGetValue(out string? content) || content is null)
            {
                error = "messages 中每筆項目必須包含 role 與 content 字串欄位。";
                return false;
            }
        }

        normalizedJson = obj!.ToJsonString(OllamaClient.JsonOptions);
        return true;
    }

    private static bool TryParseOllamaBaseObject(string rawJson, out JsonObject? obj, out string? error)
    {
        obj = null;
        error = null;

        JsonNode? parsed;
        try
        {
            parsed = JsonNode.Parse(rawJson);
        }
        catch (JsonException ex)
        {
            error = $"JSON 格式錯誤：{ex.Message}";
            return false;
        }

        if (parsed is not JsonObject jsonObj)
        {
            error = "請求主體必須為 JSON 物件。";
            return false;
        }

        if (TryGetCaseInsensitiveProperty(jsonObj, "stream", out string? streamKey, out JsonNode? streamNode))
        {
            if (streamNode is JsonValue sv && sv.TryGetValue(out bool streamFlag))
            {
                if (streamFlag)
                {
                    error = "目前 RESTful API 代理僅支援非串流 JSON 回應，請設定 \"stream\": false。";
                    return false;
                }
            }
            else if (streamNode is not null)
            {
                error = "stream 欄位必須為布林值（false）。";
                return false;
            }
            else
            {
                jsonObj[streamKey!] = false;
            }
        }
        else
        {
            jsonObj["stream"] = false;
        }

        if (TryGetCaseInsensitiveProperty(jsonObj, "model", out string? modelKey, out JsonNode? modelNode))
        {
            if (modelNode is null ||
                (modelNode is JsonValue mv && mv.TryGetValue(out string? modelText) && string.IsNullOrWhiteSpace(modelText)))
            {
                jsonObj[modelKey!] = OllamaClient.DefaultModel;
            }
        }
        else
        {
            jsonObj["model"] = OllamaClient.DefaultModel;
        }

        obj = jsonObj;
        return true;
    }

    private static bool TryGetCaseInsensitiveProperty(JsonObject obj, string name, out string? actualKey, out JsonNode? value)
    {
        foreach (KeyValuePair<string, JsonNode?> kvp in obj)
        {
            if (string.Equals(kvp.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                actualKey = kvp.Key;
                value = kvp.Value;
                return true;
            }
        }

        actualKey = null;
        value = null;
        return false;
    }

    private static void SetCorsHeaders(HttpResponse response)
    {
        response.Headers.AccessControlAllowOrigin = "*";
        response.Headers.AccessControlAllowMethods = "GET, POST, PUT, DELETE, OPTIONS";
        response.Headers.AccessControlAllowHeaders = "Content-Type, Authorization";
    }

    private static async Task WriteOllamaResultAsync(HttpResponse response, OllamaApiResult result)
    {
        response.StatusCode = result.StatusCode;
        response.ContentType = string.IsNullOrWhiteSpace(result.ContentType)
            ? "application/json; charset=utf-8"
            : result.ContentType;
        response.Headers.CacheControl = "no-store";
        SetCorsHeaders(response);
        await response.WriteAsync(result.RawBody, Encoding.UTF8).ConfigureAwait(false);
    }

    private static async Task WriteJsonErrorAsync(HttpResponse response, int statusCode, string message)
    {
        string json = JsonSerializer.Serialize(new { error = message }, new JsonSerializerOptions
        {
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
        response.StatusCode = statusCode;
        response.ContentType = "application/json; charset=utf-8";
        response.Headers.CacheControl = "no-store";
        SetCorsHeaders(response);
        await response.WriteAsync(json, Encoding.UTF8).ConfigureAwait(false);
    }

    private async Task HandleApiSourceAsync(HttpRequest request, HttpResponse response)
    {
        string requested = request.Query["file"].ToString();
        if (string.IsNullOrWhiteSpace(requested))
        {
            requested = "Station2Controller.cs";
        }

        string? filePath = requested switch
        {
            "Station2Controller.cs" => Station2Controller.ControllerSourceFilePath,
            "app.js" => Path.Combine(_webRootFullPath, "app.js"),
            _ => null
        };

        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            await WriteTextResponseAsync(response, StatusCodes.Status404NotFound, "Source file not found.").ConfigureAwait(false);
            return;
        }

        string content = await File.ReadAllTextAsync(filePath, Encoding.UTF8).ConfigureAwait(false);
        response.StatusCode = StatusCodes.Status200OK;
        response.ContentType = "text/plain; charset=utf-8";
        response.Headers.CacheControl = "no-store";
        response.Headers.AccessControlAllowOrigin = "*";
        await response.WriteAsync(content, Encoding.UTF8).ConfigureAwait(false);
    }

    private async Task HandleApiStateAsync(HttpResponse response)
    {
        string json = GetLatestStateJson();
        response.StatusCode = StatusCodes.Status200OK;
        response.ContentType = "application/json; charset=utf-8";
        response.Headers.CacheControl = "no-store";
        response.Headers.AccessControlAllowOrigin = "*";
        await response.WriteAsync(json, Encoding.UTF8).ConfigureAwait(false);
    }

    private async Task HandleStaticFileAsync(HttpRequest request, HttpResponse response, string rawPath)
    {
        if (!HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method))
        {
            await WriteTextResponseAsync(response, StatusCodes.Status405MethodNotAllowed, "Method not allowed.").ConfigureAwait(false);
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
            await WriteTextResponseAsync(response, StatusCodes.Status403Forbidden, "Forbidden.").ConfigureAwait(false);
            return;
        }

        if (!File.Exists(candidatePath))
        {
            await WriteTextResponseAsync(response, StatusCodes.Status404NotFound, "Not found.").ConfigureAwait(false);
            return;
        }

        string ext = Path.GetExtension(candidatePath);
        string contentType = MimeTypes.TryGetValue(ext, out string? mime)
            ? mime
            : "application/octet-stream";

        byte[] content = await File.ReadAllBytesAsync(candidatePath).ConfigureAwait(false);
        response.StatusCode = StatusCodes.Status200OK;
        response.ContentType = contentType;
        response.Headers.CacheControl = "no-cache";
        response.ContentLength = content.Length;

        if (HttpMethods.IsGet(request.Method))
        {
            await response.Body.WriteAsync(content).ConfigureAwait(false);
        }
    }

    private async Task HandleWebSocketAsync(HttpContext context)
    {
        WebSocket socket = await context.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
        Guid clientId = Guid.NewGuid();
        var client = new WebSocketClient(socket);
        _clients[clientId] = client;
        StatusChanged?.Invoke();

        try
        {
            byte[] initialBytes = Encoding.UTF8.GetBytes(GetLatestStateJson());
            await SendToClientSafeAsync(clientId, client, initialBytes, context.RequestAborted).ConfigureAwait(false);

            await ReceiveLoopAsync(clientId, client, context.RequestAborted).ConfigureAwait(false);
        }
        finally
        {
            if (_clients.TryRemove(clientId, out WebSocketClient? removed))
            {
                removed.Dispose();
                StatusChanged?.Invoke();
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
            StatusChanged?.Invoke();
        }
    }

    private static void ValidatePorts(int httpPort, int httpsPort, bool enableHttps)
    {
        if (httpPort is <= 0 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(httpPort));
        }

        if (enableHttps)
        {
            if (httpsPort is <= 0 or > 65535)
            {
                throw new ArgumentOutOfRangeException(nameof(httpsPort));
            }

            if (httpPort == httpsPort)
            {
                throw new ArgumentException("HTTP 與 HTTPS 埠號不可相同。", nameof(httpsPort));
            }
        }
    }

    private static async Task WriteTextResponseAsync(HttpResponse response, int statusCode, string message)
    {
        response.StatusCode = statusCode;
        response.ContentType = "text/plain; charset=utf-8";
        await response.WriteAsync(message, Encoding.UTF8).ConfigureAwait(false);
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
        if (_ownsOllamaClient)
        {
            _ollamaClient.Dispose();
        }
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
