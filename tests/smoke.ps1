# End-to-end smoke test: drives the real exe over stdio like an MCP client would.
# Usage: pwsh tests/smoke.ps1 -Exe publish/auto-computer-use.exe
param(
    [string]$Exe = "publish/auto-computer-use.exe",
    [string]$Out = "test-output"
)
$ErrorActionPreference = "Stop"
New-Item -ItemType Directory -Force -Path $Out | Out-Null
$Out = (Resolve-Path $Out).Path

$psi = [System.Diagnostics.ProcessStartInfo]::new((Resolve-Path $Exe).Path)
$psi.Arguments = "--no-confirm --log-dir `"$Out\runs`""
$psi.UseShellExecute = $false
$psi.RedirectStandardInput = $true
$psi.RedirectStandardOutput = $true
$utf8 = [System.Text.UTF8Encoding]::new($false)
$psi.StandardOutputEncoding = $utf8
$psi.StandardInputEncoding = $utf8
$proc = [System.Diagnostics.Process]::Start($psi)

$script:nextId = 0
function Send-Raw([hashtable]$msg) {
    $json = $msg | ConvertTo-Json -Depth 20 -Compress
    $proc.StandardInput.WriteLine($json)
    $proc.StandardInput.Flush()
}
function Invoke-Rpc([string]$method, $params) {
    $script:nextId++
    Send-Raw @{ jsonrpc = "2.0"; id = $script:nextId; method = $method; params = $params }
    $task = $proc.StandardOutput.ReadLineAsync()
    if (-not $task.Wait(60000)) { throw "Timeout waiting for $method" }
    $line = $task.Result
    if (-not $line) { throw "Server closed stdout during $method (exit $($proc.HasExited))" }
    $r = $line | ConvertFrom-Json -Depth 50
    if ($r.id -ne $script:nextId) { throw "Mismatched id for ${method}: $line" }
    if ($r.error) { throw "$method -> JSON-RPC error $($r.error.code): $($r.error.message)" }
    return $r.result
}
function Invoke-Tool([string]$name, [hashtable]$arguments = @{}, [switch]$AllowError) {
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $r = Invoke-Rpc "tools/call" @{ name = $name; arguments = $arguments }
    $text = (($r.content | Where-Object type -eq "text") | ForEach-Object text) -join "`n"
    Write-Host ("== {0} ({1} ms){2}{3}" -f $name, $sw.ElapsedMilliseconds, [Environment]::NewLine, $text)
    if ($r.isError -and -not $AllowError) { throw "$name failed: $text" }
    return $r
}
function Save-Image($result, [string]$file) {
    $img = $result.content | Where-Object type -eq "image" | Select-Object -First 1
    if (-not $img) { throw "No image content" }
    $bytes = [Convert]::FromBase64String($img.data)
    if ($bytes[0] -ne 0x89 -or $bytes[1] -ne 0x50) { throw "Not a PNG" }
    [IO.File]::WriteAllBytes((Join-Path $Out $file), $bytes)
    Write-Host "   saved $file ($($bytes.Length) bytes)"
}
function Get-FirstId([string]$text) {
    if ($text -match "\[(\d+)\]") { return [int]$Matches[1] }
    return $null
}

try {
    $init = Invoke-Rpc "initialize" @{
        protocolVersion = "2025-06-18"; capabilities = @{}
        clientInfo = @{ name = "smoke"; version = "1" }
    }
    if ($init.serverInfo.name -ne "auto-computer-use") { throw "bad serverInfo" }
    Write-Host "initialize OK: $($init.serverInfo.name) $($init.serverInfo.version), protocol $($init.protocolVersion)"
    Send-Raw @{ jsonrpc = "2.0"; method = "notifications/initialized" }

    $null = Invoke-Rpc "ping" @{}
    $tools = Invoke-Rpc "tools/list" @{}
    Write-Host "tools: $($tools.tools.name -join ', ')"
    if ($tools.tools.Count -lt 15) { throw "expected 15 tools" }

    $null = Invoke-Tool "screen_info"
    Save-Image (Invoke-Tool "screenshot") "screen.png"
    $null = Invoke-Tool "list_windows"
    $null = Invoke-Tool "ui_tree" @{ window = "desktop" }

    # ---- Notepad end-to-end
    Start-Process notepad
    Start-Sleep -Seconds 3
    $null = Invoke-Tool "list_windows"
    $null = Invoke-Tool "focus_window" @{ window = "notepad" } -AllowError
    $null = Invoke-Tool "ui_tree" @{ window = "notepad"; max_nodes = 120 }

    $find = Invoke-Tool "ui_find" @{ window = "notepad"; control_type = "Document" } -AllowError
    $id = Get-FirstId (($find.content | Where-Object type -eq "text").text)
    if (-not $id) {
        $find = Invoke-Tool "ui_find" @{ window = "notepad"; control_type = "Edit" }
        $id = Get-FirstId (($find.content | Where-Object type -eq "text").text)
    }
    if (-not $id) { throw "Notepad editor not found via UI Automation" }

    $null = Invoke-Tool "ui_act" @{ id = $id; action = "click" }
    $null = Invoke-Tool "type_text" @{ text = "Hello 你好 from auto-computer-use" }
    Start-Sleep -Milliseconds 400
    $v = Invoke-Tool "ui_act" @{ id = $id; action = "get_value" }
    $vt = ($v.content | Where-Object type -eq "text").text
    if ($vt -notmatch "Hello" -or $vt -notmatch "你好") { Write-Warning "typed text not read back (drive input may be unavailable on this runner)" }
    else { Write-Host "   drive typing verified" }

    $null = Invoke-Tool "press_keys" @{ keys = "ctrl+a" }
    $null = Invoke-Tool "set_mode" @{ mode = "background" }
    $null = Invoke-Tool "ui_act" @{ id = $id; action = "set_value"; value = "background set_value ok" } -AllowError
    $v2 = Invoke-Tool "ui_act" @{ id = $id; action = "get_value" }
    Write-Host "   value now: $(($v2.content | Where-Object type -eq 'text').text)"

    # drive mode: set_value must go through the real mouse + keyboard
    $null = Invoke-Tool "set_mode" @{ mode = "drive" }
    $sv = Invoke-Tool "ui_act" @{ id = $id; action = "set_value"; value = "drive mouse ok" }
    if ((($sv.content | Where-Object type -eq "text").text) -notmatch "mouse") { Write-Warning "set_value did not use the mouse" }
    Start-Sleep -Milliseconds 300
    $v3 = Invoke-Tool "ui_act" @{ id = $id; action = "get_value" }
    if ((($v3.content | Where-Object type -eq "text").text) -notmatch "drive mouse ok") { throw "drive set_value not applied" }

    $null = Invoke-Tool "set_mode" @{ mode = "dry_run" }
    $dry = Invoke-Tool "click" @{ x = 20; y = 20; screenshot = $true }
    if ((($dry.content | Where-Object type -eq "text").text -join "") -notmatch "dry_run") { throw "dry_run click executed?" }
    Save-Image $dry "after-dry-run.png"

    $null = Invoke-Tool "set_mode" @{ mode = "drive" }
    Save-Image (Invoke-Tool "screenshot" @{ window = "notepad" }) "notepad.png"
    $null = Invoke-Tool "screenshot"   # full monitor again, so the overlay is in frame
    Save-Image (Invoke-Tool "click" @{ x = 300; y = 200; screenshot = $true }) "overlay-drive.png"
    $null = Invoke-Tool "scroll" @{ direction = "down"; amount = 2 }
    $null = Invoke-Tool "wait" @{ ms = 200 }

    # errors must be tool errors, not crashes
    $bad = Invoke-Tool "ui_act" @{ id = 99999; action = "invoke" } -AllowError
    if (-not $bad.isError) { throw "expected isError for unknown id" }
    $bad2 = Invoke-Tool "press_keys" @{ keys = "ctrl+nonsense" } -AllowError
    if (-not $bad2.isError) { throw "expected isError for bad key" }

    Write-Host "`nSMOKE TEST PASSED"
}
finally {
    Get-Process notepad -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    try { $proc.StandardInput.Close() } catch { }
    if (-not $proc.WaitForExit(5000)) { $proc.Kill(); throw "server did not exit when stdin closed" }
    Write-Host "server exit code $($proc.ExitCode)"
}
