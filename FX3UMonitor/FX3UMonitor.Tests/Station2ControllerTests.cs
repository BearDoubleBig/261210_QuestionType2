using FX3UMonitor.Plc;
using FX3UMonitor.Question2;

namespace FX3UMonitor.Tests;

public sealed class Station2ControllerTests
{
    private static (SimulatedFx3uPlcTransport Sim, Station2Controller Ctrl) CreateFastTakeoverRig()
    {
        var sim = new SimulatedFx3uPlcTransport { ActuatorDelayMs = 0 };
        sim.Connect();

        var ctrl = new Station2Controller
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

        ctrl.AttachTransport(sim);
        ctrl.SetAuthority(ControlAuthority.PcTakeover);
        return (sim, ctrl);
    }

    private static async Task SyncSnapshotAsync(SimulatedFx3uPlcTransport sim, Station2Controller ctrl)
    {
        bool[] x = await sim.ReadXAsync();
        bool[] y = await sim.ReadYAsync();
        await ctrl.ProcessIoSnapshotAsync(new Station2IoSnapshot(x, y));
    }

    [Fact]
    public void Snapshot_SensorPolaritiesAndPanelSwitches_MatchInterviewSpec()
    {
        bool[] x = new bool[16];
        bool[] y = new bool[16];

        // 機械原點 + 進料(s0) + 開口朝上(s1=ON) + 紅色(s2=ON) + 工作模式(COS1=ON) + 連續循環(COS2_R=ON) + EMS 正常(X17=ON)
        x[Station2IoMap.X_VerticalDown_a0] = true;
        x[Station2IoMap.X_RotaryDischarge_b0] = true;
        x[Station2IoMap.X_GripperOpen_c0] = true;
        x[Station2IoMap.X_MotorRev_e0] = true;
        x[Station2IoMap.X_FeedSensor_s0] = true;
        x[Station2IoMap.X_PostureSensor_s1] = true;
        x[Station2IoMap.X_ColorSensor_s2] = true;
        x[Station2IoMap.X_Cos1_WorkMode] = true;
        x[Station2IoMap.X_Cos2R_ContMode] = true;
        x[Station2IoMap.X_EmsNc] = true;

        var snap = new Station2IoSnapshot(x, y);
        Assert.True(snap.IsAtMechanicalHome);
        Assert.True(snap.HasPart);
        Assert.Equal(WorkpieceColor.Red, snap.DetectedColor);
        Assert.Equal(WorkpiecePosture.OpeningUp, snap.DetectedPosture);
        Assert.True(snap.IsCos1WorkMode);
        Assert.Equal(PanelWorkMode.ContinuousCycle, snap.PanelMode);
        Assert.False(snap.IsHardwareEmsTripped);

        // 切換為黑色(s2=OFF)、開口朝下(s1=OFF)、急停觸發(X17=OFF)、翻料指定功能(COS2_L=ON)
        x[Station2IoMap.X_PostureSensor_s1] = false;
        x[Station2IoMap.X_ColorSensor_s2] = false;
        x[Station2IoMap.X_Cos2L_FlipMode] = true;
        x[Station2IoMap.X_Cos2R_ContMode] = false;
        x[Station2IoMap.X_EmsNc] = false;

        var snap2 = new Station2IoSnapshot(x, y);
        Assert.Equal(WorkpieceColor.Black, snap2.DetectedColor);
        Assert.Equal(WorkpiecePosture.OpeningDown, snap2.DetectedPosture);
        Assert.Equal(PanelWorkMode.FlipOnly, snap2.PanelMode);
        Assert.True(snap2.IsHardwareEmsTripped);
    }

    [Fact]
    public async Task EmergencyStop_CutsMotionOutputs_PreservesGripperAndVacuum_AndRequiresHomeReturn()
    {
        var (sim, ctrl) = CreateFastTakeoverRig();
        await SyncSnapshotAsync(sim, ctrl);

        // 模擬運轉中：垂直缸上升、迴轉進料、夾爪夾料(Y3)、真空吸盤吸(Y5)、馬達正轉(Y6) 皆為 ON
        await sim.ForceYAsync(Station2IoMap.Y_VerticalUp_Ap, true);
        await sim.ForceYAsync(Station2IoMap.Y_RotaryToFeed_B, true);
        await sim.ForceYAsync(Station2IoMap.Y_GripperClose_Cp, true);
        await sim.ForceYAsync(Station2IoMap.Y_VacuumSuck_Dp, true);
        await sim.ForceYAsync(Station2IoMap.Y_MotorFwd_R1, true);

        // 觸發軟體急停
        await ctrl.TriggerSoftwareEmergencyStopAsync();
        bool[] yAfterEms = await sim.ReadYAsync();

        // 動力與移動輸出必須全部切斷
        foreach (int cutIdx in Station2IoMap.EmergencyCutOutputs)
        {
            Assert.False(yAfterEms[cutIdx]);
        }

        // Y3(夾爪夾料) 與 Y5(真空吸盤吸) 必須保持 ON 防止掉料
        Assert.True(yAfterEms[Station2IoMap.Y_GripperClose_Cp]);
        Assert.True(yAfterEms[Station2IoMap.Y_VacuumSuck_Dp]);
        Assert.True(ctrl.IsEmergencyStopActive);
        Assert.True(ctrl.RequiresHomeReturn);

        // 急停未解除前禁止啟動工作模式
        await Assert.ThrowsAsync<InvalidOperationException>(() => ctrl.StartWorkModeAsync(PanelWorkMode.SingleCycle));

        // 解除急停後未執行原點復歸前仍禁止啟動工作模式
        ctrl.ReleaseSoftwareEmergencyStop();
        Assert.False(ctrl.IsEmergencyStopActive);
        Assert.True(ctrl.RequiresHomeReturn);
        await Assert.ThrowsAsync<InvalidOperationException>(() => ctrl.StartWorkModeAsync(PanelWorkMode.SingleCycle));

        // 執行原點復歸後可回到機械原點並解除鎖定
        await ctrl.StartHomeReturnAsync();
        await SyncSnapshotAsync(sim, ctrl);
        Assert.False(ctrl.RequiresHomeReturn);
        Assert.True(ctrl.LatestSnapshot.IsAtMechanicalHome);
        Assert.Equal(Station2RunState.Standby, ctrl.RunState);
    }

    [Fact]
    public async Task SingleCycle_RedUpAndRedDown_CompletesAndCountsRed()
    {
        var (sim, ctrl) = CreateFastTakeoverRig();
        await SyncSnapshotAsync(sim, ctrl);

        // 1. 紅色圓料 開口朝上
        sim.PlaceWorkpiece(isRed: true, openingUp: true);
        await ctrl.StartWorkModeAsync(PanelWorkMode.SingleCycle);
        await SyncSnapshotAsync(sim, ctrl);

        Assert.Equal(1, ctrl.RedCount);
        Assert.Equal(0, ctrl.BlackCount);
        Assert.Equal(1, ctrl.TotalCount);
        Assert.Equal(Station2RunState.Standby, ctrl.RunState);
        Assert.True(ctrl.LatestSnapshot.GreenLampOn);
        Assert.False(ctrl.LatestSnapshot.RedLampOn);

        // 2. 紅色圓料 開口朝下（須經夾爪翻轉）
        sim.PlaceWorkpiece(isRed: true, openingUp: false);
        await ctrl.StartWorkModeAsync(PanelWorkMode.SingleCycle);
        await SyncSnapshotAsync(sim, ctrl);

        Assert.Equal(2, ctrl.RedCount);
        Assert.Equal(0, ctrl.BlackCount);
        Assert.Equal(2, ctrl.TotalCount);
        Assert.True(ctrl.LatestSnapshot.IsAtMechanicalHome);
    }

    [Fact]
    public async Task SingleCycle_BlackUpAndBlackDown_CompletesCountsBlackAndResets()
    {
        var (sim, ctrl) = CreateFastTakeoverRig();
        await SyncSnapshotAsync(sim, ctrl);

        sim.PlaceWorkpiece(isRed: false, openingUp: true);
        await ctrl.StartWorkModeAsync(PanelWorkMode.SingleCycle);
        await SyncSnapshotAsync(sim, ctrl);

        sim.PlaceWorkpiece(isRed: false, openingUp: false);
        await ctrl.StartWorkModeAsync(PanelWorkMode.SingleCycle);
        await SyncSnapshotAsync(sim, ctrl);

        Assert.Equal(0, ctrl.RedCount);
        Assert.Equal(2, ctrl.BlackCount);
        Assert.Equal(2, ctrl.TotalCount);

        ctrl.ResetCounters();
        Assert.Equal(0, ctrl.RedCount);
        Assert.Equal(0, ctrl.BlackCount);
        Assert.Equal(0, ctrl.TotalCount);
    }

    [Fact]
    public async Task ContinuousCycle_NoPartTimeout_StopsAndReturnsToStandby()
    {
        var (sim, ctrl) = CreateFastTakeoverRig();
        await SyncSnapshotAsync(sim, ctrl);

        // 驗證連續模式預設防夾手延遲為 2000ms
        using var defaultCtrl = new Station2Controller();
        Assert.Equal(2000, defaultCtrl.ContinuousPartDetectDelayMs);

        // 先放一顆紅料，排料完成後不放下一顆，待逾時自動結束
        sim.PlaceWorkpiece(isRed: true, openingUp: true);
        await ctrl.StartWorkModeAsync(PanelWorkMode.ContinuousCycle);
        await SyncSnapshotAsync(sim, ctrl);

        Assert.Equal(1, ctrl.RedCount);
        Assert.Equal(Station2RunState.Standby, ctrl.RunState);
        Assert.True(ctrl.LatestSnapshot.GreenLampOn);
        Assert.False(ctrl.LatestSnapshot.RedLampOn);
    }

    [Fact]
    public async Task FlipOnlyMode_TogglesBetweenX7AndX6_AndReturnsToStandby()
    {
        var (sim, ctrl) = CreateFastTakeoverRig();
        await SyncSnapshotAsync(sim, ctrl);

        // 初始位於 X7 (e0) -> 第一次翻料應執行 Y6 轉至 X6 (e1)
        Assert.True(ctrl.LatestSnapshot.MotorAtRev);
        await ctrl.StartWorkModeAsync(PanelWorkMode.FlipOnly);
        await SyncSnapshotAsync(sim, ctrl);

        Assert.Equal(Station2RunState.Standby, ctrl.RunState);
        Assert.True(ctrl.LatestSnapshot.MotorAtFwd);
        Assert.False(ctrl.LatestSnapshot.MotorAtRev);
        Assert.True(ctrl.LatestSnapshot.IsAtMechanicalHome);
        Assert.True(ctrl.LatestSnapshot.GreenLampOn);

        // 目前位於 X6 (e1) -> 第二次翻料應執行 Y7 反轉回 X7 (e0)
        await ctrl.StartWorkModeAsync(PanelWorkMode.FlipOnly);
        await SyncSnapshotAsync(sim, ctrl);

        Assert.Equal(Station2RunState.Standby, ctrl.RunState);
        Assert.True(ctrl.LatestSnapshot.MotorAtRev);
        Assert.False(ctrl.LatestSnapshot.MotorAtFwd);
        Assert.True(ctrl.LatestSnapshot.IsAtMechanicalHome);
        Assert.True(ctrl.LatestSnapshot.GreenLampOn);
    }

    [Fact]
    public async Task ManualJog_EnforcesDualCoilMutualExclusion()
    {
        var (sim, ctrl) = CreateFastTakeoverRig();
        await SyncSnapshotAsync(sim, ctrl);

        await ctrl.ManualJogAsync(ManualActuatorAction.VerticalUp);
        bool[] y1 = await sim.ReadYAsync();
        Assert.True(y1[Station2IoMap.Y_VerticalUp_Ap]);
        Assert.False(y1[Station2IoMap.Y_VerticalDown_Am]);

        await ctrl.ManualJogAsync(ManualActuatorAction.VerticalDown);
        bool[] y2 = await sim.ReadYAsync();
        Assert.False(y2[Station2IoMap.Y_VerticalUp_Ap]);
        Assert.True(y2[Station2IoMap.Y_VerticalDown_Am]);

        await ctrl.ManualJogAsync(ManualActuatorAction.MotorForward);
        await ctrl.ManualJogAsync(ManualActuatorAction.MotorStop);
        bool[] y3 = await sim.ReadYAsync();
        Assert.False(y3[Station2IoMap.Y_MotorFwd_R1]);
        Assert.False(y3[Station2IoMap.Y_MotorRev_R2]);
    }

    [Fact]
    public async Task MonitorOnlyMode_NeverSendsForceY_AndPassivelyCountsDischarges()
    {
        var spy = new SpyPlcTransport();
        using var ctrl = new Station2Controller();
        ctrl.AttachTransport(spy);
        Assert.Equal(ControlAuthority.MonitorOnly, ctrl.Authority);

        // 僅監控模式禁止啟動或手動點動
        await Assert.ThrowsAsync<InvalidOperationException>(() => ctrl.StartWorkModeAsync(PanelWorkMode.SingleCycle));
        await Assert.ThrowsAsync<InvalidOperationException>(() => ctrl.ManualJogAsync(ManualActuatorAction.VerticalUp));

        // 模擬 PLC 自行跑流程：1. 進料紅料 -> 2. 出料座排料(Y10=ON)
        bool[] x1 = new bool[16];
        x1[Station2IoMap.X_EmsNc] = true;
        x1[Station2IoMap.X_FeedSensor_s0] = true;
        x1[Station2IoMap.X_ColorSensor_s2] = true;
        await ctrl.ProcessIoSnapshotAsync(new Station2IoSnapshot(x1, new bool[16]));

        bool[] x2 = new bool[16];
        bool[] y2 = new bool[16];
        x2[Station2IoMap.X_EmsNc] = true;
        x2[Station2IoMap.X_RotaryDischarge_b0] = true;
        y2[Station2IoMap.Y_VacuumBlow_Dm] = true;
        await ctrl.ProcessIoSnapshotAsync(new Station2IoSnapshot(x2, y2));

        Assert.Equal(1, ctrl.RedCount);
        Assert.Equal(1, ctrl.TotalCount);
        Assert.Equal(0, spy.ForceYCallCount);
    }

    [Fact]
    public async Task FlowTrackingAndActionLog_RecordsAllStepsAndSupportsClear()
    {
        // 驗證 4 種模式步驟目錄皆有定義
        Assert.NotEmpty(Station2FlowCatalog.GetSteps(FlowMonitorMode.HomeReturn));
        Assert.NotEmpty(Station2FlowCatalog.GetSteps(FlowMonitorMode.SingleCycle));
        Assert.NotEmpty(Station2FlowCatalog.GetSteps(FlowMonitorMode.ContinuousCycle));
        Assert.NotEmpty(Station2FlowCatalog.GetSteps(FlowMonitorMode.FlipOnly));

        var (sim, ctrl) = CreateFastTakeoverRig();
        await SyncSnapshotAsync(sim, ctrl);

        var loggedEntries = new List<string>();
        ctrl.ActionLogged += entry => loggedEntries.Add(entry);

        await ctrl.StartWorkModeAsync(PanelWorkMode.FlipOnly);

        Assert.Equal(FlowMonitorMode.FlipOnly, ctrl.ActiveFlowMode);
        IReadOnlySet<string> completed = ctrl.GetCompletedStepIdsSnapshot();
        Assert.Contains("F1", completed);
        Assert.Contains("F2", completed);
        Assert.Contains("F3", completed);
        Assert.Contains("F4", completed);
        Assert.Contains("F5", completed);
        Assert.Contains("F6", completed);
        Assert.Equal("Station2Controller.cs", ctrl.ActiveSourceFileName);
        Assert.True(ctrl.ActiveSourceLine > 0);

        Assert.NotEmpty(loggedEntries);
        Assert.Contains(ctrl.GetActionLogSnapshot(), line => line.Contains("[F3]"));

        ctrl.ClearActionLogs();
        Assert.Empty(ctrl.GetActionLogSnapshot());
    }

    [Fact]
    public async Task HomeReturn_GripperClamping_ExecutesBranchA_LiftRotateToX6LowerAndOpen()
    {
        var (sim, ctrl) = CreateFastTakeoverRig();
        await SyncSnapshotAsync(sim, ctrl);

        // 模擬夾爪夾持狀態 (Y3=ON, Y4=OFF, X4=OFF) 且馬達在 X7(e0)
        await sim.ForceYAsync(Station2IoMap.Y_GripperClose_Cp, true);
        await SyncSnapshotAsync(sim, ctrl);

        await ctrl.StartHomeReturnAsync();
        await SyncSnapshotAsync(sim, ctrl);

        IReadOnlySet<string> completed = ctrl.GetCompletedStepIdsSnapshot();
        Assert.Contains("H4A", completed);
        Assert.Contains("H5A", completed);
        Assert.Contains("H6A", completed);
        Assert.Contains("H7", completed);
        Assert.DoesNotContain("H4B", completed);
        Assert.DoesNotContain("H5B", completed);

        // 驗證最後到達 X6(e1)、垂直缸下端 X1(a0)、夾爪張開 X4(c0)、GL 亮
        Assert.True(ctrl.LatestSnapshot.MotorAtFwd);
        Assert.True(ctrl.LatestSnapshot.VerticalDown);
        Assert.True(ctrl.LatestSnapshot.GripperOpen);
        Assert.True(ctrl.LatestSnapshot.GreenLampOn);
        Assert.Equal(Station2RunState.Standby, ctrl.RunState);
    }

    [Fact]
    public async Task HomeReturn_GripperOpen_ExecutesBranchB_RotaryToX3AndVacuumBlow()
    {
        var (sim, ctrl) = CreateFastTakeoverRig();
        await SyncSnapshotAsync(sim, ctrl);

        // 模擬夾爪已打開 (X4=ON)，但迴轉缸在進料端 (Y2=ON) 且真空吸盤吸住 (Y5=ON)
        sim.PlaceWorkpiece(isRed: true, openingUp: true);
        await sim.ForceYAsync(Station2IoMap.Y_RotaryToFeed_B, true);
        await sim.ForceYAsync(Station2IoMap.Y_VacuumSuck_Dp, true);
        await SyncSnapshotAsync(sim, ctrl);
        Assert.True(ctrl.LatestSnapshot.VacuumGripped);

        await ctrl.StartHomeReturnAsync();
        await SyncSnapshotAsync(sim, ctrl);

        IReadOnlySet<string> completed = ctrl.GetCompletedStepIdsSnapshot();
        Assert.Contains("H4B", completed);
        Assert.Contains("H5B", completed);
        Assert.Contains("H7", completed);
        Assert.DoesNotContain("H4A", completed);
        Assert.DoesNotContain("H5A", completed);

        // 驗證迴轉缸回到出料端 X3(b0)、真空吸盤已釋放 (ps1=OFF, Y5=OFF)、GL 亮
        Assert.True(ctrl.LatestSnapshot.RotaryAtDischarge);
        Assert.False(ctrl.LatestSnapshot.VacuumGripped);
        Assert.False(ctrl.LatestSnapshot.VacuumSuckOutput);
        Assert.True(ctrl.LatestSnapshot.GreenLampOn);
        Assert.Equal(Station2RunState.Standby, ctrl.RunState);
    }

    [Fact]
    public async Task SfcBreakpoint_PausesAtStep_SupportsSingleStepAndResume()
    {
        var (sim, ctrl) = CreateFastTakeoverRig();
        await SyncSnapshotAsync(sim, ctrl);

        // 設定 SFC 暫停點於 4'' (指定翻料：垂直缸上升)
        Assert.True(ctrl.ToggleBreakpoint("4''"));
        Assert.Contains("4''", ctrl.GetBreakpointsSnapshot());

        Task flipTask = ctrl.StartWorkModeAsync(PanelWorkMode.FlipOnly);

        // 等待程式暫停於 4''
        DateTime deadline = DateTime.UtcNow.AddSeconds(2);
        while (!ctrl.IsPausedAtBreakpoint && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Assert.True(ctrl.IsPausedAtBreakpoint);
        Assert.Equal("4''", ctrl.PausedSfcStepId);
        Assert.False(flipTask.IsCompleted);

        // 按「單步執行」：應放行 4'' 並自動暫停於下一步 5''
        ctrl.StepNextFromBreakpoint();
        deadline = DateTime.UtcNow.AddSeconds(2);
        while ((!ctrl.IsPausedAtBreakpoint || ctrl.PausedSfcStepId != "5''") && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Assert.True(ctrl.IsPausedAtBreakpoint);
        Assert.Equal("5''", ctrl.PausedSfcStepId);

        // 按「繼續執行」：流程應順利跑完回到待機
        ctrl.ResumeFromBreakpoint();
        await flipTask;

        Assert.False(ctrl.IsPausedAtBreakpoint);
        Assert.Equal("1", ctrl.ActiveSfcStepId);
        Assert.Equal(Station2RunState.Standby, ctrl.RunState);
    }

    [Fact]
    public async Task VisionMode_ControlsLampsForRedBlackNull_AndRestoresStandbyOnStop()
    {
        var (sim, ctrl) = CreateFastTakeoverRig();
        await SyncSnapshotAsync(sim, ctrl);

        // Red -> 亮紅燈 (Y15=ON, Y16=OFF, Y17=OFF)
        await ctrl.ApplyVisionResultAsync("Red", 0.96);
        await SyncSnapshotAsync(sim, ctrl);
        Assert.True(ctrl.IsVisionModeActive);
        Assert.Equal(VisionDetectedClass.Red, ctrl.VisionClass);
        Assert.True(ctrl.LatestSnapshot.RedLampOn);
        Assert.False(ctrl.LatestSnapshot.YellowLampOn);
        Assert.False(ctrl.LatestSnapshot.GreenLampOn);

        // Black -> 亮黃燈 (Y15=OFF, Y16=ON, Y17=OFF)
        await ctrl.ApplyVisionResultAsync("Black", 0.92);
        await SyncSnapshotAsync(sim, ctrl);
        Assert.Equal(VisionDetectedClass.Black, ctrl.VisionClass);
        Assert.False(ctrl.LatestSnapshot.RedLampOn);
        Assert.True(ctrl.LatestSnapshot.YellowLampOn);
        Assert.False(ctrl.LatestSnapshot.GreenLampOn);

        // NULL / Null (不區分大小寫) -> 不亮燈 (Y15=OFF, Y16=OFF, Y17=OFF)
        await ctrl.ApplyVisionResultAsync("Null", 0.99);
        await SyncSnapshotAsync(sim, ctrl);
        Assert.Equal(VisionDetectedClass.Null, ctrl.VisionClass);
        Assert.False(ctrl.LatestSnapshot.RedLampOn);
        Assert.False(ctrl.LatestSnapshot.YellowLampOn);
        Assert.False(ctrl.LatestSnapshot.GreenLampOn);

        // 停止視覺辨識 -> 恢復原點待機綠燈 (Y17=ON)
        await ctrl.StopVisionModeAsync();
        await SyncSnapshotAsync(sim, ctrl);
        Assert.False(ctrl.IsVisionModeActive);
        Assert.False(ctrl.LatestSnapshot.RedLampOn);
        Assert.False(ctrl.LatestSnapshot.YellowLampOn);
        Assert.True(ctrl.LatestSnapshot.GreenLampOn);
    }

    [Fact]
    public async Task VisionMode_InMonitorOnly_NeverSendsForceY()
    {
        var spy = new SpyPlcTransport();
        using var ctrl = new Station2Controller();
        ctrl.AttachTransport(spy);
        Assert.Equal(ControlAuthority.MonitorOnly, ctrl.Authority);

        await ctrl.ApplyVisionResultAsync("Red", 0.95);
        Assert.True(ctrl.IsVisionModeActive);
        Assert.Equal(VisionDetectedClass.Red, ctrl.VisionClass);
        Assert.Equal(0, spy.ForceYCallCount);
    }

    private sealed class SpyPlcTransport : IFx3uPlcTransport
    {
        public bool IsConnected => true;
        public string ConnectionLabel => "Spy";
        public int ForceYCallCount { get; private set; }
        public event Action<string, string>? CommunicationLogged { add { } remove { } }

        public Task<bool[]> ReadXAsync(CancellationToken cancellationToken = default) => Task.FromResult(new bool[16]);
        public Task<bool[]> ReadYAsync(CancellationToken cancellationToken = default) => Task.FromResult(new bool[16]);

        public Task ForceYAsync(int index, bool turnOn, CancellationToken cancellationToken = default)
        {
            ForceYCallCount++;
            return Task.CompletedTask;
        }

        public void Dispose() { }
    }
}
