using System.Net.Sockets;
using System.Text;
using FX3UMonitor.Epson;
using FX3UMonitor.Plc;
using FX3UMonitor.Question2;
using Xunit;

namespace FX3UMonitor.Tests;

public sealed class EpsonRcBridgeTests
{
    [Fact]
    public async Task TcpBridge_HandlesHandshakeReadyPlaceAndDoneCommands()
    {
        EpsonPlacePartRequest? lastReq = null;

        using var server = new EpsonRcBridgeServer(port: 0, allowRemoteConnections: false);
        server.ReadyStatusProvider = () => new EpsonReadyStatus(true, "OK");
        server.PlacePartHandler = req =>
        {
            lastReq = req;
            return Task.FromResult(new EpsonPlacePartResult(true, true, "OK"));
        };
        server.CycleDoneStatusProvider = () => new EpsonCycleDoneStatus(true, 1, 2, 3, "IDLE");
        server.Start();

        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", server.Port);
        using NetworkStream stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.UTF8, false, 1024, leaveOpen: true);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false), 1024, leaveOpen: true)
        {
            NewLine = "\r\n",
            AutoFlush = true
        };

        await writer.WriteLineAsync("HELLO,MechatronicsC3_C4");
        Assert.Equal("OK,HELLO,FX3UMonitor", await reader.ReadLineAsync());

        await writer.WriteLineAsync("QUERY_READY");
        Assert.Equal("READY,1", await reader.ReadLineAsync());

        await writer.WriteLineAsync("PLACE_PART,RED,DOWN");
        Assert.Equal("OK,PLACED,RED,DOWN,AUTOSTART=1", await reader.ReadLineAsync());
        Assert.NotNull(lastReq);
        Assert.True(lastReq!.IsRed);
        Assert.False(lastReq.OpeningUp);

        await writer.WriteLineAsync("PLACE_PART,BLACK,UP");
        Assert.Equal("OK,PLACED,BLACK,UP,AUTOSTART=1", await reader.ReadLineAsync());
        Assert.False(lastReq.IsRed);
        Assert.True(lastReq.OpeningUp);

        await writer.WriteLineAsync("QUERY_DONE");
        Assert.Equal("DONE,1,RED=1,BLACK=2,TOTAL=3", await reader.ReadLineAsync());
    }

    [Fact]
    public async Task EndToEnd_EpsonPlacePart_TriggersStation2AutoContinueCycle()
    {
        using var simPlc = new SimulatedFx3uPlcTransport { ActuatorDelayMs = 0 };
        simPlc.ResetToMechanicalHome();
        simPlc.Connect();

        using var controller = new Station2Controller
        {
            HomeFlashDurationMs = 40,
            ContinuousFeedDelayMs = 20,
            ContinuousPartDetectDelayMs = 20,
            ContinuousNoPartTimeoutMs = 120,
            FlashHalfPeriodMs = 15,
            GripperClampDelayMs = 10,
            VacuumBlowDurationMs = 15,
            StepPollDelayMs = 10,
            MotionTimeoutMs = 2000
        };
        controller.AttachTransport(simPlc);
        controller.SetAuthority(ControlAuthority.PcTakeover);

        // 先刷新初始原點狀態
        var initSnap = new Station2IoSnapshot(await simPlc.ReadXAsync(), await simPlc.ReadYAsync());
        await controller.ProcessIoSnapshotAsync(initSnap);

        Task? activeCycleTask = null;

        using var server = new EpsonRcBridgeServer(port: 0, allowRemoteConnections: false);
        server.ReadyStatusProvider = () => new EpsonReadyStatus(
            !controller.IsSequenceRunning && !controller.LatestSnapshot.HasPart,
            "OK");
        server.PlacePartHandler = async req =>
        {
            simPlc.PlaceWorkpiece(req.IsRed, req.OpeningUp);
            var snap = new Station2IoSnapshot(await simPlc.ReadXAsync(), await simPlc.ReadYAsync());
            await controller.ProcessIoSnapshotAsync(snap);
            activeCycleTask = controller.StartWorkModeAsync(PanelWorkMode.SingleCycle);
            return new EpsonPlacePartResult(true, true, "OK");
        };
        server.CycleDoneStatusProvider = () => new EpsonCycleDoneStatus(
            !controller.IsSequenceRunning && !controller.LatestSnapshot.HasPart,
            controller.RedCount,
            controller.BlackCount,
            controller.TotalCount,
            controller.StepName);
        server.Start();

        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", server.Port);
        using NetworkStream stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.UTF8, false, 1024, leaveOpen: true);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false), 1024, leaveOpen: true)
        {
            NewLine = "\r\n",
            AutoFlush = true
        };

        await writer.WriteLineAsync("PLACE_PART,BLACK,DOWN");
        string? placeReply = await reader.ReadLineAsync();
        Assert.Equal("OK,PLACED,BLACK,DOWN,AUTOSTART=1", placeReply);

        Assert.NotNull(activeCycleTask);
        await activeCycleTask!.WaitAsync(TimeSpan.FromSeconds(15));

        var finalSnap = new Station2IoSnapshot(await simPlc.ReadXAsync(), await simPlc.ReadYAsync());
        await controller.ProcessIoSnapshotAsync(finalSnap);

        await writer.WriteLineAsync("QUERY_DONE");
        string? doneReply = await reader.ReadLineAsync();
        Assert.Equal("DONE,1,RED=0,BLACK=1,TOTAL=1", doneReply);
        Assert.Equal(1, controller.BlackCount);
        Assert.Equal(1, controller.TotalCount);
    }
}
