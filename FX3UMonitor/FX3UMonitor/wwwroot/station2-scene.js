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

// === Authentic Real-Machine Layout Coordinates (matched to 機構示意圖.png & 設備實體圖1~4.jpg) ===
// Feed Station (front) and Discharge Station (rear) share STATION_X along the Z transfer line.
const STATION_X = -0.35;
const FEED_Z = 1.15;
const DISCHARGE_Z = -1.15;
const ARM_PIVOT_Z = (FEED_Z + DISCHARGE_Z) * 0.5; // 0.0
const ARM_RADIUS = (FEED_Z - DISCHARGE_Z) * 0.5;  // 1.15

const NEST_TOP_Y = 1.25;
const PART_HEIGHT = 0.54;
const PART_RADIUS = 0.30;
const PART_CENTER_Y = NEST_TOP_Y + PART_HEIGHT * 0.5; // 1.52

// Vertical Twin-Rod Slide (right of Feed Station)
const SLIDE_X = 1.48;
const SLIDE_Y_DOWN = PART_CENTER_Y; // 1.52
const SLIDE_Y_UP = 2.52;

// Rotary Swing Arm Column (left of transfer line, vertical-plane 180° belt-driven parallel arm)
const ARM_COLUMN_X = -1.82;
const ARM_BEAM_X = -0.96;
const ARM_PIVOT_Y = 2.34;
const CUP_TIP_DROP = 0.55; // 2.34 - 0.55 = 1.79 (= NEST_TOP_Y + PART_HEIGHT)

const CAMERA_PRESETS = {
  overview: { pos: [2.35, 4.35, 6.25], target: [0.05, 1.5, 0.1] },
  feed: { pos: [-2.6, 2.45, 3.65], target: [STATION_X, 1.48, FEED_Z] },
  gripper: { pos: [2.05, 2.55, 3.45], target: [0.4, 1.82, FEED_Z] },
  top: { pos: [0.1, 7.6, 1.6], target: [0.0, 1.0, 0.0] }
};

function lerp(a, b, t) {
  return a + (b - a) * t;
}

export class Station2Scene {
  constructor(container) {
    this.container = container;
    this.clock = new THREE.Clock();

    // Scene & Renderer
    this.scene = new THREE.Scene();
    this.scene.background = new THREE.Color(0x0b121c);
    this.scene.fog = new THREE.FogExp2(0x0b121c, 0.028);

    this.camera = new THREE.PerspectiveCamera(
      42,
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

    // Controls
    this.controls = new OrbitControls(this.camera, this.renderer.domElement);
    this.controls.enableDamping = true;
    this.controls.dampingFactor = 0.07;
    this.controls.minDistance = 2.2;
    this.controls.maxDistance = 16;
    this.controls.maxPolarAngle = Math.PI * 0.485;
    this.controls.target.set(...CAMERA_PRESETS.overview.target);

    this.camAnim = null;

    // Actuator animated state (interpolated smoothly every frame)
    this.anim = {
      slideY: SLIDE_Y_DOWN,
      targetSlideY: SLIDE_Y_DOWN,
      armAngle: 0, // 0 = rear Discharge (b0), +PI = front Feed (b1) swinging UP & OVER
      targetArmAngle: 0,
      jawGap: 0.48, // 0.48 = open (c0), 0.31 = clamped
      targetJawGap: 0.48,
      flipAngle: 0, // 0 = e0, PI = e1 (rotation around X axis)
      targetFlipAngle: 0,
      cupDropY: 0, // subtle seating stroke at pick/place
      targetCupDropY: 0
    };

    // Workpiece visual tracking
    this.partCarrier = 'none'; // 'none' | 'feed' | 'gripper' | 'vacuum'
    this.lastKnownColor = 'none';
    this.lastKnownPosture = 'up';
    this.prevVacuumHeld = false;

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
      aluminum: new THREE.MeshStandardMaterial({ color: 0xcbd5e1, metalness: 0.72, roughness: 0.30 }),
      aluminumLight: new THREE.MeshStandardMaterial({ color: 0xe2e8f0, metalness: 0.68, roughness: 0.28 }),
      aluminumDark: new THREE.MeshStandardMaterial({ color: 0x64748b, metalness: 0.70, roughness: 0.38 }),
      chrome: new THREE.MeshStandardMaterial({ color: 0xf1f5f9, metalness: 0.94, roughness: 0.12 }),
      darkSteel: new THREE.MeshStandardMaterial({ color: 0x263140, metalness: 0.62, roughness: 0.40 }),
      cableDuct: new THREE.MeshStandardMaterial({ color: 0x8a95a5, metalness: 0.18, roughness: 0.65 }),
      anodizedRed: new THREE.MeshStandardMaterial({ color: 0xb91c3c, metalness: 0.58, roughness: 0.28 }),
      airTubeBlue: new THREE.MeshStandardMaterial({ color: 0x0ea5e9, metalness: 0.15, roughness: 0.35 }),
      clearTube: new THREE.MeshPhysicalMaterial({
        color: 0xe0f2fe,
        transparent: true,
        opacity: 0.42,
        roughness: 0.12,
        metalness: 0.05
      }),
      yellowLabel: new THREE.MeshStandardMaterial({ color: 0xfacc15, metalness: 0.05, roughness: 0.55 }),
      rubber: new THREE.MeshStandardMaterial({ color: 0x18181b, metalness: 0.05, roughness: 0.85 }),
      brass: new THREE.MeshStandardMaterial({ color: 0xd4a348, metalness: 0.85, roughness: 0.25 }),
      redWorkpiece: new THREE.MeshStandardMaterial({ color: 0xdc2626, metalness: 0.32, roughness: 0.34 }),
      redWorkpieceInner: new THREE.MeshStandardMaterial({ color: 0x7f1d1d, metalness: 0.22, roughness: 0.52 }),
      blackWorkpiece: new THREE.MeshStandardMaterial({ color: 0x1e2430, metalness: 0.45, roughness: 0.30 }),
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
    const hemi = new THREE.HemisphereLight(0xeef6ff, 0x1e293b, 0.9);
    this.scene.add(hemi);

    const key = new THREE.DirectionalLight(0xffffff, 1.45);
    key.position.set(5.5, 9.5, 6.0);
    key.castShadow = true;
    key.shadow.mapSize.set(2048, 2048);
    key.shadow.camera.near = 1;
    key.shadow.camera.far = 26;
    const d = 6.2;
    key.shadow.camera.left = -d;
    key.shadow.camera.right = d;
    key.shadow.camera.top = d;
    key.shadow.camera.bottom = -d;
    key.shadow.bias = -0.0005;
    this.scene.add(key);

    const rim = new THREE.DirectionalLight(0x93c5fd, 0.65);
    rim.position.set(-6.5, 5.0, -5.0);
    this.scene.add(rim);

    // Subtle dark workshop floor + grid
    const floor = new THREE.Mesh(
      new THREE.PlaneGeometry(34, 34),
      new THREE.MeshStandardMaterial({ color: 0x0f172a, roughness: 0.88, metalness: 0.12 })
    );
    floor.rotation.x = -Math.PI / 2;
    floor.position.y = -0.42;
    floor.receiveShadow = true;
    this.scene.add(floor);

    const grid = new THREE.GridHelper(28, 28, 0x1e3a5f, 0x172436);
    grid.position.y = -0.415;
    this.scene.add(grid);
  }

  _buildMachine() {
    this.machineRoot = new THREE.Group();
    this.scene.add(this.machineRoot);

    this._buildTSlotBaseplate();
    this._buildFeedStation();
    this._buildDischargeStationAndChute();
    this._buildVerticalTwinRodSlideAndGripper();
    this._buildVerticalBeltSwingArm();
    this._buildPneumaticAccessoriesAndAirTubes();
    this._buildSignalTowerAndEmsBox();
  }

  _buildTSlotBaseplate() {
    // Silver T-slot aluminum grooved worktable (7.4 x 5.0)
    const tableW = 7.4;
    const tableD = 5.0;
    const tableH = 0.24;

    const plate = new THREE.Mesh(
      new THREE.BoxGeometry(tableW, tableH, tableD),
      this.mats.aluminumLight
    );
    plate.position.set(0.3, -tableH * 0.5, 0);
    plate.receiveShadow = true;
    plate.castShadow = true;
    this.machineRoot.add(plate);

    // Dark T-slot grooves running left-to-right (along X) like 設備實體圖1~4
    const grooveCount = 11;
    for (let i = 0; i < grooveCount; i++) {
      const z = -2.0 + (i * 4.0) / (grooveCount - 1);
      const groove = new THREE.Mesh(
        new THREE.BoxGeometry(tableW - 0.16, 0.015, 0.045),
        this.mats.darkSteel
      );
      groove.position.set(0.3, 0.002, z);
      this.machineRoot.add(groove);
    }

    // Sub-frame support rails & rubber feet
    const subFrame = new THREE.Mesh(
      new THREE.BoxGeometry(tableW - 0.2, 0.18, tableD - 0.2),
      this.mats.aluminumDark
    );
    subFrame.position.set(0.3, -tableH - 0.09, 0);
    this.machineRoot.add(subFrame);

    // Gray slotted cable ducts (配線槽) along right & back perimeter (matching 設備實體圖1, 3)
    const addDuct = (w, h, d, x, y, z) => {
      const duct = new THREE.Mesh(new THREE.BoxGeometry(w, h, d), this.mats.cableDuct);
      duct.position.set(x, y, z);
      duct.castShadow = true;
      duct.receiveShadow = true;
      this.machineRoot.add(duct);
    };
    addDuct(0.24, 0.26, 4.7, 3.85, 0.13, 0);
    addDuct(7.2, 0.22, 0.22, 0.3, 0.11, -2.35);
    addDuct(2.2, 0.22, 0.22, 2.7, 0.11, 2.35);
  }

  _buildFeedStation() {
    // 進料座 (Front-Center: X = STATION_X, Z = FEED_Z)
    const feed = new THREE.Group();
    feed.position.set(STATION_X, 0, FEED_Z);
    this.machineRoot.add(feed);

    // Base flange + aluminum extrusion pedestal
    const baseFlange = new THREE.Mesh(new THREE.BoxGeometry(0.95, 0.08, 0.95), this.mats.aluminum);
    baseFlange.position.y = 0.04;
    baseFlange.receiveShadow = true;
    feed.add(baseFlange);

    const pedestal = new THREE.Mesh(new THREE.BoxGeometry(0.46, 0.82, 0.46), this.mats.aluminum);
    pedestal.position.y = 0.49;
    pedestal.castShadow = true;
    feed.add(pedestal);

    // Cylindrical silver aluminum feed cup holder (top at NEST_TOP_Y = 1.25)
    const nestCup = new THREE.Mesh(
      new THREE.CylinderGeometry(0.41, 0.41, 0.36, 32),
      this.mats.aluminumLight
    );
    nestCup.position.y = NEST_TOP_Y - 0.18;
    nestCup.castShadow = true;
    nestCup.receiveShadow = true;
    feed.add(nestCup);

    const nestRing = new THREE.Mesh(
      new THREE.TorusGeometry(0.35, 0.032, 12, 32),
      this.mats.aluminumDark
    );
    nestRing.rotation.x = Math.PI / 2;
    nestRing.position.y = NEST_TOP_Y;
    feed.add(nestRing);

    // s0 (進料感測器) & s1 (姿勢感測器) mounted underneath the feed nest
    const s0Body = new THREE.Mesh(new THREE.CylinderGeometry(0.055, 0.055, 0.28, 16), this.mats.brass);
    s0Body.position.set(-0.14, 0.82, 0.08);
    feed.add(s0Body);
    const s0Led = new THREE.Mesh(new THREE.SphereGeometry(0.048, 12, 12), this.leds.s0);
    s0Led.position.set(-0.22, 0.82, 0.18);
    feed.add(s0Led);

    const s1Body = new THREE.Mesh(new THREE.CylinderGeometry(0.055, 0.055, 0.28, 16), this.mats.brass);
    s1Body.position.set(0.14, 0.82, 0.08);
    feed.add(s1Body);
    const s1Led = new THREE.Mesh(new THREE.SphereGeometry(0.048, 12, 12), this.leds.s1);
    s1Led.position.set(0.22, 0.82, 0.18);
    feed.add(s1Led);

    // s2 (顏色感測器) on upright left L-bracket pointing horizontally (+X) at the workpiece
    const s2Post = new THREE.Mesh(new THREE.BoxGeometry(0.06, 0.56, 0.32), this.mats.aluminumDark);
    s2Post.position.set(-0.62, 1.38, 0);
    s2Post.castShadow = true;
    feed.add(s2Post);

    const s2Arm = new THREE.Mesh(new THREE.BoxGeometry(0.34, 0.06, 0.30), this.mats.aluminumDark);
    s2Arm.position.set(-0.46, 1.12, 0);
    feed.add(s2Arm);

    const s2Barrel = new THREE.Mesh(new THREE.CylinderGeometry(0.06, 0.06, 0.34, 16), this.mats.chrome);
    s2Barrel.rotation.z = Math.PI / 2;
    s2Barrel.position.set(-0.56, PART_CENTER_Y, 0);
    feed.add(s2Barrel);

    const s2Led = new THREE.Mesh(new THREE.SphereGeometry(0.052, 12, 12), this.leds.s2);
    s2Led.position.set(-0.74, PART_CENTER_Y + 0.06, 0);
    feed.add(s2Led);

    // Front black terminal block (端子台) just like 設備實體圖3.jpg
    const termBase = new THREE.Mesh(new THREE.BoxGeometry(0.44, 0.06, 0.40), this.mats.aluminum);
    termBase.position.set(0, 0.03, 0.72);
    feed.add(termBase);

    const termBlock = new THREE.Mesh(new THREE.BoxGeometry(0.26, 0.62, 0.24), this.mats.rubber);
    termBlock.position.set(0, 0.36, 0.72);
    termBlock.castShadow = true;
    feed.add(termBlock);

    for (let k = 0; k < 5; k++) {
      const screw = new THREE.Mesh(new THREE.BoxGeometry(0.28, 0.035, 0.16), this.mats.aluminumLight);
      screw.position.set(0, 0.14 + k * 0.11, 0.75);
      feed.add(screw);
    }
  }

  _buildDischargeStationAndChute() {
    // 出料座及斜坡道 (Rear-Center: X = STATION_X, Z = DISCHARGE_Z, matching 設備實體圖3 & 4)
    const dis = new THREE.Group();
    dis.position.set(STATION_X, 0, DISCHARGE_Z);
    this.machineRoot.add(dis);

    // Support pedestal & horizontal bridge plate
    const foot = new THREE.Mesh(new THREE.BoxGeometry(0.86, 0.08, 0.86), this.mats.aluminum);
    foot.position.y = 0.04;
    dis.add(foot);

    const post = new THREE.Mesh(new THREE.BoxGeometry(0.40, 0.84, 0.40), this.mats.aluminum);
    post.position.y = 0.48;
    post.castShadow = true;
    dis.add(post);

    const deck = new THREE.Mesh(new THREE.BoxGeometry(0.92, 0.08, 0.88), this.mats.aluminumLight);
    deck.position.y = 0.90;
    deck.castShadow = true;
    dis.add(deck);

    // Cylindrical discharge receiver ring (top at NEST_TOP_Y = 1.25)
    const cupOuter = new THREE.Mesh(
      new THREE.CylinderGeometry(0.41, 0.41, 0.32, 32, 1, true),
      this.mats.aluminumLight
    );
    cupOuter.position.y = NEST_TOP_Y - 0.16;
    cupOuter.castShadow = true;
    dis.add(cupOuter);

    const cupRim = new THREE.Mesh(
      new THREE.TorusGeometry(0.38, 0.036, 12, 32),
      this.mats.aluminum
    );
    cupRim.rotation.x = Math.PI / 2;
    cupRim.position.y = NEST_TOP_Y - 0.01;
    dis.add(cupRim);

    const cupFloor = new THREE.Mesh(
      new THREE.CylinderGeometry(0.38, 0.38, 0.05, 32),
      this.mats.aluminumDark
    );
    cupFloor.position.y = NEST_TOP_Y - 0.26;
    dis.add(cupFloor);

    // Slanted stainless steel discharge chute (斜坡道) sloping toward +X / rear-right like 設備實體圖4 & 機構示意圖
    const chuteGroup = new THREE.Group();
    chuteGroup.position.set(0.68, 0.72, -0.18);
    chuteGroup.rotation.z = -0.26;
    dis.add(chuteGroup);

    const chuteFloor = new THREE.Mesh(new THREE.BoxGeometry(1.18, 0.04, 0.66), this.mats.chrome);
    chuteFloor.receiveShadow = true;
    chuteFloor.castShadow = true;
    chuteGroup.add(chuteFloor);

    const sideWallF = new THREE.Mesh(new THREE.BoxGeometry(1.18, 0.14, 0.04), this.mats.chrome);
    sideWallF.position.set(0, 0.08, 0.31);
    chuteGroup.add(sideWallF);

    const sideWallB = new THREE.Mesh(new THREE.BoxGeometry(1.18, 0.14, 0.04), this.mats.chrome);
    sideWallB.position.set(0, 0.08, -0.31);
    chuteGroup.add(sideWallB);
  }

  _buildVerticalTwinRodSlideAndGripper() {
    // 垂直雙桿滑台與旋轉夾爪機構模組 (RIGHT of Feed Station: X = SLIDE_X, Z = FEED_Z)
    const moduleGroup = new THREE.Group();
    moduleGroup.position.set(SLIDE_X, 0, FEED_Z);
    this.machineRoot.add(moduleGroup);

    // Heavy mounting foot & back extrusion column
    const base = new THREE.Mesh(new THREE.BoxGeometry(0.95, 0.10, 1.05), this.mats.aluminum);
    base.position.set(0.12, 0.05, 0);
    base.receiveShadow = true;
    moduleGroup.add(base);

    const backPlate = new THREE.Mesh(new THREE.BoxGeometry(0.18, 3.25, 0.92), this.mats.aluminum);
    backPlate.position.set(0.45, 1.66, 0);
    backPlate.castShadow = true;
    moduleGroup.add(backPlate);

    // Black top end-cap with stop bolt (like 設備實體圖1, 2, 3)
    const topCap = new THREE.Mesh(new THREE.BoxGeometry(0.56, 0.16, 0.84), this.mats.darkSteel);
    topCap.position.set(0.15, 3.24, 0);
    topCap.castShadow = true;
    moduleGroup.add(topCap);

    // Twin chrome vertical guide rods (雙導桿)
    [-0.24, 0.24].forEach((zOff) => {
      const rod = new THREE.Mesh(
        new THREE.CylinderGeometry(0.065, 0.065, 3.12, 20),
        this.mats.chrome
      );
      rod.position.set(0.12, 1.64, zOff);
      rod.castShadow = true;
      moduleGroup.add(rod);
    });

    // Pneumatic cylinder body behind twin rods
    const cylBody = new THREE.Mesh(new THREE.BoxGeometry(0.24, 2.75, 0.34), this.mats.aluminumLight);
    cylBody.position.set(0.26, 1.56, 0);
    moduleGroup.add(cylBody);

    // Vertical limit sensor LEDs a1 (X0 top) & a0 (X1 bottom)
    const a1Led = new THREE.Mesh(new THREE.SphereGeometry(0.055, 12, 12), this.leds.a1);
    a1Led.position.set(0.24, SLIDE_Y_UP + 0.12, 0.44);
    moduleGroup.add(a1Led);

    const a0Led = new THREE.Mesh(new THREE.SphereGeometry(0.055, 12, 12), this.leds.a0);
    a0Led.position.set(0.24, SLIDE_Y_DOWN - 0.12, 0.44);
    moduleGroup.add(a0Led);

    // === Moving Vertical Carriage (slideGroup) ===
    this.slideGroup = new THREE.Group();
    this.slideGroup.position.set(0, this.anim.slideY, 0);
    moduleGroup.add(this.slideGroup);

    // Main silver carriage plate + yellow "垂直缸" label
    const carriage = new THREE.Mesh(new THREE.BoxGeometry(0.36, 0.78, 0.92), this.mats.aluminumLight);
    carriage.position.set(0.02, 0, 0);
    carriage.castShadow = true;
    this.slideGroup.add(carriage);

    const yellowSticker = new THREE.Mesh(new THREE.BoxGeometry(0.02, 0.18, 0.30), this.mats.yellowLabel);
    yellowSticker.position.set(-0.17, 0.24, 0.24);
    this.slideGroup.add(yellowSticker);

    // E: DC Flip Motor mounted horizontally pointing left (-X) toward Feed Station
    const motorHousing = new THREE.Mesh(
      new THREE.CylinderGeometry(0.22, 0.22, 0.62, 24),
      this.mats.chrome
    );
    motorHousing.rotation.z = Math.PI / 2;
    motorHousing.position.set(-0.32, 0, 0);
    motorHousing.castShadow = true;
    this.slideGroup.add(motorHousing);

    // e1 (X6) & e0 (X7) limit switch LEDs on motor housing
    const e1Led = new THREE.Mesh(new THREE.SphereGeometry(0.05, 12, 12), this.leds.e1);
    e1Led.position.set(-0.32, 0.24, 0.14);
    this.slideGroup.add(e1Led);

    const e0Led = new THREE.Mesh(new THREE.SphereGeometry(0.05, 12, 12), this.leds.e0);
    e0Led.position.set(-0.32, -0.24, 0.14);
    this.slideGroup.add(e0Led);

    // === 180° Flip Pivot centered directly at Feed Station Workpiece (world X = STATION_X) ===
    const reachX = STATION_X - SLIDE_X; // -1.83
    this.flipPivot = new THREE.Group();
    this.flipPivot.position.set(reachX, 0, 0);
    this.slideGroup.add(this.flipPivot);

    // Drive shaft from DC motor to crimson flange
    const shaft = new THREE.Mesh(
      new THREE.CylinderGeometry(0.075, 0.075, 0.56, 18),
      this.mats.chrome
    );
    shaft.rotation.z = Math.PI / 2;
    shaft.position.set(1.22, 0, 0);
    shaft.castShadow = true;
    this.flipPivot.add(shaft);

    // Signature CRIMSON RED mounting flange (設備實體圖1 & 3)
    const redFlange = new THREE.Mesh(new THREE.BoxGeometry(0.14, 0.48, 0.54), this.mats.anodizedRed);
    redFlange.position.set(0.94, 0, 0);
    redFlange.castShadow = true;
    this.flipPivot.add(redFlange);

    // Silver pneumatic parallel gripper actuator body (C)
    const gripBody = new THREE.Mesh(new THREE.BoxGeometry(0.44, 0.26, 0.64), this.mats.aluminumLight);
    gripBody.position.set(0.65, 0, 0);
    gripBody.castShadow = true;
    this.flipPivot.add(gripBody);

    // c0 (X4) gripper open limit sensor LED
    const c0Led = new THREE.Mesh(new THREE.SphereGeometry(0.048, 12, 12), this.leds.c0);
    c0Led.position.set(0.65, 0.16, 0.18);
    this.flipPivot.add(c0Led);

    // Two signature CRIMSON RED V-notched gripper jaws straddling the workpiece along ±Z
    const buildRedVJaw = (side) => {
      const jaw = new THREE.Group();

      // Main crimson finger bar reaching left (-X) from gripper body (x=0.45) to workpiece center (x=0)
      const finger = new THREE.Mesh(new THREE.BoxGeometry(0.66, 0.14, 0.10), this.mats.anodizedRed);
      finger.position.set(0.16, 0, side * 0.05);
      finger.castShadow = true;
      jaw.add(finger);

      // Angled V-tip cradle gripping the round cylinder
      const tipRear = new THREE.Mesh(new THREE.BoxGeometry(0.22, 0.16, 0.07), this.mats.anodizedRed);
      tipRear.position.set(0.06, 0, -side * 0.01);
      tipRear.rotation.y = side * 0.42;
      jaw.add(tipRear);

      const tipFront = new THREE.Mesh(new THREE.BoxGeometry(0.22, 0.16, 0.07), this.mats.anodizedRed);
      tipFront.position.set(-0.08, 0, -side * 0.01);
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

  _buildVerticalBeltSwingArm() {
    // 迴轉缸旋臂真空吸盤機構模組 (LEFT-BACK: vertical aluminum column + AirTAC rotary cylinder B + red 180° vertical belt swing arm)
    const mod = new THREE.Group();
    mod.position.set(ARM_COLUMN_X, 0, ARM_PIVOT_Z);
    this.machineRoot.add(mod);

    // Tall vertical silver aluminum extrusion column bolted to T-slot table
    const colBase = new THREE.Mesh(new THREE.BoxGeometry(0.72, 0.10, 0.72), this.mats.aluminum);
    colBase.position.y = 0.05;
    mod.add(colBase);

    const col = new THREE.Mesh(new THREE.BoxGeometry(0.32, 3.45, 0.32), this.mats.aluminumLight);
    col.position.y = 1.78;
    col.castShadow = true;
    mod.add(col);

    // Rotary Actuator B (AirTAC block + chrome cylindrical rotary body protruding to -X like 設備實體圖2, 3)
    const rotaryBlock = new THREE.Mesh(new THREE.BoxGeometry(0.56, 0.56, 0.86), this.mats.aluminum);
    rotaryBlock.position.set(0.34, ARM_PIVOT_Y, 0);
    rotaryBlock.castShadow = true;
    mod.add(rotaryBlock);

    const redCollar = new THREE.Mesh(new THREE.BoxGeometry(0.14, 0.50, 0.54), this.mats.anodizedRed);
    redCollar.position.set(-0.24, ARM_PIVOT_Y, 0);
    mod.add(redCollar);

    const chromeCyl = new THREE.Mesh(
      new THREE.CylinderGeometry(0.24, 0.24, 0.68, 28),
      this.mats.chrome
    );
    chromeCyl.rotation.z = Math.PI / 2;
    chromeCyl.position.set(-0.62, ARM_PIVOT_Y, 0);
    chromeCyl.castShadow = true;
    mod.add(chromeCyl);

    // b0 (X3 Discharge) & b1 (X2 Feed) limit switch LEDs on top of rotary actuator
    const b0Led = new THREE.Mesh(new THREE.SphereGeometry(0.055, 12, 12), this.leds.b0);
    b0Led.position.set(0.34, ARM_PIVOT_Y + 0.34, -0.24);
    mod.add(b0Led);

    const b1Led = new THREE.Mesh(new THREE.SphereGeometry(0.055, 12, 12), this.leds.b1);
    b1Led.position.set(0.34, ARM_PIVOT_Y + 0.34, 0.24);
    mod.add(b1Led);

    // === Vertical-Plane 180° Belt-Driven Swing Arm Pivot (rotates around X axis!) ===
    this.armPivot = new THREE.Group();
    this.armPivot.position.set(ARM_BEAM_X, ARM_PIVOT_Y, ARM_PIVOT_Z);
    this.machineRoot.add(this.armPivot);

    // Drive axle connecting rotary block to red belt arm
    const axle = new THREE.Mesh(new THREE.CylinderGeometry(0.12, 0.12, 0.52, 20), this.mats.chrome);
    axle.rotation.z = Math.PI / 2;
    axle.position.set(-0.22, 0, 0);
    this.armPivot.add(axle);

    // Signature CRIMSON RED belt-housing swing arm (旋臂內含皮帶組) extending along -Z to -ARM_RADIUS (-1.15)
    const redArm = new THREE.Mesh(
      new THREE.BoxGeometry(0.22, 0.34, ARM_RADIUS + 0.34),
      this.mats.anodizedRed
    );
    redArm.position.set(0, 0, -ARM_RADIUS * 0.5);
    redArm.castShadow = true;
    this.armPivot.add(redArm);

    // Belt cover accent plate on outer side
    const beltPlate = new THREE.Mesh(
      new THREE.BoxGeometry(0.04, 0.22, ARM_RADIUS + 0.16),
      this.mats.aluminumDark
    );
    beltPlate.position.set(0.12, 0, -ARM_RADIUS * 0.5);
    this.armPivot.add(beltPlate);

    // === Counter-Rotating Suction Head Group (ALWAYS VERTICAL via -armAngle!) ===
    this.suctionHeadGroup = new THREE.Group();
    this.suctionHeadGroup.position.set(0, 0, -ARM_RADIUS);
    this.armPivot.add(this.suctionHeadGroup);

    // Horizontal red cylindrical bearing arm reaching right (+X) from ARM_BEAM_X to STATION_X
    const offsetX = STATION_X - ARM_BEAM_X; // +0.61
    const tipBarrel = new THREE.Mesh(
      new THREE.CylinderGeometry(0.14, 0.14, offsetX + 0.16, 20),
      this.mats.anodizedRed
    );
    tipBarrel.rotation.z = Math.PI / 2;
    tipBarrel.position.set(offsetX * 0.5, 0, 0);
    tipBarrel.castShadow = true;
    this.suctionHeadGroup.add(tipBarrel);

    // Red mounting block directly above the Feed/Discharge line (local x = offsetX)
    const cupMount = new THREE.Mesh(new THREE.BoxGeometry(0.32, 0.22, 0.32), this.mats.anodizedRed);
    cupMount.position.set(offsetX, 0, 0);
    cupMount.castShadow = true;
    this.suctionHeadGroup.add(cupMount);

    // ps1 (X5) vacuum pressure switch LED on top of suction mount
    const ps1Led = new THREE.Mesh(new THREE.SphereGeometry(0.055, 12, 12), this.leds.ps1);
    ps1Led.position.set(offsetX, 0.16, 0);
    this.suctionHeadGroup.add(ps1Led);

    // Clear curved vacuum hose rising from cup mount
    const hose = new THREE.Mesh(new THREE.CylinderGeometry(0.035, 0.035, 0.65, 12), this.mats.clearTube);
    hose.position.set(offsetX, 0.42, 0);
    this.suctionHeadGroup.add(hose);

    // Vertical drop rod + black rubber vacuum suction cup (tip at local y = -CUP_TIP_DROP = -0.55)
    this.suctionCupGroup = new THREE.Group();
    this.suctionCupGroup.position.set(offsetX, -0.10, 0);
    this.suctionHeadGroup.add(this.suctionCupGroup);

    const dropRod = new THREE.Mesh(
      new THREE.CylinderGeometry(0.042, 0.042, 0.36, 14),
      this.mats.chrome
    );
    dropRod.position.y = -0.18;
    this.suctionCupGroup.add(dropRod);

    const cupCone = new THREE.Mesh(
      new THREE.CylinderGeometry(0.06, 0.17, 0.13, 24),
      this.mats.rubber
    );
    cupCone.position.y = -0.39;
    cupCone.castShadow = true;
    this.suctionCupGroup.add(cupCone);

    // Vacuum suction glow ring (lights up cyan when Y5/ps1 active)
    const glowRing = new THREE.Mesh(
      new THREE.TorusGeometry(0.16, 0.025, 10, 24),
      this.mats.vacuumGlow
    );
    glowRing.rotation.x = Math.PI / 2;
    glowRing.position.y = -0.45;
    this.suctionCupGroup.add(glowRing);
  }

  _buildPneumaticAccessoriesAndAirTubes() {
    // Far-right FRL Air Filter-Regulator Unit (三點組合, matching 設備實體圖1 & 3)
    const frl = new THREE.Group();
    frl.position.set(2.95, 0, 1.35);
    this.machineRoot.add(frl);

    const bracket = new THREE.Mesh(new THREE.BoxGeometry(0.08, 1.12, 0.56), this.mats.aluminum);
    bracket.position.set(0.28, 0.56, 0);
    frl.add(bracket);

    const bowl = new THREE.Mesh(new THREE.CylinderGeometry(0.16, 0.14, 0.42, 20), this.mats.clearTube);
    bowl.position.set(0, 0.44, 0);
    frl.add(bowl);

    const body = new THREE.Mesh(new THREE.BoxGeometry(0.32, 0.28, 0.32), this.mats.darkSteel);
    body.position.set(0, 0.78, 0);
    frl.add(body);

    const redRing = new THREE.Mesh(new THREE.CylinderGeometry(0.13, 0.13, 0.06, 20), this.mats.anodizedRed);
    redRing.position.set(0, 0.95, 0);
    frl.add(redRing);

    const knob = new THREE.Mesh(new THREE.CylinderGeometry(0.11, 0.12, 0.20, 20), this.mats.rubber);
    knob.position.set(0, 1.08, 0);
    frl.add(knob);

    // Solenoid Valve Manifold (電磁閥組) behind FRL
    const manifold = new THREE.Group();
    manifold.position.set(2.85, 0.18, -0.25);
    this.machineRoot.add(manifold);

    const maniBase = new THREE.Mesh(new THREE.BoxGeometry(0.55, 0.24, 1.35), this.mats.aluminum);
    maniBase.castShadow = true;
    manifold.add(maniBase);

    for (let i = 0; i < 5; i++) {
      const coil = new THREE.Mesh(new THREE.BoxGeometry(0.28, 0.26, 0.18), this.mats.darkSteel);
      coil.position.set(-0.08, 0.24, -0.48 + i * 0.24);
      manifold.add(coil);
    }

    // Decorative curved blue PU pneumatic air tubes connecting manifold -> vertical slide & rotary cylinder
    const addTube = (points) => {
      const curve = new THREE.CatmullRomCurve3(points.map((p) => new THREE.Vector3(...p)));
      const geo = new THREE.TubeGeometry(curve, 24, 0.028, 8, false);
      const mesh = new THREE.Mesh(geo, this.mats.airTubeBlue);
      this.machineRoot.add(mesh);
    };

    addTube([
      [2.6, 0.42, -0.5],
      [2.1, 0.95, 0.15],
      [1.75, 1.35, 0.95]
    ]);
    addTube([
      [2.6, 0.42, -0.2],
      [1.2, 0.72, -1.55],
      [-0.8, 1.35, -1.25],
      [-1.45, 2.22, -0.35]
    ]);
  }

  _buildSignalTowerAndEmsBox() {
    // 3-Color Signal Tower (RL / YL / GL) at rear-right corner
    const tower = new THREE.Group();
    tower.position.set(2.95, 0, -1.78);
    this.machineRoot.add(tower);

    const tBase = new THREE.Mesh(new THREE.CylinderGeometry(0.20, 0.24, 0.14, 20), this.mats.darkSteel);
    tBase.position.y = 0.07;
    tower.add(tBase);

    const pole = new THREE.Mesh(new THREE.CylinderGeometry(0.055, 0.055, 1.55, 16), this.mats.chrome);
    pole.position.y = 0.90;
    pole.castShadow = true;
    tower.add(pole);

    const glLens = new THREE.Mesh(new THREE.CylinderGeometry(0.16, 0.16, 0.28, 24), this.towerMats.gl);
    glLens.position.y = 1.82;
    tower.add(glLens);

    const ylLens = new THREE.Mesh(new THREE.CylinderGeometry(0.16, 0.16, 0.28, 24), this.towerMats.yl);
    ylLens.position.y = 2.12;
    tower.add(ylLens);

    const rlLens = new THREE.Mesh(new THREE.CylinderGeometry(0.16, 0.16, 0.28, 24), this.towerMats.rl);
    rlLens.position.y = 2.42;
    tower.add(rlLens);

    const cap = new THREE.Mesh(new THREE.CylinderGeometry(0.16, 0.17, 0.09, 24), this.mats.darkSteel);
    cap.position.y = 2.60;
    tower.add(cap);

    this.towerLight = new THREE.PointLight(0x22c55e, 1.1, 4.8);
    this.towerLight.position.set(0, 2.2, 0);
    tower.add(this.towerLight);

    // Compact Front-Right EMS Box
    const emsBox = new THREE.Group();
    emsBox.position.set(2.95, 0, 2.02);
    this.machineRoot.add(emsBox);

    const box = new THREE.Mesh(new THREE.BoxGeometry(0.56, 0.34, 0.50), this.mats.yellowLabel);
    box.position.y = 0.17;
    box.castShadow = true;
    emsBox.add(box);

    const emsStem = new THREE.Mesh(new THREE.CylinderGeometry(0.06, 0.06, 0.10, 16), this.mats.chrome);
    emsStem.position.y = 0.38;
    emsBox.add(emsStem);

    this.emsCap = new THREE.Mesh(new THREE.CylinderGeometry(0.16, 0.14, 0.09, 24), this.mats.redWorkpiece);
    this.emsCap.position.y = 0.45;
    this.emsCap.castShadow = true;
    emsBox.add(this.emsCap);
  }

  _createWorkpieceMesh(color) {
    const group = new THREE.Group();
    const isRed = color === 'red';
    const outerMat = isRed ? this.mats.redWorkpiece : this.mats.blackWorkpiece;
    const innerMat = isRed ? this.mats.redWorkpieceInner : this.mats.blackWorkpieceInner;
    const rimMat = isRed ? this.mats.rimRed : this.mats.rimBlack;

    const rOut = PART_RADIUS;
    const rIn = PART_RADIUS * 0.72;
    const hHalf = PART_HEIGHT * 0.5;
    const bottomThick = 0.09;

    // Outer solid cylinder wall & closed bottom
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

    // Inner recessed hollow cavity (opening at +Y)
    const innerPts = [
      new THREE.Vector2(rIn + 0.015, hHalf),
      new THREE.Vector2(rIn, hHalf - 0.015),
      new THREE.Vector2(rIn, -hHalf + bottomThick),
      new THREE.Vector2(0.001, -hHalf + bottomThick)
    ];
    const innerMesh = new THREE.Mesh(new THREE.LatheGeometry(innerPts, 36), innerMat);
    innerMesh.receiveShadow = true;
    group.add(innerMesh);

    // High-contrast top opening rim ring so "開口朝上" vs "開口朝下" is unmistakable
    const rimRing = new THREE.Mesh(
      new THREE.TorusGeometry((rOut + rIn) * 0.5, 0.022, 10, 36),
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

    // Completed workpiece resting on Discharge Station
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
      this.emsCap.position.y = state.isEmsActive ? 0.41 : 0.45;
    }

    // 3. Actuator Targets
    // Vertical twin-rod slide: Y0 / a1 = UP, Y1 / a0 = DOWN
    if (x[X_A1_UP] || (y[Y_A_UP] && !y[Y_A_DOWN])) {
      this.anim.targetSlideY = SLIDE_Y_UP;
    } else if (x[X_A0_DOWN] || (y[Y_A_DOWN] && !y[Y_A_UP])) {
      this.anim.targetSlideY = SLIDE_Y_DOWN;
    }

    // Vertical-plane 180° belt swing arm: Y2 / b1 = Feed (+PI), !Y2 / b0 = Discharge (0)
    if (x[X_B1_FEED] || y[Y_B_TO_FEED]) {
      this.anim.targetArmAngle = Math.PI;
    } else if (x[X_B0_DISCHARGE] || !y[Y_B_TO_FEED]) {
      this.anim.targetArmAngle = 0;
    }

    // Red V-jaws: Y3 or !c0 = closed (0.31), Y4 or c0 = open (0.48)
    const gripperClosed = (!x[X_C0_GRIP_OPEN] && y[Y_C_CLOSE]) || (!x[X_C0_GRIP_OPEN] && !y[Y_C_OPEN]);
    this.anim.targetJawGap = gripperClosed ? 0.31 : 0.48;

    // 180° Flip motor (around X axis): e1 / Y6 = PI, e0 / Y7 = 0
    if (x[X_E1_MOTOR_FWD] || (y[Y_R1_FWD] && !y[Y_R2_REV])) {
      this.anim.targetFlipAngle = Math.PI;
    } else if (x[X_E0_MOTOR_REV] || (y[Y_R2_REV] && !y[Y_R1_FWD])) {
      this.anim.targetFlipAngle = 0;
    }

    // Vacuum suction cup glow & slight seating stroke
    const vacuumHeld = !!x[X_PS1_VACUUM];
    const atFeedEnd = Math.abs(this.anim.armAngle - Math.PI) < 0.25;
    const atDischargeEnd = Math.abs(this.anim.armAngle) < 0.25;
    const pickingAtFeed = y[Y_D_VAC_SUCK] && atFeedEnd && !vacuumHeld;
    const placingAtDischarge = y[Y_D_VAC_BLOW] && atDischargeEnd;
    this.anim.targetCupDropY = (pickingAtFeed || placingAtDischarge) ? -0.06 : 0.0;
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

    // Discharge edge: vacuum was holding -> released at Discharge Station
    if (this.prevVacuumHeld && !vacuumHeld && (x[X_B0_DISCHARGE] || atDischargeEnd)) {
      if (this.lastKnownColor === 'red' || this.lastKnownColor === 'black') {
        this._setPartColor(this.dischargedPart, this.lastKnownColor);
        this.dischargedPartGroup.rotation.set(0, 0, 0);
        this.dischargedPartGroup.visible = true;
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
      // Preserve world orientation around X so flipPivot rotates workpiece cleanly 180°
      const worldRotX = posture === 'down' ? Math.PI : 0;
      const localRotX = worldRotX - this.anim.flipAngle;
      this.flipPivot.add(this.activePartGroup);
      this.activePartGroup.position.set(0, 0, 0);
      this.activePartGroup.rotation.set(localRotX, 0, 0);
    } else if (carrier === 'vacuum') {
      this.suctionCupGroup.add(this.activePartGroup);
      // Suction cup lip is at local y = -0.45; workpiece top is at +PART_HEIGHT/2
      this.activePartGroup.position.set(0, -0.45 - PART_HEIGHT * 0.5, 0);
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

    // Apply transforms matching real machine kinematics
    this.slideGroup.position.y = this.anim.slideY;
    this.armPivot.rotation.x = this.anim.armAngle;
    this.suctionHeadGroup.rotation.x = -this.anim.armAngle; // belt keeps vacuum cup vertical!
    this.frontJaw.position.z = this.anim.jawGap;
    this.backJaw.position.z = -this.anim.jawGap;
    this.flipPivot.rotation.x = this.anim.flipAngle;
    this.suctionCupGroup.position.y = -0.10 + this.anim.cupDropY;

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
