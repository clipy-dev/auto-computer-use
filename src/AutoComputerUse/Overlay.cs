using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AutoComputerUse;

public enum Accent { Drive, Background, DryRun, Warn, Stop }

/// <summary>
/// On-screen companion: a floating status capsule and click ripples.
/// Per-pixel-alpha layered windows rendered with SDF anti-aliasing (smooth edges, no jaggies),
/// click-through, never focused, and excluded from screenshots so the model never sees them.
/// Also owns the low-level input hooks (Esc×2 kill switch, "user is moving the mouse" detection).
/// </summary>
public static unsafe class Overlay
{
    public static bool Enabled = true;
    public static bool HooksEnabled = true;

    static uint _tid;
    static readonly ConcurrentQueue<Action> Queue = new();
    static readonly ManualResetEventSlim Ready = new();
    static nint _pill, _ripple, _kbHook, _msHook;
    static readonly Stopwatch Clock = Stopwatch.StartNew();
    static bool _timer;

    // ----------------------------------------------------------- public API (any thread)

    public static void Start()
    {
        if (!Enabled && !HooksEnabled) return;
        var t = new Thread(Run) { IsBackground = true, Name = "overlay" };
        t.Start();
        Ready.Wait(3000);
    }

    static void Post(Action a)
    {
        if (_tid == 0) return;
        Queue.Enqueue(a);
        User32.PostThreadMessage(_tid, W.WM_APP, 0, 0);
    }

    /// <summary>Shows the capsule near the given screen point's monitor (or the cursor's).</summary>
    public static void Status(string text, Accent accent, POINT? near = null, bool sticky = false)
    {
        if (!Enabled) return;
        var at = near ?? Cursor();
        Post(() => SetPill(text, accent, at, sticky));
    }

    public static void Ripple(int x, int y, Accent accent)
    {
        if (!Enabled) return;
        Post(() => StartRipple(x, y, accent));
    }

    public static void Release()
    {
        if (!Enabled) return;
        Post(() => { _pillSticky = false; _pillHoldUntil = Now + 900; Animate(); });
    }

    static POINT Cursor() { User32.GetCursorPos(out var p); return p; }
    static double Now => Clock.Elapsed.TotalMilliseconds;

    // ----------------------------------------------------------- overlay thread

    static void Run()
    {
        try
        {
            _tid = Kernel32.GetCurrentThreadId();
            nint inst = Kernel32.GetModuleHandle(0);
            if (Enabled)
            {
                fixed (char* cls = "ACU_Overlay")
                fixed (char* name = "Auto Computer Use")
                {
                    var wc = new WNDCLASSEXW
                    {
                        cbSize = (uint)sizeof(WNDCLASSEXW),
                        lpfnWndProc = (nint)(delegate* unmanaged<nint, uint, nint, nint, nint>)&WndProc,
                        hInstance = inst,
                        lpszClassName = (nint)cls,
                    };
                    User32.RegisterClassEx(&wc);
                    uint ex = W.WS_EX_LAYERED | W.WS_EX_TRANSPARENT | W.WS_EX_TOPMOST | W.WS_EX_TOOLWINDOW | W.WS_EX_NOACTIVATE;
                    _pill = User32.CreateWindowEx(ex, cls, name, W.WS_POPUP, 0, 0, 1, 1, 0, 0, inst, 0);
                    _ripple = User32.CreateWindowEx(ex, cls, name, W.WS_POPUP, 0, 0, 1, 1, 0, 0, inst, 0);
                    // Hidden from screenshots so the model only sees the real UI.
                    // ACU_OVERLAY_IN_CAPTURE=1 shows it (used by CI to check the rendering).
                    if (Environment.GetEnvironmentVariable("ACU_OVERLAY_IN_CAPTURE") != "1")
                    {
                        User32.SetWindowDisplayAffinity(_pill, W.WDA_EXCLUDEFROMCAPTURE);
                        User32.SetWindowDisplayAffinity(_ripple, W.WDA_EXCLUDEFROMCAPTURE);
                    }
                }
            }
            if (HooksEnabled)
            {
                _kbHook = User32.SetWindowsHookEx(W.WH_KEYBOARD_LL, &KeyboardHook, inst, 0);
                _msHook = User32.SetWindowsHookEx(W.WH_MOUSE_LL, &MouseHook, inst, 0);
            }
        }
        catch (Exception e) { Log.Error("overlay init: " + e.Message); }
        finally { Ready.Set(); }

        MSG msg;
        while (User32.GetMessage(&msg, 0, 0, 0) > 0)
        {
            if (msg.hwnd == 0 && msg.message == W.WM_APP)
            {
                while (Queue.TryDequeue(out var a))
                {
                    try { a(); } catch (Exception e) { Log.Error("overlay: " + e.Message); }
                }
                continue;
            }
            User32.TranslateMessage(&msg);
            User32.DispatchMessage(&msg);
        }
    }

    [UnmanagedCallersOnly]
    static nint WndProc(nint hwnd, uint msg, nint w, nint l)
    {
        if (msg == W.WM_TIMER)
        {
            try { Animate(); } catch (Exception e) { Log.Error("animate: " + e.Message); }
            return 0;
        }
        if (msg == 0x84 /* WM_NCHITTEST */) return -1; // HTTRANSPARENT
        return User32.DefWindowProc(hwnd, msg, w, l);
    }

    static void EnsureTimer()
    {
        if (_timer || _pill == 0) return;
        User32.SetTimer(_pill, 1, 15, 0);
        _timer = true;
    }

    static void Animate()
    {
        bool busy = false;
        busy |= TickPill();
        busy |= TickRipple();
        if (!busy && _timer) { User32.KillTimer(_pill, 1); _timer = false; }
    }

    // ----------------------------------------------------------- capsule

    static string _pillText = "";
    static Accent _pillAccent;
    static bool _pillSticky;
    static double _pillHoldUntil, _pillShownAt;
    static float _pillAlpha;          // animated 0..1
    static bool _pillVisible;
    static RECT _pillWork;
    static float _pillScale = 1;
    static (byte[] cov, int w, int h) _txtMain, _txtHint;

    static void SetPill(string text, Accent accent, POINT near, bool sticky)
    {
        var (work, dpi) = MonitorWork(near);
        float scale = dpi / 96f;
        if (text != _pillText || Math.Abs(scale - _pillScale) > 0.01f)
        {
            _txtMain = TextMask(text, 13.5f * scale, true);
            _txtHint = TextMask(accent == Accent.Stop ? "已停止" : "Esc ×2 停止", 12f * scale, false);
        }
        _pillText = text;
        _pillAccent = accent;
        _pillSticky = sticky;
        _pillWork = work;
        _pillScale = scale;
        _pillHoldUntil = Now + (accent == Accent.Stop ? 3500 : 1800);
        if (!_pillVisible) _pillShownAt = Now;
        _pillVisible = true;
        EnsureTimer();
        Animate();
    }

    static bool TickPill()
    {
        if (_pill == 0) return false;
        bool want = _pillSticky || Now < _pillHoldUntil;
        float target = want ? 1 : 0;
        float speed = want ? 0.16f : 0.10f;
        _pillAlpha += (target - _pillAlpha) * speed * 2.2f;
        if (Math.Abs(target - _pillAlpha) < 0.01f) _pillAlpha = target;

        if (_pillAlpha <= 0 && !want)
        {
            if (_pillVisible) { User32.ShowWindow(_pill, W.SW_HIDE); _pillVisible = false; }
            return false;
        }
        RenderPill();
        return want ? true : _pillAlpha > 0;
    }

    static void RenderPill()
    {
        float s = _pillScale;
        float m = 18 * s, h = 36 * s, padL = 14 * s, dot = 8 * s, gap = 9 * s, padR = 16 * s, div = 10 * s;
        float contentW = padL + dot + gap + _txtMain.w + div * 2 + 1 * s + _txtHint.w + padR;
        int w = (int)MathF.Ceiling(contentW + m * 2), hh = (int)MathF.Ceiling(h + m * 2);

        var accent = AccentColor(_pillAccent);
        float pulse = _pillAccent is Accent.Warn or Accent.Stop || _pillSticky
            ? 0.5f + 0.5f * MathF.Sin((float)(Now - _pillShownAt) / 260f)
            : 0.5f + 0.5f * MathF.Sin((float)(Now - _pillShownAt) / 420f);

        var c = new Canvas(w, hh);
        float cx = w / 2f, cy = hh / 2f;
        var body = Canvas.RoundRect(cx, cy, contentW / 2, h / 2, h / 2);
        var shadow = Canvas.RoundRect(cx, cy + 3 * s, contentW / 2, h / 2, h / 2);
        c.Soft(shadow, new Rgba(0, 0, 0, 0.32f), 12 * s);
        c.Fill(body, Rgba.Hex(0x18181B, 0.92f));
        c.Stroke(Canvas.RoundRect(cx, cy, contentW / 2 - 0.5f * s, h / 2 - 0.5f * s, h / 2 - 0.5f * s), new Rgba(1, 1, 1, 0.10f), 1 * s);

        float x = cx - contentW / 2 + padL;
        float dcx = x + dot / 2;
        c.Soft(Canvas.Circle(dcx, cy, dot * 0.55f), accent.WithA(0.20f + 0.25f * pulse), 5 * s);
        c.Fill(Canvas.Circle(dcx, cy, dot / 2), accent);
        x += dot + gap;
        c.Mask(_txtMain.cov, _txtMain.w, _txtMain.h, (int)MathF.Round(x), (int)MathF.Round(cy - _txtMain.h / 2f), new Rgba(1, 1, 1, 0.96f));
        x += _txtMain.w + div;
        c.Fill(Canvas.RoundRect(x + 0.5f * s, cy, 0.5f * s, 7 * s, 0.5f * s), new Rgba(1, 1, 1, 0.18f));
        x += 1 * s + div;
        c.Mask(_txtHint.cov, _txtHint.w, _txtHint.h, (int)MathF.Round(x), (int)MathF.Round(cy - _txtHint.h / 2f), new Rgba(1, 1, 1, 0.55f));

        // Ease-out slide from slightly above.
        float e = 1 - (1 - _pillAlpha) * (1 - _pillAlpha);
        int px = _pillWork.Left + (_pillWork.Width - w) / 2;
        int py = _pillWork.Top + (int)(14 * s - m - (1 - e) * 8 * s);
        Present(_pill, c, px, py, (byte)(Math.Clamp(e, 0, 1) * 255));
    }

    // ----------------------------------------------------------- ripple

    static double _ripStart = -1, _ripDur;
    static int _ripX, _ripY;
    static Accent _ripAccent;
    static float _ripScale = 1;

    static void StartRipple(int x, int y, Accent accent)
    {
        var (_, dpi) = MonitorWork(new POINT(x, y));
        _ripScale = dpi / 96f;
        _ripX = x; _ripY = y; _ripAccent = accent;
        _ripStart = Now;
        _ripDur = accent == Accent.DryRun ? 900 : 480;
        EnsureTimer();
        Animate();
    }

    static bool TickRipple()
    {
        if (_ripple == 0 || _ripStart < 0) return false;
        double t = (Now - _ripStart) / _ripDur;
        if (t >= 1)
        {
            User32.ShowWindow(_ripple, W.SW_HIDE);
            _ripStart = -1;
            return false;
        }
        float s = _ripScale, R = 48 * s;
        int size = (int)MathF.Ceiling(R * 2);
        var c = new Canvas(size, size);
        float k = (float)t, eo = 1 - MathF.Pow(1 - k, 3);
        float fade = MathF.Pow(1 - k, 1.4f);
        var accent = AccentColor(_ripAccent);
        float r = 5 * s + eo * 30 * s;
        var ring = Canvas.Circle(R, R, r);
        c.Stroke(ring, new Rgba(0, 0, 0, 0.22f * fade), 5 * s);          // halo for light backgrounds
        c.Stroke(ring, accent.WithA(0.95f * fade), 2.2f * s);
        float dotA = MathF.Pow(1 - k, 0.7f);
        c.Soft(Canvas.Circle(R, R, 5 * s), accent.WithA(0.35f * dotA), 4 * s);
        c.Fill(Canvas.Circle(R, R, 4.2f * s), accent.WithA(dotA));
        c.Fill(Canvas.Circle(R, R, 1.8f * s), new Rgba(1, 1, 1, dotA));
        Present(_ripple, c, _ripX - (int)R, _ripY - (int)R, 255);
        return true;
    }

    // ----------------------------------------------------------- rendering helpers

    static Rgba AccentColor(Accent a) => a switch
    {
        Accent.Drive => Rgba.Hex(0x3B82F6),
        Accent.Background => Rgba.Hex(0xA855F7),
        Accent.DryRun => Rgba.Hex(0xF59E0B),
        Accent.Warn => Rgba.Hex(0xF59E0B),
        _ => Rgba.Hex(0xEF4444),
    };

    static void Present(nint hwnd, Canvas c, int x, int y, byte alpha)
    {
        nint sdc = User32.GetDC(0);
        nint mdc = Gdi32.CreateCompatibleDC(sdc);
        var bmi = new BITMAPINFOHEADER { biSize = 40, biWidth = c.W, biHeight = -c.H, biPlanes = 1, biBitCount = 32 };
        void* bits;
        nint bmp = Gdi32.CreateDIBSection(sdc, &bmi, 0, &bits, 0, 0);
        if (bmp != 0)
        {
            c.CopyTo((byte*)bits);
            nint old = Gdi32.SelectObject(mdc, bmp);
            var dst = new POINT(x, y);
            var size = new SIZE { cx = c.W, cy = c.H };
            var src = new POINT(0, 0);
            var blend = new BLENDFUNCTION { BlendOp = 0, SourceConstantAlpha = alpha, AlphaFormat = 1 /* AC_SRC_ALPHA */ };
            User32.UpdateLayeredWindow(hwnd, sdc, &dst, &size, mdc, &src, 0, &blend, W.ULW_ALPHA);
            Gdi32.SelectObject(mdc, old);
            Gdi32.DeleteObject(bmp);
            User32.SetWindowPos(hwnd, -1 /* HWND_TOPMOST */, 0, 0, 0, 0,
                W.SWP_NOMOVE | W.SWP_NOSIZE | W.SWP_NOACTIVATE | W.SWP_SHOWWINDOW);
        }
        Gdi32.DeleteDC(mdc);
        User32.ReleaseDC(0, sdc);
    }

    /// <summary>Grayscale anti-aliased text rendered by GDI, used as an alpha mask.</summary>
    static (byte[] cov, int w, int h) TextMask(string text, float px, bool semibold)
    {
        if (text.Length == 0) return ([], 0, 0);
        nint dc = Gdi32.CreateCompatibleDC(0);
        nint font = Gdi32.CreateFont(-(int)MathF.Round(px), 0, 0, 0, semibold ? 600 : 400, 0, 0, 0, 1, 0, 0,
            W.ANTIALIASED_QUALITY, 0, "Microsoft JhengHei UI");
        nint oldFont = Gdi32.SelectObject(dc, font);
        Gdi32.GetTextExtentPoint32(dc, text, text.Length, out var sz);
        int w = Math.Max(1, sz.cx + 2), h = Math.Max(1, sz.cy);
        var bmi = new BITMAPINFOHEADER { biSize = 40, biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
        void* bits;
        nint bmp = Gdi32.CreateDIBSection(dc, &bmi, 0, &bits, 0, 0);
        var cov = new byte[w * h];
        if (bmp != 0)
        {
            nint oldBmp = Gdi32.SelectObject(dc, bmp);
            Gdi32.SetBkMode(dc, 1);
            Gdi32.SetTextColor(dc, 0xFFFFFF);
            Gdi32.TextOut(dc, 1, 0, text, text.Length);
            var p = (byte*)bits;
            for (int i = 0; i < w * h; i++)
                cov[i] = Math.Max(p[i * 4], Math.Max(p[i * 4 + 1], p[i * 4 + 2]));
            Gdi32.SelectObject(dc, oldBmp);
            Gdi32.DeleteObject(bmp);
        }
        Gdi32.SelectObject(dc, oldFont);
        Gdi32.DeleteObject(font);
        Gdi32.DeleteDC(dc);
        return (cov, w, h);
    }

    static (RECT work, uint dpi) MonitorWork(POINT p)
    {
        nint mon = User32.MonitorFromPoint(p, W.MONITOR_DEFAULTTONEAREST);
        MONITORINFOEX mi = default;
        mi.cbSize = (uint)sizeof(MONITORINFOEX);
        User32.GetMonitorInfo(mon, &mi);
        Misc.GetDpiForMonitor(mon, 0, out var dpi, out _);
        return (mi.rcWork, dpi == 0 ? 96 : dpi);
    }

    // ----------------------------------------------------------- hooks

    static long _lastEsc;

    [UnmanagedCallersOnly]
    static nint KeyboardHook(int code, nint w, nint l)
    {
        if (code >= 0)
        {
            var k = (KBDLLHOOKSTRUCT*)l;
            bool injected = (k->flags & W.LLKHF_INJECTED) != 0;
            if (!injected)
            {
                long now = Environment.TickCount64;
                Safety.MarkUserInput(now);
                if (k->vkCode == 0x1B && (w == (nint)W.WM_KEYDOWN || w == (nint)W.WM_SYSKEYDOWN))
                {
                    if (now - _lastEsc < 1000) { _lastEsc = 0; Safety.TriggerStop(); }
                    else _lastEsc = now;
                }
            }
        }
        return User32.CallNextHookEx(0, code, w, l);
    }

    [UnmanagedCallersOnly]
    static nint MouseHook(int code, nint w, nint l)
    {
        if (code >= 0)
        {
            var m = (MSLLHOOKSTRUCT*)l;
            if ((m->flags & W.LLMHF_INJECTED) == 0) Safety.MarkUserInput(Environment.TickCount64);
        }
        return User32.CallNextHookEx(0, code, w, l);
    }
}
