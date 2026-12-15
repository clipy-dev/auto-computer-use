using System.Runtime.InteropServices;

namespace AutoComputerUse;

/// <summary>BGRA pixels, top-down.</summary>
public sealed class Bitmap32(int w, int h, byte[] px)
{
    public int W = w, H = h;
    public byte[] Px = px;
}

public sealed record Monitor(int Index, nint Handle, RECT Bounds, RECT Work, bool Primary, uint Dpi, string Device);

public sealed record WindowInfo(nint Handle, string Title, string ClassName, string Process, RECT Rect, bool Minimized, bool Maximized, bool Foreground);

/// <summary>
/// Maps coordinates in the last screenshot (image pixels) back to physical screen pixels.
/// </summary>
public sealed record CoordSpace(int OriginX, int OriginY, int SourceW, int SourceH, int ImageW, int ImageH, string Label)
{
    public double Scale => (double)ImageW / SourceW;
    public POINT ToScreen(double x, double y) =>
        new(OriginX + (int)Math.Round(x / Scale), OriginY + (int)Math.Round(y / Scale));
    public (double x, double y) FromScreen(int sx, int sy) =>
        (Math.Round((sx - OriginX) * Scale), Math.Round((sy - OriginY) * Scale));
    public bool InImage(double x, double y) => x >= 0 && y >= 0 && x < ImageW && y < ImageH;
}

public static unsafe class Screen
{
    // ---------------------------------------------------------------- monitors

    static List<Monitor>? _enum;

    public static List<Monitor> Monitors()
    {
        _enum = new List<Monitor>();
        User32.EnumDisplayMonitors(0, 0, &MonitorCb, 0);
        var list = _enum;
        _enum = null;
        // Primary first, then left-to-right.
        list.Sort((a, b) => a.Primary != b.Primary ? (a.Primary ? -1 : 1) : a.Bounds.Left.CompareTo(b.Bounds.Left));
        return list.Select((m, i) => m with { Index = i }).ToList();
    }

    [UnmanagedCallersOnly]
    static int MonitorCb(nint hmon, nint hdc, RECT* r, nint lp)
    {
        try
        {
            MONITORINFOEX mi = default;
            mi.cbSize = (uint)sizeof(MONITORINFOEX);
            if (User32.GetMonitorInfo(hmon, &mi) != 0)
            {
                Misc.GetDpiForMonitor(hmon, 0, out var dx, out _);
                var dev = new string(mi.szDevice);
                _enum!.Add(new Monitor(0, hmon, mi.rcMonitor, mi.rcWork, (mi.dwFlags & 1) != 0, dx == 0 ? 96 : dx, dev));
            }
        }
        catch { }
        return 1;
    }

    public static RECT VirtualScreen() => new()
    {
        Left = User32.GetSystemMetrics(W.SM_XVIRTUALSCREEN),
        Top = User32.GetSystemMetrics(W.SM_YVIRTUALSCREEN),
        Right = User32.GetSystemMetrics(W.SM_XVIRTUALSCREEN) + User32.GetSystemMetrics(W.SM_CXVIRTUALSCREEN),
        Bottom = User32.GetSystemMetrics(W.SM_YVIRTUALSCREEN) + User32.GetSystemMetrics(W.SM_CYVIRTUALSCREEN),
    };

    public static Monitor MonitorAt(int x, int y)
    {
        var all = Monitors();
        return all.FirstOrDefault(m => m.Bounds.Contains(x, y)) ?? all[0];
    }

    // ---------------------------------------------------------------- windows

    static List<WindowInfo>? _wins;
    static nint _fg;

    public static List<WindowInfo> Windows()
    {
        _wins = new List<WindowInfo>();
        _fg = User32.GetForegroundWindow();
        User32.EnumWindows(&WindowCb, 0);
        var list = _wins;
        _wins = null;
        return list;
    }

    [UnmanagedCallersOnly]
    static int WindowCb(nint hwnd, nint lp)
    {
        try
        {
            if (User32.IsWindowVisible(hwnd) == 0) return 1;
            int cloaked = 0;
            Misc.DwmGetWindowAttribute(hwnd, W.DWMWA_CLOAKED, &cloaked, 4);
            if (cloaked != 0) return 1;
            var ex = (long)User32.GetWindowLongPtr(hwnd, W.GWL_EXSTYLE);
            if ((ex & W.WS_EX_TOOLWINDOW) != 0) return 1;
            var title = Title(hwnd);
            if (title.Length == 0) return 1;
            User32.GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == (uint)Environment.ProcessId) return 1;
            var rect = FrameRect(hwnd);
            _wins!.Add(new WindowInfo(hwnd, title, ClassName(hwnd), ProcessName(pid), rect,
                User32.IsIconic(hwnd) != 0, User32.IsZoomed(hwnd) != 0, hwnd == _fg));
        }
        catch { }
        return 1;
    }

    public static string Title(nint hwnd)
    {
        int n = User32.GetWindowTextLength(hwnd);
        if (n <= 0) return "";
        var buf = stackalloc char[Math.Min(n + 1, 1024)];
        int got = User32.GetWindowText(hwnd, buf, Math.Min(n + 1, 1024));
        return new string(buf, 0, Math.Max(0, got));
    }

    public static string ClassName(nint hwnd)
    {
        var buf = stackalloc char[256];
        int got = User32.GetClassName(hwnd, buf, 256);
        return new string(buf, 0, Math.Max(0, got));
    }

    public static string ProcessName(uint pid)
    {
        nint h = Kernel32.OpenProcess(0x1000 /* QUERY_LIMITED_INFORMATION */, 0, pid);
        if (h == 0) return "";
        try
        {
            var buf = stackalloc char[1024];
            uint size = 1024;
            if (Kernel32.QueryFullProcessImageName(h, 0, buf, ref size) == 0) return "";
            return Path.GetFileName(new string(buf, 0, (int)size));
        }
        finally { Kernel32.CloseHandle(h); }
    }

    /// <summary>Visible frame (without the invisible resize borders of Win10/11).</summary>
    public static RECT FrameRect(nint hwnd)
    {
        RECT r;
        if (Misc.DwmGetWindowAttribute(hwnd, W.DWMWA_EXTENDED_FRAME_BOUNDS, &r, (uint)sizeof(RECT)) == 0 && !r.IsEmpty)
            return r;
        User32.GetWindowRect(hwnd, out r);
        return r;
    }

    /// <summary>
    /// Resolves "foreground", a handle ("0x1234" / "4660") or a case-insensitive title/process substring.
    /// </summary>
    public static nint ResolveWindow(string? spec)
    {
        if (string.IsNullOrWhiteSpace(spec) || spec.Equals("foreground", StringComparison.OrdinalIgnoreCase))
        {
            var fg = User32.GetForegroundWindow();
            if (fg == 0) throw new ToolError("No foreground window.");
            return User32.GetAncestor(fg, W.GA_ROOT) is var root && root != 0 ? root : fg;
        }
        spec = spec.Trim();
        if (spec.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
            long.TryParse(spec.AsSpan(2), System.Globalization.NumberStyles.HexNumber, null, out var hx) &&
            User32.IsWindow((nint)hx) != 0)
            return (nint)hx;
        if (long.TryParse(spec, out var dec) && User32.IsWindow((nint)dec) != 0)
            return (nint)dec;

        var wins = Windows();
        var hit = wins.FirstOrDefault(w => w.Title.Equals(spec, StringComparison.OrdinalIgnoreCase))
               ?? wins.FirstOrDefault(w => w.Title.Contains(spec, StringComparison.OrdinalIgnoreCase))
               ?? wins.FirstOrDefault(w => w.Process.Contains(spec, StringComparison.OrdinalIgnoreCase));
        if (hit is null) throw new ToolError($"No visible window matches \"{spec}\". Call list_windows to see what is open.");
        return hit.Handle;
    }

    public static string Describe(nint hwnd)
    {
        User32.GetWindowThreadProcessId(hwnd, out var pid);
        return $"\"{Title(hwnd)}\" ({ProcessName(pid)}, 0x{hwnd:X})";
    }

    // ---------------------------------------------------------------- capture

    public static Bitmap32 CaptureRect(RECT r)
    {
        int w = r.Width, h = r.Height;
        if (w <= 0 || h <= 0) throw new ToolError("Empty capture rectangle.");
        nint sdc = User32.GetDC(0);
        nint mdc = Gdi32.CreateCompatibleDC(sdc);
        var bmi = new BITMAPINFOHEADER { biSize = 40, biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
        void* bits;
        nint hbmp = Gdi32.CreateDIBSection(sdc, &bmi, 0, &bits, 0, 0);
        try
        {
            if (hbmp == 0) throw new ToolError("CreateDIBSection failed.");
            nint old = Gdi32.SelectObject(mdc, hbmp);
            // SRCCOPY only: CAPTUREBLT makes the cursor flicker on many systems.
            Gdi32.BitBlt(mdc, 0, 0, w, h, sdc, r.Left, r.Top, W.SRCCOPY);
            Gdi32.SelectObject(mdc, old);
            return new Bitmap32(w, h, new Span<byte>(bits, w * h * 4).ToArray());
        }
        finally
        {
            if (hbmp != 0) Gdi32.DeleteObject(hbmp);
            Gdi32.DeleteDC(mdc);
            User32.ReleaseDC(0, sdc);
        }
    }

    /// <summary>Captures a window even when it is covered (PrintWindow + PW_RENDERFULLCONTENT).</summary>
    public static (Bitmap32 bmp, RECT frame) CaptureWindow(nint hwnd)
    {
        if (User32.IsIconic(hwnd) != 0)
            throw new ToolError("That window is minimized. Call focus_window first.");
        User32.GetWindowRect(hwnd, out var wr);
        var frame = FrameRect(hwnd);
        int w = wr.Width, h = wr.Height;
        if (w <= 0 || h <= 0) throw new ToolError("Window has no size.");

        nint sdc = User32.GetDC(0);
        nint mdc = Gdi32.CreateCompatibleDC(sdc);
        var bmi = new BITMAPINFOHEADER { biSize = 40, biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
        void* bits;
        nint hbmp = Gdi32.CreateDIBSection(sdc, &bmi, 0, &bits, 0, 0);
        byte[] full;
        try
        {
            if (hbmp == 0) throw new ToolError("CreateDIBSection failed.");
            nint old = Gdi32.SelectObject(mdc, hbmp);
            bool ok = User32.PrintWindow(hwnd, mdc, 2 /* PW_RENDERFULLCONTENT */) != 0;
            Gdi32.SelectObject(mdc, old);
            if (!ok)
            {
                var b = CaptureRect(frame);
                return (b, frame);
            }
            full = new Span<byte>(bits, w * h * 4).ToArray();
        }
        finally
        {
            if (hbmp != 0) Gdi32.DeleteObject(hbmp);
            Gdi32.DeleteDC(mdc);
            User32.ReleaseDC(0, sdc);
        }

        // Crop invisible borders.
        int ox = Math.Clamp(frame.Left - wr.Left, 0, w), oy = Math.Clamp(frame.Top - wr.Top, 0, h);
        int cw = Math.Min(frame.Width, w - ox), ch = Math.Min(frame.Height, h - oy);
        if (cw <= 0 || ch <= 0) return (new Bitmap32(w, h, full), wr);
        var crop = new byte[cw * ch * 4];
        for (int y = 0; y < ch; y++)
            Buffer.BlockCopy(full, ((y + oy) * w + ox) * 4, crop, y * cw * 4, cw * 4);
        return (new Bitmap32(cw, ch, crop), frame);
    }

    // ---------------------------------------------------------------- resize

    /// <summary>Fits the image inside a long-edge / total-pixel budget (what vision models handle best).</summary>
    public static (int w, int h) FitSize(int w, int h, int maxEdge, int maxPixels)
    {
        double s = Math.Min(1.0, Math.Min((double)maxEdge / Math.Max(w, h), Math.Sqrt((double)maxPixels / ((double)w * h))));
        return (Math.Max(1, (int)Math.Round(w * s)), Math.Max(1, (int)Math.Round(h * s)));
    }

    /// <summary>Exact area-average downscale (no aliasing, keeps small text legible).</summary>
    public static Bitmap32 Resize(Bitmap32 src, int dw, int dh)
    {
        if (dw == src.W && dh == src.H) return src;
        var hx = Weights(src.W, dw);
        var vy = Weights(src.H, dh);

        // Horizontal pass -> float RGB (dw x src.H)
        var tmp = new float[dw * src.H * 3];
        Parallel.For(0, src.H, y =>
        {
            int row = y * src.W * 4;
            int o = y * dw * 3;
            for (int x = 0; x < dw; x++)
            {
                var (start, ws) = hx[x];
                float b = 0, g = 0, r = 0;
                for (int k = 0; k < ws.Length; k++)
                {
                    int p = row + (start + k) * 4;
                    float wgt = ws[k];
                    b += src.Px[p] * wgt; g += src.Px[p + 1] * wgt; r += src.Px[p + 2] * wgt;
                }
                tmp[o++] = b; tmp[o++] = g; tmp[o++] = r;
            }
        });

        // Vertical pass -> BGRA
        var dst = new byte[dw * dh * 4];
        Parallel.For(0, dh, y =>
        {
            var (start, ws) = vy[y];
            int o = y * dw * 4;
            for (int x = 0; x < dw; x++)
            {
                float b = 0, g = 0, r = 0;
                for (int k = 0; k < ws.Length; k++)
                {
                    int p = ((start + k) * dw + x) * 3;
                    float wgt = ws[k];
                    b += tmp[p] * wgt; g += tmp[p + 1] * wgt; r += tmp[p + 2] * wgt;
                }
                dst[o++] = (byte)Math.Clamp(b + 0.5f, 0, 255);
                dst[o++] = (byte)Math.Clamp(g + 0.5f, 0, 255);
                dst[o++] = (byte)Math.Clamp(r + 0.5f, 0, 255);
                dst[o++] = 255;
            }
        });
        return new Bitmap32(dw, dh, dst);
    }

    static (int start, float[] w)[] Weights(int srcLen, int dstLen)
    {
        var res = new (int, float[])[dstLen];
        double scale = (double)srcLen / dstLen;
        for (int i = 0; i < dstLen; i++)
        {
            double a = i * scale, b = Math.Min(srcLen, (i + 1) * scale);
            int s = (int)Math.Floor(a), e = Math.Min(srcLen - 1, (int)Math.Ceiling(b) - 1);
            if (e < s) e = s;
            var w = new float[e - s + 1];
            double total = 0;
            for (int k = s; k <= e; k++)
            {
                double cover = Math.Min(b, k + 1) - Math.Max(a, k);
                w[k - s] = (float)Math.Max(0, cover);
                total += w[k - s];
            }
            if (total <= 0) { w[0] = 1; total = 1; }
            for (int k = 0; k < w.Length; k++) w[k] = (float)(w[k] / total);
            res[i] = (s, w);
        }
        return res;
    }

    /// <summary>Draws a small, high-contrast cursor marker so the model can see where the pointer is.</summary>
    public static void DrawCursorMarker(Bitmap32 bmp, int x, int y, float scale)
    {
        float r = Math.Max(4f, 7f * scale);
        int x0 = (int)(x - r - 3), x1 = (int)(x + r + 3), y0 = (int)(y - r - 3), y1 = (int)(y + r + 3);
        for (int py = Math.Max(0, y0); py <= Math.Min(bmp.H - 1, y1); py++)
            for (int px = Math.Max(0, x0); px <= Math.Min(bmp.W - 1, x1); px++)
            {
                float d = MathF.Sqrt((px + 0.5f - x) * (px + 0.5f - x) + (py + 0.5f - y) * (py + 0.5f - y));
                // white ring with dark outline, anti-aliased
                float ring = Math.Clamp(1.2f - MathF.Abs(d - r), 0, 1);
                float outline = Math.Clamp(2.2f - MathF.Abs(d - r), 0, 1) * 0.6f;
                int i = (py * bmp.W + px) * 4;
                for (int c = 0; c < 3; c++)
                {
                    float v = bmp.Px[i + c];
                    v = v * (1 - outline);                 // darken
                    v = v * (1 - ring) + 255f * ring;      // white
                    bmp.Px[i + c] = (byte)Math.Clamp(v, 0, 255);
                }
            }
    }
}
