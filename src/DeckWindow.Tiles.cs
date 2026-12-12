using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace HardwareDeck
{
    public sealed partial class DeckWindow
    {
        readonly Dictionary<string, SensorTile> fanTiles = new Dictionary<string, SensorTile>();
        readonly Dictionary<string, SensorTile> temperatureTiles = new Dictionary<string, SensorTile>();

        void UpdateSensorTiles(Snapshot value, GpuData gpu)
        {
            var temp = value.CpuTemperature;
            Text("AwccState", value.AwccStatus);
            Find<TextBlock>("AwccState").Foreground = Brush(value.Sensors.Count > 0 ? "#93A7B8" : "#E4B77A");
            var fans = value.Sensors.Where(s => s.Kind == "fan").ToList();
            Text("FanSummary", fans.Count(f => f.Value.HasValue) + " / " + fans.Count + " fan RPM channels available");
            var fanKeys = fans.Select(f => f.Id).ToList();
            fanKeys.Add("gpu.fan");
            if (fans.Count == 0)
                fanKeys.Add("awcc.unavailable");
            ReconcileTiles(Find<UniformGrid>("FanPanel"), fanTiles, fanKeys, false);
            foreach (var fan in fans)
            {
                var associated = value.Sensors.FirstOrDefault(s => s.Kind == "temperature" && s.Id == fan.FanTemperatureSensorId);
                string relation = fan.FanSensorCode.HasValue ? "Firmware association code: " + fan.FanSensorCode : "Firmware association unavailable";
                if (associated != null)
                    relation += "\nRelated temperature: " + associated.Name + " · " + associated.Id;
                relation += "\nThis does not identify the physical fan position.";
                fanTiles[fan.Id].Update(fan.Name, Display(fan.Value, " RPM", "0"), fan.Id + "\n" + relation, fan.Value, fan.Maximum, "#50D7B2");
            }

            fanTiles["gpu.fan"].Update("GPU fan", Display(gpu.FanPercent, " %", "0"), "NVIDIA · Driver-reported percentage", gpu.FanPercent, 100, "#8EB8FF");
            if (fans.Count == 0)
                fanTiles["awcc.unavailable"].Update("Chassis fans", "—", "Waiting for AWCC fan RPM", null, null, "#E4B77A");
            var extraTemperatures = value.Sensors.Where(s => s.Kind == "temperature" && (temp == null || s.Id != temp.Id)).ToList();
            ReconcileTiles(Find<UniformGrid>("TemperaturePanel"), temperatureTiles, extraTemperatures.Select(s => s.Id).ToList(), true);
            foreach (var extra in extraTemperatures)
                temperatureTiles[extra.Id].Update(extra.Name, Display(extra.Value, " °C", "0"), extra.Id, null, null, "#DCE8F2");
        }

        sealed class SensorTile
        {
            public readonly Border Surface;
            readonly TextBlock label, reading;
            readonly ProgressBar bar;
            readonly bool temperatureTile;
            public SensorTile(bool temperature, bool dense)
            {
                temperatureTile = temperature;
                label = new TextBlock
                {
                    Foreground = Brush("#9CAEBB"),
                    FontSize = 11,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                reading = new TextBlock
                {
                    FontWeight = FontWeights.Bold,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                bar = new ProgressBar
                {
                    Maximum = 100,
                    Height = 3,
                    Background = Brush("#253442"),
                    Visibility = temperature ? Visibility.Collapsed : Visibility.Hidden
                };
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition());
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                for (int i = 0; i < 3; i++)
                    grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                grid.Children.Add(label);
                grid.Children.Add(reading);
                grid.Children.Add(bar);
                Grid.SetRow(reading, 1);
                Grid.SetRow(bar, 2);
                Grid.SetColumnSpan(label, 2);
                Grid.SetColumnSpan(reading, 2);
                Grid.SetColumnSpan(bar, 2);
                Surface = new Border
                {
                    Child = grid,
                    Margin = new Thickness(4, 0, 4, 0),
                    CornerRadius = new CornerRadius(7),
                    Background = Brush(temperature ? "#162631" : "#0D161F")
                };
                SetDensity(dense);
            }

            public void SetDensity(bool dense)
            {
                Surface.Padding = new Thickness(10, temperatureTile ? 5 : dense ? 5 : 8, 10, temperatureTile ? 5 : dense ? 5 : 8);
                reading.FontSize = temperatureTile ? 14 : dense ? 21 : 23;
                reading.Margin = new Thickness(0, temperatureTile ? (dense ? 0 : 2) : (dense ? 2 : 4), 0, 0);
                bar.Margin = new Thickness(0, dense ? 4 : 6, 0, 0);
                if (temperatureTile)
                {
                    Grid.SetRow(reading, dense ? 0 : 1);
                    Grid.SetColumn(reading, dense ? 1 : 0);
                    Grid.SetColumnSpan(label, dense ? 1 : 2);
                    Grid.SetColumnSpan(reading, dense ? 1 : 2);
                    label.Margin = new Thickness(0, 0, dense ? 5 : 0, 0);
                    label.VerticalAlignment = VerticalAlignment.Center;
                }
            }

            public void Update(string name, string value, string source, double? current, double? maximum, string accent)
            {
                label.Text = name;
                reading.Text = value;
                reading.Foreground = Brush(accent);
                Surface.ToolTip = name + "\n" + source;
                if (bar.Visibility != Visibility.Collapsed)
                {
                    bar.Visibility = current.HasValue && maximum.HasValue && maximum > 0 ? Visibility.Visible : Visibility.Hidden;
                    bar.Value = bar.Visibility == Visibility.Visible ? Math.Max(0, Math.Min(100, current.Value / maximum.Value * 100)) : 0;
                    bar.Foreground = Brush(accent);
                }
            }
        }

        void ReconcileTiles(UniformGrid panel, Dictionary<string, SensorTile> tiles, List<string> keys, bool temperature)
        {
            panel.Visibility = keys.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (panel.Children.Count == keys.Count && keys.Select((key, index) => tiles.ContainsKey(key) && ReferenceEquals(panel.Children[index], tiles[key].Surface)).All(s => s))
                return;
            panel.Children.Clear();
            foreach (var removed in tiles.Keys.Except(keys).ToList())
                tiles.Remove(removed);
            foreach (var key in keys)
            {
                SensorTile tile;
                if (!tiles.TryGetValue(key, out tile))
                {
                    tiles[key] = tile = new SensorTile(temperature, compactLayout == true);
                }

                panel.Children.Add(tile.Surface);
            }

            panel.Rows = Math.Max(1, (int)Math.Ceiling(keys.Count / (temperature ? 9.0 : 6.0)));
        }
    }
}
