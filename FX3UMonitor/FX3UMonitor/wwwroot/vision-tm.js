/**
 * Google Teachable Machine (Image) Vision Controller
 * Default model: https://teachablemachine.withgoogle.com/models/VijaFLDKY/
 * Classes: Red -> RL Red Lamp (Y15), Black -> YL Yellow Lamp (Y16), Null -> All Lamps OFF
 */

export const DEFAULT_TM_MODEL_URL = 'https://teachablemachine.withgoogle.com/models/VijaFLDKY/';

const TFJS_CDN = 'https://cdn.jsdelivr.net/npm/@tensorflow/tfjs@latest/dist/tf.min.js';
const TM_IMAGE_CDN = 'https://cdn.jsdelivr.net/npm/@teachablemachine/image@latest/dist/teachablemachine-image.min.js';

let _sdkLoadPromise = null;

function loadExternalScript(src) {
  return new Promise((resolve, reject) => {
    const existing = document.querySelector(`script[src="${src}"]`);
    if (existing && existing.dataset.loaded === 'true') {
      resolve();
      return;
    }

    const script = existing || document.createElement('script');
    script.src = src;
    script.async = true;
    script.onload = () => {
      script.dataset.loaded = 'true';
      resolve();
    };
    script.onerror = () => reject(new Error(`無法載入腳本：${src}`));
    if (!existing) {
      document.head.appendChild(script);
    }
  });
}

async function ensureTeachableMachineSdk() {
  if (window.tmImage && window.tf) {
    return window.tmImage;
  }
  if (!_sdkLoadPromise) {
    _sdkLoadPromise = (async () => {
      await loadExternalScript(TFJS_CDN);
      await loadExternalScript(TM_IMAGE_CDN);
      if (!window.tmImage) {
        throw new Error('Teachable Machine Image SDK 載入失敗');
      }
      return window.tmImage;
    })().catch((err) => {
      _sdkLoadPromise = null;
      throw err;
    });
  }
  return _sdkLoadPromise;
}

export function normalizeModelUrl(rawUrl) {
  const trimmed = (rawUrl || DEFAULT_TM_MODEL_URL).trim();
  if (!trimmed) return DEFAULT_TM_MODEL_URL;
  return trimmed.endsWith('/') ? trimmed : `${trimmed}/`;
}

export function normalizeVisionLabel(rawLabel) {
  const text = String(rawLabel || '').trim().toLowerCase();
  if (text === 'red') return 'Red';
  if (text === 'black') return 'Black';
  return 'NULL';
}

export function getLampActionForLabel(label) {
  const norm = normalizeVisionLabel(label);
  if (norm === 'Red') return '亮紅燈 (Y15 RL)';
  if (norm === 'Black') return '亮黃燈 (Y16 YL)';
  return '不亮燈 (RL/YL/GL OFF)';
}

export class TeachableMachineVision {
  constructor({ onStatus, onPredictions, onDecision, onLog } = {}) {
    this.onStatus = onStatus || (() => {});
    this.onPredictions = onPredictions || (() => {});
    this.onDecision = onDecision || (() => {});
    this.onLog = onLog || (() => {});

    this.model = null;
    this.loadedModelUrl = null;
    this.webcam = null;
    this.isRunning = false;
    this.threshold = 0.8;

    this._rafId = null;
    this._lastInferMs = 0;
    this._inferIntervalMs = 130;
    this._busyInfer = false;

    // Stability filter (require 2 consecutive frames for webcam)
    this._pendingLabel = null;
    this._pendingStreak = 0;
    this._lastEmittedLabel = null;
  }

  setThreshold(value) {
    const num = Number(value);
    if (!Number.isNaN(num)) {
      this.threshold = Math.min(0.99, Math.max(0.3, num));
    }
  }

  async loadModel(modelUrl) {
    const normalizedUrl = normalizeModelUrl(modelUrl);
    if (this.model && this.loadedModelUrl === normalizedUrl) {
      return this.model;
    }

    this.onStatus('loading', '載入 Teachable Machine 模型中...');
    this.onLog(`🔄 載入視覺模型：${normalizedUrl}`, 'info');

    const tmImage = await ensureTeachableMachineSdk();
    const model = await tmImage.load(`${normalizedUrl}model.json`, `${normalizedUrl}metadata.json`);
    this.model = model;
    this.loadedModelUrl = normalizedUrl;

    const labels = typeof model.getClassLabels === 'function' ? model.getClassLabels() : [];
    this.onLog(`✅ 模型載入完成（類別：${labels.join(', ') || 'Red, Black, Null'}）`, 'ok');
    return model;
  }

  async startWebcam(modelUrl, previewContainer) {
    if (this.isRunning) return;

    try {
      const model = await this.loadModel(modelUrl);
      this.onStatus('loading', '啟動攝影機中...');

      const tmImage = window.tmImage;
      const webcam = new tmImage.Webcam(224, 224, true);
      await webcam.setup();
      await webcam.play();

      this.webcam = webcam;
      this.isRunning = true;
      this._pendingLabel = null;
      this._pendingStreak = 0;
      this._lastEmittedLabel = null;

      if (previewContainer) {
        previewContainer.innerHTML = '';
        webcam.canvas.className = 'vision-canvas';
        previewContainer.appendChild(webcam.canvas);
      }

      this.onStatus('running', '攝影機即時辨識中');
      this.onLog('📷 視覺辨識已啟動（Red→紅燈 / Black→黃燈 / NULL→不亮燈）', 'ok');

      const loop = async (now) => {
        if (!this.isRunning || !this.webcam) return;
        this.webcam.update();

        if (!this._busyInfer && now - this._lastInferMs >= this._inferIntervalMs) {
          this._busyInfer = true;
          this._lastInferMs = now;
          try {
            const predictions = await model.predict(this.webcam.canvas);
            this._handlePredictions(predictions, false);
          } catch (err) {
            this.onLog(`⚠️ 視覺推論異常：${err.message}`, 'warn');
          } finally {
            this._busyInfer = false;
          }
        }

        this._rafId = requestAnimationFrame(loop);
      };

      this._rafId = requestAnimationFrame(loop);
    } catch (err) {
      this.stop(false);
      this.onStatus('error', `啟動失敗：${err.message}`);
      this.onLog(`❌ 視覺辨識啟動失敗：${err.message}`, 'err');
      throw err;
    }
  }

  async predictImageFile(modelUrl, file, previewContainer) {
    if (!file) return;
    if (this.isRunning) {
      this.stop(false);
    }

    try {
      const model = await this.loadModel(modelUrl);
      const img = await new Promise((resolve, reject) => {
        const reader = new FileReader();
        reader.onload = () => {
          const imageEl = new Image();
          imageEl.onload = () => resolve(imageEl);
          imageEl.onerror = () => reject(new Error('無法解析圖片內容'));
          imageEl.src = reader.result;
        };
        reader.onerror = () => reject(new Error('讀取圖片檔案失敗'));
        reader.readAsDataURL(file);
      });

      const canvas = document.createElement('canvas');
      canvas.width = 224;
      canvas.height = 224;
      canvas.className = 'vision-canvas';
      const ctx = canvas.getContext('2d');
      ctx.drawImage(img, 0, 0, 224, 224);

      if (previewContainer) {
        previewContainer.innerHTML = '';
        previewContainer.appendChild(canvas);
      }

      const predictions = await model.predict(canvas);
      this.onStatus('image', `圖片辨識完成：${file.name}`);
      this._handlePredictions(predictions, true);
    } catch (err) {
      this.onStatus('error', `圖片辨識失敗：${err.message}`);
      this.onLog(`❌ 圖片辨識失敗：${err.message}`, 'err');
    }
  }

  stop(notifyStatus = true) {
    this.isRunning = false;
    if (this._rafId) {
      cancelAnimationFrame(this._rafId);
      this._rafId = null;
    }
    if (this.webcam) {
      try {
        this.webcam.stop();
      } catch {
        // Ignore stop errors
      }
      this.webcam = null;
    }
    this._pendingLabel = null;
    this._pendingStreak = 0;
    this._lastEmittedLabel = null;

    if (notifyStatus) {
      this.onStatus('idle', '視覺辨識已停止');
    }
  }

  _handlePredictions(predictions, immediate) {
    if (!Array.isArray(predictions) || predictions.length === 0) return;

    let top = predictions[0];
    for (const p of predictions) {
      if (p.probability > top.probability) {
        top = p;
      }
    }

    const rawTopLabel = normalizeVisionLabel(top.className);
    const effectiveLabel =
      (rawTopLabel === 'Red' || rawTopLabel === 'Black') && top.probability >= this.threshold
        ? rawTopLabel
        : 'NULL';

    const effectiveConfidence =
      effectiveLabel === rawTopLabel
        ? top.probability
        : (predictions.find((p) => normalizeVisionLabel(p.className) === 'NULL')?.probability ?? top.probability);

    this.onPredictions(predictions, effectiveLabel, effectiveConfidence);

    if (immediate) {
      this._lastEmittedLabel = effectiveLabel;
      this.onDecision(effectiveLabel, effectiveConfidence, true);
      return;
    }

    if (effectiveLabel === this._pendingLabel) {
      this._pendingStreak++;
    } else {
      this._pendingLabel = effectiveLabel;
      this._pendingStreak = 1;
    }

    if (this._pendingStreak >= 2 && effectiveLabel !== this._lastEmittedLabel) {
      this._lastEmittedLabel = effectiveLabel;
      this.onDecision(effectiveLabel, effectiveConfidence, false);
    }
  }
}
