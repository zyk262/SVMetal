using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace SVMetalManager.UI
{
    /// <summary>
    /// Lightweight high-DPI vector real-time chart control (zero external dependencies, zero render-thread stall).
    /// Displays live value, average, peak, grid lines, and smooth polyline + area fill.
    /// </summary>
    public class SparklineChart : Border
    {
        private readonly TextBlock _lblTitle;
        private readonly TextBlock _lblStats;
        private readonly Canvas _canvas;
        private readonly Brush _strokeBrush;
        private readonly string _unit;
        private readonly double _fixedMax;
        private List<double> _values = new List<double>();

        public SparklineChart(string title, string unit, string strokeHex, double fixedMax = 0)
        {
            _unit = unit;
            _fixedMax = fixedMax;
            var col = (Color)ColorConverter.ConvertFromString(strokeHex);
            _strokeBrush = new SolidColorBrush(col);
            _strokeBrush.Freeze();

            SetResourceReference(BackgroundProperty, "BgCard");
            SetResourceReference(BorderBrushProperty, "BorderSubtle");
            BorderThickness = new Thickness(1);
            CornerRadius = new CornerRadius(10);
            Padding = new Thickness(14, 12, 14, 12);

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(95) });

            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            _lblTitle = new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeights.SemiBold };
            _lblTitle.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            DockPanel.SetDock(_lblTitle, Dock.Left);

            _lblStats = new TextBlock { Text = "当前: -   均值: -   峰值: -", FontSize = 11.5, HorizontalAlignment = HorizontalAlignment.Right };
            _lblStats.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
            DockPanel.SetDock(_lblStats, Dock.Right);

            header.Children.Add(_lblTitle);
            header.Children.Add(_lblStats);
            Grid.SetRow(header, 0);
            grid.Children.Add(header);

            _canvas = new Canvas { ClipToBounds = true, Height = 95 };
            _canvas.SizeChanged += (_, __) => Redraw();
            Grid.SetRow(_canvas, 1);
            grid.Children.Add(_canvas);

            Child = grid;
        }

        public void SetData(List<double> values)
        {
            _values = values ?? new List<double>();
            if (_values.Count == 0)
            {
                _lblStats.Text = "当前: -   均值: -   峰值: -";
            }
            else
            {
                double cur = _values[_values.Count - 1];
                double avg = _values.Average();
                double max = _values.Max();
                _lblStats.Text = $"当前: {cur:F1}{_unit}   均值: {avg:F1}{_unit}   峰值: {max:F1}{_unit}";
            }
            Redraw();
        }

        private void Redraw()
        {
            _canvas.Children.Clear();
            double w = _canvas.ActualWidth;
            double h = _canvas.ActualHeight;
            if (w < 10 || h < 10) return;

            var gridBrush = Application.Current?.Resources["BorderSubtle"] as Brush ?? Brushes.Gray;
            for (int i = 1; i <= 3; i++)
            {
                double y = h * i / 4.0;
                _canvas.Children.Add(new Line
                {
                    X1 = 0, Y1 = y, X2 = w, Y2 = y,
                    Stroke = gridBrush, StrokeThickness = 0.7, Opacity = 0.45,
                    StrokeDashArray = new DoubleCollection { 3, 3 }
                });
            }

            if (_values.Count < 2) return;
            double maxVal = _fixedMax > 0 ? _fixedMax : Math.Max(1.0, _values.Max() * 1.15);

            var linePts = new PointCollection();
            var areaPts = new PointCollection();
            areaPts.Add(new Point(0, h));

            int n = _values.Count;
            for (int i = 0; i < n; i++)
            {
                double x = w * i / Math.Max(1, n - 1);
                double norm = Math.Max(0, Math.Min(1.0, _values[i] / maxVal));
                double y = h - norm * (h - 6) - 3;
                linePts.Add(new Point(x, y));
                areaPts.Add(new Point(x, y));
            }
            areaPts.Add(new Point(w, h));

            var fill = _strokeBrush.Clone();
            fill.Opacity = 0.16;
            _canvas.Children.Add(new Polygon { Points = areaPts, Fill = fill });
            _canvas.Children.Add(new Polyline { Points = linePts, Stroke = _strokeBrush, StrokeThickness = 2.0 });
        }
    }
}
