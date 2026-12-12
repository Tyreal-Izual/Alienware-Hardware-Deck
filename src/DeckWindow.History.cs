using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace HardwareDeck
{
    public sealed class HistoryPoint
    {
        public DateTime Time;
        public double? Cpu, Gpu, Download, Upload;
    }

    public sealed partial class DeckWindow
    {
        const int HistorySeconds = 120;
        const double Left = 40, Right = 12, Top = 16, Bottom = 26;
        readonly List<HistoryPoint> history = new List<HistoryPoint>();
        readonly List<HistoryChart> charts = new List<HistoryChart>();

        sealed class HistoryChart
        {
            public Canvas Canvas;
            public string Prefix;
            public bool Network;
            public Func<HistoryPoint, double?> Value;
            public Size Size;
            public double Maximum;
            public Path Trace;
            public Ellipse Marker;
        }

        void RegisterChart(string prefix, Func<HistoryPoint, double?> value, string color, bool network = false)
        {
            var canvas = Find<Canvas>(prefix);
            var chart = new HistoryChart
            {
                Canvas = canvas,
                Prefix = prefix,
                Value = value,
                Network = network,
                Trace = new Path { Stroke = Brush(color), StrokeThickness = 2 },
                Marker = new Ellipse { Width = 6, Height = 6, Fill = Brush(color) }
            };
            charts.Add(chart);
            canvas.SizeChanged += (s, e) => Draw(chart);
            canvas.MouseMove += (s, e) => InspectChart(chart, e.GetPosition(canvas).X);
        }

        void UpdateHistory(double? cpu, double? gpu, NetworkData network)
        {
            if (network == null)
                network = new NetworkData { Detail = "Waiting for network data" };
            string source = network.Detail + "\n" + string.Join(", ", network.AdapterNames ?? new string[0]) +
                "\nRates are bytes per second, including local-network traffic.";
            Find<TextBlock>("DownloadChartTitle").ToolTip = source;
            Find<TextBlock>("UploadChartTitle").ToolTip = source;

            // A clock correction starts a new timeline. Never keep future peaks.
            if (history.Count > 0 && history[history.Count - 1].Time > lastUpdate)
                history.Clear();
            history.RemoveAll(p => (lastUpdate - p.Time).TotalSeconds > HistorySeconds);
            history.Add(new HistoryPoint
            {
                Time = lastUpdate, Cpu = cpu, Gpu = gpu,
                Download = network.DownloadBytesPerSecond, Upload = network.UploadBytesPerSecond
            });
            DrawCharts();
        }

        void DrawCharts()
        {
            foreach (var chart in charts)
                Draw(chart);
        }

        static void ChartText(Canvas canvas, string text, double x, double y)
        {
            var label = new TextBlock { Text = text, Foreground = Brush("#93A7B8"), FontSize = 10 };
            Canvas.SetLeft(label, x);
            Canvas.SetTop(label, y);
            canvas.Children.Add(label);
        }

        static void DrawAxes(HistoryChart chart, double plotWidth, double plotHeight, double maximum)
        {
            var canvas = chart.Canvas;
            if (chart.Size == canvas.RenderSize && chart.Maximum == maximum)
                return;
            chart.Size = canvas.RenderSize;
            chart.Maximum = maximum;
            canvas.Children.Clear();
            bool network = chart.Network;
            double divisor = network ? NetworkRates.Divisor(maximum) : 1;
            ChartText(canvas, network ? NetworkRates.Unit(divisor) : "°C", 0, 0);
            int steps = network ? 4 : (int)(maximum / 30);
            for (int step = 0; step <= steps; step++)
            {
                double level = maximum * step / steps;
                double y = Top + plotHeight * (1 - level / maximum);
                canvas.Children.Add(new Line { X1 = Left, X2 = Left + plotWidth, Y1 = y, Y2 = y, Stroke = Brush("#243746"), StrokeThickness = 1 });
                ChartText(canvas, (level / divisor).ToString(network ? "0.##" : "0", CultureInfo.InvariantCulture), 3, y - 7);
            }

            for (int seconds = HistorySeconds; seconds >= 0; seconds -= 30)
            {
                double x = Left + plotWidth * (1 - seconds / (double)HistorySeconds);
                canvas.Children.Add(new Line { X1 = x, X2 = x, Y1 = Top, Y2 = Top + plotHeight, Stroke = Brush("#1B2A36"), StrokeThickness = 1 });
                var label = new TextBlock
                {
                    Text = seconds == 0 ? "Now" : seconds + " s ago",
                    Foreground = Brush("#93A7B8"),
                    FontSize = 10
                };
                label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Canvas.SetLeft(label, Math.Max(0, Math.Min(canvas.ActualWidth - label.DesiredSize.Width, x - label.DesiredSize.Width / 2)));
                Canvas.SetTop(label, Top + plotHeight + 7);
                canvas.Children.Add(label);
            }

            canvas.Children.Add(chart.Trace);
            canvas.Children.Add(chart.Marker);
        }

        void Draw(HistoryChart chart)
        {
            double width = chart.Canvas.ActualWidth - Left - Right;
            double height = chart.Canvas.ActualHeight - Top - Bottom;
            if (history.Count == 0 || width <= 0 || height <= 0)
                return;

            double min = double.PositiveInfinity, peak = 0;
            foreach (var point in history)
            {
                double? sample = chart.Value(point);
                if (!sample.HasValue)
                    continue;
                min = Math.Min(min, sample.Value);
                peak = Math.Max(peak, sample.Value);
            }
            double maximum = chart.Network ? NetworkRates.AxisMaximum(peak) : Math.Max(120, Math.Ceiling(peak / 30) * 30);
            DrawAxes(chart, width, height, maximum);

            var geometry = new StreamGeometry();
            using (var path = geometry.Open())
            {
                bool connected = false;
                foreach (var point in history)
                {
                    double? sample = chart.Value(point);
                    if (!sample.HasValue)
                    {
                        connected = false;
                        continue;
                    }
                    double age = (lastUpdate - point.Time).TotalSeconds;
                    var position = new Point(Left + width * (1 - age / HistorySeconds), Top + height * (1 - sample.Value / maximum));
                    if (connected)
                        path.LineTo(position, true, false);
                    else
                        path.BeginFigure(position, false, false);
                    connected = true;
                }
            }
            geometry.Freeze();
            chart.Trace.Data = geometry;

            double? current = chart.Value(history[history.Count - 1]);
            chart.Marker.Visibility = current.HasValue ? Visibility.Visible : Visibility.Collapsed;
            if (current.HasValue)
            {
                Canvas.SetLeft(chart.Marker, Left + width - 3);
                Canvas.SetTop(chart.Marker, Top + height * (1 - current.Value / maximum) - 3);
            }
            string prefix = chart.Prefix;
            Text(prefix + "Current", chart.Network ? NetworkRates.Format(current) : Display(current, " °C", "0.0"));
            if (chart.Network)
            {
                var info = latest.Network;
                int count = info == null ? 0 : info.AdapterCount;
                Text(prefix + "Summary", current.HasValue ? "Peak " + NetworkRates.Format(peak) + " · " + count +
                    (count == 1 ? " adapter" : " adapters") + " · Hover to inspect" :
                    (info == null ? "Waiting for network data" : info.Detail));
                Find<TextBlock>(prefix + "Current").ToolTip = Find<TextBlock>(prefix + "Title").ToolTip;
                Find<TextBlock>(prefix + "Summary").ToolTip = Find<TextBlock>(prefix + "Title").ToolTip;
            }
            else
                Text(prefix + "Summary", double.IsPositiveInfinity(min) ? "No temperature samples" :
                    "Min " + min.ToString("0.0") + " °C   ·   Max " + peak.ToString("0.0") + " °C   ·   Hover to inspect");
        }

        void InspectChart(HistoryChart chart, double x)
        {
            if (history.Count == 0)
                return;
            var canvas = chart.Canvas;
            double fraction = Math.Max(0, Math.Min(1, (x - Left) / Math.Max(1, canvas.ActualWidth - Left - Right)));
            double age = HistorySeconds * (1 - fraction);
            var point = history[0];
            double nearest = double.PositiveInfinity;
            foreach (var candidate in history)
            {
                double difference = (lastUpdate - candidate.Time).TotalSeconds - age;
                if (Math.Abs(difference) < nearest)
                {
                    nearest = Math.Abs(difference);
                    point = candidate;
                }
                if (difference <= 0)
                    break;
            }
            double intervalSeconds = interval / 1000.0;
            if (age - (lastUpdate - history[0].Time).TotalSeconds > intervalSeconds || nearest > intervalSeconds * 1.5)
            {
                canvas.ToolTip = "No sample at this time";
                return;
            }
            double? value = chart.Value(point);
            canvas.ToolTip = point.Time.ToLocalTime().ToString("HH:mm:ss") + "  ·  " +
                (chart.Network ? NetworkRates.Format(value) : Display(value, " °C", "0.0"));
        }
    }
}
