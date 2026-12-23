using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace QuotaBar
{
    // GDI+ centers the line box, but the visible ink can sit several pixels lower
    // for numerals than for Chinese glyphs, even when the font is the same.
    internal sealed class HeaderTextAlignment
    {
        private readonly int height;
        private readonly Dictionary<Tuple<string, float, FontStyle, float, float, TextRenderingHint, string>, float>
            offsets = new Dictionary<Tuple<string, float, FontStyle, float, float, TextRenderingHint, string>, float>();

        internal HeaderTextAlignment(int height)
        {
            this.height = height;
        }

        internal int Draw(Graphics graphics, string text, Font font, Brush brush,
            StringFormat format, int x, int width)
        {
            if (width <= 0 || String.IsNullOrEmpty(text)) return x;
            float[] matrix;
            using (var transform = graphics.Transform)
                matrix = transform.Elements;
            float scale = matrix[3];
            float origin = matrix[5];
            // A date slash descends below the digits. Align the digits, not the slash.
            string sample = text.Replace('/', ':');
            var key = Tuple.Create(font.Name, font.SizeInPoints, font.Style, scale, origin,
                graphics.TextRenderingHint, sample);
            float offset;
            if (!offsets.TryGetValue(key, out offset))
            {
                offset = MeasureOffset(sample, font, format, width, scale, origin, graphics.TextRenderingHint);
                if (offsets.Count >= 256) offsets.Clear();
                offsets.Add(key, offset);
            }
            graphics.DrawString(text, font, brush, new RectangleF(x, offset, width, height), format);
            return x + width;
        }

        private float MeasureOffset(string text, Font font, StringFormat format, int width,
            float scale, float origin, TextRenderingHint hint)
        {
            float middle = origin + height * scale / 2f;
            using (Bitmap bitmap = UiRendering.CreateLayeredBitmap(
                (int)Math.Ceiling((width + 4) * scale), (int)Math.Ceiling(2 * middle)))
            {
                using (Graphics probe = Graphics.FromImage(bitmap))
                {
                    probe.TextRenderingHint = hint;
                    probe.TranslateTransform(0, origin);
                    probe.ScaleTransform(scale, scale);
                    probe.DrawString(text, font, Brushes.White, new RectangleF(0, 0, width + 4, height), format);
                }
                int top = 0, bottom = bitmap.Height - 1;
                while (top <= bottom && !HasInk(bitmap, top)) top++;
                if (top > bottom) return 0;
                while (bottom > top && !HasInk(bitmap, bottom)) bottom--;
                // Use whole device pixels so a correction never blurs the hinted text.
                return (float)Math.Floor(middle - (top + bottom + 1) / 2f + 0.5f) / scale;
            }
        }

        private static bool HasInk(Bitmap bitmap, int y)
        {
            for (int x = 0; x < bitmap.Width; x++)
                if (bitmap.GetPixel(x, y).A >= 48) return true;
            return false;
        }
    }

    internal static class UiRendering
    {
        public const float LogicalDpi = 96f;

        private static readonly string[] FallbackFontNames =
        {
            "Microsoft YaHei UI",
            "Segoe UI",
            "Microsoft Sans Serif"
        };

        private static readonly string[] SafeTextFontNames =
        {
            "Microsoft YaHei UI", "Microsoft YaHei", "Segoe UI", "SimSun", "NSimSun",
            "DengXian", "FangSong", "KaiTi", "Arial", "Tahoma", "Calibri", "Microsoft Sans Serif",
            "Microsoft JhengHei UI", "Microsoft JhengHei", "Yu Gothic UI", "Meiryo UI",
            "Noto Sans CJK SC", "Noto Sans SC", "Source Han Sans SC"
        };

        public static Bitmap CreateLayeredBitmap(int width, int height)
        {
            Bitmap bitmap = new Bitmap(
                Math.Max(1, width),
                Math.Max(1, height),
                PixelFormat.Format32bppPArgb);
            bitmap.SetResolution(LogicalDpi, LogicalDpi);
            return bitmap;
        }

        public static Font CreateTextFont(string requestedName, float size, FontStyle style)
        {
            List<string> candidates = new List<string>();
            if (IsSafeTextFontName(requestedName))
                candidates.Add(requestedName.Trim());
            foreach (string fallback in FallbackFontNames)
            {
                if (!ContainsIgnoreCase(candidates, fallback))
                    candidates.Add(fallback);
            }

            foreach (string candidate in candidates)
            {
                try
                {
                    Font font = new Font(candidate, size, style, GraphicsUnit.Point);
                    if (IsSafeTextFontName(font.FontFamily.Name) &&
                        String.Equals(font.FontFamily.Name, candidate, StringComparison.OrdinalIgnoreCase))
                        return font;
                    font.Dispose();
                }
                catch
                {
                }
            }

            return new Font(FontFamily.GenericSansSerif, size, style, GraphicsUnit.Point);
        }

        public static string NormalizeFontName(string requestedName)
        {
            using (Font font = CreateTextFont(requestedName, 9f, FontStyle.Regular))
                return font.FontFamily.Name;
        }

        public static StringFormat CreateTextFormat()
        {
            StringFormat format = (StringFormat)StringFormat.GenericTypographic.Clone();
            format.FormatFlags &= ~(StringFormatFlags.FitBlackBox |
                StringFormatFlags.LineLimit | StringFormatFlags.NoClip);
            return format;
        }

        public static bool IsSafeTextFontName(string fontName)
        {
            if (String.IsNullOrWhiteSpace(fontName))
                return false;
            string value = fontName.Trim();
            foreach (string safeName in SafeTextFontNames)
            {
                if (String.Equals(value, safeName, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static bool ContainsIgnoreCase(List<string> values, string candidate)
        {
            foreach (string value in values)
            {
                if (String.Equals(value, candidate, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }
    }
}
