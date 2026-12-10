# 三菱 PLC FX3U 機台監控系統實作計畫

## 目標說明
依據 [Step1.機丙機台監控_FX3U.txt](file:///d:/Antigravity_Temp/261210_QuestionType2/需求/Step1.機丙機台監控_FX3U.txt) 之需求，並依已確認之開發規格，在 `d:\Antigravity_Temp\261210_QuestionType2\FX3UMonitor\` 建立全新 **C# / Visual Studio 2026（.NET 10 Windows Forms）** 獨立方案，實作連接真實 **三菱 PLC FX3U** 的監控與輸出控制介面：
1. **獨立通訊類別 (`Fx3uPlcClient`)**：封裝 Serial Port（`9600, 7, Even, 1`）與 FX3U 程式埠通訊協定（STX/ETX/Checksum、讀取 `X0~X17` / `Y0~Y17`、強制 `Y0~Y17` ON/OFF）。
2. **輸出功能**：16 個按鈕對應 `Y0~Y7` 與 `Y10~Y17`，依畫面目前讀取到的 Y 狀態自動切換（目前為 OFF 則發送 ON 指令，反之發送 OFF 指令）。
3. **讀取功能**：32 個指示燈對應 `Y0~Y7`、`Y10~Y17` 與 `X0~X7`、`X10~X17`，ON 時亮綠燈，OFF 時熄滅。
4. **過程文件留存**：所有規劃與開發／測試紀錄皆存於 [md 資料夾](file:///d:/Antigravity_Temp/261210_QuestionType2/md)。

---

## User Review Required

> [!IMPORTANT]
> 本計畫已確認採用 **Windows Forms / .NET 10（Visual Studio 2026）/ 獨立方案 `FX3UMonitor`**。
> 實作前請留意以下兩項通訊協定細節：
> 1. **X 接點回傳位元對應**：需求檔第 30 行範例註解寫「`35`（ASCII `5`）表示 `X4:ON` 和 `X7:ON`」，依標準二進位 `5 = 0101b`（與第 20 行 `Y4:ON` 和 `Y6:ON` 一致），正確對應應為 `Bit 0 = X4`、`Bit 2 = X6`。本實作將依真實 FX3U 硬體標準位元對映解析：
>    - 第 1 碼：`Bit0=4, Bit1=5, Bit2=6, Bit3=7`（`Y4~Y7` / `X4~X7`）
>    - 第 2 碼：`Bit0=0, Bit1=1, Bit2=2, Bit3=3`（`Y0~Y3` / `X0~X3`）
>    - 第 3 碼：`Bit0=14, Bit1=15, Bit2=16, Bit3=17`（`Y14~Y17` / `X14~X17`）
>    - 第 4 碼：`Bit0=10, Bit1=11, Bit2=12, Bit3=13`（`Y10~Y13` / `X10~X13`）
> 2. **回傳 Checksum 驗證**：真實 FX3U 回傳封包之 Checksum 為 `(STX 後至 ETX 含之位元組總和) & 0xFF`（例如 `02 35 35 38 34 03` 正確 Checksum 為 `0xD9` 即 `44 39`；需求檔範例所列 `43 33` 推測為手寫範例值）。`Fx3uPlcClient` 預設驗證 Checksum，並提供 `ValidateChecksum` 屬性方便現場除錯切換。

---

## 系統架構

```mermaid
flowchart LR
    UI["MainForm (WinForms UI)\n32 顆 X/Y LED 燈號\n16 顆 Y 強制切換按鈕\n定時輪詢 & 通訊紀錄"]
    Client["Fx3uPlcClient (獨立通訊類別)\nSemaphoreSlim 執行緒鎖\n指令組裝 / Checksum / 回傳解析"]
    Port["SerialPort\n9600, 7, Even, 1"]
    PLC["三菱 PLC FX3U"]

    UI -->|ReadYAsync / ReadXAsync\nForceYAsync| Client
    Client -->|STX...ETX+CS| Port
    Port <-->|RS-232 / RS-422| PLC
```

---

## Proposed Changes

### 1. 方案與專案架構 (`FX3UMonitor/`)

#### [NEW] [FX3UMonitor.slnx](file:///d:/Antigravity_Temp/261210_QuestionType2/FX3UMonitor/FX3UMonitor.slnx)
#### [NEW] [FX3UMonitor.csproj](file:///d:/Antigravity_Temp/261210_QuestionType2/FX3UMonitor/FX3UMonitor/FX3UMonitor.csproj)
#### [NEW] [FX3UMonitor.Tests.csproj](file:///d:/Antigravity_Temp/261210_QuestionType2/FX3UMonitor/FX3UMonitor.Tests/FX3UMonitor.Tests.csproj)
- 建立 Visual Studio 2026 `.slnx` 方案檔。
- 主專案 `FX3UMonitor` 目標架構為 `net10.0-windows`（啟用 `UseWindowsForms`），安裝 `System.IO.Ports` NuGet 套件。
- 測試專案 `FX3UMonitor.Tests` 採用 xUnit（`net10.0-windows`），參考主專案。

---

### 2. FX3U 獨立通訊類別 (`FX3UMonitor/Plc`)

#### [NEW] [Fx3uPlcClient.cs](file:///d:/Antigravity_Temp/261210_QuestionType2/FX3UMonitor/FX3UMonitor/Plc/Fx3uPlcClient.cs)
獨立封裝所有 FX3U Serial 通訊協定與連線管理：
- **Serial Port 固定參數**：`BaudRate = 9600`、`DataBits = 7`、`Parity = Parity.Even`、`StopBits = StopBits.One`。
- **連線管理**：`Connect(string portName)`、`Disconnect()`、`IsConnected`、`GetAvailablePorts()`、`Dispose()`。
- **指令建構（靜態方法，與需求檔 100% 吻合）**：
  - `BuildReadYCommand()` → `02 30 30 30 41 30 30 32 03 36 36`
  - `BuildReadXCommand()` → `02 30 30 30 38 30 30 32 03 35 44`
  - `BuildForceYCommand(int index, bool turnOn)` → 支援 `index = 0~15`（對應 `Y0~Y7`, `Y10~Y17`），完整產生需求檔全部 32 組 Force ON (`0x37`) / Force OFF (`0x38`) 封包。
  - `ParseIoResponse(byte[] frame, bool validateChecksum = true)` → 驗證 `STX (0x02)`、`ETX (0x03)` 與 Checksum，將 4 個 ASCII 十六進位字元解析為 `bool[16]`。
- **執行緒安全非同步通訊**：
  - 以 `SemaphoreSlim(1, 1)` 保護 Serial Port 讀寫，避免自動輪詢與按鈕控制衝突。
  - `ReadYAsync(CancellationToken)`、`ReadXAsync(CancellationToken)`、`ForceYAsync(int index, bool turnOn, CancellationToken)`。
  - `CommunicationLogged` 事件：輸出 TX / RX 原始 HEX 字串供 UI 紀錄顯示。

---

### 3. 主監控介面 (`FX3UMonitor/`)

#### [NEW] [MainForm.cs](file:///d:/Antigravity_Temp/261210_QuestionType2/FX3UMonitor/FX3UMonitor/MainForm.cs)
#### [MODIFY] [Program.cs](file:///d:/Antigravity_Temp/261210_QuestionType2/FX3UMonitor/FX3UMonitor/Program.cs)
- **頂部連線控制區**：COM Port 下拉選單、重新整理、固定參數標示（`9600, 7, E, 1`）、連線／斷線按鈕、單次讀取按鈕、自動輪詢開關（預設 300ms）。
- **讀取狀態燈號區（32 顆圓形 LED 燈號）**：
  - 上排 `X0~X7`、`X10~X17`（16 顆）
  - 下排 `Y0~Y7`、`Y10~Y17`（16 顆）
  - ON 亮綠燈（`LimeGreen`）、OFF 熄滅（暗灰色 `DimGray`）。
- **輸出控制區（16 顆 Y 強制切換按鈕）**：
  - 對應 `Y0~Y7` 與 `Y10~Y17`。
  - 畫面內部維護最新讀取到的 `_currentYStates[16]`。
  - 按下按鈕時：若目前 `_currentYStates[i]` 為 `false`（OFF），發送 `Y ON` 指令；若為 `true`（ON），發送 `Y OFF` 指令；完成後立即重新讀取更新燈號。
- **底部通訊紀錄區**：顯示即時 TX / RX HEX 封包與狀態訊息（附清除按鈕）。

---

### 4. 單元測試 (`FX3UMonitor.Tests/`)

#### [NEW] [Fx3uPlcClientTests.cs](file:///d:/Antigravity_Temp/261210_QuestionType2/FX3UMonitor/FX3UMonitor.Tests/Fx3uPlcClientTests.cs)
- 比對 `BuildReadYCommand()`、`BuildReadXCommand()` 與需求檔逐位元組一致。
- 比對 `Y0~Y17` 全部 **32 組 Force ON / OFF 指令**與需求檔逐位元組一致。
- 驗證 `ParseIoResponse()` 解析 `02 35 35 38 34 03 44 39` 正確得出 `0, 2, 4, 6, 12, 17` 為 ON。
- 驗證異常封包（錯誤 Checksum、長度錯誤、無效 STX/ETX、超出索引）正確拋出例外。

---

### 5. 過程與說明文件 (`md/`)

#### [NEW] [03_開發與測試紀錄.md](file:///d:/Antigravity_Temp/261210_QuestionType2/md/03_開發與測試紀錄.md)
記錄實作步驟、建置結果、單元測試通過清單與實機接線操作指南（同時產出 Walkthrough 並同步至 `md/`）。

---

## Verification Plan

### Automated Tests
於 `d:\Antigravity_Temp\261210_QuestionType2\FX3UMonitor` 執行：
```powershell
dotnet build FX3UMonitor.slnx
dotnet test FX3UMonitor.slnx --verbosity normal
```
預期：建置 0 錯誤 0 警告，所有通訊封包比對與解析測試全部通過。

### Manual Verification
1. 使用 Visual Studio 2026 開啟 `FX3UMonitor.slnx` 並執行 `FX3UMonitor`。
2. 確認介面顯示 32 顆燈號（`X0~X7`, `X10~X17`, `Y0~Y7`, `Y10~Y17`）與 16 顆強制輸出按鈕（`Y0~Y7`, `Y10~Y17`）。
3. 連接真實三菱 PLC FX3U 之 COM Port 並連線：
   - 驗證自動輪詢即時更新 X/Y 燈號（ON 亮綠燈、OFF 熄滅）。
   - 驗證點擊 Y 按鈕可依目前讀取狀態自動送出相反的 ON/OFF 指令並即時更新燈號。
