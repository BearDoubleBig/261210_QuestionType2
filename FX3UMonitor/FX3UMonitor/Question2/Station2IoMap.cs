namespace FX3UMonitor.Question2;

/// <summary>
/// 機電整合丙級第二題（顏色辨別與姿勢調整）I/O 點位定義表（對應 Step2.機丙_第二題_動作流程.txt）。
/// 索引 0~7 對應八進位 0~7，索引 8~15 對應八進位 10~17。
/// </summary>
public static class Station2IoMap
{
    // === 輸入 X0~X17 ===
    public const int X_VerticalUp_a1 = 0;       // X0
    public const int X_VerticalDown_a0 = 1;     // X1
    public const int X_RotaryFeed_b1 = 2;       // X2
    public const int X_RotaryDischarge_b0 = 3;  // X3
    public const int X_GripperOpen_c0 = 4;      // X4
    public const int X_VacuumSwitch_ps1 = 5;    // X5
    public const int X_MotorFwd_e1 = 6;         // X6
    public const int X_MotorRev_e0 = 7;         // X7
    public const int X_FeedSensor_s0 = 8;       // X10
    public const int X_PostureSensor_s1 = 9;    // X11 (ON=開口朝上, OFF=開口朝下)
    public const int X_ColorSensor_s2 = 10;     // X12 (ON=紅色, OFF=黑色)
    public const int X_Cos1_WorkMode = 11;      // X13 (ON=工作模式, OFF=復歸模式)
    public const int X_Cos2L_FlipMode = 12;     // X14 (ON=指定功能/翻料)
    public const int X_Cos2R_ContMode = 13;     // X15 (ON=連續循環)
    public const int X_StartReset = 14;         // X16 (ST/RST)
    public const int X_EmsNc = 15;              // X17 (EMS NC: ON=正常, OFF=急停觸發)

    // === 輸出 Y0~Y17 ===
    public const int Y_VerticalUp_Ap = 0;       // Y0  A+
    public const int Y_VerticalDown_Am = 1;     // Y1  A-
    public const int Y_RotaryToFeed_B = 2;      // Y2  B
    public const int Y_GripperClose_Cp = 3;     // Y3  C+
    public const int Y_GripperOpen_Cm = 4;      // Y4  C-
    public const int Y_VacuumSuck_Dp = 5;       // Y5  D+
    public const int Y_MotorFwd_R1 = 6;         // Y6  R1 (M+)
    public const int Y_MotorRev_R2 = 7;         // Y7  R2 (M-)
    public const int Y_VacuumBlow_Dm = 8;       // Y10 D-
    public const int Y_RedLamp_RL = 13;         // Y15 RL 紅燈
    public const int Y_YellowLamp_YL = 14;      // Y16 YL 黃燈
    public const int Y_GreenLamp_GL = 15;       // Y17 GL 綠燈

    /// <summary>
    /// 急停時必須立即切斷的移動／動力輸出點（刻意排除 Y3 夾爪夾料 與 Y5 真空吸盤吸，防止掉料）。
    /// </summary>
    public static readonly int[] EmergencyCutOutputs =
    [
        Y_VerticalUp_Ap,
        Y_VerticalDown_Am,
        Y_RotaryToFeed_B,
        Y_GripperOpen_Cm,
        Y_MotorFwd_R1,
        Y_MotorRev_R2,
        Y_VacuumBlow_Dm
    ];

    public static readonly string[] InputDescriptions =
    [
        "X0 (a1) 垂直缸上端點",
        "X1 (a0) 垂直缸下端點",
        "X2 (b1) 迴轉缸進料端點",
        "X3 (b0) 迴轉缸出料端點",
        "X4 (c0) 氣壓夾爪開極限",
        "X5 (ps1) 真空吸盤壓力開關",
        "X6 (e1) 迴轉馬達正轉端點",
        "X7 (e0) 迴轉馬達反轉端點",
        "X10 (s0) 進料感測器",
        "X11 (s1) 姿勢感測器(ON=朝上)",
        "X12 (s2) 顏色感測器(ON=紅色)",
        "X13 (COS1) 復歸/工作模式",
        "X14 (COS2_L) 單一/指定功能",
        "X15 (COS2_R) 單一/連續循環",
        "X16 (ST/RST) 啟動/復歸鈕",
        "X17 (EMS) 緊急停止(NC)"
    ];

    public static readonly string[] OutputDescriptions =
    [
        "Y0 (A+) 垂直缸上升",
        "Y1 (A-) 垂直缸下降",
        "Y2 (B) 迴轉缸轉至進料端",
        "Y3 (C+) 氣壓夾爪夾料",
        "Y4 (C-) 氣壓夾爪放鬆",
        "Y5 (D+) 真空吸盤吸",
        "Y6 (R1) 迴轉馬達正轉",
        "Y7 (R2) 迴轉馬達反轉",
        "Y10 (D-) 真空吸盤放",
        "Y11 (未使用)",
        "Y12 (未使用)",
        "Y13 (未使用)",
        "Y14 (未使用)",
        "Y15 (RL) 紅燈(運轉)",
        "Y16 (YL) 黃燈(復歸)",
        "Y17 (GL) 綠燈(待機)"
    ];
}

public enum WorkpieceColor
{
    None,
    Red,
    Black
}

public enum VisionDetectedClass
{
    Null,
    Red,
    Black
}

public enum WorkpiecePosture
{
    None,
    OpeningUp,
    OpeningDown
}

public enum PanelWorkMode
{
    SingleCycle,
    ContinuousCycle,
    FlipOnly
}

/// <summary>
/// 單次輪詢取得之第二題 I/O 語意快照。
/// </summary>
public sealed class Station2IoSnapshot
{
    public bool[] X { get; }
    public bool[] Y { get; }

    public Station2IoSnapshot(bool[] x, bool[] y)
    {
        X = x is { Length: 16 } ? (bool[])x.Clone() : new bool[16];
        Y = y is { Length: 16 } ? (bool[])y.Clone() : new bool[16];
    }

    public bool VerticalUp => X[Station2IoMap.X_VerticalUp_a1];
    public bool VerticalDown => X[Station2IoMap.X_VerticalDown_a0];
    public bool RotaryAtFeed => X[Station2IoMap.X_RotaryFeed_b1];
    public bool RotaryAtDischarge => X[Station2IoMap.X_RotaryDischarge_b0];
    public bool GripperOpen => X[Station2IoMap.X_GripperOpen_c0];
    public bool VacuumGripped => X[Station2IoMap.X_VacuumSwitch_ps1];
    public bool MotorAtFwd => X[Station2IoMap.X_MotorFwd_e1];
    public bool MotorAtRev => X[Station2IoMap.X_MotorRev_e0];

    public bool HasPart => X[Station2IoMap.X_FeedSensor_s0];
    public bool IsOpeningUp => HasPart && X[Station2IoMap.X_PostureSensor_s1];
    public bool IsRed => HasPart && X[Station2IoMap.X_ColorSensor_s2];

    public WorkpieceColor DetectedColor => !HasPart
        ? WorkpieceColor.None
        : (X[Station2IoMap.X_ColorSensor_s2] ? WorkpieceColor.Red : WorkpieceColor.Black);

    public WorkpiecePosture DetectedPosture => !HasPart
        ? WorkpiecePosture.None
        : (X[Station2IoMap.X_PostureSensor_s1] ? WorkpiecePosture.OpeningUp : WorkpiecePosture.OpeningDown);

    public bool IsCos1WorkMode => X[Station2IoMap.X_Cos1_WorkMode];
    public bool IsStartResetPressed => X[Station2IoMap.X_StartReset];

    /// <summary>
    /// 實體急停開關 (X17 NC)：OFF 代表急停觸發。
    /// </summary>
    public bool IsHardwareEmsTripped => !X[Station2IoMap.X_EmsNc];

    public PanelWorkMode PanelMode
    {
        get
        {
            if (X[Station2IoMap.X_Cos2L_FlipMode]) return PanelWorkMode.FlipOnly;
            if (X[Station2IoMap.X_Cos2R_ContMode]) return PanelWorkMode.ContinuousCycle;
            return PanelWorkMode.SingleCycle;
        }
    }

    /// <summary>
    /// 機械原點條件：垂直缸下位(a0) + 迴轉缸出料位(b0) + 夾爪張開(c0) + 夾爪位於水平端點(e0 或 e1)。
    /// </summary>
    public bool IsAtMechanicalHome => VerticalDown && RotaryAtDischarge && GripperOpen && (MotorAtRev || MotorAtFwd);

    public bool RedLampOn => Y[Station2IoMap.Y_RedLamp_RL];
    public bool YellowLampOn => Y[Station2IoMap.Y_YellowLamp_YL];
    public bool GreenLampOn => Y[Station2IoMap.Y_GreenLamp_GL];
    public bool GripperClampingOutput => Y[Station2IoMap.Y_GripperClose_Cp];
    public bool VacuumSuckOutput => Y[Station2IoMap.Y_VacuumSuck_Dp];
    public bool VacuumBlowOutput => Y[Station2IoMap.Y_VacuumBlow_Dm];
}
