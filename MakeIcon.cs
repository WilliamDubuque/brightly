// Draws the Brightly app logo and writes a multi-size .ico plus a large preview PNG.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

static class MakeIcon
{
    static GraphicsPath Rounded(RectangleF r, float rad)
    {
        var p = new GraphicsPath();
        float d = rad * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    static RectangleF Circle(float cx, float cy, float r) { return new RectangleF(cx - r, cy - r, r * 2, r * 2); }

    // Draws at 4x and scales down, so small sizes stay smooth.
    static Bitmap Render(int size)
    {
        int big = size * 4;
        bool small = size <= 24;
        using (var hi = new Bitmap(big, big, PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(hi))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                float s = big, c = s / 2;

                // Dark glass tile.
                var tile = new RectangleF(s * 0.03f, s * 0.03f, s * 0.94f, s * 0.94f);
                using (var path = Rounded(tile, s * 0.23f))
                {
                    using (var bg = new LinearGradientBrush(tile, Color.FromArgb(0x2C, 0x31, 0x4A), Color.FromArgb(0x0B, 0x0D, 0x15), 55f))
                        g.FillPath(bg, path);
                    // Warm bloom from the centre.
                    using (var bloomPath = new GraphicsPath())
                    {
                        bloomPath.AddEllipse(Circle(c, c, s * 0.48f));
                        using (var bloom = new PathGradientBrush(bloomPath))
                        {
                            bloom.CenterColor = Color.FromArgb(small ? 0 : 90, 0xFF, 0x9A, 0x3C);
                            bloom.SurroundColors = new[] { Color.FromArgb(0, 0xFF, 0x9A, 0x3C) };
                            g.SetClip(path);
                            g.FillPath(bloom, bloomPath);
                            g.ResetClip();
                        }
                    }
                    using (var edge = new LinearGradientBrush(tile, Color.FromArgb(110, 255, 255, 255), Color.FromArgb(10, 255, 255, 255), 90f))
                    using (var pen = new Pen(edge, Math.Max(4f, s * 0.012f)))
                        g.DrawPath(pen, path);
                }

                // Dial: faint track, then a warm gradient arc ending in a bright knob.
                float ringR = s * 0.30f, ringW = s * (small ? 0.10f : 0.07f);
                var ring = Circle(c, c, ringR);
                using (var track = new Pen(Color.FromArgb(small ? 60 : 38, 255, 255, 255), ringW) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawArc(track, ring, 135, 270);
                float sweep = 205;
                using (var warm = new LinearGradientBrush(new RectangleF(c - ringR - ringW, c - ringR - ringW, (ringR + ringW) * 2, (ringR + ringW) * 2),
                                                          Color.FromArgb(0xFF, 0x6A, 0x3D), Color.FromArgb(0xFF, 0xD4, 0x5E), 300f))
                using (var fill = new Pen(warm, ringW) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawArc(fill, ring, 135, sweep);

                double end = (135 + sweep) * Math.PI / 180;
                float kx = c + (float)Math.Cos(end) * ringR, ky = c + (float)Math.Sin(end) * ringR;
                if (!small)
                {
                    using (var glowPath = new GraphicsPath())
                    {
                        glowPath.AddEllipse(Circle(kx, ky, ringW * 1.6f));
                        using (var glow = new PathGradientBrush(glowPath))
                        {
                            glow.CenterColor = Color.FromArgb(200, 0xFF, 0xE2, 0x8A);
                            glow.SurroundColors = new[] { Color.FromArgb(0, 0xFF, 0xD4, 0x5E) };
                            g.FillPath(glow, glowPath);
                        }
                    }
                }
                using (var knob = new SolidBrush(Color.FromArgb(0xFF, 0xFB, 0xEE)))
                    g.FillEllipse(knob, Circle(kx, ky, ringW * 0.62f));

                // Sun core with a soft glow.
                float core = s * (small ? 0.13f : 0.12f);
                if (!small)
                {
                    using (var glowPath = new GraphicsPath())
                    {
                        glowPath.AddEllipse(Circle(c, c, core * 2.1f));
                        using (var glow = new PathGradientBrush(glowPath))
                        {
                            glow.CenterColor = Color.FromArgb(150, 0xFF, 0xC0, 0x5A);
                            glow.SurroundColors = new[] { Color.FromArgb(0, 0xFF, 0xA0, 0x40) };
                            g.FillPath(glow, glowPath);
                        }
                    }
                }
                using (var sunPath = new GraphicsPath())
                {
                    sunPath.AddEllipse(Circle(c, c, core));
                    using (var sun = new PathGradientBrush(sunPath))
                    {
                        sun.CenterPoint = new PointF(c - core * 0.3f, c - core * 0.3f);
                        sun.CenterColor = Color.FromArgb(0xFF, 0xFB, 0xE6);
                        sun.SurroundColors = new[] { Color.FromArgb(0xFF, 0xB8, 0x4A) };
                        g.FillPath(sun, sunPath);
                    }
                }
            }

            var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(hi, 0, 0, size, size);
            }
            return bmp;
        }
    }

    // Classic 32-bit icon frame: header, bottom-up BGRA pixels, then an all-zero AND mask.
    static void WriteDib(Bitmap b, Stream s)
    {
        int n = b.Width, maskRow = ((n + 31) / 32) * 4;
        var w = new BinaryWriter(s);
        w.Write(40); w.Write(n); w.Write(n * 2); w.Write((short)1); w.Write((short)32);
        w.Write(0); w.Write(n * n * 4 + maskRow * n); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
        for (int y = n - 1; y >= 0; y--)
            for (int x = 0; x < n; x++)
            {
                Color c = b.GetPixel(x, y);
                w.Write(c.B); w.Write(c.G); w.Write(c.R); w.Write(c.A);
            }
        w.Write(new byte[maskRow * n]);
        w.Flush();
    }

    static void Main(string[] args)
    {
        string ico = args[0], preview = args[1];
        int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 128, 256 };
        var pngs = new List<byte[]>();
        foreach (int sz in sizes)
            using (var b = Render(sz))
            using (var ms = new MemoryStream())
            {
                if (sz >= 256) b.Save(ms, ImageFormat.Png);
                else WriteDib(b, ms);
                pngs.Add(ms.ToArray());
            }

        using (var w = new BinaryWriter(File.Create(ico)))
        {
            w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                w.Write((byte)0); w.Write((byte)0);
                w.Write((short)1); w.Write((short)32);
                w.Write(pngs[i].Length); w.Write(offset);
                offset += pngs[i].Length;
            }
            foreach (var p in pngs) w.Write(p);
        }

        using (var b = Render(512)) b.Save(preview, ImageFormat.Png);
    }
}
