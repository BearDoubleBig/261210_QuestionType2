using FX3UMonitor.Question2;

namespace FX3UMonitor;

/// <summary>
/// 獨立的「C# 原始碼即時執行追蹤」大視窗。
/// 整面滿版顯示 Station2Controller.cs，程式執行時以亮黃色高對比反白當前執行行並自動捲動置中。
/// </summary>
public sealed class SourceTraceForm : Form
{
    private readonly Station2Controller _controller;

    private Label _lblBanner = null!;
    private ListView _lvSourceCode = null!;
    private CheckBox _chkAutoScroll = null!;
    private string? _loadedSourcePath;
    private int _highlightedSourceLine;

    public SourceTraceForm(Station2Controller controller)
    {
        _controller = controller;
        InitializeUi();
        LoadSourceFile(Station2Controller.ControllerSourceFilePath);

        _controller.StateChanged += OnControllerStateChanged;
        RefreshHighlight();
    }

    private void InitializeUi()
    {
        Text = "💻 C# 原始碼即時執行追蹤 — Station2Controller.cs";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(860, 560);
        Size = new Size(1080, 740);
        BackColor = Color.FromArgb(15, 23, 42);
        Font = new Font("Microsoft JhengHei UI", 9.5f);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(8),
            ColumnCount = 1,
            RowCount = 2
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var banner = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Color.FromArgb(30, 41, 59),
            Padding = new Padding(10, 4, 10, 4)
        };
        banner.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        banner.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 145));

        _lblBanner = new Label
        {
            Text = "檔案：Station2Controller.cs（待命中）",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = Color.FromArgb(253, 224, 71),
            Font = new Font("Consolas", 10.5f, FontStyle.Bold)
        };

        _chkAutoScroll = new CheckBox
        {
            Text = "自動捲動追蹤",
            Checked = true,
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(226, 232, 240),
            TextAlign = ContentAlignment.MiddleRight
        };

        banner.Controls.Add(_lblBanner, 0, 0);
        banner.Controls.Add(_chkAutoScroll, 1, 0);

        _lvSourceCode = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            HideSelection = false,
            Font = new Font("Consolas", 10.5f),
            BackColor = Color.FromArgb(15, 23, 42),
            ForeColor = Color.FromArgb(203, 213, 225)
        };
        _lvSourceCode.Columns.Add("行號", 64, HorizontalAlignment.Right);
        _lvSourceCode.Columns.Add("C# Source Code", 1400);

        root.Controls.Add(banner, 0, 0);
        root.Controls.Add(_lvSourceCode, 0, 1);
        Controls.Add(root);
    }

    private void LoadSourceFile(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) ||
            string.Equals(_loadedSourcePath, filePath, StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(filePath))
        {
            return;
        }

        string[] lines = File.ReadAllLines(filePath);
        _lvSourceCode.BeginUpdate();
        try
        {
            _lvSourceCode.Items.Clear();
            for (int i = 0; i < lines.Length; i++)
            {
                var item = new ListViewItem((i + 1).ToString())
                {
                    BackColor = Color.FromArgb(15, 23, 42),
                    ForeColor = Color.FromArgb(203, 213, 225)
                };
                item.SubItems.Add(lines[i].Replace("\t", "    "));
                _lvSourceCode.Items.Add(item);
            }
        }
        finally
        {
            _lvSourceCode.EndUpdate();
        }

        _loadedSourcePath = filePath;
        _highlightedSourceLine = 0;
        _lblBanner.Text = $"檔案：{Path.GetFileName(filePath)}（共 {lines.Length} 行）";
    }

    private void OnControllerStateChanged()
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            BeginInvoke(RefreshHighlight);
        }
        else
        {
            RefreshHighlight();
        }
    }

    private void RefreshHighlight()
    {
        string? filePath = _controller.ActiveSourceFilePath;
        int lineNumber = _controller.ActiveSourceLine;

        if (!string.IsNullOrWhiteSpace(filePath) &&
            !string.Equals(_loadedSourcePath, filePath, StringComparison.OrdinalIgnoreCase))
        {
            LoadSourceFile(filePath);
        }

        if (_lvSourceCode.Items.Count == 0 || lineNumber <= 0 || lineNumber > _lvSourceCode.Items.Count)
        {
            return;
        }

        if (_highlightedSourceLine != lineNumber)
        {
            _lvSourceCode.BeginUpdate();
            try
            {
                if (_highlightedSourceLine > 0 && _highlightedSourceLine <= _lvSourceCode.Items.Count)
                {
                    ListViewItem prev = _lvSourceCode.Items[_highlightedSourceLine - 1];
                    prev.BackColor = Color.FromArgb(15, 23, 42);
                    prev.ForeColor = Color.FromArgb(203, 213, 225);
                    prev.Font = _lvSourceCode.Font;
                }

                ListViewItem curr = _lvSourceCode.Items[lineNumber - 1];
                curr.BackColor = Color.FromArgb(250, 204, 21);
                curr.ForeColor = Color.FromArgb(15, 23, 42);
                curr.Font = new Font(_lvSourceCode.Font, FontStyle.Bold);
                _highlightedSourceLine = lineNumber;

                if (_chkAutoScroll.Checked)
                {
                    int targetScroll = Math.Min(_lvSourceCode.Items.Count - 1, lineNumber + 8);
                    _lvSourceCode.Items[targetScroll].EnsureVisible();
                    curr.EnsureVisible();
                }
            }
            finally
            {
                _lvSourceCode.EndUpdate();
            }
        }

        string fileName = string.IsNullOrWhiteSpace(_loadedSourcePath) ? "Station2Controller.cs" : Path.GetFileName(_loadedSourcePath);
        _lblBanner.Text = $"▶ 執行中：{fileName} : 第 {lineNumber} 行  |  {_controller.StepName}";
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _controller.StateChanged -= OnControllerStateChanged;
        base.OnFormClosing(e);
    }
}
