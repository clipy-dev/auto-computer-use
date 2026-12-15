第一個版本。讓 Claude、Cursor 這些支援 MCP 的 AI 直接操作你的 Windows 電腦。

## 下載
下面的 `auto-computer-use.exe`（約 2.8 MB，不用安裝 .NET）。放到固定位置後點兩下，它會印出 Claude Desktop／Claude Code／Cursor 的設定方式。

## 有什麼
- 截圖（整個螢幕、單一螢幕或單一視窗，被擋住的視窗也能截）
- 用 UI Automation 讀出按鈕、輸入框，直接按下或填入
- 點擊、拖曳、捲動、打字（中文可）、快捷鍵，滑鼠是滑過去的
- 三種模式：drive（真的滑鼠鍵盤）／background（不碰你的滑鼠）／dry_run（只預覽）
- 連按兩次 Esc 緊急停止；你在用滑鼠鍵盤時會先停；寄出、刪除、付款這類動作會先跳視窗問你
- 不連網，紀錄只存在 `%LOCALAPPDATA%\auto-computer-use\runs`

## 需求
Windows 10 / 11（x64）

## 已知限制
- background 模式的點擊靠視窗訊息，Chrome、Electron 這類 App 不一定吃得到，這時候用 ui_act 或切回 drive
- Windows SmartScreen 可能會擋第一次執行（exe 沒有簽章），按「其他資訊 → 仍要執行」
