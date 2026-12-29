using FX3UMonitor.Plc;
using FX3UMonitor.Question2;

namespace FX3UMonitor.Controls;

/// <summary>
/// 機電整合丙級第二題（顏色辨別與姿勢調整）功能分頁。
/// 顯示工件顏色、姿勢狀態、步進階段、紅/黑/總計數、控制權切換、手動安全點動、自動/原點復歸與急停互鎖。
/// </summary>
public sealed class Station2Panel : UserControl
{
    private readonly Station2Controller _controller;
    private SimulatedFx3uPlcTransport? _simulator;
    private FlowMonitorForm? _flowMonitorForm;

    // 狀態看板標籤
    private Label _lblColorValue = null!;
    private Label _lblPostureValue = null!;
    private Label _lblStepValue = null!;
    private Label _lblHomeStatus = null!;
    private Label _lblRedCount = null!;
    private Label _lblBlackCount = null!;
    private Label _lblTotalCount = null!;
    private Button _btnResetCounters = null!;

    // 控制權與面板狀態
    private RadioButton _rbMonitorOnly = null!;
    private RadioButton _rbPcTakeover = null!;
    private Label _lblLampRl = null!;
    private Label _lblLampYl = null!;
    private Label _lblLampGl = null!;
    private Label _lblPanelSwitches = null!;

    // 運轉控制與急停
    private RadioButton _rbSingleCycle = null!;
    private RadioButton _rbContinuousCycle = null!;
    private RadioButton _rbFlipOnly = null!;
    private Button _btnStartWork = null!;
    private Button _btnStopWork = null!;
    private Button _btnHomeReturn = null!;
    private Button _btnEmsTrigger = null!;
    private Button _btnEmsRelease = null!;
    private Button _btnOpenFlowWindow = null!;

    // 手動安全點動區
    private GroupBox _grpManualJog = null!;
    private readonly List<Button> _manualButtons = [];

    // 離線模擬控制列
    private GroupBox _grpSimulator = null!;
    private Button _btnSimEmsToggle = null!;
    private bool _simEmsTripped;

    public Station2Panel(Station2Controller controller)
    {
        _controller = controller;
        InitializeUi();
        _controller.StateChanged += OnControllerStateChanged;
        RefreshView();
    }

    public void SetSimulator(SimulatedFx3uPlcTransport? simulator)
    {
        _simulator = simulator;
        _simEmsTripped = false;
        _grpSimulator.Visible = simulator is not null;
        UpdateSimEmsButtonText();
        RefreshView();
    }

    private void InitializeUi()
    {
        Dock = DockStyle.Fill;
        BackColor = Color.FromArgb(245, 247, 250);
        Padding = new Padding(8);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 5
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 110)); // 狀態看板與計數
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // 控制權與三色塔燈
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 122)); // 自動/原點/急停控制（雙列防裁切）
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));  // 手動安全點動
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // 離線模擬測試列（自動撐開不裁切）

        root.Controls.Add(BuildDashboardGroup(), 0, 0);
        root.Controls.Add(BuildAuthorityAndLampsGroup(), 0, 1);
        root.Controls.Add(BuildOperationControlGroup(), 0, 2);
        root.Controls.Add(BuildManualJogGroup(), 0, 3);
        root.Controls.Add(BuildSimulatorGroup(), 0, 4);

        Controls.Add(root);
    }

    private Control BuildDashboardGroup()
    {
        var table = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 5,
            RowCount = 1
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 18));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 18));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 32));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 14));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 18));

        // 1. 工件顏色卡
        var grpColor = CreateCardGroup("工件顏色 (s0/s2)");
        _lblColorValue = CreateBigStatusLabel("無料", Color.FromArgb(100, 116, 139));
        grpColor.Controls.Add(_lblColorValue);
        table.Controls.Add(grpColor, 0, 0);

        // 2. 姿勢狀態卡
        var grpPosture = CreateCardGroup("姿勢狀態 (s1: ON=朝上)");
        _lblPostureValue = CreateBigStatusLabel("無料", Color.FromArgb(100, 116, 139));
        grpPosture.Controls.Add(_lblPostureValue);
        table.Controls.Add(grpPosture, 1, 0);

        // 3. 步進階段卡
        var grpStep = CreateCardGroup("目前步進階段與流程狀態");
        _lblStepValue = new Label
        {
            Text = "未連線",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(6, 0, 6, 0),
            Font = new Font("Microsoft JhengHei UI", 10.5f, FontStyle.Bold),
            ForeColor = Color.FromArgb(15, 23, 42)
        };
        grpStep.Controls.Add(_lblStepValue);
        table.Controls.Add(grpStep, 2, 0);

        // 4. 機械原點狀態卡
        var grpHome = CreateCardGroup("機械原點狀態");
        _lblHomeStatus = CreateBigStatusLabel("未回原點", Color.DarkOrange);
        _lblHomeStatus.Font = new Font("Microsoft JhengHei UI", 11f, FontStyle.Bold);
        grpHome.Controls.Add(_lblHomeStatus);
        table.Controls.Add(grpHome, 3, 0);

        // 5. 紅/黑/總計數器
        var grpCount = CreateCardGroup("產出計數（紅／黑／總）");
        var countLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 3
        };
        countLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 65));
        countLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35));
        countLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 33.3f));
        countLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 33.3f));
        countLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 33.4f));

        _lblRedCount = new Label { Text = "紅料：0", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Color.Firebrick, Font = new Font("Microsoft JhengHei UI", 9.5f, FontStyle.Bold) };
        _lblBlackCount = new Label { Text = "黑料：0", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Color.FromArgb(30, 41, 59), Font = new Font("Microsoft JhengHei UI", 9.5f, FontStyle.Bold) };
        _lblTotalCount = new Label { Text = "總計：0", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Color.FromArgb(37, 99, 235), Font = new Font("Microsoft JhengHei UI", 9.5f, FontStyle.Bold) };

        _btnResetCounters = new Button
        {
            Text = "歸零",
            Dock = DockStyle.Fill,
            Margin = new Padding(2, 6, 2, 6)
        };
        _btnResetCounters.Click += (_, _) => _controller.ResetCounters();

        countLayout.Controls.Add(_lblRedCount, 0, 0);
        countLayout.Controls.Add(_lblBlackCount, 0, 1);
        countLayout.Controls.Add(_lblTotalCount, 0, 2);
        countLayout.Controls.Add(_btnResetCounters, 1, 0);
        countLayout.SetRowSpan(_btnResetCounters, 3);

        grpCount.Controls.Add(countLayout);
        table.Controls.Add(grpCount, 4, 0);

        return table;
    }

    private GroupBox BuildAuthorityAndLampsGroup()
    {
        var group = new GroupBox
        {
            Text = "控制權切換與實體控制面板狀態",
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(8, 6, 8, 8)
        };

        var flow = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true
        };

        _rbMonitorOnly = new RadioButton
        {
            Text = "僅監控模式（預設・不送 ForceY）",
            Checked = true,
            AutoSize = true,
            Font = new Font("Microsoft JhengHei UI", 9.5f, FontStyle.Bold),
            Margin = new Padding(4, 10, 14, 0)
        };
        _rbMonitorOnly.CheckedChanged += (_, _) =>
        {
            if (_rbMonitorOnly.Checked) _controller.SetAuthority(ControlAuthority.MonitorOnly);
        };

        _rbPcTakeover = new RadioButton
        {
            Text = "上位機接管控制模式（C# 執行手動／自動／原點）",
            AutoSize = true,
            ForeColor = Color.FromArgb(29, 78, 216),
            Font = new Font("Microsoft JhengHei UI", 9.5f, FontStyle.Bold),
            Margin = new Padding(0, 10, 24, 0)
        };
        _rbPcTakeover.CheckedChanged += (_, _) =>
        {
            if (_rbPcTakeover.Checked) _controller.SetAuthority(ControlAuthority.PcTakeover);
        };

        _lblLampRl = CreateTowerLampBadge("RL 紅燈(Y15)");
        _lblLampYl = CreateTowerLampBadge("YL 黃燈(Y16)");
        _lblLampGl = CreateTowerLampBadge("GL 綠燈(Y17)");

        _lblPanelSwitches = new Label
        {
            Text = "實體面板：COS1=-- | COS2=-- | EMS=--",
            AutoSize = true,
            ForeColor = Color.FromArgb(71, 85, 105),
            Margin = new Padding(14, 11, 0, 0)
        };

        flow.Controls.AddRange([_rbMonitorOnly, _rbPcTakeover, _lblLampRl, _lblLampYl, _lblLampGl, _lblPanelSwitches]);
        group.Controls.Add(flow);
        return group;
    }

    private GroupBox BuildOperationControlGroup()
    {
        var group = new GroupBox
        {
            Text = "自動運轉、原點復歸與緊急停止互鎖（需切換至「上位機接管控制模式」）",
            Dock = DockStyle.Fill,
            Padding = new Padding(10, 6, 10, 6)
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        // 上列：3 個工作模式單選鈕單行完整排列
        var modeFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = new Padding(0)
        };

        var lblModeTitle = new Label
        {
            Text = "運轉模式：",
            AutoSize = true,
            Font = new Font("Microsoft JhengHei UI", 9.5f, FontStyle.Bold),
            ForeColor = Color.FromArgb(51, 65, 85),
            Margin = new Padding(2, 6, 8, 0)
        };

        _rbSingleCycle = new RadioButton { Text = "單一循環", Checked = true, AutoSize = true, Margin = new Padding(0, 5, 18, 0) };
        _rbContinuousCycle = new RadioButton { Text = "連續循環", AutoSize = true, Margin = new Padding(0, 5, 18, 0) };
        _rbFlipOnly = new RadioButton { Text = "翻料指定功能", AutoSize = true, Margin = new Padding(0, 5, 8, 0) };
        modeFlow.Controls.AddRange([lblModeTitle, _rbSingleCycle, _rbContinuousCycle, _rbFlipOnly]);

        // 下列：6 顆操作按鈕等比例填滿，不因高 DPI 縮放截字
        var btnTable = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 6,
            RowCount = 1,
            Margin = new Padding(0, 2, 0, 0)
        };
        for (int c = 0; c < 6; c++)
        {
            btnTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 6f));
        }

        _btnStartWork = CreateActionButton("▶ 啟動工作 (ST)", Color.FromArgb(22, 163, 74));
        _btnStartWork.Click += OnStartWorkClick;

        _btnStopWork = CreateActionButton("■ 停止流程", Color.FromArgb(100, 116, 139));
        _btnStopWork.Click += (_, _) => _controller.StopSequence();

        _btnHomeReturn = CreateActionButton("⌂ 原點復歸 (RST)", Color.FromArgb(217, 119, 6));
        _btnHomeReturn.Click += OnHomeReturnClick;

        _btnEmsTrigger = CreateActionButton("⚠ 緊急停止 (EMS)", Color.FromArgb(220, 38, 38));
        _btnEmsTrigger.Click += async (_, _) => await _controller.TriggerSoftwareEmergencyStopAsync();

        _btnEmsRelease = CreateActionButton("解除軟體急停", Color.FromArgb(51, 65, 85));
        _btnEmsRelease.Click += (_, _) => _controller.ReleaseSoftwareEmergencyStop();

        _btnOpenFlowWindow = CreateActionButton("📋 動作流程 / Log", Color.FromArgb(14, 116, 144));
        _btnOpenFlowWindow.Click += OnOpenFlowWindowClick;

        btnTable.Controls.Add(_btnStartWork, 0, 0);
        btnTable.Controls.Add(_btnStopWork, 1, 0);
        btnTable.Controls.Add(_btnHomeReturn, 2, 0);
        btnTable.Controls.Add(_btnEmsTrigger, 3, 0);
        btnTable.Controls.Add(_btnEmsRelease, 4, 0);
        btnTable.Controls.Add(_btnOpenFlowWindow, 5, 0);

        layout.Controls.Add(modeFlow, 0, 0);
        layout.Controls.Add(btnTable, 0, 1);
        group.Controls.Add(layout);
        return group;
    }

    private GroupBox BuildManualJogGroup()
    {
        _grpManualJog = new GroupBox
        {
            Text = "手動安全點動（內建雙線圈互斥保護，急停或自動運轉時自動鎖定）",
            Dock = DockStyle.Fill,
            Padding = new Padding(8, 6, 8, 6)
        };

        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 6,
            RowCount = 2
        };
        for (int c = 0; c < 6; c++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 6f));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));

        (string Text, ManualActuatorAction Action)[] items =
        [
            ("垂直缸 上升\nY0 (A+)", ManualActuatorAction.VerticalUp),
            ("垂直缸 下降\nY1 (A-)", ManualActuatorAction.VerticalDown),
            ("迴轉缸 進料端\nY2 (B=ON)", ManualActuatorAction.RotaryToFeed),
            ("迴轉缸 出料端\nY2 (B=OFF)", ManualActuatorAction.RotaryToDischarge),
            ("氣壓夾爪 夾料\nY3 (C+)", ManualActuatorAction.GripperClose),
            ("氣壓夾爪 放鬆\nY4 (C-)", ManualActuatorAction.GripperOpen),
            ("真空吸盤 吸取\nY5 (D+)", ManualActuatorAction.VacuumSuck),
            ("真空吸盤 放料\nY10 (D-)", ManualActuatorAction.VacuumBlow),
            ("迴轉馬達 正轉\nY6 (R1)", ManualActuatorAction.MotorForward),
            ("迴轉馬達 反轉\nY7 (R2)", ManualActuatorAction.MotorReverse),
            ("迴轉馬達 停止\nY6/Y7 OFF", ManualActuatorAction.MotorStop)
        ];

        for (int i = 0; i < items.Length; i++)
        {
            var item = items[i];
            var btn = new Button
            {
                Text = item.Text,
                Dock = DockStyle.Fill,
                Margin = new Padding(4),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.White,
                Font = new Font("Microsoft JhengHei UI", 9f, FontStyle.Bold)
            };
            btn.FlatAppearance.BorderColor = Color.FromArgb(148, 163, 184);
            btn.Click += async (_, _) => await ExecuteManualJogSafeAsync(item.Action);
            _manualButtons.Add(btn);
            grid.Controls.Add(btn, i % 6, i / 6);
        }

        _grpManualJog.Controls.Add(grid);
        return _grpManualJog;
    }

    private GroupBox BuildSimulatorGroup()
    {
        _grpSimulator = new GroupBox
        {
            Text = "離線模擬機台測試工具（無實體 PLC 時模擬進料與急停）",
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Visible = false,
            Padding = new Padding(8, 6, 8, 8),
            Margin = new Padding(0, 4, 0, 0)
        };

        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 6,
            RowCount = 1,
            Margin = new Padding(0)
        };
        for (int c = 0; c < 6; c++)
        {
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 6f));
        }
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var btnRedUp = CreateSimButton("放紅料 (朝上)", Color.Firebrick);
        btnRedUp.Dock = DockStyle.Fill;
        btnRedUp.MinimumSize = new Size(0, 36);
        btnRedUp.Click += (_, _) => _simulator?.PlaceWorkpiece(isRed: true, openingUp: true);

        var btnRedDown = CreateSimButton("放紅料 (朝下・需翻轉)", Color.IndianRed);
        btnRedDown.Dock = DockStyle.Fill;
        btnRedDown.MinimumSize = new Size(0, 36);
        btnRedDown.Click += (_, _) => _simulator?.PlaceWorkpiece(isRed: true, openingUp: false);

        var btnBlackUp = CreateSimButton("放黑料 (朝上・RL閃)", Color.FromArgb(30, 41, 59));
        btnBlackUp.Dock = DockStyle.Fill;
        btnBlackUp.MinimumSize = new Size(0, 36);
        btnBlackUp.Click += (_, _) => _simulator?.PlaceWorkpiece(isRed: false, openingUp: true);

        var btnBlackDown = CreateSimButton("放黑料 (朝下・翻轉+RL閃)", Color.FromArgb(51, 65, 85));
        btnBlackDown.Dock = DockStyle.Fill;
        btnBlackDown.MinimumSize = new Size(0, 36);
        btnBlackDown.Click += (_, _) => _simulator?.PlaceWorkpiece(isRed: false, openingUp: false);

        var btnClearPart = CreateSimButton("移除進料工件", Color.FromArgb(100, 116, 139));
        btnClearPart.Dock = DockStyle.Fill;
        btnClearPart.MinimumSize = new Size(0, 36);
        btnClearPart.Click += (_, _) => _simulator?.ClearWorkpiece();

        _btnSimEmsToggle = CreateSimButton("模擬實體急停 X17=OFF", Color.DarkRed);
        _btnSimEmsToggle.Dock = DockStyle.Fill;
        _btnSimEmsToggle.MinimumSize = new Size(0, 36);
        _btnSimEmsToggle.Click += (_, _) =>
        {
            if (_simulator is null) return;
            _simEmsTripped = !_simEmsTripped;
            _simulator.SetHardwareEmergencyStop(_simEmsTripped);
            UpdateSimEmsButtonText();
        };

        grid.Controls.Add(btnRedUp, 0, 0);
        grid.Controls.Add(btnRedDown, 1, 0);
        grid.Controls.Add(btnBlackUp, 2, 0);
        grid.Controls.Add(btnBlackDown, 3, 0);
        grid.Controls.Add(btnClearPart, 4, 0);
        grid.Controls.Add(_btnSimEmsToggle, 5, 0);
        _grpSimulator.Controls.Add(grid);
        return _grpSimulator;
    }

    private void UpdateSimEmsButtonText()
    {
        _btnSimEmsToggle.Text = _simEmsTripped ? "解除實體急停 X17=ON" : "模擬實體急停 X17=OFF";
        _btnSimEmsToggle.BackColor = _simEmsTripped ? Color.FromArgb(22, 163, 74) : Color.DarkRed;
    }

    private void OnStartWorkClick(object? sender, EventArgs e)
    {
        PanelWorkMode mode = _rbContinuousCycle.Checked
            ? PanelWorkMode.ContinuousCycle
            : (_rbFlipOnly.Checked ? PanelWorkMode.FlipOnly : PanelWorkMode.SingleCycle);

        try
        {
            _ = _controller.StartWorkModeAsync(mode);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "無法啟動工作模式", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void OnOpenFlowWindowClick(object? sender, EventArgs e)
    {
        if (_flowMonitorForm is null || _flowMonitorForm.IsDisposed)
        {
            _flowMonitorForm = new FlowMonitorForm(_controller);
            _flowMonitorForm.Show(FindForm());
        }
        else
        {
            if (_flowMonitorForm.WindowState == FormWindowState.Minimized)
            {
                _flowMonitorForm.WindowState = FormWindowState.Normal;
            }
            _flowMonitorForm.BringToFront();
            _flowMonitorForm.Focus();
        }
    }

    private void OnHomeReturnClick(object? sender, EventArgs e)
    {
        try
        {
            _ = _controller.StartHomeReturnAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "無法執行原點復歸", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private async Task ExecuteManualJogSafeAsync(ManualActuatorAction action)
    {
        try
        {
            await _controller.ManualJogAsync(action);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "手動點動受限", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void OnControllerStateChanged()
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            BeginInvoke(RefreshView);
        }
        else
        {
            RefreshView();
        }
    }

    public void RefreshView()
    {
        Station2IoSnapshot snap = _controller.LatestSnapshot;

        // 顏色顯示（優先顯示即時感測，若無則顯示剛鎖存之工件狀態）
        WorkpieceColor displayColor = snap.HasPart ? snap.DetectedColor : (_controller.IsSequenceRunning ? _controller.ActiveWorkpieceColor : WorkpieceColor.None);
        (_lblColorValue.Text, _lblColorValue.ForeColor) = displayColor switch
        {
            WorkpieceColor.Red => ("紅色圓料", Color.Firebrick),
            WorkpieceColor.Black => ("黑色圓料", Color.FromArgb(15, 23, 42)),
            _ => ("無料", Color.FromArgb(100, 116, 139))
        };

        // 姿勢顯示
        WorkpiecePosture displayPosture = snap.HasPart ? snap.DetectedPosture : (_controller.IsSequenceRunning ? _controller.ActiveWorkpiecePosture : WorkpiecePosture.None);
        (_lblPostureValue.Text, _lblPostureValue.ForeColor) = displayPosture switch
        {
            WorkpiecePosture.OpeningUp => ("開口朝上 (s1=ON)", Color.FromArgb(22, 163, 74)),
            WorkpiecePosture.OpeningDown => ("開口朝下 (需翻轉)", Color.DarkOrange),
            _ => ("無料", Color.FromArgb(100, 116, 139))
        };

        // 步進階段與原點
        _lblStepValue.Text = _controller.StepName;
        _lblStepValue.ForeColor = _controller.IsEmergencyStopActive ? Color.Crimson : Color.FromArgb(15, 23, 42);

        if (_controller.IsEmergencyStopActive)
        {
            _lblHomeStatus.Text = "急停鎖定";
            _lblHomeStatus.ForeColor = Color.Crimson;
        }
        else if (_controller.RequiresHomeReturn)
        {
            _lblHomeStatus.Text = "待原點復歸";
            _lblHomeStatus.ForeColor = Color.DarkOrange;
        }
        else if (snap.IsAtMechanicalHome)
        {
            _lblHomeStatus.Text = "● 位於原點";
            _lblHomeStatus.ForeColor = Color.FromArgb(22, 163, 74);
        }
        else
        {
            _lblHomeStatus.Text = "非原點";
            _lblHomeStatus.ForeColor = Color.FromArgb(100, 116, 139);
        }

        // 計數器
        _lblRedCount.Text = $"紅料：{_controller.RedCount}";
        _lblBlackCount.Text = $"黑料：{_controller.BlackCount}";
        _lblTotalCount.Text = $"總計：{_controller.TotalCount}";

        // 控制權單選鈕同步（避免由 3D 瀏覽器切換控制權時不同步）
        bool isTakeover = _controller.Authority == ControlAuthority.PcTakeover;
        if (_rbPcTakeover.Checked != isTakeover)
        {
            _rbPcTakeover.Checked = isTakeover;
        }
        if (_rbMonitorOnly.Checked == isTakeover)
        {
            _rbMonitorOnly.Checked = !isTakeover;
        }

        // 三色塔燈
        SetLampBadgeState(_lblLampRl, snap.RedLampOn, Color.Crimson);
        SetLampBadgeState(_lblLampYl, snap.YellowLampOn, Color.Goldenrod);
        SetLampBadgeState(_lblLampGl, snap.GreenLampOn, Color.FromArgb(22, 163, 74));

        // 實體開關狀態與視覺辨識狀態
        string cos1Text = snap.IsCos1WorkMode ? "工作" : "復歸";
        string cos2Text = snap.PanelMode switch
        {
            PanelWorkMode.ContinuousCycle => "連續",
            PanelWorkMode.FlipOnly => "翻料",
            _ => "單一"
        };
        string emsText = snap.IsHardwareEmsTripped ? "觸發(OFF)" : "正常(ON)";
        string visionText = _controller.IsVisionModeActive
            ? $" | 📷 視覺={_controller.VisionLabelText} ({_controller.VisionConfidence * 100:0}%)"
            : string.Empty;
        _lblPanelSwitches.Text = $"實體面板：COS1={cos1Text} | COS2={cos2Text} | EMS={emsText}{visionText}";

        // 按鈕互鎖啟用控制
        bool connected = _controller.RunState != Station2RunState.Disconnected;
        bool takeover = connected && _controller.Authority == ControlAuthority.PcTakeover;
        bool ems = _controller.IsEmergencyStopActive;
        bool running = _controller.IsSequenceRunning;

        _btnStartWork.Enabled = takeover && !ems && !running && !_controller.RequiresHomeReturn && snap.IsAtMechanicalHome;
        _btnStopWork.Enabled = takeover && running;
        _btnHomeReturn.Enabled = takeover && !ems && !running;
        _btnEmsTrigger.Enabled = connected;
        _btnEmsRelease.Enabled = connected && _controller.IsSoftwareEmsActive;

        bool canManualJog = takeover && !ems && !running;
        foreach (Button btn in _manualButtons)
        {
            btn.Enabled = canManualJog;
        }
    }

    private static GroupBox CreateCardGroup(string title) => new()
    {
        Text = title,
        Dock = DockStyle.Fill,
        Padding = new Padding(6, 2, 6, 4)
    };

    private static Label CreateBigStatusLabel(string text, Color color) => new()
    {
        Text = text,
        Dock = DockStyle.Fill,
        TextAlign = ContentAlignment.MiddleCenter,
        Font = new Font("Microsoft JhengHei UI", 13f, FontStyle.Bold),
        ForeColor = color
    };

    private static Label CreateTowerLampBadge(string text) => new()
    {
        Text = text,
        AutoSize = false,
        Width = 96,
        Height = 28,
        TextAlign = ContentAlignment.MiddleCenter,
        Margin = new Padding(4, 6, 4, 0),
        BorderStyle = BorderStyle.FixedSingle,
        BackColor = Color.FromArgb(226, 232, 240),
        ForeColor = Color.FromArgb(71, 85, 105),
        Font = new Font("Microsoft JhengHei UI", 8.5f, FontStyle.Bold)
    };

    private static void SetLampBadgeState(Label badge, bool isOn, Color onColor)
    {
        badge.BackColor = isOn ? onColor : Color.FromArgb(226, 232, 240);
        badge.ForeColor = isOn ? Color.White : Color.FromArgb(71, 85, 105);
    }

    private static Button CreateActionButton(string text, Color backColor)
    {
        var btn = new Button
        {
            Text = text,
            Dock = DockStyle.Fill,
            BackColor = backColor,
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat,
            Font = new Font("Microsoft JhengHei UI", 9.5f, FontStyle.Bold),
            Margin = new Padding(4, 2, 4, 2)
        };
        btn.FlatAppearance.BorderSize = 0;
        return btn;
    }

    private static Button CreateSimButton(string text, Color backColor)
    {
        var btn = new Button
        {
            Text = text,
            AutoSize = true,
            Height = 30,
            BackColor = backColor,
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat,
            Font = new Font("Microsoft JhengHei UI", 8.5f, FontStyle.Bold),
            Margin = new Padding(4, 4, 4, 0),
            Padding = new Padding(6, 0, 6, 0)
        };
        btn.FlatAppearance.BorderSize = 0;
        return btn;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _controller.StateChanged -= OnControllerStateChanged;
            if (_flowMonitorForm is { IsDisposed: false })
            {
                _flowMonitorForm.Close();
            }
        }
        base.Dispose(disposing);
    }
}
