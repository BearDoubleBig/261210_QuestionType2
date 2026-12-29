(() => {
  "use strict";

  const statusPill = document.getElementById("status-pill");
  const upstreamInfo = document.getElementById("ollama-upstream-info");
  const modelInput = document.getElementById("model-select");
  const modelDatalist = document.getElementById("model-datalist");
  const modelsList = document.getElementById("models-list");
  const tagsSummary = document.getElementById("tags-summary");
  const btnGetTags = document.getElementById("btn-get-tags");

  const genSystem = document.getElementById("gen-system");
  const genPrompt = document.getElementById("gen-prompt");
  const btnGenerate = document.getElementById("btn-generate");
  const genMeta = document.getElementById("gen-meta");
  const genOutput = document.getElementById("gen-output");

  const chatSystem = document.getElementById("chat-system");
  const chatHistoryEl = document.getElementById("chat-history");
  const chatUser = document.getElementById("chat-user");
  const btnChat = document.getElementById("btn-chat");
  const btnChatClear = document.getElementById("btn-chat-clear");
  const chatMeta = document.getElementById("chat-meta");

  const lastReqInfo = document.getElementById("last-req-info");
  const rawJsonEl = document.getElementById("raw-json");

  const chatHistory = [];
  let isBusy = false;

  function setStatus(text, kind) {
    statusPill.textContent = text;
    statusPill.className = "state-pill " + kind;
  }

  function setBusy(busy) {
    isBusy = busy;
    btnGetTags.disabled = busy;
    btnGenerate.disabled = busy;
    btnChat.disabled = busy;
  }

  function getModel() {
    const value = modelInput.value.trim();
    return value || "gemma4:e4b";
  }

  function renderRawResponse(method, path, status, elapsedMs, data, rawText) {
    lastReqInfo.textContent = `${method} ${path} → HTTP ${status}（${elapsedMs} ms）`;
    if (data !== null) {
      rawJsonEl.textContent = JSON.stringify(data, null, 2);
    } else {
      rawJsonEl.textContent = rawText || "";
    }
  }

  async function callApi(method, path, payload) {
    const started = performance.now();
    const init = {
      method,
      headers: { Accept: "application/json" }
    };
    if (payload !== undefined) {
      init.headers["Content-Type"] = "application/json";
      init.body = JSON.stringify(payload);
    }

    const resp = await fetch(path, init);
    const rawText = await resp.text();
    let data = null;
    try {
      data = rawText ? JSON.parse(rawText) : null;
    } catch {
      data = null;
    }
    const elapsedMs = Math.round(performance.now() - started);
    renderRawResponse(method, path, resp.status, elapsedMs, data, rawText);
    return { ok: resp.ok, status: resp.status, elapsedMs, data, rawText };
  }

  function renderModels(models) {
    modelsList.replaceChildren();
    modelDatalist.replaceChildren();

    models.forEach((m) => {
      const name = m && m.name ? String(m.name) : "";
      if (!name) return;

      const opt = document.createElement("option");
      opt.value = name;
      modelDatalist.appendChild(opt);

      const chip = document.createElement("button");
      chip.type = "button";
      chip.className = "model-chip";
      const sizeGb = m.size ? ` (${(m.size / (1024 ** 3)).toFixed(1)} GB)` : "";
      chip.textContent = `${name}${sizeGb}`;
      chip.addEventListener("click", () => {
        modelInput.value = name;
      });
      modelsList.appendChild(chip);
    });
  }

  function renderChatHistory() {
    chatHistoryEl.replaceChildren();
    chatHistory.forEach((msg) => {
      const bubble = document.createElement("div");
      bubble.className = `chat-msg ${msg.role === "assistant" ? "chat-msg-assistant" : "chat-msg-user"}`;

      const role = document.createElement("div");
      role.className = "chat-role";
      role.textContent = msg.role;

      const content = document.createElement("div");
      content.textContent = msg.content;

      bubble.appendChild(role);
      bubble.appendChild(content);
      chatHistoryEl.appendChild(bubble);
    });
    chatHistoryEl.scrollTop = chatHistoryEl.scrollHeight;
  }

  async function loadConfig() {
    try {
      const resp = await fetch("/api/ollama/config");
      if (!resp.ok) return;
      const cfg = await resp.json();
      if (cfg.baseUrl) {
        upstreamInfo.textContent = `代理目標：${cfg.baseUrl}（預設模型：${cfg.defaultModel || "gemma4:e4b"}）`;
      }
      if (cfg.defaultModel && !modelInput.value.trim()) {
        modelInput.value = cfg.defaultModel;
      }
    } catch {
      // 忽略初始設定查詢失敗
    }
  }

  btnGetTags.addEventListener("click", async () => {
    if (isBusy) return;
    setBusy(true);
    setStatus("查詢中...", "pill-busy");
    try {
      const res = await callApi("GET", "/api/ollama/tags");
      if (!res.ok) {
        const msg = (res.data && res.data.error) || `HTTP ${res.status}`;
        tagsSummary.textContent = `查詢失敗：${msg}`;
        setStatus(`錯誤 HTTP ${res.status}`, "pill-err");
        return;
      }

      const models = (res.data && Array.isArray(res.data.models)) ? res.data.models : [];
      renderModels(models);
      tagsSummary.textContent = `共 ${models.length} 個模型（${res.elapsedMs} ms）`;
      setStatus(`成功（${models.length} 個模型）`, "pill-ok");
    } catch (err) {
      tagsSummary.textContent = `連線錯誤：${err.message}`;
      setStatus("連線失敗", "pill-err");
    } finally {
      setBusy(false);
    }
  });

  btnGenerate.addEventListener("click", async () => {
    if (isBusy) return;
    const prompt = genPrompt.value.trim();
    if (!prompt) {
      genOutput.textContent = "請輸入 prompt。";
      return;
    }

    const payload = {
      model: getModel(),
      prompt,
      stream: false
    };
    const system = genSystem.value.trim();
    if (system) {
      payload.system = system;
    }

    setBusy(true);
    setStatus("生成中...", "pill-busy");
    genMeta.textContent = "呼叫 POST /api/ollama/generate...";
    try {
      const res = await callApi("POST", "/api/ollama/generate", payload);
      if (!res.ok) {
        const msg = (res.data && res.data.error) || `HTTP ${res.status}`;
        genOutput.textContent = `錯誤（HTTP ${res.status}）：${msg}`;
        genMeta.textContent = `失敗（${res.elapsedMs} ms）`;
        setStatus(`錯誤 HTTP ${res.status}`, "pill-err");
        return;
      }

      genOutput.textContent = (res.data && res.data.response) || "";
      const evalCount = res.data && typeof res.data.eval_count === "number" ? ` / ${res.data.eval_count} tokens` : "";
      genMeta.textContent = `完成（${res.elapsedMs} ms${evalCount}）`;
      setStatus("Generate 完成", "pill-ok");
    } catch (err) {
      genOutput.textContent = `連線錯誤：${err.message}`;
      genMeta.textContent = "連線失敗";
      setStatus("連線失敗", "pill-err");
    } finally {
      setBusy(false);
    }
  });

  btnChat.addEventListener("click", async () => {
    if (isBusy) return;
    const userText = chatUser.value.trim();
    if (!userText) {
      chatMeta.textContent = "請輸入 user 訊息。";
      return;
    }

    const messages = [];
    const sysText = chatSystem.value.trim();
    if (sysText) {
      messages.push({ role: "system", content: sysText });
    }
    chatHistory.forEach((m) => messages.push(m));
    messages.push({ role: "user", content: userText });

    const payload = {
      model: getModel(),
      messages,
      stream: false
    };

    setBusy(true);
    setStatus("對話推論中...", "pill-busy");
    chatMeta.textContent = "呼叫 POST /api/ollama/chat...";
    try {
      const res = await callApi("POST", "/api/ollama/chat", payload);
      if (!res.ok) {
        const msg = (res.data && res.data.error) || `HTTP ${res.status}`;
        chatMeta.textContent = `錯誤（HTTP ${res.status}）：${msg}`;
        setStatus(`錯誤 HTTP ${res.status}`, "pill-err");
        return;
      }

      const reply = (res.data && res.data.message && res.data.message.content) || "";
      chatHistory.push({ role: "user", content: userText });
      chatHistory.push({ role: "assistant", content: reply });
      renderChatHistory();
      chatUser.value = "";

      const evalCount = res.data && typeof res.data.eval_count === "number" ? ` / ${res.data.eval_count} tokens` : "";
      chatMeta.textContent = `完成（${res.elapsedMs} ms${evalCount}）`;
      setStatus("Chat 完成", "pill-ok");
    } catch (err) {
      chatMeta.textContent = `連線錯誤：${err.message}`;
      setStatus("連線失敗", "pill-err");
    } finally {
      setBusy(false);
    }
  });

  btnChatClear.addEventListener("click", () => {
    chatHistory.length = 0;
    renderChatHistory();
    chatMeta.textContent = "已清除對話紀錄。";
  });

  loadConfig();
})();
