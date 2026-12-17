using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using FX3UMonitor.DigitalTwin;
using FX3UMonitor.Plc;
using FX3UMonitor.Question2;

namespace FX3UMonitor.Tests;

public sealed class DigitalTwinBridgeTests
{
    private static int GetFreePort()
    {
        using var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        int port = ((IPEndPoint)tcp.LocalEndpoint).Port;
        tcp.Stop();
        return port;
    }

    private static async Task<string> ReceiveWebSocketTextAsync(ClientWebSocket ws, CancellationToken ct)
    {
        byte[] buffer = new byte[8192];
        using var ms = new MemoryStream();
        while (true)
        {
            WebSocketReceiveResult result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                throw new InvalidOperationException("WebSocket closed unexpectedly.");
            }

            ms.Write(buffer, 0, result.Count);
            if (result.EndOfMessage)
            {
                return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
            }
        }
    }

    [Fact]
    public async Task StateSnapshot_Serialization_MatchesExactSchema()
    {
        using var sim = new SimulatedFx3uPlcTransport { ActuatorDelayMs = 0 };
        sim.Connect();
        sim.PlaceWorkpiece(isRed: false, openingUp: false);

        using var ctrl = new Station2Controller();
        ctrl.AttachTransport(sim);
        ctrl.SetAuthority(ControlAuthority.PcTakeover);

        bool[] x = await sim.ReadXAsync();
        bool[] y = await sim.ReadYAsync();
        await ctrl.ProcessIoSnapshotAsync(new Station2IoSnapshot(x, y));

        DigitalTwinStateSnapshot state = DigitalTwinStateSnapshot.FromController(
            ctrl,
            connected: true,
            connectionLabel: sim.ConnectionLabel,
            isSimulated: true,
            currentX: x,
            currentY: y);

        string json = DigitalTwinBridgeServer.SerializeState(state);
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;

        Assert.Equal("state", root.GetProperty("type").GetString());
        Assert.True(DateTimeOffset.TryParse(root.GetProperty("timestamp").GetString(), out _));
        Assert.True(root.GetProperty("connected").GetBoolean());
        Assert.Equal("離線模擬機台", root.GetProperty("connectionLabel").GetString());
        Assert.True(root.GetProperty("isSimulated").GetBoolean());
        Assert.Equal("PcTakeover", root.GetProperty("authority").GetString());
        Assert.Equal("Standby", root.GetProperty("runState").GetString());
        Assert.Equal("None", root.GetProperty("activeFlowMode").GetString());
        Assert.True(root.TryGetProperty("activeStepId", out JsonElement stepIdEl));
        Assert.Equal(JsonValueKind.Null, stepIdEl.ValueKind);
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("stepName").GetString()));
        Assert.True(root.GetProperty("isAtHome").GetBoolean());
        Assert.False(root.GetProperty("isEmsActive").GetBoolean());
        Assert.False(root.GetProperty("requiresHomeReturn").GetBoolean());

        JsonElement xArr = root.GetProperty("x");
        JsonElement yArr = root.GetProperty("y");
        Assert.Equal(16, xArr.GetArrayLength());
        Assert.Equal(16, yArr.GetArrayLength());
        Assert.True(xArr[Station2IoMap.X_VerticalDown_a0].GetBoolean());
        Assert.True(xArr[Station2IoMap.X_FeedSensor_s0].GetBoolean());
        Assert.False(xArr[Station2IoMap.X_PostureSensor_s1].GetBoolean());
        Assert.False(xArr[Station2IoMap.X_ColorSensor_s2].GetBoolean());
        Assert.True(yArr[Station2IoMap.Y_GreenLamp_GL].GetBoolean());

        JsonElement workpiece = root.GetProperty("workpiece");
        Assert.True(workpiece.GetProperty("hasPart").GetBoolean());
        Assert.Equal("black", workpiece.GetProperty("color").GetString());
        Assert.Equal("down", workpiece.GetProperty("posture").GetString());

        JsonElement counts = root.GetProperty("counts");
        Assert.Equal(0, counts.GetProperty("red").GetInt32());
        Assert.Equal(0, counts.GetProperty("black").GetInt32());
        Assert.Equal(0, counts.GetProperty("total").GetInt32());

        JsonElement lamps = root.GetProperty("lamps");
        Assert.False(lamps.GetProperty("rl").GetBoolean());
        Assert.False(lamps.GetProperty("yl").GetBoolean());
        Assert.True(lamps.GetProperty("gl").GetBoolean());
    }

    [Fact]
    public async Task HttpApiState_AndStaticFiles_ServeExpectedResponses()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"fx3u_dt_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        await File.WriteAllTextAsync(Path.Combine(tempRoot, "index.html"), "<html><body>3D Twin</body></html>");
        await File.WriteAllTextAsync(Path.Combine(tempRoot, "app.js"), "console.log('ok');");
        await File.WriteAllTextAsync(Path.Combine(tempRoot, "style.css"), "body { margin: 0; }");

        int port = GetFreePort();
        try
        {
            using var server = new DigitalTwinBridgeServer(port, tempRoot);
            server.Start();

            var customState = DigitalTwinStateSnapshot.CreateDefault() with
            {
                Connected = true,
                ConnectionLabel = "COM3",
                IsSimulated = false,
                Authority = "PcTakeover",
                RunState = "SingleCycle",
                ActiveFlowMode = "SingleCycle",
                ActiveStepId = "S5",
                StepName = "翻料動作：垂直缸上升",
                Workpiece = new DigitalTwinWorkpieceState(true, "red", "up"),
                Counts = new DigitalTwinCountsState(2, 1, 3),
                Lamps = new DigitalTwinLampsState(true, false, false)
            };
            await server.BroadcastStateAsync(customState);

            using var http = new HttpClient { BaseAddress = new Uri(server.BaseUrl) };

            using HttpResponseMessage apiResp = await http.GetAsync("/api/state");
            Assert.Equal(HttpStatusCode.OK, apiResp.StatusCode);
            Assert.Equal("application/json", apiResp.Content.Headers.ContentType?.MediaType);
            string apiJson = await apiResp.Content.ReadAsStringAsync();

            using JsonDocument doc = JsonDocument.Parse(apiJson);
            Assert.Equal("S5", doc.RootElement.GetProperty("activeStepId").GetString());
            Assert.Equal("red", doc.RootElement.GetProperty("workpiece").GetProperty("color").GetString());
            Assert.Equal(3, doc.RootElement.GetProperty("counts").GetProperty("total").GetInt32());

            using HttpResponseMessage indexResp = await http.GetAsync("/");
            Assert.Equal(HttpStatusCode.OK, indexResp.StatusCode);
            Assert.Equal("text/html", indexResp.Content.Headers.ContentType?.MediaType);
            Assert.Contains("3D Twin", await indexResp.Content.ReadAsStringAsync());

            using HttpResponseMessage jsResp = await http.GetAsync("/app.js");
            Assert.Equal(HttpStatusCode.OK, jsResp.StatusCode);
            Assert.Equal("application/javascript", jsResp.Content.Headers.ContentType?.MediaType);

            using HttpResponseMessage cssResp = await http.GetAsync("/style.css");
            Assert.Equal(HttpStatusCode.OK, cssResp.StatusCode);
            Assert.Equal("text/css", cssResp.Content.Headers.ContentType?.MediaType);

            using HttpResponseMessage missingResp = await http.GetAsync("/does-not-exist.js");
            Assert.Equal(HttpStatusCode.NotFound, missingResp.StatusCode);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public async Task WebSocket_BroadcastsStateToMultipleClients_AndReceivesCommands()
    {
        int port = GetFreePort();
        using var server = new DigitalTwinBridgeServer(port);
        var commandTcs = new TaskCompletionSource<DigitalTwinCommand>(TaskCreationOptions.RunContinuationsAsynchronously);
        server.CommandReceived += cmd => commandTcs.TrySetResult(cmd);
        server.Start();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var ws1 = new ClientWebSocket();
        using var ws2 = new ClientWebSocket();

        var wsUri = new Uri($"ws://localhost:{port}/ws");
        await ws1.ConnectAsync(wsUri, cts.Token);
        await ws2.ConnectAsync(wsUri, cts.Token);

        // 兩個連線建立後皆會先收到一次初始狀態
        string initial1 = await ReceiveWebSocketTextAsync(ws1, cts.Token);
        string initial2 = await ReceiveWebSocketTextAsync(ws2, cts.Token);
        using (JsonDocument d1 = JsonDocument.Parse(initial1))
        using (JsonDocument d2 = JsonDocument.Parse(initial2))
        {
            Assert.Equal("state", d1.RootElement.GetProperty("type").GetString());
            Assert.Equal("state", d2.RootElement.GetProperty("type").GetString());
        }

        // 廣播更新狀態給所有連線中的瀏覽器用戶端
        var updatedState = DigitalTwinStateSnapshot.CreateDefault() with
        {
            Connected = true,
            ConnectionLabel = "離線模擬機台",
            IsSimulated = true,
            Authority = "PcTakeover",
            RunState = "SingleCycle",
            ActiveFlowMode = "SingleCycle",
            ActiveStepId = "S6",
            StepName = "翻料動作：180° 雙向翻面",
            IsAtHome = false,
            Workpiece = new DigitalTwinWorkpieceState(true, "black", "down"),
            Counts = new DigitalTwinCountsState(1, 2, 3),
            Lamps = new DigitalTwinLampsState(true, false, false)
        };

        await server.BroadcastStateAsync(updatedState, cts.Token);

        string broadcast1 = await ReceiveWebSocketTextAsync(ws1, cts.Token);
        string broadcast2 = await ReceiveWebSocketTextAsync(ws2, cts.Token);

        foreach (string msg in new[] { broadcast1, broadcast2 })
        {
            using JsonDocument doc = JsonDocument.Parse(msg);
            JsonElement root = doc.RootElement;
            Assert.Equal("S6", root.GetProperty("activeStepId").GetString());
            Assert.Equal("black", root.GetProperty("workpiece").GetProperty("color").GetString());
            Assert.Equal("down", root.GetProperty("workpiece").GetProperty("posture").GetString());
            Assert.Equal(3, root.GetProperty("counts").GetProperty("total").GetInt32());
            Assert.True(root.GetProperty("lamps").GetProperty("rl").GetBoolean());
        }

        // 測試瀏覽器端透過 WebSocket 送出控制指令
        string cmdJson = """{"type":"command","action":"placePart","color":"black","posture":"down"}""";
        byte[] cmdBytes = Encoding.UTF8.GetBytes(cmdJson);
        await ws1.SendAsync(new ArraySegment<byte>(cmdBytes), WebSocketMessageType.Text, endOfMessage: true, cts.Token);

        DigitalTwinCommand received = await commandTcs.Task.WaitAsync(cts.Token);
        Assert.Equal("placePart", received.Action);
        Assert.Equal("black", received.Color);
        Assert.Equal("down", received.Posture);

        await ws1.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", cts.Token);
        await ws2.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", cts.Token);
    }

    [Fact]
    public async Task WebSocket_ReceivesVisionCommands_AndSerializesVisionState()
    {
        int port = GetFreePort();
        using var server = new DigitalTwinBridgeServer(port);
        var receivedCommands = new List<DigitalTwinCommand>();
        var gotTwo = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        server.CommandReceived += cmd =>
        {
            lock (receivedCommands)
            {
                receivedCommands.Add(cmd);
                if (receivedCommands.Count >= 2)
                {
                    gotTwo.TrySetResult(true);
                }
            }
        };
        server.Start();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var ws = new ClientWebSocket();
        await ws.ConnectAsync(new Uri($"ws://localhost:{port}/ws"), cts.Token);

        _ = await ReceiveWebSocketTextAsync(ws, cts.Token);

        var visionState = DigitalTwinStateSnapshot.CreateDefault() with
        {
            Connected = true,
            Authority = "PcTakeover",
            Lamps = new DigitalTwinLampsState(false, true, false),
            Vision = new DigitalTwinVisionState(true, "Black", 0.94, "亮黃燈 (Y16 YL)")
        };
        await server.BroadcastStateAsync(visionState, cts.Token);

        string stateMsg = await ReceiveWebSocketTextAsync(ws, cts.Token);
        using (JsonDocument doc = JsonDocument.Parse(stateMsg))
        {
            JsonElement vision = doc.RootElement.GetProperty("vision");
            Assert.True(vision.GetProperty("active").GetBoolean());
            Assert.Equal("Black", vision.GetProperty("label").GetString());
            Assert.Equal(0.94, vision.GetProperty("confidence").GetDouble(), 2);
            Assert.True(doc.RootElement.GetProperty("lamps").GetProperty("yl").GetBoolean());
        }

        string cmd1 = """{"type":"command","action":"visionResult","label":"Red","confidence":0.97}""";
        string cmd2 = """{"type":"command","action":"setAuthority","authority":"PcTakeover"}""";
        await ws.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(cmd1)), WebSocketMessageType.Text, true, cts.Token);
        await ws.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(cmd2)), WebSocketMessageType.Text, true, cts.Token);

        await gotTwo.Task.WaitAsync(cts.Token);
        Assert.Equal("visionResult", receivedCommands[0].Action);
        Assert.Equal("Red", receivedCommands[0].Label);
        Assert.Equal(0.97, receivedCommands[0].Confidence!.Value, 2);
        Assert.Equal("setAuthority", receivedCommands[1].Action);
        Assert.Equal("PcTakeover", receivedCommands[1].Authority);

        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", cts.Token);
    }

    [Fact]
    public async Task HttpsServer_ServesApiServerInfo_AndSupportsWssWebSocket()
    {
        int httpPort = GetFreePort();
        int httpsPort = GetFreePort();
        while (httpsPort == httpPort)
        {
            httpsPort = GetFreePort();
        }

        string tempCertPath = Path.Combine(Path.GetTempPath(), $"fx3u_test_cert_{Guid.NewGuid():N}.pfx");
        try
        {
            using var server = new DigitalTwinBridgeServer(
                port: httpPort,
                httpsPort: httpsPort,
                enableHttps: true,
                allowRemoteConnections: true,
                certificatePath: tempCertPath);
            server.Start();

            Assert.True(server.IsRunning);
            Assert.False(string.IsNullOrWhiteSpace(server.CertificateThumbprint));
            Assert.Contains(server.GetAccessibleUrls("vision.html"), u => u.StartsWith($"https://localhost:{httpsPort}/vision.html", StringComparison.OrdinalIgnoreCase));

            using var handler = new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
            };
            using var httpsClient = new HttpClient(handler) { BaseAddress = new Uri(server.HttpsBaseUrl) };

            using HttpResponseMessage infoResp = await httpsClient.GetAsync("/api/server-info");
            Assert.Equal(HttpStatusCode.OK, infoResp.StatusCode);
            string infoJson = await infoResp.Content.ReadAsStringAsync();
            using (JsonDocument doc = JsonDocument.Parse(infoJson))
            {
                Assert.True(doc.RootElement.GetProperty("httpsEnabled").GetBoolean());
                Assert.True(doc.RootElement.GetProperty("allowRemoteConnections").GetBoolean());
                Assert.Equal(httpsPort, doc.RootElement.GetProperty("httpsPort").GetInt32());
            }

            // 驗證加密 WSS WebSocket 連線
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var wss = new ClientWebSocket();
            wss.Options.RemoteCertificateValidationCallback = (_, _, _, _) => true;
            await wss.ConnectAsync(new Uri($"wss://localhost:{httpsPort}/ws"), cts.Token);

            string initial = await ReceiveWebSocketTextAsync(wss, cts.Token);
            using (JsonDocument doc = JsonDocument.Parse(initial))
            {
                Assert.Equal("state", doc.RootElement.GetProperty("type").GetString());
            }

            await wss.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", cts.Token);
        }
        finally
        {
            if (File.Exists(tempCertPath))
            {
                File.Delete(tempCertPath);
            }
        }
    }
}
