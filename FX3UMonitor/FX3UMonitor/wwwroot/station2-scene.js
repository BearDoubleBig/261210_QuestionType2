import * as THREE from 'three';
import { OrbitControls } from 'three/addons/controls/OrbitControls.js';

// X / Y bit indices matching Station2IoMap.cs
const X_A1_UP = 0;
const X_A0_DOWN = 1;
const X_B1_FEED = 2;
const X_B0_DISCHARGE = 3;
const X_C0_GRIP_OPEN = 4;
const X_PS1_VACUUM = 5;
const X_E1_MOTOR_FWD = 6;
const X_E0_MOTOR_REV = 7;
const X_S0_FEED = 8;
const X_S1_POSTURE = 9;
const X_S2_COLOR = 10;

const Y_A_UP = 0;
const Y_A_DOWN = 1;
const Y_B_TO_FEED = 2;
const Y_C_CLOSE = 3;
const Y_C_OPEN = 4;
const Y_D_VAC_SUCK = 5;
const Y_R1_FWD = 6;
const Y_R2_REV = 7;
const Y_D_VAC_BLOW = 8;

// === Authentic CAD Poster Layout (01 ~ 09) ===
// Long rectangular grooved baseplate (X: -4.2 .. +4.2, Z: -1.9 .. +1.9)
// Left zone: 04 Feed Station (front) & 05 Discharge+Chute (rear) under 03 Rotary Swing Arm
// Center zone: 02 Vertical Twin-Rod Slide (yellow carriage) + DC Motor + Red V-Gripper
// Mid-Right zone: 07 Twin-Bowl FRL + Light-Blue Solenoid Valve Manifold
// Far-Right zone: 06 Green Terminal Block + Green/Yellow Relay Module
const STATION_X = -2.25;
const FEED_Z = 0.72;
const DISCHARGE_Z = -0.78;
const ARM_PIVOT_Z = (FEED_Z + DISCHARGE_Z) * 0.5; // -0.03
const ARM_RADIUS = (FEED_Z - DISCHARGE_Z) * 0.5;  // 0.75

const NEST_TOP_Y = 1.18;
const PART_HEIGHT = 0.44;
const PART_RADIUS = 0.27;
const PART_CENTER_Y = NEST_TOP_Y + PART_HEIGHT * 0.5; // 1.40

// 02: Vertical Twin-Rod Slide (center, directly right of Feed Station)
const SLIDE_X = -0.58;
const SLIDE_Y_DOWN = PART_CENTER_Y; // 1.40
const SLIDE_Y_UP = 2.34;

// 03: Rotary Swing Arm Column (left-rear)
const ARM_COLUMN_X = -3.35;
const ARM_BEAM_X = -2.75;
const ARM_PIVOT_Y = 2.18;

// Camera presets (overview matches the isometric 3/4 poster perspective)
const CAMERA_PRESETS = {
  overview: { pos: [3.1, 4.5, 6.4], target: [0.05, 1.05, 0.0] },
  feed: { pos: [-4.1, 2.3, 3.1], target: [STATION_X, 1.35, FEED_Z] },
  gripper: { pos: [0.85, 2.35, 3.15], target: [-1.35, 1.68, FEED_Z] },
  top: { pos: [0.0, 8.2, 1.5], target: [0.0, 0.8, 0.0] }
};

function lerp(a, b, t) {
  return a + (b - a) * t;
}

export class Station2Scene {
  constructor(container) {
    this.container = container;
    this.clock = new THREE.Clock();

    this.scene = new THREE.Scene();
    this.scene.background = new THREE.Color(0x0b121c);
    this.scene.fog = new THREE.FogExp2(0x0b121c, 0.026);

    this.camera = new THREE.PerspectiveCamera(
      40,
      container.clientWidth / Math.max(container.clientHeight, 1),
      0.1,
      100
    );
    this.camera.position.set(...CAMERA_PRESETS.overview.pos);

    this.renderer = new THREE.WebGLRenderer({ antialias: true, powerPreference: 'high-performance' });
    this.renderer.setPixelRatio(Math.min(window.devicePixelRatio || 1, 2));
    this.renderer.setSize(container.clientWidth, container.clientHeight);
    this.renderer.shadowMap.enabled = true;
    this.renderer.shadowMap.type = THREE.PCFSoftShadowMap;
    this.renderer.toneMapping = THREE.ACESFilmicToneMapping;
    this.renderer.toneMappingExposure = 1.18;
    container.appendChild(this.renderer.domElement);

    this.controls = new OrbitControls(this.camera, this.renderer.domElement);
    this.controls.enableDamping = true;
    this.controls.dampingFactor = 0.07;
    this.controls.minDistance = 2.0;
    this.controls.maxDistance = 17;
    this.controls.maxPolarAngle = Math.PI * 0.485;
    this.controls.target.set(...CAMERA_PRESETS.overview.target);

    this.camAnim = null;

    // Actuator animated state
    this.anim = {
      slideY: SLIDE_Y_DOWN,
      targetSlideY: SLIDE_Y_DOWN,
      armAngle: 0, // 0 = rear Discharge (b0), +PI = front Feed (b1) swinging UP & OVER
      targetArmAngle: 0,
      jawGap: 0.44, // 0.44 = open (c0), 0.28 = clamped
      targetJawGap: 0.44,
      flipAngle: 0, // 0 = e0, PI = e1
      targetFlipAngle: 0,
      cupDropY: 0,
      targetCupDropY: 0
    };

    // Workpiece visual tracking
    this.partCarrier = 'none';
    this.lastKnownColor = 'none';
    this.lastKnownPosture = 'up';
    this.prevVacuumHeld = false;
    this.dischargeSlideAnim = null;

    this._initMaterials();
    this._initLightsAndFloor();
    this._buildMachine();
    this._buildWorkpieces();

    this._onResize = this._handleResize.bind(this);
    window.addEventListener('resize', this._onResize);

    this._animate = this._renderLoop.bind(this);
    this._rafId = requestAnimationFrame(this._animate);
  }

  _initMaterials() {
    this.mats = {
      // Metallic & structural
      aluminum: new THREE.MeshStandardMaterial({ color: 0xcbd5e1, metalness: 0.70, roughness: 0.32 }),
      aluminumLight: new THREE.MeshStandardMaterial({ color: 0xe2e8f0, metalness: 0.65, roughness: 0.30 }),
      aluminumDark: new THREE.MeshStandardMaterial({ color: 0x64748b, metalness: 0.68, roughness: 0.38 }),
      chrome: new THREE.MeshStandardMaterial({ color: 0xf1f5f9, metalness: 0.94, roughness: 0.12 }),
      darkSteel: new THREE.MeshStandardMaterial({ color: 0x2a3444, metalness: 0.58, roughness: 0.42 }),
      cableDuct: new THREE.MeshStandardMaterial({ color: 0x94a3b8, metalness: 0.18, roughness: 0.62 }),
      ductSlot: new THREE.MeshStandardMaterial({ color: 0x334155, metalness: 0.20, roughness: 0.70 }),

      // CAD Blueprint Signature Color-Coded Modules (01~09)
      baseTint: new THREE.MeshStandardMaterial({ color: 0xb8b2c8, metalness: 0.55, roughness: 0.36 }), // subtle anodized silver-lavender like 01
      cadRed: new THREE.MeshStandardMaterial({ color: 0xc81e2b, metalness: 0.50, roughness: 0.30 }),   // 03 arm & 02 gripper
      cadGreenBracket: new THREE.MeshStandardMaterial({ color: 0x2e8b57, metalness: 0.35, roughness: 0.38 }), // 03 rotary mount bracket
      cadYellowSlide: new THREE.MeshStandardMaterial({ color: 0xeab308, metalness: 0.32, roughness: 0.36 }),  // 02 vertical slide carriage
      cadValveBlue: new THREE.MeshStandardMaterial({ color: 0x38bdf8, metalness: 0.38, roughness: 0.32 }),    // 07 solenoid manifold
      cadTerminalGreen: new THREE.MeshStandardMaterial({ color: 0x65a30d, metalness: 0.18, roughness: 0.48 }),// 06 terminal & relay base
      cadRelayAmber: new THREE.MeshStandardMaterial({ color: 0xf59e0b, metalness: 0.15, roughness: 0.35, transparent: true, opacity: 0.90 }),
      airTubeBlue: new THREE.MeshStandardMaterial({ color: 0x0ea5e9, metalness: 0.15, roughness: 0.35 }),
      clearBowl: new THREE.MeshPhysicalMaterial({ color: 0xfef3c7, transparent: true, opacity: 0.52, roughness: 0.14, metalness: 0.05 }),
      clearTube: new THREE.MeshPhysicalMaterial({ color: 0xe0f2fe, transparent: true, opacity: 0.45, roughness: 0.12 }),
      rubber: new THREE.MeshStandardMaterial({ color: 0x18181b, metalness: 0.05, roughness: 0.85 }),
      brass: new THREE.MeshStandardMaterial({ color: 0xd4a348, metalness: 0.85, roughness: 0.25 }),

      // Workpieces (09)
      redWorkpiece: new THREE.MeshStandardMaterial({ color: 0xdc2626, metalness: 0.30, roughness: 0.34 }),
      redWorkpieceInner: new THREE.MeshStandardMaterial({ color: 0x7f1d1d, metalness: 0.20, roughness: 0.52 }),
      blackWorkpiece: new THREE.MeshStandardMaterial({ color: 0x1e2430, metalness: 0.42, roughness: 0.30 }),
      blackWorkpieceInner: new THREE.MeshStandardMaterial({ color: 0x090d14, metalness: 0.25, roughness: 0.58 }),
      rimRed: new THREE.MeshStandardMaterial({ color: 0xfca5a5, metalness: 0.35, roughness: 0.25 }),
      rimBlack: new THREE.MeshStandardMaterial({ color: 0x94a3b8, metalness: 0.55, roughness: 0.25 }),
      vacuumGlow: new THREE.MeshBasicMaterial({ color: 0x38bdf8, transparent: true, opacity: 0.0 })
    };

    const makeLedMat = (onHex, offHex = 0x1e293b) => {
      const m = new THREE.MeshStandardMaterial({
        color: offHex,
        emissive: onHex,
        emissiveIntensity: 0.08,
        roughness: 0.25
      });
      m.userData = { onColor: onHex, offColor: offHex };
      return m;
    };

    this.leds = {
      s0: makeLedMat(0x22c55e),
      s1: makeLedMat(0x38bdf8),
      s2: makeLedMat(0xf43f5e),
      a1: makeLedMat(0x22c55e),
      a0: makeLedMat(0x22c55e),
      b1: makeLedMat(0x22c55e),
      b0: makeLedMat(0x22c55e),
      c0: makeLedMat(0x22c55e),
      ps1: makeLedMat(0x38bdf8),
      e1: makeLedMat(0x22c55e),
      e0: makeLedMat(0x22c55e)
    };

    this.towerMats = {
      rl: new THREE.MeshStandardMaterial({ color: 0xef4444, emissive: 0xef4444, emissiveIntensity: 0.06, roughness: 0.2 }),
      yl: new THREE.MeshStandardMaterial({ color: 0xf59e0b, emissive: 0xf59e0b, emissiveIntensity: 0.06, roughness: 0.2 }),
      gl: new THREE.MeshStandardMaterial({ color: 0x22c55e, emissive: 0x22c55e, emissiveIntensity: 0.06, roughness: 0.2 })
    };
  }

  _initLightsAndFloor() {
    const hemi = new THREE.HemisphereLight(0xf1f5f9, 0x1e293b, 0.92);
    this.scene.add(hemi);

    const key = new THREE.DirectionalLight(0xffffff, 1.45);
    key.position.set(5.5, 9.5, 6.2);
    key.castShadow = true;
    key.shadow.mapSize.set(2048, 2048);
    key.shadow.camera.near = 1;
    key.shadow.camera.far = 26;
    const d = 6.8;
    key.shadow.camera.left = -d;
    key.shadow.camera.right = d;
    key.shadow.camera.top = d;
    key.shadow.camera.bottom = -d;
    key.shadow.bias = -0.0005;
    this.scene.add(key);

    const rim = new THREE.DirectionalLight(0x93c5fd, 0.65);
    rim.position.set(-6.5, 5.2, -5.0);
    this.scene.add(rim);

    const floor = new THREE.Mesh(
      new THREE.PlaneGeometry(36, 36),
      new THREE.MeshStandardMaterial({ color: 0x0f172a, roughness: 0.88, metalness: 0.12 })
    );
    floor.rotation.x = -Math.PI / 2;
    floor.position.y = -0.42;
    floor.receiveShadow = true;
    this.scene.add(floor);

    const grid = new THREE.GridHelper(30, 30, 0x1e3a5f, 0x172436);
    grid.position.y = -0.415;
    this.scene.add(grid);
  }

  _buildMachine() {
    this.machineRoot = new THREE.Group();
    this.scene.add(this.machineRoot);

    this._buildBaseplateAndCableDucts();        // 01 & 08
    this._buildFeedStation();                    // 04
    this._buildDischargeStationAndChute();       // 05
    this._buildVerticalSlideAndGripperModule();  // 02
    this._buildRotaryBeltSwingArmModule();       // 03
    this._buildPneumaticZone();                  // 07
    this._buildTerminalAndRelayZone();           // 06
    this._buildSignalTowerAndEmsBox();           // Status tower & EMS
  }

  _buildBaseplateAndCableDucts() {
    // 01: Long rectangular T-slot grooved baseplate (8.4 x 3.8)
    const tableW = 8.4;
    const tableD = 3.8;
    const tableH = 0.24;

    const plate = new THREE.Mesh(
      new THREE.BoxGeometry(tableW, tableH, tableD),
      this.mats.baseTint
    );
    plate.position.set(0, -tableH * 0.5, 0);
    plate.receiveShadow = true;
    plate.castShadow = true;
    this.machineRoot.add(plate);

    // Parallel T-slot grooves running full length along X
    const grooveCount = 9;
    for (let i = 0; i < grooveCount; i++) {
      const z = -1.48 + (i * 2.96) / (grooveCount - 1);
      const groove = new THREE.Mesh(
        new THREE.BoxGeometry(tableW - 0.18, 0.015, 0.042),
        this.mats.darkSteel
      );
      groove.position.set(0, 0.002, z);
      this.machineRoot.add(groove);
    }

    const subFrame = new THREE.Mesh(
      new THREE.BoxGeometry(tableW - 0.16, 0.18, tableD - 0.16),
      this.mats.aluminumDark
    );
    subFrame.position.set(0, -tableH - 0.09, 0);
    this.machineRoot.add(subFrame);

    // 08: Perimeter & bay-divider gray slotted cable ducts (配線槽) matching poster layout
    const addSlottedDuct = (len, isAlongX, x, z) => {
      const h = 0.22;
      const t = 0.18;
      const g = new THREE.Group();
      g.position.set(x, h * 0.5, z);

      const body = new THREE.Mesh(
        new THREE.BoxGeometry(isAlongX ? len : t, h, isAlongX ? t : len),
        this.mats.cableDuct
      );
      body.castShadow = true;
      body.receiveShadow = true;
      g.add(body);

      // Slotted comb teeth detail along top/sides
      const teeth = Math.max(3, Math.floor(len / 0.22));
      for (let i = 0; i < teeth; i++) {
        const offset = -len * 0.5 + 0.12 + (i * (len - 0.24)) / Math.max(teeth - 1, 1);
        const slot = new THREE.Mesh(
          new THREE.BoxGeometry(isAlongX ? 0.05 : t + 0.01, h * 0.68, isAlongX ? t + 0.01 : 0.05),
          this.mats.ductSlot
        );
        slot.position.set(isAlongX ? offset : 0, 0.02, isAlongX ? 0 : offset);
        g.add(slot);
      }

      this.machineRoot.add(g);
    };

    // Front, back, right outer perimeter ducts + internal bay dividers
    addSlottedDuct(8.16, true, 0, 1.78);       // Front duct
    addSlottedDuct(8.16, true, 0, -1.78);      // Rear duct
    addSlottedDuct(3.38, false, 4.08, 0);      // Far-right duct
    addSlottedDuct(3.38, false, 2.28, 0);      // Divider between 07 Pneumatic & 06 Terminal/Relay
    addSlottedDuct(1.60, true, 3.18, 0.02);    // Mid divider between 06 Terminal (front) & Relay (rear)
  }

  _buildFeedStation() {
    // 04: 進料座 (Left-Front: X = STATION_X, Z = FEED_Z)
    const feed = new THREE.Group();
    feed.position.set(STATION_X, 0, FEED_Z);
    this.machineRoot.add(feed);

    const baseFlange = new THREE.Mesh(new THREE.BoxGeometry(0.84, 0.08, 0.84), this.mats.aluminum);
    baseFlange.position.y = 0.04;
    baseFlange.receiveShadow = true;
    feed.add(baseFlange);

    const pedestal = new THREE.Mesh(new THREE.BoxGeometry(0.42, 0.76, 0.42), this.mats.aluminum);
    pedestal.position.y = 0.46;
    pedestal.castShadow = true;
    feed.add(pedestal);

    // Cylindrical silver aluminum feed cup holder (top at NEST_TOP_Y = 1.18)
    const nestCup = new THREE.Mesh(
      new THREE.CylinderGeometry(0.38, 0.38, 0.34, 32),
      this.mats.aluminumLight
    );
    nestCup.position.y = NEST_TOP_Y - 0.17;
    nestCup.castShadow = true;
    nestCup.receiveShadow = true;
    feed.add(nestCup);

    const nestRing = new THREE.Mesh(
      new THREE.TorusGeometry(0.32, 0.028, 12, 32),
      this.mats.aluminumDark
    );
    nestRing.rotation.x = Math.PI / 2;
    nestRing.position.y = NEST_TOP_Y;
    feed.add(nestRing);

    // s0 (進料感測器) & s1 (姿勢感測器) mounted underneath the feed nest
    const s0Body = new THREE.Mesh(new THREE.CylinderGeometry(0.05, 0.05, 0.24, 14), this.mats.brass);
    s0Body.position.set(-0.12, 0.78, 0.06);
    feed.add(s0Body);
    const s0Led = new THREE.Mesh(new THREE.SphereGeometry(0.045, 12, 12), this.leds.s0);
    s0Led.position.set(-0.20, 0.78, 0.16);
    feed.add(s0Led);

    const s1Body = new THREE.Mesh(new THREE.CylinderGeometry(0.05, 0.05, 0.24, 14), this.mats.brass);
    s1Body.position.set(0.12, 0.78, 0.06);
    feed.add(s1Body);
    const s1Led = new THREE.Mesh(new THREE.SphereGeometry(0.045, 12, 12), this.leds.s1);
    s1Led.position.set(0.20, 0.78, 0.16);
    feed.add(s1Led);

    // s2 (顏色感測器) on left bracket pointing horizontally (+X) at workpiece
    const s2Post = new THREE.Mesh(new THREE.BoxGeometry(0.055, 0.50, 0.28), this.mats.aluminumDark);
    s2Post.position.set(-0.56, 1.30, 0);
    feed.add(s2Post);

    const s2Arm = new THREE.Mesh(new THREE.BoxGeometry(0.28, 0.055, 0.26), this.mats.aluminumDark);
    s2Arm.position.set(-0.42, 1.06, 0);
    feed.add(s2Arm);

    const s2Barrel = new THREE.Mesh(new THREE.CylinderGeometry(0.052, 0.052, 0.30, 14), this.mats.chrome);
    s2Barrel.rotation.z = Math.PI / 2;
    s2Barrel.position.set(-0.52, PART_CENTER_Y, 0);
    feed.add(s2Barrel);

    const s2Led = new THREE.Mesh(new THREE.SphereGeometry(0.048, 12, 12), this.leds.s2);
    s2Led.position.set(-0.68, PART_CENTER_Y + 0.05, 0);
    feed.add(s2Led);

    // Side mini terminal strip on Feed Station (like 04 inset in poster)
    const miniTerm = new THREE.Mesh(new THREE.BoxGeometry(0.18, 0.52, 0.18), this.mats.darkSteel);
    miniTerm.position.set(-0.34, 0.34, 0.26);
    feed.add(miniTerm);
  }

  _buildDischargeStationAndChute() {
    // 05: 出料座及斜坡 (Left-Rear directly behind Feed Station)
    const dis = new THREE.Group();
    dis.position.set(STATION_X, 0, DISCHARGE_Z);
    this.machineRoot.add(dis);

    // Support legs on sides so center beneath the discharge ring is open for workpiece drop
    const foot = new THREE.Mesh(new THREE.BoxGeometry(0.84, 0.08, 0.84), this.mats.aluminum);
    foot.position.y = 0.04;
    dis.add(foot);

    [-0.36, 0.36].forEach((zOff) => {
      const sideLeg = new THREE.Mesh(new THREE.BoxGeometry(0.16, 0.84, 0.10), this.mats.aluminum);
      sideLeg.position.set(-0.22, 0.46, zOff);
      sideLeg.castShadow = true;
      dis.add(sideLeg);
    });

    // Hollow ring mounting flange (open center so workpiece drops straight onto the chute)
    const ringFlange = new THREE.Mesh(
      new THREE.TorusGeometry(0.41, 0.055, 10, 32),
      this.mats.aluminumLight
    );
    ringFlange.rotation.x = Math.PI / 2;
    ringFlange.position.y = 0.88;
    dis.add(ringFlange);

    // Cylindrical hollow discharge receiver ring (top at NEST_TOP_Y = 1.18)
    const cupOuter = new THREE.Mesh(
      new THREE.CylinderGeometry(0.38, 0.38, 0.30, 32, 1, true),
      this.mats.aluminumLight
    );
    cupOuter.position.y = NEST_TOP_Y - 0.15;
    cupOuter.castShadow = true;
    dis.add(cupOuter);

    const cupRim = new THREE.Mesh(
      new THREE.TorusGeometry(0.36, 0.032, 12, 32),
      this.mats.aluminum
    );
    cupRim.rotation.x = Math.PI / 2;
    cupRim.position.y = NEST_TOP_Y - 0.01;
    dis.add(cupRim);

    // Slanted stainless steel discharge ramp (斜坡道) catching directly below the hollow ring
    const chuteGroup = new THREE.Group();
    chuteGroup.position.set(0.42, 0.62, -0.04);
    chuteGroup.rotation.z = -0.26;
    dis.add(chuteGroup);

    const chuteFloor = new THREE.Mesh(new THREE.BoxGeometry(1.26, 0.04, 0.60), this.mats.chrome);
    chuteFloor.receiveShadow = true;
    chuteFloor.castShadow = true;
    chuteGroup.add(chuteFloor);

    const wallF = new THREE.Mesh(new THREE.BoxGeometry(1.26, 0.13, 0.035), this.mats.chrome);
    wallF.position.set(0, 0.075, 0.28);
    chuteGroup.add(wallF);

    const wallB = new THREE.Mesh(new THREE.BoxGeometry(1.26, 0.13, 0.035), this.mats.chrome);
    wallB.position.set(0, 0.075, -0.28);
    chuteGroup.add(wallB);

    // Bottom end-stopper lip so discharged workpiece rests cleanly at the bottom of the ramp
    const endStop = new THREE.Mesh(new THREE.BoxGeometry(0.04, 0.14, 0.60), this.mats.aluminumDark);
    endStop.position.set(0.61, 0.08, 0);
    chuteGroup.add(endStop);
  }

  _buildVerticalSlideAndGripperModule() {
    // 02: 垂直導桿滑台與旋轉夾爪機構模組 (Center of baseplate: X = SLIDE_X, Z = FEED_Z)
    // Matches the iconic tall silver column + YELLOW vertical slide carriage + dark gray DC motor + RED V-gripper!
    const mod = new THREE.Group();
    mod.position.set(SLIDE_X, 0, FEED_Z);
    this.machineRoot.add(mod);

    const base = new THREE.Mesh(new THREE.BoxGeometry(0.84, 0.10, 0.92), this.mats.aluminum);
    base.position.set(0.18, 0.05, 0);
    base.receiveShadow = true;
    mod.add(base);

    // Tall grooved silver extrusion column (like 02 in poster)
    const column = new THREE.Mesh(new THREE.BoxGeometry(0.46, 3.05, 0.58), this.mats.aluminum);
    column.position.set(0.28, 1.58, 0);
    column.castShadow = true;
    mod.add(column);

    // Top black end-cap
    const topCap = new THREE.Mesh(new THREE.BoxGeometry(0.52, 0.14, 0.66), this.mats.darkSteel);
    topCap.position.set(0.20, 3.12, 0);
    mod.add(topCap);

    // Twin chrome vertical guide rods
    [-0.20, 0.20].forEach((zOff) => {
      const rod = new THREE.Mesh(new THREE.CylinderGeometry(0.055, 0.055, 2.95, 18), this.mats.chrome);
      rod.position.set(-0.02, 1.56, zOff);
      rod.castShadow = true;
      mod.add(rod);
    });

    // Limit LEDs a1 (X0 top) & a0 (X1 bottom)
    const a1Led = new THREE.Mesh(new THREE.SphereGeometry(0.05, 12, 12), this.leds.a1);
    a1Led.position.set(0.04, SLIDE_Y_UP + 0.10, 0.36);
    mod.add(a1Led);

    const a0Led = new THREE.Mesh(new THREE.SphereGeometry(0.05, 12, 12), this.leds.a0);
    a0Led.position.set(0.04, SLIDE_Y_DOWN - 0.10, 0.36);
    mod.add(a0Led);

    // === Moving Vertical Carriage (YELLOW per 02 CAD blueprint!) ===
    this.slideGroup = new THREE.Group();
    this.slideGroup.position.set(0, this.anim.slideY, 0);
    mod.add(this.slideGroup);

    const yellowCarriage = new THREE.Mesh(new THREE.BoxGeometry(0.32, 0.72, 0.76), this.mats.cadYellowSlide);
    yellowCarriage.position.set(-0.06, 0, 0);
    yellowCarriage.castShadow = true;
    this.slideGroup.add(yellowCarriage);

    // Yellow horizontal support arm extending toward Feed Station
    const yellowArm = new THREE.Mesh(new THREE.BoxGeometry(0.62, 0.28, 0.28), this.mats.cadYellowSlide);
    yellowArm.position.set(-0.48, 0, 0);
    yellowArm.castShadow = true;
    this.slideGroup.add(yellowArm);

    // Dark gray cylindrical DC Flip Motor mounted prominently on front/side of carriage (like 02!)
    const motorHousing = new THREE.Mesh(
      new THREE.CylinderGeometry(0.20, 0.20, 0.68, 24),
      this.mats.darkSteel
    );
    motorHousing.rotation.z = Math.PI / 2;
    motorHousing.position.set(-0.42, 0, 0.26);
    motorHousing.castShadow = true;
    this.slideGroup.add(motorHousing);

    // e1 (X6) & e0 (X7) limit LEDs
    const e1Led = new THREE.Mesh(new THREE.SphereGeometry(0.048, 12, 12), this.leds.e1);
    e1Led.position.set(-0.42, 0.24, 0.36);
    this.slideGroup.add(e1Led);

    const e0Led = new THREE.Mesh(new THREE.SphereGeometry(0.048, 12, 12), this.leds.e0);
    e0Led.position.set(-0.42, -0.24, 0.36);
    this.slideGroup.add(e0Led);

    // === 180° Flip Pivot centered at Feed Station Workpiece (world X = STATION_X) ===
    const reachX = STATION_X - SLIDE_X; // -1.67
    this.flipPivot = new THREE.Group();
    this.flipPivot.position.set(reachX, 0, 0);
    this.slideGroup.add(this.flipPivot);

    const shaft = new THREE.Mesh(new THREE.CylinderGeometry(0.068, 0.068, 0.44, 18), this.mats.chrome);
    shaft.rotation.z = Math.PI / 2;
    shaft.position.set(1.06, 0, 0);
    this.flipPivot.add(shaft);

    // Signature RED mounting flange & gripper bracket (02)
    const redFlange = new THREE.Mesh(new THREE.BoxGeometry(0.12, 0.42, 0.48), this.mats.cadRed);
    redFlange.position.set(0.84, 0, 0);
    redFlange.castShadow = true;
    this.flipPivot.add(redFlange);

    const gripBody = new THREE.Mesh(new THREE.BoxGeometry(0.38, 0.24, 0.56), this.mats.aluminumLight);
    gripBody.position.set(0.58, 0, 0);
    gripBody.castShadow = true;
    this.flipPivot.add(gripBody);

    const c0Led = new THREE.Mesh(new THREE.SphereGeometry(0.044, 12, 12), this.leds.c0);
    c0Led.position.set(0.58, 0.15, 0.16);
    this.flipPivot.add(c0Led);

    // Signature RED V-notched gripper jaws straddling the workpiece along ±Z
    const buildRedVJaw = (side) => {
      const jaw = new THREE.Group();
      const finger = new THREE.Mesh(new THREE.BoxGeometry(0.58, 0.13, 0.09), this.mats.cadRed);
      finger.position.set(0.14, 0, side * 0.045);
      finger.castShadow = true;
      jaw.add(finger);

      const tipRear = new THREE.Mesh(new THREE.BoxGeometry(0.20, 0.14, 0.065), this.mats.cadRed);
      tipRear.position.set(0.05, 0, -side * 0.01);
      tipRear.rotation.y = side * 0.42;
      jaw.add(tipRear);

      const tipFront = new THREE.Mesh(new THREE.BoxGeometry(0.20, 0.14, 0.065), this.mats.cadRed);
      tipFront.position.set(-0.07, 0, -side * 0.01);
      tipFront.rotation.y = -side * 0.42;
      jaw.add(tipFront);
      return jaw;
    };

    this.frontJaw = buildRedVJaw(1);
    this.backJaw = buildRedVJaw(-1);
    this.frontJaw.position.z = this.anim.jawGap;
    this.backJaw.position.z = -this.anim.jawGap;
    this.flipPivot.add(this.frontJaw);
    this.flipPivot.add(this.backJaw);
  }

  _buildRotaryBeltSwingArmModule() {
    // 03: 迴轉缸旋臂真空吸盤機構模組 (Left-Rear: tall column + GREEN bracket + RED rotary cyl + RED belt swing arm)
    const mod = new THREE.Group();
    mod.position.set(ARM_COLUMN_X, 0, ARM_PIVOT_Z);
    this.machineRoot.add(mod);

    const colBase = new THREE.Mesh(new THREE.BoxGeometry(0.68, 0.10, 0.68), this.mats.aluminum);
    colBase.position.y = 0.05;
    mod.add(colBase);

    const col = new THREE.Mesh(new THREE.BoxGeometry(0.36, 3.25, 0.42), this.mats.aluminumLight);
    col.position.y = 1.68;
    col.castShadow = true;
    mod.add(col);

    // Signature GREEN rotary actuator mounting bracket (03 in poster!)
    const greenBracket = new THREE.Mesh(new THREE.BoxGeometry(0.54, 0.56, 0.72), this.mats.cadGreenBracket);
    greenBracket.position.set(0.24, ARM_PIVOT_Y, 0);
    greenBracket.castShadow = true;
    mod.add(greenBracket);

    // RED cylindrical rotary housing protruding out to left/back (03 in poster!)
    const redCyl = new THREE.Mesh(
      new THREE.CylinderGeometry(0.22, 0.22, 0.62, 26),
      this.mats.cadRed
    );
    redCyl.rotation.z = Math.PI / 2;
    redCyl.position.set(-0.34, ARM_PIVOT_Y, -0.06);
    redCyl.castShadow = true;
    mod.add(redCyl);

    // b0 (X3 Discharge) & b1 (X2 Feed) limit LEDs
    const b0Led = new THREE.Mesh(new THREE.SphereGeometry(0.05, 12, 12), this.leds.b0);
    b0Led.position.set(0.24, ARM_PIVOT_Y + 0.32, -0.22);
    mod.add(b0Led);

    const b1Led = new THREE.Mesh(new THREE.SphereGeometry(0.05, 12, 12), this.leds.b1);
    b1Led.position.set(0.24, ARM_PIVOT_Y + 0.32, 0.22);
    mod.add(b1Led);

    // === Vertical-Plane 180° Belt-Driven Swing Arm Pivot (rotates around X!) ===
    this.armPivot = new THREE.Group();
    this.armPivot.position.set(ARM_BEAM_X, ARM_PIVOT_Y, ARM_PIVOT_Z);
    this.machineRoot.add(this.armPivot);

    const axle = new THREE.Mesh(new THREE.CylinderGeometry(0.11, 0.11, 0.46, 18), this.mats.chrome);
    axle.rotation.z = Math.PI / 2;
    axle.position.set(-0.18, 0, 0);
    this.armPivot.add(axle);

    // Signature RED belt-housing swing arm extending along -Z to -ARM_RADIUS (-0.75)
    const redArm = new THREE.Mesh(
      new THREE.BoxGeometry(0.20, 0.30, ARM_RADIUS + 0.32),
      this.mats.cadRed
    );
    redArm.position.set(0, 0, -ARM_RADIUS * 0.5);
    redArm.castShadow = true;
    this.armPivot.add(redArm);

    const beltPlate = new THREE.Mesh(
      new THREE.BoxGeometry(0.04, 0.18, ARM_RADIUS + 0.16),
      this.mats.aluminumDark
    );
    beltPlate.position.set(0.11, 0, -ARM_RADIUS * 0.5);
    this.armPivot.add(beltPlate);

    // === Counter-Rotating Suction Head Group (ALWAYS VERTICAL via -armAngle!) ===
    this.suctionHeadGroup = new THREE.Group();
    this.suctionHeadGroup.position.set(0, 0, -ARM_RADIUS);
    this.armPivot.add(this.suctionHeadGroup);

    const offsetX = STATION_X - ARM_BEAM_X; // +0.50
    const tipBarrel = new THREE.Mesh(
      new THREE.CylinderGeometry(0.12, 0.12, offsetX + 0.14, 18),
      this.mats.cadRed
    );
    tipBarrel.rotation.z = Math.PI / 2;
    tipBarrel.position.set(offsetX * 0.5, 0, 0);
    tipBarrel.castShadow = true;
    this.suctionHeadGroup.add(tipBarrel);

    const cupMount = new THREE.Mesh(new THREE.BoxGeometry(0.28, 0.20, 0.28), this.mats.cadRed);
    cupMount.position.set(offsetX, 0, 0);
    cupMount.castShadow = true;
    this.suctionHeadGroup.add(cupMount);

    const ps1Led = new THREE.Mesh(new THREE.SphereGeometry(0.05, 12, 12), this.leds.ps1);
    ps1Led.position.set(offsetX, 0.14, 0);
    this.suctionHeadGroup.add(ps1Led);

    const hose = new THREE.Mesh(new THREE.CylinderGeometry(0.03, 0.03, 0.55, 12), this.mats.clearTube);
    hose.position.set(offsetX, 0.36, 0);
    this.suctionHeadGroup.add(hose);

    // Vertical drop rod + rubber vacuum suction cup (tip lands right at NEST_TOP_Y + PART_HEIGHT = 1.62)
    // ARM_PIVOT_Y (2.18) - 0.10 - 0.46 = 1.62!
    this.suctionCupGroup = new THREE.Group();
    this.suctionCupGroup.position.set(offsetX, -0.10, 0);
    this.suctionHeadGroup.add(this.suctionCupGroup);

    const dropRod = new THREE.Mesh(new THREE.CylinderGeometry(0.038, 0.038, 0.36, 14), this.mats.chrome);
    dropRod.position.y = -0.18;
    this.suctionCupGroup.add(dropRod);

    const cupCone = new THREE.Mesh(new THREE.CylinderGeometry(0.055, 0.15, 0.12, 24), this.mats.rubber);
    cupCone.position.y = -0.40;
    cupCone.castShadow = true;
    this.suctionCupGroup.add(cupCone);

    const glowRing = new THREE.Mesh(new THREE.TorusGeometry(0.14, 0.022, 10, 24), this.mats.vacuumGlow);
    glowRing.rotation.x = Math.PI / 2;
    glowRing.position.y = -0.46;
    this.suctionCupGroup.add(glowRing);
  }

  _buildPneumaticZone() {
    // 07: 電磁閥組、氣源調理組 (Mid-Right Bay: X = +0.55 .. +2.10, matching poster!)
    // Twin-bowl FRL Air Preparation Unit standing upright on silver post
    const frl = new THREE.Group();
    frl.position.set(0.68, 0, 0.72);
    this.machineRoot.add(frl);

    const frlPost = new THREE.Mesh(new THREE.BoxGeometry(0.24, 1.05, 0.18), this.mats.aluminumLight);
    frlPost.position.set(0, 0.525, -0.18);
    frlPost.castShadow = true;
    frl.add(frlPost);

    // Twin filter & lubricator clear/amber bowls
    [-0.17, 0.17].forEach((xOff) => {
      const bowl = new THREE.Mesh(new THREE.CylinderGeometry(0.12, 0.10, 0.36, 18), this.mats.clearBowl);
      bowl.position.set(xOff, 0.66, 0.04);
      frl.add(bowl);

      const cap = new THREE.Mesh(new THREE.BoxGeometry(0.24, 0.20, 0.24), this.mats.darkSteel);
      cap.position.set(xOff, 0.94, 0.04);
      frl.add(cap);

      const knob = new THREE.Mesh(new THREE.CylinderGeometry(0.08, 0.09, 0.16, 16), this.mats.rubber);
      knob.position.set(xOff, 1.12, 0.04);
      frl.add(knob);
    });

    // Pressure gauge on front
    const gauge = new THREE.Mesh(new THREE.CylinderGeometry(0.11, 0.11, 0.06, 20), this.mats.aluminumLight);
    gauge.rotation.x = Math.PI / 2;
    gauge.position.set(-0.17, 0.94, 0.18);
    frl.add(gauge);

    // Light-Blue Solenoid Valve Manifold (電磁閥組, matching 07 blue manifold in poster!)
    const mani = new THREE.Group();
    mani.position.set(1.48, 0.16, -0.35);
    this.machineRoot.add(mani);

    const maniBase = new THREE.Mesh(new THREE.BoxGeometry(1.12, 0.22, 1.15), this.mats.cadValveBlue);
    maniBase.castShadow = true;
    maniBase.receiveShadow = true;
    mani.add(maniBase);

    for (let i = 0; i < 5; i++) {
      const valve = new THREE.Mesh(new THREE.BoxGeometry(0.16, 0.24, 0.56), this.mats.cadValveBlue);
      valve.position.set(-0.40 + i * 0.20, 0.22, -0.10);
      mani.add(valve);

      const coil = new THREE.Mesh(new THREE.BoxGeometry(0.14, 0.18, 0.22), this.mats.darkSteel);
      coil.position.set(-0.40 + i * 0.20, 0.26, 0.28);
      mani.add(coil);
    }

    // Blue PU pneumatic air lines connecting 07 manifold to 02 slide and 03 rotary actuator
    const addTube = (points) => {
      const curve = new THREE.CatmullRomCurve3(points.map((p) => new THREE.Vector3(...p)));
      const mesh = new THREE.Mesh(new THREE.TubeGeometry(curve, 24, 0.024, 8, false), this.mats.airTubeBlue);
      this.machineRoot.add(mesh);
    };
    addTube([
      [1.25, 0.38, -0.2],
      [0.45, 0.95, 0.35],
      [-0.35, 1.45, 0.72]
    ]);
    addTube([
      [1.15, 0.38, -0.65],
      [-0.45, 0.85, -1.42],
      [-2.15, 1.55, -1.05],
      [-3.05, 2.12, -0.25]
    ]);
  }

  _buildTerminalAndRelayZone() {
    // 06: 端子台、繼電器模組 (Far-Right Bay: X = +2.55 .. +3.85, matching poster!)
    // Front-Right: Green DIN-rail Terminal Block (端子台)
    const termGroup = new THREE.Group();
    termGroup.position.set(3.18, 0.14, 0.92);
    this.machineRoot.add(termGroup);

    const termBody = new THREE.Mesh(new THREE.BoxGeometry(1.18, 0.24, 0.52), this.mats.cadTerminalGreen);
    termBody.castShadow = true;
    termGroup.add(termBody);

    for (let i = 0; i < 10; i++) {
      const divider = new THREE.Mesh(new THREE.BoxGeometry(0.025, 0.27, 0.54), this.mats.darkSteel);
      divider.position.set(-0.50 + i * 0.11, 0.01, 0);
      termGroup.add(divider);
    }

    // Rear-Right: Green Relay Module Base with Twin Yellow/Amber Relays (繼電器模組)
    const relayGroup = new THREE.Group();
    relayGroup.position.set(3.18, 0.12, -0.88);
    this.machineRoot.add(relayGroup);

    const relayBase = new THREE.Mesh(new THREE.BoxGeometry(0.92, 0.18, 0.62), this.mats.cadTerminalGreen);
    relayBase.castShadow = true;
    relayGroup.add(relayBase);

    [-0.22, 0.22].forEach((xOff) => {
      const relayCube = new THREE.Mesh(new THREE.BoxGeometry(0.32, 0.34, 0.32), this.mats.cadRelayAmber);
      relayCube.position.set(xOff, 0.25, 0);
      relayCube.castShadow = true;
      relayGroup.add(relayCube);
    });
  }

  _buildSignalTowerAndEmsBox() {
    // 3-Color Signal Tower (RL / YL / GL) at rear-left/center-back edge
    const tower = new THREE.Group();
    tower.position.set(2.15, 0, -1.45);
    this.machineRoot.add(tower);

    const tBase = new THREE.Mesh(new THREE.CylinderGeometry(0.16, 0.20, 0.12, 20), this.mats.darkSteel);
    tBase.position.y = 0.06;
    tower.add(tBase);

    const pole = new THREE.Mesh(new THREE.CylinderGeometry(0.048, 0.048, 1.45, 16), this.mats.chrome);
    pole.position.y = 0.84;
    pole.castShadow = true;
    tower.add(pole);

    const glLens = new THREE.Mesh(new THREE.CylinderGeometry(0.14, 0.14, 0.26, 24), this.towerMats.gl);
    glLens.position.y = 1.68;
    tower.add(glLens);

    const ylLens = new THREE.Mesh(new THREE.CylinderGeometry(0.14, 0.14, 0.26, 24), this.towerMats.yl);
    ylLens.position.y = 1.96;
    tower.add(ylLens);

    const rlLens = new THREE.Mesh(new THREE.CylinderGeometry(0.14, 0.14, 0.26, 24), this.towerMats.rl);
    rlLens.position.y = 2.24;
    tower.add(rlLens);

    const cap = new THREE.Mesh(new THREE.CylinderGeometry(0.14, 0.15, 0.08, 24), this.mats.darkSteel);
    cap.position.y = 2.40;
    tower.add(cap);

    this.towerLight = new THREE.PointLight(0x22c55e, 1.1, 4.8);
    this.towerLight.position.set(0, 2.0, 0);
    tower.add(this.towerLight);

    // Compact Front-Center-Right EMS Box
    const emsBox = new THREE.Group();
    emsBox.position.set(1.65, 0, 1.38);
    this.machineRoot.add(emsBox);

    const box = new THREE.Mesh(new THREE.BoxGeometry(0.48, 0.28, 0.42), this.mats.cadYellowSlide);
    box.position.y = 0.14;
    box.castShadow = true;
    emsBox.add(box);

    const emsStem = new THREE.Mesh(new THREE.CylinderGeometry(0.05, 0.05, 0.08, 16), this.mats.chrome);
    emsStem.position.y = 0.32;
    emsBox.add(emsStem);

    this.emsCap = new THREE.Mesh(new THREE.CylinderGeometry(0.14, 0.12, 0.08, 24), this.mats.redWorkpiece);
    this.emsCap.position.y = 0.38;
    this.emsCap.castShadow = true;
    emsBox.add(this.emsCap);
  }

  _createWorkpieceMesh(color) {
    // 09: Red & Black hollow cylindrical cups
    const group = new THREE.Group();
    const isRed = color === 'red';
    const outerMat = isRed ? this.mats.redWorkpiece : this.mats.blackWorkpiece;
    const innerMat = isRed ? this.mats.redWorkpieceInner : this.mats.blackWorkpieceInner;
    const rimMat = isRed ? this.mats.rimRed : this.mats.rimBlack;

    const rOut = PART_RADIUS;
    const rIn = PART_RADIUS * 0.72;
    const hHalf = PART_HEIGHT * 0.5;
    const bottomThick = 0.08;

    const outerPts = [
      new THREE.Vector2(0.001, -hHalf),
      new THREE.Vector2(rOut - 0.015, -hHalf),
      new THREE.Vector2(rOut, -hHalf + 0.015),
      new THREE.Vector2(rOut, hHalf - 0.015),
      new THREE.Vector2(rOut - 0.015, hHalf),
      new THREE.Vector2(rIn + 0.015, hHalf)
    ];
    const outerMesh = new THREE.Mesh(new THREE.LatheGeometry(outerPts, 36), outerMat);
    outerMesh.castShadow = true;
    outerMesh.receiveShadow = true;
    group.add(outerMesh);

    const innerPts = [
      new THREE.Vector2(rIn + 0.015, hHalf),
      new THREE.Vector2(rIn, hHalf - 0.015),
      new THREE.Vector2(rIn, -hHalf + bottomThick),
      new THREE.Vector2(0.001, -hHalf + bottomThick)
    ];
    const innerMesh = new THREE.Mesh(new THREE.LatheGeometry(innerPts, 36), innerMat);
    innerMesh.receiveShadow = true;
    group.add(innerMesh);

    const rimRing = new THREE.Mesh(
      new THREE.TorusGeometry((rOut + rIn) * 0.5, 0.02, 10, 36),
      rimMat
    );
    rimRing.rotation.x = Math.PI / 2;
    rimRing.position.y = hHalf - 0.004;
    group.add(rimRing);

    return group;
  }

  _buildWorkpieces() {
    this.activePart = {
      red: this._createWorkpieceMesh('red'),
      black: this._createWorkpieceMesh('black')
    };
    this.activePartGroup = new THREE.Group();
    this.activePartGroup.add(this.activePart.red);
    this.activePartGroup.add(this.activePart.black);
    this.activePartGroup.visible = false;
    this.machineRoot.add(this.activePartGroup);

    this.dischargedPart = {
      red: this._createWorkpieceMesh('red'),
      black: this._createWorkpieceMesh('black')
    };
    this.dischargedPartGroup = new THREE.Group();
    this.dischargedPartGroup.position.set(STATION_X, PART_CENTER_Y, DISCHARGE_Z);
    this.dischargedPartGroup.add(this.dischargedPart.red);
    this.dischargedPartGroup.add(this.dischargedPart.black);
    this.dischargedPartGroup.visible = false;
    this.machineRoot.add(this.dischargedPartGroup);
  }

  _setPartColor(groupPair, color) {
    groupPair.red.visible = color === 'red';
    groupPair.black.visible = color === 'black';
  }

  _setLed(ledMat, isOn) {
    if (!ledMat) return;
    ledMat.emissiveIntensity = isOn ? 1.85 : 0.08;
    ledMat.color.setHex(isOn ? ledMat.userData.onColor : ledMat.userData.offColor);
  }

  setCameraPreset(presetName) {
    const preset = CAMERA_PRESETS[presetName];
    if (!preset) return;
    this.camAnim = {
      t: 0,
      duration: 0.65,
      startPos: this.camera.position.clone(),
      endPos: new THREE.Vector3(...preset.pos),
      startTarget: this.controls.target.clone(),
      endTarget: new THREE.Vector3(...preset.target)
    };
  }

  clearDischargedPart() {
    this.dischargeSlideAnim = null;
    this.dischargedPartGroup.visible = false;
  }

  applyState(state) {
    if (!state) return;
    const x = state.x || [];
    const y = state.y || [];
    const lamps = state.lamps || {};
    const wp = state.workpiece || { hasPart: false, color: 'none', posture: 'none' };

    // 1. Sensor LEDs
    this._setLed(this.leds.s0, !!x[X_S0_FEED]);
    this._setLed(this.leds.s1, !!x[X_S1_POSTURE]);
    this._setLed(this.leds.s2, !!x[X_S2_COLOR]);
    this._setLed(this.leds.a1, !!x[X_A1_UP]);
    this._setLed(this.leds.a0, !!x[X_A0_DOWN]);
    this._setLed(this.leds.b1, !!x[X_B1_FEED]);
    this._setLed(this.leds.b0, !!x[X_B0_DISCHARGE]);
    this._setLed(this.leds.c0, !!x[X_C0_GRIP_OPEN]);
    this._setLed(this.leds.ps1, !!x[X_PS1_VACUUM]);
    this._setLed(this.leds.e1, !!x[X_E1_MOTOR_FWD]);
    this._setLed(this.leds.e0, !!x[X_E0_MOTOR_REV]);

    // 2. 3-Color Signal Tower
    const rl = !!lamps.rl;
    const yl = !!lamps.yl;
    const gl = !!lamps.gl;
    this.towerMats.rl.emissiveIntensity = rl ? 2.1 : 0.06;
    this.towerMats.yl.emissiveIntensity = yl ? 2.1 : 0.06;
    this.towerMats.gl.emissiveIntensity = gl ? 1.8 : 0.06;

    if (rl) {
      this.towerLight.color.setHex(0xef4444);
      this.towerLight.intensity = 1.6;
    } else if (yl) {
      this.towerLight.color.setHex(0xf59e0b);
      this.towerLight.intensity = 1.5;
    } else if (gl) {
      this.towerLight.color.setHex(0x22c55e);
      this.towerLight.intensity = 1.1;
    } else {
      this.towerLight.intensity = 0.0;
    }

    if (this.emsCap) {
      this.emsCap.position.y = state.isEmsActive ? 0.34 : 0.38;
    }

    // 3. Actuator Targets
    if (x[X_A1_UP] || (y[Y_A_UP] && !y[Y_A_DOWN])) {
      this.anim.targetSlideY = SLIDE_Y_UP;
    } else if (x[X_A0_DOWN] || (y[Y_A_DOWN] && !y[Y_A_UP])) {
      this.anim.targetSlideY = SLIDE_Y_DOWN;
    }

    if (x[X_B1_FEED] || y[Y_B_TO_FEED]) {
      this.anim.targetArmAngle = Math.PI;
    } else if (x[X_B0_DISCHARGE] || !y[Y_B_TO_FEED]) {
      this.anim.targetArmAngle = 0;
    }

    const gripperClosed = (!x[X_C0_GRIP_OPEN] && y[Y_C_CLOSE]) || (!x[X_C0_GRIP_OPEN] && !y[Y_C_OPEN]);
    this.anim.targetJawGap = gripperClosed ? 0.28 : 0.44;

    if (x[X_E1_MOTOR_FWD] || (y[Y_R1_FWD] && !y[Y_R2_REV])) {
      this.anim.targetFlipAngle = Math.PI;
    } else if (x[X_E0_MOTOR_REV] || (y[Y_R2_REV] && !y[Y_R1_FWD])) {
      this.anim.targetFlipAngle = 0;
    }

    const vacuumHeld = !!x[X_PS1_VACUUM];
    const atFeedEnd = Math.abs(this.anim.armAngle - Math.PI) < 0.25;
    const atDischargeEnd = Math.abs(this.anim.armAngle) < 0.25;
    const pickingAtFeed = y[Y_D_VAC_SUCK] && atFeedEnd && !vacuumHeld;
    const placingAtDischarge = y[Y_D_VAC_BLOW] && atDischargeEnd;
    this.anim.targetCupDropY = (pickingAtFeed || placingAtDischarge) ? -0.05 : 0.0;
    this.mats.vacuumGlow.opacity = (vacuumHeld || y[Y_D_VAC_SUCK]) ? 0.70 : 0.0;

    // 4. Workpiece Carrier & Posture Tracking
    if (wp.hasPart && wp.color && wp.color !== 'none') {
      this.lastKnownColor = wp.color;
      if (wp.posture === 'up' || wp.posture === 'down') {
        this.lastKnownPosture = wp.posture;
      }
    } else if (wp.color && wp.color !== 'none') {
      this.lastKnownColor = wp.color;
    }

    if (this.prevVacuumHeld && !vacuumHeld && (x[X_B0_DISCHARGE] || atDischargeEnd)) {
      if (this.lastKnownColor === 'red' || this.lastKnownColor === 'black') {
        this._setPartColor(this.dischargedPart, this.lastKnownColor);
        this.dischargedPartGroup.position.set(STATION_X, PART_CENTER_Y, DISCHARGE_Z);
        this.dischargedPartGroup.rotation.set(0, 0, 0);
        this.dischargedPartGroup.visible = true;
        // Start 2-stage drop-into-ring + slide-down-chute animation
        this.dischargeSlideAnim = {
          t: 0,
          dropDuration: 0.24,
          slideDuration: 0.60
        };
      }
    }
    this.prevVacuumHeld = vacuumHeld;

    const hasKnownPart = this.lastKnownColor === 'red' || this.lastKnownColor === 'black';

    if (vacuumHeld && hasKnownPart) {
      this._attachPartTo('vacuum', this.lastKnownColor, 'up');
    } else if (gripperClosed && hasKnownPart && (wp.hasPart || this.partCarrier === 'gripper' || this.partCarrier === 'feed')) {
      this._attachPartTo('gripper', this.lastKnownColor, this.lastKnownPosture);
    } else if (wp.hasPart && hasKnownPart) {
      this._attachPartTo('feed', this.lastKnownColor, wp.posture === 'down' ? 'down' : 'up');
    } else {
      this._attachPartTo('none', 'none', 'up');
    }
  }

  _attachPartTo(carrier, color, posture) {
    if (carrier === 'none' || (color !== 'red' && color !== 'black')) {
      this.partCarrier = 'none';
      this.activePartGroup.visible = false;
      return;
    }

    this._setPartColor(this.activePart, color);
    this.activePartGroup.visible = true;

    if (carrier === this.partCarrier) {
      if (carrier === 'feed') {
        this.activePartGroup.rotation.set(posture === 'down' ? Math.PI : 0, 0, 0);
      }
      return;
    }

    if (carrier === 'feed') {
      this.machineRoot.add(this.activePartGroup);
      this.activePartGroup.position.set(STATION_X, PART_CENTER_Y, FEED_Z);
      this.activePartGroup.rotation.set(posture === 'down' ? Math.PI : 0, 0, 0);
    } else if (carrier === 'gripper') {
      const worldRotX = posture === 'down' ? Math.PI : 0;
      const localRotX = worldRotX - this.anim.flipAngle;
      this.flipPivot.add(this.activePartGroup);
      this.activePartGroup.position.set(0, 0, 0);
      this.activePartGroup.rotation.set(localRotX, 0, 0);
    } else if (carrier === 'vacuum') {
      this.suctionCupGroup.add(this.activePartGroup);
      this.activePartGroup.position.set(0, -0.46 - PART_HEIGHT * 0.5, 0);
      this.activePartGroup.rotation.set(0, 0, 0);
    }

    this.partCarrier = carrier;
  }

  _renderLoop() {
    this._rafId = requestAnimationFrame(this._animate);
    const dt = Math.min(this.clock.getDelta(), 0.05);
    const smooth = 1 - Math.exp(-9.5 * dt);
    const armSmooth = 1 - Math.exp(-6.0 * dt);
    const flipSmooth = 1 - Math.exp(-7.0 * dt);

    this.anim.slideY = lerp(this.anim.slideY, this.anim.targetSlideY, smooth);
    this.anim.armAngle = lerp(this.anim.armAngle, this.anim.targetArmAngle, armSmooth);
    this.anim.jawGap = lerp(this.anim.jawGap, this.anim.targetJawGap, smooth * 1.2);
    this.anim.flipAngle = lerp(this.anim.flipAngle, this.anim.targetFlipAngle, flipSmooth);
    this.anim.cupDropY = lerp(this.anim.cupDropY, this.anim.targetCupDropY, smooth);

    this.slideGroup.position.y = this.anim.slideY;
    this.armPivot.rotation.x = this.anim.armAngle;
    this.suctionHeadGroup.rotation.x = -this.anim.armAngle;
    this.frontJaw.position.z = this.anim.jawGap;
    this.backJaw.position.z = -this.anim.jawGap;
    this.flipPivot.rotation.x = this.anim.flipAngle;
    this.suctionCupGroup.position.y = -0.10 + this.anim.cupDropY;

    // Discharged workpiece drop through hollow ring & slide down slanted chute
    if (this.dischargeSlideAnim) {
      const a = this.dischargeSlideAnim;
      a.t += dt;
      const chuteSlope = -0.26;
      const entryX = STATION_X + 0.06;
      const entryY = 0.96;
      const endX = STATION_X + 0.72;
      const endY = 0.78;
      const chuteZ = DISCHARGE_Z - 0.04;

      if (a.t <= a.dropDuration) {
        const u = Math.min(a.t / a.dropDuration, 1);
        const dropEase = u * u; // gravity acceleration
        this.dischargedPartGroup.position.set(
          lerp(STATION_X, entryX, dropEase),
          lerp(PART_CENTER_Y, entryY, dropEase),
          lerp(DISCHARGE_Z, chuteZ, dropEase)
        );
        this.dischargedPartGroup.rotation.set(0, 0, lerp(0, chuteSlope, dropEase));
      } else {
        const u = Math.min((a.t - a.dropDuration) / a.slideDuration, 1);
        const slideEase = 1 - Math.pow(1 - u, 2); // smooth deceleration into end-stopper
        this.dischargedPartGroup.position.set(
          lerp(entryX, endX, slideEase),
          lerp(entryY, endY, slideEase),
          chuteZ
        );
        this.dischargedPartGroup.rotation.set(0, 0, chuteSlope);
        if (u >= 1) {
          this.dischargeSlideAnim = null;
        }
      }
    }

    if (this.camAnim) {
      this.camAnim.t += dt / this.camAnim.duration;
      const u = Math.min(this.camAnim.t, 1);
      const ease = 1 - Math.pow(1 - u, 3);
      this.camera.position.lerpVectors(this.camAnim.startPos, this.camAnim.endPos, ease);
      this.controls.target.lerpVectors(this.camAnim.startTarget, this.camAnim.endTarget, ease);
      if (u >= 1) {
        this.camAnim = null;
      }
    }

    this.controls.update();
    this.renderer.render(this.scene, this.camera);
  }

  _handleResize() {
    if (!this.container) return;
    const w = this.container.clientWidth;
    const h = Math.max(this.container.clientHeight, 1);
    this.camera.aspect = w / h;
    this.camera.updateProjectionMatrix();
    this.renderer.setSize(w, h);
  }

  dispose() {
    cancelAnimationFrame(this._rafId);
    window.removeEventListener('resize', this._onResize);
    this.controls.dispose();
    this.renderer.dispose();
  }
}
