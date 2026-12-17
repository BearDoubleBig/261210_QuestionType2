using FX3UMonitor.Question2;

namespace FX3UMonitor;

/// <summary>
/// 機丙第二題「動作流程監控與動作 Log」獨立視窗。
/// 滿版顯示復歸、單一、連續、指定 4 種模式的完整條列步驟與專屬動作 Log，
/// 並可透過頂部按鈕另開獨立的「C# 原始碼即時執行追蹤」大視窗。
/// </summary>
public sealed class FlowMonitorForm : Form
{
    private readonly Station2Controller _controller;
    private readonly Dictionary<FlowMonitorMode, (TabPage Tab, ListView List)> _modeViews = [];

    private TabControl _tabModes = null!;
    private Label _lblCurrentBanner = null!;
    private CheckBox _chkAutoSwitchTab = null!;
    private TextBox _txtActionLog = null!;
    private SourceTraceForm? _sourceTraceForm;
    private SfcCanvasForm? _sfcCanvasForm;

    public FlowMonitorForm(Station2Controller controller)
    {
        _controller = controller;
        InitializeUi();
        LoadInitialActionLogs();

        _controller.StateChanged += OnControllerStateChanged;
        _controller.ActionLogged += OnActionLogged;

        RefreshStepHighlights();
    }

    private void InitializeUi()
    {
        Text = "動作流程監控與動作 Log（復歸 / 單一 / 連續 / 指定）";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(960, 680);
        Size = new Size(1060, 740);
        BackColor = Color.FromArgb(245, 247, 250);
        Font = new Font("Microsoft JhengHei UI", 9.5f);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(10),
            ColumnCount = 1,
            RowCount = 3
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 60));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 40));

        // 1. 頂部即時步驟橫幅 + 獨立開啟「向量 SFC 流程圖」與「C# 原始碼視窗」按鈕
        var bannerPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 4,
            RowCount = 1,
            BackColor = Color.FromArgb(30, 41, 59),
            Padding = new Padding(10, 4, 10, 4)
        };
        bannerPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bannerPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 160));
        bannerPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 178));
        bannerPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 184));

        _lblCurrentBanner = new Label
        {
            Text = "目前步驟：待命中",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = Color.White,
            Font = new Font("Microsoft JhengHei UI", 10.5f, FontStyle.Bold)
        };

        _chkAutoSwitchTab = new CheckBox
        {
            Text = "執行時自動切換分頁",
            Checked = true,
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(226, 232, 240),
            TextAlign = ContentAlignment.MiddleRight
        };

        var btnOpenSfc = new Button
        {
            Text = "📐 向量 SFC 流程圖",
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(124, 58, 237),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat,
            Font = new Font("Microsoft JhengHei UI", 9.5f, FontStyle.Bold),
            Margin = new Padding(8, 3, 0, 3)
        };
        btnOpenSfc.FlatAppearance.BorderSize = 0;
        btnOpenSfc.Click += OnOpenSfcWindowClick;

        var btnOpenSource = new Button
        {
            Text = "💻 開啟 C# 原始碼視窗",
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(2, 132, 199),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat,
            Font = new Font("Microsoft JhengHei UI", 9.5f, FontStyle.Bold),
            Margin = new Padding(8, 3, 0, 3)
        };
        btnOpenSource.FlatAppearance.BorderSize = 0;
        btnOpenSource.Click += OnOpenSourceWindowClick;

        bannerPanel.Controls.Add(_lblCurrentBanner, 0, 0);
        bannerPanel.Controls.Add(_chkAutoSwitchTab, 1, 0);
        bannerPanel.Controls.Add(btnOpenSfc, 2, 0);
        bannerPanel.Controls.Add(btnOpenSource, 3, 0);

        // 2. 中間滿版 4 模式步驟分頁
        _tabModes = new TabControl { Dock = DockStyle.Fill };
        AddModeTab(FlowMonitorMode.HomeReturn, "復歸（原點復歸）");
        AddModeTab(FlowMonitorMode.SingleCycle, "單一（單一循環）");
        AddModeTab(FlowMonitorMode.ContinuousCycle, "連續（連續循環）");
        AddModeTab(FlowMonitorMode.FlipOnly, "指定（翻料功能）");

        // 3. 下方專屬動作 Log 區
        var logGroup = new GroupBox
        {
            Text = "動作 Log（Action Log）",
            Dock = DockStyle.Fill,
            Padding = new Padding(8, 4, 8, 6)
        };

        var logLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2
        };
        logLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        logLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));

        _txtActionLog = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            Font = new Font("Consolas", 9.5f),
            BackColor = Color.FromArgb(15, 23, 42),
            ForeColor = Color.FromArgb(134, 239, 172)
        };

        var logBtnFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Padding = new Padding(0, 4, 0, 0)
        };

        var btnExport = new Button { Text = "匯出動作 Log (.txt)", Width = 152, Height = 28 };
        btnExport.Click += OnExportLogClick;

        var btnClear = new Button { Text = "清除動作 Log", Width = 118, Height = 28 };
        btnClear.Click += (_, _) =>
        {
            _controller.ClearActionLogs();
            _txtActionLog.Clear();
        };

        logBtnFlow.Controls.AddRange([btnExport, btnClear]);
        logLayout.Controls.Add(_txtActionLog, 0, 0);
        logLayout.Controls.Add(logBtnFlow, 0, 1);
        logGroup.Controls.Add(logLayout);

        root.Controls.Add(bannerPanel, 0, 0);
        root.Controls.Add(_tabModes, 0, 1);
        root.Controls.Add(logGroup, 0, 2);

        Controls.Add(root);
    }

    private void OnOpenSfcWindowClick(object? sender, EventArgs e)
    {
        if (_sfcCanvasForm is null || _sfcCanvasForm.IsDisposed)
        {
            _sfcCanvasForm = new SfcCanvasForm(_controller);
            _sfcCanvasForm.Show(Owner ?? this);
        }
        else
        {
            if (_sfcCanvasForm.WindowState == FormWindowState.Minimized)
            {
                _sfcCanvasForm.WindowState = FormWindowState.Normal;
            }
            _sfcCanvasForm.BringToFront();
            _sfcCanvasForm.Focus();
        }
    }

    private void OnOpenSourceWindowClick(object? sender, EventArgs e)
    {
        if (_sourceTraceForm is null || _sourceTraceForm.IsDisposed)
        {
            _sourceTraceForm = new SourceTraceForm(_controller);
            _sourceTraceForm.Show(Owner ?? this);
        }
        else
        {
            if (_sourceTraceForm.WindowState == FormWindowState.Minimized)
            {
                _sourceTraceForm.WindowState = FormWindowState.Normal;
            }
            _sourceTraceForm.BringToFront();
            _sourceTraceForm.Focus();
        }
    }

    private void AddModeTab(FlowMonitorMode mode, string tabTitle)
    {
        var tab = new TabPage(tabTitle)
        {
            BackColor = Color.White,
            Padding = new Padding(4)
        };

        var list = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            GridLines = true,
            HideSelection = false,
            Font = new Font("Microsoft JhengHei UI", 9.5f)
        };

        list.Columns.Add("狀態", 82, HorizontalAlignment.Center);
        list.Columns.Add("編號", 56, HorizontalAlignment.Center);
        list.Columns.Add("動作說明", 240);
        list.Columns.Add("輸出動作 (Y)", 330);
        list.Columns.Add("等待感測 (X) / 條件", 280);

        foreach (FlowStepDefinition step in Station2FlowCatalog.GetSteps(mode))
        {
            var item = new ListViewItem("○ 待命")
            {
                Tag = step.StepId
            };
            item.SubItems.Add(step.StepId);
            item.SubItems.Add(step.Title);
            item.SubItems.Add(step.OutputY);
            item.SubItems.Add(step.WaitSensorX);
            list.Items.Add(item);
        }

        tab.Controls.Add(list);
        _tabModes.TabPages.Add(tab);
        _modeViews[mode] = (tab, list);
    }

    private void LoadInitialActionLogs()
    {
        IReadOnlyList<string> snapshot = _controller.GetActionLogSnapshot();
        if (snapshot.Count > 0)
        {
            _txtActionLog.Text = string.Join(Environment.NewLine, snapshot) + Environment.NewLine;
            _txtActionLog.SelectionStart = _txtActionLog.TextLength;
            _txtActionLog.ScrollToCaret();
        }
    }

    private void OnControllerStateChanged()
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            BeginInvoke(RefreshStepHighlights);
        }
        else
        {
            RefreshStepHighlights();
        }
    }

    private void OnActionLogged(string entry)
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            BeginInvoke(() => AppendActionLog(entry));
        }
        else
        {
            AppendActionLog(entry);
        }
    }

    private void AppendActionLog(string entry)
    {
        if (_txtActionLog.Lines.Length > 500)
        {
            _txtActionLog.Clear();
        }
        _txtActionLog.AppendText(entry + Environment.NewLine);
    }

    private void RefreshStepHighlights()
    {
        FlowMonitorMode activeMode = _controller.ActiveFlowMode;
        string? activeStepId = _controller.ActiveStepId;
        IReadOnlySet<string> completed = _controller.GetCompletedStepIdsSnapshot();

        string modeLabel = activeMode switch
        {
            FlowMonitorMode.HomeReturn => "復歸模式",
            FlowMonitorMode.SingleCycle => "單一模式",
            FlowMonitorMode.ContinuousCycle => "連續模式",
            FlowMonitorMode.FlipOnly => "指定模式",
            _ => "待命"
        };

        string lineBadge = _controller.ActiveSourceLine > 0 ? $" [Line {_controller.ActiveSourceLine}]" : string.Empty;
        _lblCurrentBanner.Text = activeStepId is not null
            ? $"▶ [{modeLabel}] 步驟 {activeStepId}{lineBadge} — {_controller.StepName}"
            : $"[{modeLabel}]{lineBadge} {_controller.StepName}";

        if (_chkAutoSwitchTab.Checked && activeMode != FlowMonitorMode.None && _modeViews.TryGetValue(activeMode, out var activeView))
        {
            if (_tabModes.SelectedTab != activeView.Tab)
            {
                _tabModes.SelectedTab = activeView.Tab;
            }
        }

        foreach (var (mode, (_, list)) in _modeViews)
        {
            bool isCurrentMode = mode == activeMode;
            list.BeginUpdate();
            try
            {
                foreach (ListViewItem item in list.Items)
                {
                    string stepId = (string)item.Tag!;
                    if (isCurrentMode && string.Equals(stepId, activeStepId, StringComparison.Ordinal))
                    {
                        item.Text = "▶ 執行中";
                        item.BackColor = Color.FromArgb(219, 234, 254);
                        item.ForeColor = Color.FromArgb(29, 78, 216);
                        item.Font = new Font(list.Font, FontStyle.Bold);
                        item.EnsureVisible();
                    }
                    else if (isCurrentMode && completed.Contains(stepId))
                    {
                        item.Text = "✔ 完成";
                        item.BackColor = Color.FromArgb(220, 252, 231);
                        item.ForeColor = Color.FromArgb(22, 101, 52);
                        item.Font = list.Font;
                    }
                    else
                    {
                        item.Text = "○ 待命";
                        item.BackColor = Color.White;
                        item.ForeColor = Color.FromArgb(51, 65, 85);
                        item.Font = list.Font;
                    }
                }
            }
            finally
            {
                list.EndUpdate();
            }
        }
    }

    private void OnExportLogClick(object? sender, EventArgs e)
    {
        using var dialog = new SaveFileDialog
        {
            Title = "匯出動作 Log",
            Filter = "文字檔 (*.txt)|*.txt|Log 檔 (*.log)|*.log",
            FileName = $"FX3U_ActionLog_{DateTime.Now:yyyyMMdd_HHmmss}.txt"
        };

        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            File.WriteAllText(dialog.FileName, _txtActionLog.Text);
            MessageBox.Show(this, $"動作 Log 已匯出至：\r\n{dialog.FileName}", "匯出完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _controller.StateChanged -= OnControllerStateChanged;
        _controller.ActionLogged -= OnActionLogged;
        if (_sourceTraceForm is { IsDisposed: false })
        {
            _sourceTraceForm.Close();
        }
        if (_sfcCanvasForm is { IsDisposed: false })
        {
            _sfcCanvasForm.Close();
        }
        base.OnFormClosing(e);
    }
}
