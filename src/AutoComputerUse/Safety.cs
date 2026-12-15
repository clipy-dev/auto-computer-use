using System.Text.RegularExpressions;

namespace AutoComputerUse;

public enum Mode { Drive, Background, DryRun }

public class ToolError(string message) : Exception(message);

public sealed class StoppedError() : ToolError(
    "STOPPED: the user pressed Esc twice (emergency stop). Do not retry or continue. Tell the user you stopped and ask what to do.");

public static partial class Safety
{
    public static Mode Mode = Mode.Drive;
    public static Mode StartMode = Mode.Drive;
    public static bool ConfirmRisky = true;
    public static int IdleMs = 1200;

    static volatile bool _stopped;
    static long _lastUserInput;

    public static bool Stopped => _stopped;
    public static long LastUserInput => Interlocked.Read(ref _lastUserInput);

    public static void MarkUserInput(long now) => Interlocked.Exchange(ref _lastUserInput, now);

    public static void TriggerStop()
    {
        if (_stopped) return;
        _stopped = true;
        Overlay.Status("已緊急停止 AI 操作", Accent.Stop);
        Log.Info("emergency stop (Esc x2)");
    }

    public static void ThrowIfStopped()
    {
        if (_stopped) throw new StoppedError();
    }

    public static Accent ModeAccent => Mode switch
    {
        Mode.Background => Accent.Background,
        Mode.DryRun => Accent.DryRun,
        _ => Accent.Drive,
    };

    public static string ModeName(Mode m) => m switch
    {
        Mode.Background => "background",
        Mode.DryRun => "dry_run",
        _ => "drive",
    };

    public static Mode ParseMode(string s) => s.Trim().ToLowerInvariant().Replace('-', '_') switch
    {
        "drive" => Mode.Drive,
        "background" or "bg" => Mode.Background,
        "dry_run" or "dryrun" or "dry" => Mode.DryRun,
        _ => throw new ToolError($"Unknown mode \"{s}\". Use drive, background or dry_run."),
    };

    /// <summary>
    /// Runs before every action that changes something on screen.
    /// 1) emergency stop  2) wait while the human is using mouse/keyboard  3) confirm risky actions.
    /// </summary>
    public static void Gate(string what, string? risk, POINT? at = null)
    {
        Overlay.Activity(at);
        if (_stopped)
        {
            bool resume = Ask("Auto Computer Use",
                "你剛剛按了兩次 Esc 緊急停止。\n\nAI 現在想繼續：" + what + "\n\n要讓 AI 繼續控制電腦嗎？",
                at);
            if (!resume) throw new StoppedError();
            _stopped = false;
            Log.Info("resumed by user");
        }

        if (Mode != Mode.Background) WaitForIdle(at);

        if (risk is not null && ConfirmRisky)
        {
            bool ok = Ask("Auto Computer Use — 需要你確認",
                $"AI 想要執行：{what}\n\n原因：{risk}\n\n允許這一步嗎？（60 秒內沒回應會自動拒絕）", at);
            if (!ok)
                throw new ToolError($"The user declined this action ({risk}). Do not retry it; ask the user how to proceed.");
        }
    }

    static void WaitForIdle(POINT? at)
    {
        long start = Environment.TickCount64;
        bool shown = false;
        while (Environment.TickCount64 - LastUserInput < IdleMs)
        {
            if (!shown) { Overlay.Status("你正在使用電腦，AI 暫停中…", Accent.Warn, at); shown = true; }
            if (Environment.TickCount64 - start > 6000)
                throw new ToolError("Paused: the user is actively using the mouse/keyboard. Wait a moment, then try again (or use set_mode background).");
            Thread.Sleep(100);
            ThrowIfStopped();
        }
    }

    /// <summary>Native Yes/No dialog to the human. The model cannot answer it: the tool call is blocked meanwhile.</summary>
    public static bool Ask(string title, string body, POINT? at = null)
    {
        Overlay.Status("等待你確認…", Accent.Warn, at, sticky: true);
        Overlay.ActivityHold(true);
        try
        {
            uint flags = W.MB_YESNO | W.MB_ICONWARNING | W.MB_DEFBUTTON2 | W.MB_TOPMOST | W.MB_SETFOREGROUND;
            int r;
            try { r = User32.MessageBoxTimeout(0, body, title, flags, 0, 60_000); }
            catch (EntryPointNotFoundException) { r = User32.MessageBox(0, body, title, flags); }
            Log.Info($"confirm \"{title}\" -> {(r == W.IDYES ? "yes" : "no")}");
            return r == W.IDYES;
        }
        finally { Overlay.Release(); Overlay.ActivityHold(false); }
    }

    // ----------------------------------------------------------- risk heuristics

    [GeneratedRegex(@"\b(send|delete|remove|buy|purchase|pay|payment|checkout|check out|place order|order now|transfer|uninstall|format|publish|post|submit|erase|wipe|reset|sign out|log out|deactivate|close account)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RiskyEn();

    static readonly string[] RiskyZh =
    [
        "傳送", "送出", "發送", "寄出", "刪除", "移除", "購買", "付款", "結帳", "下單", "轉帳", "匯款", "解除安裝",
        "格式化", "發布", "發佈", "提交", "清除", "重設", "登出", "删除", "发送", "购买", "支付", "结账", "转账",
        "卸载", "发布", "提交", "注销",
    ];

    /// <summary>Returns a short reason when the target text looks irreversible, else null.</summary>
    public static string? RiskOf(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = RiskyEn().Match(text);
        if (m.Success) return $"目標控制項看起來是「{m.Value}」，可能無法復原";
        foreach (var z in RiskyZh)
            if (text.Contains(z, StringComparison.Ordinal)) return $"目標控制項看起來是「{z}」，可能無法復原";
        return null;
    }

    public static string? RiskOfKeys(Keys.Chord chord)
    {
        bool shift = chord.Modifiers.Contains((ushort)0x10), alt = chord.Modifiers.Contains((ushort)0x12), ctrl = chord.Modifiers.Contains((ushort)0x11);
        if (alt && chord.Key == 0x73) return "Alt+F4 會關閉視窗，可能遺失未存檔的內容";
        if (shift && !ctrl && chord.Key == 0x2E) return "Shift+Delete 會永久刪除，不經過資源回收筒";
        if (ctrl && shift && chord.Key == 0x2E) return "Ctrl+Shift+Delete 會清除瀏覽資料";
        return null;
    }
}

public static class Log
{
    public static void Info(string s) => Console.Error.WriteLine("[auto-computer-use] " + s);
    public static void Error(string s) => Console.Error.WriteLine("[auto-computer-use] ERROR " + s);
}
