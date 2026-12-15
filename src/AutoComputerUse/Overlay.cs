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
    static nint _pill, _ripple, _halo, _kbHook, _msHook;
    static readonly nint[] _edges = new nint[4];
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
                    _halo = User32.CreateWindowEx(ex, cls, name, W.WS_POPUP, 0, 0, 1, 1, 0, 0, inst, 0);
                    for (int i = 0; i < 4; i++)
                        _edges[i] = User32.CreateWindowEx(ex, cls, name, W.WS_POPUP, 0, 0, 1, 1, 0, 0, inst, 0);
                    // Hidden from screenshots so the model only sees the real UI.
                    // ACU_OVERLAY_IN_CAPTURE=1 shows it (used by CI to check the rendering).
                    if (Environment.GetEnvironmentVariable("ACU_OVERLAY_IN_CAPTURE") != "1")
                    {
                        foreach (var h in (nint[])[_pill, _ripple, _halo, .. _edges])
                            User32.SetWindowDisplayAffinity(h, W.WDA_EXCLUDEFROMCAPTURE);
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
        busy |= TickHalo();
        busy |= TickBorder();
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
        var (_, work, dpi) = MonitorAt(near);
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

    // ----------------------------------------------------------- click ripple

    static double _ripStart = -1, _ripDur;
    static int _ripX, _ripY;
    static Accent _ripAccent;
    static float _ripScale = 1;

    static void StartRipple(int x, int y, Accent accent)
    {
        var (_, _, dpi) = MonitorAt(new POINT(x, y));
        _ripScale = dpi / 96f;
        _ripX = x; _ripY = y; _ripAccent = accent;
        _ripStart = Now;
        _ripDur = accent == Accent.DryRun ? 900 : 560;
        _haloPressAt = Now;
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
        float s = _ripScale, R = 64 * s;
        int size = (int)MathF.Ceiling(R * 2);
        var c = new Canvas(size, size);
        float k = (float)t, eo = 1 - MathF.Pow(1 - k, 3);
        float fade = MathF.Pow(1 - k, 1.5f);
        var (light, deep) = Gradient(_ripAccent);
        // Expanding gradient wave: light on the inside, deep on the outer edge.
        float outer = 10 * s + eo * 46 * s;
        float width = (4 + 10 * (1 - k)) * s;
        c.Soft(Canvas.Circle(R, R, outer - width / 2), deep.WithA(0.22f * fade), 8 * s);
        c.GradientRing(R, R, Math.Max(0, outer - width), outer, light.WithA(0.0f), deep.WithA(0.9f * fade));
        c.Stroke(Canvas.Circle(R, R, outer), deep.WithA(0.55f * fade), 1.2f * s);
        Present(_ripple, c, _ripX - (int)R, _ripY - (int)R, 255);
        return true;
    }

    // ----------------------------------------------------------- cursor halo (follows the real pointer)

    static long _haloUntil;            // Environment.TickCount64; written from any thread
    static double _haloPressAt = -1e9, _haloShownAt;
    static float _haloAlpha;
    static bool _haloVisible;

    /// <summary>Keeps the blue gradient halo around the pointer for the next <paramref name="holdMs"/>.</summary>
    public static void HaloPing(int holdMs = 900)
    {
        if (!Enabled || _halo == 0) return;
        long now = Environment.TickCount64;
        bool idle = Volatile.Read(ref _haloUntil) < now;
        Volatile.Write(ref _haloUntil, now + holdMs);
        if (idle) Post(() => { _haloShownAt = Now; EnsureTimer(); Animate(); });
    }

    static bool TickHalo()
    {
        if (_halo == 0) return false;
        bool want = Environment.TickCount64 < Volatile.Read(ref _haloUntil);
        _haloAlpha += ((want ? 1f : 0f) - _haloAlpha) * (want ? 0.30f : 0.16f);
        if (Math.Abs((want ? 1f : 0f) - _haloAlpha) < 0.01f) _haloAlpha = want ? 1f : 0f;
        if (!want && _haloAlpha <= 0)
        {
            if (_haloVisible) { User32.ShowWindow(_halo, W.SW_HIDE); _haloVisible = false; }
            return false;
        }
        User32.GetCursorPos(out var p);
        var (_, _, dpi) = MonitorAt(p);
        float s = dpi / 96f, R = 44 * s;
        int size = (int)MathF.Ceiling(R * 2);
        var c = new Canvas(size, size);

        // Gentle breathing, and a quick squeeze when a click lands.
        float breathe = 1 + 0.05f * MathF.Sin((float)(Now - _haloShownAt) / 240f);
        float press = (float)Math.Clamp((Now - _haloPressAt) / 220.0, 0, 1);
        float squeeze = 1 - 0.22f * MathF.Sin(press * MathF.PI);
        float k = breathe * squeeze;
        var (light, deep) = Gradient(Safety.ModeAccent);
        float r1 = 20 * s * k, r0 = 9 * s * k;

        c.Soft(Canvas.Circle(R, R, r1 - 2 * s), deep.WithA(0.30f), 9 * s);           // outer glow
        c.GradientRing(R, R, r0, r1, light.WithA(0.0f), light.WithA(0.55f));          // inner fade-in
        c.GradientRing(R, R, r1 - 4 * s * k, r1, light.WithA(0.85f), deep.WithA(0.95f)); // bright rim
        c.Stroke(Canvas.Circle(R, R, r1 + 0.6f * s), new Rgba(1, 1, 1, 0.35f), 1 * s); // crisp edge on dark UIs

        Present(_halo, c, p.X - (int)R, p.Y - (int)R, (byte)(Math.Clamp(_haloAlpha, 0, 1) * 255));
        _haloVisible = true;
        return true;
    }

    // ----------------------------------------------------------- "AI is in control" screen border

    static long _borderUntil;
    static float _borderAlpha;
    static bool _borderVisible;
    static RECT _borderMon;
    static float _borderScale = 1;
    static Accent _borderAccent = Accent.Drive;
    static string _borderKey = "";
    static byte[][] _edgeBytes = new byte[4][];
    static (int x, int y, int w, int h)[] _edgeRects = new (int, int, int, int)[4];

    /// <summary>Lights the border of the monitor at <paramref name="at"/> for a few seconds.</summary>
    public static void Activity(POINT? at, int holdMs = 4000)
    {
        if (!Enabled) return;
        var p = at ?? Cursor();
        var accent = Safety.ModeAccent;
        long until = Environment.TickCount64 + holdMs;
        Post(() =>
        {
            var (mon, _, dpi) = MonitorAt(p);
            _borderMon = mon;
            _borderScale = dpi / 96f;
            _borderAccent = accent;
            if (until > _borderUntil) _borderUntil = until;
            EnsureTimer();
            Animate();
        });
    }

    public static void ActivityHold(bool on) =>
        Post(() => { _borderUntil = Environment.TickCount64 + (on ? 70_000 : 2_000); EnsureTimer(); Animate(); });

    static bool TickBorder()
    {
        if (_edges[0] == 0) return false;
        bool want = Environment.TickCount64 < _borderUntil;
        _borderAlpha += ((want ? 1f : 0f) - _borderAlpha) * (want ? 0.12f : 0.07f);
        if (Math.Abs((want ? 1f : 0f) - _borderAlpha) < 0.01f) _borderAlpha = want ? 1f : 0f;
        if (!want && _borderAlpha <= 0)
        {
            if (_borderVisible) { foreach (var e in _edges) User32.ShowWindow(e, W.SW_HIDE); _borderVisible = false; }
            return false;
        }
        string key = $"{_borderMon.Left},{_borderMon.Top},{_borderMon.Width},{_borderMon.Height},{_borderScale},{_borderAccent}";
        if (key != _borderKey) { BuildEdges(); _borderKey = key; }
        float breathe = 0.82f + 0.18f * MathF.Sin(Environment.TickCount64 / 520f);
        byte a = (byte)(Math.Clamp(_borderAlpha * breathe, 0, 1) * 255);
        for (int i = 0; i < 4; i++)
        {
            var (x, y, w, h) = _edgeRects[i];
            Present(_edges[i], _edgeBytes[i], w, h, x, y, a);
        }
        _borderVisible = true;
        return true;
    }

    /// <summary>Pre-renders the four edge strips: a solid line at the screen edge fading into a soft inner glow.</summary>
    static void BuildEdges()
    {
        var m = _borderMon;
        int T = Math.Max(6, (int)MathF.Round(14 * _borderScale));
        float core = 2.5f * _borderScale;
        var (light, deep) = Gradient(_borderAccent);
        // alpha / colour as a function of distance d (px) from the screen edge
        Span<byte> prof = stackalloc byte[T * 4];
        for (int d = 0; d < T; d++)
        {
            float x = d + 0.5f;
            float line = Math.Clamp(core + 0.5f - x, 0, 1);
            float glow = MathF.Pow(1 - x / T, 2.2f) * 0.55f;
            float al = Math.Clamp(line * 0.95f + glow * (1 - line), 0, 1);
            float t = Math.Clamp(x / T, 0, 1);
            var c = new Rgba(deep.R + (light.R - deep.R) * t, deep.G + (light.G - deep.G) * t, deep.B + (light.B - deep.B) * t);
            prof[d * 4] = (byte)(c.B * al * 255 + 0.5f);
            prof[d * 4 + 1] = (byte)(c.G * al * 255 + 0.5f);
            prof[d * 4 + 2] = (byte)(c.R * al * 255 + 0.5f);
            prof[d * 4 + 3] = (byte)(al * 255 + 0.5f);
        }
        int W_ = m.Width, H_ = m.Height;
        // top, bottom (full width); left, right (between them, so corners never double up)
        _edgeRects[0] = (m.Left, m.Top, W_, T);
        _edgeRects[1] = (m.Left, m.Bottom - T, W_, T);
        _edgeRects[2] = (m.Left, m.Top + T, T, Math.Max(1, H_ - 2 * T));
        _edgeRects[3] = (m.Right - T, m.Top + T, T, Math.Max(1, H_ - 2 * T));
        for (int e = 0; e < 4; e++)
        {
            var (_, _, w, h) = _edgeRects[e];
            var buf = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int d = e switch { 0 => y, 1 => h - 1 - y, 2 => x, _ => w - 1 - x };
                    int o = (y * w + x) * 4;
                    buf[o] = prof[d * 4]; buf[o + 1] = prof[d * 4 + 1]; buf[o + 2] = prof[d * 4 + 2]; buf[o + 3] = prof[d * 4 + 3];
                }
            _edgeBytes[e] = buf;
        }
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

    /// <summary>(light, deep) pair for gradients.</summary>
    static (Rgba light, Rgba deep) Gradient(Accent a) => a switch
    {
        Accent.Background => (Rgba.Hex(0xD8B4FE), Rgba.Hex(0x9333EA)),
        Accent.DryRun or Accent.Warn => (Rgba.Hex(0xFDE68A), Rgba.Hex(0xD97706)),
        Accent.Stop => (Rgba.Hex(0xFCA5A5), Rgba.Hex(0xDC2626)),
        _ => (Rgba.Hex(0x93C5FD), Rgba.Hex(0x2563EB)),
    };

    static void Present(nint hwnd, Canvas c, int x, int y, byte alpha) => Present(hwnd, c.ToBytes(), c.W, c.H, x, y, alpha);

    static void Present(nint hwnd, byte[] bgra, int w, int h, int x, int y, byte alpha)
    {
        nint sdc = User32.GetDC(0);
        nint mdc = Gdi32.CreateCompatibleDC(sdc);
        var bmi = new BITMAPINFOHEADER { biSize = 40, biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
        void* bits;
        nint bmp = Gdi32.CreateDIBSection(sdc, &bmi, 0, &bits, 0, 0);
        if (bmp != 0)
        {
            bgra.AsSpan(0, w * h * 4).CopyTo(new Span<byte>(bits, w * h * 4));
            nint old = Gdi32.SelectObject(mdc, bmp);
            var dst = new POINT(x, y);
            var size = new SIZE { cx = w, cy = h };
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

    static (RECT monitor, RECT work, uint dpi) MonitorAt(POINT p)
    {
        nint mon = User32.MonitorFromPoint(p, W.MONITOR_DEFAULTTONEAREST);
        MONITORINFOEX mi = default;
        mi.cbSize = (uint)sizeof(MONITORINFOEX);
        User32.GetMonitorInfo(mon, &mi);
        Misc.GetDpiForMonitor(mon, 0, out var dpi, out _);
        return (mi.rcMonitor, mi.rcWork, dpi == 0 ? 96 : dpi);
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
