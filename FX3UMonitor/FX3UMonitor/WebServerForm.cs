using System.Diagnostics;
using FX3UMonitor.DigitalTwin;

namespace FX3UMonitor;

/// <summary>
/// 內建 Web Server（HTTP / HTTPS / 區域網路連線）管理與監控視窗。
/// 支援啟停、埠號調整、HTTPS 自簽憑證管理、區網連線網址清單與一鍵複製／開啟。
/// </summary>
public sealed class WebServerForm : Form
{
    private readonly DigitalTwinBridgeServer _server;

    private Label _lblStatus = null!;
    private Label _lblClients = null!;
    private Label _lblCert = null!;
    private NumericUpDown _numHttpPort = null!;
    private NumericUpDown _numHttpsPort = null!;
    private CheckBox _chkEnableHttps = null!;
    private CheckBox _chkAllowRemote = null!;
    private Button _btnStartApply = null!;
    private Button _btnStop = null!;
    private Button _btnRegenCert = null!;
    private ListView _lvUrls = null!;
    private Button _btnCopyUrl = null!;
    private Button _btnOpenUrl = null!;
    private Button _btnRefreshIps = null!;

    public WebServerForm(DigitalTwinBridgeServer server)
    {
        _server = server;
        InitializeUi();
        _server.StatusChanged += OnServerStatusChanged;
        SyncInputsFromServer();
        RefreshStatusView();
    }

    private void InitializeUi()
    {
        Text = "內建 Web Server 管理（支援區域網路 HTTPS 連線）";
        StartPosition = FormStartPosition.CenterParent;
        MinimumSize = new Size(760, 560);
        Size = new Size(800, 600);
        BackColor = Color.FromArgb(245, 247, 250);
        Font = new Font("Microsoft JhengHei UI", 9.5f);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(12),
            ColumnCount = 1,
            RowCount = 4
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 90));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 118));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 84));

        root.Controls.Add(BuildStatusGroup(), 0, 0);
        root.Controls.Add(BuildConfigGroup(), 0, 1);
        root.Controls.Add(BuildUrlsGroup(), 0, 2);
        root.Controls.Add(BuildHintGroup(), 0, 3);

        Controls.Add(root);
    }

    private GroupBox BuildStatusGroup()
    {
        var grp = new GroupBox
        {
            Text = "Web Server 即時狀態",
            Dock = DockStyle.Fill,
            Padding = new Padding(10, 6, 10, 6)
        };

        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 2
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));

        _lblStatus = new Label
        {
            Text = "● 狀態讀取中...",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            Font = new Font("Microsoft JhengHei UI", 10.5f, FontStyle.Bold)
        };

        _lblClients = new Label
        {
            Text = "已連線 WebSocket 用戶端：0",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleRight,
            ForeColor = Color.FromArgb(51, 65, 85),
            Font = new Font("Microsoft JhengHei UI", 9.5f, FontStyle.Bold)
        };

        _lblCert = new Label
        {
            Text = "HTTPS 憑證：—",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = Color.FromArgb(71, 85, 105),
            Font = new Font("Consolas", 9f)
        };

        grid.Controls.Add(_lblStatus, 0, 0);
        grid.Controls.Add(_lblClients, 1, 0);
        grid.Controls.Add(_lblCert, 0, 1);
        grid.SetColumnSpan(_lblCert, 2);

        grp.Controls.Add(grid);
        return grp;
    }

    private GroupBox BuildConfigGroup()
    {
        var grp = new GroupBox
        {
            Text = "網路與 HTTPS (TLS) 設定",
            Dock = DockStyle.Fill,
            Padding = new Padding(10, 6, 10, 6)
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var row1 = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false
        };

        _chkAllowRemote = new CheckBox
        {
            Text = "允許區域網路連線 (0.0.0.0)",
            AutoSize = true,
            Font = new Font("Microsoft JhengHei UI", 9.5f, FontStyle.Bold),
            Margin = new Padding(0, 6, 16, 0)
        };

        _chkEnableHttps = new CheckBox
        {
            Text = "啟用 HTTPS (TLS)",
            AutoSize = true,
            Font = new Font("Microsoft JhengHei UI", 9.5f, FontStyle.Bold),
            ForeColor = Color.FromArgb(15, 118, 110),
            Margin = new Padding(0, 6, 16, 0)
        };
        _chkEnableHttps.CheckedChanged += (_, _) => _numHttpsPort.Enabled = _chkEnableHttps.Checked;

        var lblHttp = new Label { Text = "HTTP Port：", AutoSize = true, Margin = new Padding(0, 7, 4, 0) };
        _numHttpPort = new NumericUpDown
        {
            Minimum = 1024,
            Maximum = 65535,
            Value = DigitalTwinBridgeServer.DefaultPort,
            Width = 72,
            Margin = new Padding(0, 4, 14, 0)
        };

        var lblHttps = new Label { Text = "HTTPS Port：", AutoSize = true, Margin = new Padding(0, 7, 4, 0) };
        _numHttpsPort = new NumericUpDown
        {
            Minimum = 1024,
            Maximum = 65535,
            Value = DigitalTwinBridgeServer.DefaultHttpsPort,
            Width = 72,
            Margin = new Padding(0, 4, 0, 0)
        };

        row1.Controls.AddRange([_chkAllowRemote, _chkEnableHttps, lblHttp, _numHttpPort, lblHttps, _numHttpsPort]);

        var row2 = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false
        };

        _btnStartApply = CreateButton("▶ 啟動 / 套用重啟", Color.FromArgb(37, 99, 235), 145);
        _btnStartApply.Click += OnStartOrApplyClick;

        _btnStop = CreateButton("⏹ 停止伺服器", Color.FromArgb(220, 38, 38), 118);
        _btnStop.Click += (_, _) => _server.Stop();

        _btnRegenCert = CreateButton("🔑 重新產生自簽憑證", Color.FromArgb(15, 118, 110), 156);
        _btnRegenCert.Click += OnRegenerateCertificateClick;

        _btnRefreshIps = CreateButton("🔄 重新偵測區網 IP", Color.FromArgb(71, 85, 105), 140);
        _btnRefreshIps.Click += (_, _) => RefreshStatusView();

        row2.Controls.AddRange([_btnStartApply, _btnStop, _btnRegenCert, _btnRefreshIps]);

        layout.Controls.Add(row1, 0, 0);
        layout.Controls.Add(row2, 0, 1);
        grp.Controls.Add(layout);
        return grp;
    }

    private GroupBox BuildUrlsGroup()
    {
        var grp = new GroupBox
        {
            Text = "本機與區域網路連線網址（雙擊或點選下方按鈕開啟／複製）",
            Dock = DockStyle.Fill,
            Padding = new Padding(10, 6, 10, 6)
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));

        _lvUrls = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            GridLines = true,
            MultiSelect = false,
            Font = new Font("Consolas", 9.5f)
        };
        _lvUrls.Columns.Add("功能頁面", 150);
        _lvUrls.Columns.Add("範圍 / 協定", 130);
        _lvUrls.Columns.Add("連線網址", 430);
        _lvUrls.DoubleClick += (_, _) => OpenSelectedUrl();

        var btnBar = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false
        };

        _btnOpenUrl = CreateButton("🌐 以瀏覽器開啟所選網址", Color.FromArgb(22, 163, 74), 175);
        _btnOpenUrl.Click += (_, _) => OpenSelectedUrl();

        _btnCopyUrl = CreateButton("📋 複製所選網址", Color.FromArgb(51, 65, 85), 135);
        _btnCopyUrl.Click += (_, _) => CopySelectedUrl();

        btnBar.Controls.AddRange([_btnOpenUrl, _btnCopyUrl]);

        layout.Controls.Add(_lvUrls, 0, 0);
        layout.Controls.Add(btnBar, 0, 1);
        grp.Controls.Add(layout);
        return grp;
    }

    private static GroupBox BuildHintGroup()
    {
        var grp = new GroupBox
        {
            Text = "區域網路 HTTPS 連線說明",
            Dock = DockStyle.Fill,
            Padding = new Padding(10, 4, 10, 4)
        };

        var lbl = new Label
        {
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(71, 85, 105),
            Text =
                "1. 手機、平板或區網其他電腦使用「AI 視覺辨識」開啟攝影機時，瀏覽器強制要求 HTTPS 連線，請開啟上方 https://<區網IP>:<HTTPS埠>/vision.html。\r\n" +
                "2. 首次連線自簽憑證 HTTPS 頁面時，瀏覽器會顯示安全警告，請點選「進階 → 繼續前往」即可建立加密連線（WSS 虛實同動同步生效）。\r\n" +
                "3. 若區網裝置無法連線，請確認 Windows 防火牆已允許 FX3UMonitor 或開放對應的 TCP 埠號。"
        };
        grp.Controls.Add(lbl);
        return grp;
    }

    private void SyncInputsFromServer()
    {
        _chkAllowRemote.Checked = _server.AllowRemoteConnections;
        _chkEnableHttps.Checked = _server.EnableHttps;
        _numHttpPort.Value = Math.Clamp(_server.Port, (int)_numHttpPort.Minimum, (int)_numHttpPort.Maximum);
        _numHttpsPort.Value = Math.Clamp(_server.HttpsPort, (int)_numHttpsPort.Minimum, (int)_numHttpsPort.Maximum);
        _numHttpsPort.Enabled = _chkEnableHttps.Checked;
    }

    private void OnStartOrApplyClick(object? sender, EventArgs e)
    {
        int httpPort = (int)_numHttpPort.Value;
        int httpsPort = (int)_numHttpsPort.Value;
        bool enableHttps = _chkEnableHttps.Checked;
        bool allowRemote = _chkAllowRemote.Checked;

        if (enableHttps && httpPort == httpsPort)
        {
            MessageBox.Show(this, "HTTP Port 與 HTTPS Port 不可相同，請指定不同的埠號。", "設定錯誤", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        try
        {
            _server.Configure(httpPort, httpsPort, enableHttps, allowRemote);
            if (!_server.IsRunning)
            {
                _server.Start();
            }
            RefreshStatusView();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"啟動或套用 Web Server 設定失敗：\r\n{ex.Message}", "Web Server 錯誤", MessageBoxButtons.OK, MessageBoxIcon.Error);
            RefreshStatusView();
        }
    }

    private void OnRegenerateCertificateClick(object? sender, EventArgs e)
    {
        try
        {
            _server.RegenerateCertificate();
            RefreshStatusView();
            MessageBox.Show(this, "已重新產生包含目前所有本機區網 IP 的 HTTPS 自簽憑證。", "憑證已更新", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"重新產生憑證失敗：\r\n{ex.Message}", "憑證錯誤", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void OpenSelectedUrl()
    {
        if (_lvUrls.SelectedItems.Count == 0)
        {
            MessageBox.Show(this, "請先於清單中選擇一個網址。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        string url = _lvUrls.SelectedItems[0].SubItems[2].Text;
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"無法開啟瀏覽器：\r\n{ex.Message}", "開啟失敗", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void CopySelectedUrl()
    {
        if (_lvUrls.SelectedItems.Count == 0)
        {
            MessageBox.Show(this, "請先於清單中選擇一個網址。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        string url = _lvUrls.SelectedItems[0].SubItems[2].Text;
        Clipboard.SetText(url);
        _lblCert.Text = $"已複製網址：{url}";
    }

    private void OnServerStatusChanged()
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            BeginInvoke(RefreshStatusView);
        }
        else
        {
            RefreshStatusView();
        }
    }

    private void RefreshStatusView()
    {
        if (IsDisposed) return;

        bool running = _server.IsRunning;
        string protoLabel = _server.EnableHttps ? "HTTP + HTTPS" : "僅 HTTP";
        string scopeLabel = _server.AllowRemoteConnections ? "區域網路 (0.0.0.0)" : "僅本機 (localhost)";

        _lblStatus.Text = running
            ? $"● 執行中 — {protoLabel} / {scopeLabel}"
            : "● 已停止";
        _lblStatus.ForeColor = running ? Color.FromArgb(22, 163, 74) : Color.Crimson;

        _lblClients.Text = $"已連線 WebSocket 用戶端：{_server.ConnectedClientCount}";

        _lblCert.Text = _server.EnableHttps
            ? (_server.CertificateThumbprint is not null
                ? $"HTTPS 憑證指紋 (SHA1)：{_server.CertificateThumbprint}"
                : $"HTTPS 憑證路徑：{_server.CertificateFilePath}")
            : "HTTPS：未啟用（僅 HTTP）";

        _btnStop.Enabled = running;
        _btnStartApply.Text = running ? "🔄 套用並重啟" : "▶ 啟動伺服器";

        PopulateUrlList();
    }

    private void PopulateUrlList()
    {
        _lvUrls.BeginUpdate();
        _lvUrls.Items.Clear();

        void AddUrls(string featureName, string? relativePath)
        {
            foreach (string url in _server.GetAccessibleUrls(relativePath))
            {
                bool isHttps = url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
                bool isLocal = url.Contains("://localhost:", StringComparison.OrdinalIgnoreCase);
                string scope = (isLocal ? "本機" : "區網 LAN") + " / " + (isHttps ? "HTTPS" : "HTTP");

                var item = new ListViewItem(featureName);
                item.SubItems.Add(scope);
                item.SubItems.Add(url);
                if (isHttps && !isLocal)
                {
                    item.ForeColor = Color.FromArgb(15, 118, 110);
                }
                _lvUrls.Items.Add(item);
            }
        }

        AddUrls("📷 AI 視覺辨識", "vision.html");
        AddUrls("🤖 Ollama REST API", "ollama.html");
        AddUrls("🌐 3D 數位孿生", null);

        if (_lvUrls.Items.Count > 0)
        {
            _lvUrls.Items[0].Selected = true;
        }
        _lvUrls.EndUpdate();
    }

    private static Button CreateButton(string text, Color backColor, int width)
    {
        var btn = new Button
        {
            Text = text,
            Width = width,
            Height = 30,
            BackColor = backColor,
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat,
            Font = new Font("Microsoft JhengHei UI", 9f, FontStyle.Bold),
            Margin = new Padding(0, 4, 8, 0)
        };
        btn.FlatAppearance.BorderSize = 0;
        return btn;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _server.StatusChanged -= OnServerStatusChanged;
        }
        base.Dispose(disposing);
    }
}
