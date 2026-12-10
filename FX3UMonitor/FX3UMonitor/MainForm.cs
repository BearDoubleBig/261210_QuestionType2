using System.ComponentModel;
using System.Drawing.Drawing2D;
using FX3UMonitor.Plc;

namespace FX3UMonitor;

/// <summary>
/// 三菱 PLC FX3U 機台監控主視窗。
/// 包含 32 個 X/Y 狀態燈號（ON 亮綠燈、OFF 熄滅）與 16 個 Y 接點強制切換按鈕。
/// </summary>
public sealed class MainForm : Form
{
    private const int PointCount = 16;
    private const int PollIntervalMs = 300;
    private const int MaxLogLines = 300;

    private readonly Fx3uPlcClient _plcClient = new();
    private readonly System.Windows.Forms.Timer _pollTimer = new();

    private readonly bool[] _currentXStates = new bool[PointCount];
    private readonly bool[] _currentYStates = new bool[PointCount];

    private readonly LedIndicator[] _xLamps = new LedIndicator[PointCount];
    private readonly LedIndicator[] _yLamps = new LedIndicator[PointCount];
    private readonly Button[] _yButtons = new Button[PointCount];

    private ComboBox _cmbPorts = null!;
    private Button _btnRefreshPorts = null!;
    private Button _btnConnect = null!;
    private Button _btnReadOnce = null!;
    private CheckBox _chkAutoPoll = null!;
    private Label _lblConnectionStatus = null!;
    private TextBox _txtLog = null!;

    private bool _isPollingBusy;
    private bool _isCommandBusy;

    public MainForm()
    {
        InitializeUi();
        InitializePlc();
        RefreshAvailablePorts();
    }

    private void InitializePlc()
    {
        _plcClient.CommunicationLogged += OnPlcCommunicationLogged;

        _pollTimer.Interval = PollIntervalMs;
        _pollTimer.Tick += async (_, _) => await PollPlcStatesAsync();
    }

    private void InitializeUi()
    {
        Text = "機丙機台監控系統 - 三菱 PLC FX3U";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(1060, 760);
        Size = new Size(1100, 780);
        BackColor = Color.FromArgb(245, 247, 250);
        Font = new Font("Microsoft JhengHei UI", 9.5f);

        var rootLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(12),
            ColumnCount = 1,
            RowCount = 5
        };
        rootLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 68));
        rootLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 118));
        rootLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 118));
        rootLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 178));
        rootLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        rootLayout.Controls.Add(BuildConnectionGroup(), 0, 0);
        rootLayout.Controls.Add(BuildLampGroup("讀取狀態 - 輸入接點 X0 ~ X7 / X10 ~ X17（ON 亮綠燈 / OFF 熄滅）", "X", _xLamps), 0, 1);
        rootLayout.Controls.Add(BuildLampGroup("讀取狀態 - 輸出接點 Y0 ~ Y7 / Y10 ~ Y17（ON 亮綠燈 / OFF 熄滅）", "Y", _yLamps), 0, 2);
        rootLayout.Controls.Add(BuildYControlGroup(), 0, 3);
        rootLayout.Controls.Add(BuildLogGroup(), 0, 4);

        Controls.Add(rootLayout);
        UpdateUiConnectionState();
    }

    private GroupBox BuildConnectionGroup()
    {
        var group = new GroupBox
        {
            Text = "Serial Port 連線設定（三菱 PLC FX3U）",
            Dock = DockStyle.Fill,
            Padding = new Padding(10, 4, 10, 6)
        };

        var flow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            AutoSize = false
        };

        var lblPort = new Label
        {
            Text = "COM Port：",
            AutoSize = true,
            Margin = new Padding(0, 9, 4, 0)
        };

        _cmbPorts = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 105,
            Margin = new Padding(0, 5, 6, 0)
        };

        _btnRefreshPorts = new Button
        {
            Text = "重新整理",
            Width = 82,
            Height = 29,
            Margin = new Padding(0, 4, 10, 0)
        };
        _btnRefreshPorts.Click += (_, _) => RefreshAvailablePorts();

        _btnConnect = new Button
        {
            Text = "連線",
            Width = 86,
            Height = 29,
            BackColor = Color.FromArgb(37, 99, 235),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat,
            Margin = new Padding(0, 4, 10, 0)
        };
        _btnConnect.FlatAppearance.BorderSize = 0;
        _btnConnect.Click += OnConnectButtonClick;

        _btnReadOnce = new Button
        {
            Text = "單次讀取",
            Width = 86,
            Height = 29,
            Margin = new Padding(0, 4, 10, 0)
        };
        _btnReadOnce.Click += async (_, _) => await PollPlcStatesAsync();

        _chkAutoPoll = new CheckBox
        {
            Text = $"自動輪詢 ({PollIntervalMs}ms)",
            Checked = true,
            AutoSize = true,
            Margin = new Padding(0, 8, 14, 0)
        };
        _chkAutoPoll.CheckedChanged += (_, _) =>
        {
            if (_plcClient.IsConnected)
            {
                _pollTimer.Enabled = _chkAutoPoll.Checked;
            }
        };

        var lblParams = new Label
        {
            Text = "參數：9600, 7, Even, 1",
            AutoSize = true,
            ForeColor = Color.FromArgb(71, 85, 105),
            Margin = new Padding(0, 9, 14, 0)
        };

        _lblConnectionStatus = new Label
        {
            Text = "● 未連線",
            AutoSize = true,
            Font = new Font(Font, FontStyle.Bold),
            ForeColor = Color.Crimson,
            Margin = new Padding(0, 9, 0, 0)
        };

        flow.Controls.AddRange(
        [
            lblPort,
            _cmbPorts,
            _btnRefreshPorts,
            _btnConnect,
            _btnReadOnce,
            _chkAutoPoll,
            lblParams,
            _lblConnectionStatus
        ]);

        group.Controls.Add(flow);
        return group;
    }

    private GroupBox BuildLampGroup(string title, string prefix, LedIndicator[] lamps)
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
            Text = "通訊紀錄（TX / RX HEX）",
            Dock = DockStyle.Fill,
            Padding = new Padding(8, 6, 8, 8)
        };

        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2
        };
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));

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
            Width = 88,
            Height = 26,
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
        if (_plcClient.IsConnected)
        {
            _pollTimer.Stop();
            _plcClient.Disconnect();
            ResetAllIndicators();
            UpdateUiConnectionState();
            return;
        }

        if (_cmbPorts.SelectedItem is not string portName || string.IsNullOrWhiteSpace(portName))
        {
            MessageBox.Show(this, "找不到可用的 COM Port，請確認 PLC 傳輸線已連接後再按「重新整理」。", "連線提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        try
        {
            _plcClient.Connect(portName);
            UpdateUiConnectionState();

            // 連線成功後立即讀取一次 X/Y 狀態，再依勾選啟動自動輪詢
            await PollPlcStatesAsync();
            if (_plcClient.IsConnected && _chkAutoPoll.Checked)
            {
                _pollTimer.Start();
            }
        }
        catch (Exception ex)
        {
            AppendLog("ERR", $"連線失敗：{ex.Message}");
            MessageBox.Show(this, $"無法開啟 {portName}：\r\n{ex.Message}", "連線失敗", MessageBoxButtons.OK, MessageBoxIcon.Error);
            UpdateUiConnectionState();
        }
    }

    private async Task PollPlcStatesAsync()
    {
        if (!_plcClient.IsConnected || _isPollingBusy || _isCommandBusy)
        {
            return;
        }

        _isPollingBusy = true;
        try
        {
            bool[] xStates = await _plcClient.ReadXAsync();
            bool[] yStates = await _plcClient.ReadYAsync();

            ApplyXStates(xStates);
            ApplyYStates(yStates);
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
        if (!_plcClient.IsConnected)
        {
            MessageBox.Show(this, "請先連接三菱 PLC FX3U。", "尚未連線", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        if (_isCommandBusy)
        {
            return;
        }

        // 依目前畫面記錄的 Y 狀態決定送出 ON 或 OFF（目前為 OFF -> 送 ON；反之送 OFF）
        bool targetOn = !_currentYStates[index];
        string pointName = Fx3uPlcClient.GetOctalPointName("Y", index);

        _isCommandBusy = true;
        try
        {
            await _plcClient.ForceYAsync(index, targetOn);

            // 指令送出成功後立即回讀 Y 狀態更新燈號與畫面狀態
            bool[] latestY = await _plcClient.ReadYAsync();
            ApplyYStates(latestY);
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
        bool connected = _plcClient.IsConnected;

        _cmbPorts.Enabled = !connected;
        _btnRefreshPorts.Enabled = !connected;
        _btnReadOnce.Enabled = connected;

        _btnConnect.Text = connected ? "斷線" : "連線";
        _btnConnect.BackColor = connected ? Color.FromArgb(220, 38, 38) : Color.FromArgb(37, 99, 235);

        _lblConnectionStatus.Text = connected ? $"● 已連線 ({_plcClient.PortName})" : "● 未連線";
        _lblConnectionStatus.ForeColor = connected ? Color.FromArgb(22, 163, 74) : Color.Crimson;

        foreach (Button btn in _yButtons)
        {
            btn.Enabled = connected;
        }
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

    private void InitializeComponent()
    {

    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _pollTimer.Stop();
        _pollTimer.Dispose();
        _plcClient.CommunicationLogged -= OnPlcCommunicationLogged;
        _plcClient.Dispose();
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

            // 燈號本體（ON 亮綠燈，OFF 熄滅）
            Color fillColor = _isOn ? Color.FromArgb(34, 197, 94) : Color.FromArgb(71, 85, 105);
            Color borderColor = _isOn ? Color.FromArgb(21, 128, 61) : Color.FromArgb(51, 65, 85);

            using (var fillBrush = new SolidBrush(fillColor))
            {
                g.FillEllipse(fillBrush, ledRect);
            }

            // 亮燈高光效果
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

            // 底部接點名稱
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
