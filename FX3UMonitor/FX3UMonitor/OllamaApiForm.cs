using System.Diagnostics;
using System.Text;
using System.Text.Json;
using FX3UMonitor.DigitalTwin;
using FX3UMonitor.Ollama;

namespace FX3UMonitor;

/// <summary>
/// Ollama RESTful API 測試與管理視窗。
/// 支援 GET /api/tags、POST /api/generate、POST /api/chat 以及通用 GET/POST/PUT/DELETE 呼叫。
/// </summary>
public sealed class OllamaApiForm : Form
{
    private const string DefaultSystemPrompt = "你是熟悉新北市五股與工業自動化的繁體中文助手，請簡潔回答。";
    private const string DefaultUserPrompt = "一句話介紹五股";

    private readonly DigitalTwinBridgeServer _server;
    private readonly OllamaClient _client;
    private readonly List<OllamaChatMessage> _chatHistory = [];

    private CancellationTokenSource? _activeCts;

    private TextBox _txtBaseUrl = null!;
    private Button _btnApplyUrl = null!;
    private ComboBox _cmbModel = null!;
    private Button _btnGetTags = null!;
    private Button _btnOpenWeb = null!;
    private Button _btnCancel = null!;
    private Label _lblStatus = null!;

    // Generate tab
    private TextBox _txtGenSystem = null!;
    private TextBox _txtGenPrompt = null!;
    private Button _btnGenSend = null!;
    private TextBox _txtGenOutput = null!;
    private TextBox _txtGenRawJson = null!;

    // Chat tab
    private TextBox _txtChatSystem = null!;
    private TextBox _txtChatHistory = null!;
    private TextBox _txtChatUser = null!;
    private Button _btnChatSend = null!;
    private Button _btnChatClear = null!;
    private TextBox _txtChatRawJson = null!;

    // Raw RESTful tab
    private ComboBox _cmbMethod = null!;
    private TextBox _txtPath = null!;
    private TextBox _txtRawRequest = null!;
    private Button _btnRawSend = null!;
    private TextBox _txtRawResponse = null!;

    public OllamaApiForm(DigitalTwinBridgeServer server)
    {
        _server = server;
        _client = server.OllamaClient;
        InitializeUi();
        _txtBaseUrl.Text = _client.BaseUrl;
        _cmbModel.Text = OllamaClient.DefaultModel;
        LoadPresetTags();
    }

    private void InitializeUi()
    {
        Text = "Ollama RESTful API 測試工具（GET / POST / PUT / DELETE）";
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        MinimumSize = new Size(940, 700);
        Size = new Size(1060, 780);
        BackColor = Color.FromArgb(245, 247, 250);
        Font = new Font("Microsoft JhengHei UI", 9.5f);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(10),
            ColumnCount = 1,
            RowCount = 3
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var tabs = new TabControl { Dock = DockStyle.Fill };
        tabs.TabPages.Add(BuildGenerateTab());
        tabs.TabPages.Add(BuildChatTab());
        tabs.TabPages.Add(BuildRawRestTab());

        root.Controls.Add(BuildConfigGroup(), 0, 0);
        root.Controls.Add(tabs, 0, 1);
        root.Controls.Add(BuildStatusBar(), 0, 2);

        Controls.Add(root);
    }

    private GroupBox BuildConfigGroup()
    {
        var grp = new GroupBox
        {
            Text = "Ollama 伺服器連線設定（預設 http://127.0.0.1:11434）",
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(10, 8, 10, 8),
            Margin = new Padding(0, 0, 0, 8)
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 2
        };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var row1 = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Margin = new Padding(0, 0, 0, 4)
        };

        var lblUrl = new Label { Text = "Base URL：", AutoSize = true, Margin = new Padding(0, 8, 4, 0) };
        _txtBaseUrl = new TextBox
        {
            Width = 280,
            Font = new Font("Consolas", 9.5f),
            Margin = new Padding(0, 4, 8, 0)
        };
        _btnApplyUrl = CreateButton("套用網址", Color.FromArgb(51, 65, 85), 96);
        _btnApplyUrl.Click += (_, _) => ApplyBaseUrl();

        _btnOpenWeb = CreateButton("🌐 開啟 Web 測試頁", Color.FromArgb(13, 148, 136), 160);
        _btnOpenWeb.Click += (_, _) => OpenWebPage();

        _btnCancel = CreateButton("⏹ 取消請求", Color.FromArgb(220, 38, 38), 110);
        _btnCancel.Enabled = false;
        _btnCancel.Click += (_, _) => _activeCts?.Cancel();

        row1.Controls.AddRange([lblUrl, _txtBaseUrl, _btnApplyUrl, _btnOpenWeb, _btnCancel]);

        var row2 = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Margin = new Padding(0, 2, 0, 0)
        };

        var lblModel = new Label { Text = "模型名稱：", AutoSize = true, Margin = new Padding(0, 8, 4, 0) };
        _cmbModel = new ComboBox
        {
            Width = 260,
            Font = new Font("Consolas", 9.5f),
            DropDownStyle = ComboBoxStyle.DropDown,
            Margin = new Padding(0, 4, 8, 0)
        };
        _cmbModel.Items.Add(OllamaClient.DefaultModel);

        _btnGetTags = CreateButton("GET /api/tags（取得模型清單）", Color.FromArgb(37, 99, 235), 240);
        _btnGetTags.Click += async (_, _) => await FetchTagsAsync();

        row2.Controls.AddRange([lblModel, _cmbModel, _btnGetTags]);

        layout.Controls.Add(row1, 0, 0);
        layout.Controls.Add(row2, 0, 1);
        grp.Controls.Add(layout);
        return grp;
    }

    private TabPage BuildGenerateTab()
    {
        var page = new TabPage("POST /api/generate（單次生成）")
        {
            BackColor = Color.FromArgb(245, 247, 250),
            Padding = new Padding(8)
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4
        };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 112));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 48));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 52));

        var grpSystem = new GroupBox
        {
            Text = "System Prompt（選填）",
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(8, 6, 8, 8),
            Margin = new Padding(0, 0, 0, 6)
        };
        _txtGenSystem = new TextBox { Dock = DockStyle.Top, PlaceholderText = "可留空，或輸入系統角色指示..." };
        grpSystem.Controls.Add(_txtGenSystem);

        var grpPrompt = new GroupBox { Text = "Prompt（stream: false）", Dock = DockStyle.Fill, Padding = new Padding(8, 6, 8, 8) };
        var promptGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        promptGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        promptGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _txtGenPrompt = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ScrollBars = ScrollBars.Vertical,
            Text = DefaultUserPrompt
        };
        _btnGenSend = CreateButton("▶ POST /api/generate", Color.FromArgb(37, 99, 235), 196);
        _btnGenSend.Dock = DockStyle.Fill;
        _btnGenSend.Margin = new Padding(8, 2, 0, 2);
        _btnGenSend.Click += async (_, _) => await SendGenerateAsync();
        promptGrid.Controls.Add(_txtGenPrompt, 0, 0);
        promptGrid.Controls.Add(_btnGenSend, 1, 0);
        grpPrompt.Controls.Add(promptGrid);

        var grpOut = new GroupBox { Text = "模型回應內容", Dock = DockStyle.Fill, Padding = new Padding(6, 4, 6, 6) };
        _txtGenOutput = CreateOutputTextBox(dark: false);
        grpOut.Controls.Add(_txtGenOutput);

        var grpRaw = new GroupBox { Text = "原始 JSON 回應", Dock = DockStyle.Fill, Padding = new Padding(6, 4, 6, 6) };
        _txtGenRawJson = CreateOutputTextBox(dark: true);
        grpRaw.Controls.Add(_txtGenRawJson);

        layout.Controls.Add(grpSystem, 0, 0);
        layout.Controls.Add(grpPrompt, 0, 1);
        layout.Controls.Add(grpOut, 0, 2);
        layout.Controls.Add(grpRaw, 0, 3);
        page.Controls.Add(layout);
        return page;
    }

    private TabPage BuildChatTab()
    {
        var page = new TabPage("POST /api/chat（對話 messages）")
        {
            BackColor = Color.FromArgb(245, 247, 250),
            Padding = new Padding(8)
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4
        };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 46));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 108));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 54));

        var grpSys = new GroupBox
        {
            Text = "system 訊息（messages[0]）",
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(8, 6, 8, 8),
            Margin = new Padding(0, 0, 0, 6)
        };
        _txtChatSystem = new TextBox { Dock = DockStyle.Top, Text = DefaultSystemPrompt };
        grpSys.Controls.Add(_txtChatSystem);

        var grpHist = new GroupBox { Text = "對話紀錄（user / assistant）", Dock = DockStyle.Fill, Padding = new Padding(6, 4, 6, 6) };
        _txtChatHistory = CreateOutputTextBox(dark: false);
        grpHist.Controls.Add(_txtChatHistory);

        var grpUser = new GroupBox { Text = "user 訊息（stream: false）", Dock = DockStyle.Fill, Padding = new Padding(8, 6, 8, 8) };
        var userGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1 };
        userGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        userGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        userGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _txtChatUser = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ScrollBars = ScrollBars.Vertical,
            Text = DefaultUserPrompt
        };
        _btnChatSend = CreateButton("▶ POST /api/chat", Color.FromArgb(124, 58, 237), 168);
        _btnChatSend.Dock = DockStyle.Fill;
        _btnChatSend.Margin = new Padding(8, 2, 0, 2);
        _btnChatSend.Click += async (_, _) => await SendChatAsync();

        _btnChatClear = CreateButton("清除對話", Color.FromArgb(71, 85, 105), 100);
        _btnChatClear.Dock = DockStyle.Fill;
        _btnChatClear.Margin = new Padding(6, 2, 0, 2);
        _btnChatClear.Click += (_, _) => ClearChatHistory();

        userGrid.Controls.Add(_txtChatUser, 0, 0);
        userGrid.Controls.Add(_btnChatSend, 1, 0);
        userGrid.Controls.Add(_btnChatClear, 2, 0);
        grpUser.Controls.Add(userGrid);

        var grpRaw = new GroupBox { Text = "原始 JSON 回應", Dock = DockStyle.Fill, Padding = new Padding(6, 4, 6, 6) };
        _txtChatRawJson = CreateOutputTextBox(dark: true);
        grpRaw.Controls.Add(_txtChatRawJson);

        layout.Controls.Add(grpSys, 0, 0);
        layout.Controls.Add(grpHist, 0, 1);
        layout.Controls.Add(grpUser, 0, 2);
        layout.Controls.Add(grpRaw, 0, 3);
        page.Controls.Add(layout);
        return page;
    }

    private TabPage BuildRawRestTab()
    {
        var page = new TabPage("通用 RESTful API 測試器")
        {
            BackColor = Color.FromArgb(245, 247, 250),
            Padding = new Padding(8)
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4
        };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 42));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 58));

        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Margin = new Padding(0, 0, 0, 4)
        };
        _cmbMethod = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 100,
            Font = new Font("Consolas", 9.5f, FontStyle.Bold),
            Margin = new Padding(0, 4, 6, 0)
        };
        _cmbMethod.Items.AddRange(["GET", "POST", "PUT", "DELETE"]);
        _cmbMethod.SelectedIndex = 0;

        _txtPath = new TextBox
        {
            Width = 360,
            Font = new Font("Consolas", 9.5f),
            Text = "/api/tags",
            Margin = new Padding(0, 4, 8, 0)
        };

        _btnRawSend = CreateButton("▶ 發送請求", Color.FromArgb(22, 163, 74), 118);
        _btnRawSend.Click += async (_, _) => await SendRawRestAsync();

        bar.Controls.AddRange([_cmbMethod, _txtPath, _btnRawSend]);

        var presets = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Margin = new Padding(0, 0, 0, 6)
        };
        var lblPreset = new Label { Text = "快速範本：", AutoSize = true, Margin = new Padding(0, 8, 4, 0) };
        var btnPresetTags = CreateButton("GET /api/tags", Color.FromArgb(51, 65, 85), 124);
        btnPresetTags.Click += (_, _) => LoadPresetTags();

        var btnPresetGen = CreateButton("POST /api/generate", Color.FromArgb(51, 65, 85), 156);
        btnPresetGen.Click += (_, _) => LoadPresetGenerate();

        var btnPresetChat = CreateButton("POST /api/chat", Color.FromArgb(51, 65, 85), 132);
        btnPresetChat.Click += (_, _) => LoadPresetChat();

        presets.Controls.AddRange([lblPreset, btnPresetTags, btnPresetGen, btnPresetChat]);

        var grpReq = new GroupBox { Text = "Request Body（JSON；GET / DELETE 可留空）", Dock = DockStyle.Fill, Padding = new Padding(6, 4, 6, 6) };
        _txtRawRequest = CreateOutputTextBox(dark: false, readOnly: false);
        grpReq.Controls.Add(_txtRawRequest);

        var grpResp = new GroupBox { Text = "Response Body（格式化 JSON）", Dock = DockStyle.Fill, Padding = new Padding(6, 4, 6, 6) };
        _txtRawResponse = CreateOutputTextBox(dark: true);
        grpResp.Controls.Add(_txtRawResponse);

        layout.Controls.Add(bar, 0, 0);
        layout.Controls.Add(presets, 0, 1);
        layout.Controls.Add(grpReq, 0, 2);
        layout.Controls.Add(grpResp, 0, 3);
        page.Controls.Add(layout);
        return page;
    }

    private Panel BuildStatusBar()
    {
        var panel = new Panel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(4, 6, 4, 4)
        };
        _lblStatus = new Label
        {
            AutoSize = true,
            Text = "就緒：點擊「GET /api/tags」確認 Ollama 連線狀態與可用模型。",
            ForeColor = Color.FromArgb(51, 65, 85),
            TextAlign = ContentAlignment.MiddleLeft
        };
        panel.Controls.Add(_lblStatus);
        return panel;
    }

    private void ApplyBaseUrl()
    {
        try
        {
            _client.SetBaseUrl(_txtBaseUrl.Text);
            _txtBaseUrl.Text = _client.BaseUrl;
            SetStatus($"已更新 Ollama 位址：{_client.BaseUrl}", isError: false);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "網址設定錯誤", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private bool TrySyncBaseUrl()
    {
        try
        {
            if (!string.Equals(_client.BaseUrl, _txtBaseUrl.Text.Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
            {
                _client.SetBaseUrl(_txtBaseUrl.Text);
                _txtBaseUrl.Text = _client.BaseUrl;
            }
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "網址設定錯誤", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
    }

    private string GetSelectedModel()
    {
        string model = _cmbModel.Text.Trim();
        return string.IsNullOrEmpty(model) ? OllamaClient.DefaultModel : model;
    }

    private async Task FetchTagsAsync()
    {
        if (!TrySyncBaseUrl()) return;

        await RunRequestAsync("GET /api/tags", async ct =>
        {
            var sw = Stopwatch.StartNew();
            OllamaApiResult result = await _client.GetTagsRawAsync(ct);
            sw.Stop();
            if (IsDisposed) return;

            string pretty = OllamaClient.PrettyPrintJson(result.RawBody);
            _txtRawResponse.Text = pretty;
            _txtGenRawJson.Text = pretty;

            if (!result.IsSuccess)
            {
                SetStatus($"GET /api/tags 失敗（HTTP {result.StatusCode}，{sw.ElapsedMilliseconds} ms）：{result.ErrorMessage}", isError: true);
                return;
            }

            OllamaTagsResponse? tags = JsonSerializer.Deserialize<OllamaTagsResponse>(result.RawBody, OllamaClient.JsonOptions);
            List<string> names = tags?.Models.Select(m => m.Name).Where(n => !string.IsNullOrWhiteSpace(n)).ToList() ?? [];

            string current = GetSelectedModel();
            _cmbModel.Items.Clear();
            if (names.Count > 0)
            {
                foreach (string name in names)
                {
                    _cmbModel.Items.Add(name);
                }
                _cmbModel.Text = names.Contains(current) ? current : names[0];
                SetStatus($"GET /api/tags 成功（HTTP {result.StatusCode}，{sw.ElapsedMilliseconds} ms），共 {names.Count} 個模型。", isError: false);
            }
            else
            {
                _cmbModel.Items.Add(OllamaClient.DefaultModel);
                _cmbModel.Text = current;
                SetStatus($"GET /api/tags 成功（HTTP {result.StatusCode}，{sw.ElapsedMilliseconds} ms），目前無已下載模型。", isError: false);
            }
        });
    }

    private async Task SendGenerateAsync()
    {
        if (!TrySyncBaseUrl()) return;

        string prompt = _txtGenPrompt.Text.Trim();
        if (string.IsNullOrEmpty(prompt))
        {
            MessageBox.Show(this, "請輸入 Prompt。", "欄位檢查", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        string? system = string.IsNullOrWhiteSpace(_txtGenSystem.Text) ? null : _txtGenSystem.Text.Trim();
        var req = new OllamaGenerateRequest(
            Model: GetSelectedModel(),
            Prompt: prompt,
            Stream: false,
            System: system);

        await RunRequestAsync($"POST /api/generate ({req.Model})", async ct =>
        {
            var sw = Stopwatch.StartNew();
            OllamaApiResult result = await _client.GenerateRawAsync(req, ct);
            sw.Stop();
            if (IsDisposed) return;

            _txtGenRawJson.Text = OllamaClient.PrettyPrintJson(result.RawBody);
            if (!result.IsSuccess)
            {
                _txtGenOutput.Text = $"錯誤（HTTP {result.StatusCode}）：{result.ErrorMessage}";
                SetStatus($"POST /api/generate 失敗（HTTP {result.StatusCode}，{sw.ElapsedMilliseconds} ms）：{result.ErrorMessage}", isError: true);
                return;
            }

            OllamaGenerateResponse? parsed = JsonSerializer.Deserialize<OllamaGenerateResponse>(result.RawBody, OllamaClient.JsonOptions);
            _txtGenOutput.Text = parsed?.Response ?? string.Empty;
            string tokenInfo = parsed?.EvalCount is int evalCount ? $"，輸出 {evalCount} tokens" : string.Empty;
            SetStatus($"POST /api/generate 完成（HTTP {result.StatusCode}，{sw.ElapsedMilliseconds} ms{tokenInfo}）。", isError: false);
        });
    }

    private async Task SendChatAsync()
    {
        if (!TrySyncBaseUrl()) return;

        string userText = _txtChatUser.Text.Trim();
        if (string.IsNullOrEmpty(userText))
        {
            MessageBox.Show(this, "請輸入 user 訊息內容。", "欄位檢查", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var messages = new List<OllamaChatMessage>();
        string systemText = _txtChatSystem.Text.Trim();
        if (!string.IsNullOrEmpty(systemText))
        {
            messages.Add(new OllamaChatMessage("system", systemText));
        }
        messages.AddRange(_chatHistory);
        messages.Add(new OllamaChatMessage("user", userText));

        var req = new OllamaChatRequest(
            Model: GetSelectedModel(),
            Messages: messages,
            Stream: false);

        await RunRequestAsync($"POST /api/chat ({req.Model})", async ct =>
        {
            var sw = Stopwatch.StartNew();
            OllamaApiResult result = await _client.ChatRawAsync(req, ct);
            sw.Stop();
            if (IsDisposed) return;

            _txtChatRawJson.Text = OllamaClient.PrettyPrintJson(result.RawBody);
            if (!result.IsSuccess)
            {
                SetStatus($"POST /api/chat 失敗（HTTP {result.StatusCode}，{sw.ElapsedMilliseconds} ms）：{result.ErrorMessage}", isError: true);
                return;
            }

            OllamaChatResponse? parsed = JsonSerializer.Deserialize<OllamaChatResponse>(result.RawBody, OllamaClient.JsonOptions);
            string assistantReply = parsed?.Message?.Content ?? string.Empty;
            _chatHistory.Add(new OllamaChatMessage("user", userText));
            _chatHistory.Add(new OllamaChatMessage("assistant", assistantReply));
            RenderChatHistory();
            _txtChatUser.Clear();

            string tokenInfo = parsed?.EvalCount is int evalCount ? $"，輸出 {evalCount} tokens" : string.Empty;
            SetStatus($"POST /api/chat 完成（HTTP {result.StatusCode}，{sw.ElapsedMilliseconds} ms{tokenInfo}）。", isError: false);
        });
    }

    private async Task SendRawRestAsync()
    {
        if (!TrySyncBaseUrl()) return;

        string methodText = _cmbMethod.SelectedItem?.ToString() ?? "GET";
        string path = _txtPath.Text.Trim();
        string? body = methodText is "GET" or "DELETE"
            ? null
            : (string.IsNullOrWhiteSpace(_txtRawRequest.Text) ? null : _txtRawRequest.Text);

        var method = new HttpMethod(methodText);
        await RunRequestAsync($"{methodText} {path}", async ct =>
        {
            var sw = Stopwatch.StartNew();
            OllamaApiResult result = await _client.SendAsync(method, path, body, ct);
            sw.Stop();
            if (IsDisposed) return;

            _txtRawResponse.Text = OllamaClient.PrettyPrintJson(result.RawBody);
            SetStatus(
                $"{methodText} {path} → HTTP {result.StatusCode}（{sw.ElapsedMilliseconds} ms）" +
                (result.IsSuccess ? string.Empty : $"：{result.ErrorMessage}"),
                isError: !result.IsSuccess);
        });
    }

    private async Task RunRequestAsync(string label, Func<CancellationToken, Task> action)
    {
        if (_activeCts is not null)
        {
            SetStatus("已有請求進行中，請等待完成或先點擊「取消請求」。", isError: true);
            return;
        }

        _activeCts = new CancellationTokenSource();
        SetBusy(true);
        SetStatus($"正在執行 {label}...", isError: false);

        try
        {
            await action(_activeCts.Token);
        }
        catch (OperationCanceledException)
        {
            if (!IsDisposed)
            {
                SetStatus($"已取消請求：{label}", isError: false);
            }
        }
        catch (Exception ex)
        {
            if (!IsDisposed)
            {
                SetStatus($"{label} 發生例外：{ex.Message}", isError: true);
            }
        }
        finally
        {
            _activeCts.Dispose();
            _activeCts = null;
            if (!IsDisposed)
            {
                SetBusy(false);
            }
        }
    }

    private void ClearChatHistory()
    {
        _chatHistory.Clear();
        _txtChatHistory.Clear();
        SetStatus("已清除對話紀錄。", isError: false);
    }

    private void RenderChatHistory()
    {
        var sb = new StringBuilder();
        foreach (OllamaChatMessage msg in _chatHistory)
        {
            string roleLabel = msg.Role.Equals("assistant", StringComparison.OrdinalIgnoreCase) ? "Assistant" : "User";
            sb.AppendLine($"[{roleLabel}]");
            sb.AppendLine(msg.Content);
            sb.AppendLine();
        }
        _txtChatHistory.Text = sb.ToString();
        _txtChatHistory.SelectionStart = _txtChatHistory.Text.Length;
        _txtChatHistory.ScrollToCaret();
    }

    private void LoadPresetTags()
    {
        _cmbMethod.SelectedItem = "GET";
        _txtPath.Text = "/api/tags";
        _txtRawRequest.Text = string.Empty;
    }

    private void LoadPresetGenerate()
    {
        _cmbMethod.SelectedItem = "POST";
        _txtPath.Text = "/api/generate";
        _txtRawRequest.Text = OllamaClient.PrettyPrintJson(
            JsonSerializer.Serialize(new
            {
                model = GetSelectedModel(),
                prompt = DefaultUserPrompt,
                stream = false
            }));
    }

    private void LoadPresetChat()
    {
        _cmbMethod.SelectedItem = "POST";
        _txtPath.Text = "/api/chat";
        _txtRawRequest.Text = OllamaClient.PrettyPrintJson(
            JsonSerializer.Serialize(new
            {
                model = GetSelectedModel(),
                messages = new[]
                {
                    new { role = "system", content = DefaultSystemPrompt },
                    new { role = "user", content = DefaultUserPrompt }
                },
                stream = false
            }));
    }

    private void OpenWebPage()
    {
        string url = $"{_server.BaseUrl}ollama.html";
        try
        {
            if (!_server.IsRunning)
            {
                _server.Start();
            }
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"無法開啟 Web 測試頁（{url}）：\r\n{ex.Message}", "開啟失敗", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void SetBusy(bool busy)
    {
        _btnGetTags.Enabled = !busy;
        _btnGenSend.Enabled = !busy;
        _btnChatSend.Enabled = !busy;
        _btnRawSend.Enabled = !busy;
        _btnApplyUrl.Enabled = !busy;
        _btnCancel.Enabled = busy;
    }

    private void SetStatus(string message, bool isError)
    {
        _lblStatus.Text = message;
        _lblStatus.ForeColor = isError ? Color.Crimson : Color.FromArgb(15, 118, 110);
    }

    private static TextBox CreateOutputTextBox(bool dark, bool readOnly = true)
    {
        return new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = readOnly,
            ScrollBars = ScrollBars.Both,
            WordWrap = !dark,
            Font = new Font("Consolas", 9.5f),
            BackColor = dark ? Color.FromArgb(15, 23, 42) : Color.White,
            ForeColor = dark ? Color.FromArgb(226, 232, 240) : Color.FromArgb(15, 23, 42)
        };
    }

    private static Button CreateButton(string text, Color backColor, int width)
    {
        var btn = new Button
        {
            Text = text,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(width, 32),
            Padding = new Padding(10, 4, 10, 4),
            BackColor = backColor,
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat,
            Font = new Font("Microsoft JhengHei UI", 9f, FontStyle.Bold),
            Margin = new Padding(0, 2, 8, 2)
        };
        btn.FlatAppearance.BorderSize = 0;
        return btn;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _activeCts?.Cancel();
        base.OnFormClosing(e);
    }
}
