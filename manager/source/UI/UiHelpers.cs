using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SVMetalManager.UI
{
    public static class UiHelpers
    {
        public static Border Card(UIElement child, Thickness? margin = null, Thickness? padding = null)
        {
            var b = new Border
            {
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                Padding = padding ?? new Thickness(16, 14, 16, 14),
                Margin = margin ?? new Thickness(0, 0, 0, 12),
                Child = child
            };
            b.SetResourceReference(Border.BackgroundProperty, "BgCard");
            b.SetResourceReference(Border.BorderBrushProperty, "BorderSubtle");
            return b;
        }

        public static TextBlock PageTitle(string title, string subtitle = null)
        {
            var tb = new TextBlock
            {
                Text = title,
                FontSize = 20,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, subtitle == null ? 14 : 4)
            };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            return tb;
        }

        public static StackPanel PageHeader(string title, string subtitle)
        {
            var sp = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
            sp.Children.Add(PageTitle(title, subtitle));
            var sub = new TextBlock { Text = subtitle, FontSize = 12.5, TextWrapping = TextWrapping.Wrap };
            sub.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
            sp.Children.Add(sub);
            return sp;
        }

        public static TextBlock SectionTitle(string text)
        {
            var tb = new TextBlock
            {
                Text = text,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 10)
            };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            return tb;
        }

        public static TextBlock MutedText(string text, double size = 12)
        {
            var tb = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
            return tb;
        }

        public static TextBlock PrimaryText(string text, double size = 13, FontWeight? weight = null)
        {
            var tb = new TextBlock
            {
                Text = text,
                FontSize = size,
                FontWeight = weight ?? FontWeights.Normal,
                TextWrapping = TextWrapping.Wrap
            };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            return tb;
        }

        public static Button ActionButton(string text, Action onClick, bool primary = false, bool danger = false)
        {
            var btn = new Button
            {
                Content = text,
                Padding = new Thickness(14, 7, 14, 7),
                Margin = new Thickness(0, 0, 8, 6),
                FontSize = 12.5,
                FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal,
                Cursor = System.Windows.Input.Cursors.Hand,
                BorderThickness = new Thickness(1)
            };
            if (primary)
            {
                btn.SetResourceReference(Button.BackgroundProperty, "Accent");
                btn.SetResourceReference(Button.ForegroundProperty, "AccentFg");
                btn.SetResourceReference(Button.BorderBrushProperty, "Accent");
            }
            else if (danger)
            {
                btn.SetResourceReference(Button.BackgroundProperty, "BgCardAlt");
                btn.SetResourceReference(Button.ForegroundProperty, "Danger");
                btn.SetResourceReference(Button.BorderBrushProperty, "Danger");
            }
            else
            {
                btn.SetResourceReference(Button.BackgroundProperty, "BgCardAlt");
                btn.SetResourceReference(Button.ForegroundProperty, "TextPrimary");
                btn.SetResourceReference(Button.BorderBrushProperty, "BorderSubtle");
            }
            btn.Click += (_, __) => onClick?.Invoke();
            return btn;
        }

        public static (Border card, TextBlock valBlock, TextBlock subBlock) KpiCard(string label, string initialValue, string subText = "")
        {
            var sp = new StackPanel();
            var lbl = new TextBlock { Text = label, FontSize = 11.5 };
            lbl.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
            var val = new TextBlock { Text = initialValue, FontSize = 19, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 4, 0, 2) };
            val.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            var sub = new TextBlock { Text = subText, FontSize = 11, TextWrapping = TextWrapping.Wrap };
            sub.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
            sp.Children.Add(lbl);
            sp.Children.Add(val);
            sp.Children.Add(sub);
            return (Card(sp, new Thickness(0, 0, 10, 10), new Thickness(14, 10, 14, 10)), val, sub);
        }

        public static Border Badge(string text, string colorResKey = "Accent")
        {
            var tb = new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeights.SemiBold };
            tb.SetResourceReference(TextBlock.ForegroundProperty, colorResKey);
            var b = new Border
            {
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(8, 2, 8, 2),
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = tb
            };
            b.SetResourceReference(Border.BackgroundProperty, "BadgeBg");
            return b;
        }

        public static Grid KeyValueRow(string key, UIElement valueControl, string hint = null)
        {
            var g = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(195) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            left.Children.Add(PrimaryText(key, 12.5, FontWeights.Medium));
            if (!string.IsNullOrEmpty(hint))
                left.Children.Add(MutedText(hint, 11));
            Grid.SetColumn(left, 0);
            Grid.SetColumn(valueControl, 1);
            g.Children.Add(left);
            g.Children.Add(valueControl);
            return g;
        }

        public static ComboBox StyledCombo(params string[] items)
        {
            var cb = new ComboBox { MinWidth = 180, Padding = new Thickness(8, 5, 8, 5), FontSize = 12.5 };
            foreach (var it in items) cb.Items.Add(it);
            return cb;
        }

        public static TextBox StyledTextBox(string initial = "", bool readOnly = false)
        {
            var tb = new TextBox
            {
                Text = initial,
                IsReadOnly = readOnly,
                Padding = new Thickness(8, 5, 8, 5),
                FontSize = 12.5,
                BorderThickness = new Thickness(1)
            };
            tb.SetResourceReference(TextBox.BackgroundProperty, "BgInput");
            tb.SetResourceReference(TextBox.ForegroundProperty, "TextPrimary");
            tb.SetResourceReference(TextBox.BorderBrushProperty, "BorderSubtle");
            return tb;
        }

        public static ScrollViewer ScrollPage(UIElement content)
        {
            return new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(22, 18, 22, 22),
                Content = content
            };
        }
    }
}
