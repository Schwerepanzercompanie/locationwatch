using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace LocationWatch
{
    public static class IconFactory
    {
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr handle);

        public static Color VerdictColor(string verdict)
        {
            switch (verdict)
            {
                case "green": return Color.FromArgb(53, 199, 119);
                case "yellow": return Color.FromArgb(232, 179, 58);
                case "red": return Color.FromArgb(229, 84, 75);
                default: return Color.FromArgb(58, 65, 80);
            }
        }

        public static Bitmap CopyGlyph(int size, Color color)
        {
            Bitmap bitmap = new Bitmap(size, size);

            using (Graphics g = Graphics.FromImage(bitmap))
            using (Pen pen = new Pen(color, Math.Max(1.2f, size / 11f)))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                float offset = size * 0.22f;
                float side = size * 0.52f;

                RectangleF back = new RectangleF(size * 0.30f, size * 0.12f, side, side);
                RectangleF front = new RectangleF(size * 0.12f, size * 0.30f, side, side);

                using (SolidBrush fill = new SolidBrush(Color.FromArgb(255, 28, 31, 39)))
                {
                    g.FillRectangle(fill, Rectangle.Round(back));
                }

                g.DrawRectangle(pen, back.X, back.Y, back.Width, back.Height);

                using (SolidBrush fill = new SolidBrush(Color.FromArgb(255, 28, 31, 39)))
                {
                    g.FillRectangle(fill, Rectangle.Round(front));
                }

                g.DrawRectangle(pen, front.X, front.Y, front.Width, front.Height);
            }

            return bitmap;
        }

        public static Icon Create(string verdict, int progress, bool monitoring)
        {
            Bitmap bmp = new Bitmap(32, 32);

            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                if (progress >= 0 && progress < 100)
                {
                    using (Pen track = new Pen(Color.FromArgb(70, 76, 90), 3.5f))
                    {
                        g.DrawEllipse(track, 4, 4, 24, 24);
                    }

                    using (Pen arc = new Pen(Color.FromArgb(76, 141, 255), 3.5f))
                    {
                        arc.StartCap = LineCap.Round;
                        arc.EndCap = LineCap.Round;

                        float sweep = 360f * Math.Min(100, Math.Max(0, progress)) / 100f;
                        if (sweep > 0) g.DrawArc(arc, 4, 4, 24, 24, -90, sweep);
                    }
                }
                else
                {
                    Color color = VerdictColor(verdict);

                    // Кольцо вокруг точки = режим слежения активен
                    if (monitoring)
                    {
                        Color ringColor = verdict == "gray" ? Color.FromArgb(76, 141, 255) : color;

                        using (Pen ring = new Pen(ringColor, 2f))
                        {
                            g.DrawEllipse(ring, 1.5f, 1.5f, 29f, 29f);
                        }
                    }

                    using (SolidBrush glow = new SolidBrush(Color.FromArgb(38, color)))
                    {
                        g.FillEllipse(glow, 1, 1, 30, 30);
                    }

                    using (SolidBrush brush = new SolidBrush(color))
                    {
                        g.FillEllipse(brush, 5, 5, 22, 22);
                    }

                    using (SolidBrush highlight = new SolidBrush(Color.FromArgb(60, 255, 255, 255)))
                    {
                        g.FillEllipse(highlight, 9, 8, 9, 7);
                    }
                }
            }

            IntPtr handle = bmp.GetHicon();
            Icon temporary = Icon.FromHandle(handle);
            Icon icon = (Icon)temporary.Clone();

            temporary.Dispose();
            bmp.Dispose();
            DestroyIcon(handle);

            return icon;
        }
    }
}
