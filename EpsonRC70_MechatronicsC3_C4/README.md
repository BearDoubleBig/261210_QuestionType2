# Epson RC+ 7.0 專案：`MechatronicsC3_C4`（機丙第二題數位孿生連動）

本專案已同時建置於：
- **Epson RC+ 7.0 專案路徑**：`C:\EpsonRC70\Projects\MechatronicsC3_C4\`
- **工作區同步備份路徑**：`d:\Antigravity_Temp\261210_QuestionType2\EpsonRC70_MechatronicsC3_C4\`

---

## 1. 3D 環境配置（Simulator CAD 匯入座標）

專案 `CAD\` 目錄已內附 FreeCAD 26.3 匯出的彩色 STEP AP214 與 STL 檔案：
- `CAD\Station2_FullAssembly.step`（彩色機丙二總成，單位 mm，Z-up）
- `CAD\00_StaticBase.step`（機丙二靜態基座）
- `CAD\M7_Workpiece.step`（紅／黑中空金屬圓柱工件，`Ø54 × H44 mm`）

### 在 Epson RC+ 7.0 Simulator 中匯入 3D 環境步驟
1. 開啟 **Epson RC+ 7.0** → `Project` → `Open` → 選擇 **`MechatronicsC3_C4`**（已預設連線至 `C4 Sample` Virtual Controller，亦適用 C3 6 軸手臂）。
2. 開啟 **Simulator** 視窗 → 左側物件樹點選 **CAD** → **Add CAD** → 匯入 `CAD\Station2_FullAssembly.step`（單位選 `mm`）。
3. 設定 `Station2_FullAssembly` 的世界座標位置為：
   - **Position**：`X = 225.0 mm`, `Y = 450.0 mm`, `Z = 0.0 mm`
   - **Rotation**：`Rx = 0°`, `Ry = 0°`, `Rz = 0°`
   - 此位置會讓機丙二入料倉中心精準落在機器人正前方 `(X = 0, Y = 378, Z = 140 mm)`（與 `robot1.pts` 之 `P21` 完全對齊）。
4. （選用）於料盤處匯入 4 個 `CAD\M7_Workpiece.step` 並套用紅／黑配色：
   - `P10 (P_PICK_RED_UP)`：`(-260, 260, 22)`，旋轉 `(0, 0, 0)`（紅色・開口朝上）
   - `P11 (P_PICK_RED_DOWN)`：`(-260, 160, 22)`，旋轉 `(180, 0, 0)`（紅色・開口朝下）
   - `P12 (P_PICK_BLACK_UP)`：`(260, 260, 22)`，旋轉 `(0, 0, 0)`（黑色・開口朝上）
   - `P13 (P_PICK_BLACK_DOWN)`：`(260, 160, 22)`，旋轉 `(180, 0, 0)`（黑色・開口朝下）

---

## 2. SPEL+ 程式入口（`Main.prg`）

| 函式 | 動作說明 |
| :--- | :--- |
| `main` | 依序抓取 4 種工件組合（**紅上 → 紅下 → 黑上 → 黑下**）放入機丙二入料倉，每次放料後自動通知 C# 數位孿生續動並等待循環完成 |
| `main1` | 單次抓取「紅色金屬・開口朝上」放入入料倉 |
| `main2` | 單次抓取「紅色金屬・開口朝下」放入入料倉（觸發 C# 180° 翻料） |
| `main3` | 單次抓取「黑色金屬・開口朝上」放入入料倉（觸發 RL 閃爍） |
| `main4` | 單次抓取「黑色金屬・開口朝下」放入入料倉（觸發 180° 翻料 + RL 閃爍） |

---

## 3. 與 C# `FX3UMonitor` 連動操作流程

1. 啟動 **`FX3UMonitor`**（已自動啟動 **Epson RC+ 7.0 TCP Bridge `:6001`**，並預設勾選頂部 **`🤖 Epson 自動續動 (:6001)`**）。
2. 點擊 **`🌐 3D 數位孿生`** 開啟瀏覽器 Three.js 3D 畫面（虛實同動）。
3. 於 **Epson RC+ 7.0** 開啟 `MechatronicsC3_C4` 並點擊 **Build → Run** 執行 `main`（或 `main1`~`main4`）。
4. 執行流程：
   - Epson 透過 TCP `#201`（`127.0.0.1:6001`）詢問 `QUERY_READY` → 確認入料倉空倉就緒。
   - 手臂抓取紅／黑金屬工件放入機丙二入料倉 (`P21`) 並退回安全點 (`P0`)。
   - Epson 送出 `PLACE_PART,<RED|BLACK>,<UP|DOWN>` → C# 自動啟動模擬／同步入料倉感測器 `X10(s0)/X11(s1)/X12(s2)`，並**自動續動 `Station2Controller` 執行單一循環**（Three.js 3D 畫面即時同步翻料與排料）。
   - Epson 輪詢 `QUERY_DONE` 收到 `DONE,1,RED=...,BLACK=...,TOTAL=...` 後，自動抓取下一顆工件。

> **實體 PLC 亦支援**：若 `FX3UMonitor` 連線實體 FX3U PLC，當實體機械手臂將工件放入入料倉使 `X10 (s0)` 由 OFF 轉為 ON（上升緣），只要勾選 **`🤖 Epson 自動續動`** 且處於上位機接管模式，C# 亦會自動續動單一循環。
