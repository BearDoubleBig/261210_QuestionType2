using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using FX3UMonitor.DigitalTwin;
using FX3UMonitor.Ollama;

namespace FX3UMonitor.Tests;

public sealed class OllamaApiTests
{
    private static int GetFreePort()
    {
        using var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        int port = ((IPEndPoint)tcp.LocalEndpoint).Port;
        tcp.Stop();
        return port;
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, string?, HttpResponseMessage> handler)
        : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string? body = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);
            return handler(request, body);
        }
    }

    private static HttpResponseMessage JsonResponse(HttpStatusCode code, string json)
    {
        return new HttpResponseMessage(code)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
    }

    [Fact]
    public async Task OllamaClient_GetTags_Generate_Chat_AndGenericVerbs_WorkCorrectly()
    {
        var recorded = new List<(string Method, string Path, string? Body)>();
        using var handler = new StubHttpMessageHandler((req, body) =>
        {
            recorded.Add((req.Method.Method, req.RequestUri!.AbsolutePath, body));

            return (req.Method.Method, req.RequestUri.AbsolutePath) switch
            {
                ("GET", "/api/tags") => JsonResponse(HttpStatusCode.OK, """
                    {
                      "models": [
                        { "name": "gemma4:e4b", "model": "gemma4:e4b", "size": 5200000000 }
                      ]
                    }
                    """),
                ("POST", "/api/generate") => JsonResponse(HttpStatusCode.OK, """
                    {
                      "model": "gemma4:e4b",
                      "created_at": "2026-12-29T00:00:00Z",
                      "response": "五股位於新北市西北側，是工業與觀音山門戶重鎮。",
                      "done": true,
                      "eval_count": 18
                    }
                    """),
                ("POST", "/api/chat") => JsonResponse(HttpStatusCode.OK, """
                    {
                      "model": "gemma4:e4b",
                      "created_at": "2026-12-29T00:00:00Z",
                      "message": { "role": "assistant", "content": "五股以五股工業區與觀音山聞名。" },
                      "done": true,
                      "eval_count": 14
                    }
                    """),
                ("PUT", "/api/custom") => JsonResponse(HttpStatusCode.OK, """{"updated":true}"""),
                ("DELETE", "/api/delete") => JsonResponse(HttpStatusCode.OK, """{"deleted":true}"""),
                _ => JsonResponse(HttpStatusCode.NotFound, """{"error":"not found"}""")
            };
        });

        using var client = new OllamaClient("http://127.0.0.1:11434", messageHandler: handler);

        OllamaTagsResponse tags = await client.GetTagsAsync();
        Assert.Single(tags.Models);
        Assert.Equal("gemma4:e4b", tags.Models[0].Name);

        OllamaGenerateResponse gen = await client.GenerateAsync(new OllamaGenerateRequest(
            Model: "gemma4:e4b",
            Prompt: "一句話介紹五股",
            Stream: false));
        Assert.True(gen.Done);
        Assert.Contains("五股", gen.Response);
        Assert.Equal(18, gen.EvalCount);

        OllamaChatResponse chat = await client.ChatAsync(new OllamaChatRequest(
            Model: "gemma4:e4b",
            Messages:
            [
                new OllamaChatMessage("system", "請用繁體中文簡潔回答"),
                new OllamaChatMessage("user", "一句話介紹五股")
            ],
            Stream: false));
        Assert.True(chat.Done);
        Assert.Equal("assistant", chat.Message?.Role);
        Assert.Contains("五股", chat.Message?.Content);

        OllamaApiResult putResult = await client.PutJsonAsync("/api/custom", """{"k":"v"}""");
        Assert.True(putResult.IsSuccess);

        OllamaApiResult delResult = await client.DeleteAsync("/api/delete");
        Assert.True(delResult.IsSuccess);

        Assert.Equal(("GET", "/api/tags"), (recorded[0].Method, recorded[0].Path));
        Assert.Equal(("POST", "/api/generate"), (recorded[1].Method, recorded[1].Path));
        Assert.Equal(("POST", "/api/chat"), (recorded[2].Method, recorded[2].Path));
        Assert.Equal(("PUT", "/api/custom"), (recorded[3].Method, recorded[3].Path));
        Assert.Equal(("DELETE", "/api/delete"), (recorded[4].Method, recorded[4].Path));

        using JsonDocument genReqDoc = JsonDocument.Parse(recorded[1].Body!);
        Assert.Equal("gemma4:e4b", genReqDoc.RootElement.GetProperty("model").GetString());
        Assert.Equal("一句話介紹五股", genReqDoc.RootElement.GetProperty("prompt").GetString());
        Assert.False(genReqDoc.RootElement.GetProperty("stream").GetBoolean());

        using JsonDocument chatReqDoc = JsonDocument.Parse(recorded[2].Body!);
        Assert.Equal("gemma4:e4b", chatReqDoc.RootElement.GetProperty("model").GetString());
        Assert.Equal(2, chatReqDoc.RootElement.GetProperty("messages").GetArrayLength());
        Assert.Equal("system", chatReqDoc.RootElement.GetProperty("messages")[0].GetProperty("role").GetString());
        Assert.Equal("user", chatReqDoc.RootElement.GetProperty("messages")[1].GetProperty("role").GetString());
        Assert.False(chatReqDoc.RootElement.GetProperty("stream").GetBoolean());
    }

    [Fact]
    public async Task OllamaClient_ValidatesUrls_AndMapsErrors()
    {
        Assert.Throws<ArgumentException>(() => new OllamaClient("ftp://127.0.0.1:11434"));

        using var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/error")
            {
                return JsonResponse(HttpStatusCode.NotFound, """{"error":"model 'unknown' not found"}""");
            }
            throw new HttpRequestException("Connection refused");
        });

        using var client = new OllamaClient("http://127.0.0.1:11434", messageHandler: handler);

        await Assert.ThrowsAsync<ArgumentException>(() => client.GetAsync("http://evil.example/api/tags"));
        await Assert.ThrowsAsync<ArgumentException>(() => client.GetAsync("//evil.example/api/tags"));

        OllamaApiResult notFound = await client.GetAsync("/api/error");
        Assert.False(notFound.IsSuccess);
        Assert.Equal(404, notFound.StatusCode);
        Assert.Contains("unknown", notFound.ErrorMessage);

        OllamaApiResult unreachable = await client.GetTagsRawAsync();
        Assert.False(unreachable.IsSuccess);
        Assert.Equal(502, unreachable.StatusCode);
    }

    [Fact]
    public async Task BridgeServer_OllamaRestEndpoints_ProxyValidateAndSupportCors()
    {
        string? lastUpstreamGenerateBody = null;
        string? lastUpstreamChatBody = null;

        using var handler = new StubHttpMessageHandler((req, body) =>
        {
            return (req.Method.Method, req.RequestUri!.AbsolutePath) switch
            {
                ("GET", "/api/tags") => JsonResponse(HttpStatusCode.OK, """{"models":[{"name":"gemma4:e4b"}]}"""),
                ("POST", "/api/generate") => ReturnAndCapture(body, out lastUpstreamGenerateBody, """{"model":"gemma4:e4b","response":"五股是新北重鎮。","done":true}"""),
                ("POST", "/api/chat") => ReturnAndCapture(body, out lastUpstreamChatBody, """{"model":"gemma4:e4b","message":{"role":"assistant","content":"五股是觀音山門戶。"},"done":true}"""),
                _ => JsonResponse(HttpStatusCode.NotFound, """{"error":"not found"}""")
            };
        });

        static HttpResponseMessage ReturnAndCapture(string? body, out string? target, string responseJson)
        {
            target = body;
            return JsonResponse(HttpStatusCode.OK, responseJson);
        }

        int port = GetFreePort();
        using var ollamaClient = new OllamaClient("http://127.0.0.1:11434", messageHandler: handler);
        using var server = new DigitalTwinBridgeServer(port: port, ollamaClient: ollamaClient);
        server.Start();

        using var http = new HttpClient { BaseAddress = new Uri(server.BaseUrl) };

        // OPTIONS CORS preflight
        using var optionsReq = new HttpRequestMessage(HttpMethod.Options, "/api/ollama/generate");
        using HttpResponseMessage optionsResp = await http.SendAsync(optionsReq);
        Assert.Equal(HttpStatusCode.NoContent, optionsResp.StatusCode);
        Assert.Contains("POST", optionsResp.Headers.GetValues("Access-Control-Allow-Methods").Single());

        // GET /api/ollama/config & /api/server-info
        using HttpResponseMessage cfgResp = await http.GetAsync("/api/ollama/config");
        Assert.Equal(HttpStatusCode.OK, cfgResp.StatusCode);
        using (JsonDocument doc = JsonDocument.Parse(await cfgResp.Content.ReadAsStringAsync()))
        {
            Assert.Equal("http://127.0.0.1:11434", doc.RootElement.GetProperty("baseUrl").GetString());
            Assert.Equal("gemma4:e4b", doc.RootElement.GetProperty("defaultModel").GetString());
        }

        using HttpResponseMessage infoResp = await http.GetAsync("/api/server-info");
        Assert.Equal(HttpStatusCode.OK, infoResp.StatusCode);
        using (JsonDocument doc = JsonDocument.Parse(await infoResp.Content.ReadAsStringAsync()))
        {
            Assert.Equal("http://127.0.0.1:11434", doc.RootElement.GetProperty("ollamaBaseUrl").GetString());
        }

        // GET /api/ollama/tags
        using HttpResponseMessage tagsResp = await http.GetAsync("/api/ollama/tags");
        Assert.Equal(HttpStatusCode.OK, tagsResp.StatusCode);
        Assert.Contains("gemma4:e4b", await tagsResp.Content.ReadAsStringAsync());

        // Method checks -> 405
        using HttpResponseMessage tagsPostResp = await http.PostAsync("/api/ollama/tags", new StringContent("{}", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.MethodNotAllowed, tagsPostResp.StatusCode);
        using HttpResponseMessage genGetResp = await http.GetAsync("/api/ollama/generate");
        Assert.Equal(HttpStatusCode.MethodNotAllowed, genGetResp.StatusCode);
        using HttpResponseMessage chatGetResp = await http.GetAsync("/api/ollama/chat");
        Assert.Equal(HttpStatusCode.MethodNotAllowed, chatGetResp.StatusCode);

        // Validation checks -> 400
        using HttpResponseMessage streamTrueResp = await http.PostAsync(
            "/api/ollama/generate",
            new StringContent("""{"model":"gemma4:e4b","prompt":"hi","stream":true}""", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, streamTrueResp.StatusCode);

        using HttpResponseMessage missingPromptResp = await http.PostAsync(
            "/api/ollama/generate",
            new StringContent("""{"model":"gemma4:e4b"}""", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, missingPromptResp.StatusCode);

        using HttpResponseMessage emptyMessagesResp = await http.PostAsync(
            "/api/ollama/chat",
            new StringContent("""{"model":"gemma4:e4b","messages":[]}""", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, emptyMessagesResp.StatusCode);

        // Valid POST /api/ollama/generate (omitting model & stream defaults them)
        using HttpResponseMessage genResp = await http.PostAsync(
            "/api/ollama/generate",
            new StringContent("""{"prompt":"一句話介紹五股"}""", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, genResp.StatusCode);
        Assert.Contains("五股是新北重鎮", await genResp.Content.ReadAsStringAsync());
        using (JsonDocument sentDoc = JsonDocument.Parse(lastUpstreamGenerateBody!))
        {
            Assert.Equal("gemma4:e4b", sentDoc.RootElement.GetProperty("model").GetString());
            Assert.False(sentDoc.RootElement.GetProperty("stream").GetBoolean());
        }

        // Valid POST /api/ollama/chat
        using HttpResponseMessage chatResp = await http.PostAsync(
            "/api/ollama/chat",
            new StringContent("""{"model":"gemma4:e4b","messages":[{"role":"system","content":"簡短回答"},{"role":"user","content":"一句話介紹五股"}],"stream":false}""", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, chatResp.StatusCode);
        Assert.Contains("觀音山門戶", await chatResp.Content.ReadAsStringAsync());
        using (JsonDocument sentDoc = JsonDocument.Parse(lastUpstreamChatBody!))
        {
            Assert.Equal(2, sentDoc.RootElement.GetProperty("messages").GetArrayLength());
            Assert.False(sentDoc.RootElement.GetProperty("stream").GetBoolean());
        }
    }
}
