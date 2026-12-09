using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace DeskFences
{
    /// <summary>Draws the app logo (used for the tray icon and, at build time, for app.ico).</summary>
    internal static class LogoPainter
    {
        public static Bitmap Render(int size)
        {
            var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);
                float s = size;
                var rect = new RectangleF(s * 0.03f, s * 0.03f, s * 0.94f, s * 0.94f);
                using (var path = Rounded(rect, s * 0.24f))
                using (var br = new LinearGradientBrush(new PointF(0, 0), new PointF(s, s), Color.FromArgb(255, 0x4C, 0xC2, 0xFF), Color.FromArgb(255, 0x00, 0x5A, 0xB0)))
                    g.FillPath(br, path);

                float pad = s * 0.2f, gap = s * 0.08f, inner = s - pad * 2, half = (inner - gap) / 2, r = s * 0.06f;
                Fill(g, new RectangleF(pad, pad, half, half), r, Color.FromArgb(245, 255, 255, 255));
                Fill(g, new RectangleF(pad + half + gap, pad, half, half), r, Color.FromArgb(195, 255, 255, 255));
                Fill(g, new RectangleF(pad, pad + half + gap, inner, half), r, Color.FromArgb(150, 255, 255, 255));
            }
            return bmp;
        }

        public static Icon CreateIcon(int size)
        {
            using (var b = Render(size)) return Icon.FromHandle(b.GetHicon());
        }

        static void Fill(Graphics g, RectangleF r, float radius, Color c)
        {
            using (var br = new SolidBrush(c))
            {
                if (radius < 0.75f) { g.FillRectangle(br, r); return; }
                using (var p = Rounded(r, radius)) g.FillPath(br, p);
            }
        }

        static GraphicsPath Rounded(RectangleF r, float rad)
        {
            float d = rad * 2;
            var p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }
}
