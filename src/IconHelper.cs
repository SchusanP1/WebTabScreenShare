using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace WebTabScreenShare
{
    internal static class IconHelper
    {
        public static Bitmap RenderAppBitmap(int size)
        {
            Bitmap bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.Clear(Color.Transparent);

                float pad = size * 0.06f;
                float rectSize = size - pad * 2f;
                float radius = size * 0.24f;

                using (GraphicsPath bg = CreateRoundedRect(pad, pad, rectSize, rectSize, radius))
                using (LinearGradientBrush brush = new LinearGradientBrush(
                    new PointF(pad, pad),
                    new PointF(pad + rectSize, pad + rectSize),
                    Color.FromArgb(37, 99, 235),
                    Color.FromArgb(14, 165, 233)))
                {
                    g.FillPath(brush, bg);
                }

                // Minimal monitor frame inside
                float monW = size * 0.56f;
                float monH = size * 0.38f;
                float monX = (size - monW) / 2f;
                float monY = size * 0.24f;
                float stroke = Math.Max(1.5f, size * 0.065f);

                using (GraphicsPath mon = CreateRoundedRect(monX, monY, monW, monH, size * 0.07f))
                using (Pen whitePen = new Pen(Color.White, stroke))
                {
                    g.DrawPath(whitePen, mon);
                }

                // Stand bar
                float standW = size * 0.24f;
                float standX = (size - standW) / 2f;
                float standY = monY + monH + size * 0.10f;
                using (Pen standPen = new Pen(Color.White, stroke))
                {
                    standPen.StartCap = LineCap.Round;
                    standPen.EndCap = LineCap.Round;
                    g.DrawLine(standPen, standX, standY, standX + standW, standY);
                }

                // Live emerald indicator dot in top-right of screen
                float dotSize = size * 0.16f;
                float dotX = monX + monW - dotSize * 0.65f;
                float dotY = monY - dotSize * 0.35f;
                using (SolidBrush dotBg = new SolidBrush(Color.FromArgb(17, 24, 39)))
                {
                    g.FillEllipse(dotBg, dotX - 1.5f, dotY - 1.5f, dotSize + 3f, dotSize + 3f);
                }
                using (SolidBrush dotBrush = new SolidBrush(Color.FromArgb(34, 197, 94)))
                {
                    g.FillEllipse(dotBrush, dotX, dotY, dotSize, dotSize);
                }
            }
            return bmp;
        }

        public static Icon CreateAppIcon(int size)
        {
            using (Bitmap bmp = RenderAppBitmap(size))
            {
                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    using (Icon temp = Icon.FromHandle(hIcon))
                    {
                        return (Icon)temp.Clone();
                    }
                }
                finally
                {
                    NativeMethods.DestroyIcon(hIcon);
                }
            }
        }

        public static void SaveIcoFile(string path)
        {
            // Write a clean PNG-in-ICO 64x64 icon (natively supported on Windows Vista/7/10/11)
            using (Bitmap bmp = RenderAppBitmap(64))
            using (MemoryStream pngMs = new MemoryStream())
            {
                bmp.Save(pngMs, ImageFormat.Png);
                byte[] pngBytes = pngMs.ToArray();

                using (FileStream fs = new FileStream(path, FileMode.Create, FileAccess.Write))
                using (BinaryWriter bw = new BinaryWriter(fs))
                {
                    // ICONDIR
                    bw.Write((short)0);      // Reserved
                    bw.Write((short)1);      // Type: ICO
                    bw.Write((short)1);      // Image count

                    // ICONDIRENTRY
                    bw.Write((byte)64);      // Width
                    bw.Write((byte)64);      // Height
                    bw.Write((byte)0);       // Colors
                    bw.Write((byte)0);       // Reserved
                    bw.Write((short)1);      // Color planes
                    bw.Write((short)32);     // Bits per pixel
                    bw.Write(pngBytes.Length);
                    bw.Write(6 + 16);        // Offset to PNG data

                    bw.Write(pngBytes);
                }
            }
        }

        public static GraphicsPath CreateRoundedRect(float x, float y, float width, float height, float radius)
        {
            GraphicsPath path = new GraphicsPath();
            float d = radius * 2f;
            if (d > width) d = width;
            if (d > height) d = height;
            if (d <= 0.1f)
            {
                path.AddRectangle(new RectangleF(x, y, width, height));
                return path;
            }

            path.AddArc(x, y, d, d, 180, 90);
            path.AddArc(x + width - d, y, d, d, 270, 90);
            path.AddArc(x + width - d, y + height - d, d, d, 0, 90);
            path.AddArc(x, y + height - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}
