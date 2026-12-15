<p align="center"><img src="assets/icon.png" width="112" alt="Auto Computer Use"></p>

<h1 align="center">Auto Computer Use</h1>

<p align="center">
在本機執行的 Windows「電腦操作」MCP server：讓 Claude、Cursor、Codex 等 AI 看見你的螢幕，並幫你點擊和打字。<br>
單一 <code>.exe</code>、不需要安裝 .NET、不連網、沒有遙測。
</p>

---

## 特色

- **單一原生 exe**：C# + NativeAOT 編譯，雙擊就能看到設定方式，不用裝任何執行環境。
- **本機 stdio MCP**：不開網路埠，只透過標準輸入輸出跟 MCP 用戶端溝通。
- **看得懂介面，不只看像素**：`ui_tree` / `ui_find` 用 Windows UI Automation 把按鈕、輸入框讀成文字，`ui_act` 直接「按下」或「填入」，精準又省 token。
- **三種模式**
  - `drive`：用真的滑鼠和鍵盤操作（滑鼠以平滑曲線移動，不瞬移）。
  - `background`：用 UI Automation 和視窗訊息操作，**不搶你的滑鼠**，你可以同時做自己的事。
  - `dry_run`：只在螢幕上預覽要做什麼，完全不執行。
- **看得到 AI 在做什麼**：AI 操作時螢幕四周亮起藍色邊框，游標周圍有藍色漸層光圈，點擊會擴散波紋；drive 模式一律用你的實體滑鼠去點。
- **平滑的畫面**：浮動狀態膠囊、光圈和點擊漣漪用 SDF 逐像素抗鋸齒繪製，邊緣光滑；支援 Per-Monitor V2 高 DPI，在 125% / 150% / 200% 縮放下都清晰。浮層不會出現在 AI 拿到的截圖裡。
- **中文友善**：`type_text` 用 Unicode 輸入，中文、日文、emoji 都能打，不受輸入法影響。

## 安全機制

| 機制 | 說明 |
|---|---|
| **Esc 連按兩次** | 1 秒內按兩次 Esc 立刻緊急停止，之後 AI 的每個動作都會被拒絕，直到你在對話框按「是」才恢復。 |
| **你在用電腦時自動暫停** | 偵測到你本人在動滑鼠或打字（不是程式注入的輸入），AI 會等你停下來才繼續。 |
| **危險動作要你確認** | 目標看起來是「傳送、刪除、購買、付款、結帳、轉帳、Send、Delete、Buy…」，或要在密碼欄位輸入、按 Alt+F4 / Shift+Delete 時，會跳出 Windows 對話框。只有你能回答，60 秒沒回應就自動拒絕。 |
| **本機紀錄** | 每次呼叫的耗時寫在 `%LOCALAPPDATA%\auto-computer-use\runs\*.jsonl`；輸入的文字只記長度，不記內容。 |

## 安裝

1. 到 [Releases](../../releases) 下載 `auto-computer-use.exe`（或到 Actions 下載最新建置）。
2. 放到固定位置，例如 `C:\Tools\auto-computer-use.exe`。
3. 雙擊執行一次，它會印出設定片段。也可以在命令列執行 `auto-computer-use.exe --config`。

**Claude Desktop**（`%APPDATA%\Claude\claude_desktop_config.json`）或 **Cursor**（`mcp.json`）：

```json
{
  "mcpServers": {
    "auto-computer-use": {
      "command": "C:\\Tools\\auto-computer-use.exe",
      "args": []
    }
  }
}
```

**Claude Code**：

```powershell
claude mcp add auto-computer-use -- "C:\Tools\auto-computer-use.exe"
```

想先保守一點，可以加 `"args": ["--mode", "dry_run"]`。之後 AI 要切換到 `drive` 模式時會先問你。

## 工具一覽

| 工具 | 用途 |
|---|---|
| `screenshot` | 截圖（預設是前景視窗所在的螢幕；也可指定 `monitor`、`window`、`all_monitors`）。被遮住的視窗也能截。 |
| `screen_info` | 螢幕、DPI、游標、前景視窗、目前模式與安全狀態 |
| `list_windows` / `focus_window` | 列出視窗 / 切換到某個視窗 |
| `ui_tree` / `ui_find` | 用文字讀出控制項：`[id] Button "儲存" @x,y` |
| `ui_act` | 對控制項執行 `invoke`、`click`、`set_value`、`get_value`、`toggle`、`select`、`expand`、`focus`… |
| `click` / `move_mouse` / `drag` / `scroll` | 滑鼠操作，座標用最近一張截圖的像素 |
| `type_text` / `press_keys` | 打字、快捷鍵（`ctrl+s`、`alt+tab`、`win+r`…） |
| `wait` / `set_mode` | 等待畫面穩定 / 切換模式 |

所有動作都能加 `"screenshot": true`，做完後直接回傳一張新截圖，少一次來回。

## 命令列選項

```
--mode drive|background|dry_run   啟動模式（預設 drive）
--no-confirm                      危險動作不跳確認（不建議）
--no-overlay                      不顯示浮動膠囊和點擊漣漪
--no-hooks                        關閉 Esc×2 緊急停止與使用者活動偵測
--instant-mouse                   滑鼠瞬移，不做平滑移動
--log-dir <dir> / --no-log        紀錄位置 / 不寫紀錄
--config                          印出 MCP 設定片段
```

## 從原始碼建置

需要 Windows 10/11 與 .NET 8 SDK（NativeAOT 需要 Visual Studio 的「使用 C++ 的桌面開發」工作負載）。

```powershell
dotnet publish src/AutoComputerUse/AutoComputerUse.csproj -c Release -r win-x64 -o publish
pwsh tests/smoke.ps1 -Exe publish/auto-computer-use.exe   # 端對端測試
```

圖示由 `tools/make_icon.py` 用向量繪製產生，每個尺寸（16–256 px）都原生抗鋸齒繪製。

## 架構

```
MCP 用戶端 (Claude / Cursor / Codex)
        │ stdio JSON-RPC
        ▼
 McpServer ─► Tools ─► Safety.Gate（緊急停止 → 等你停手 → 危險確認）
                 │
     ┌───────────┼──────────────┬───────────────┐
  Screen       Input        BackgroundInput     Uia
 (GDI 截圖、   (SendInput、   (視窗訊息，        (UI Automation
  面積平均縮圖、 平滑移動、     不動游標)          COM vtable)
  PNG 編碼)     Unicode 打字)
                 │
              Overlay（分層視窗 + SDF 抗鋸齒、低階鍵鼠 hook）
```

## 致謝

靈感來自 [walidboulanouar/freefall](https://github.com/walidboulanouar/freefall)（macOS 語音與螢幕代理，MIT）。本專案是為 Windows 從頭重寫的 MCP server，沒有使用其原始碼。

## 授權

GPL-3.0，見 [LICENSE](LICENSE)。
