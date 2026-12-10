namespace FX3UMonitor.Plc;

/// <summary>
/// 機電整合丙級第二題離線模擬器。
/// 依 Y0~Y17 輸出模擬氣壓缸、夾爪、真空吸盤與迴轉馬達之極限開關到位反應，
/// 並支援注入紅/黑 × 開口朝上/朝下工件與模擬實體急停 (X17 NC)。
/// </summary>
public sealed class SimulatedFx3uPlcTransport : IFx3uPlcTransport
{
    private readonly object _sync = new();
    private readonly bool[] _x = new bool[16];
    private readonly bool[] _y = new bool[16];

    private bool _isConnected;
    private bool _hasPart;
    private bool _partIsRed = true;
    private bool _partOpeningUp = true;
    private bool _partHeldByGripper;

    public bool IsConnected
    {
        get { lock (_sync) return _isConnected; }
    }

    public string ConnectionLabel => IsConnected ? "離線模擬機台" : "未連線";

    /// <summary>
    /// 模擬執行器動作延遲（毫秒）。測試時可設為 0 加速執行。
    /// </summary>
    public int ActuatorDelayMs { get; set; } = 120;

    public event Action<string, string>? CommunicationLogged;

    public SimulatedFx3uPlcTransport()
    {
        ResetToMechanicalHome();
    }

    public void Connect()
    {
        lock (_sync)
        {
            _isConnected = true;
        }
        Log("SIM", "已啟動離線模擬機台（位於機械原點，EMS 正常）");
    }

    public void Disconnect()
    {
        lock (_sync)
        {
            _isConnected = false;
        }
        Log("SIM", "已關閉離線模擬機台");
    }

    /// <summary>
    /// 重設模擬機台回到機械原點（a0, b0, c0, e0 = ON；EMS X17 NC = ON）。
    /// </summary>
    public void ResetToMechanicalHome()
    {
        lock (_sync)
        {
            Array.Clear(_x);
            Array.Clear(_y);

            _x[1] = true;   // X1: a0 垂直缸下端點
            _x[3] = true;   // X3: b0 迴轉缸出料端點
            _x[4] = true;   // X4: c0 氣壓夾爪開極限點
            _x[7] = true;   // X7: e0 迴轉馬達反轉端點
            _x[11] = true;  // X13(COS1): 預設工作模式 -> index 11! (注意: X10=8, X11=9, X12=10, X13=11)
            _x[15] = true;  // X17(EMS NC): 正常未觸發 = ON

            _hasPart = false;
            _partHeldByGripper = false;
            _y[15] = true;  // Y17(GL): 待機綠燈亮
        }
    }

    /// <summary>
    /// 模擬人工放置圓料至進料座。
    /// </summary>
    public void PlaceWorkpiece(bool isRed, bool openingUp)
    {
        lock (_sync)
        {
            _hasPart = true;
            _partIsRed = isRed;
            _partOpeningUp = openingUp;
            _partHeldByGripper = false;
            SyncWorkpieceSensorsLocked();
        }
        Log("SIM", $"放置模擬工件：{(isRed ? "紅色圓料" : "黑色圓料")} / {(openingUp ? "開口朝上" : "開口朝下")}");
    }

    /// <summary>
    /// 模擬移除進料座上的工件。
    /// </summary>
    public void ClearWorkpiece()
    {
        lock (_sync)
        {
            _hasPart = false;
            _partHeldByGripper = false;
            SyncWorkpieceSensorsLocked();
        }
        Log("SIM", "已清除進料座模擬工件");
    }

    /// <summary>
    /// 模擬實體緊急停止鈕 (X17 NC)：tripped=true 表示按下急停 (X17=OFF)。
    /// </summary>
    public void SetHardwareEmergencyStop(bool tripped)
    {
        lock (_sync)
        {
            _x[15] = !tripped; // X17 NC
        }
        Log("SIM", tripped ? "模擬實體急停觸發 (X17=OFF)" : "模擬實體急停解除 (X17=ON)");
    }

    /// <summary>
    /// 模擬實體面板選擇開關 COS1 (X13) 與 COS2 (X14/X15)。
    /// </summary>
    public void SetPanelSwitches(bool workMode, bool cos2Left, bool cos2Right)
    {
        lock (_sync)
        {
            _x[11] = workMode;  // X13 COS1
            _x[12] = cos2Left;  // X14 COS2_L
            _x[13] = cos2Right; // X15 COS2_R
        }
    }

    public Task<bool[]> ReadXAsync(CancellationToken cancellationToken = default)
    {
        EnsureConnected();
        lock (_sync)
        {
            return Task.FromResult((bool[])_x.Clone());
        }
    }

    public Task<bool[]> ReadYAsync(CancellationToken cancellationToken = default)
    {
        EnsureConnected();
        lock (_sync)
        {
            return Task.FromResult((bool[])_y.Clone());
        }
    }

    public async Task ForceYAsync(int index, bool turnOn, CancellationToken cancellationToken = default)
    {
        EnsureConnected();
        if (index is < 0 or > 15)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        lock (_sync)
        {
            _y[index] = turnOn;
        }

        // 只在動作輸出點變更時記錄，避免閃爍指示燈過度洗版
        if (index <= 8)
        {
            Log("SIM", $"Force {Fx3uPlcClient.GetOctalPointName("Y", index)} -> {(turnOn ? "ON" : "OFF")}");
        }

        if (ActuatorDelayMs > 0 && index <= 8)
        {
            await Task.Delay(ActuatorDelayMs, cancellationToken).ConfigureAwait(false);
        }

        lock (_sync)
        {
            UpdatePhysicsLocked(index, turnOn);
        }
    }

    private void UpdatePhysicsLocked(int yIndex, bool turnOn)
    {
        // Y0 (A+ 垂直上升) / Y1 (A- 垂直下降)
        if (yIndex == 0 && turnOn)
        {
            _x[1] = false; // a0 OFF
            _x[0] = true;  // a1 ON
        }
        else if (yIndex == 1 && turnOn)
        {
            _x[0] = false; // a1 OFF
            _x[1] = true;  // a0 ON
        }

        // Y2 (B 迴轉缸單線圈：ON=進料端 b1，OFF=出料端 b0)
        if (yIndex == 2)
        {
            _x[2] = turnOn;   // b1
            _x[3] = !turnOn;  // b0
        }

        // Y3 (C+ 夾爪夾料) / Y4 (C- 夾爪放鬆)
        if (yIndex == 3 && turnOn)
        {
            _x[4] = false; // c0 OFF
            if (_hasPart && _x[1]) // 垂直缸在下端夾取工件
            {
                _partHeldByGripper = true;
            }
        }
        else if (yIndex == 4 && turnOn)
        {
            _x[4] = true; // c0 ON
            if (_partHeldByGripper)
            {
                _partHeldByGripper = false;
                SyncWorkpieceSensorsLocked();
            }
        }

        // Y5 (D+ 真空吸盤吸) / Y10 (index 8: D- 真空吸盤放)
        if (yIndex == 5 && turnOn)
        {
            if (_hasPart && _x[2]) // 迴轉缸在進料端吸取工件
            {
                _x[5] = true; // ps1 ON
                _hasPart = false; // 工件離開進料座
                SyncWorkpieceSensorsLocked();
            }
        }
        else if (yIndex == 8 && turnOn) // Y10 D- 放料
        {
            _x[5] = false; // ps1 OFF
        }

        // Y6 (R1 馬達正轉) / Y7 (R2 馬達反轉)
        if (yIndex == 6 && turnOn)
        {
            _x[7] = false; // e0 OFF
            _x[6] = true;  // e1 ON
            if (_partHeldByGripper)
            {
                // 翻轉 180 度：開口朝向反轉
                _partOpeningUp = !_partOpeningUp;
            }
        }
        else if (yIndex == 7 && turnOn)
        {
            _x[6] = false; // e1 OFF
            _x[7] = true;  // e0 ON
            if (_partHeldByGripper)
            {
                // 翻轉 180 度：開口朝向反轉
                _partOpeningUp = !_partOpeningUp;
            }
        }
    }

    private void SyncWorkpieceSensorsLocked()
    {
        _x[8] = _hasPart;                              // X10 s0 進料感測
        _x[9] = _hasPart && _partOpeningUp;            // X11 s1 姿勢（ON=朝上）
        _x[10] = _hasPart && _partIsRed;               // X12 s2 顏色（ON=紅色）
    }

    private void EnsureConnected()
    {
        if (!IsConnected)
        {
            throw new InvalidOperationException("離線模擬機台尚未啟動。");
        }
    }

    private void Log(string tag, string message)
    {
        CommunicationLogged?.Invoke(tag, message);
    }

    public void Dispose()
    {
        Disconnect();
    }
}
