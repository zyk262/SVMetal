using System.Windows;
using System.Windows.Media;

namespace SVMetalManager.UI
{
    public static class ThemeManager
    {
        public static bool IsDark { get; private set; } = true;

        public static void Apply(bool dark)
        {
            IsDark = dark;
            var res = Application.Current?.Resources;
            if (res == null) return;

            if (dark)
            {
                SetBrush(res, "BgWindow", "#0B1120");
                SetBrush(res, "BgSidebar", "#111827");
                SetBrush(res, "BgCard", "#151F32");
                SetBrush(res, "BgCardAlt", "#1B2740");
                SetBrush(res, "BgInput", "#0F172A");
                SetBrush(res, "BgNavHover", "#1E293B");
                SetBrush(res, "BgNavActive", "#17304F");
                SetBrush(res, "BorderSubtle", "#25344E");
                SetBrush(res, "TextPrimary", "#F1F5F9");
                SetBrush(res, "TextSecondary", "#94A3B8");
                SetBrush(res, "TextMuted", "#64748B");
                SetBrush(res, "Accent", "#38BDF8");
                SetBrush(res, "AccentFg", "#082F49");
                SetBrush(res, "Success", "#34D399");
                SetBrush(res, "Warn", "#FBBF24");
                SetBrush(res, "Danger", "#F87171");
                SetBrush(res, "BadgeBg", "#1E293B");
            }
            else
            {
                SetBrush(res, "BgWindow", "#F8FAFC");
                SetBrush(res, "BgSidebar", "#EEF2F7");
                SetBrush(res, "BgCard", "#FFFFFF");
                SetBrush(res, "BgCardAlt", "#F1F5F9");
                SetBrush(res, "BgInput", "#FFFFFF");
                SetBrush(res, "BgNavHover", "#E2E8F0");
                SetBrush(res, "BgNavActive", "#DBEAFE");
                SetBrush(res, "BorderSubtle", "#CBD5E1");
                SetBrush(res, "TextPrimary", "#0F172A");
                SetBrush(res, "TextSecondary", "#475569");
                SetBrush(res, "TextMuted", "#64748B");
                SetBrush(res, "Accent", "#0284C7");
                SetBrush(res, "AccentFg", "#FFFFFF");
                SetBrush(res, "Success", "#059669");
                SetBrush(res, "Warn", "#D97706");
                SetBrush(res, "Danger", "#DC2626");
                SetBrush(res, "BadgeBg", "#E2E8F0");
            }
        }

        private static void SetBrush(ResourceDictionary res, string key, string hex)
        {
            var col = (Color)ColorConverter.ConvertFromString(hex);
            var br = new SolidColorBrush(col);
            br.Freeze();
            res[key] = br;
        }
    }
}
