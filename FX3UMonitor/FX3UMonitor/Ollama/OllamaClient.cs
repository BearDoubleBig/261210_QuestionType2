using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FX3UMonitor.Ollama;

public sealed record OllamaModelDetails(
    [property: JsonPropertyName("parent_model")] string? ParentModel = null,
    [property: JsonPropertyName("format")] string? Format = null,
    [property: JsonPropertyName("family")] string? Family = null,
    [property: JsonPropertyName("parameter_size")] string? ParameterSize = null,
    [property: JsonPropertyName("quantization_level")] string? QuantizationLevel = null);

public sealed record OllamaTagModel(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("model")] string? Model = null,
    [property: JsonPropertyName("modified_at")] string? ModifiedAt = null,
    [property: JsonPropertyName("size")] long? Size = null,
    [property: JsonPropertyName("digest")] string? Digest = null,
    [property: JsonPropertyName("details")] OllamaModelDetails? Details = null);

public sealed record OllamaTagsResponse(
    [property: JsonPropertyName("models")] List<OllamaTagModel> Models);

public sealed record OllamaGenerateRequest(
    [property: JsonPropertyName("model")] string Model,
    [property: JsonPropertyName("prompt")] string Prompt,
    [property: JsonPropertyName("stream")] bool Stream = false,
    [property: JsonPropertyName("system")] string? System = null,
    [property: JsonPropertyName("options")] Dictionary<string, object>? Options = null);

public sealed record OllamaGenerateResponse(
    [property: JsonPropertyName("model")] string? Model,
    [property: JsonPropertyName("created_at")] string? CreatedAt,
    [property: JsonPropertyName("response")] string? Response,
    [property: JsonPropertyName("done")] bool Done,
    [property: JsonPropertyName("done_reason")] string? DoneReason = null,
    [property: JsonPropertyName("total_duration")] long? TotalDuration = null,
    [property: JsonPropertyName("load_duration")] long? LoadDuration = null,
    [property: JsonPropertyName("prompt_eval_count")] int? PromptEvalCount = null,
    [property: JsonPropertyName("eval_count")] int? EvalCount = null);

public sealed record OllamaChatMessage(
    [property: JsonPropertyName("role")] string Role,
    [property: JsonPropertyName("content")] string Content);

public sealed record OllamaChatRequest(
    [property: JsonPropertyName("model")] string Model,
    [property: JsonPropertyName("messages")] IReadOnlyList<OllamaChatMessage> Messages,
    [property: JsonPropertyName("stream")] bool Stream = false,
    [property: JsonPropertyName("options")] Dictionary<string, object>? Options = null);

public sealed record OllamaChatResponse(
    [property: JsonPropertyName("model")] string? Model,
    [property: JsonPropertyName("created_at")] string? CreatedAt,
    [property: JsonPropertyName("message")] OllamaChatMessage? Message,
    [property: JsonPropertyName("done")] bool Done,
    [property: JsonPropertyName("done_reason")] string? DoneReason = null,
    [property: JsonPropertyName("total_duration")] long? TotalDuration = null,
    [property: JsonPropertyName("load_duration")] long? LoadDuration = null,
    [property: JsonPropertyName("prompt_eval_count")] int? PromptEvalCount = null,
    [property: JsonPropertyName("eval_count")] int? EvalCount = null);

public sealed record OllamaApiResult(
    bool IsSuccess,
    int StatusCode,
    string ContentType,
    string RawBody,
    string? ErrorMessage = null);

/// <summary>
/// 呼叫本機或區網 Ollama RESTful API 的非同步用戶端。
/// 支援通用 GET / POST / PUT / DELETE 請求，以及 GET /api/tags、POST /api/generate、POST /api/chat。
/// </summary>
public sealed class OllamaClient : IDisposable
{
    public const string DefaultBaseUrl = "http://127.0.0.1:11434";
    public const string DefaultModel = "gemma4:e4b";
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(120);

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false
    };

    private readonly HttpClient _httpClient;
    private readonly object _urlSync = new();
    private Uri _baseUri;
    private bool _disposed;

    public string BaseUrl
    {
        get
        {
            lock (_urlSync)
            {
                return _baseUri.AbsoluteUri.TrimEnd('/');
            }
        }
    }

    public TimeSpan Timeout => _httpClient.Timeout;

    public event Action<string>? ApiLogged;

    public OllamaClient(
        string? baseUrl = null,
        TimeSpan? timeout = null,
        HttpMessageHandler? messageHandler = null)
    {
        _baseUri = ParseAndValidateBaseUrl(string.IsNullOrWhiteSpace(baseUrl) ? DefaultBaseUrl : baseUrl);
        _httpClient = messageHandler is null
            ? new HttpClient()
            : new HttpClient(messageHandler);
        _httpClient.Timeout = timeout ?? DefaultTimeout;
        _httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    /// <summary>
    /// 更新 Ollama 伺服器位址（僅允許 http / https）。
    /// </summary>
    public void SetBaseUrl(string baseUrl)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Uri validated = ParseAndValidateBaseUrl(baseUrl);
        lock (_urlSync)
        {
            _baseUri = validated;
        }
        Log($"Ollama Base URL 已更新為 {BaseUrl}");
    }

    public Task<OllamaApiResult> GetAsync(string relativePath, CancellationToken cancellationToken = default)
        => SendAsync(HttpMethod.Get, relativePath, jsonBody: null, cancellationToken);

    public Task<OllamaApiResult> PostJsonAsync(string relativePath, string jsonBody, CancellationToken cancellationToken = default)
        => SendAsync(HttpMethod.Post, relativePath, jsonBody, cancellationToken);

    public Task<OllamaApiResult> PutJsonAsync(string relativePath, string jsonBody, CancellationToken cancellationToken = default)
        => SendAsync(HttpMethod.Put, relativePath, jsonBody, cancellationToken);

    public Task<OllamaApiResult> DeleteAsync(string relativePath, CancellationToken cancellationToken = default)
        => SendAsync(HttpMethod.Delete, relativePath, jsonBody: null, cancellationToken);

    /// <summary>
    /// 通用 RESTful API 呼叫方法（支援 GET / POST / PUT / DELETE 等 HTTP 方法）。
    /// </summary>
    public async Task<OllamaApiResult> SendAsync(
        HttpMethod method,
        string relativePath,
        string? jsonBody = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(method);

        Uri targetUri = BuildTargetUri(relativePath);
        using var request = new HttpRequestMessage(method, targetUri);

        if (jsonBody is not null && method != HttpMethod.Get && method != HttpMethod.Head)
        {
            request.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
        }

        try
        {
            Log($"TX {method.Method} {targetUri}");
            using HttpResponseMessage response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            string contentType = response.Content.Headers.ContentType?.ToString() ?? "application/json; charset=utf-8";
            int statusCode = (int)response.StatusCode;

            if (response.IsSuccessStatusCode)
            {
                Log($"RX {statusCode} {method.Method} {targetUri.PathAndQuery} ({body.Length} chars)");
                return new OllamaApiResult(true, statusCode, contentType, body);
            }

            string errorDetail = ExtractErrorMessage(body) ?? $"Ollama 回傳錯誤狀態碼 HTTP {statusCode}";
            Log($"RX {statusCode} {method.Method} {targetUri.PathAndQuery} 錯誤：{errorDetail}");
            return new OllamaApiResult(false, statusCode, contentType, body, errorDetail);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (TaskCanceledException ex)
        {
            string message = $"連線 Ollama 逾時（{_httpClient.Timeout.TotalSeconds:0} 秒）：{targetUri}";
            Log($"ERR {message} ({ex.Message})");
            return CreateErrorResult((int)HttpStatusCode.GatewayTimeout, message);
        }
        catch (HttpRequestException ex)
        {
            string message = $"無法連線至 Ollama ({BaseUrl})：{ex.Message}";
            Log($"ERR {message}");
            return CreateErrorResult((int)HttpStatusCode.BadGateway, message);
        }
    }

    /// <summary>
    /// 呼叫 GET /api/tags 並回傳原始 JSON 回應結果。
    /// </summary>
    public Task<OllamaApiResult> GetTagsRawAsync(CancellationToken cancellationToken = default)
        => GetAsync("/api/tags", cancellationToken);

    /// <summary>
    /// 呼叫 GET /api/tags 並反序列化為強型別模型清單。
    /// </summary>
    public async Task<OllamaTagsResponse> GetTagsAsync(CancellationToken cancellationToken = default)
    {
        OllamaApiResult result = await GetTagsRawAsync(cancellationToken).ConfigureAwait(false);
        EnsureSuccess(result);
        return JsonSerializer.Deserialize<OllamaTagsResponse>(result.RawBody, JsonOptions)
               ?? new OllamaTagsResponse([]);
    }

    /// <summary>
    /// 呼叫 POST /api/generate 並回傳原始 JSON 回應結果。
    /// </summary>
    public Task<OllamaApiResult> GenerateRawAsync(OllamaGenerateRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Model))
        {
            throw new ArgumentException("模型名稱不可為空白。", nameof(request));
        }

        string json = JsonSerializer.Serialize(request, JsonOptions);
        return PostJsonAsync("/api/generate", json, cancellationToken);
    }

    /// <summary>
    /// 呼叫 POST /api/generate 並反序列化為強型別回應。
    /// </summary>
    public async Task<OllamaGenerateResponse> GenerateAsync(OllamaGenerateRequest request, CancellationToken cancellationToken = default)
    {
        OllamaApiResult result = await GenerateRawAsync(request, cancellationToken).ConfigureAwait(false);
        EnsureSuccess(result);
        return JsonSerializer.Deserialize<OllamaGenerateResponse>(result.RawBody, JsonOptions)
               ?? throw new InvalidOperationException("Ollama /api/generate 回傳空白內容。");
    }

    /// <summary>
    /// 呼叫 POST /api/chat 並回傳原始 JSON 回應結果。
    /// </summary>
    public Task<OllamaApiResult> ChatRawAsync(OllamaChatRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Model))
        {
            throw new ArgumentException("模型名稱不可為空白。", nameof(request));
        }

        if (request.Messages is null || request.Messages.Count == 0)
        {
            throw new ArgumentException("messages 不可為空陣列。", nameof(request));
        }

        string json = JsonSerializer.Serialize(request, JsonOptions);
        return PostJsonAsync("/api/chat", json, cancellationToken);
    }

    /// <summary>
    /// 呼叫 POST /api/chat 並反序列化為強型別回應。
    /// </summary>
    public async Task<OllamaChatResponse> ChatAsync(OllamaChatRequest request, CancellationToken cancellationToken = default)
    {
        OllamaApiResult result = await ChatRawAsync(request, cancellationToken).ConfigureAwait(false);
        EnsureSuccess(result);
        return JsonSerializer.Deserialize<OllamaChatResponse>(result.RawBody, JsonOptions)
               ?? throw new InvalidOperationException("Ollama /api/chat 回傳空白內容。");
    }

    public static string PrettyPrintJson(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(raw);
            return JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            });
        }
        catch (JsonException)
        {
            return raw;
        }
    }

    public static Uri ParseAndValidateBaseUrl(string baseUrl)
    {
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            throw new ArgumentException("Ollama Base URL 不可為空白。", nameof(baseUrl));
        }

        string trimmed = baseUrl.Trim().TrimEnd('/') + "/";
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException($"無效的 Ollama 位址（僅支援 http:// 或 https://）：{baseUrl}", nameof(baseUrl));
        }

        return uri;
    }

    private Uri BuildTargetUri(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            throw new ArgumentException("API 路徑不可為空白。", nameof(relativePath));
        }

        string trimmed = relativePath.Trim();
        if (trimmed.Contains("://", StringComparison.Ordinal) || trimmed.StartsWith("//", StringComparison.Ordinal))
        {
            throw new ArgumentException("僅允許相對 API 路徑（例如 /api/tags），不允許指定外部主機。", nameof(relativePath));
        }

        string normalized = trimmed.TrimStart('/');
        Uri baseUri;
        lock (_urlSync)
        {
            baseUri = _baseUri;
        }

        if (!Uri.TryCreate(baseUri, normalized, out Uri? target) ||
            !string.Equals(target.Scheme, baseUri.Scheme, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(target.Authority, baseUri.Authority, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"無效的 API 相對路徑：{relativePath}", nameof(relativePath));
        }

        return target;
    }

    private static OllamaApiResult CreateErrorResult(int statusCode, string errorMessage)
    {
        string json = JsonSerializer.Serialize(new { error = errorMessage }, new JsonSerializerOptions
        {
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
        return new OllamaApiResult(false, statusCode, "application/json; charset=utf-8", json, errorMessage);
    }

    private static string? ExtractErrorMessage(string rawBody)
    {
        if (string.IsNullOrWhiteSpace(rawBody))
        {
            return null;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(rawBody);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("error", out JsonElement errorEl) &&
                errorEl.ValueKind == JsonValueKind.String)
            {
                return errorEl.GetString();
            }
        }
        catch (JsonException)
        {
            // 忽略非 JSON 錯誤內容
        }

        return null;
    }

    private static void EnsureSuccess(OllamaApiResult result)
    {
        if (!result.IsSuccess)
        {
            throw new HttpRequestException(result.ErrorMessage ?? $"HTTP {result.StatusCode}", null, (HttpStatusCode)result.StatusCode);
        }
    }

    private void Log(string message)
    {
        ApiLogged?.Invoke(message);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _httpClient.Dispose();
    }
}
