import {
  TeachableMachineVision,
  DEFAULT_TM_MODEL_URL,
  normalizeVisionLabel,
  getLampActionForLabel
} from './vision-tm.js';

class VisionWorkstationApp {
  constructor() {
    this.el = {
      btnModeLive: document.getElementById('btn-mode-live'),
      btnModeSim: document.getElementById('btn-mode-sim'),
      connBadge: document.getElementById('conn-badge'),
      connLabel: document.getElementById('conn-label'),
      visionStatePill: document.getElementById('vision-state-pill'),
      authorityPill: document.getElementById('authority-pill'),
      authorityBanner: document.getElementById('authority-banner'),
      btnTakeover: document.getElementById('btn-takeover'),
      modelUrl: document.getElementById('vision-model-url'),
      btnStart: document.getElementById('btn-vision-start'),
      btnStop: document.getElementById('btn-vision-stop'),
      fileInput: document.getElementById('vision-file-input'),
      preview: document.getElementById('vision-preview'),
      overlay: document.getElementById('vision-overlay'),
      overlayLabel: document.getElementById('overlay-label'),
      overlayLamp: document.getElementById('overlay-lamp'),
      statusText: document.getElementById('vision-status-text'),
      threshold: document.getElementById('vision-threshold'),
      thresholdVal: document.getElementById('vision-threshold-val'),
      probBarRed: document.getElementById('prob-bar-red'),
      probValRed: document.getElementById('prob-val-red'),
      probBarBlack: document.getElementById('prob-bar-black'),
      probValBlack: document.getElementById('prob-val-black'),
      probBarNull: document.getElementById('prob-bar-null'),
      probValNull: document.getElementById('prob-val-null'),
      towerRl: document.getElementById('tower-rl'),
      towerYl: document.getElementById('tower-yl'),
      towerGl: document.getElementById('tower-gl'),
      ruleRed: document.getElementById('rule-red'),
      ruleBlack: document.getElementById('rule-black'),
      ruleNull: document.getElementById('rule-null'),
      eventLog: document.getElementById('event-log'),
      btnClearLog: document.getElementById('btn-clear-log')
    };

    this.ws = null;
    this.wsReconnectTimer = null;
    this.mode = 'sim';
    this.simLamps = { rl: false, yl: false, gl: true };

    this.vision = new TeachableMachineVision({
      onStatus: (state, text) => this._handleVisionStatus(state, text),
      onPredictions: (preds, label, conf) => {
        this._renderProbabilities(preds);
        this._renderOverlay(label, conf);
      },
      onDecision: (label, conf) => this._dispatchDecision(label, conf),
      onLog: (msg, level) => this.appendLog(msg, level)
    });

    this._bindEvents();

    const params = new URLSearchParams(window.location.search);
    const reqMode = params.get('mode');
    const isServedByWebServer = window.location.protocol === 'http:' || window.location.protocol === 'https:';
    const initialMode = reqMode === 'live' || reqMode === 'sim'
      ? reqMode
      : (isServedByWebServer ? 'live' : 'sim');

    this.setMode(initialMode);
  }

  _bindEvents() {
    this.el.btnModeLive.addEventListener('click', () => this.setMode('live'));
    this.el.btnModeSim.addEventListener('click', () => this.setMode('sim'));

    this.el.btnStart.addEventListener('click', async () => {
      const url = this.el.modelUrl.value || DEFAULT_TM_MODEL_URL;
      try {
        await this.vision.startWebcam(url, this.el.preview);
      } catch {
        // Error already displayed
      }
    });

    this.el.btnStop.addEventListener('click', () => {
      this.vision.stop(true);
      this._resetPreviewPlaceholder();
      this._renderOverlay('NULL', 0);
      this._highlightRule(null);

      if (this.mode === 'sim') {
        this.simLamps = { rl: false, yl: false, gl: true };
        this._renderTowerLamps(this.simLamps);
        this.appendLog('⏹ 已停止視覺辨識（恢復待機綠燈）', 'info');
      } else {
        this._sendWsCommand('visionStop');
      }
    });

    this.el.fileInput.addEventListener('change', async (evt) => {
      const file = evt.target.files?.[0];
      if (!file) return;
      const url = this.el.modelUrl.value || DEFAULT_TM_MODEL_URL;
      await this.vision.predictImageFile(url, file, this.el.preview);
      evt.target.value = '';
    });

    this.el.threshold.addEventListener('input', () => {
      const pct = Number(this.el.threshold.value) || 80;
      this.el.thresholdVal.textContent = `${pct}%`;
      this.vision.setThreshold(pct / 100);
    });

    this.el.btnTakeover.addEventListener('click', () => {
      this._sendWsCommand('setAuthority', { authority: 'PcTakeover' });
    });

    document.querySelectorAll('[data-vision-sim]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const label = normalizeVisionLabel(btn.dataset.visionSim);
        const fakeProbs = [
          { className: 'Red', probability: label === 'Red' ? 1.0 : 0.0 },
          { className: 'Black', probability: label === 'Black' ? 1.0 : 0.0 },
          { className: 'Null', probability: label === 'NULL' ? 1.0 : 0.0 }
        ];
        this._renderProbabilities(fakeProbs);
        this._renderOverlay(label, 1.0);
        this.el.statusText.textContent = `手動測試：${label} → ${getLampActionForLabel(label)}`;
        this._dispatchDecision(label, 1.0);
      });
    });

    this.el.btnClearLog.addEventListener('click', () => {
      this.el.eventLog.innerHTML = '';
    });
  }

  setMode(newMode) {
    this.mode = newMode;
    this.el.btnModeLive.classList.toggle('active', newMode === 'live');
    this.el.btnModeSim.classList.toggle('active', newMode === 'sim');

    if (newMode === 'sim') {
      this._disconnectWs();
      this._setConnBadge('status-sim', '獨立模擬模式');
      this.el.authorityPill.className = 'state-pill pill-sim';
      this.el.authorityPill.textContent = '獨立模擬';
      this.el.authorityBanner.classList.add('hidden');
      this._renderTowerLamps(this.simLamps);
      this.appendLog('已切換至「獨立模擬模式」', 'info');
    } else {
      this._setConnBadge('status-offline', `連線 ${this._getWsUrl()}...`);
      this.el.authorityPill.className = 'state-pill pill-idle';
      this.el.authorityPill.textContent = '連線中...';
      this.appendLog('已切換至「虛實同動 (PLC) 模式」', 'info');
      this._connectWs();
    }
  }

  _getWsUrl() {
    if (window.location.protocol === 'http:' || window.location.protocol === 'https:') {
      const proto = window.location.protocol === 'https:' ? 'wss:' : 'ws:';
      return `${proto}//${window.location.host}/ws`;
    }
    return 'ws://localhost:5088/ws';
  }

  _connectWs() {
    this._disconnectWs();
    if (this.mode !== 'live') return;

    const url = this._getWsUrl();
    try {
      const ws = new WebSocket(url);
      this.ws = ws;

      ws.onopen = () => {
        if (this.ws !== ws) return;
        this._setConnBadge('status-live', '虛實同動已連線');
        this.appendLog(`✅ WebSocket 已連線：${url}`, 'ok');
      };

      ws.onmessage = (evt) => {
        if (this.mode !== 'live') return;
        try {
          const msg = JSON.parse(evt.data);
          if (msg && msg.type === 'state') {
            this._renderLiveState(msg);
          }
        } catch {
          // Ignore malformed JSON
        }
      };

      ws.onclose = () => {
        if (this.ws !== ws) return;
        if (this.mode === 'live') {
          this._setConnBadge('status-offline', 'WS 斷線，2 秒後重連...');
          this.wsReconnectTimer = setTimeout(() => this._connectWs(), 2000);
        }
      };

      ws.onerror = () => {};
    } catch {
      this._setConnBadge('status-offline', '無法建立 WS 連線');
      this.wsReconnectTimer = setTimeout(() => this._connectWs(), 2000);
    }
  }

  _disconnectWs() {
    if (this.wsReconnectTimer) {
      clearTimeout(this.wsReconnectTimer);
      this.wsReconnectTimer = null;
    }
    if (this.ws) {
      const old = this.ws;
      this.ws = null;
      try {
        old.close();
      } catch {}
    }
  }

  _sendWsCommand(action, payload = {}) {
    if (!this.ws || this.ws.readyState !== WebSocket.OPEN) {
      this.appendLog('⚠️ 尚未連線至 FX3UMonitor，請確認 C# 程式已啟動或切換至「獨立模擬」', 'warn');
      return;
    }
    this.ws.send(JSON.stringify({ type: 'command', action, ...payload }));
  }

  _dispatchDecision(label, confidence) {
    const norm = normalizeVisionLabel(label);
    const action = getLampActionForLabel(norm);
    this._highlightRule(norm);

    if (this.mode === 'sim') {
      this.simLamps = {
        rl: norm === 'Red',
        yl: norm === 'Black',
        gl: false
      };
      this._renderTowerLamps(this.simLamps);
      this.appendLog(`📷 [模擬] 辨識 ${norm} (${Math.round(confidence * 100)}%) → ${action}`, 'ok');
    } else {
      this._sendWsCommand('visionResult', { label: norm, confidence });
      this.appendLog(`📤 [虛實同動] 送出 ${norm} (${Math.round(confidence * 100)}%) → ${action}`, 'info');
    }
  }

  _renderLiveState(state) {
    if (state.isEmsActive) {
      this._setConnBadge('status-ems', 'PLC 急停鎖定');
    } else if (state.connected) {
      this._setConnBadge('status-live', state.connectionLabel || '虛實同動已連線');
    } else {
      this._setConnBadge('status-offline', state.connectionLabel || 'PLC 未連線');
    }

    const isTakeover = state.authority === 'PcTakeover';
    this.el.authorityPill.className = `state-pill ${isTakeover ? 'pill-running' : 'pill-warn'}`;
    this.el.authorityPill.textContent = isTakeover ? '上位機接管' : '僅監控模式';

    const showBanner = !!state.connected && !isTakeover;
    this.el.authorityBanner.classList.toggle('hidden', !showBanner);

    this._renderTowerLamps(state.lamps || { rl: false, yl: false, gl: false });

    if (state.vision?.active && !this.vision.isRunning) {
      this._renderOverlay(state.vision.label, state.vision.confidence || 0);
      this._highlightRule(state.vision.label);
    }
  }

  _handleVisionStatus(state, text) {
    this.el.statusText.textContent = text;
    const running = state === 'running' || state === 'loading';
    this.el.btnStart.disabled = running;
    this.el.btnStop.disabled = !running;

    if (state === 'running') {
      this.el.visionStatePill.className = 'state-pill pill-running';
      this.el.visionStatePill.textContent = '攝影機辨識中';
    } else if (state === 'loading') {
      this.el.visionStatePill.className = 'state-pill pill-warn';
      this.el.visionStatePill.textContent = '載入中...';
    } else if (state === 'error') {
      this.el.visionStatePill.className = 'state-pill pill-warn';
      this.el.visionStatePill.textContent = '啟動異常';
    } else {
      this.el.visionStatePill.className = 'state-pill pill-idle';
      this.el.visionStatePill.textContent = '待機中';
    }
  }

  _renderProbabilities(predictions) {
    let red = 0;
    let black = 0;
    let nul = 0;
    for (const p of predictions) {
      const lbl = normalizeVisionLabel(p.className);
      const pct = Math.round((p.probability || 0) * 100);
      if (lbl === 'Red') red = pct;
      else if (lbl === 'Black') black = pct;
      else nul = pct;
    }

    this.el.probBarRed.style.width = `${red}%`;
    this.el.probValRed.textContent = `${red}%`;
    this.el.probBarBlack.style.width = `${black}%`;
    this.el.probValBlack.textContent = `${black}%`;
    this.el.probBarNull.style.width = `${nul}%`;
    this.el.probValNull.textContent = `${nul}%`;
  }

  _renderOverlay(label, confidence) {
    const norm = normalizeVisionLabel(label);
    this.el.overlay.className = `camera-overlay ${
      norm === 'Red' ? 'overlay-red' : norm === 'Black' ? 'overlay-black' : 'overlay-null'
    }`;
    const pctText = confidence > 0 ? ` (${Math.round(confidence * 100)}%)` : '';
    this.el.overlayLabel.textContent = `${norm}${pctText}`;
    this.el.overlayLamp.textContent = getLampActionForLabel(norm);
  }

  _renderTowerLamps(lamps) {
    this.el.towerRl.classList.toggle('on', !!lamps.rl);
    this.el.towerYl.classList.toggle('on', !!lamps.yl);
    this.el.towerGl.classList.toggle('on', !!lamps.gl);
  }

  _highlightRule(label) {
    const norm = label ? normalizeVisionLabel(label) : null;
    this.el.ruleRed.className = `rule-row${norm === 'Red' ? ' active-red' : ''}`;
    this.el.ruleBlack.className = `rule-row${norm === 'Black' ? ' active-black' : ''}`;
    this.el.ruleNull.className = `rule-row${norm === 'NULL' ? ' active-null' : ''}`;
  }

  _resetPreviewPlaceholder() {
    this.el.preview.innerHTML = `
      <div class="camera-placeholder">
        <div class="placeholder-icon">📷</div>
        <div class="placeholder-title">點擊「啟動攝影機辨識」開始即時視覺檢測</div>
        <div class="placeholder-sub">若無攝影機，可使用「上傳圖片測試」或右側「快速模擬測試」</div>
      </div>`;
  }

  _setConnBadge(cls, text) {
    this.el.connBadge.className = `status-pill ${cls}`;
    this.el.connLabel.textContent = text;
  }

  appendLog(message, level = 'info') {
    const li = document.createElement('li');
    const ts = new Date().toTimeString().slice(0, 8);
    li.textContent = `[${ts}] ${message}`;
    if (level === 'ok') li.classList.add('log-ok');
    if (level === 'warn') li.classList.add('log-warn');
    if (level === 'err') li.classList.add('log-err');
    this.el.eventLog.prepend(li);
    while (this.el.eventLog.children.length > 40) {
      this.el.eventLog.removeChild(this.el.eventLog.lastChild);
    }
  }
}

window.addEventListener('DOMContentLoaded', () => {
  window.__visionApp = new VisionWorkstationApp();
});
