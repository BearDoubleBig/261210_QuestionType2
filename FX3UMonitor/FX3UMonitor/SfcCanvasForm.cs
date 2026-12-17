using System.Drawing.Drawing2D;
using FX3UMonitor.Question2;

namespace FX3UMonitor;

/// <summary>
/// 2D 向量畫布 SFC（順序功能圖 / GRAFCET）即時反白與暫停點監控視窗。
/// 完整繪製「工作模式動作流程」、「指定功能 (%)」與「急停及復歸流程」，
/// 支援即時步序反白、滑鼠點擊任一步序設定／取消暫停點 (Breakpoint)、繼續執行與單步執行。
/// </summary>
public sealed class SfcCanvasForm : Form
{
    private readonly Station2Controller _controller;

    private Label _lblStatus = null!;
    private Button _btnContinue = null!;
    private Button _btnStepNext = null!;
    private Button _btnClearBp = null!;
    private SfcVectorCanvas _canvas = null!;

    public SfcCanvasForm(Station2Controller controller)
    {
        _controller = controller;
        InitializeUi();
        _controller.StateChanged += OnControllerStateChanged;
        RefreshView();
    }

    private void InitializeUi()
    {
        Text = "📐 向量 SFC 流程監控與暫停點（點擊任一步序方塊可設定／取消暫停點）";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(1020, 720);
        Size = new Size(1240, 880);
        BackColor = Color.FromArgb(248, 250, 252);
        Font = new Font("Microsoft JhengHei UI", 9.5f);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        // 頂部控制列（繼續、單步、清除暫停點、即時狀態與圖例）
        var topBar = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(30, 41, 59),
            Padding = new Padding(10, 8, 10, 8)
        };

        var flow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false
        };

        _btnContinue = CreateToolbarButton("▶ 繼續執行", Color.FromArgb(22, 163, 74), 114);
        _btnContinue.Click += (_, _) => _controller.ResumeFromBreakpoint();

        _btnStepNext = CreateToolbarButton("⏭ 單步執行", Color.FromArgb(2, 132, 199), 114);
        _btnStepNext.Click += (_, _) => _controller.StepNextFromBreakpoint();

        _btnClearBp = CreateToolbarButton("🧹 清除暫停點", Color.FromArgb(100, 116, 139), 124);
        _btnClearBp.Click += (_, _) => _controller.ClearAllBreakpoints();

        _lblStatus = new Label
        {
            Text = "目前步序：[1] 待機 — 點擊任一步序方塊設定暫停點",
            AutoSize = true,
            ForeColor = Color.White,
            Font = new Font("Microsoft JhengHei UI", 10f, FontStyle.Bold),
            Margin = new Padding(14, 8, 10, 0)
        };

        flow.Controls.AddRange([_btnContinue, _btnStepNext, _btnClearBp, _lblStatus]);
        topBar.Controls.Add(flow);

        _canvas = new SfcVectorCanvas(_controller)
        {
            Dock = DockStyle.Fill
        };

        root.Controls.Add(topBar, 0, 0);
        root.Controls.Add(_canvas, 0, 1);
        Controls.Add(root);
    }

    private static Button CreateToolbarButton(string text, Color backColor, int width)
    {
        var btn = new Button
        {
            Text = text,
            Width = width,
            Height = 34,
            BackColor = backColor,
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat,
            Font = new Font("Microsoft JhengHei UI", 9.5f, FontStyle.Bold),
            Margin = new Padding(0, 0, 8, 0)
        };
        btn.FlatAppearance.BorderSize = 0;
        return btn;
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

    private void RefreshView()
    {
        bool paused = _controller.IsPausedAtBreakpoint;
        _btnContinue.Enabled = paused;
        _btnStepNext.Enabled = paused;

        int bpCount = _controller.GetBreakpointsSnapshot().Count;
        _btnClearBp.Text = bpCount > 0 ? $"🧹 清除暫停點 ({bpCount})" : "🧹 清除暫停點";

        if (paused)
        {
            _lblStatus.Text = $"⏸ 暫停於 SFC [{_controller.PausedSfcStepId}] — 請按「繼續執行」或「單步執行」";
            _lblStatus.ForeColor = Color.FromArgb(253, 224, 71);
        }
        else
        {
            _lblStatus.Text = $"▶ 目前步序：[{_controller.ActiveSfcStepId}] {_controller.StepName}（點擊方塊設/取消暫停點）";
            _lblStatus.ForeColor = Color.White;
        }

        _canvas.Invalidate();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _controller.StateChanged -= OnControllerStateChanged;
        base.OnFormClosing(e);
    }

    /// <summary>
    /// 反鋸齒 2D 向量 SFC 繪圖畫布（邏輯尺寸 1220 x 960，自動等比例縮放適應視窗大小）。
    /// </summary>
    private sealed class SfcVectorCanvas : Control
    {
        private const float LogicalWidth = 1220f;
        private const float LogicalHeight = 960f;

        private readonly Station2Controller _controller;
        private readonly List<SfcNode> _nodes = [];
        private readonly List<SfcWire> _wires = [];
        private readonly List<SfcTransition> _transitions = [];

        private float _scale = 1f;
        private float _offsetX;
        private float _offsetY;
        private string? _hoveredNodeId;

        private sealed record SfcNode(
            string Id,
            string Qualifier,
            string ActionText,
            RectangleF StepRect,
            RectangleF ActionRect,
            bool IsInitial = false,
            string? SecondaryAction = null,
            RectangleF? SecondaryActionRect = null);

        private sealed record SfcWire(PointF From, PointF To, bool ArrowEnd = false, string? Label = null);
        private sealed record SfcTransition(float X, float Y, string Label, bool LabelLeft = false);

        public SfcVectorCanvas(Station2Controller controller)
        {
            _controller = controller;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
            BackColor = Color.White;

            BuildOfficialDiagramGeometry();
        }

        private void BuildOfficialDiagramGeometry()
        {
            // === 左欄：工作模式動作流程 (1 ~ 12, 3') ===
            const float lx = 58f;
            AddStep("1", "N", "系統初始／待機燈亮／運轉燈滅", lx, 62, 230, 42, isInitial: true);
            AddStep("2", "S", "判別顏色(紅s2/黑~s2)、姿勢(上s1/下~s1)\n運轉燈亮／待機燈滅、進料延遲 T0", lx, 162, 290, 48);
            AddStep("3'", "S", "紅燈閃亮(0.5/0.5)\n至黑色料排料止", 390, 266, 152, 46);

            AddStep("3", "S", "氣壓夾爪夾料 C+ 並計時 T1", lx, 344, 212, 38);
            AddStep("4", "S", "垂直缸上升 A+", lx, 416, 170, 34);
            AddStep("5", "S", "迴轉馬達正轉 R1", lx, 484, 154, 34, secondaryAction: "迴轉馬達反轉 R2");
            AddStep("6", "S", "垂直缸下降 A-", lx, 556, 170, 34);
            AddStep("7", "S", "氣壓夾爪放鬆 C-", lx, 624, 170, 34);
            AddStep("8", "S", "迴轉缸轉至進料端 B", lx, 692, 186, 34);
            AddStep("9", "S", "真空吸盤吸 D+", lx, 760, 170, 34);
            AddStep("10", "S", "迴轉缸轉至出料端", lx, 828, 180, 34);
            AddStep("11", "S", "真空吸盤放 D-", lx, 892, 170, 34);
            AddStep("12", "S", "模式判別／計數＋1／清除記憶", 360, 892, 220, 34);

            // 左欄連線與轉移條件
            float lcx = lx + 19f;
            _wires.Add(new(new(lcx, 104), new(lcx, 162)));
            _transitions.Add(new(lcx, 124, "工作模式：COS1 右切"));
            _transitions.Add(new(lcx, 144, "原點條件 & s0 & ST/RST"));

            // Step 2 分支橫線
            _wires.Add(new(new(lcx, 210), new(lcx, 344)));
            _transitions.Add(new(lcx, 232, "單一(COS2中立)／連續(右切)"));
            _transitions.Add(new(lcx, 294, "紅料朝下 (~s1)"));

            // 分支至 3'（黑料）與 %（指定功能）
            _wires.Add(new(new(lcx, 250), new(622, 250)));
            _wires.Add(new(new(409, 250), new(409, 266)));
            _transitions.Add(new(409, 258, "黑料 (~s2)"));
            _wires.Add(new(new(409, 312), new(409, 336), true, "→ 3 (朝下) / 8 (朝上)"));

            // 紅料朝上跳至 8
            _wires.Add(new(new(258, 250), new(258, 294), true, "紅料朝上(s1) → 8"));

            // 3 -> 4 -> 5 -> 6 -> 7 -> 8 -> 9 -> 10 -> 11 -> 12
            _wires.Add(new(new(lcx, 382), new(lcx, 416)));
            _transitions.Add(new(lcx, 399, "T1 (500ms)"));
            _wires.Add(new(new(lcx, 450), new(lcx, 484)));
            _transitions.Add(new(lcx, 467, "a1 (X0)"));
            _wires.Add(new(new(lcx, 518), new(lcx, 556)));
            _transitions.Add(new(lcx, 537, "e1(X6) / e0(X7)"));
            _wires.Add(new(new(lcx, 590), new(lcx, 624)));
            _transitions.Add(new(lcx, 607, "a0 (X1)"));
            _wires.Add(new(new(lcx, 658), new(lcx, 692)));
            _transitions.Add(new(lcx, 675, "c0 (X4)"));
            _wires.Add(new(new(lcx, 726), new(lcx, 760)));
            _transitions.Add(new(lcx, 743, "b1 (X2)"));
            _wires.Add(new(new(lcx, 794), new(lcx, 828)));
            _transitions.Add(new(lcx, 811, "ps1 (X5)"));
            _wires.Add(new(new(lcx, 862), new(lcx, 892)));
            _transitions.Add(new(lcx, 877, "b0 (X3)"));
            _wires.Add(new(new(290, 909), new(360, 909), true, "~ps1"));

            // === 中欄：指定功能（翻料 % : 3'' ~ 7''）===
            const float mx = 468f;
            float mcx = mx + 19f;
            _wires.Add(new(new(622, 250), new(622, 330), true, "指定功能 COS2 左切 (%)"));

            AddStep("3''", "S", "運轉燈閃爍、夾爪夾料 C+ 計時 T1", mx, 400, 232, 42);
            AddStep("4''", "S", "垂直缸上升 A+", mx, 476, 170, 34);
            AddStep("5''", "S", "迴轉馬達正轉 R1", mx, 544, 148, 34, secondaryAction: "反轉 R2");
            AddStep("6''", "S", "垂直缸下降 A-", mx, 616, 170, 34);
            AddStep("7''", "S", "氣壓夾爪放鬆 C-、運轉燈滅", mx, 684, 210, 38);

            _wires.Add(new(new(mcx, 442), new(mcx, 476)));
            _transitions.Add(new(mcx, 459, "T1"));
            _wires.Add(new(new(mcx, 510), new(mcx, 544)));
            _transitions.Add(new(mcx, 527, "a1 (X0)"));
            _wires.Add(new(new(mcx, 578), new(mcx, 616)));
            _transitions.Add(new(mcx, 597, "e1 / e0"));
            _wires.Add(new(new(mcx, 650), new(mcx, 684)));
            _transitions.Add(new(mcx, 667, "a0 (X1)"));
            _wires.Add(new(new(mcx, 722), new(mcx, 762), true, "c0 → 回 1"));

            // === 右欄：急停及復歸流程 (22 ~ 27, 23', 24') ===
            const float rx = 805f;
            float rcx = rx + 19f;
            AddStep("22", "E", "緊急停止／切斷動力(保Y3/Y5)／燈全滅", rx, 166, 265, 42);
            AddStep("23", "R", "垂直缸上升 A+\n黃燈閃亮計時 3 秒 T2", rx, 320, 170, 46);
            AddStep("24", "R", "迴轉馬達一律正轉 R1", rx, 408, 170, 34);
            AddStep("25", "R", "垂直缸下降 A-", rx, 482, 160, 34);
            AddStep("26", "R", "氣壓夾爪放鬆 C-", rx, 556, 160, 34);

            AddStep("23'", "R", "迴轉缸回出料端 b0\n黃燈閃亮計時 3 秒", 1018, 320, 152, 46);
            AddStep("24'", "R", "真空吸盤放 D-", 1018, 430, 145, 36);

            AddStep("27", "N", "機械停止／待機燈 GL 亮／黃燈 YL 滅", rx, 652, 265, 42);

            _wires.Add(new(new(rcx, 118), new(rcx, 166)));
            _transitions.Add(new(rcx, 142, "~EMS 按下急停鈕"));

            _wires.Add(new(new(rcx, 208), new(rcx, 320)));
            _transitions.Add(new(rcx, 230, "EMS 解除急停"));
            _transitions.Add(new(rcx, 254, "復歸：COS1 左切 & ST/RST"));
            _transitions.Add(new(rcx, 296, "~c0 (夾持中)"));

            // 右分支：c0 (夾爪已打開) -> 23' -> 24' -> 27
            _wires.Add(new(new(rcx, 278), new(1037, 278)));
            _wires.Add(new(new(1037, 278), new(1037, 320)));
            _transitions.Add(new(1037, 296, "c0 (已打開)"));
            _wires.Add(new(new(1037, 366), new(1037, 430)));
            _transitions.Add(new(1037, 398, "b0 (X3)"));
            _wires.Add(new(new(1037, 466), new(1037, 624)));
            _wires.Add(new(new(1037, 624), new(rcx, 624)));

            // 左分支：23 -> 24 -> 25 -> 26 -> 27
            _wires.Add(new(new(rcx, 366), new(rcx, 408)));
            _transitions.Add(new(rcx, 387, "a1 (X0)"));
            _wires.Add(new(new(rcx, 442), new(rcx, 482)));
            _transitions.Add(new(rcx, 462, "e1 (X6)"));
            _wires.Add(new(new(rcx, 516), new(rcx, 556)));
            _transitions.Add(new(rcx, 536, "a0 (X1)"));
            _wires.Add(new(new(rcx, 590), new(rcx, 652)));
            _transitions.Add(new(rcx, 610, "c0 & T2(3s)"));
            _wires.Add(new(new(rcx, 694), new(rcx, 742), true, "回 1 (待機)"));
        }

        private void AddStep(
            string id,
            string qualifier,
            string actionText,
            float x,
            float y,
            float actionWidth,
            float height,
            bool isInitial = false,
            string? secondaryAction = null)
        {
            var stepRect = new RectangleF(x, y, 38, height);
            var actionRect = new RectangleF(x + 54, y, actionWidth, height);
            RectangleF? secRect = secondaryAction is not null
                ? new RectangleF(x + 54 + actionWidth + 10, y, 128, height)
                : null;
            _nodes.Add(new SfcNode(id, qualifier, actionText, stepRect, actionRect, isInitial, secondaryAction, secRect));
        }

        private void ComputeTransform()
        {
            float pad = 16f;
            float availW = Math.Max(100f, Width - pad * 2);
            float availH = Math.Max(100f, Height - pad * 2);
            _scale = Math.Min(availW / LogicalWidth, availH / LogicalHeight);
            _offsetX = (Width - LogicalWidth * _scale) * 0.5f;
            _offsetY = (Height - LogicalHeight * _scale) * 0.5f;
        }

        private PointF ScreenToLogical(Point p) => new((p.X - _offsetX) / _scale, (p.Y - _offsetY) / _scale);

        private SfcNode? HitTestNode(Point screenPt)
        {
            PointF lp = ScreenToLogical(screenPt);
            foreach (SfcNode node in _nodes)
            {
                RectangleF hitBox = RectangleF.Union(node.StepRect, node.ActionRect);
                if (hitBox.Contains(lp))
                {
                    return node;
                }
            }
            return null;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            SfcNode? hit = HitTestNode(e.Location);
            string? nextHover = hit?.Id;
            if (nextHover != _hoveredNodeId)
            {
                _hoveredNodeId = nextHover;
                Cursor = hit is not null ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left) return;

            SfcNode? hit = HitTestNode(e.Location);
            if (hit is not null)
            {
                _controller.ToggleBreakpoint(hit.Id);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            ComputeTransform();

            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            g.TranslateTransform(_offsetX, _offsetY);
            g.ScaleTransform(_scale, _scale);

            using var titleFont = new Font("Microsoft JhengHei UI", 14f, FontStyle.Bold);
            using var stepFont = new Font("Consolas", 11f, FontStyle.Bold);
            using var bodyFont = new Font("Microsoft JhengHei UI", 9f);
            using var smallFont = new Font("Microsoft JhengHei UI", 8.5f, FontStyle.Bold);

            // Section titles (matching official poster)
            DrawSectionHeader(g, "工作模式動作流程", new RectangleF(58, 12, 260, 34), titleFont);
            DrawSectionHeader(g, "指定功能（翻料 %）", new RectangleF(468, 348, 220, 34), titleFont);
            DrawSectionHeader(g, "急停及復歸流程", new RectangleF(805, 12, 230, 34), titleFont);

            // Oval "任何狀態"
            using (var ovalPen = new Pen(Color.FromArgb(51, 65, 85), 1.8f))
            using (var ovalBrush = new SolidBrush(Color.FromArgb(241, 245, 249)))
            {
                var ovalRect = new RectangleF(762, 72, 124, 44);
                g.FillEllipse(ovalBrush, ovalRect);
                g.DrawEllipse(ovalPen, ovalRect);
                DrawCenteredText(g, "任何狀態", bodyFont, Color.FromArgb(15, 23, 42), ovalRect);
            }

            // Wires & arrows
            using var wirePen = new Pen(Color.FromArgb(71, 85, 105), 1.8f);
            using var arrowCap = new AdjustableArrowCap(4.5f, 5.5f);
            using var arrowPen = new Pen(Color.FromArgb(71, 85, 105), 1.8f) { CustomEndCap = arrowCap };

            foreach (SfcWire wire in _wires)
            {
                g.DrawLine(wire.ArrowEnd ? arrowPen : wirePen, wire.From, wire.To);
                if (!string.IsNullOrEmpty(wire.Label))
                {
                    using var lblBrush = new SolidBrush(Color.FromArgb(30, 64, 175));
                    g.DrawString(wire.Label, smallFont, lblBrush, wire.To.X + 6, wire.To.Y - 14);
                }
            }

            // Transition crossbars
            using var transPen = new Pen(Color.FromArgb(15, 23, 42), 3f);
            using var transTextBrush = new SolidBrush(Color.FromArgb(51, 65, 85));
            foreach (SfcTransition tr in _transitions)
            {
                g.DrawLine(transPen, tr.X - 10, tr.Y, tr.X + 10, tr.Y);
                g.DrawString(tr.Label, smallFont, transTextBrush, tr.X + 14, tr.Y - 8);
            }

            // Nodes with Live Execution Highlight & Breakpoint markers
            string activeId = _controller.ActiveSfcStepId;
            bool isPaused = _controller.IsPausedAtBreakpoint;
            string? pausedId = _controller.PausedSfcStepId;
            IReadOnlySet<string> completed = _controller.GetCompletedSfcStepIdsSnapshot();
            IReadOnlySet<string> breakpoints = _controller.GetBreakpointsSnapshot();

            foreach (SfcNode node in _nodes)
            {
                bool isNodePaused = isPaused && string.Equals(node.Id, pausedId, StringComparison.Ordinal);
                bool isNodeActive = !isNodePaused && string.Equals(node.Id, activeId, StringComparison.Ordinal);
                bool isNodeCompleted = !isNodeActive && !isNodePaused && completed.Contains(node.Id);
                bool hasBp = breakpoints.Contains(node.Id);
                bool isHovered = string.Equals(node.Id, _hoveredNodeId, StringComparison.Ordinal);

                Color fill = isNodePaused
                    ? Color.FromArgb(254, 240, 138)   // 暫停亮黃
                    : isNodeActive
                        ? Color.FromArgb(186, 230, 253) // 執行中亮藍
                        : isNodeCompleted
                            ? Color.FromArgb(220, 252, 231) // 已完成淡綠
                            : isHovered
                                ? Color.FromArgb(241, 245, 249)
                                : Color.White;

                Color border = isNodePaused
                    ? Color.FromArgb(220, 38, 38)
                    : isNodeActive
                        ? Color.FromArgb(2, 132, 199)
                        : Color.FromArgb(30, 41, 59);

                float borderWidth = (isNodePaused || isNodeActive) ? 3.2f : 1.6f;

                // Connecting stub between step box and action box
                g.DrawLine(wirePen, node.StepRect.Right, node.StepRect.Top + node.StepRect.Height * 0.5f,
                    node.ActionRect.Left, node.ActionRect.Top + node.ActionRect.Height * 0.5f);

                // Step box
                using (var b = new SolidBrush(fill))
                using (var p = new Pen(border, borderWidth))
                {
                    g.FillRectangle(b, node.StepRect);
                    g.DrawRectangle(p, node.StepRect.X, node.StepRect.Y, node.StepRect.Width, node.StepRect.Height);
                    if (node.IsInitial)
                    {
                        var inner = RectangleF.Inflate(node.StepRect, -4, -4);
                        g.DrawRectangle(p, inner.X, inner.Y, inner.Width, inner.Height);
                    }
                }
                DrawCenteredText(g, node.Id, stepFont, Color.FromArgb(15, 23, 42), node.StepRect);

                // Action box (Qualifier | Description)
                using (var b = new SolidBrush(fill))
                using (var p = new Pen(border, borderWidth))
                {
                    g.FillRectangle(b, node.ActionRect);
                    g.DrawRectangle(p, node.ActionRect.X, node.ActionRect.Y, node.ActionRect.Width, node.ActionRect.Height);
                    g.DrawLine(p, node.ActionRect.X + 24, node.ActionRect.Y, node.ActionRect.X + 24, node.ActionRect.Bottom);
                }
                DrawCenteredText(g, node.Qualifier, smallFont, Color.FromArgb(30, 41, 59),
                    new RectangleF(node.ActionRect.X, node.ActionRect.Y, 24, node.ActionRect.Height));

                var textArea = new RectangleF(node.ActionRect.X + 28, node.ActionRect.Y + 2, node.ActionRect.Width - 32, node.ActionRect.Height - 4);
                using (var tb = new SolidBrush(Color.FromArgb(15, 23, 42)))
                using (var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center })
                {
                    g.DrawString(node.ActionText, bodyFont, tb, textArea, sf);
                }

                // Secondary action box (for R2 reverse on Step 5 / 5'')
                if (node.SecondaryAction is not null && node.SecondaryActionRect is RectangleF sr)
                {
                    using var b = new SolidBrush(fill);
                    using var p = new Pen(border, borderWidth);
                    g.FillRectangle(b, sr);
                    g.DrawRectangle(p, sr.X, sr.Y, sr.Width, sr.Height);
                    DrawCenteredText(g, node.SecondaryAction, bodyFont, Color.FromArgb(15, 23, 42), sr);
                }

                // Red Breakpoint dot ●
                if (hasBp)
                {
                    using var bpBrush = new SolidBrush(Color.FromArgb(220, 38, 38));
                    using var bpRing = new Pen(Color.White, 2f);
                    var dot = new RectangleF(node.StepRect.X - 9, node.StepRect.Y - 9, 18, 18);
                    g.FillEllipse(bpBrush, dot);
                    g.DrawEllipse(bpRing, dot);
                }

                // Live status badge (▶ 執行中 / ⏸ 暫停)
                if (isNodePaused || isNodeActive)
                {
                    string badgeText = isNodePaused ? "⏸ 暫停" : "▶ 執行中";
                    Color badgeBg = isNodePaused ? Color.FromArgb(220, 38, 38) : Color.FromArgb(2, 132, 199);
                    var badgeRect = new RectangleF(node.ActionRect.Right - 64, node.ActionRect.Top - 16, 64, 17);
                    using var bb = new SolidBrush(badgeBg);
                    g.FillRectangle(bb, badgeRect);
                    DrawCenteredText(g, badgeText, smallFont, Color.White, badgeRect);
                }
            }
        }

        private static void DrawSectionHeader(Graphics g, string text, RectangleF rect, Font font)
        {
            using var bg = new SolidBrush(Color.FromArgb(241, 245, 249));
            using var pen = new Pen(Color.FromArgb(15, 23, 42), 2f);
            g.FillRectangle(bg, rect);
            g.DrawRectangle(pen, rect.X, rect.Y, rect.Width, rect.Height);
            DrawCenteredText(g, text, font, Color.FromArgb(15, 23, 42), rect);
        }

        private static void DrawCenteredText(Graphics g, string text, Font font, Color color, RectangleF rect)
        {
            using var brush = new SolidBrush(color);
            using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(text, font, brush, rect, sf);
        }
    }
}
