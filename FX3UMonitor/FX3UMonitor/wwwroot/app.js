import { Station2Scene } from './station2-scene.js';

// === I/O Bit Indices (aligned with Station2IoMap.cs) ===
const X = {
  A1_UP: 0,
  A0_DOWN: 1,
  B1_FEED: 2,
  B0_DISCHARGE: 3,
  C0_GRIP_OPEN: 4,
  PS1_VACUUM: 5,
  E1_MOTOR_FWD: 6,
  E0_MOTOR_REV: 7,
  S0_FEED: 8,
  S1_POSTURE: 9,
  S2_COLOR: 10,
  COS1_WORK: 11,
  COS2L_FLIP: 12,
  COS2R_CONT: 13,
  ST_RST: 14,
  EMS_NC: 15
};

const Y = {
  A_UP: 0,
  A_DOWN: 1,
  B_TO_FEED: 2,
  C_CLOSE: 3,
  C_OPEN: 4,
  D_VAC_SUCK: 5,
  R1_FWD: 6,
  R2_REV: 7,
  D_VAC_BLOW: 8,
  RL_RED: 13,
  YL_YELLOW: 14,
  GL_GREEN: 15
};

const X_LABELS = [
  'X0 a1', 'X1 a0', 'X2 b1', 'X3 b0',
  'X4 c0', 'X5 ps1', 'X6 e1', 'X7 e0',
  'X10 s0', 'X11 s1', 'X12 s2', 'X13 CS1',
  'X14 C2L', 'X15 C2R', 'X16 ST', 'X17 EMS'
];

const Y_LABELS = [
  'Y0 A+', 'Y1 A-', 'Y2 B', 'Y3 C+',
  'Y4 C-', 'Y5 D+', 'Y6 R1', 'Y7 R2',
  'Y10 D-', 'Y11 —', 'Y12 —', 'Y13 —',
  'Y14 —', 'Y15 RL', 'Y16 YL', 'Y17 GL'
];

const EMERGENCY_CUT_Y = [
  Y.A_UP,
  Y.A_DOWN,
  Y.B_TO_FEED,
  Y.C_OPEN,
  Y.R1_FWD,
  Y.R2_REV,
  Y.D_VAC_BLOW
];

/**
 * 100% Offline Standalone PLC & Station 2 Simulator
 * Faithfully reproduces Step2.機丙_第二題_動作流程.txt timing, interlocks, lamps, and I/O.
 */
class StandaloneSimulator {
  constructor(onStateChange, onLog) {
    this.onStateChange = onStateChange;
    this.onLog = onLog;
    this._runToken = 0;
    this._flashInterval = null;
    this._flashTarget = null;
    this._running = false;
    this.resetToHome();
  }

  resetToHome() {
    this._cancelRun();
    this.x = new Array(16).fill(false);
    this.y = new Array(16).fill(false);

    // Mechanical home: a0=1, b0=1, c0=1, e0=1, EMS_NC=1, GL=1
    this.x[X.A0_DOWN] = true;
    this.x[X.B0_DISCHARGE] = true;
    this.x[X.C0_GRIP_OPEN] = true;
    this.x[X.E0_MOTOR_REV] = true;
    this.x[X.EMS_NC] = true;
    this.y[Y.GL_GREEN] = true;

    this.workpiece = { hasPart: false, color: 'none', posture: 'none' };
    this.latchedColor = 'none';
    this.counts = { red: 0, black: 0, total: 0 };

    this.runState = 'Standby';
    this.activeFlowMode = 'None';
    this.activeStepId = null;
    this.stepName = '待機（位於機械原點）';
    this.isEmsActive = false;
    this.requiresHomeReturn = false;

    this._emit();
  }

  get isAtHome() {
    return (
      this.x[X.A0_DOWN] &&
      this.x[X.B0_DISCHARGE] &&
      this.x[X.C0_GRIP_OPEN] &&
      (this.x[X.E0_MOTOR_REV] || this.x[X.E1_MOTOR_FWD])
    );
  }

  getSnapshot() {
    return {
      type: 'state',
      timestamp: new Date().toISOString(),
      connected: true,
      connectionLabel: '離線獨立模擬',
      isSimulated: true,
      authority: 'PcTakeover',
      runState: this.runState,
      activeFlowMode: this.activeFlowMode,
      activeStepId: this.activeStepId,
      stepName: this.stepName,
      isAtHome: this.isAtHome,
      isEmsActive: this.isEmsActive,
      requiresHomeReturn: this.requiresHomeReturn,
      x: [...this.x],
      y: [...this.y],
      workpiece: { ...this.workpiece },
      counts: { ...this.counts },
      lamps: {
        rl: this.y[Y.RL_RED],
        yl: this.y[Y.YL_YELLOW],
        gl: this.y[Y.GL_GREEN]
      }
    };
  }

  _emit() {
    this.onStateChange(this.getSnapshot());
  }

  _cancelRun() {
    this._runToken++;
    this._running = false;
    this._stopFlash();
  }

  _stopFlash() {
    if (this._flashInterval) {
      clearInterval(this._flashInterval);
      this._flashInterval = null;
      this._flashTarget = null;
    }
  }

  _startFlash(yBit, halfPeriodMs = 500) {
    this._stopFlash();
    this._flashTarget = yBit;
    this.y[yBit] = true;
    this._emit();
    this._flashInterval = setInterval(() => {
      if (this._flashTarget === yBit) {
        this.y[yBit] = !this.y[yBit];
        this._emit();
      }
    }, halfPeriodMs);
  }

  _sleep(ms, token) {
    return new Promise((resolve, reject) => {
      setTimeout(() => {
        if (token !== this._runToken) {
          reject(new Error('CANCELLED'));
        } else {
          resolve();
        }
      }, ms);
    });
  }

  _checkToken(token) {
    if (token !== this._runToken) {
      throw new Error('CANCELLED');
    }
  }

  placePart(color, posture) {
    this.workpiece = { hasPart: true, color, posture };
    this.latchedColor = color;
    this.x[X.S0_FEED] = true;
    this.x[X.S1_POSTURE] = posture === 'up';
    this.x[X.S2_COLOR] = color === 'red';
    const cLabel = color === 'red' ? '紅色圓料' : '黑色圓料';
    const pLabel = posture === 'up' ? '開口朝上' : '開口朝下';
    this.onLog(`進料座放入：${cLabel}（${pLabel}）`, 'info');
    this._emit();
  }

  clearPart() {
    this.workpiece = { hasPart: false, color: 'none', posture: 'none' };
    this.x[X.S0_FEED] = false;
    this.x[X.S1_POSTURE] = false;
    this.x[X.S2_COLOR] = false;
    this.onLog('已清除進料座工件', 'info');
    this._emit();
  }

  resetCounters() {
    this.counts = { red: 0, black: 0, total: 0 };
    this.onLog('計數器已歸零', 'info');
    this._emit();
  }

  triggerEms() {
    this._cancelRun();
    this.isEmsActive = true;
    this.requiresHomeReturn = true;
    this.x[X.EMS_NC] = false;

    // Cut all motion outputs while strictly preserving Y3 (Gripper Close) and Y5 (Vacuum Suck)!
    for (const bit of EMERGENCY_CUT_Y) {
      this.y[bit] = false;
    }
    this.y[Y.RL_RED] = false;
    this.y[Y.YL_YELLOW] = false;
    this.y[Y.GL_GREEN] = false;

    this.runState = 'EmergencyStop';
    this.activeFlowMode = 'None';
    this.activeStepId = 'EMS';
    const heldNotes = [];
    if (this.y[Y.C_CLOSE]) heldNotes.push('Y3 夾爪保持');
    if (this.y[Y.D_VAC_SUCK]) heldNotes.push('Y5 真空保持');
    const holdSuffix = heldNotes.length ? `（${heldNotes.join(' / ')}）` : '';
    this.stepName = `緊急停止觸發${holdSuffix}`;
    this.onLog(`⛔ 急停觸發：已切斷動力${holdSuffix}`, 'err');
    this._emit();
  }

  releaseEms() {
    if (!this.isEmsActive) return;
    this.isEmsActive = false;
    this.x[X.EMS_NC] = true;
    this.runState = 'NeedsHomeReturn';
    this.activeStepId = 'HOME?';
    this.stepName = '急停已解除，請先執行原點復歸';
    this.onLog('🔓 急停解除，請執行原點復歸後再啟動', 'warn');
    this._emit();
  }

  stopWork() {
    if (this.isEmsActive) return;
    this._cancelRun();
    for (const bit of EMERGENCY_CUT_Y) {
      this.y[bit] = false;
    }
    this.y[Y.RL_RED] = false;
    this.y[Y.YL_YELLOW] = false;
    this.y[Y.GL_GREEN] = this.isAtHome && !this.requiresHomeReturn;
    this.activeFlowMode = 'None';
    if (this.isAtHome && !this.requiresHomeReturn) {
      this.runState = 'Standby';
      this.activeStepId = null;
      this.stepName = '待機（已停止）';
    } else {
      this.requiresHomeReturn = true;
      this.runState = 'NeedsHomeReturn';
      this.activeStepId = 'HOME?';
      this.stepName = '已中途停止，請先執行原點復歸';
    }
    this.onLog('⏹ 已停止目前運轉流程', 'warn');
    this._emit();
  }

  async startHomeReturn() {
    if (this.isEmsActive) {
      this.onLog('急停鎖定中，無法執行原點復歸', 'err');
      return;
    }
    if (this._running) {
      this.onLog('流程執行中，請先停止後再復歸', 'warn');
      return;
    }

    const token = ++this._runToken;
    this._running = true;
    this.runState = 'Homing';
    this.activeFlowMode = 'HomeReturn';
    this.activeStepId = 'H1';
    this.stepName = '原點復歸中（YL 0.5s 閃爍 3 秒）';
    this.y[Y.GL_GREEN] = false;
    this.y[Y.RL_RED] = false;
    this._startFlash(Y.YL_YELLOW, 500);
    this.onLog('🏠 開始原點復歸（YL 閃爍 3 秒）', 'warn');

    const startTime = performance.now();

    try {
      // H2. Stop motors & inspect gripper clamping state
      this.activeStepId = 'H2';
      this.stepName = '原點復歸：停止馬達 (Y6/Y7 OFF) 並讀取狀態';
      this.y[Y.R1_FWD] = false;
      this.y[Y.R2_REV] = false;
      this._emit();

      // H3. Branch on gripper clamping: (Y3=ON && Y4=OFF) || X4(c0)=OFF
      const isGripperClamping =
        (this.y[Y.C_CLOSE] && !this.y[Y.C_OPEN]) || !this.x[X.C0_GRIP_OPEN];

      this.activeStepId = 'H3';
      this.stepName = isGripperClamping
        ? '原點復歸：夾爪夾持中 → 上升 → 正轉 X6 → 下降開爪'
        : '原點復歸：夾爪已打開 → 迴轉回出料端 X3 → 吸盤放料';
      this._emit();

      if (isGripperClamping) {
        // H4A. Vertical slide UP -> X0 (a1)
        this.activeStepId = 'H4A';
        this.stepName = '原點復歸[夾持中]：垂直缸上升至 X0 (a1)';
        this.y[Y.A_DOWN] = false;
        this.y[Y.A_UP] = true;
        this.x[X.A0_DOWN] = false;
        this._emit();
        await this._sleep(550, token);
        this.y[Y.A_UP] = false;
        this.x[X.A1_UP] = true;
        this._emit();

        // H5A. Motor forward Y6 -> X6 (e1)
        this.activeStepId = 'H5A';
        this.stepName = '原點復歸[夾持中]：馬達一律正轉至 X6 (e1)';
        this.y[Y.R2_REV] = false;
        this.y[Y.R1_FWD] = true;
        this.x[X.E0_MOTOR_REV] = false;
        this._emit();
        await this._sleep(600, token);
        this.y[Y.R1_FWD] = false;
        this.x[X.E1_MOTOR_FWD] = true;
        this._emit();

        // H6A. Vertical slide DOWN -> X1 (a0), then open gripper Y4 -> X4 (c0)
        this.activeStepId = 'H6A';
        this.stepName = '原點復歸[夾持中]：垂直缸下降 X1 並張開夾爪 X4';
        this.y[Y.A_UP] = false;
        this.y[Y.A_DOWN] = true;
        this.x[X.A1_UP] = false;
        this._emit();
        await this._sleep(550, token);
        this.y[Y.A_DOWN] = false;
        this.x[X.A0_DOWN] = true;
        this._emit();

        this.y[Y.C_CLOSE] = false;
        this.y[Y.C_OPEN] = true;
        this._emit();
        await this._sleep(380, token);
        this.y[Y.C_OPEN] = false;
        this.x[X.C0_GRIP_OPEN] = true;
        this._emit();
      } else {
        // H4B. Rotary cylinder OFF -> Discharge X3 (b0)
        this.activeStepId = 'H4B';
        this.stepName = '原點復歸[已打開]：迴轉缸回出料端 (Y2 OFF → X3 b0)';
        if (!this.x[X.B0_DISCHARGE]) {
          this.y[Y.B_TO_FEED] = false;
          this.x[X.B1_FEED] = false;
          this._emit();
          await this._sleep(600, token);
          this.x[X.B0_DISCHARGE] = true;
          this._emit();
        }

        // H5B. Vacuum blow Y5 OFF, Y10 ON (300ms) -> OFF
        this.activeStepId = 'H5B';
        this.stepName = '原點復歸[已打開]：真空吸盤放料 (Y5 OFF, Y10 ON)';
        this.y[Y.D_VAC_SUCK] = false;
        this.y[Y.D_VAC_BLOW] = true;
        this.x[X.PS1_VACUUM] = false;
        this._emit();
        await this._sleep(320, token);
        this.y[Y.D_VAC_BLOW] = false;
        this._emit();
      }

      // H7. Ensure YL flashes for at least 3.0 seconds per Step2 specification
      const elapsed = performance.now() - startTime;
      const remain = Math.max(0, 3000 - elapsed);
      if (remain > 0) {
        this.activeStepId = 'H7';
        this.stepName = '原點復歸：確認 YL 閃爍滿 3 秒';
        this._emit();
        await this._sleep(remain, token);
      }

      this._stopFlash();
      this.y[Y.YL_YELLOW] = false;
      this.y[Y.GL_GREEN] = true;
      this.requiresHomeReturn = false;
      this.runState = 'Standby';
      this.activeFlowMode = 'None';
      this.activeStepId = null;
      this.stepName = '原點復歸完成（待機）';
      this._running = false;
      this.onLog('✅ 原點復歸完成，已回到機械原點', 'ok');
      this._emit();
    } catch (err) {
      if (err.message !== 'CANCELLED') throw err;
    }
  }

  _canStartWork() {
    if (this.isEmsActive) {
      this.onLog('⛔ 急停狀態下禁止啟動', 'err');
      return false;
    }
    if (this.requiresHomeReturn || !this.isAtHome) {
      this.onLog('⚠️ 尚未位於機械原點，請先執行原點復歸', 'warn');
      return false;
    }
    if (this._running) {
      this.onLog('流程正在執行中', 'warn');
      return false;
    }
    return true;
  }

  async _executeFlipSubroutine(token, stepPrefix = 'S') {
    // 1. Clamp gripper Y3
    this.activeStepId = `${stepPrefix}2`;
    this.stepName = '氣壓夾爪夾料 (Y3 C+)';
    this.y[Y.C_OPEN] = false;
    this.y[Y.C_CLOSE] = true;
    this._emit();
    await this._sleep(380, token);
    this.x[X.C0_GRIP_OPEN] = false;
    this._emit();
    await this._sleep(220, token);

    // 2. Lift vertical slide Y0 -> a1
    this.activeStepId = `${stepPrefix}3`;
    this.stepName = '垂直導桿滑台上升 (Y0 A+ → a1)';
    this.y[Y.A_DOWN] = false;
    this.y[Y.A_UP] = true;
    this.x[X.A0_DOWN] = false;
    this._emit();
    await this._sleep(680, token);
    this.y[Y.A_UP] = false;
    this.x[X.A1_UP] = true;
    this._emit();

    // 3. Rotate flip motor 180° (toggle e0 <-> e1)
    this.activeStepId = `${stepPrefix}4`;
    const goFwd = this.x[X.E0_MOTOR_REV] || !this.x[X.E1_MOTOR_FWD];
    if (goFwd) {
      this.stepName = '迴轉馬達正轉 180° 翻料 (Y6 R1 → e1)';
      this.y[Y.R2_REV] = false;
      this.y[Y.R1_FWD] = true;
      this.x[X.E0_MOTOR_REV] = false;
    } else {
      this.stepName = '迴轉馬達反轉 180° 翻料 (Y7 R2 → e0)';
      this.y[Y.R1_FWD] = false;
      this.y[Y.R2_REV] = true;
      this.x[X.E1_MOTOR_FWD] = false;
    }
    this._emit();
    await this._sleep(780, token);

    if (goFwd) {
      this.y[Y.R1_FWD] = false;
      this.x[X.E1_MOTOR_FWD] = true;
    } else {
      this.y[Y.R2_REV] = false;
      this.x[X.E0_MOTOR_REV] = true;
    }
    if (this.workpiece.hasPart) {
      this.workpiece.posture = this.workpiece.posture === 'down' ? 'up' : 'down';
      this.x[X.S1_POSTURE] = this.workpiece.posture === 'up';
    }
    this._emit();

    // 4. Lower vertical slide Y1 -> a0
    this.activeStepId = `${stepPrefix}5`;
    this.stepName = '垂直導桿滑台下降 (Y1 A- → a0)';
    this.y[Y.A_UP] = false;
    this.y[Y.A_DOWN] = true;
    this.x[X.A1_UP] = false;
    this._emit();
    await this._sleep(680, token);
    this.y[Y.A_DOWN] = false;
    this.x[X.A0_DOWN] = true;
    this._emit();

    // 5. Open gripper Y4 -> c0
    this.activeStepId = `${stepPrefix}6`;
    this.stepName = '氣壓夾爪放鬆張開 (Y4 C- → c0)';
    this.y[Y.C_CLOSE] = false;
    this.y[Y.C_OPEN] = true;
    this._emit();
    await this._sleep(420, token);
    this.y[Y.C_OPEN] = false;
    this.x[X.C0_GRIP_OPEN] = true;
    this._emit();
  }

  async _executeOnePartTransfer(token) {
    const color = this.workpiece.color;
    const posture = this.workpiece.posture;
    this.latchedColor = color;

    // Red = RL steady ON; Black = RL 0.5s flash until discharge
    if (color === 'black') {
      this._startFlash(Y.RL_RED, 500);
      this.onLog('辨識為黑色圓料：RL 紅燈 0.5s 閃爍警示', 'info');
    } else {
      this._stopFlash();
      this.y[Y.RL_RED] = true;
      this._emit();
      this.onLog('辨識為紅色圓料：RL 紅燈恆亮', 'info');
    }

    // If opening DOWN, flip first!
    if (posture === 'down') {
      this.onLog('偵測開口朝下 (s1=OFF)，啟動翻料機構轉為開口朝上', 'info');
      await this._executeFlipSubroutine(token, 'S');
    } else {
      this.activeStepId = 'S1';
      this.stepName = '確認開口朝上 (s1=ON)，直接進行真空吸取';
      this._emit();
      await this._sleep(350, token);
    }

    // 6. Swing rotary arm to Feed (Y2=ON -> b1)
    this.activeStepId = 'S7';
    this.stepName = '迴轉旋臂移至進料端 (Y2 B → b1)';
    this.y[Y.B_TO_FEED] = true;
    this.x[X.B0_DISCHARGE] = false;
    this._emit();
    await this._sleep(720, token);
    this.x[X.B1_FEED] = true;
    this._emit();

    // 7. Vacuum suction ON (Y5 D+ -> ps1)
    this.activeStepId = 'S8';
    this.stepName = '真空吸盤吸取工件 (Y5 D+ → ps1)';
    this.y[Y.D_VAC_BLOW] = false;
    this.y[Y.D_VAC_SUCK] = true;
    this._emit();
    await this._sleep(460, token);
    this.x[X.PS1_VACUUM] = true;
    // Part lifted off feed station
    this.workpiece = { hasPart: false, color, posture: 'up' };
    this.x[X.S0_FEED] = false;
    this.x[X.S1_POSTURE] = false;
    this.x[X.S2_COLOR] = false;
    this._emit();
    await this._sleep(260, token);

    // 8. Swing rotary arm to Discharge (Y2=OFF -> b0)
    this.activeStepId = 'S9';
    this.stepName = '迴轉旋臂運送至出料端 (Y2 OFF → b0)';
    this.y[Y.B_TO_FEED] = false;
    this.x[X.B1_FEED] = false;
    this._emit();
    await this._sleep(780, token);
    this.x[X.B0_DISCHARGE] = true;
    this._emit();

    // 9. Vacuum blow release (Y5=OFF, Y10 D-=ON -> ps1=OFF)
    this.activeStepId = 'S10';
    this.stepName = '出料座真空吹氣排料 (Y10 D-)';
    this.y[Y.D_VAC_SUCK] = false;
    this.y[Y.D_VAC_BLOW] = true;
    this.x[X.PS1_VACUUM] = false;
    this._emit();
    await this._sleep(360, token);
    this.y[Y.D_VAC_BLOW] = false;
    this.workpiece = { hasPart: false, color: 'none', posture: 'none' };

    // Increment production counter
    if (color === 'red') {
      this.counts.red++;
    } else if (color === 'black') {
      this.counts.black++;
    }
    this.counts.total = this.counts.red + this.counts.black;
    this.onLog(
      `✅ 完成排料（${color === 'red' ? '紅料' : '黑料'}），累計 紅:${this.counts.red} 黑:${this.counts.black} 總:${this.counts.total}`,
      'ok'
    );
    this._emit();
  }

  async startSingleCycle() {
    if (!this._canStartWork()) return;

    const token = ++this._runToken;
    this._running = true;
    this.runState = 'SingleCycle';
    this.activeFlowMode = 'SingleCycle';
    this.y[Y.GL_GREEN] = false;
    this.y[Y.RL_RED] = true;
    this.activeStepId = 'S0';
    this.stepName = '單一循環：等待進料感測器 s0 (X10)';
    this.onLog('▶ 啟動單一循環', 'info');
    this._emit();

    try {
      while (!this.x[X.S0_FEED]) {
        await this._sleep(100, token);
      }
      await this._sleep(250, token);
      await this._executeOnePartTransfer(token);

      this._stopFlash();
      this.y[Y.RL_RED] = false;
      this.y[Y.GL_GREEN] = true;
      this.runState = 'Standby';
      this.activeFlowMode = 'None';
      this.activeStepId = null;
      this.stepName = '單一循環完成（待機）';
      this._running = false;
      this._emit();
    } catch (err) {
      if (err.message !== 'CANCELLED') throw err;
    }
  }

  async startContinuousCycle() {
    if (!this._canStartWork()) return;

    const token = ++this._runToken;
    this._running = true;
    this.runState = 'ContinuousCycle';
    this.activeFlowMode = 'ContinuousCycle';
    this.y[Y.GL_GREEN] = false;
    this.y[Y.RL_RED] = true;
    this.onLog('🔁 啟動連續循環（含進料 2 秒防夾延遲與 10 秒無料自動停止）', 'info');

    try {
      while (true) {
        this._checkToken(token);
        this._stopFlash();
        this.y[Y.RL_RED] = true;
        this.activeStepId = 'C0';

        // Wait for part up to 10 seconds
        let waitedMs = 0;
        while (!this.x[X.S0_FEED]) {
          const remainSec = Math.ceil((10000 - waitedMs) / 1000);
          this.stepName = `連續循環：等待進料 s0（${remainSec} 秒後無料自動結束）`;
          this._emit();
          await this._sleep(200, token);
          waitedMs += 200;
          if (waitedMs >= 10000) {
            this.onLog('⏱ 10 秒未偵測到進料，自動終止連續循環並回到待機', 'warn');
            this._stopFlash();
            this.y[Y.RL_RED] = false;
            this.y[Y.GL_GREEN] = true;
            this.runState = 'Standby';
            this.activeFlowMode = 'None';
            this.activeStepId = null;
            this.stepName = '連續循環結束（10 秒無料自動待機）';
            this._running = false;
            this._emit();
            return;
          }
        }

        // 2-second hand-safety delay after s0 triggers
        this.activeStepId = 'C1';
        this.stepName = '連續循環：s0 偵測有料，防夾安全延遲 2 秒...';
        this._emit();
        await this._sleep(2000, token);
        if (!this.x[X.S0_FEED]) continue;

        await this._executeOnePartTransfer(token);
        await this._sleep(350, token);
      }
    } catch (err) {
      if (err.message !== 'CANCELLED') throw err;
    }
  }

  async startFlipOnly() {
    if (!this._canStartWork()) return;

    const token = ++this._runToken;
    this._running = true;
    this.runState = 'FlipOnly';
    this.activeFlowMode = 'FlipOnly';
    this.y[Y.GL_GREEN] = false;
    this._startFlash(Y.RL_RED, 500);
    this.onLog('🔄 啟動指定功能（單獨翻料 180°，RL 閃爍）', 'info');

    try {
      await this._executeFlipSubroutine(token, 'F');
      this._stopFlash();
      this.y[Y.RL_RED] = false;
      this.y[Y.GL_GREEN] = true;
      this.runState = 'Standby';
      this.activeFlowMode = 'None';
      this.activeStepId = null;
      this.stepName = '翻料功能完成（待機）';
      this._running = false;
      this.onLog('✅ 單獨翻料 180° 完成', 'ok');
      this._emit();
    } catch (err) {
      if (err.message !== 'CANCELLED') throw err;
    }
  }
}

// ============================================================================
// Main Digital Twin Application (Dual Mode: Live PLC WebSocket / Standalone Sim)
// ============================================================================
class DigitalTwinApp {
  constructor() {
    this.canvasContainer = document.getElementById('canvas-container');
    this.scene3d = new Station2Scene(this.canvasContainer);

    this.el = {
      btnModeLive: document.getElementById('btn-mode-live'),
      btnModeSim: document.getElementById('btn-mode-sim'),
      connBadge: document.getElementById('conn-badge'),
      connLabel: document.getElementById('conn-label'),
      homeBadge: document.getElementById('home-badge'),
      stepBanner: document.getElementById('step-banner'),
      stepId: document.getElementById('step-id'),
      stepName: document.getElementById('step-name'),
      lampRl: document.getElementById('lamp-rl'),
      lampYl: document.getElementById('lamp-yl'),
      lampGl: document.getElementById('lamp-gl'),
      wpColorDot: document.getElementById('wp-color-dot'),
      wpColorText: document.getElementById('wp-color-text'),
      wpPostureIcon: document.getElementById('wp-posture-icon'),
      wpPostureText: document.getElementById('wp-posture-text'),
      countRed: document.getElementById('count-red'),
      countBlack: document.getElementById('count-black'),
      countTotal: document.getElementById('count-total'),
      ioMatrixBody: document.getElementById('io-matrix-body'),
      ioXGrid: document.getElementById('io-x-grid'),
      ioYGrid: document.getElementById('io-y-grid'),
      btnToggleIo: document.getElementById('btn-toggle-io'),
      authorityHint: document.getElementById('authority-hint'),
      btnEms: document.getElementById('btn-ems'),
      emsBtnLabel: document.getElementById('ems-btn-label'),
      eventLog: document.getElementById('event-log')
    };

    this.xCells = [];
    this.yCells = [];
    this._buildIoMatrix();

    this.ws = null;
    this.wsConnected = false;
    this.wsReconnectTimer = null;
    this.latestState = null;

    this.simulator = new StandaloneSimulator(
      (snapshot) => {
        if (this.mode === 'sim') {
          this.renderState(snapshot);
        }
      },
      (msg, level) => this.appendLog(msg, level)
    );

    this._bindEvents();
    this.sourceTracker = new SourceCodeTracker();

    // Auto-select mode: if served over HTTP/HTTPS (e.g. C# Web Server on localhost or LAN HTTPS), default to Live PLC;
    // otherwise (file:// preview) default to Standalone Simulation so offline browser preview has zero WS errors.
    const params = new URLSearchParams(window.location.search);
    const requestedMode = params.get('mode');
    const isServedByWebServer = window.location.protocol === 'http:' || window.location.protocol === 'https:';
    const initialMode = requestedMode === 'live' || requestedMode === 'sim'
      ? requestedMode
      : (isServedByWebServer ? 'live' : 'sim');

    this.setMode(initialMode);
  }

  _buildIoMatrix() {
    this.el.ioXGrid.innerHTML = '';
    this.el.ioYGrid.innerHTML = '';
    for (let i = 0; i < 16; i++) {
      const xc = document.createElement('div');
      xc.className = 'io-cell';
      xc.innerHTML = `<span>${X_LABELS[i]}</span><span class="io-led"></span>`;
      this.el.ioXGrid.appendChild(xc);
      this.xCells.push(xc);

      const yc = document.createElement('div');
      yc.className = 'io-cell';
      yc.innerHTML = `<span>${Y_LABELS[i]}</span><span class="io-led"></span>`;
      this.el.ioYGrid.appendChild(yc);
      this.yCells.push(yc);
    }
  }

  _bindEvents() {
    this.el.btnModeLive.addEventListener('click', () => this.setMode('live'));
    this.el.btnModeSim.addEventListener('click', () => this.setMode('sim'));

    // Camera preset buttons
    document.querySelectorAll('.cam-btn').forEach((btn) => {
      btn.addEventListener('click', () => {
        document.querySelectorAll('.cam-btn').forEach((b) => b.classList.remove('active'));
        btn.classList.add('active');
        this.scene3d.setCameraPreset(btn.dataset.cam);
      });
    });

    // Toggle I/O matrix
    this.el.btnToggleIo.addEventListener('click', () => {
      const collapsed = this.el.ioMatrixBody.classList.toggle('collapsed');
      this.el.btnToggleIo.textContent = collapsed ? '展開' : '收合';
    });

    // Place workpiece buttons
    document.querySelectorAll('[data-place]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const [color, posture] = btn.dataset.place.split('-');
        if (this.mode === 'sim') {
          this.simulator.placePart(color, posture);
        } else {
          this._sendWsCommand('placePart', { color, posture });
        }
      });
    });

    document.getElementById('btn-clear-part').addEventListener('click', () => {
      this.scene3d.clearDischargedPart();
      if (this.mode === 'sim') {
        this.simulator.clearPart();
      } else {
        this._sendWsCommand('clearPart');
      }
    });

    document.getElementById('btn-reset-counts').addEventListener('click', () => {
      if (this.mode === 'sim') {
        this.simulator.resetCounters();
      } else {
        this._sendWsCommand('resetCounters');
      }
    });

    document.getElementById('btn-single-cycle').addEventListener('click', () => {
      if (this.mode === 'sim') {
        this.simulator.startSingleCycle();
      } else {
        this._sendWsCommand('startWork', { mode: 'SingleCycle' });
      }
    });

    document.getElementById('btn-cont-cycle').addEventListener('click', () => {
      if (this.mode === 'sim') {
        this.simulator.startContinuousCycle();
      } else {
        this._sendWsCommand('startWork', { mode: 'ContinuousCycle' });
      }
    });

    document.getElementById('btn-flip-only').addEventListener('click', () => {
      if (this.mode === 'sim') {
        this.simulator.startFlipOnly();
      } else {
        this._sendWsCommand('startWork', { mode: 'FlipOnly' });
      }
    });

    document.getElementById('btn-home-return').addEventListener('click', () => {
      if (this.mode === 'sim') {
        this.simulator.startHomeReturn();
      } else {
        this._sendWsCommand('homeReturn');
      }
    });

    document.getElementById('btn-stop-work').addEventListener('click', () => {
      if (this.mode === 'sim') {
        this.simulator.stopWork();
      } else {
        this._sendWsCommand('stopWork');
      }
    });

    this.el.btnEms.addEventListener('click', () => {
      const emsActive = !!(this.latestState && this.latestState.isEmsActive);
      if (this.mode === 'sim') {
        if (emsActive) {
          this.simulator.releaseEms();
        } else {
          this.simulator.triggerEms();
        }
      } else {
        this._sendWsCommand(emsActive ? 'emsRelease' : 'emsTrigger');
      }
    });

    document.getElementById('btn-clear-log').addEventListener('click', () => {
      this.el.eventLog.innerHTML = '';
    });
  }

  setMode(newMode) {
    this.mode = newMode;
    this.el.btnModeLive.classList.toggle('active', newMode === 'live');
    this.el.btnModeSim.classList.toggle('active', newMode === 'sim');

    if (newMode === 'sim') {
      this._disconnectWs();
      this.el.authorityHint.textContent = '獨立模擬';
      this._setConnBadge('status-sim', '獨立模擬模式');
      this.appendLog('已切換至「純 3D 獨立模擬模式」（完全離線運作）', 'info');
      this.renderState(this.simulator.getSnapshot());
    } else {
      this.el.authorityHint.textContent = 'PLC 虛實同動';
      this._setConnBadge('status-offline', `連線 ${this._getWsUrl()}...`);
      this.appendLog('已切換至「虛實同動模式」，嘗試連線 Web Server...', 'info');
      this._connectWs();
    }
  }

  _getWsUrl() {
    if (window.location.protocol === 'http:' || window.location.protocol === 'https:') {
      const wsProto = window.location.protocol === 'https:' ? 'wss:' : 'ws:';
      return `${wsProto}//${window.location.host}/ws`;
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
        this.wsConnected = true;
        this._setConnBadge('status-live', '虛實同動已連線');
        this.appendLog(`✅ WebSocket 已連線：${url}`, 'ok');
      };

      ws.onmessage = (evt) => {
        if (this.mode !== 'live') return;
        try {
          const msg = JSON.parse(evt.data);
          if (msg && msg.type === 'state') {
            this.renderState(msg);
          }
        } catch {
          // Ignore malformed frame
        }
      };

      ws.onclose = () => {
        if (this.ws !== ws) return;
        this.wsConnected = false;
        if (this.mode === 'live') {
          this._setConnBadge('status-offline', 'WS 斷線，2 秒後重連...');
          this.wsReconnectTimer = setTimeout(() => this._connectWs(), 2000);
        }
      };

      ws.onerror = () => {
        // Handled by onclose
      };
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
      this.wsConnected = false;
      try {
        old.close();
      } catch {
        // Ignore
      }
    }
  }

  _sendWsCommand(action, payload = {}) {
    if (!this.ws || this.ws.readyState !== WebSocket.OPEN) {
      this.appendLog('⚠️ 尚未連線至 FX3UMonitor，請確認 C# 程式已啟動或切換至「獨立模擬」', 'warn');
      return;
    }
    const packet = { type: 'command', action, ...payload };
    this.ws.send(JSON.stringify(packet));
    this.appendLog(`📤 發送遠端指令：${action}`, 'info');
  }

  _setConnBadge(statusClass, text) {
    this.el.connBadge.className = `status-pill ${statusClass}`;
    this.el.connLabel.textContent = text;
  }

  renderState(state) {
    this.latestState = state;
    this.scene3d.applyState(state);

    // Top connection pill
    if (this.mode === 'live') {
      if (state.isEmsActive) {
        this._setConnBadge('status-ems', 'PLC 急停鎖定');
      } else if (state.connected) {
        this._setConnBadge('status-live', state.connectionLabel || '虛實同動已連線');
      } else {
        this._setConnBadge('status-offline', state.connectionLabel || 'PLC 未連線');
      }
      this.el.authorityHint.textContent = state.authority === 'PcTakeover' ? '上位機接管' : '僅監控模式';
    } else if (state.isEmsActive) {
      this._setConnBadge('status-ems', '獨立模擬・急停鎖定');
    } else {
      this._setConnBadge('status-sim', '獨立模擬模式');
    }

    // Home / EMS badge
    if (state.isEmsActive) {
      this.el.homeBadge.className = 'mini-badge badge-danger';
      this.el.homeBadge.textContent = '急停鎖定';
    } else if (state.requiresHomeReturn || !state.isAtHome) {
      this.el.homeBadge.className = 'mini-badge badge-warn';
      this.el.homeBadge.textContent = '需原點復歸';
    } else {
      this.el.homeBadge.className = 'mini-badge badge-ok';
      this.el.homeBadge.textContent = '原點就緒';
    }

    // Step banner
    this.el.stepBanner.classList.toggle('ems-active', !!state.isEmsActive);
    this.el.stepId.textContent = state.activeStepId || (state.isAtHome ? 'IDLE' : 'RUN');
    this.el.stepName.textContent = state.stepName || '待機';

    // Tower lamps
    const lamps = state.lamps || {};
    this.el.lampRl.classList.toggle('on', !!lamps.rl);
    this.el.lampYl.classList.toggle('on', !!lamps.yl);
    this.el.lampGl.classList.toggle('on', !!lamps.gl);

    // Workpiece info
    const wp = state.workpiece || { hasPart: false, color: 'none', posture: 'none' };
    if (wp.hasPart && wp.color === 'red') {
      this.el.wpColorDot.className = 'wp-color-dot red';
      this.el.wpColorText.textContent = '紅色圓料';
    } else if (wp.hasPart && wp.color === 'black') {
      this.el.wpColorDot.className = 'wp-color-dot black';
      this.el.wpColorText.textContent = '黑色圓料';
    } else {
      this.el.wpColorDot.className = 'wp-color-dot none';
      this.el.wpColorText.textContent = '無料';
    }

    if (wp.hasPart && wp.posture === 'up') {
      this.el.wpPostureIcon.textContent = '⊔';
      this.el.wpPostureText.textContent = '開口朝上';
    } else if (wp.hasPart && wp.posture === 'down') {
      this.el.wpPostureIcon.textContent = '⊓';
      this.el.wpPostureText.textContent = '開口朝下';
    } else {
      this.el.wpPostureIcon.textContent = '—';
      this.el.wpPostureText.textContent = '未偵測';
    }

    // Source code live highlight update (C# in Live PLC Sync, JS in Standalone Sim)
    if (this.sourceTracker) {
      this.sourceTracker.updateFromState(this.mode, state);
    }

    // Counters
    const counts = state.counts || { red: 0, black: 0, total: 0 };
    this.el.countRed.textContent = String(counts.red ?? 0);
    this.el.countBlack.textContent = String(counts.black ?? 0);
    this.el.countTotal.textContent = String(counts.total ?? 0);

    // EMS toggle button
    this.el.btnEms.classList.toggle('active', !!state.isEmsActive);
    this.el.emsBtnLabel.textContent = state.isEmsActive ? '解除緊急停止 (EMS)' : '緊急停止 (EMS)';

    // Live I/O Matrix
    const xArr = state.x || [];
    const yArr = state.y || [];
    for (let i = 0; i < 16; i++) {
      this.xCells[i].classList.toggle('on-x', !!xArr[i]);
      this.yCells[i].classList.toggle('on-y', !!yArr[i]);
    }
  }

  appendLog(message, level = 'info') {
    const li = document.createElement('li');
    const now = new Date();
    const ts = now.toTimeString().slice(0, 8);
    li.textContent = `[${ts}] ${message}`;
    if (level === 'warn') li.classList.add('log-warn');
    if (level === 'err') li.classList.add('log-err');
    if (level === 'ok') li.classList.add('log-ok');

    this.el.eventLog.prepend(li);
    while (this.el.eventLog.children.length > 40) {
      this.el.eventLog.removeChild(this.el.eventLog.lastChild);
    }
  }
}

/**
 * Live Source Code Viewer with exact executing-line highlighting for both C# (Station2Controller.cs)
 * and JavaScript (app.js).
 */
class SourceCodeTracker {
  constructor() {
    this.drawer = document.getElementById('source-drawer');
    this.codeView = document.getElementById('source-code-view');
    this.lineBadge = document.getElementById('source-line-badge');
    this.btnToggle = document.getElementById('btn-toggle-source');
    this.btnCs = document.getElementById('btn-src-cs');
    this.btnJs = document.getElementById('btn-src-js');

    this.sources = { cs: null, js: null };
    this.renderedLang = null;
    this.activeLang = 'js';
    this.manualLangOverride = false;
    this.lastHighlightedLine = 0;

    if (this.btnToggle && this.drawer) {
      this.btnToggle.addEventListener('click', () => {
        const collapsed = this.drawer.classList.toggle('collapsed');
        this.btnToggle.textContent = collapsed ? '展開原始碼' : '收合原始碼';
        if (!collapsed) {
          this._ensureLoadedAndRendered(this.activeLang);
        }
      });
    }

    if (this.btnCs) {
      this.btnCs.addEventListener('click', () => {
        this.manualLangOverride = true;
        this._switchLang('cs');
      });
    }

    if (this.btnJs) {
      this.btnJs.addEventListener('click', () => {
        this.manualLangOverride = true;
        this._switchLang('js');
      });
    }

    this._fetchSource('js');
  }

  async _fetchSource(lang) {
    if (this.sources[lang]) return this.sources[lang];
    const url = lang === 'cs' ? '/api/source?file=Station2Controller.cs' : './app.js';
    try {
      const resp = await fetch(url, { cache: 'no-store' });
      if (!resp.ok) return null;
      const text = await resp.text();
      this.sources[lang] = text.split(/\r?\n/);
      return this.sources[lang];
    } catch {
      return null;
    }
  }

  async _ensureLoadedAndRendered(lang) {
    const lines = await this._fetchSource(lang);
    if (!lines || !this.codeView) {
      if (this.codeView && lang === 'cs') {
        this.codeView.innerHTML = '<div class="code-line"><span class="ln">—</span><span class="src">尚未連線至 C# FX3UMonitor 本機伺服器（/api/source），請啟動 C# 主程式以檢視 Station2Controller.cs。</span></div>';
      }
      return false;
    }

    if (this.renderedLang === lang) return true;

    const frag = document.createDocumentFragment();
    for (let i = 0; i < lines.length; i++) {
      const row = document.createElement('div');
      row.className = 'code-line';
      row.dataset.line = String(i + 1);

      const ln = document.createElement('span');
      ln.className = 'ln';
      ln.textContent = String(i + 1);

      const src = document.createElement('span');
      src.className = 'src';
      src.textContent = lines[i];

      row.appendChild(ln);
      row.appendChild(src);
      frag.appendChild(row);
    }

    this.codeView.innerHTML = '';
    this.codeView.appendChild(frag);
    this.renderedLang = lang;
    this.lastHighlightedLine = 0;
    return true;
  }

  _switchLang(lang) {
    this.activeLang = lang;
    this.btnCs?.classList.toggle('active', lang === 'cs');
    this.btnJs?.classList.toggle('active', lang === 'js');
    this._ensureLoadedAndRendered(lang);
  }

  _findJsLineForStep(stepId, stepName) {
    const lines = this.sources.js;
    if (!lines) return 0;

    if (stepId) {
      const exactMarker = `this.activeStepId = '${stepId}'`;
      for (let i = 0; i < lines.length; i++) {
        if (lines[i].includes(exactMarker)) return i + 1;
      }
      if (/^[SF]\d$/.test(stepId)) {
        const digit = stepId[1];
        const tplMarker = `\`\${stepPrefix}${digit}\``;
        for (let i = 0; i < lines.length; i++) {
          if (lines[i].includes(tplMarker)) return i + 1;
        }
      }
    }

    if (stepName) {
      const keyword = stepName.slice(0, 8);
      for (let i = 0; i < lines.length; i++) {
        if (lines[i].includes(keyword)) return i + 1;
      }
    }

    return 0;
  }

  async updateFromState(appMode, state) {
    const targetLang = this.manualLangOverride ? this.activeLang : (appMode === 'live' ? 'cs' : 'js');
    if (this.activeLang !== targetLang) {
      this._switchLang(targetLang);
    }

    let line = 0;
    let fileLabel = targetLang === 'cs' ? 'Station2Controller.cs' : 'app.js';

    if (targetLang === 'cs') {
      line = state?.sourceTrace?.line || 0;
      fileLabel = state?.sourceTrace?.file || 'Station2Controller.cs';
    } else {
      if (!this.sources.js) await this._fetchSource('js');
      line = this._findJsLineForStep(state?.activeStepId, state?.stepName);
    }

    if (this.lineBadge) {
      this.lineBadge.textContent = line > 0 ? `${fileLabel} : L${line}` : `${fileLabel} (待命)`;
    }

    if (!this.drawer || this.drawer.classList.contains('collapsed') || line <= 0) {
      return;
    }

    const ready = await this._ensureLoadedAndRendered(targetLang);
    if (!ready || this.lastHighlightedLine === line) return;

    const prev = this.codeView.querySelector('.code-line.active');
    if (prev) prev.classList.remove('active');

    const curr = this.codeView.querySelector(`.code-line[data-line="${line}"]`);
    if (curr) {
      curr.classList.add('active');
      curr.scrollIntoView({ block: 'center', behavior: 'smooth' });
      this.lastHighlightedLine = line;
    }
  }
}

window.addEventListener('DOMContentLoaded', () => {
  window.__station2App = new DigitalTwinApp();
});
