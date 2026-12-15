namespace AutoComputerUse;

public readonly record struct Rgba(float R, float G, float B, float A = 1f)
{
    public static Rgba Hex(uint rgb, float a = 1f) =>
        new(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, a);
    public Rgba WithA(float a) => this with { A = a };
}

/// <summary>
/// Tiny premultiplied-alpha software canvas. Every edge is computed from a signed distance field,
/// so shapes are perfectly anti-aliased (smooth edges) at any DPI.
/// </summary>
public sealed class Canvas(int w, int h)
{
    public readonly int W = w, H = h;
    readonly float[] _p = new float[w * h * 4]; // r g b a, premultiplied

    public delegate float Sdf(float x, float y);

    static float Smooth(float e0, float e1, float x)
    {
        float t = Math.Clamp((x - e0) / (e1 - e0), 0, 1);
        return t * t * (3 - 2 * t);
    }

    void Blend(int i, Rgba c, float cov)
    {
        float a = c.A * cov;
        if (a <= 0.0005f) return;
        float k = 1 - a;
        _p[i] = c.R * a + _p[i] * k;
        _p[i + 1] = c.G * a + _p[i + 1] * k;
        _p[i + 2] = c.B * a + _p[i + 2] * k;
        _p[i + 3] = a + _p[i + 3] * k;
    }

    /// <summary>Fills the inside of a shape; edge coverage = 1px analytic AA.</summary>
    public void Fill(Sdf d, Rgba c, float x0 = 0, float y0 = 0, float x1 = float.MaxValue, float y1 = float.MaxValue)
    {
        Each(x0, y0, x1, y1, (i, px, py) => Blend(i, c, Math.Clamp(0.5f - d(px, py), 0, 1)));
    }

    /// <summary>Stroke centred on the shape outline.</summary>
    public void Stroke(Sdf d, Rgba c, float width)
    {
        Each(0, 0, W, H, (i, px, py) => Blend(i, c, Math.Clamp(width * 0.5f + 0.5f - MathF.Abs(d(px, py)), 0, 1)));
    }

    /// <summary>Soft, gaussian-looking blur of a shape (for shadows and glows).</summary>
    public void Soft(Sdf d, Rgba c, float radius)
    {
        Each(0, 0, W, H, (i, px, py) => Blend(i, c, 1 - Smooth(-radius, radius, d(px, py))));
    }

    /// <summary>Draws an 8-bit coverage mask (e.g. anti-aliased text) in a colour.</summary>
    public void Mask(byte[] cov, int cw, int ch, int ox, int oy, Rgba c)
    {
        for (int y = 0; y < ch; y++)
        {
            int dy = y + oy;
            if (dy < 0 || dy >= H) continue;
            for (int x = 0; x < cw; x++)
            {
                int dx = x + ox;
                if (dx < 0 || dx >= W) continue;
                byte v = cov[y * cw + x];
                if (v == 0) continue;
                Blend((dy * W + dx) * 4, c, v / 255f);
            }
        }
    }

    void Each(float x0, float y0, float x1, float y1, Action<int, float, float> f)
    {
        int ix0 = Math.Max(0, (int)MathF.Floor(x0)), iy0 = Math.Max(0, (int)MathF.Floor(y0));
        int ix1 = Math.Min(W, (int)MathF.Ceiling(Math.Min(x1, W))), iy1 = Math.Min(H, (int)MathF.Ceiling(Math.Min(y1, H)));
        for (int y = iy0; y < iy1; y++)
            for (int x = ix0; x < ix1; x++)
                f((y * W + x) * 4, x + 0.5f, y + 0.5f);
    }

    /// <summary>
    /// Anti-aliased ring from radius r0 to r1 whose colour and alpha blend from <paramref name="inner"/> to <paramref name="outer"/>.
    /// </summary>
    public void GradientRing(float cx, float cy, float r0, float r1, Rgba inner, Rgba outer)
    {
        Each(cx - r1 - 2, cy - r1 - 2, cx + r1 + 2, cy + r1 + 2, (i, px, py) =>
        {
            float d = MathF.Sqrt((px - cx) * (px - cx) + (py - cy) * (py - cy));
            float cov = Math.Clamp(Math.Min(d - r0 + 0.5f, r1 - d + 0.5f), 0, 1);
            if (cov <= 0) return;
            float t = Math.Clamp((d - r0) / Math.Max(0.001f, r1 - r0), 0, 1);
            Blend(i, new Rgba(inner.R + (outer.R - inner.R) * t, inner.G + (outer.G - inner.G) * t,
                inner.B + (outer.B - inner.B) * t, inner.A + (outer.A - inner.A) * t), cov);
        });
    }

    public byte[] ToBytes()
    {
        var b = new byte[W * H * 4];
        unsafe { fixed (byte* p = b) CopyTo(p); }
        return b;
    }

    /// <summary>Writes premultiplied BGRA (what UpdateLayeredWindow wants).</summary>
    public unsafe void CopyTo(byte* dst)
    {
        for (int i = 0, n = W * H; i < n; i++)
        {
            int s = i * 4;
            dst[s] = (byte)(Math.Clamp(_p[s + 2], 0, 1) * 255 + 0.5f);
            dst[s + 1] = (byte)(Math.Clamp(_p[s + 1], 0, 1) * 255 + 0.5f);
            dst[s + 2] = (byte)(Math.Clamp(_p[s], 0, 1) * 255 + 0.5f);
            dst[s + 3] = (byte)(Math.Clamp(_p[s + 3], 0, 1) * 255 + 0.5f);
        }
    }

    // ------------------------------------------------------------- SDF shapes

    public static Sdf RoundRect(float cx, float cy, float hw, float hh, float r) => (x, y) =>
    {
        float qx = MathF.Abs(x - cx) - hw + r, qy = MathF.Abs(y - cy) - hh + r;
        float ox = MathF.Max(qx, 0), oy = MathF.Max(qy, 0);
        return MathF.Sqrt(ox * ox + oy * oy) + MathF.Min(MathF.Max(qx, qy), 0) - r;
    };

    public static Sdf Circle(float cx, float cy, float r) => (x, y) =>
        MathF.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) - r;
}
