# FreeCAD 26.3 — FX3UMonitor 第二題 3D 實體與數位孿生 CAD 套件

本目錄依據 `FX3UMonitor` 專案中的 Three.js 3D 數位孿生場景（[station2-scene.js](../FX3UMonitor/FX3UMonitor/wwwroot/station2-scene.js)），使用本機 **FreeCAD 26.3** 參數化建構完整的 B-Rep 3D 實體模型，並匯出 **`.FCStd`**、**`.step` (STEP AP214)** 與 **`.stl` (Binary STL)**，同時支援 **Epson RC+ 7.0 Simulator** 與 **Web3D (Three.js)** 數位孿生虛實同動。

---

## 1. 座標系與實體比例規格

| 項目 | 規格 |
| :--- | :--- |
| **單位** | 毫米 (`mm`) |
| **比例** | `1 Three.js unit = 100.0 mm`（底座實體尺寸 `840 × 380 × 24 mm`，圓柱工件 `Ø54 × H44 mm`） |
| **座標系** | 右手座標系 **Z-up**（FreeCAD 與 Epson RC+ 7.0 原生標準） |
| **Three.js → CAD 轉換** | `X_cad = X_3js × 100`、`Y_cad = -Z_3js × 100`、`Z_cad = Y_3js × 100`（純剛體旋轉 $R_x(+90^\circ)$，無鏡射） |
| **整體外包尺寸** | `840.0 × 380.0 × 372.5 mm`（`X: -420..+420`, `Y: -190..+190`, `Z: -42..+330.5`） |

---

## 2. 檔案結構與輸出清單

- [build_station2_freecad.py](build_station2_freecad.py)：FreeCAD 26.3 參數化實體建模與批次匯出腳本
- [verify_outputs.py](verify_outputs.py)：自動幾何驗證腳本（檢查實體有效性、體積、BBox、STL/STEP 誤差）
- [kinematics_manifest.json](kinematics_manifest.json)：數位孿生關節運動學、原點偏移與 FX3U PLC I/O (`X0~X12`, `Y0~Y10`) 綁定描述檔
- [apply_colors.FCMacro](apply_colors.FCMacro)：FreeCAD GUI 一鍵套用 `station2-scene.js` 模組配色巨集
- `output/Station2_DigitalTwin.FCStd`：FreeCAD 26.3 原生階層式組裝檔（99 個 B-Rep 實體，依靜態與可動機構分層）
- `output/step/`（19 個 STEP AP214 檔）：
  - `Station2_FullAssembly.step`：完整機台總成（108 Solids）
  - `00_StaticBase.step`：所有靜態結構合體（底座、立柱、進/出料座、端子/繼電器、FRL/電磁閥與氣管、配線槽、三色塔燈與急停盒）
  - `01_Baseplate.step` ~ `10_TowerAndEms.step`：9 個獨立靜態模組
  - `M1_VerticalSlideCarriage.step` ~ `M7_Workpiece.step`：8 個**區域關節原點歸零 (Local Pivot @ Origin)** 的可動機構與工件實體
- `output/stl/`（10 個 Binary STL 檔）：
  - `Station2_FullAssembly.stl`（72,238 三角面）
  - `00_StaticBase.stl`（64,748 三角面）
  - `M1_VerticalSlideCarriage.stl` ~ `M7_Workpiece.stl`（各可動連桿與工件）

---

## 3. 重新建置與幾何驗證（FreeCAD 26.3 CLI）

```powershell
# 重新建立 .FCStd / .step / .stl
& "C:\Program Files\FreeCAD 26.3\bin\FreeCADCmd.exe" "d:\Antigravity_Temp\261210_QuestionType2\FreeCAD_Station2\build_station2_freecad.py"

# 驗證所有輸出檔案的實體有效性与外包尺寸
& "C:\Program Files\FreeCAD 26.3\bin\FreeCADCmd.exe" "d:\Antigravity_Temp\261210_QuestionType2\FreeCAD_Station2\verify_outputs.py"
```

---

## 4. 匯入 Epson RC+ 7.0 Simulator 指南

1. **靜態配置（快速碰撞模擬）**：
   - 開啟 Epson RC+ 7.0 → **Simulator** → **CAD to Point / Layout Objects** → **Import CAD**。
   - 選擇 `output/step/Station2_FullAssembly.step`（或 `00_StaticBase.step`，若偏好輕量網格可選對應 `.stl`）。
   - 單位選擇 **Millimeter (mm)**，座標即自動對齊 Z-up（底座頂面位於 `Z = 0 mm`）。
2. **數位孿生可動機構配置（分件匯入）**：
   - 匯入 `00_StaticBase.step` 作為固定機台基座。
   - 依 [kinematics_manifest.json](kinematics_manifest.json) 的 `mountOriginMm` 與 `joint` 軸向，分別匯入 `M1` ~ `M6` 可動零件與 `M7_Workpiece.step`，即可在模擬器中綁定滑台升降 (`Z: 140~234 mm`)、180° 翻料 (`Rx: 0°~180°`)、夾爪開合 (`±Y: 44→28 mm`)、迴轉旋臂 (`Rx: 0°~180°`) 與工件搬運。
   - 若需要含原始顏色的 STEP AP214，可先以 FreeCAD 26.3 GUI 開啟 `Station2_DigitalTwin.FCStd`，執行 `apply_colors.FCMacro` 後直接從 GUI `File → Export → STEP`。

---

## 5. Web3D (Three.js) 載入對應

使用 Three.js `STLLoader` 載入 `output/stl/*.stl` 時，套用下列轉換即可與現有 `station2-scene.js` 100% 重合：

```js
// 將 CAD (Z-up, mm) 轉回 Three.js (Y-up, 1 unit = 100 mm)
mesh.rotation.x = -Math.PI / 2;
mesh.scale.setScalar(0.01);
```
