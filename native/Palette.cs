// Theme palette: colours, brushes and fonts for the toolbar and the result window.
using System;
using System.Windows.Media;
using Microsoft.Win32;

namespace SelectionHelper
{
    internal sealed class Palette
    {
        public bool IsDark;

        public Color TextColor;
        public Color MutedColor;
        public Color PrimaryColor;
        public Color DangerColor;
        public Color TransparentColor;

        public Color ToolbarBackground;
        public Color ToolbarBorder;
        public Color ToolbarShadow;
        public double ToolbarShadowOpacity;
        public Color ToolbarHover;
        public Color HandleBackground;
        public Color HandleHover;

        public Color WindowBackground;
        public Color WindowBorder;
        public Color WindowShadow;
        public Color TitleButtonHover;
        public Color CloseHover;
        public Color PinActiveBackground;
        public Color OriginalBackground;
        public Color CodeBackground;
        public Color QuoteBorder;
        public Color ErrorBackground;
        public Color ErrorText;
        public Color BarBackground;
        public Color BarBorder;
        public Color BarButtonHover;
        public Color RuleColor;
        public Color ToastBackground;
        public Color ToastText;

        public FontFamily UiFont;
        public FontFamily CodeFont;

        public static Palette Create(string theme)
        {
            bool dark;
            if (string.Equals(theme, "dark", StringComparison.OrdinalIgnoreCase)) dark = true;
            else if (string.Equals(theme, "light", StringComparison.OrdinalIgnoreCase)) dark = false;
            else dark = !SystemUsesLightTheme();

            var p = new Palette();
            p.IsDark = dark;
            p.UiFont = new FontFamily("Segoe UI, Microsoft YaHei UI, Microsoft YaHei");
            p.CodeFont = new FontFamily("Consolas");
            p.TransparentColor = Color.FromArgb(0, 0, 0, 0);

            if (!dark)
            {
                p.TextColor = Rgb(0x1F, 0x23, 0x28);
                p.MutedColor = Rgb(0x6B, 0x72, 0x80);
                p.PrimaryColor = Rgb(0x25, 0x63, 0xEB);
                p.DangerColor = Rgb(0xDC, 0x26, 0x26);

                p.ToolbarBackground = Rgb(0xFF, 0xFF, 0xFF);
                p.ToolbarBorder = Rgba(0, 0, 0, 0.08);
                p.ToolbarShadow = Rgb(0x32, 0x32, 0x32);
                p.ToolbarShadowOpacity = 0.1;
                p.ToolbarHover = Rgba(0, 0, 0, 0.05);
                p.HandleBackground = Rgba(0, 0, 0, 0.04);
                p.HandleHover = Rgba(0, 0, 0, 0.08);

                p.WindowBackground = Rgb(0xFF, 0xFF, 0xFF);
                p.WindowBorder = Rgba(0, 0, 0, 0.12);
                p.WindowShadow = Rgba(0, 0, 0, 0.12);
                p.TitleButtonHover = Rgba(0, 0, 0, 0.06);
                p.CloseHover = Rgb(0xDC, 0x26, 0x26);
                p.PinActiveBackground = Rgba(0x25, 0x63, 0xEB, 0.14);
                p.OriginalBackground = Rgba(0, 0, 0, 0.05);
                p.CodeBackground = Rgba(0, 0, 0, 0.05);
                p.QuoteBorder = Rgba(0, 0, 0, 0.2);
                p.ErrorBackground = Rgb(0xFE, 0xF2, 0xF2);
                p.ErrorText = Rgb(0xDC, 0x26, 0x26);
                p.BarBackground = Rgb(0xFF, 0xFF, 0xFF);
                p.BarBorder = Rgba(0, 0, 0, 0.12);
                p.BarButtonHover = Rgba(0, 0, 0, 0.06);
                p.RuleColor = Rgba(0, 0, 0, 0.12);
                p.ToastBackground = Rgba(0, 0, 0, 0.78);
                p.ToastText = Rgb(0xFF, 0xFF, 0xFF);
            }
            else
            {
                p.TextColor = Rgb(0xE6, 0xE6, 0xE6);
                p.MutedColor = Rgb(0x9D, 0x9D, 0x9D);
                p.PrimaryColor = Rgb(0x6E, 0xA8, 0xFF);
                p.DangerColor = Rgb(0xF8, 0x71, 0x71);

                p.ToolbarBackground = Rgb(0x1E, 0x1E, 0x1E);
                p.ToolbarBorder = Rgba(0xFF, 0xFF, 0xFF, 0.2);
                p.ToolbarShadow = Rgb(0x32, 0x32, 0x32);
                p.ToolbarShadowOpacity = 0.3;
                p.ToolbarHover = Rgba(0xFF, 0xFF, 0xFF, 0.08);
                p.HandleBackground = Rgba(0xFF, 0xFF, 0xFF, 0.06);
                p.HandleHover = Rgba(0xFF, 0xFF, 0xFF, 0.12);

                p.WindowBackground = Rgb(0x25, 0x25, 0x26);
                p.WindowBorder = Rgba(0xFF, 0xFF, 0xFF, 0.16);
                p.WindowShadow = Rgba(0xFF, 0xFF, 0xFF, 0.16);
                p.TitleButtonHover = Rgba(0xFF, 0xFF, 0xFF, 0.1);
                p.CloseHover = Rgb(0xDC, 0x26, 0x26);
                p.PinActiveBackground = Rgba(0x6E, 0xA8, 0xFF, 0.2);
                p.OriginalBackground = Rgba(0xFF, 0xFF, 0xFF, 0.06);
                p.CodeBackground = Rgba(0xFF, 0xFF, 0xFF, 0.08);
                p.QuoteBorder = Rgba(0xFF, 0xFF, 0xFF, 0.3);
                p.ErrorBackground = Rgb(0x3B, 0x1D, 0x1D);
                p.ErrorText = Rgb(0xF8, 0x71, 0x71);
                p.BarBackground = Rgb(0x2D, 0x2D, 0x30);
                p.BarBorder = Rgba(0xFF, 0xFF, 0xFF, 0.16);
                p.BarButtonHover = Rgba(0xFF, 0xFF, 0xFF, 0.1);
                p.RuleColor = Rgba(0xFF, 0xFF, 0xFF, 0.16);
                p.ToastBackground = Rgba(0xFF, 0xFF, 0xFF, 0.86);
                p.ToastText = Rgb(0x1E, 0x1E, 0x1E);
            }
            return p;
        }

        public SolidColorBrush Brush(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        public SolidColorBrush TextBrush() { return Brush(TextColor); }
        public SolidColorBrush MutedBrush() { return Brush(MutedColor); }
        public SolidColorBrush PrimaryBrush() { return Brush(PrimaryColor); }
        public SolidColorBrush DangerBrush() { return Brush(DangerColor); }

        private static Color Rgb(int r, int g, int b)
        {
            return Color.FromArgb(255, (byte)r, (byte)g, (byte)b);
        }

        private static Color Rgba(int r, int g, int b, double a)
        {
            byte alpha = (byte)Math.Round(Math.Max(0.0, Math.Min(1.0, a)) * 255.0);
            return Color.FromArgb(alpha, (byte)r, (byte)g, (byte)b);
        }

        private static bool SystemUsesLightTheme()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (key == null) return true;
                    object value = key.GetValue("AppsUseLightTheme");
                    if (value == null) return true;
                    int flag = Convert.ToInt32(value);
                    return flag != 0;
                }
            }
            catch { return true; }
        }
    }
}
