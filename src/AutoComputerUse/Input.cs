using System.Diagnostics;

namespace AutoComputerUse;

public enum MouseButton { Left, Right, Middle }

/// <summary>Real mouse / keyboard input through SendInput ("drive" mode).</summary>
public static unsafe class Input
{
    /// <summary>Tag on every event we inject, so our own hooks can tell them apart.</summary>
    public const nint Tag = 0x41435553; // "ACUS"

    public static bool InstantMouse;

    // ------------------------------------------------------------------ mouse

    static void MoveAbs(int x, int y)
    {
        var vs = Screen.VirtualScreen();
        int w = Math.Max(1, vs.Width), h = Math.Max(1, vs.Height);
        // Exact pixel mapping onto the 0..65535 normalized virtual desktop.
        int nx = (int)(((long)(x - vs.Left) * 65536 + w - 1) / w);
        int ny = (int)(((long)(y - vs.Top) * 65536 + h - 1) / h);
        var i = new INPUT { type = W.INPUT_MOUSE };
        i.mi.dx = nx; i.mi.dy = ny;
        i.mi.dwFlags = W.MOUSEEVENTF_MOVE | W.MOUSEEVENTF_ABSOLUTE | W.MOUSEEVENTF_VIRTUALDESK;
        i.mi.dwExtraInfo = Tag;
        User32.SendInput(1, &i, sizeof(INPUT));
    }

    /// <summary>Glides the pointer with a smootherstep curve (~200 Hz), instead of teleporting.</summary>
    public static void MoveTo(int tx, int ty)
    {
        User32.GetCursorPos(out var p);
        double dx = tx - p.X, dy = ty - p.Y;
        double dist = Math.Sqrt(dx * dx + dy * dy);
        Overlay.HaloPing();
        if (InstantMouse || dist < 3) { MoveAbs(tx, ty); return; }

        double dur = Math.Clamp(90 + dist * 0.16, 90, 320);
        var sw = Stopwatch.StartNew();
        int lx = p.X, ly = p.Y;
        while (true)
        {
            Safety.ThrowIfStopped();
            double t = sw.Elapsed.TotalMilliseconds / dur;
            if (t >= 1) break;
            double e = t * t * t * (t * (t * 6 - 15) + 10); // smootherstep
            int x = (int)Math.Round(p.X + dx * e), y = (int)Math.Round(p.Y + dy * e);
            if (x != lx || y != ly) { MoveAbs(x, y); lx = x; ly = y; }
            Overlay.HaloPing();
            Thread.Sleep(4);
        }
        MoveAbs(tx, ty);
    }

    static void Button(MouseButton b, bool down)
    {
        var i = new INPUT { type = W.INPUT_MOUSE };
        i.mi.dwFlags = (b, down) switch
        {
            (MouseButton.Left, true) => W.MOUSEEVENTF_LEFTDOWN,
            (MouseButton.Left, false) => W.MOUSEEVENTF_LEFTUP,
            (MouseButton.Right, true) => W.MOUSEEVENTF_RIGHTDOWN,
            (MouseButton.Right, false) => W.MOUSEEVENTF_RIGHTUP,
            (MouseButton.Middle, true) => W.MOUSEEVENTF_MIDDLEDOWN,
            _ => W.MOUSEEVENTF_MIDDLEUP,
        };
        i.mi.dwExtraInfo = Tag;
        User32.SendInput(1, &i, sizeof(INPUT));
    }

    public static void Click(int x, int y, MouseButton b, int clicks, IReadOnlyList<ushort> modifiers)
    {
        MoveTo(x, y);
        Thread.Sleep(25);
        foreach (var m in modifiers) Key(m, false);
        try
        {
            for (int n = 0; n < clicks; n++)
            {
                Safety.ThrowIfStopped();
                Overlay.Ripple(x, y, Safety.ModeAccent);
                Button(b, true);
                Thread.Sleep(18);
                Button(b, false);
                if (n + 1 < clicks) Thread.Sleep(45);
            }
        }
        finally
        {
            for (int k = modifiers.Count - 1; k >= 0; k--) Key(modifiers[k], true);
            Overlay.HaloPing(1100);
        }
    }

    public static void Drag(int x0, int y0, int x1, int y1, MouseButton b)
    {
        MoveTo(x0, y0);
        Thread.Sleep(30);
        Overlay.Ripple(x0, y0, Safety.ModeAccent);
        Button(b, true);
        try
        {
            Thread.Sleep(60);
            // Nudge so apps register a drag start, then glide.
            MoveAbs(x0 + Math.Sign(x1 - x0) * 4, y0 + Math.Sign(y1 - y0) * 4);
            Thread.Sleep(30);
            MoveTo(x1, y1);
            Thread.Sleep(60);
        }
        finally { Button(b, false); Overlay.Ripple(x1, y1, Safety.ModeAccent); Overlay.HaloPing(1100); }
    }

    public static void Scroll(int x, int y, int dx, int dy)
    {
        MoveTo(x, y);
        Overlay.HaloPing(1200);
        // Smooth: one notch at a time.
        for (int n = 0; n < Math.Abs(dy); n++)
        {
            Safety.ThrowIfStopped();
            var i = new INPUT { type = W.INPUT_MOUSE };
            i.mi.dwFlags = W.MOUSEEVENTF_WHEEL;
            i.mi.mouseData = unchecked((uint)(dy > 0 ? -120 : 120)); // positive dy = scroll down
            i.mi.dwExtraInfo = Tag;
            User32.SendInput(1, &i, sizeof(INPUT));
            Thread.Sleep(28);
        }
        for (int n = 0; n < Math.Abs(dx); n++)
        {
            Safety.ThrowIfStopped();
            var i = new INPUT { type = W.INPUT_MOUSE };
            i.mi.dwFlags = W.MOUSEEVENTF_HWHEEL;
            i.mi.mouseData = unchecked((uint)(dx > 0 ? 120 : -120));
            i.mi.dwExtraInfo = Tag;
            User32.SendInput(1, &i, sizeof(INPUT));
            Thread.Sleep(28);
        }
    }

    // --------------------------------------------------------------- keyboard

    public static void Key(ushort vk, bool up)
    {
        var i = new INPUT { type = W.INPUT_KEYBOARD };
        i.ki.wVk = vk;
        i.ki.wScan = (ushort)User32.MapVirtualKey(vk, 0);
        i.ki.dwFlags = (up ? W.KEYEVENTF_KEYUP : 0) | (Keys.IsExtended(vk) ? W.KEYEVENTF_EXTENDEDKEY : 0);
        i.ki.dwExtraInfo = Tag;
        User32.SendInput(1, &i, sizeof(INPUT));
    }

    public static void Combo(Keys.Chord chord)
    {
        foreach (var m in chord.Modifiers) { Key(m, false); Thread.Sleep(8); }
        try
        {
            Key(chord.Key, false);
            Thread.Sleep(12);
            Key(chord.Key, true);
        }
        finally
        {
            for (int k = chord.Modifiers.Count - 1; k >= 0; k--) { Thread.Sleep(8); Key(chord.Modifiers[k], true); }
        }
    }

    /// <summary>Types text as Unicode packets: works with any keyboard layout and bypasses IME composition.</summary>
    public static void Type(string text)
    {
        var batch = new List<INPUT>(64);
        void Flush()
        {
            if (batch.Count == 0) return;
            var arr = batch.ToArray();
            fixed (INPUT* p = arr) User32.SendInput((uint)arr.Length, p, sizeof(INPUT));
            batch.Clear();
            Thread.Sleep(6);
        }

        foreach (var ch in text.Replace("\r\n", "\n"))
        {
            Safety.ThrowIfStopped();
            if (ch == '\n' || ch == '\t')
            {
                Flush();
                Key(ch == '\n' ? (ushort)0x0D : (ushort)0x09, false);
                Key(ch == '\n' ? (ushort)0x0D : (ushort)0x09, true);
                Thread.Sleep(6);
                continue;
            }
            foreach (var up in new[] { false, true })
            {
                var i = new INPUT { type = W.INPUT_KEYBOARD };
                i.ki.wScan = ch;
                i.ki.dwFlags = W.KEYEVENTF_UNICODE | (up ? W.KEYEVENTF_KEYUP : 0);
                i.ki.dwExtraInfo = Tag;
                batch.Add(i);
            }
            if (batch.Count >= 32) Flush();
        }
        Flush();
    }
}

/// <summary>"background" mode: window messages, the user's real pointer and focus are left alone.</summary>
public static class BackgroundInput
{
    public static nint LastTarget;

    public static nint Click(int x, int y, MouseButton b, int clicks)
    {
        var hwnd = User32.WindowFromPoint(new POINT(x, y));
        if (hwnd == 0) throw new ToolError("No window under that point.");
        User32.GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == (uint)Environment.ProcessId) throw new ToolError("Point is covered by the overlay; try again.");
        var pt = new POINT(x, y);
        User32.ScreenToClient(hwnd, ref pt);
        nint lp = W.MakeLParam(pt.X, pt.Y);
        var (down, upMsg, dbl, mk) = b switch
        {
            MouseButton.Right => (W.WM_RBUTTONDOWN, W.WM_RBUTTONUP, 0x206u, (nint)2),
            MouseButton.Middle => (W.WM_MBUTTONDOWN, W.WM_MBUTTONUP, 0x209u, (nint)0x10),
            _ => (W.WM_LBUTTONDOWN, W.WM_LBUTTONUP, W.WM_LBUTTONDBLCLK, (nint)1),
        };
        User32.PostMessage(hwnd, W.WM_MOUSEMOVE, 0, lp);
        for (int n = 0; n < clicks; n++)
        {
            User32.PostMessage(hwnd, n == 1 ? dbl : down, mk, lp);
            User32.PostMessage(hwnd, upMsg, 0, lp);
        }
        LastTarget = User32.GetAncestor(hwnd, W.GA_ROOT);
        return hwnd;
    }

    public static void Scroll(int x, int y, int dx, int dy)
    {
        var hwnd = User32.WindowFromPoint(new POINT(x, y));
        if (hwnd == 0) throw new ToolError("No window under that point.");
        nint lp = W.MakeLParam(x, y); // wheel messages use screen coordinates
        for (int n = 0; n < Math.Abs(dy); n++)
            User32.PostMessage(hwnd, W.WM_MOUSEWHEEL, (nint)((dy > 0 ? -120 : 120) << 16), lp);
        for (int n = 0; n < Math.Abs(dx); n++)
            User32.PostMessage(hwnd, W.WM_MOUSEHWHEEL, (nint)((dx > 0 ? 120 : -120) << 16), lp);
    }

    static unsafe nint FocusTarget(nint window)
    {
        if (window == 0) window = LastTarget;
        if (window == 0) throw new ToolError("Background mode needs a target: pass `window`, or click inside the window first.");
        uint tid = User32.GetWindowThreadProcessId(window, out _);
        var gti = new GUITHREADINFO { cbSize = (uint)sizeof(GUITHREADINFO) };
        if (User32.GetGUIThreadInfo(tid, &gti) != 0 && gti.hwndFocus != 0) return gti.hwndFocus;
        return window;
    }

    public static void Type(string text, nint window)
    {
        var target = FocusTarget(window);
        foreach (var ch in text.Replace("\r\n", "\n"))
        {
            Safety.ThrowIfStopped();
            User32.PostMessage(target, W.WM_CHAR, ch == '\n' ? 13 : ch, 1);
        }
    }

    public static void Key(Keys.Chord chord, nint window)
    {
        if (chord.Modifiers.Count > 0)
            throw new ToolError("Background mode cannot send modifier shortcuts reliably. Use ui_act, or set_mode drive.");
        var target = FocusTarget(window);
        uint scan = User32.MapVirtualKey(chord.Key, 0);
        User32.PostMessage(target, W.WM_KEYDOWN, chord.Key, (nint)(1 | (scan << 16)));
        User32.PostMessage(target, W.WM_KEYUP, chord.Key, (nint)(1 | (scan << 16) | 0xC0000000u));
    }
}

public static class Keys
{
    public sealed record Chord(IReadOnlyList<ushort> Modifiers, ushort Key, string Text);

    static readonly Dictionary<string, ushort> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ctrl"] = 0x11, ["control"] = 0x11, ["shift"] = 0x10, ["alt"] = 0x12, ["menu"] = 0x12, ["option"] = 0x12,
        ["win"] = 0x5B, ["windows"] = 0x5B, ["super"] = 0x5B, ["meta"] = 0x5B, ["cmd"] = 0x5B, ["command"] = 0x5B,
        ["enter"] = 0x0D, ["return"] = 0x0D, ["tab"] = 0x09, ["esc"] = 0x1B, ["escape"] = 0x1B, ["space"] = 0x20,
        ["backspace"] = 0x08, ["back"] = 0x08, ["delete"] = 0x2E, ["del"] = 0x2E, ["insert"] = 0x2D, ["ins"] = 0x2D,
        ["home"] = 0x24, ["end"] = 0x23, ["pageup"] = 0x21, ["pgup"] = 0x21, ["pagedown"] = 0x22, ["pgdn"] = 0x22,
        ["up"] = 0x26, ["down"] = 0x28, ["left"] = 0x25, ["right"] = 0x27,
        ["arrowup"] = 0x26, ["arrowdown"] = 0x28, ["arrowleft"] = 0x25, ["arrowright"] = 0x27,
        ["capslock"] = 0x14, ["numlock"] = 0x90, ["scrolllock"] = 0x91, ["pause"] = 0x13,
        ["printscreen"] = 0x2C, ["prtsc"] = 0x2C, ["apps"] = 0x5D, ["contextmenu"] = 0x5D,
        ["volumeup"] = 0xAF, ["volumedown"] = 0xAE, ["volumemute"] = 0xAD, ["mute"] = 0xAD,
        ["playpause"] = 0xB3, ["nexttrack"] = 0xB0, ["prevtrack"] = 0xB1, ["stop"] = 0xB2,
        ["plus"] = 0xBB, ["minus"] = 0xBD, ["comma"] = 0xBC, ["period"] = 0xBE,
    };

    static readonly HashSet<ushort> Mods = [0x10, 0x11, 0x12, 0x5B];

    static readonly HashSet<ushort> Extended =
        [0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2C, 0x2D, 0x2E, 0x5B, 0x5C, 0x5D, 0x6F, 0x90, 0xA3, 0xA5,
         0xAD, 0xAE, 0xAF, 0xB0, 0xB1, 0xB2, 0xB3];

    public static bool IsExtended(ushort vk) => Extended.Contains(vk);

    /// <summary>Parses "ctrl+shift+s", "alt+f4", "enter", "win+r", "a", "?".</summary>
    public static Chord Parse(string spec)
    {
        var s = spec.Trim();
        if (s.Length == 0) throw new ToolError("Empty key.");
        // allow "ctrl++" for the plus key
        var parts = s == "+" ? ["+"] : s.EndsWith("++") ? [.. s[..^2].Split('+'), "+"] : s.Split('+');
        var mods = new List<ushort>();
        ushort key = 0;
        for (int i = 0; i < parts.Length; i++)
        {
            var p = parts[i].Trim();
            ushort vk = Resolve(p, out var needShift);
            bool last = i == parts.Length - 1;
            if (!last)
            {
                if (!Mods.Contains(vk)) throw new ToolError($"\"{p}\" is not a modifier (ctrl/shift/alt/win).");
                if (!mods.Contains(vk)) mods.Add(vk);
            }
            else
            {
                key = vk;
                if (needShift && !mods.Contains(0x10)) mods.Add(0x10);
            }
        }
        return new Chord(mods, key, s.ToLowerInvariant());
    }

    static ushort Resolve(string p, out bool needShift)
    {
        needShift = false;
        if (Names.TryGetValue(p, out var vk)) return vk;
        if (p.Length >= 2 && (p[0] == 'f' || p[0] == 'F') && int.TryParse(p.AsSpan(1), out var fn) && fn is >= 1 and <= 24)
            return (ushort)(0x70 + fn - 1);
        if (p.Length == 1)
        {
            char c = p[0];
            if (c is >= 'a' and <= 'z') return (ushort)char.ToUpperInvariant(c);
            if (c is >= 'A' and <= 'Z') return c;
            if (c is >= '0' and <= '9') return c;
            short r = User32.VkKeyScan(c);
            if (r != -1)
            {
                needShift = ((r >> 8) & 1) != 0;
                return (ushort)(r & 0xFF);
            }
        }
        throw new ToolError($"Unknown key \"{p}\". Examples: enter, tab, esc, ctrl+c, alt+f4, win+r, pagedown, f5.");
    }
}
