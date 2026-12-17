using System.Runtime.CompilerServices;
using FX3UMonitor.Plc;

namespace FX3UMonitor.Question2;

public enum ControlAuthority
{
    /// <summary>
    /// 僅監控模式（預設）：只讀取 PLC 狀態並推論步進與計數，絕不送出 ForceY。
    /// </summary>
    MonitorOnly,

    /// <summary>
    /// 上位機接管控制模式：由 C# 執行手動安全點動、原點復歸、單一/連續循環與翻料流程。
    /// </summary>
    PcTakeover
}

public enum Station2RunState
{
    Disconnected,
    EmergencyStop,
    NeedsHomeReturn,
    Standby,
    Homing,
    SingleCycle,
    ContinuousCycle,
    FlipOnly,
    MonitorObserving
}

public enum ManualActuatorAction
{
    VerticalUp,
    VerticalDown,
    RotaryToFeed,
    RotaryToDischarge,
    GripperClose,
    GripperOpen,
    VacuumSuck,
    VacuumBlow,
    MotorForward,
    MotorReverse,
    MotorStop
}

/// <summary>
/// 機電整合丙級第二題（顏色辨別與姿勢調整）核心控制與監控狀態機。
/// 支援「僅監控模式」與「上位機接管控制模式」，並內建急停保持互鎖與紅/黑/總計數器。
/// </summary>
public sealed class Station2Controller : IDisposable
{
    private IFx3uPlcTransport? _transport;
    private CancellationTokenSource? _sequenceCts;
    private Task? _activeSequenceTask;
    private bool _disposed;

    // 僅監控模式邊緣偵測用
    private bool _prevVacuumHeldAtDischarge;
    private bool _prevVacuumBlowAtDischarge;
    private WorkpieceColor _latchedWorkpieceColor = WorkpieceColor.None;
    private WorkpiecePosture _latchedWorkpiecePosture = WorkpiecePosture.None;
    private bool _emsCutExecuted;

    private readonly object _logSync = new();
    private readonly List<string> _actionLogHistory = [];
    private readonly HashSet<string> _completedStepIds = [];
    private readonly HashSet<string> _completedSfcStepIds = [];
    private readonly HashSet<string> _breakpoints = new(StringComparer.Ordinal);
    private TaskCompletionSource<bool>? _pauseGate;
    private bool _pauseOnNextStep;
    private const int MaxActionLogEntries = 500;

    public ControlAuthority Authority { get; private set; } = ControlAuthority.MonitorOnly;
    public Station2RunState RunState { get; private set; } = Station2RunState.Disconnected;
    public FlowMonitorMode ActiveFlowMode { get; private set; } = FlowMonitorMode.None;
    public string? ActiveStepId { get; private set; }
    public string ActiveSfcStepId { get; private set; } = "1";
    public bool IsPausedAtBreakpoint { get; private set; }
    public string? PausedSfcStepId { get; private set; }
    public string? ActiveSourceFilePath { get; private set; }
    public string? ActiveSourceFileName => string.IsNullOrEmpty(ActiveSourceFilePath) ? null : Path.GetFileName(ActiveSourceFilePath);
    public int ActiveSourceLine { get; private set; }
    public string StepName { get; private set; } = "未連線";

    public static string ControllerSourceFilePath => GetCurrentSourceFilePath();

    private static string GetCurrentSourceFilePath([CallerFilePath] string path = "") => path;
    public bool IsSoftwareEmsActive { get; private set; }
    public bool IsHardwareEmsActive { get; private set; }
    public bool IsEmergencyStopActive => IsSoftwareEmsActive || IsHardwareEmsActive;
    public bool RequiresHomeReturn { get; private set; }

    public int RedCount { get; private set; }
    public int BlackCount { get; private set; }
    public int TotalCount => RedCount + BlackCount;

    public WorkpieceColor ActiveWorkpieceColor => _latchedWorkpieceColor;
    public WorkpiecePosture ActiveWorkpiecePosture => _latchedWorkpiecePosture;
    public Station2IoSnapshot LatestSnapshot { get; private set; } = new(new bool[16], new bool[16]);

    // === Google Teachable Machine 視覺辨識狀態 ===
    private bool _visionLampsInitialized;
    private VisionDetectedClass _lastWrittenVisionClass = VisionDetectedClass.Null;

    public bool IsVisionModeActive { get; private set; }
    public VisionDetectedClass VisionClass { get; private set; } = VisionDetectedClass.Null;
    public double VisionConfidence { get; private set; }

    public string VisionLabelText => VisionClass switch
    {
        VisionDetectedClass.Red => "Red",
        VisionDetectedClass.Black => "Black",
        _ => "NULL"
    };

    public string VisionLampAction => VisionClass switch
    {
        VisionDetectedClass.Red => "亮紅燈 (Y15 RL)",
        VisionDetectedClass.Black => "亮黃燈 (Y16 YL)",
        _ => "不亮燈 (RL/YL/GL OFF)"
    };

    // 可調時序參數（預設符合 Step2 規範，單元測試可調小加速）
    public int HomeFlashDurationMs { get; set; } = 3000;
    public int ContinuousFeedDelayMs { get; set; } = 3000;
    public int ContinuousPartDetectDelayMs { get; set; } = 2000;
    public int ContinuousNoPartTimeoutMs { get; set; } = 10000;
    public int FlashHalfPeriodMs { get; set; } = 500;
    public int GripperClampDelayMs { get; set; } = 500;
    public int VacuumBlowDurationMs { get; set; } = 300;
    public int StepPollDelayMs { get; set; } = 50;
    public int MotionTimeoutMs { get; set; } = 8000;

    public bool IsSequenceRunning => _activeSequenceTask is { IsCompleted: false };

    public event Action? StateChanged;
    public event Action<string>? StatusLogged;
    public event Action<string>? ActionLogged;

    public IReadOnlyList<string> GetActionLogSnapshot()
    {
        lock (_logSync)
        {
            return _actionLogHistory.ToArray();
        }
    }

    public void ClearActionLogs()
    {
        lock (_logSync)
        {
            _actionLogHistory.Clear();
        }
        NotifyStateChanged();
    }

    public IReadOnlySet<string> GetCompletedStepIdsSnapshot()
    {
        lock (_logSync)
        {
            return new HashSet<string>(_completedStepIds, StringComparer.Ordinal);
        }
    }

    public IReadOnlySet<string> GetCompletedSfcStepIdsSnapshot()
    {
        lock (_logSync)
        {
            return new HashSet<string>(_completedSfcStepIds, StringComparer.Ordinal);
        }
    }

    public IReadOnlySet<string> GetBreakpointsSnapshot()
    {
        lock (_logSync)
        {
            return new HashSet<string>(_breakpoints, StringComparer.Ordinal);
        }
    }

    public bool ToggleBreakpoint(string sfcStepId)
    {
        bool added;
        lock (_logSync)
        {
            if (_breakpoints.Contains(sfcStepId))
            {
                _breakpoints.Remove(sfcStepId);
                added = false;
            }
            else
            {
                _breakpoints.Add(sfcStepId);
                added = true;
            }
        }

        Log(added ? $"● 已設定暫停點：SFC 步序 [{sfcStepId}]" : $"○ 已取消暫停點：SFC 步序 [{sfcStepId}]");
        NotifyStateChanged();
        return added;
    }

    public void ClearAllBreakpoints()
    {
        lock (_logSync)
        {
            _breakpoints.Clear();
            _pauseOnNextStep = false;
        }
        Log("已清除所有 SFC 暫停點");
        ResumeFromBreakpoint();
    }

    /// <summary>
    /// 從暫停點繼續全速執行（直到下一個暫停點或流程結束）。
    /// </summary>
    public void ResumeFromBreakpoint()
    {
        TaskCompletionSource<bool>? gate;
        lock (_logSync)
        {
            _pauseOnNextStep = false;
            IsPausedAtBreakpoint = false;
            PausedSfcStepId = null;
            gate = _pauseGate;
            _pauseGate = null;
        }

        gate?.TrySetResult(true);
        NotifyStateChanged();
    }

    /// <summary>
    /// 單步執行：放行目前暫停的步序，並在進入下一個步序時自動再度暫停。
    /// </summary>
    public void StepNextFromBreakpoint()
    {
        TaskCompletionSource<bool>? gate;
        lock (_logSync)
        {
            _pauseOnNextStep = true;
            IsPausedAtBreakpoint = false;
            PausedSfcStepId = null;
            gate = _pauseGate;
            _pauseGate = null;
        }

        gate?.TrySetResult(true);
        NotifyStateChanged();
    }

    private async Task WaitIfBreakpointAsync(string sfcStepId, CancellationToken ct)
    {
        TaskCompletionSource<bool>? gate = null;
        lock (_logSync)
        {
            if (_breakpoints.Contains(sfcStepId) || _pauseOnNextStep)
            {
                _pauseOnNextStep = false;
                IsPausedAtBreakpoint = true;
                PausedSfcStepId = sfcStepId;
                gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _pauseGate = gate;
            }
        }

        if (gate is null)
        {
            return;
        }

        Log($"⏸ 已於 SFC 步序 [{sfcStepId}] 暫停（請按「繼續執行」或「單步執行」）");
        NotifyStateChanged();

        using (ct.Register(() => gate.TrySetCanceled(ct)))
        {
            await gate.Task.ConfigureAwait(false);
        }
    }

    public void AttachTransport(IFx3uPlcTransport? transport)
    {
        StopActiveSequenceInternal();
        _transport = transport;
        _emsCutExecuted = false;
        IsSoftwareEmsActive = false;
        IsHardwareEmsActive = false;

        if (transport is null || !transport.IsConnected)
        {
            IsVisionModeActive = false;
            _visionLampsInitialized = false;
            VisionClass = VisionDetectedClass.Null;
            VisionConfidence = 0;
            RunState = Station2RunState.Disconnected;
            StepName = "未連線";
        }
        else
        {
            RunState = Authority == ControlAuthority.MonitorOnly
                ? Station2RunState.MonitorObserving
                : Station2RunState.Standby;
            StepName = Authority == ControlAuthority.MonitorOnly
                ? "僅監控模式（待命觀察）"
                : "上位機接管（待機）";
        }

        NotifyStateChanged();
    }

    public void SetAuthority(ControlAuthority authority)
    {
        if (Authority == authority)
        {
            return;
        }

        StopActiveSequenceInternal();
        Authority = authority;

        if (_transport is { IsConnected: true })
        {
            if (IsEmergencyStopActive)
            {
                RunState = Station2RunState.EmergencyStop;
                StepName = "急停觸發（已切斷動力並保持夾持/吸取）";
            }
            else if (Authority == ControlAuthority.MonitorOnly)
            {
                RunState = Station2RunState.MonitorObserving;
                StepName = "僅監控模式（不發送 ForceY）";
            }
            else
            {
                RunState = RequiresHomeReturn || !LatestSnapshot.IsAtMechanicalHome
                    ? Station2RunState.NeedsHomeReturn
                    : Station2RunState.Standby;
                StepName = RunState == Station2RunState.Standby
                    ? "待機（位於機械原點）"
                    : "請先執行原點復歸";
            }
        }

        Log($"切換控制權：{authority}");
        NotifyStateChanged();
    }

    public void ResetCounters()
    {
        RedCount = 0;
        BlackCount = 0;
        Log("已歸零紅料／黑料／總計數器");
        NotifyStateChanged();
    }

    public static VisionDetectedClass ParseVisionClass(string? label)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            return VisionDetectedClass.Null;
        }

        string normalized = label.Trim();
        if (string.Equals(normalized, "Red", StringComparison.OrdinalIgnoreCase))
        {
            return VisionDetectedClass.Red;
        }

        if (string.Equals(normalized, "Black", StringComparison.OrdinalIgnoreCase))
        {
            return VisionDetectedClass.Black;
        }

        return VisionDetectedClass.Null;
    }

    /// <summary>
    /// 套用 Google Teachable Machine 視覺辨識結果並驅動三色塔燈（虛實同動）：
    /// Red → 亮紅燈 (Y15 RL=ON)；Black → 亮黃燈 (Y16 YL=ON)；NULL → 不亮燈 (RL/YL/GL 皆 OFF)。
    /// 僅在「上位機接管模式」、非急停且無自動流程執行中時對 PLC 送出 ForceY。
    /// </summary>
    public async Task ApplyVisionResultAsync(string? label, double confidence = 1.0, CancellationToken cancellationToken = default)
    {
        VisionDetectedClass detected = ParseVisionClass(label);
        double clampedConfidence = Math.Clamp(confidence, 0.0, 1.0);

        bool wasActive = IsVisionModeActive;
        VisionDetectedClass previousClass = VisionClass;

        IsVisionModeActive = true;
        VisionClass = detected;
        VisionConfidence = clampedConfidence;

        if (IsEmergencyStopActive)
        {
            NotifyStateChanged();
            return;
        }

        if (IsSequenceRunning)
        {
            NotifyStateChanged();
            return;
        }

        if (Authority == ControlAuthority.PcTakeover && _transport is { IsConnected: true } transport)
        {
            bool targetRl = detected == VisionDetectedClass.Red;
            bool targetYl = detected == VisionDetectedClass.Black;
            const bool targetGl = false;

            bool needsWrite = !_visionLampsInitialized
                || _lastWrittenVisionClass != detected
                || LatestSnapshot.RedLampOn != targetRl
                || LatestSnapshot.YellowLampOn != targetYl
                || LatestSnapshot.GreenLampOn != targetGl;

            if (needsWrite)
            {
                await transport.ForceYAsync(Station2IoMap.Y_RedLamp_RL, targetRl, cancellationToken).ConfigureAwait(false);
                await transport.ForceYAsync(Station2IoMap.Y_YellowLamp_YL, targetYl, cancellationToken).ConfigureAwait(false);
                await transport.ForceYAsync(Station2IoMap.Y_GreenLamp_GL, targetGl, cancellationToken).ConfigureAwait(false);

                _visionLampsInitialized = true;
                _lastWrittenVisionClass = detected;

                if (!wasActive || previousClass != detected)
                {
                    Log($"視覺辨識 [{VisionLabelText}] ({clampedConfidence * 100:0.#}%) → {VisionLampAction}");
                }
            }

            StepName = $"視覺辨識：{VisionLabelText} → {VisionLampAction}";
        }
        else if (!wasActive || previousClass != detected)
        {
            Log($"收到視覺辨識 [{VisionLabelText}] ({clampedConfidence * 100:0.#}%)（目前為{Authority}，尚未驅動實體 PLC 燈號）");
        }

        NotifyStateChanged();
    }

    /// <summary>
    /// 關閉視覺辨識模式，並在上位機接管待機狀態下恢復原點待機綠燈。
    /// </summary>
    public async Task StopVisionModeAsync(CancellationToken cancellationToken = default)
    {
        bool wasActive = IsVisionModeActive;
        IsVisionModeActive = false;
        _visionLampsInitialized = false;
        VisionClass = VisionDetectedClass.Null;
        VisionConfidence = 0;

        if (Authority == ControlAuthority.PcTakeover &&
            _transport is { IsConnected: true } transport &&
            !IsEmergencyStopActive &&
            !IsSequenceRunning)
        {
            bool standbyGl = LatestSnapshot.IsAtMechanicalHome && !RequiresHomeReturn;
            await transport.ForceYAsync(Station2IoMap.Y_RedLamp_RL, false, cancellationToken).ConfigureAwait(false);
            await transport.ForceYAsync(Station2IoMap.Y_YellowLamp_YL, false, cancellationToken).ConfigureAwait(false);
            await transport.ForceYAsync(Station2IoMap.Y_GreenLamp_GL, standbyGl, cancellationToken).ConfigureAwait(false);
            StepName = standbyGl ? "待機（位於機械原點，可啟動）" : "未位於機械原點，請先執行原點復歸";
        }

        if (wasActive)
        {
            Log("已停止視覺辨識模式");
        }

        NotifyStateChanged();
    }

    /// <summary>
    /// 由主輪詢迴圈傳入最新 X/Y 狀態快照，更新感測資訊、急停聯鎖與僅監控模式推論。
    /// </summary>
    public async Task ProcessIoSnapshotAsync(Station2IoSnapshot snapshot)
    {
        LatestSnapshot = snapshot;
        IsHardwareEmsActive = snapshot.IsHardwareEmsTripped;

        // 記錄目前進料感測到的工件顏色與姿勢（有料時即時更新）
        if (snapshot.HasPart)
        {
            _latchedWorkpieceColor = snapshot.DetectedColor;
            _latchedWorkpiecePosture = snapshot.DetectedPosture;
        }

        // 1. 急停互鎖檢查（實體 X17=OFF 或 軟體急停）
        if (IsEmergencyStopActive)
        {
            RequiresHomeReturn = true;
            if (IsSequenceRunning)
            {
                StopActiveSequenceInternal();
            }

            RunState = Station2RunState.EmergencyStop;
            StepName = IsHardwareEmsActive && IsSoftwareEmsActive
                ? "急停鎖定（實體 X17 + 軟體急停）"
                : (IsHardwareEmsActive ? "急停鎖定（實體 EMS X17=OFF）" : "急停鎖定（軟體急停）");

            // 僅在「上位機接管模式」才由 C# 送出急停斷電（保持 Y3 夾爪夾 / Y5 真空吸）
            if (Authority == ControlAuthority.PcTakeover && !_emsCutExecuted && _transport is { IsConnected: true })
            {
                _emsCutExecuted = true;
                await ExecuteEmergencyPowerCutAsync(_transport).ConfigureAwait(false);
            }

            NotifyStateChanged();
            return;
        }

        _emsCutExecuted = false;

        // 2. 僅監控模式：只觀測推論步進與完成排料計數，絕不送出 ForceY
        if (Authority == ControlAuthority.MonitorOnly)
        {
            RunState = Station2RunState.MonitorObserving;
            UpdateMonitorOnlyInference(snapshot);
            NotifyStateChanged();
            return;
        }

        // 3. 上位機接管模式（非自動流程執行中時更新待機／需復歸狀態）
        if (!IsSequenceRunning)
        {
            if (IsVisionModeActive)
            {
                RunState = Station2RunState.Standby;
                StepName = $"視覺辨識：{VisionLabelText} → {VisionLampAction}";
            }
            else if (RequiresHomeReturn || !snapshot.IsAtMechanicalHome)
            {
                RunState = Station2RunState.NeedsHomeReturn;
                StepName = RequiresHomeReturn
                    ? "急停已解除，請先執行原點復歸"
                    : "未位於機械原點，請先執行原點復歸";
            }
            else
            {
                RunState = Station2RunState.Standby;
                StepName = "待機（位於機械原點，可啟動）";
            }
        }

        NotifyStateChanged();
    }

    /// <summary>
    /// 觸發軟體急停：停止運轉，若為上位機接管模式則切斷動力輸出並保持 Y3(C+) / Y5(D+)。
    /// </summary>
    public async Task TriggerSoftwareEmergencyStopAsync()
    {
        IsSoftwareEmsActive = true;
        RequiresHomeReturn = true;
        IsVisionModeActive = false;
        _visionLampsInitialized = false;
        StopActiveSequenceInternal();

        RunState = Station2RunState.EmergencyStop;
        ActiveSfcStepId = "22";
        TraceLine();
        StepName = "急停鎖定（軟體急停觸發）";
        Log("軟體急停觸發：停止運轉，切斷移動動力並保持 Y3(夾爪夾) / Y5(真空吸)");

        if (Authority == ControlAuthority.PcTakeover && _transport is { IsConnected: true })
        {
            _emsCutExecuted = true;
            await ExecuteEmergencyPowerCutAsync(_transport).ConfigureAwait(false);
        }

        NotifyStateChanged();
    }

    /// <summary>
    /// 解除軟體急停（若實體 X17 仍為 OFF 則持續保持急停；解除後仍須執行原點復歸）。
    /// </summary>
    public void ReleaseSoftwareEmergencyStop()
    {
        IsSoftwareEmsActive = false;
        if (!IsHardwareEmsActive)
        {
            _emsCutExecuted = false;
            RunState = Authority == ControlAuthority.PcTakeover
                ? Station2RunState.NeedsHomeReturn
                : Station2RunState.MonitorObserving;
            StepName = Authority == ControlAuthority.PcTakeover
                ? "急停已解除，請執行原點復歸"
                : "僅監控模式（急停已解除）";
            Log("軟體急停已解除（需執行原點復歸後方可啟動工作模式）");
        }
        NotifyStateChanged();
    }

    /// <summary>
    /// 啟動原點復歸（僅上位機接管模式且非急停時可用）。
    /// YL(Y16) 0.5 秒閃爍至少 3 秒，依安全防撞順序回到機械原點。
    /// </summary>
    public Task StartHomeReturnAsync()
    {
        EnsureTakeoverReady(requireHome: false);
        IsVisionModeActive = false;
        _visionLampsInitialized = false;
        return RunSequenceAsync(Station2RunState.Homing, RunHomeSequenceCoreAsync);
    }

    /// <summary>
    /// 啟動工作模式（單一循環／連續循環／翻料指定功能）。
    /// 必須已位於機械原點、無急停、且已解除復歸鎖定。
    /// </summary>
    public Task StartWorkModeAsync(PanelWorkMode mode)
    {
        EnsureTakeoverReady(requireHome: true);
        IsVisionModeActive = false;
        _visionLampsInitialized = false;

        return mode switch
        {
            PanelWorkMode.SingleCycle => RunSequenceAsync(Station2RunState.SingleCycle, RunSingleCycleCoreAsync),
            PanelWorkMode.ContinuousCycle => RunSequenceAsync(Station2RunState.ContinuousCycle, RunContinuousCycleCoreAsync),
            PanelWorkMode.FlipOnly => RunSequenceAsync(Station2RunState.FlipOnly, RunFlipOnlyCoreAsync),
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };
    }

    /// <summary>
    /// 停止目前自動流程並回復待機／待復歸狀態（不觸發急停鎖定）。
    /// </summary>
    public void StopSequence()
    {
        StopActiveSequenceInternal();
        if (Authority == ControlAuthority.PcTakeover && !IsEmergencyStopActive)
        {
            RunState = LatestSnapshot.IsAtMechanicalHome && !RequiresHomeReturn
                ? Station2RunState.Standby
                : Station2RunState.NeedsHomeReturn;
            StepName = "流程已手動中止";
            Log("已中止目前自動流程");
            NotifyStateChanged();
        }
    }

    /// <summary>
    /// 手動安全點動（僅上位機接管模式、非急停、且無自動流程執行時可用）。
    /// 強制執行雙線圈互斥保護（A+/A-、C+/C-、D+/D-、R1/R2 不可同時 ON）。
    /// </summary>
    public async Task ManualJogAsync(ManualActuatorAction action, CancellationToken cancellationToken = default)
    {
        EnsureTakeoverReady(requireHome: false);
        IFx3uPlcTransport transport = _transport!;

        switch (action)
        {
            case ManualActuatorAction.VerticalUp:
                TraceLine();
                await transport.ForceYAsync(Station2IoMap.Y_VerticalDown_Am, false, cancellationToken).ConfigureAwait(false);
                await transport.ForceYAsync(Station2IoMap.Y_VerticalUp_Ap, true, cancellationToken).ConfigureAwait(false);
                StepName = "手動點動：垂直缸上升 (Y0 A+)";
                break;

            case ManualActuatorAction.VerticalDown:
                TraceLine();
                await transport.ForceYAsync(Station2IoMap.Y_VerticalUp_Ap, false, cancellationToken).ConfigureAwait(false);
                await transport.ForceYAsync(Station2IoMap.Y_VerticalDown_Am, true, cancellationToken).ConfigureAwait(false);
                StepName = "手動點動：垂直缸下降 (Y1 A-)";
                break;

            case ManualActuatorAction.RotaryToFeed:
                TraceLine();
                await transport.ForceYAsync(Station2IoMap.Y_RotaryToFeed_B, true, cancellationToken).ConfigureAwait(false);
                StepName = "手動點動：迴轉缸至進料端 (Y2 B=ON)";
                break;

            case ManualActuatorAction.RotaryToDischarge:
                TraceLine();
                await transport.ForceYAsync(Station2IoMap.Y_RotaryToFeed_B, false, cancellationToken).ConfigureAwait(false);
                StepName = "手動點動：迴轉缸回出料端 (Y2 B=OFF)";
                break;

            case ManualActuatorAction.GripperClose:
                TraceLine();
                await transport.ForceYAsync(Station2IoMap.Y_GripperOpen_Cm, false, cancellationToken).ConfigureAwait(false);
                await transport.ForceYAsync(Station2IoMap.Y_GripperClose_Cp, true, cancellationToken).ConfigureAwait(false);
                StepName = "手動點動：氣壓夾爪夾料 (Y3 C+)";
                break;

            case ManualActuatorAction.GripperOpen:
                TraceLine();
                await transport.ForceYAsync(Station2IoMap.Y_GripperClose_Cp, false, cancellationToken).ConfigureAwait(false);
                await transport.ForceYAsync(Station2IoMap.Y_GripperOpen_Cm, true, cancellationToken).ConfigureAwait(false);
                StepName = "手動點動：氣壓夾爪放鬆 (Y4 C-)";
                break;

            case ManualActuatorAction.VacuumSuck:
                TraceLine();
                await transport.ForceYAsync(Station2IoMap.Y_VacuumBlow_Dm, false, cancellationToken).ConfigureAwait(false);
                await transport.ForceYAsync(Station2IoMap.Y_VacuumSuck_Dp, true, cancellationToken).ConfigureAwait(false);
                StepName = "手動點動：真空吸盤吸取 (Y5 D+)";
                break;

            case ManualActuatorAction.VacuumBlow:
                TraceLine();
                await transport.ForceYAsync(Station2IoMap.Y_VacuumSuck_Dp, false, cancellationToken).ConfigureAwait(false);
                await transport.ForceYAsync(Station2IoMap.Y_VacuumBlow_Dm, true, cancellationToken).ConfigureAwait(false);
                StepName = "手動點動：真空吸盤放料 (Y10 D-)";
                break;

            case ManualActuatorAction.MotorForward:
                TraceLine();
                await transport.ForceYAsync(Station2IoMap.Y_MotorRev_R2, false, cancellationToken).ConfigureAwait(false);
                await transport.ForceYAsync(Station2IoMap.Y_MotorFwd_R1, true, cancellationToken).ConfigureAwait(false);
                StepName = "手動點動：迴轉馬達正轉 (Y6 R1)";
                break;

            case ManualActuatorAction.MotorReverse:
                TraceLine();
                await transport.ForceYAsync(Station2IoMap.Y_MotorFwd_R1, false, cancellationToken).ConfigureAwait(false);
                await transport.ForceYAsync(Station2IoMap.Y_MotorRev_R2, true, cancellationToken).ConfigureAwait(false);
                StepName = "手動點動：迴轉馬達反轉 (Y7 R2)";
                break;

            case ManualActuatorAction.MotorStop:
                TraceLine();
                await transport.ForceYAsync(Station2IoMap.Y_MotorFwd_R1, false, cancellationToken).ConfigureAwait(false);
                await transport.ForceYAsync(Station2IoMap.Y_MotorRev_R2, false, cancellationToken).ConfigureAwait(false);
                StepName = "手動點動：迴轉馬達停止 (Y6/Y7 OFF)";
                break;
        }

        Log(StepName);
        NotifyStateChanged();
    }

    private void EnsureTakeoverReady(bool requireHome)
    {
        if (_transport is null || !_transport.IsConnected)
        {
            throw new InvalidOperationException("尚未連線至 PLC 或離線模擬機台。");
        }

        if (Authority != ControlAuthority.PcTakeover)
        {
            throw new InvalidOperationException("目前為「僅監控模式」，請先切換至「上位機接管控制模式」後再操作。");
        }

        if (IsEmergencyStopActive)
        {
            throw new InvalidOperationException("緊急停止（EMS）觸發中，禁止啟動或點動操作。");
        }

        if (IsSequenceRunning)
        {
            throw new InvalidOperationException("已有自動流程執行中，請等待完成或先中止流程。");
        }

        if (requireHome && (RequiresHomeReturn || !LatestSnapshot.IsAtMechanicalHome))
        {
            throw new InvalidOperationException("機構尚未回到機械原點（或急停後尚未復歸），請先執行「原點復歸」。");
        }
    }

    private Task RunSequenceAsync(Station2RunState targetState, Func<IFx3uPlcTransport, CancellationToken, Task> body)
    {
        StopActiveSequenceInternal();
        _sequenceCts = new CancellationTokenSource();
        CancellationToken ct = _sequenceCts.Token;
        IFx3uPlcTransport transport = _transport!;

        RunState = targetState;
        NotifyStateChanged();

        _activeSequenceTask = Task.Run(async () =>
        {
            try
            {
                await body(transport, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 正常中止或急停取消
            }
            catch (Exception ex)
            {
                Log($"流程異常中止：{ex.Message}");
                StepName = $"流程異常：{ex.Message}";
                if (!IsEmergencyStopActive)
                {
                    RunState = Station2RunState.NeedsHomeReturn;
                }
                NotifyStateChanged();
            }
        }, ct);

        return _activeSequenceTask;
    }

    private async Task RunHomeSequenceCoreAsync(IFx3uPlcTransport transport, CancellationToken ct)
    {
        BeginFlow(FlowMonitorMode.HomeReturn);
        EnterStep("H1", "原點復歸：啟動黃燈閃爍 (YL) 與安全檢視");
        await transport.ForceYAsync(Station2IoMap.Y_GreenLamp_GL, false, ct).ConfigureAwait(false);
        await transport.ForceYAsync(Station2IoMap.Y_RedLamp_RL, false, ct).ConfigureAwait(false);

        using var flashCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task flashTask = FlashLampAsync(transport, Station2IoMap.Y_YellowLamp_YL, flashCts.Token);
        DateTime startUtc = DateTime.UtcNow;

        try
        {
            // H2. 停止馬達並讀取當前狀態
            EnterStep("H2", "原點復歸：停止馬達 (Y6/Y7 OFF) 並讀取 X/Y 狀態");
            await transport.ForceYAsync(Station2IoMap.Y_MotorFwd_R1, false, ct).ConfigureAwait(false);
            await transport.ForceYAsync(Station2IoMap.Y_MotorRev_R2, false, ct).ConfigureAwait(false);

            Station2IoSnapshot snap = await ReadSnapshotAsync(transport, ct).ConfigureAwait(false);

            // H3. 判斷夾爪是否處於夾持狀態：(Y3=ON 且 Y4=OFF) 或 X4(c0)=OFF
            bool isGripperClamping =
                (snap.GripperClampingOutput && !snap.Y[Station2IoMap.Y_GripperOpen_Cm]) ||
                !snap.GripperOpen;

            EnterStep("H3", isGripperClamping
                ? "原點復歸：判別夾爪處於「夾持狀態」→ 執行夾爪安全復歸分支 (H4A~H6A)"
                : "原點復歸：判別夾爪處於「打開狀態」→ 執行迴轉缸／真空吸盤復歸分支 (H4B~H5B)");

            if (isGripperClamping)
            {
                // H4A. 垂直缸上升至上端點 (X0) -> SFC 23
                EnterStep("H4A", "原點復歸[夾持中]：垂直缸上升至上端點 (Y0 A+ → X0 a1)", sfcStepId: "23");
                await WaitIfBreakpointAsync("23", ct).ConfigureAwait(false);
                await transport.ForceYAsync(Station2IoMap.Y_VerticalDown_Am, false, ct).ConfigureAwait(false);
                await transport.ForceYAsync(Station2IoMap.Y_VerticalUp_Ap, true, ct).ConfigureAwait(false);
                await WaitConditionAsync(transport, s => s.VerticalUp, "等待垂直缸到達上端點 (X0 a1)", ct).ConfigureAwait(false);
                await transport.ForceYAsync(Station2IoMap.Y_VerticalUp_Ap, false, ct).ConfigureAwait(false);

                // H5A. 迴轉馬達一律正轉至 X6 感應到位 -> SFC 24
                EnterStep("H5A", "原點復歸[夾持中]：迴轉馬達一律正轉至 X6 (Y6 R1 → X6 e1)", sfcStepId: "24");
                await WaitIfBreakpointAsync("24", ct).ConfigureAwait(false);
                await transport.ForceYAsync(Station2IoMap.Y_MotorRev_R2, false, ct).ConfigureAwait(false);
                await transport.ForceYAsync(Station2IoMap.Y_MotorFwd_R1, true, ct).ConfigureAwait(false);
                await WaitConditionAsync(transport, s => s.MotorAtFwd, "等待馬達正轉到位 (X6 e1)", ct).ConfigureAwait(false);
                await transport.ForceYAsync(Station2IoMap.Y_MotorFwd_R1, false, ct).ConfigureAwait(false);

                // H6A. 垂直缸下降至下端點 (X1) -> SFC 25，再打開夾爪 (X4) -> SFC 26
                EnterStep("H6A", "原點復歸[夾持中]：垂直缸下降 (Y1 A- → X1 a0)", sfcStepId: "25");
                await WaitIfBreakpointAsync("25", ct).ConfigureAwait(false);
                await transport.ForceYAsync(Station2IoMap.Y_VerticalUp_Ap, false, ct).ConfigureAwait(false);
                await transport.ForceYAsync(Station2IoMap.Y_VerticalDown_Am, true, ct).ConfigureAwait(false);
                await WaitConditionAsync(transport, s => s.VerticalDown, "等待垂直缸至下端點 (X1 a0)", ct).ConfigureAwait(false);
                await transport.ForceYAsync(Station2IoMap.Y_VerticalDown_Am, false, ct).ConfigureAwait(false);

                EnterStep("H6A", "原點復歸[夾持中]：打開夾爪 (Y4 C- → X4 c0)", sfcStepId: "26");
                await WaitIfBreakpointAsync("26", ct).ConfigureAwait(false);
                await transport.ForceYAsync(Station2IoMap.Y_GripperClose_Cp, false, ct).ConfigureAwait(false);
                await transport.ForceYAsync(Station2IoMap.Y_GripperOpen_Cm, true, ct).ConfigureAwait(false);
                await WaitConditionAsync(transport, s => s.GripperOpen, "等待夾爪張開極限 (X4 c0)", ct).ConfigureAwait(false);
                await transport.ForceYAsync(Station2IoMap.Y_GripperOpen_Cm, false, ct).ConfigureAwait(false);
            }
            else
            {
                // H4B. 迴轉缸回出料端 (Y2 OFF → X3 b0) -> SFC 23'
                EnterStep("H4B", "原點復歸[已打開]：迴轉缸回出料端 (Y2 B=OFF → X3 b0)", sfcStepId: "23'");
                await WaitIfBreakpointAsync("23'", ct).ConfigureAwait(false);
                await transport.ForceYAsync(Station2IoMap.Y_RotaryToFeed_B, false, ct).ConfigureAwait(false);
                await WaitConditionAsync(transport, s => s.RotaryAtDischarge, "等待迴轉缸回出料端 (X3 b0)", ct).ConfigureAwait(false);

                // H5B. 真空吸盤放料 (Y5 OFF, Y10 ON 300ms → Y10 OFF) -> SFC 24'
                EnterStep("H5B", "原點復歸[已打開]：真空吸盤放料 (Y5 D+=OFF, Y10 D-=ON 300ms)", sfcStepId: "24'");
                await WaitIfBreakpointAsync("24'", ct).ConfigureAwait(false);
                await transport.ForceYAsync(Station2IoMap.Y_VacuumSuck_Dp, false, ct).ConfigureAwait(false);
                await transport.ForceYAsync(Station2IoMap.Y_VacuumBlow_Dm, true, ct).ConfigureAwait(false);
                await Task.Delay(VacuumBlowDurationMs, ct).ConfigureAwait(false);
                await transport.ForceYAsync(Station2IoMap.Y_VacuumBlow_Dm, false, ct).ConfigureAwait(false);
            }

            // H7. 確保黃燈閃爍至少 3 秒 -> SFC 27
            EnterStep("H7", "原點復歸：確認黃燈閃爍滿 3 秒並回待機", sfcStepId: "27");
            await WaitIfBreakpointAsync("27", ct).ConfigureAwait(false);
            int elapsedMs = (int)(DateTime.UtcNow - startUtc).TotalMilliseconds;
            int remainingMs = HomeFlashDurationMs - elapsedMs;
            if (remainingMs > 0)
            {
                await Task.Delay(remainingMs, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            flashCts.Cancel();
            try { await flashTask.ConfigureAwait(false); } catch (OperationCanceledException) { }
            if (!ct.IsCancellationRequested)
            {
                await transport.ForceYAsync(Station2IoMap.Y_YellowLamp_YL, false, CancellationToken.None).ConfigureAwait(false);
            }
        }

        RequiresHomeReturn = false;
        await transport.ForceYAsync(Station2IoMap.Y_GreenLamp_GL, true, ct).ConfigureAwait(false);
        RunState = Station2RunState.Standby;
        CompleteFlow("原點復歸完成 → 待機（GL 亮）");
    }

    private async Task RunSingleCycleCoreAsync(IFx3uPlcTransport transport, CancellationToken ct)
    {
        BeginFlow(FlowMonitorMode.SingleCycle);
        EnterStep("S1", "單一循環：啟動運轉燈號 (GL OFF / RL ON)");
        await transport.ForceYAsync(Station2IoMap.Y_GreenLamp_GL, false, ct).ConfigureAwait(false);
        await transport.ForceYAsync(Station2IoMap.Y_RedLamp_RL, true, ct).ConfigureAwait(false);

        EnterStep("S2", "單一循環：等待進料座放置圓料 (X10 s0)");
        Station2IoSnapshot partSnap = await WaitConditionAsync(
            transport,
            s => s.HasPart,
            "等待進料感測器 s0",
            ct,
            timeoutMs: Timeout.Infinite).ConfigureAwait(false);

        await ExecuteSingleWorkpieceCycleAsync(transport, partSnap, stepPrefix: "S", ct).ConfigureAwait(false);

        EnterStep("S10", "單一循環：計數完成，回待機 (RL OFF / GL ON)");
        await transport.ForceYAsync(Station2IoMap.Y_RedLamp_RL, false, ct).ConfigureAwait(false);
        await transport.ForceYAsync(Station2IoMap.Y_GreenLamp_GL, true, ct).ConfigureAwait(false);
        RunState = Station2RunState.Standby;
        CompleteFlow("單一循環完成 → 回到待機（GL 亮）");
    }

    private async Task RunContinuousCycleCoreAsync(IFx3uPlcTransport transport, CancellationToken ct)
    {
        BeginFlow(FlowMonitorMode.ContinuousCycle);
        EnterStep("C1", "連續循環：啟動運轉燈號 (GL OFF / RL ON)");
        await transport.ForceYAsync(Station2IoMap.Y_GreenLamp_GL, false, ct).ConfigureAwait(false);
        await transport.ForceYAsync(Station2IoMap.Y_RedLamp_RL, true, ct).ConfigureAwait(false);

        bool firstItem = true;
        while (!ct.IsCancellationRequested)
        {
            if (!firstItem)
            {
                EnterStep("C10", $"連續循環：計數完成，進料延遲 {ContinuousFeedDelayMs / 1000.0:0.#} 秒");
                if (ContinuousFeedDelayMs > 0)
                {
                    await Task.Delay(ContinuousFeedDelayMs, ct).ConfigureAwait(false);
                }

                // 新一輪開始前重置該輪步驟高亮
                ResetFlowStepsForNextLoop("C1");
            }

            EnterStep("C2", $"連續循環：等待進料 (X10 s0)，{ContinuousNoPartTimeoutMs / 1000.0:0.#} 秒無料自動終止");
            Station2IoSnapshot? partSnap = await WaitForPartOrTimeoutAsync(transport, ContinuousNoPartTimeoutMs, ct).ConfigureAwait(false);
            if (partSnap is null)
            {
                Log("連續循環：逾時未偵測到進料 (s0=OFF)，自動結束並回到待機");
                break;
            }

            // 連續模式安全防夾手延遲：X10 感應到料件後延遲 2 秒再重新確認料件與判讀
            if (ContinuousPartDetectDelayMs > 0)
            {
                StepName = $"[C2] 連續循環：X10 已感應到料件，防夾手安全延遲 {ContinuousPartDetectDelayMs / 1000.0:0.#} 秒";
                Log(StepName);
                NotifyStateChanged();
                await Task.Delay(ContinuousPartDetectDelayMs, ct).ConfigureAwait(false);

                partSnap = await ReadSnapshotAsync(transport, ct).ConfigureAwait(false);
                if (!partSnap.HasPart)
                {
                    Log("連續循環：2 秒安全延遲後未偵測到料件 (X10=OFF)，重新等待進料");
                    continue;
                }
            }

            await ExecuteSingleWorkpieceCycleAsync(transport, partSnap, stepPrefix: "C", ct).ConfigureAwait(false);
            await transport.ForceYAsync(Station2IoMap.Y_RedLamp_RL, true, ct).ConfigureAwait(false);
            firstItem = false;
        }

        EnterStep("C11", "連續循環：終止並回待機 (RL OFF / GL ON)");
        await transport.ForceYAsync(Station2IoMap.Y_RedLamp_RL, false, ct).ConfigureAwait(false);
        await transport.ForceYAsync(Station2IoMap.Y_GreenLamp_GL, true, ct).ConfigureAwait(false);
        RunState = Station2RunState.Standby;
        CompleteFlow("連續循環結束 → 回到待機（GL 亮）");
    }

    private async Task RunFlipOnlyCoreAsync(IFx3uPlcTransport transport, CancellationToken ct)
    {
        BeginFlow(FlowMonitorMode.FlipOnly);
        EnterStep("F1", "指定翻料：啟動紅燈閃爍 (GL OFF / RL 0.5s 閃爍)");
        await transport.ForceYAsync(Station2IoMap.Y_GreenLamp_GL, false, ct).ConfigureAwait(false);

        using var flashCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task flashTask = FlashLampAsync(transport, Station2IoMap.Y_RedLamp_RL, flashCts.Token);

        try
        {
            await ExecuteFlipSubSequenceAsync(transport, "F2", "F3", "F4", "F5", isFlipOnlyMode: true, ct).ConfigureAwait(false);
        }
        finally
        {
            flashCts.Cancel();
            try { await flashTask.ConfigureAwait(false); } catch (OperationCanceledException) { }
            if (!ct.IsCancellationRequested)
            {
                await transport.ForceYAsync(Station2IoMap.Y_RedLamp_RL, false, CancellationToken.None).ConfigureAwait(false);
            }
        }

        EnterStep("F6", "指定翻料：完成回待機 (RL OFF / GL ON)");
        await transport.ForceYAsync(Station2IoMap.Y_GreenLamp_GL, true, ct).ConfigureAwait(false);
        RunState = Station2RunState.Standby;
        CompleteFlow("翻料功能完成 → 回到待機（GL 亮）");
    }

    private async Task ExecuteSingleWorkpieceCycleAsync(
        IFx3uPlcTransport transport,
        Station2IoSnapshot partSnap,
        string stepPrefix,
        CancellationToken ct)
    {
        WorkpieceColor color = partSnap.DetectedColor;
        WorkpiecePosture posture = partSnap.DetectedPosture;
        _latchedWorkpieceColor = color;
        _latchedWorkpiecePosture = posture;

        string colorText = color == WorkpieceColor.Red ? "紅色圓料" : "黑色圓料";
        string postureText = posture == WorkpiecePosture.OpeningUp ? "開口朝上" : "開口朝下";
        EnterStep($"{stepPrefix}3", $"判讀完成：{colorText} / {postureText}", sfcStepId: "2");
        await WaitIfBreakpointAsync("2", ct).ConfigureAwait(false);

        // 黑色圓料：紅燈 RL 以 0.5 秒亮 / 0.5 秒滅閃爍直到排料完成 (SFC 3')
        CancellationTokenSource? blackFlashCts = null;
        Task? blackFlashTask = null;
        if (color == WorkpieceColor.Black)
        {
            EnterStep($"{stepPrefix}3", "黑色圓料：紅燈 RL 0.5s 閃爍警示", sfcStepId: "3'");
            await WaitIfBreakpointAsync("3'", ct).ConfigureAwait(false);
            blackFlashCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            blackFlashTask = FlashLampAsync(transport, Station2IoMap.Y_RedLamp_RL, blackFlashCts.Token);
        }

        try
        {
            // 若開口朝下，先以氣壓夾爪夾取並翻轉使開口朝上 (SFC 3~7)
            if (posture == WorkpiecePosture.OpeningDown)
            {
                await ExecuteFlipSubSequenceAsync(
                    transport,
                    $"{stepPrefix}4",
                    $"{stepPrefix}5",
                    $"{stepPrefix}6",
                    $"{stepPrefix}7",
                    isFlipOnlyMode: false,
                    ct).ConfigureAwait(false);
                _latchedWorkpiecePosture = WorkpiecePosture.OpeningUp;
            }

            // 迴轉旋臂至進料端 (SFC 8) -> 真空吸盤吸取 (SFC 9)
            EnterStep($"{stepPrefix}8", $"{colorText}：迴轉缸至進料端 (Y2 B=ON → X2 b1)", sfcStepId: "8");
            await WaitIfBreakpointAsync("8", ct).ConfigureAwait(false);
            await transport.ForceYAsync(Station2IoMap.Y_RotaryToFeed_B, true, ct).ConfigureAwait(false);
            await WaitConditionAsync(transport, s => s.RotaryAtFeed, "等待迴轉缸到達進料端 (b1)", ct).ConfigureAwait(false);

            EnterStep($"{stepPrefix}8", $"{colorText}：真空吸盤吸取 (Y5 D+ → X5 ps1)", sfcStepId: "9");
            await WaitIfBreakpointAsync("9", ct).ConfigureAwait(false);
            await transport.ForceYAsync(Station2IoMap.Y_VacuumBlow_Dm, false, ct).ConfigureAwait(false);
            await transport.ForceYAsync(Station2IoMap.Y_VacuumSuck_Dp, true, ct).ConfigureAwait(false);
            await WaitConditionAsync(transport, s => s.VacuumGripped, "等待真空壓力開關確認 (ps1)", ct).ConfigureAwait(false);

            // 迴轉缸回出料座 (SFC 10) -> 吹氣排料 (SFC 11)
            EnterStep($"{stepPrefix}9", $"{colorText}：迴轉缸回出料座 (Y2 OFF → X3 b0)", sfcStepId: "10");
            await WaitIfBreakpointAsync("10", ct).ConfigureAwait(false);
            await transport.ForceYAsync(Station2IoMap.Y_RotaryToFeed_B, false, ct).ConfigureAwait(false);
            await WaitConditionAsync(transport, s => s.RotaryAtDischarge, "等待迴轉缸到達出料端 (b0)", ct).ConfigureAwait(false);

            EnterStep($"{stepPrefix}9", $"{colorText}：出料座吹氣排料 (Y10 D-)", sfcStepId: "11");
            await WaitIfBreakpointAsync("11", ct).ConfigureAwait(false);
            await transport.ForceYAsync(Station2IoMap.Y_VacuumSuck_Dp, false, ct).ConfigureAwait(false);
            await transport.ForceYAsync(Station2IoMap.Y_VacuumBlow_Dm, true, ct).ConfigureAwait(false);
            await Task.Delay(VacuumBlowDurationMs, ct).ConfigureAwait(false);
            await transport.ForceYAsync(Station2IoMap.Y_VacuumBlow_Dm, false, ct).ConfigureAwait(false);

            if (color == WorkpieceColor.Red)
            {
                RedCount++;
            }
            else if (color == WorkpieceColor.Black)
            {
                BlackCount++;
            }

            EnterStep(stepPrefix == "S" ? "S10" : "C10", $"完成排料：{colorText}（模式判別／清除記憶）", sfcStepId: "12");
            await WaitIfBreakpointAsync("12", ct).ConfigureAwait(false);
            Log($"完成排料：{colorText}（紅料={RedCount}、黑料={BlackCount}、總計={TotalCount}）");
            NotifyStateChanged();
        }
        finally
        {
            if (blackFlashCts is not null && blackFlashTask is not null)
            {
                blackFlashCts.Cancel();
                try { await blackFlashTask.ConfigureAwait(false); } catch (OperationCanceledException) { }
                blackFlashCts.Dispose();
            }
        }
    }

    private async Task ExecuteFlipSubSequenceAsync(
        IFx3uPlcTransport transport,
        string clampStepId,
        string upStepId,
        string flipStepId,
        string downReleaseStepId,
        bool isFlipOnlyMode,
        CancellationToken ct)
    {
        string sfcClamp = isFlipOnlyMode ? "3''" : "3";
        string sfcUp = isFlipOnlyMode ? "4''" : "4";
        string sfcFlip = isFlipOnlyMode ? "5''" : "5";
        string sfcDown = isFlipOnlyMode ? "6''" : "6";
        string sfcRelease = isFlipOnlyMode ? "7''" : "7";

        EnterStep(clampStepId, "翻料動作：氣壓夾爪夾料 (Y3 C+ → X4=OFF + 夾緊延遲)", sfcStepId: sfcClamp);
        await WaitIfBreakpointAsync(sfcClamp, ct).ConfigureAwait(false);
        await transport.ForceYAsync(Station2IoMap.Y_GripperOpen_Cm, false, ct).ConfigureAwait(false);
        await transport.ForceYAsync(Station2IoMap.Y_GripperClose_Cp, true, ct).ConfigureAwait(false);
        await WaitConditionAsync(transport, s => !s.GripperOpen, "等待夾爪離開全開點 (c0=OFF)", ct).ConfigureAwait(false);
        if (GripperClampDelayMs > 0)
        {
            await Task.Delay(GripperClampDelayMs, ct).ConfigureAwait(false);
        }

        EnterStep(upStepId, "翻料動作：垂直缸上升至上端點 (Y0 A+ → X0 a1)", sfcStepId: sfcUp);
        await WaitIfBreakpointAsync(sfcUp, ct).ConfigureAwait(false);
        await transport.ForceYAsync(Station2IoMap.Y_VerticalDown_Am, false, ct).ConfigureAwait(false);
        await transport.ForceYAsync(Station2IoMap.Y_VerticalUp_Ap, true, ct).ConfigureAwait(false);
        Station2IoSnapshot upSnap = await WaitConditionAsync(transport, s => s.VerticalUp, "等待垂直缸到達上端點 (X0 a1)", ct).ConfigureAwait(false);
        await transport.ForceYAsync(Station2IoMap.Y_VerticalUp_Ap, false, ct).ConfigureAwait(false);

        if (upSnap.MotorAtFwd)
        {
            EnterStep(flipStepId, "翻料動作：感應到 X6 → 迴轉馬達反轉翻面 (Y7 R2 → X7 e0)", sfcStepId: sfcFlip);
            await WaitIfBreakpointAsync(sfcFlip, ct).ConfigureAwait(false);
            await transport.ForceYAsync(Station2IoMap.Y_MotorFwd_R1, false, ct).ConfigureAwait(false);
            await transport.ForceYAsync(Station2IoMap.Y_MotorRev_R2, true, ct).ConfigureAwait(false);
            await WaitConditionAsync(transport, s => s.MotorAtRev, "等待馬達反轉到位 (X7 e0)", ct).ConfigureAwait(false);
            await transport.ForceYAsync(Station2IoMap.Y_MotorRev_R2, false, ct).ConfigureAwait(false);
        }
        else
        {
            EnterStep(flipStepId, "翻料動作：感應到 X7 → 迴轉馬達正轉翻面 (Y6 R1 → X6 e1)", sfcStepId: sfcFlip);
            await WaitIfBreakpointAsync(sfcFlip, ct).ConfigureAwait(false);
            await transport.ForceYAsync(Station2IoMap.Y_MotorRev_R2, false, ct).ConfigureAwait(false);
            await transport.ForceYAsync(Station2IoMap.Y_MotorFwd_R1, true, ct).ConfigureAwait(false);
            await WaitConditionAsync(transport, s => s.MotorAtFwd, "等待馬達正轉到位 (X6 e1)", ct).ConfigureAwait(false);
            await transport.ForceYAsync(Station2IoMap.Y_MotorFwd_R1, false, ct).ConfigureAwait(false);
        }

        EnterStep(downReleaseStepId, "翻料動作：垂直缸下降 (Y1 A- → X1 a0)", sfcStepId: sfcDown);
        await WaitIfBreakpointAsync(sfcDown, ct).ConfigureAwait(false);
        await transport.ForceYAsync(Station2IoMap.Y_VerticalUp_Ap, false, ct).ConfigureAwait(false);
        await transport.ForceYAsync(Station2IoMap.Y_VerticalDown_Am, true, ct).ConfigureAwait(false);
        await WaitConditionAsync(transport, s => s.VerticalDown, "等待垂直缸回下端點 (X1 a0)", ct).ConfigureAwait(false);
        await transport.ForceYAsync(Station2IoMap.Y_VerticalDown_Am, false, ct).ConfigureAwait(false);

        EnterStep(downReleaseStepId, "翻料動作：氣壓夾爪放鬆張開 (Y4 C- → X4 c0)", sfcStepId: sfcRelease);
        await WaitIfBreakpointAsync(sfcRelease, ct).ConfigureAwait(false);
        await transport.ForceYAsync(Station2IoMap.Y_GripperClose_Cp, false, ct).ConfigureAwait(false);
        await transport.ForceYAsync(Station2IoMap.Y_GripperOpen_Cm, true, ct).ConfigureAwait(false);
        await WaitConditionAsync(transport, s => s.GripperOpen, "等待夾爪張開極限 (X4 c0)", ct).ConfigureAwait(false);
        await transport.ForceYAsync(Station2IoMap.Y_GripperOpen_Cm, false, ct).ConfigureAwait(false);
    }

    private async Task ExecuteEmergencyPowerCutAsync(IFx3uPlcTransport transport)
    {
        try
        {
            foreach (int yIndex in Station2IoMap.EmergencyCutOutputs)
            {
                await transport.ForceYAsync(yIndex, false).ConfigureAwait(false);
            }

            await transport.ForceYAsync(Station2IoMap.Y_RedLamp_RL, false).ConfigureAwait(false);
            await transport.ForceYAsync(Station2IoMap.Y_YellowLamp_YL, false).ConfigureAwait(false);
            await transport.ForceYAsync(Station2IoMap.Y_GreenLamp_GL, false).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log($"急停斷電通訊異常：{ex.Message}");
        }
    }

    private async Task FlashLampAsync(IFx3uPlcTransport transport, int lampYIndex, CancellationToken ct)
    {
        bool state = true;
        while (!ct.IsCancellationRequested)
        {
            await transport.ForceYAsync(lampYIndex, state, ct).ConfigureAwait(false);
            state = !state;
            await Task.Delay(FlashHalfPeriodMs, ct).ConfigureAwait(false);
        }
    }

    private async Task<Station2IoSnapshot> ReadSnapshotAsync(IFx3uPlcTransport transport, CancellationToken ct)
    {
        bool[] x = await transport.ReadXAsync(ct).ConfigureAwait(false);
        bool[] y = await transport.ReadYAsync(ct).ConfigureAwait(false);
        var snap = new Station2IoSnapshot(x, y);
        LatestSnapshot = snap;

        if (snap.IsHardwareEmsTripped)
        {
            IsHardwareEmsActive = true;
            RequiresHomeReturn = true;
            throw new OperationCanceledException("偵測到實體緊急停止 (X17=OFF)");
        }

        return snap;
    }

    private async Task<Station2IoSnapshot> WaitConditionAsync(
        IFx3uPlcTransport transport,
        Func<Station2IoSnapshot, bool> predicate,
        string description,
        CancellationToken ct,
        int? timeoutMs = null)
    {
        int effectiveTimeout = timeoutMs ?? MotionTimeoutMs;
        DateTime deadline = effectiveTimeout == Timeout.Infinite
            ? DateTime.MaxValue
            : DateTime.UtcNow.AddMilliseconds(effectiveTimeout);

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            Station2IoSnapshot snap = await ReadSnapshotAsync(transport, ct).ConfigureAwait(false);
            if (predicate(snap))
            {
                return snap;
            }

            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException($"{description} 逾時（超過 {effectiveTimeout} ms）");
            }

            await Task.Delay(StepPollDelayMs, ct).ConfigureAwait(false);
        }
    }

    private async Task<Station2IoSnapshot?> WaitForPartOrTimeoutAsync(IFx3uPlcTransport transport, int timeoutMs, CancellationToken ct)
    {
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            Station2IoSnapshot snap = await ReadSnapshotAsync(transport, ct).ConfigureAwait(false);
            if (snap.HasPart)
            {
                return snap;
            }

            await Task.Delay(StepPollDelayMs, ct).ConfigureAwait(false);
        }

        return null;
    }

    private void UpdateMonitorOnlyInference(Station2IoSnapshot snap)
    {
        // 偵測出料座排料完成（Y10 放料上升緣 或 真空吸盤於出料端釋放）進行被動計數
        bool blowAtDischarge = snap.RotaryAtDischarge && snap.VacuumBlowOutput;
        bool vacuumReleasedAtDischarge = snap.RotaryAtDischarge && _prevVacuumHeldAtDischarge && !snap.VacuumGripped;

        if ((blowAtDischarge && !_prevVacuumBlowAtDischarge) || vacuumReleasedAtDischarge)
        {
            if (_latchedWorkpieceColor == WorkpieceColor.Red)
            {
                RedCount++;
                Log($"[監控計數] 偵測紅料完成排料（紅料={RedCount}、黑料={BlackCount}、總計={TotalCount}）");
                _latchedWorkpieceColor = WorkpieceColor.None;
            }
            else if (_latchedWorkpieceColor == WorkpieceColor.Black)
            {
                BlackCount++;
                Log($"[監控計數] 偵測黑料完成排料（紅料={RedCount}、黑料={BlackCount}、總計={TotalCount}）");
                _latchedWorkpieceColor = WorkpieceColor.None;
            }
        }

        _prevVacuumBlowAtDischarge = blowAtDischarge;
        _prevVacuumHeldAtDischarge = snap.RotaryAtDischarge && snap.VacuumGripped;

        // 依目前 X/Y 推論步進階段顯示
        if (snap.YellowLampOn)
        {
            StepName = "僅監控：原點復歸中（YL 亮）";
        }
        else if (snap.Y[Station2IoMap.Y_MotorFwd_R1] || snap.Y[Station2IoMap.Y_VerticalUp_Ap])
        {
            StepName = "僅監控：夾爪翻料動作中";
        }
        else if (snap.RotaryAtFeed || snap.Y[Station2IoMap.Y_RotaryToFeed_B])
        {
            StepName = snap.VacuumGripped ? "僅監控：進料端真空已吸取" : "僅監控：迴轉旋臂前往進料端取料";
        }
        else if (snap.VacuumBlowOutput && snap.RotaryAtDischarge)
        {
            StepName = "僅監控：出料座排料中";
        }
        else if (snap.RedLampOn)
        {
            StepName = snap.HasPart ? "僅監控：運轉中（已感測進料）" : "僅監控：運轉中（等待進料 s0）";
        }
        else if (snap.IsAtMechanicalHome)
        {
            StepName = "僅監控：待機（位於機械原點）";
        }
        else
        {
            StepName = "僅監控：非機械原點狀態";
        }
    }

    private void StopActiveSequenceInternal()
    {
        if (_sequenceCts is not null)
        {
            try { _sequenceCts.Cancel(); } catch { }
            _sequenceCts.Dispose();
            _sequenceCts = null;
        }
    }

    private void BeginFlow(FlowMonitorMode mode)
    {
        lock (_logSync)
        {
            _completedStepIds.Clear();
            _completedSfcStepIds.Clear();
            IsPausedAtBreakpoint = false;
            PausedSfcStepId = null;
        }
        ActiveFlowMode = mode;
        ActiveStepId = null;
        ActiveSfcStepId = mode == FlowMonitorMode.HomeReturn ? "22" : "1";
        NotifyStateChanged();
    }

    private void ResetFlowStepsForNextLoop(string keepCompletedStepId)
    {
        lock (_logSync)
        {
            _completedStepIds.Clear();
            _completedStepIds.Add(keepCompletedStepId);
            _completedSfcStepIds.Clear();
        }
        ActiveStepId = null;
        ActiveSfcStepId = "2";
    }

    private void TraceLine([CallerFilePath] string sourceFile = "", [CallerLineNumber] int sourceLine = 0)
    {
        ActiveSourceFilePath = sourceFile;
        ActiveSourceLine = sourceLine;
    }

    private void EnterStep(
        string stepId,
        string description,
        string? sfcStepId = null,
        [CallerFilePath] string sourceFile = "",
        [CallerLineNumber] int sourceLine = 0)
    {
        lock (_logSync)
        {
            if (!string.IsNullOrEmpty(ActiveStepId))
            {
                _completedStepIds.Add(ActiveStepId);
            }
            if (!string.IsNullOrEmpty(sfcStepId) && !string.IsNullOrEmpty(ActiveSfcStepId) && ActiveSfcStepId != sfcStepId)
            {
                _completedSfcStepIds.Add(ActiveSfcStepId);
            }
            ActiveStepId = stepId;
            if (!string.IsNullOrEmpty(sfcStepId))
            {
                ActiveSfcStepId = sfcStepId;
            }
            ActiveSourceFilePath = sourceFile;
            ActiveSourceLine = sourceLine;
        }

        StepName = $"[{stepId}] {description}";
        Log($"[{stepId}] {description} (L{sourceLine})");
        NotifyStateChanged();
    }

    private void CompleteFlow(string summary)
    {
        lock (_logSync)
        {
            if (!string.IsNullOrEmpty(ActiveStepId))
            {
                _completedStepIds.Add(ActiveStepId);
            }
            if (!string.IsNullOrEmpty(ActiveSfcStepId))
            {
                _completedSfcStepIds.Add(ActiveSfcStepId);
            }
            ActiveStepId = null;
            ActiveSfcStepId = "1";
            IsPausedAtBreakpoint = false;
            PausedSfcStepId = null;
        }

        StepName = summary;
        Log(summary);
        NotifyStateChanged();
    }

    private void Log(string message)
    {
        string entry = $"[{DateTime.Now:HH:mm:ss.fff}] {message}";
        lock (_logSync)
        {
            if (_actionLogHistory.Count >= MaxActionLogEntries)
            {
                _actionLogHistory.RemoveAt(0);
            }
            _actionLogHistory.Add(entry);
        }

        ActionLogged?.Invoke(entry);
        StatusLogged?.Invoke(message);
    }

    private void NotifyStateChanged() => StateChanged?.Invoke();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopActiveSequenceInternal();
    }
}
