using System.ComponentModel;
using System.Diagnostics;
using System.Drawing.Drawing2D;
using FX3UMonitor.Controls;
using FX3UMonitor.DigitalTwin;
using FX3UMonitor.Epson;
using FX3UMonitor.Plc;
using FX3UMonitor.Question2;

namespace FX3UMonitor;

/// <summary>
/// 三菱 PLC FX3U 機台監控主視窗。
/// 採 TabControl 雙分頁架構：
/// - 分頁 1：I/O 監控與測試（32 顆 X/Y 燈號 + 16 顆 Y 強制切換按鈕）
/// - 分頁 2：機丙第二題（顏色辨別與姿勢調整：狀態看板、紅/黑/總計數、雙控制權、手動點動、自動/原點與急停互鎖）
/// </summary>
public sealed class MainForm : Form
{
    private const int PointCount = 16;
    private const int PollIntervalMs = 150;
    private const int MaxLogLines = 300;

    private readonly Fx3uPlcClient _realPlcClient = new();
    private readonly SimulatedFx3uPlcTransport _simPlcClient = new();
    private readonly Station2Controller _station2Controller = new();
    private readonly DigitalTwinBridgeServer _digitalTwinServer = new(
        port: DigitalTwinBridgeServer.DefaultPort,
        httpsPort: DigitalTwinBridgeServer.DefaultHttpsPort,
        enableHttps: true,
        allowRemoteConnections: true);
    private readonly EpsonRcBridgeServer _epsonBridgeServer = new(
        port: EpsonRcBridgeServer.DefaultPort,
        allowRemoteConnections: true);
    private readonly System.Windows.Forms.Timer _pollTimer = new();
    private readonly ToolTip _toolTip = new();
    private WebServerForm? _webServerForm;
    private OllamaApiForm? _ollamaApiForm;

    private IFx3uPlcTransport? _activeTransport;

    private readonly bool[] _currentXStates = new bool[PointCount];
    private readonly bool[] _currentYStates = new bool[PointCount];

    private readonly LedIndicator[] _xLamps = new LedIndicator[PointCount];
    private readonly LedIndicator[] _yLamps = new LedIndicator[PointCount];
    private readonly Button[] _yButtons = new Button[PointCount];

    private ComboBox _cmbPorts = null!;
    private Button _btnRefreshPorts = null!;
    private Button _btnConnect = null!;
    private Button _btnSimulate = null!;
    private Button _btnReadOnce = null!;
    private Button _btnDigitalTwin = null!;
    private Button _btnVision = null!;
    private Button _btnWebServer = null!;
    private Button _btnOllamaApi = null!;
    private CheckBox _chkAutoPoll = null!;
    private CheckBox _chkEpsonAutoContinue = null!;
    private Label _lblConnectionStatus = null!;
    private Station2Panel _station2Panel = null!;
    private TextBox _txtLog = null!;

    private bool _isPollingBusy;
    private bool _isCommandBusy;
    private bool _prevFeedHasPart;

    public MainForm()
    {
        InitializeUi();
        InitializePlc();
        InitializeDigitalTwin();
        InitializeEpsonBridge();
        RefreshAvailablePorts();
        BroadcastDigitalTwinState();
    }

    private void InitializePlc()
    {
        _realPlcClient.CommunicationLogged += OnPlcCommunicationLogged;
        _simPlcClient.CommunicationLogged += OnPlcCommunicationLogged;
        _station2Controller.StatusLogged += msg => OnPlcCommunicationLogged("ST2", msg);
        _station2Controller.StateChanged += OnStation2StateChanged;

        _pollTimer.Interval = PollIntervalMs;
        _pollTimer.Tick += async (_, _) => await PollPlcStatesAsync();
    }

    private void InitializeDigitalTwin()
    {
        _digitalTwinServer.ServerLogged += msg => OnPlcCommunicationLogged("WEB", msg);
        _digitalTwinServer.OllamaClient.ApiLogged += msg => OnPlcCommunicationLogged("API", msg);
        _digitalTwinServer.CommandReceived += OnDigitalTwinCommandReceived;

        try
        {
            _digitalTwinServer.Start();
        }
        catch (Exception ex)
        {
            OnPlcCommunicationLogged("WEB", $"Web Server (HTTP {_digitalTwinServer.Port} / HTTPS {_digitalTwinServer.HttpsPort}) 啟動失敗：{ex.Message}");
        }
    }

    private void InitializeEpsonBridge()
    {
        _epsonBridgeServer.BridgeLogged += msg => OnPlcCommunicationLogged("EPS", msg);
        _epsonBridgeServer.ReadyStatusProvider = GetEpsonReadyStatus;
        _epsonBridgeServer.PlacePartHandler = HandleEpsonPlacePartFromTcpAsync;
        _epsonBridgeServer.ClearPartHandler = HandleEpsonClearPartFromTcpAsync;
        _epsonBridgeServer.CycleDoneStatusProvider = GetEpsonCycleDoneStatus;

        try
        {
            _epsonBridgeServer.Start();
        }
        catch (Exception ex)
        {
            OnPlcCommunicationLogged("EPS", $"Epson RC+ 7.0 TCP Bridge (:{_epsonBridgeServer.Port}) 啟動失敗：{ex.Message}");
        }
    }

    private void InitializeUi()
    {
        Text = "機丙機台監控系統 - 三菱 PLC FX3U（I/O 監控 & 第二題顏色辨別與姿勢調整）";
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(1240, 820);
        Size = new Size(1320, 880);
        BackColor = Color.FromArgb(245, 247, 250);
        Font = new Font("Microsoft JhengHei UI", 9.5f);

        var rootLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(10),
            ColumnCount = 1,
            RowCount = 3
        };
        rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rootLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        rootLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 175));

        var tabControl = new TabControl
        {
            Dock = DockStyle.Fill
        };

        var tabIoMonitor = new TabPage("I/O 監控與測試 (X0~X17 / Y0~Y17)")
        {
            BackColor = Color.FromArgb(245, 247, 250),
            Padding = new Padding(6)
        };
        tabIoMonitor.Controls.Add(BuildIoMonitorTabContent());

        var tabQuestion2 = new TabPage("機丙第二題（顏色辨別與姿勢調整）")
        {
            BackColor = Color.FromArgb(245, 247, 250)
        };
        _station2Panel = new Station2Panel(_station2Controller);
        tabQuestion2.Controls.Add(_station2Panel);

        tabControl.TabPages.Add(tabIoMonitor);
        tabControl.TabPages.Add(tabQuestion2);

        rootLayout.Controls.Add(BuildConnectionGroup(), 0, 0);
        rootLayout.Controls.Add(tabControl, 0, 1);
        rootLayout.Controls.Add(BuildLogGroup(), 0, 2);

        Controls.Add(rootLayout);
        UpdateUiConnectionState();
    }

    private Control BuildIoMonitorTabContent()
    {
        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3
        };
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 118));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 118));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        panel.Controls.Add(BuildLampGroup("讀取狀態 - 輸入接點 X0 ~ X7 / X10 ~ X17（ON 亮綠燈 / OFF 熄滅；滑鼠移上可看點位說明）", "X", _xLamps, Station2IoMap.InputDescriptions), 0, 0);
        panel.Controls.Add(BuildLampGroup("讀取狀態 - 輸出接點 Y0 ~ Y7 / Y10 ~ Y17（ON 亮綠燈 / OFF 熄滅；滑鼠移上可看點位說明）", "Y", _yLamps, Station2IoMap.OutputDescriptions), 0, 1);
        panel.Controls.Add(BuildYControlGroup(), 0, 2);
        return panel;
    }

    private static Button CreateToolbarButton(string text, Color? backColor = null, int rightMargin = 6)
    {
        var btn = new Button
        {
            Text = text,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(0, 32),
            Padding = new Padding(7, 3, 7, 3),
            Margin = new Padding(0, 2, rightMargin, 2)
        };

        if (backColor.HasValue)
        {
            btn.BackColor = backColor.Value;
            btn.ForeColor = Color.White;
            btn.FlatStyle = FlatStyle.Flat;
            btn.FlatAppearance.BorderSize = 0;
        }

        return btn;
    }

    private GroupBox BuildConnectionGroup()
    {
        var group = new GroupBox
        {
            Text = "Serial Port 連線設定（三菱 PLC FX3U / 離線模擬）",
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(10, 6, 10, 8),
            Margin = new Padding(0, 0, 0, 6)
        };

        var rows = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 2
        };
        rows.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rows.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var row1 = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Margin = new Padding(0, 0, 0, 4)
        };

        var lblPort = new Label
        {
            Text = "COM Port：",
            AutoSize = true,
            Margin = new Padding(0, 8, 4, 0)
        };

        _cmbPorts = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 100,
            Margin = new Padding(0, 4, 8, 0)
        };

        _btnRefreshPorts = CreateToolbarButton("重新整理");
        _btnRefreshPorts.Click += (_, _) => RefreshAvailablePorts();

        _btnConnect = CreateToolbarButton("連線 PLC", Color.FromArgb(37, 99, 235));
        _btnConnect.Click += OnConnectButtonClick;

        _btnSimulate = CreateToolbarButton("離線模擬", Color.FromArgb(124, 58, 237), 10);
        _btnSimulate.Click += OnSimulateButtonClick;

        _btnReadOnce = CreateToolbarButton("單次讀取");
        _btnReadOnce.Click += async (_, _) => await PollPlcStatesAsync();

        _btnDigitalTwin = CreateToolbarButton("🌐 3D 數位孿生", Color.FromArgb(13, 148, 136));
        _btnDigitalTwin.Click += OnDigitalTwinButtonClick;

        _btnVision = CreateToolbarButton("📷 視覺辨識", Color.FromArgb(217, 119, 6));
        _btnVision.Click += OnVisionButtonClick;

        _btnWebServer = CreateToolbarButton("🔒 Web Server", Color.FromArgb(15, 118, 110));
        _btnWebServer.Click += OnWebServerButtonClick;

        _btnOllamaApi = CreateToolbarButton("🤖 Ollama API", Color.FromArgb(79, 70, 229), 0);
        _btnOllamaApi.Click += OnOllamaApiButtonClick;
        _toolTip.SetToolTip(_btnOllamaApi, "開啟 Ollama RESTful API 測試工具（GET /api/tags、POST /api/generate、POST /api/chat）。");

        row1.Controls.AddRange(
        [
            lblPort,
            _cmbPorts,
            _btnRefreshPorts,
            _btnConnect,
            _btnSimulate,
            _btnReadOnce,
            _btnDigitalTwin,
            _btnVision,
            _btnWebServer,
            _btnOllamaApi
        ]);

        var row2 = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Margin = new Padding(0, 2, 0, 0)
        };

        _chkAutoPoll = new CheckBox
        {
            Text = $"自動輪詢 ({PollIntervalMs}ms)",
            Checked = true,
            AutoSize = true,
            Margin = new Padding(0, 4, 14, 2)
        };
        _chkAutoPoll.CheckedChanged += (_, _) =>
        {
            if (_activeTransport is { IsConnected: true })
            {
                _pollTimer.Enabled = _chkAutoPoll.Checked;
            }
        };

        _chkEpsonAutoContinue = new CheckBox
        {
            Text = $"🤖 Epson 自動續動 (:{EpsonRcBridgeServer.DefaultPort})",
            Checked = true,
            AutoSize = true,
            ForeColor = Color.FromArgb(15, 118, 110),
            Margin = new Padding(0, 4, 14, 2)
        };
        _toolTip.SetToolTip(_chkEpsonAutoContinue, "啟用後，當 Epson RC+ 7.0 放入工件或進料倉 s0 感測到工件時，自動續動數位孿生單一循環。");

        var lblParams = new Label
        {
            Text = "參數：9600, 7, Even, 1",
            AutoSize = true,
            ForeColor = Color.FromArgb(71, 85, 105),
            Margin = new Padding(0, 5, 14, 2)
        };

        _lblConnectionStatus = new Label
        {
            Text = "● 未連線",
            AutoSize = true,
            Font = new Font(Font, FontStyle.Bold),
            ForeColor = Color.Crimson,
            Margin = new Padding(0, 5, 0, 2)
        };

        row2.Controls.AddRange(
        [
            _chkAutoPoll,
            _chkEpsonAutoContinue,
            lblParams,
            _lblConnectionStatus
        ]);

        rows.Controls.Add(row1, 0, 0);
        rows.Controls.Add(row2, 0, 1);
        group.Controls.Add(rows);
        return group;
    }

    private GroupBox BuildLampGroup(string title, string prefix, LedIndicator[] lamps, string[] descriptions)
    {
        var group = new GroupBox
        {
            Text = title,
            Dock = DockStyle.Fill,
            Padding = new Padding(8, 6, 8, 8)
        };

        var table = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = PointCount,
            RowCount = 1
        };

        for (int i = 0; i < PointCount; i++)
        {
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / PointCount));
            var lamp = new LedIndicator
            {
                LabelText = Fx3uPlcClient.GetOctalPointName(prefix, i),
                IsOn = false,
                Dock = DockStyle.Fill,
                Margin = new Padding(2)
            };
            _toolTip.SetToolTip(lamp, descriptions[i]);
            lamps[i] = lamp;
            table.Controls.Add(lamp, i, 0);
        }

        group.Controls.Add(table);
        return group;
    }

    private GroupBox BuildYControlGroup()
    {
        var group = new GroupBox
        {
            Text = "輸出控制 - 強制 Y 接點 ON / OFF（依目前讀取之 Y 狀態自動切換）",
            Dock = DockStyle.Fill,
            Padding = new Padding(8, 6, 8, 8)
        };

        var table = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 8,
            RowCount = 2
        };

        for (int col = 0; col < 8; col++)
        {
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 12.5f));
        }
        table.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));
        table.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));

        for (int i = 0; i < PointCount; i++)
        {
            int index = i;
            string name = Fx3uPlcClient.GetOctalPointName("Y", index);

            var button = new Button
            {
                Text = $"{name}\r\nOFF",
                Dock = DockStyle.Fill,
                Margin = new Padding(5),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Microsoft JhengHei UI", 10f, FontStyle.Bold),
                BackColor = Color.White,
                ForeColor = Color.FromArgb(30, 41, 59),
                Tag = index
            };
            button.FlatAppearance.BorderColor = Color.FromArgb(148, 163, 184);
            button.FlatAppearance.BorderSize = 1;
            button.Click += async (_, _) => await OnForceYButtonClickAsync(index);
            _toolTip.SetToolTip(button, Station2IoMap.OutputDescriptions[index]);

            _yButtons[index] = button;
            table.Controls.Add(button, index % 8, index / 8);
        }

        group.Controls.Add(table);
        return group;
    }

    private GroupBox BuildLogGroup()
    {
        var group = new GroupBox
        {
            Text = "通訊與機台狀態紀錄（TX / RX HEX / 流程日誌）",
            Dock = DockStyle.Fill,
            Padding = new Padding(8, 4, 8, 6)
        };

        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2
        };
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _txtLog = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            Font = new Font("Consolas", 9.5f),
            BackColor = Color.FromArgb(15, 23, 42),
            ForeColor = Color.FromArgb(226, 232, 240)
        };

        var btnClear = new Button
        {
            Text = "清除紀錄",
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(92, 28),
            Padding = new Padding(10, 2, 10, 2),
            Margin = new Padding(0, 4, 0, 0),
            Anchor = AnchorStyles.Right | AnchorStyles.Bottom
        };
        btnClear.Click += (_, _) => _txtLog.Clear();

        panel.Controls.Add(_txtLog, 0, 0);
        panel.Controls.Add(btnClear, 0, 1);
        group.Controls.Add(panel);
        return group;
    }

    private void RefreshAvailablePorts()
    {
        string? previous = _cmbPorts.SelectedItem as string;
        string[] ports = Fx3uPlcClient.GetAvailablePorts();

        _cmbPorts.Items.Clear();
        _cmbPorts.Items.AddRange(ports);

        if (previous is not null && ports.Contains(previous, StringComparer.OrdinalIgnoreCase))
        {
            _cmbPorts.SelectedItem = previous;
        }
        else if (_cmbPorts.Items.Count > 0)
        {
            _cmbPorts.SelectedIndex = 0;
        }
    }

    private async void OnConnectButtonClick(object? sender, EventArgs e)
    {
        if (_activeTransport == _realPlcClient && _realPlcClient.IsConnected)
        {
            DisconnectActiveTransport();
            return;
        }

        if (_cmbPorts.SelectedItem is not string portName || string.IsNullOrWhiteSpace(portName))
        {
            MessageBox.Show(this, "找不到可用的 COM Port，請確認 PLC 傳輸線已連接後再按「重新整理」，或點擊「離線模擬」進行流程測試。", "連線提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        DisconnectActiveTransport();

        try
        {
            _realPlcClient.Connect(portName);
            _activeTransport = _realPlcClient;
            _station2Panel.SetSimulator(null);
            _station2Controller.AttachTransport(_activeTransport);
            UpdateUiConnectionState();

            await PollPlcStatesAsync();
            if (_activeTransport is { IsConnected: true } && _chkAutoPoll.Checked)
            {
                _pollTimer.Start();
            }
        }
        catch (Exception ex)
        {
            AppendLog("ERR", $"連線失敗：{ex.Message}");
            MessageBox.Show(this, $"無法開啟 {portName}：\r\n{ex.Message}", "連線失敗", MessageBoxButtons.OK, MessageBoxIcon.Error);
            DisconnectActiveTransport();
        }
    }

    private async void OnSimulateButtonClick(object? sender, EventArgs e)
    {
        if (_activeTransport == _simPlcClient && _simPlcClient.IsConnected)
        {
            DisconnectActiveTransport();
            return;
        }

        DisconnectActiveTransport();

        _simPlcClient.ResetToMechanicalHome();
        _simPlcClient.Connect();
        _activeTransport = _simPlcClient;
        _station2Panel.SetSimulator(_simPlcClient);
        _station2Controller.AttachTransport(_activeTransport);
        UpdateUiConnectionState();

        await PollPlcStatesAsync();
        if (_chkAutoPoll.Checked)
        {
            _pollTimer.Start();
        }
    }

    private void DisconnectActiveTransport()
    {
        _pollTimer.Stop();
        _station2Controller.AttachTransport(null);
        _station2Panel.SetSimulator(null);

        if (_realPlcClient.IsConnected)
        {
            _realPlcClient.Disconnect();
        }

        if (_simPlcClient.IsConnected)
        {
            _simPlcClient.Disconnect();
        }

        _activeTransport = null;
        _prevFeedHasPart = false;
        ResetAllIndicators();
        UpdateUiConnectionState();
    }

    private async Task StartSimulatedPlcAsync()
    {
        DisconnectActiveTransport();
        _simPlcClient.ResetToMechanicalHome();
        _simPlcClient.Connect();
        _activeTransport = _simPlcClient;
        _station2Panel.SetSimulator(_simPlcClient);
        _station2Controller.AttachTransport(_activeTransport);
        UpdateUiConnectionState();

        await PollPlcStatesAsync();
        if (_chkAutoPoll.Checked)
        {
            _pollTimer.Start();
        }
    }

    private async Task PollPlcStatesAsync()
    {
        if (_activeTransport is not { IsConnected: true } transport || _isPollingBusy || _isCommandBusy)
        {
            return;
        }

        _isPollingBusy = true;
        try
        {
            bool[] xStates = await transport.ReadXAsync();
            bool[] yStates = await transport.ReadYAsync();

            ApplyXStates(xStates);
            ApplyYStates(yStates);

            var snapshot = new Station2IoSnapshot(xStates, yStates);
            await _station2Controller.ProcessIoSnapshotAsync(snapshot);
            BroadcastDigitalTwinState(xStates, yStates);

            // 入料倉感測器 s0 上升緣自動續動（支援實體 PLC 與 Epson RC+ 7.0 連動）
            bool hasPartNow = snapshot.HasPart;
            if (_chkEpsonAutoContinue.Checked
                && hasPartNow
                && !_prevFeedHasPart
                && _station2Controller.Authority == ControlAuthority.PcTakeover
                && !_station2Controller.IsSequenceRunning
                && !_station2Controller.IsEmergencyStopActive
                && !_station2Controller.RequiresHomeReturn
                && snapshot.IsAtMechanicalHome)
            {
                AppendLog("EPS", "偵測到入料倉有工件 (X10 s0 ON) -> 自動續動數位孿生單一循環");
                _ = _station2Controller.StartWorkModeAsync(PanelWorkMode.SingleCycle);
            }

            _prevFeedHasPart = hasPartNow;
        }
        catch (Exception ex)
        {
            AppendLog("ERR", $"讀取 PLC 失敗：{ex.Message}");
        }
        finally
        {
            _isPollingBusy = false;
        }
    }

    private async Task OnForceYButtonClickAsync(int index)
    {
        if (_activeTransport is not { IsConnected: true } transport)
        {
            MessageBox.Show(this, "請先連接三菱 PLC FX3U 或啟動「離線模擬」。", "尚未連線", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        if (_isCommandBusy)
        {
            return;
        }

        bool targetOn = !_currentYStates[index];
        string pointName = Fx3uPlcClient.GetOctalPointName("Y", index);

        _isCommandBusy = true;
        try
        {
            await transport.ForceYAsync(index, targetOn);

            bool[] latestY = await transport.ReadYAsync();
            ApplyYStates(latestY);
            BroadcastDigitalTwinState(_currentXStates, latestY);
        }
        catch (Exception ex)
        {
            AppendLog("ERR", $"強制 {pointName} {(targetOn ? "ON" : "OFF")} 失敗：{ex.Message}");
            MessageBox.Show(this, $"強制 {pointName} {(targetOn ? "ON" : "OFF")} 失敗：\r\n{ex.Message}", "通訊錯誤", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _isCommandBusy = false;
        }
    }

    private void ApplyXStates(bool[] states)
    {
        for (int i = 0; i < PointCount; i++)
        {
            _currentXStates[i] = states[i];
            _xLamps[i].IsOn = states[i];
        }
    }

    private void ApplyYStates(bool[] states)
    {
        for (int i = 0; i < PointCount; i++)
        {
            bool isOn = states[i];
            _currentYStates[i] = isOn;
            _yLamps[i].IsOn = isOn;

            string name = Fx3uPlcClient.GetOctalPointName("Y", i);
            Button btn = _yButtons[i];
            btn.Text = $"{name}\r\n{(isOn ? "ON" : "OFF")}";
            btn.BackColor = isOn ? Color.FromArgb(220, 252, 231) : Color.White;
            btn.ForeColor = isOn ? Color.FromArgb(22, 101, 52) : Color.FromArgb(30, 41, 59);
            btn.FlatAppearance.BorderColor = isOn ? Color.FromArgb(34, 197, 94) : Color.FromArgb(148, 163, 184);
        }
    }

    private void ResetAllIndicators()
    {
        ApplyXStates(new bool[PointCount]);
        ApplyYStates(new bool[PointCount]);
    }

    private void UpdateUiConnectionState()
    {
        bool connected = _activeTransport is { IsConnected: true };
        bool isRealConnected = _activeTransport == _realPlcClient && _realPlcClient.IsConnected;
        bool isSimConnected = _activeTransport == _simPlcClient && _simPlcClient.IsConnected;

        _cmbPorts.Enabled = !connected;
        _btnRefreshPorts.Enabled = !connected;
        _btnReadOnce.Enabled = connected;

        _btnConnect.Text = isRealConnected ? "斷線 PLC" : "連線 PLC";
        _btnConnect.BackColor = isRealConnected ? Color.FromArgb(220, 38, 38) : Color.FromArgb(37, 99, 235);

        _btnSimulate.Text = isSimConnected ? "停止模擬" : "離線模擬";
        _btnSimulate.BackColor = isSimConnected ? Color.FromArgb(220, 38, 38) : Color.FromArgb(124, 58, 237);

        _lblConnectionStatus.Text = connected ? $"● 已連線：{_activeTransport!.ConnectionLabel}" : "● 未連線";
        _lblConnectionStatus.ForeColor = connected ? Color.FromArgb(22, 163, 74) : Color.Crimson;

        foreach (Button btn in _yButtons)
        {
            btn.Enabled = connected;
        }

        BroadcastDigitalTwinState();
    }

    private void OnDigitalTwinButtonClick(object? sender, EventArgs e)
    {
        OpenDigitalTwinBrowser(relativePath: null);
    }

    private void OnVisionButtonClick(object? sender, EventArgs e)
    {
        OpenDigitalTwinBrowser(relativePath: "vision.html");
    }

    private void OnWebServerButtonClick(object? sender, EventArgs e)
    {
        if (_webServerForm is null || _webServerForm.IsDisposed)
        {
            _webServerForm = new WebServerForm(_digitalTwinServer);
            _webServerForm.Show(this);
        }
        else
        {
            if (_webServerForm.WindowState == FormWindowState.Minimized)
            {
                _webServerForm.WindowState = FormWindowState.Normal;
            }
            _webServerForm.BringToFront();
            _webServerForm.Focus();
        }
    }

    private void OnOllamaApiButtonClick(object? sender, EventArgs e)
    {
        if (_ollamaApiForm is null || _ollamaApiForm.IsDisposed)
        {
            _ollamaApiForm = new OllamaApiForm(_digitalTwinServer);
            _ollamaApiForm.Show(this);
        }
        else
        {
            if (_ollamaApiForm.WindowState == FormWindowState.Minimized)
            {
                _ollamaApiForm.WindowState = FormWindowState.Normal;
            }
            _ollamaApiForm.BringToFront();
            _ollamaApiForm.Focus();
        }
    }

    private void OpenDigitalTwinBrowser(string? relativePath)
    {
        string targetUrl = string.IsNullOrEmpty(relativePath)
            ? _digitalTwinServer.BaseUrl
            : $"{_digitalTwinServer.BaseUrl}{relativePath}";

        try
        {
            if (!_digitalTwinServer.IsRunning)
            {
                _digitalTwinServer.Start();
            }

            Process.Start(new ProcessStartInfo(targetUrl)
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            AppendLog("3D", $"開啟 3D 數位孿生瀏覽器失敗：{ex.Message}");
            MessageBox.Show(this, $"無法開啟 3D 數位孿生頁面（{targetUrl}）：\r\n{ex.Message}", "3D 數位孿生", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void OnStation2StateChanged()
    {
        BroadcastDigitalTwinState();
    }

    private void BroadcastDigitalTwinState(bool[]? xOverride = null, bool[]? yOverride = null)
    {
        if (IsDisposed)
        {
            return;
        }

        IFx3uPlcTransport? transport = _activeTransport;
        bool connected = transport is { IsConnected: true };
        string label = connected ? transport!.ConnectionLabel : "未連線";
        bool isSimulated = ReferenceEquals(transport, _simPlcClient) && _simPlcClient.IsConnected;

        var state = DigitalTwinStateSnapshot.FromController(
            _station2Controller,
            connected: connected,
            connectionLabel: label,
            isSimulated: isSimulated,
            currentX: xOverride,
            currentY: yOverride);

        _digitalTwinServer.BroadcastState(state);
    }

    private void OnDigitalTwinCommandReceived(DigitalTwinCommand command)
    {
        if (IsDisposed)
        {
            return;
        }

        if (InvokeRequired)
        {
            BeginInvoke(() => _ = HandleDigitalTwinCommandAsync(command));
        }
        else
        {
            _ = HandleDigitalTwinCommandAsync(command);
        }
    }

    private async Task HandleDigitalTwinCommandAsync(DigitalTwinCommand command)
    {
        try
        {
            switch (command.Action.ToLowerInvariant())
            {
                case "placepart":
                    if (ReferenceEquals(_activeTransport, _simPlcClient) && _simPlcClient.IsConnected)
                    {
                        bool isRed = command.IsRed ?? !string.Equals(command.Color, "black", StringComparison.OrdinalIgnoreCase);
                        bool openingUp = command.OpeningUp ?? !string.Equals(command.Posture, "down", StringComparison.OrdinalIgnoreCase);
                        _simPlcClient.PlaceWorkpiece(isRed, openingUp);
                        await PollPlcStatesAsync();
                    }
                    else
                    {
                        AppendLog("3D", "略過瀏覽器放料指令：僅在「離線模擬」連線時可用。");
                    }
                    break;

                case "clearpart":
                    if (ReferenceEquals(_activeTransport, _simPlcClient) && _simPlcClient.IsConnected)
                    {
                        _simPlcClient.ClearWorkpiece();
                        await PollPlcStatesAsync();
                    }
                    else
                    {
                        AppendLog("3D", "略過瀏覽器清料指令：僅在「離線模擬」連線時可用。");
                    }
                    break;

                case "startwork":
                    if (_station2Controller.Authority != ControlAuthority.PcTakeover)
                    {
                        AppendLog("3D", "略過瀏覽器啟動指令：請先切換至「上位機接管控制模式」。");
                        return;
                    }

                    PanelWorkMode mode = ParsePanelWorkMode(command.Mode);
                    _ = _station2Controller.StartWorkModeAsync(mode);
                    break;

                case "stopwork":
                    _station2Controller.StopSequence();
                    break;

                case "homereturn":
                    if (_station2Controller.Authority != ControlAuthority.PcTakeover)
                    {
                        AppendLog("3D", "略過瀏覽器原點復歸指令：請先切換至「上位機接管控制模式」。");
                        return;
                    }

                    _ = _station2Controller.StartHomeReturnAsync();
                    break;

                case "emstrigger":
                    await _station2Controller.TriggerSoftwareEmergencyStopAsync();
                    break;

                case "emsrelease":
                    _station2Controller.ReleaseSoftwareEmergencyStop();
                    break;

                case "resetcounters":
                    _station2Controller.ResetCounters();
                    break;

                case "visionresult":
                    await _station2Controller.ApplyVisionResultAsync(command.Label, command.Confidence ?? 1.0);
                    await PollPlcStatesAsync();
                    break;

                case "visionstop":
                    await _station2Controller.StopVisionModeAsync();
                    await PollPlcStatesAsync();
                    break;

                case "setauthority":
                    ControlAuthority targetAuthority = string.Equals(command.Authority, "PcTakeover", StringComparison.OrdinalIgnoreCase)
                        ? ControlAuthority.PcTakeover
                        : ControlAuthority.MonitorOnly;
                    _station2Controller.SetAuthority(targetAuthority);
                    await PollPlcStatesAsync();
                    break;

                default:
                    AppendLog("3D", $"收到未支援的瀏覽器指令：{command.Action}");
                    break;
            }
        }
        catch (Exception ex)
        {
            AppendLog("3D", $"執行瀏覽器指令 ({command.Action}) 失敗：{ex.Message}");
        }
        finally
        {
            BroadcastDigitalTwinState();
        }
    }

    private static PanelWorkMode ParsePanelWorkMode(string? mode)
    {
        if (string.IsNullOrWhiteSpace(mode))
        {
            return PanelWorkMode.SingleCycle;
        }

        return mode.Trim().ToLowerInvariant() switch
        {
            "continuouscycle" or "continuous" => PanelWorkMode.ContinuousCycle,
            "fliponly" or "flip" => PanelWorkMode.FlipOnly,
            _ => PanelWorkMode.SingleCycle
        };
    }

    private void OnPlcCommunicationLogged(string direction, string message)
    {
        if (IsDisposed)
        {
            return;
        }

        if (InvokeRequired)
        {
            BeginInvoke(() => AppendLog(direction, message));
        }
        else
        {
            AppendLog(direction, message);
        }
    }

    private void AppendLog(string tag, string message)
    {
        if (_txtLog.Lines.Length >= MaxLogLines)
        {
            _txtLog.Clear();
        }

        string timestamp = DateTime.Now.ToString("HH:mm:ss.fff");
        _txtLog.AppendText($"[{timestamp}] [{tag,-3}] {message}{Environment.NewLine}");
    }

    private EpsonReadyStatus GetEpsonReadyStatus()
    {
        if (_station2Controller.IsEmergencyStopActive)
        {
            return new EpsonReadyStatus(false, "EMS_ACTIVE");
        }

        if (_station2Controller.IsSequenceRunning)
        {
            return new EpsonReadyStatus(false, "CYCLE_RUNNING");
        }

        if (_activeTransport is { IsConnected: true })
        {
            Station2IoSnapshot io = _station2Controller.LatestSnapshot;
            if (io.HasPart)
            {
                return new EpsonReadyStatus(false, "FEED_OCCUPIED");
            }

            if (!io.IsAtMechanicalHome)
            {
                return new EpsonReadyStatus(false, "NOT_AT_HOME");
            }
        }

        return new EpsonReadyStatus(true, "OK");
    }

    private EpsonCycleDoneStatus GetEpsonCycleDoneStatus()
    {
        bool isDone = !_station2Controller.IsSequenceRunning
            && !_station2Controller.LatestSnapshot.HasPart
            && _station2Controller.LatestSnapshot.IsAtMechanicalHome;

        return new EpsonCycleDoneStatus(
            IsDone: isDone,
            RedCount: _station2Controller.RedCount,
            BlackCount: _station2Controller.BlackCount,
            TotalCount: _station2Controller.TotalCount,
            StepName: _station2Controller.StepName);
    }

    private Task<EpsonPlacePartResult> HandleEpsonPlacePartFromTcpAsync(EpsonPlacePartRequest req)
    {
        if (IsDisposed)
        {
            return Task.FromResult(new EpsonPlacePartResult(false, false, "FORM_DISPOSED"));
        }

        var tcs = new TaskCompletionSource<EpsonPlacePartResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        BeginInvoke(async () =>
        {
            try
            {
                EpsonPlacePartResult result = await HandleEpsonPlacePartOnUiAsync(req);
                tcs.TrySetResult(result);
            }
            catch (Exception ex)
            {
                tcs.TrySetResult(new EpsonPlacePartResult(false, false, ex.Message));
            }
        });
        return tcs.Task;
    }

    private async Task<EpsonPlacePartResult> HandleEpsonPlacePartOnUiAsync(EpsonPlacePartRequest req)
    {
        if (_activeTransport is not { IsConnected: true })
        {
            AppendLog("EPS", "收到 Epson 入料通知但尚未連線，自動啟動「離線模擬」以接續數位孿生。");
            await StartSimulatedPlcAsync();
        }

        if (_station2Controller.IsEmergencyStopActive)
        {
            return new EpsonPlacePartResult(false, false, "EMS_ACTIVE");
        }

        if (ReferenceEquals(_activeTransport, _simPlcClient) && _simPlcClient.IsConnected)
        {
            _simPlcClient.PlaceWorkpiece(req.IsRed, req.OpeningUp);
            AppendLog("EPS", $"Epson RC+ 7.0 已放入工件：{req.RawColor} / {req.RawPosture} -> 同步至機丙二入料倉");
        }
        else
        {
            AppendLog("EPS", $"Epson RC+ 7.0 回報已放入實體工件：{req.RawColor} / {req.RawPosture}");
        }

        if (_chkEpsonAutoContinue.Checked && _station2Controller.Authority != ControlAuthority.PcTakeover)
        {
            _station2Controller.SetAuthority(ControlAuthority.PcTakeover);
            AppendLog("EPS", "自動切換至「上位機接管控制模式」以執行數位孿生續動。");
        }

        // 防止 PollPlcStatesAsync 重複觸發上升緣，改由本流程精準啟動一次
        _prevFeedHasPart = true;
        await PollPlcStatesAsync();

        bool autoStarted = false;
        if (_chkEpsonAutoContinue.Checked
            && !_station2Controller.IsSequenceRunning
            && !_station2Controller.IsEmergencyStopActive)
        {
            autoStarted = true;
            AppendLog("EPS", "Epson 入料完成 -> 自動續動數位孿生單一循環 (SingleCycle)");
            _ = _station2Controller.StartWorkModeAsync(PanelWorkMode.SingleCycle);
        }

        BroadcastDigitalTwinState();
        return new EpsonPlacePartResult(true, autoStarted, "OK");
    }

    private Task<bool> HandleEpsonClearPartFromTcpAsync()
    {
        if (IsDisposed)
        {
            return Task.FromResult(false);
        }

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        BeginInvoke(async () =>
        {
            try
            {
                if (ReferenceEquals(_activeTransport, _simPlcClient) && _simPlcClient.IsConnected)
                {
                    _simPlcClient.ClearWorkpiece();
                    _prevFeedHasPart = false;
                    await PollPlcStatesAsync();
                    tcs.TrySetResult(true);
                }
                else
                {
                    tcs.TrySetResult(false);
                }
            }
            catch
            {
                tcs.TrySetResult(false);
            }
        });
        return tcs.Task;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _pollTimer.Stop();
        _pollTimer.Dispose();
        _toolTip.Dispose();
        _station2Controller.StateChanged -= OnStation2StateChanged;
        _digitalTwinServer.CommandReceived -= OnDigitalTwinCommandReceived;
        _digitalTwinServer.Dispose();
        _epsonBridgeServer.Dispose();
        _station2Controller.Dispose();
        _realPlcClient.CommunicationLogged -= OnPlcCommunicationLogged;
        _simPlcClient.CommunicationLogged -= OnPlcCommunicationLogged;
        _realPlcClient.Dispose();
        _simPlcClient.Dispose();
        base.OnFormClosing(e);
    }

    /// <summary>
    /// 圓形 LED 指示燈控制項（ON 亮綠燈，OFF 熄滅）。
    /// </summary>
    private sealed class LedIndicator : Control
    {
        private bool _isOn;
        private string _labelText = string.Empty;

        public LedIndicator()
        {
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw |
                ControlStyles.UserPaint,
                true);
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool IsOn
        {
            get => _isOn;
            set
            {
                if (_isOn != value)
                {
                    _isOn = value;
                    Invalidate();
                }
            }
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string LabelText
        {
            get => _labelText;
            set
            {
                if (_labelText != value)
                {
                    _labelText = value;
                    Invalidate();
                }
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);

            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            int diameter = Math.Min(Width - 10, Height - 28);
            diameter = Math.Clamp(diameter, 18, 36);

            int x = (Width - diameter) / 2;
            int y = 6;
            var ledRect = new Rectangle(x, y, diameter, diameter);

            Color fillColor = _isOn ? Color.FromArgb(34, 197, 94) : Color.FromArgb(71, 85, 105);
            Color borderColor = _isOn ? Color.FromArgb(21, 128, 61) : Color.FromArgb(51, 65, 85);

            using (var fillBrush = new SolidBrush(fillColor))
            {
                g.FillEllipse(fillBrush, ledRect);
            }

            if (_isOn)
            {
                int hlSize = Math.Max(6, diameter / 3);
                var hlRect = new Rectangle(x + diameter / 5, y + diameter / 6, hlSize, hlSize);
                using var hlBrush = new SolidBrush(Color.FromArgb(140, Color.White));
                g.FillEllipse(hlBrush, hlRect);
            }

            using (var borderPen = new Pen(borderColor, 1.8f))
            {
                g.DrawEllipse(borderPen, ledRect);
            }

            var textRect = new Rectangle(0, y + diameter + 4, Width, Height - (y + diameter + 4));
            TextRenderer.DrawText(
                g,
                _labelText,
                Font,
                textRect,
                Color.FromArgb(30, 41, 59),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.Top);
        }
    }
}
