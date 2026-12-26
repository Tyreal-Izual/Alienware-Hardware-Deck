using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using HardwareDeck;

// Render the real window content without showing a window or starting a collector.
// All values are fixtures; no WMI calls or hardware-mode writes are performed.
public static class DisplayTests
{
    static int checks;
    static readonly BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
    static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
        checks++;
    }

    static void Call(DeckWindow deck, string name, params object[] args)
    {
        typeof(DeckWindow).GetMethod(name, Private).Invoke(deck, args);
    }

    static Snapshot Fixture()
    {
        var sensors = new List<Reading>();
        for (int i = 1; i <= 9; i++)
            sensors.Add(new Reading { Id = "awcc.temp." + i, Name = "AWCC temp " + i, Kind = "temperature", Value = i == 1 ? 52 : 29 + i, Source = "AWCC WMI" });
        for (int i = 0; i < 5; i++)
            sensors.Add(new Reading { Id = "awcc.fan." + (50 + i), Name = "Fan " + (i + 1), Kind = "fan", Value = i == 4 ? (double?)null : 1100 + i * 170, Maximum = 4200, FanSensorCode = 1, FanTemperatureSensorId = "awcc.temp.1" });
        return new Snapshot
        {
            CapturedAt = DateTime.UtcNow.ToString("o"),
            ComputerModel = "Alienware Aurora R16",
            CpuName = "Intel(R) Core(TM) i9-14900KF",
            CpuLoad = 24,
            Cpu = new CpuTelemetry
            {
                FrequencyGHz = 5.12,
                PowerWatts = 83.6,
                VoltageVolts = 1.173,
                VoltageSource = "Intel XTU · AWCC CPU voltage source"
            },
            MemoryUsedGiB = 21.8,
            MemoryTotalGiB = 63.7,
            Gpu = new GpuData
            {
                Name = "NVIDIA GeForce RTX 4090",
                Load = 36,
                Temperature = 43.5,
                ClockMHz = 2520,
                PowerWatts = 146,
                PowerLimitWatts = 450,
                FanPercent = 32,
                MemoryUsedMiB = 5120,
                MemoryTotalMiB = 24564
            },
            Network = new NetworkData
            {
                DownloadBytesPerSecond = 1250000,
                UploadBytesPerSecond = 42000,
                AdapterCount = 1,
                AdapterNames = new[]
                {
                    "Ethernet"
                },
                Status = "Connected",
                Detail = "Physical adapter traffic · Includes LAN transfers"
            },
            Sensors = sensors,
            CpuTemperature = sensors[0],
            CpuTemperatureSelection = "Selected temperature source: awcc.temp.1",
            AwccStatus = "AWCC sensors connected",
            SampleMilliseconds = 12,
            Preset = new PresetState
            {
                Cooling = 160,
                Cpu = 0,
                CpuReadable = true,
                Limits = LimitFixture(false),
                PowerLimitWatts = 180,
                ShortPowerLimitWatts = 253,
                PowerVerified = true,
                CanChange = true,
                CanSelectPerformanceCooling = true,
                CapturedAt = DateTime.UtcNow.ToString("o"),
                Detail = "Fixture CPU readback verified"
            },
            ThermalMode = new ThermalModeState
            {
                CurrentId = 160,
                CurrentName = "Balanced",
                CanChange = true,
                Presets = new List<ThermalPreset>
                {
                    new ThermalPreset
                    {
                        Id = 163,
                        Name = "Quiet"
                    },
                    new ThermalPreset
                    {
                        Id = 160,
                        Name = "Balanced"
                    },
                    new ThermalPreset
                    {
                        Id = 161,
                        Name = "Performance"
                    }
                }
            }
        };
    }

    static CpuLimitReading LimitFixture(bool boot)
    {
        return new CpuLimitReading
        {
            IccMaxAmps = boot ? 316 : 307,
            Pcores = Enumerable.Range(0, 8).Select(i => new PcoreLimit
            {
                Index = i,
                Favored = i == 4 || i == 5,
                Ratio = i == 4 || i == 5 ? (boot ? 61 : 60) : (boot ? 58 : 57)
            }).ToList(),
            ActivePcoreRatios = new decimal[] { 60, 60, 57, 57, 57, 57, 57, 57 },
            EcoreRatios = Enumerable.Repeat(44m, 16).ToArray(),
            ActiveEcoreRatios = Enumerable.Repeat(44m, 16).ToArray()
        };
    }

    static Snapshot FirmwareFixture()
    {
        var sample = Fixture();
        sample.Preset.Cpu = null;
        sample.Preset.FirmwareStartup = true;
        sample.Preset.Limits = LimitFixture(true);
        sample.Preset.Detail = "Firmware / Startup state · Matches the observed R16 startup CPU settings · Cooling power limits verified";
        return sample;
    }

    static void TestCpuLimitStrip(DeckWindow deck, Window window)
    {
        var sample = FirmwareFixture();
        Call(deck, "Update", sample);
        Func<string, TextBlock> block = name => (TextBlock)window.FindName(name);
        Check((string)block("IccSecond").Tag == "Current" && (string)block("FavoredSecond").Tag == "Current" &&
            (string)block("OtherPSecond").Tag == "Current" && (string)block("EcoreFirst").Tag == "Current",
            "Startup limits highlight their actual values despite no OEM CPU preset");
        Check(block("FavoredCoreLabel").Text == "Favored P4/P5", "Label identifies the metadata-reported favored cores");
        Check(typeof(DeckWindow).GetField("pendingRequest", Private).GetValue(deck) == null &&
            !block("IccSecond").Focusable && !block("EcoreSecond").Focusable,
            "Limit badges are read-only and queue no tuning request");
        Check(Convert.ToString(((FrameworkElement)window.FindName("FavoredLimits")).ToolTip).Contains("1: 60×") &&
            Convert.ToString(((FrameworkElement)window.FindName("FavoredLimits")).ToolTip).Contains("IsFavoredCore"),
            "Ratio tooltip separates favored metadata and active-core-count ceilings");
        string etip = Convert.ToString(((FrameworkElement)window.FindName("EcoreLimits")).ToolTip);
        Check(etip.Contains("E0: 44×") && etip.Contains("E15: 44×") && etip.Contains("16: 44×") &&
            etip.Contains("Active E-core count limits"), "E-core tooltip includes both complete groups with distinct numbering");

        sample.Preset.Limits.EcoreRatios = Enumerable.Repeat(45m, 16).ToArray();
        sample.Preset.Limits.ActiveEcoreRatios = Enumerable.Repeat(45m, 16).ToArray();
        sample.Preset.FirmwareStartup = false;
        Call(deck, "Update", sample);
        Check((string)block("EcoreSecond").Tag == "Current" && block("EcoreFirst").Tag == null,
            "Highlight actual 45x E-core limits even without a recognized full CPU preset");
        sample.Preset.Limits.EcoreRatios[15] = 44;
        Call(deck, "Update", sample);
        Check(block("EcoreActual").Text == "Mixed" && block("EcoreFirst").Tag == null && block("EcoreSecond").Tag == null,
            "Mixed individual E-core limits do not highlight a uniform reference");
        sample.Preset.Limits.EcoreRatios[15] = 45;
        sample.Preset.Limits.ActiveEcoreRatios[15] = 44;
        Call(deck, "Update", sample);
        Check(block("EcoreActual").Text == "Mixed" && block("EcoreSecond").Tag == null,
            "Active-count disagreement cannot retain the 45x highlight");
        sample.Preset.Limits.ActiveEcoreRatios = null;
        Call(deck, "Update", sample);
        Check(block("EcoreActual").Text == "—" && block("EcoreSecond").Tag == null,
            "Incomplete E-core readback clears highlights");
        sample.Preset.Limits.EcoreRatios = Enumerable.Repeat(46m, 16).ToArray();
        sample.Preset.Limits.ActiveEcoreRatios = Enumerable.Repeat(46m, 16).ToArray();
        Call(deck, "Update", sample);
        Check(block("EcoreActual").Text == "Other: 46×" && block("EcoreFirst").Tag == null && block("EcoreSecond").Tag == null,
            "Custom E-core ratios are displayed without substituting an OEM reference");

        sample = FirmwareFixture();
        sample.Preset.FirmwareStartup = false;
        sample.Preset.Limits.IccMaxAmps = 320;
        foreach (var core in sample.Preset.Limits.Pcores.Where(c => c.Favored == true)) core.Ratio = 62;
        Call(deck, "Update", sample);
        Check(block("IccFirst").Tag == null && block("IccSecond").Tag == null && block("IccActual").Text == "Other: 320 A",
            "A custom current limit is shown without selecting a known reference");
        Check(block("FavoredActual").Text == "Other: 62×" && block("FavoredSecond").Tag == null,
            "A custom uniform core limit is not clamped to a known option");
        sample = FirmwareFixture();
        sample.Preset.Limits.Pcores[4].Ratio = 62;
        Call(deck, "Update", sample);
        Check(block("FavoredActual").Text == "Mixed" && block("FavoredFirst").Tag == null && block("FavoredSecond").Tag == null,
            "Mixed per-core limits never masquerade as one group value");
        sample = FirmwareFixture();
        sample.Preset.Limits.Pcores[0].Favored = null;
        Call(deck, "Update", sample);
        Check(block("FavoredActual").Text == "—" && block("OtherPActual").Text == "—" &&
            (string)block("IccSecond").Tag == "Current" && (string)block("EcoreFirst").Tag == "Current",
            "Missing P-core metadata does not hide valid IccMax or E-core limits or invent core groups");
        sample = Fixture();
        Call(deck, "Update", sample);
        Check((string)block("IccFirst").Tag == "Current" && (string)block("FavoredFirst").Tag == "Current" &&
            (string)block("OtherPFirst").Tag == "Current" && (string)block("EcoreFirst").Tag == "Current",
            "New readback updates all limit highlights");
        var actual = FirmwareFixture().Preset;
        actual.Limits.EcoreRatios = Enumerable.Repeat(45m, 16).ToArray();
        actual.Limits.ActiveEcoreRatios = Enumerable.Repeat(45m, 16).ToArray();
        actual.FirmwareStartup = false;
        Call(deck, "CompletePreset", new PresetResult { Success = false, Actual = actual, Message = "Readback differs" });
        Check((string)block("OtherPSecond").Tag == "Current" && (string)block("EcoreSecond").Tag == "Current",
            "Worker completion updates P/E-core limits immediately from actual state");
        sample = FirmwareFixture();
        sample.Preset.CpuReadable = false;
        Call(deck, "Update", sample);
        Check(block("IccSecond").Tag == null && block("FavoredSecond").Tag == null && block("IccActual").Text == "—" &&
            block("EcoreFirst").Tag == null && block("EcoreActual").Text == "—",
            "Unreadable settings clear all limit highlights");
        sample = FirmwareFixture();
        Call(deck, "Update", sample);
        typeof(DeckWindow).GetField("lastUpdate", Private).SetValue(deck, DateTime.UtcNow.AddSeconds(-30));
        Call(deck, "UpdateStatus");
        Check(block("IccSecond").Tag == null && block("OtherPSecond").Tag == null && block("EcoreFirst").Tag == null,
            "Stale settings cannot remain highlighted");
    }

    static void TestGpuRecovery(DeckWindow deck, Window window)
    {
        var sample = Fixture();
        sample.Gpu = new GpuData { Error = "GPU unavailable · Retrying shortly" };
        sample.CpuLoad = 56;
        Call(deck, "Update", sample);
        Check(((TextBlock)window.FindName("GpuLoad")).Text == "—" &&
            ((TextBlock)window.FindName("GpuTemp")).Text == "—" &&
            ((TextBlock)window.FindName("GpuHint")).Text == sample.Gpu.Error,
            "GPU failure clears readings and explains recovery without closing the dashboard");
        Check(((TextBlock)window.FindName("CpuLoad")).Text == "56 %" &&
            ((TextBlock)window.FindName("LiveState")).Text == "LIVE" &&
            ((TextBlock)window.FindName("DownloadChartCurrent")).Text == "1.3 MB/s",
            "CPU and network continue updating while GPU is unavailable");
        sample.Gpu = new GpuData { Temperature = 42, Load = 12 };
        Call(deck, "Update", sample);
        Check(((TextBlock)window.FindName("GpuTemp")).Text == "42.0 °C" &&
            ((TextBlock)window.FindName("GpuLoad")).Text == "12 %",
            "New GPU frames restore readings without restarting the window");
    }

    static void CheckOcStatus(Window window, string expected)
    {
        var current = new[] { "CpuOff", "CpuOC01", "CpuOC02", "CpuFirmware", "CpuUnknown" }
            .Where(id => (string)((FrameworkElement)window.FindName(id)).Tag == "Current");
        Check(current.SequenceEqual(new[] { expected }), "Only " + expected + " is the current OC state");
    }

    static void TestFirmwareState(DeckWindow deck, Window window)
    {
        var stateLabel = (TextBlock)window.FindName("ModeCurrent");
        var request = typeof(DeckWindow).GetField("pendingRequest", Private);
        var sample = FirmwareFixture();
        Call(deck, "Update", sample);
        CheckOcStatus(window, "CpuFirmware");
        foreach (string name in new[] { "CpuFirmware", "CpuUnknown" })
        {
            var label = (Label)window.FindName(name);
            Check(!label.Focusable && !label.IsTabStop && label.Target == null &&
                System.Windows.Automation.AutomationProperties.GetItemStatus(label) ==
                (name == "CpuFirmware" ? "Current" : "Inactive"), name + " is a read-only status");
        }
        Check(stateLabel.Text == "Firmware / Startup state", "Confirmed startup state has its own neutral label");
        Check(new[] { "ModeQuiet", "ModeBalanced", "ModePerformance", "CpuOff", "CpuOC01", "CpuOC02" }
            .All(name => ((Button)window.FindName(name)).Tag == null), "Firmware must not highlight an OEM CPU or linked preset");
        Check((string)((Button)window.FindName("CoolingBalanced")).Tag == "Current", "Actual cooling remains highlighted");
        Check(!((Button)window.FindName("CpuOC01")).IsEnabled && !((Button)window.FindName("CpuOC02")).IsEnabled &&
            ((Button)window.FindName("CoolingPerformance")).IsEnabled, "Firmware permits only the cooling change without OC");
        Check(request.GetValue(deck) == null && typeof(DeckWindow).GetField("samplingTask", Private).GetValue(deck) == null,
            "Recognizing startup state queues no hardware operation");
        ((Button)window.FindName("ModeBalanced")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(((PresetRequest)request.GetValue(deck)).Kind == "preset", "Manual Balanced still queues a complete preset request");
        Call(deck, "CompletePreset", new PresetResult { Success = false, Message = "Not verified: CPU target unchanged", Actual = sample.Preset });
        Check(stateLabel.Text == "Firmware / Startup state" && ((TextBlock)window.FindName("ModeNotice")).Text.StartsWith("Not verified:"),
            "A firmware label cannot hide a failed explicit preset request");
        sample = FirmwareFixture();
        sample.Preset.PowerVerified = false;
        Call(deck, "Update", sample);
        Check(stateLabel.Text == "Unverified", "A power mismatch takes precedence over the firmware marker");
        CheckOcStatus(window, "CpuUnknown");
        sample = FirmwareFixture();
        Call(deck, "Update", sample);
        typeof(DeckWindow).GetField("lastUpdate", Private).SetValue(deck, DateTime.UtcNow.AddSeconds(-30));
        Call(deck, "UpdateStatus");
        Check(stateLabel.Text == "Unverified", "Stale firmware readback cannot retain the startup label");
        CheckOcStatus(window, "CpuUnknown");
        sample = Fixture();
        Call(deck, "CompletePreset", new PresetResult { Success = true, Message = "Verified Off", Actual = sample.Preset });
        Call(deck, "Update", sample);
        Check(stateLabel.Text == "Linked" && (string)((Button)window.FindName("CpuOff")).Tag == "Current",
            "Verified manual preset completion replaces firmware classification");
        CheckOcStatus(window, "CpuOff");
        sample = Fixture();
        sample.Preset.Cpu = null;
        Call(deck, "Update", sample);
        Check(stateLabel.Text != "Firmware / Startup state", "Other unknown/custom settings must not be labeled firmware startup");
        CheckOcStatus(window, "CpuUnknown");
    }

    static void Layout(FrameworkElement surface, double width, double height)
    {
        for (int pass = 0; pass < 3; pass++)
        {
            surface.Measure(new Size(width, height));
            surface.Arrange(new Rect(0, 0, width, height));
            surface.UpdateLayout();
        }
    }

    static void TestModeButtons(DeckWindow deck, Window window)
    {
        var quiet = (Button)window.FindName("ModeQuiet");
        var balanced = (Button)window.FindName("ModeBalanced");
        var performance = (Button)window.FindName("ModePerformance");
        var cpuTwo = (Button)window.FindName("CpuOC02");
        var cpuOn = (Button)window.FindName("CpuOC01");
        var cpuOff = (Button)window.FindName("CpuOff");
        var fanP = (Button)window.FindName("CoolingPerformance");
        var buttons = new[]
        {
            quiet,
            balanced,
            performance
        };
        var request = typeof(DeckWindow).GetField("pendingRequest", Private);
        var sample = Fixture();
        Call(deck, "Update", sample);
        Check((string)balanced.Tag == "Current" && quiet.Tag == null && performance.Tag == null, "Only a verified linked combination highlights a main preset");
        Check(buttons.All(b => b.IsEnabled) && !cpuOn.IsEnabled && !cpuTwo.IsEnabled, "Balanced permits switching but forbids OC");
        cpuTwo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(request.GetValue(deck) == null, "Programmatic OC02 clicks are rejected below P");
        cpuOn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(request.GetValue(deck) == null, "Backend-facing UI guard rejects a programmatic OC click under Balanced cooling");
        balanced.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(request.GetValue(deck) == null, "Already verified targets do not write redundantly");
        performance.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(((PresetRequest)request.GetValue(deck)).Value == 161, "Performance queues the complete linked preset");
        Check(buttons.All(b => !b.IsEnabled) && !cpuOff.IsEnabled && !fanP.IsEnabled, "All controls lock during a request");
        quiet.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(((PresetRequest)request.GetValue(deck)).Value == 161, "Rapid clicks cannot replace a pending target");
        Call(deck, "CompletePreset", new PresetResult { Success = false, Message = "Mismatch", Actual = Fixture().Preset });
        Check((string)balanced.Tag == "Current" && performance.Tag == null, "A failed request never claims the requested preset is active");
        fanP.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(((PresetRequest)request.GetValue(deck)).Kind == "cooling", "Cooling controls use the shared request path");
        var independent = new PresetState
        {
            Cooling = 161,
            Cpu = 0,
            CpuReadable = true,
            PowerVerified = true,
            CanChange = true,
            CapturedAt = DateTime.UtcNow.ToString("o")
        };
        Call(deck, "CompletePreset", new PresetResult { Success = true, Message = "Verified independent cooling", Actual = independent });
        Check(buttons.All(b => b.Tag == null) && (string)fanP.Tag == "Current" && (string)cpuOff.Tag == "Current", "Independent combination only highlights its component states");
        Check(cpuOn.IsEnabled && cpuTwo.IsEnabled, "OC becomes available with verified Performance cooling");
        cpuOn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(((PresetRequest)request.GetValue(deck)).Kind == "cpu", "CPU control shares serialization and completion handling");
        Call(deck, "CompletePreset", new PresetResult { Success = true, Message = "Verified", Actual = new PresetState { Cooling = 161, Cpu = 1, CpuReadable = true, PowerVerified = true, CanChange = true, CapturedAt = DateTime.UtcNow.ToString("o") } });
        Check((string)performance.Tag == "Current" && (string)cpuOn.Tag == "Current", "A verified OC01/Performance combination is linked");
        CheckOcStatus(window, "CpuOC01");
        cpuTwo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(((PresetRequest)request.GetValue(deck)).Kind == "cpu" && ((PresetRequest)request.GetValue(deck)).Value == 2, "OC02 queues an independent CPU request");
        Check(!cpuTwo.IsEnabled && (string)cpuTwo.Tag == "Pending", "OC02 locks and shows pending until readback completes");
        Call(deck, "CompletePreset", new PresetResult { Success = true, Message = "Verified OC02", Actual = new PresetState { Cooling = 161, Cpu = 2, CpuReadable = true, PowerVerified = true, CanChange = true, CapturedAt = DateTime.UtcNow.ToString("o") } });
        Check((string)cpuTwo.Tag == "Current" && cpuOn.Tag == null && performance.Tag == null, "OC02 highlights independently, never as linked Performance");
        CheckOcStatus(window, "CpuOC02");
        performance.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(((PresetRequest)request.GetValue(deck)).Kind == "preset" && ((PresetRequest)request.GetValue(deck)).Value == 161, "Main Performance remains a linked preset request after OC02");
        Call(deck, "CompletePreset", new PresetResult { Success = true, Message = "Verified", Actual = new PresetState { Cooling = 161, Cpu = 1, CpuReadable = true, PowerVerified = true, CanChange = true, CapturedAt = DateTime.UtcNow.ToString("o") } });
        sample = Fixture();
        sample.Preset.PowerVerified = false;
        Call(deck, "Update", sample);
        Check(buttons.All(b => b.Tag == null) && ((TextBlock)window.FindName("ModeCurrent")).Text == "Unverified", "Wrong cooling power limits must clear linked-preset claims");
        sample = Fixture();
        sample.Preset.Cooling = 163;
        sample.ThermalMode.CurrentId = 163;
        Call(deck, "Update", sample);
        Check((string)quiet.Tag == "Current" && !cpuOn.IsEnabled && !cpuTwo.IsEnabled, "Quiet also rejects OC");
        sample = Fixture();
        sample.Preset.CpuReadable = false;
        sample.Preset.CanChange = false;
        Call(deck, "Update", sample);
        Check(buttons.All(b => !b.IsEnabled && b.Tag == null) && fanP.IsEnabled, "Unreadable CPU permits only Cooling P");
        sample = Fixture();
        Call(deck, "Update", sample);
        typeof(DeckWindow).GetField("lastUpdate", Private).SetValue(deck, DateTime.UtcNow.AddSeconds(-30));
        Call(deck, "UpdateStatus");
        Check(buttons.All(b => !b.IsEnabled && b.Tag == null), "Stale snapshots disable controls");
        performance.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(request.GetValue(deck) == null, "Stale programmatic clicks are rejected");
        Check(typeof(DeckWindow).GetField("samplingTask", Private).GetValue(deck) == null, "Fixture interaction never starts hardware collection");
    }

    static void TestCoolingOnly(DeckWindow deck, Window window)
    {
        var p = (Button)window.FindName("CoolingPerformance");
        var notice = (TextBlock)window.FindName("ModeNotice");
        var pending = typeof(DeckWindow).GetField("pendingRequest", Private);
        var other = new[] { "ModeQuiet", "ModeBalanced", "ModePerformance", "CoolingQuiet", "CoolingBalanced",
            "CpuOff", "CpuOC01", "CpuOC02" }.Select(name => (Button)window.FindName(name)).ToArray();
        var sample = FirmwareFixture();
        Call(deck, "Update", sample);
        p.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var request = (PresetRequest)pending.GetValue(deck);
        Check(request != null && request.Kind == "cooling" && request.Value == 161 &&
            (string)p.Tag == "Pending" && !p.IsEnabled && other.All(b => !b.IsEnabled),
            "Cooling P from startup queues just cooling and locks other controls");
        CheckOcStatus(window, "CpuFirmware");
        var result = Fixture().Preset;
        result.Cooling = 161;
        result.Cpu = null;
        result.CpuReadable = result.PowerVerified = result.CanChange = false;
        result.Detail = "XTU offline";
        Call(deck, "CompletePreset", new PresetResult { Success = true, Actual = result, Message = "Performance cooling verified" });
        Check((string)p.Tag == "Current" && other.All(b => b.Tag == null && !b.IsEnabled) &&
            notice.Text.Contains("Performance cooling verified") && notice.Text.Contains("OC unknown") &&
            notice.Text.Contains("Power limits unverified"), "Confirm only P when XTU is unavailable");
        CheckOcStatus(window, "CpuUnknown");
        p.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(pending.GetValue(deck) == null, "Repeat P does not queue a redundant write");

        sample = Fixture();
        sample.ThermalMode.CurrentId = sample.Preset.Cooling = 161;
        sample.Preset.Cpu = null;
        Call(deck, "Update", sample);
        Check((string)p.Tag == "Current" && other.All(b => b.Tag == null) &&
            ((TextBlock)window.FindName("ModeCurrent")).Text == "OC unknown" &&
            !notice.Text.Contains("Power limits unverified"), "Verified power alone must never imply an OEM OC level");
        sample.Preset.Cpu = 1;
        sample.Preset.PowerVerified = false;
        Call(deck, "Update", sample);
        Check(notice.Text.Contains("Power limits unverified") && ((Button)window.FindName("ModePerformance")).Tag == null,
            "A power mismatch is visible even when OC01 is known and P is active");

        sample = Fixture();
        sample.Preset.Cpu = null;
        sample.Preset.CpuReadable = sample.Preset.PowerVerified = sample.Preset.CanChange = false;
        Call(deck, "Update", sample);
        sample.Preset.CapturedAt = DateTime.UtcNow.AddSeconds(-30).ToString("o");
        Call(deck, "RefreshStatus", true);
        Check(p.IsEnabled && other.All(b => !b.IsEnabled), "Live thermal data keeps P available when CPU cache expires");
        foreach (var button in other)
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(pending.GetValue(deck) == null, "No other request can use the cooling-only exception");
        p.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(pending.GetValue(deck) != null, "The click guard uses the live thermal sample independently of XTU");
        Call(deck, "CompletePreset", new PresetResult { Actual = sample.Preset, Message = "Not verified: thermal override" });
        Check(notice.Text.Contains("thermal override") && p.Tag == null, "Report failed cooling even when XTU is unavailable");
        typeof(DeckWindow).GetField("lastUpdate", Private).SetValue(deck, DateTime.UtcNow.AddSeconds(-30));
        Call(deck, "RefreshStatus", true);
        p.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!p.IsEnabled && pending.GetValue(deck) == null, "Clock tick disables P as soon as thermal data expires");
        sample = Fixture();
        sample.Preset.CanChange = false;
        sample.Preset.Detail = "AWCC 7.0.0.0 needs a frontend compatibility check";
        Call(deck, "Update", sample);
        Check(p.IsEnabled && other.All(b => !b.IsEnabled) && notice.Text.Contains("AWCC 7.0.0.0") &&
            notice.Text.Contains("Cooling P available"), "An unsupported frontend leaves only P available and explains why");
        foreach (var block in new Action<Snapshot>[]
        {
            s => s.ThermalMode.CurrentId = null,
            s => s.ThermalMode.CanChange = false,
            s => s.ThermalMode.Presets.RemoveAll(mode => mode.Id == 161),
            s => s.Preset.CanSelectPerformanceCooling = false
        })
        {
            sample = Fixture();
            block(sample);
            Call(deck, "Update", sample);
            p.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(!p.IsEnabled && pending.GetValue(deck) == null, "Thermal and compatibility guards apply to button and click");
        }
    }

    static void TestHistory(DeckWindow deck, Window window)
    {
        var gpu = (Canvas)window.FindName("GpuChart");
        var download = (Canvas)window.FindName("DownloadChart");
        var elements = gpu.Children.Cast<UIElement>().ToArray();
        var units = (TextBlock)download.Children[0];
        var trace = elements.OfType<System.Windows.Shapes.Path>().Single();
        var marker = elements.OfType<System.Windows.Shapes.Ellipse>().Single();
        var before = trace.Data;
        var now = DateTime.UtcNow;
        var sample = Fixture();
        sample.CapturedAt = now.AddSeconds(130).ToString("o");
        sample.Network.DownloadBytesPerSecond = 2e9;
        Call(deck, "Update", sample);
        Check(elements.SequenceEqual(gpu.Children.Cast<UIElement>()) && trace.Data != before,
            "A normal refresh updates the trace without recreating chart controls");
        Check(!ReferenceEquals(download.Children[0], units) && ((TextBlock)download.Children[0]).Text == "GB/s",
            "Rescale only the axes whose range changed");
        for (int i = 1; i <= 4; i++)
        {
            sample.CapturedAt = now.AddSeconds(130 + i).ToString("o");
            sample.Gpu.Temperature = i == 2 ? (double?)null : 45;
            Call(deck, "Update", sample);
            if (i == 2)
                Check(marker.Visibility == Visibility.Collapsed, "Missing GPU data hides the marker");
        }
        Check(marker.Visibility == Visibility.Visible && PathGeometry.CreateFromGeometry(trace.Data).Figures.Count == 2,
            "Recovered GPU samples start a new segment after a gap");
        Call(deck, "Update", Fixture());
        Check(((TextBlock)download.Children[0]).Text == "MB/s",
            "A backward clock correction discards peaks on the previous timeline");
    }

    static void TestSampleTime(DeckWindow deck, Window window)
    {
        var state = (TextBlock)window.FindName("LiveState");
        var balanced = (Button)window.FindName("ModeBalanced");
        var power = (TextBlock)window.FindName("CpuPower");
        foreach (string timestamp in new[] { "invalid", DateTime.UtcNow.AddMinutes(2).ToString("o") })
        {
            var sample = Fixture();
            sample.CapturedAt = timestamp;
            Call(deck, "Update", sample);
            Check(state.Text == "STALE DATA" && !balanced.IsEnabled && power.Text == "83.6 / — W",
                "Invalid or future samples cannot claim live data or enable presets");
        }
        var future = Fixture();
        future.Preset.CapturedAt = DateTime.UtcNow.AddMinutes(2).ToString("o");
        Call(deck, "Update", future);
        Check(state.Text == "LIVE" && !balanced.IsEnabled, "Future CPU timestamps cannot authorize a change");
        var current = Fixture();
        Call(deck, "Update", current);
        Check(balanced.IsEnabled && power.Text == "83.6 / 180 W", "Fresh readback supersedes a future timestamp");
        current.Preset.CapturedAt = DateTime.UtcNow.AddSeconds(-30).ToString("o");
        Call(deck, "RefreshStatus", true);
        Check(!balanced.IsEnabled && power.Text == "83.6 / — W", "Clock ticks still clear expired limits between samples");
    }

    static void TestXtuOutage(DeckWindow deck, Window window)
    {
        var sample = Fixture();
        Func<string, TextBlock> label = id => (TextBlock)window.FindName(id);
        var previous = new CpuPresetReading
        {
            Level = 1, Limits = LimitFixture(true), PowerLimitWatts = 253, Readable = true,
            CapturedAt = DateTime.UtcNow.AddSeconds(-3).ToString("o")
        };
        sample.PreviousCpuPreset = previous;
        sample.Preset = new PresetState
        {
            Cooling = 161, CanSelectPerformanceCooling = true,
            CapturedAt = DateTime.UtcNow.ToString("o"), Detail = "XTU timeout"
        };
        sample.ThermalMode.CurrentId = 161;
        sample.Cpu.VoltageVolts = null;
        sample.Cpu.PreviousVoltageVolts = 1.125;
        sample.Cpu.VoltageCapturedAt = previous.CapturedAt;
        Call(deck, "Update", sample);
        Check(label("LiveState").Text == "LIVE" && label("ModeCurrent").Text == "XTU stale" &&
            label("ModeNotice").Text.Contains("Last OC state: OC01"), "Only XTU goes stale during a read failure");
        Check(label("CpuPower").Text == "83.6 / 253 W" && label("CpuPowerTitle").Text.Contains("stale") &&
            label("CpuVoltage").Text == "1.125 V" && label("CpuVoltageTitle").Text.Contains("stale"),
            "Retained voltage and PL1 are clearly labeled, live package power remains available");
        Check((string)label("IccSecond").Tag == "Stale" && (string)label("OtherPSecond").Tag == "Stale" &&
            (string)label("EcoreFirst").Tag == "Stale", "Historical limits cannot light up as current");
        CheckOcStatus(window, "CpuUnknown");
        foreach (string id in new[] { "ModeQuiet", "ModeBalanced", "ModePerformance", "CoolingQuiet",
            "CoolingBalanced", "CpuOff", "CpuOC01", "CpuOC02" })
        {
            var button = (Button)window.FindName(id);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(!button.IsEnabled && typeof(DeckWindow).GetField("pendingRequest", Private).GetValue(deck) == null,
                id + " cannot use stale XTU data even on a programmatic click");
        }
        Check(((Button)window.FindName("CoolingPerformance")).IsEnabled, "Independent P is governed by live thermal state");
        previous.CapturedAt = sample.Cpu.VoltageCapturedAt = DateTime.UtcNow.AddSeconds(-16).ToString("o");
        Call(deck, "RefreshStatus", true);
        Check(label("CpuPower").Text == "83.6 / — W" && label("CpuVoltage").Text == "Unavailable" &&
            label("IccSecond").Tag == null && !label("ModeNotice").Text.Contains("Last OC state"),
            "Clock tick clears expired history even without a new sample");
        Call(deck, "Update", Fixture());
        CheckOcStatus(window, "CpuOff");
        Check(label("CpuPower").Text == "83.6 / 180 W" && label("CpuVoltage").Text == "1.173 V" &&
            !label("CpuPowerTitle").Text.Contains("stale") && !label("CpuVoltageTitle").Text.Contains("stale") &&
            ((Button)window.FindName("ModePerformance")).IsEnabled, "Fresh XTU readings restore controls and labels");
    }

    static void TestPowerLabels(DeckWindow deck, Window window)
    {
        var cpu = (TextBlock)window.FindName("CpuPower");
        var gpu = (TextBlock)window.FindName("Power");
        var sample = Fixture();
        Call(deck, "Update", sample);
        Check(cpu.Text == "83.6 / 180 W" && gpu.Text == "146 / 450 W", "Both power readings show current / limit with inline watts");
        Check(Convert.ToString(cpu.ToolTip).Contains("(PL1)") && Convert.ToString(cpu.ToolTip).Contains("(PL2): 253 W"), "Explain sustained versus short boost power limits");
        sample = Fixture();
        sample.Preset.Cooling = 163;
        sample.Preset.PowerLimitWatts = 170;
        Call(deck, "Update", sample);
        Check(cpu.Text == "83.6 / 170 W", "A new Quiet snapshot updates the actual CPU limit");
        var completed = new PresetState
        {
            Cooling = 161,
            Cpu = 1,
            CpuReadable = true,
            PowerLimitWatts = 253,
            ShortPowerLimitWatts = 253,
            PowerVerified = true,
            CanChange = true,
            CapturedAt = DateTime.UtcNow.ToString("o")
        };
        Call(deck, "CompletePreset", new PresetResult { Success = true, Actual = completed, Message = "Verified" });
        Check(cpu.Text == "83.6 / 253 W", "Completed switching updates the CPU limit before the next sample");
        sample = Fixture();
        sample.Preset.CapturedAt = DateTime.UtcNow.AddSeconds(-1).ToString("o");
        Call(deck, "Update", sample);
        Check(cpu.Text == "83.6 / 253 W", "An older snapshot cannot revert the newly verified power limit");
        sample = Fixture();
        sample.Preset.Cooling = 161;
        sample.Preset.PowerLimitWatts = 200;
        sample.Preset.PowerVerified = false;
        Call(deck, "Update", sample);
        Check(cpu.Text == "83.6 / 200 W", "Display the actual readback even when it differs from the audited mode policy");
        sample = Fixture();
        sample.Preset.CpuReadable = false;
        Call(deck, "Update", sample);
        Check(cpu.Text == "83.6 / — W", "Unreadable CPU limits must not fall back to a guessed mode limit");
        sample = Fixture();
        Call(deck, "Update", sample);
        sample.Preset.CapturedAt = DateTime.UtcNow.AddSeconds(-30).ToString("o");
        Call(deck, "UpdateStatus");
        Check(cpu.Text == "83.6 / — W", "Expired CPU readback clears the limit while other readings remain current");
        sample = Fixture();
        sample.Cpu.PowerWatts = null;
        sample.Gpu.PowerLimitWatts = null;
        Call(deck, "Update", sample);
        Check(cpu.Text == "— / 180 W" && gpu.Text == "146 / — W", "Missing current power and missing limits are represented independently");
    }

    static void CheckOcLayout(Window window, ScrollViewer surface, string name)
    {
        var ocTwo = (Button)window.FindName("CpuOC02");
        var previous = ocTwo.TransformToAncestor(surface).TransformBounds(new Rect(ocTwo.RenderSize));
        Check(ocTwo.ActualWidth >= 62, name + " OC02 must fit the control row");
        foreach (string id in new[] { "CpuFirmware", "CpuUnknown" })
        {
            var label = (Label)window.FindName(id);
            var bounds = label.TransformToAncestor(surface).TransformBounds(new Rect(label.RenderSize));
            var measured = new TextBlock { Text = (string)label.Content, FontFamily = label.FontFamily,
                FontSize = label.FontSize, FontWeight = label.FontWeight };
            measured.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Check(bounds.Left >= previous.Right && bounds.Right <= surface.ViewportWidth + 1 &&
                Math.Abs(bounds.Top - previous.Top) < 1 && bounds.Width >= measured.DesiredSize.Width + 18,
                name + " must fit the text and active marker for " + id + " after OC02");
            previous = bounds;
        }
    }

    static void Render(DeckWindow deck, Window window, string directory, double scale, bool fullscreen)
    {
        var surface = (ScrollViewer)window.Content;
        // Windowed/maximized checks leave room for the taskbar and native frame.
        int pixelHeight = fullscreen ? 1080 : 1000;
        Layout(surface, 1920 / scale, pixelHeight / scale);
        Call(deck, "DrawCharts");
        surface.UpdateLayout();
        string name = "1080p-" + (int)(scale * 100) + (fullscreen ? "-fullscreen" : "-windowed");
        Console.WriteLine(name + ": content=" + surface.ExtentHeight.ToString("0.0") + ", viewport=" + surface.ViewportHeight.ToString("0.0") + ", scroll=" + surface.ScrollableHeight.ToString("0.0"));
        if (scale == 1)
            Check(surface.ScrollableHeight < 1, name + " must fit all four charts without scrolling at 100% scaling");
        if (scale == 1.25 && fullscreen)
            Check(surface.ScrollableHeight < 1, name + " must fit the linked controls and four charts at 125% scaling");
        Check(surface.ScrollableWidth < 1, name + " must not require horizontal scrolling");
        foreach (var id in new[]
        {
            "CpuLoad",
            "CpuTemp",
            "GpuLoad",
            "GpuTemp",
            "CpuFrequency",
            "CpuPower",
            "CpuVoltage",
            "Ram",
            "Vram",
            "Power",
            "GpuFrequency",
            "GpuFan",
            "Footer",
            "ModeCurrent",
            "DownloadChartCurrent",
            "UploadChartCurrent"
        }

        )
        {
            var text = (TextBlock)window.FindName(id);
            var measured = new TextBlock
            {
                Text = text.Text,
                FontFamily = text.FontFamily,
                FontSize = text.FontSize,
                FontWeight = text.FontWeight
            };
            if (id == "CpuPower")
                measured.Text = "499.9 / 253 W"; // Include a wide valid package-power reading.
            measured.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Check(text.ActualWidth + 1 >= measured.DesiredSize.Width, name + " clips " + id);
        }

        var limits = (WrapPanel)window.FindName("CpuLimitsStrip");
        bool limitsFit = true;
        foreach (string id in new[] { "IccFirst", "IccSecond", "FavoredCoreLabel", "FavoredFirst", "FavoredSecond", "OtherPFirst", "OtherPSecond", "EcoreFirst", "EcoreSecond" })
        {
            var text = (TextBlock)window.FindName(id);
            var bounds = text.TransformToAncestor(limits).TransformBounds(new Rect(text.RenderSize));
            var measured = new TextBlock { Text = text.Text, FontFamily = text.FontFamily,
                FontSize = text.FontSize, FontWeight = text.FontWeight, Padding = text.Padding };
            measured.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            limitsFit &= bounds.Left >= -1 && bounds.Right <= limits.ActualWidth + 1 &&
                text.ActualWidth + 1 >= measured.DesiredSize.Width;
        }
        Check(limitsFit, name + " CPU limit references and core label must fit without clipping or overlapping the controls");
        CheckOcLayout(window, surface, name);
        var chart = (Canvas)window.FindName("GpuChart");
        Check(chart.ActualHeight >= 90, name + " chart is too short");
        Check(((Grid)window.FindName("HistoryPanel")).ActualHeight <= 220, name + " charts must remain compact in fullscreen");
        var temperatures = (Grid)window.FindName("HistoryPanel");
        var network = (Grid)window.FindName("NetworkHistoryPanel");
        Check(Math.Abs(network.ActualHeight - temperatures.ActualHeight) < 1 && Math.Abs(network.ActualWidth - temperatures.ActualWidth) < 1, name + " network and temperature rows must have matching dimensions");
        Check(((Canvas)window.FindName("DownloadChart")).ActualHeight >= 90, name + " network plot must remain readable");
        var bitmap = new RenderTargetBitmap(1920, pixelHeight, scale * 96, scale * 96, PixelFormats.Pbgra32);
        bitmap.Render(surface);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var output = File.Create(Path.Combine(directory, name + ".png")))
            encoder.Save(output);
        if (surface.ScrollableHeight >= 1)
        {
            surface.ScrollToEnd();
            Layout(surface, 1920 / scale, pixelHeight / scale);
            var end = network.TransformToAncestor(surface).Transform(new Point(0, network.ActualHeight));
            Check(end.Y <= surface.ActualHeight + 1 && end.Y > 0, name + " network cards must be reachable by vertical scrolling");
            var scrolled = new RenderTargetBitmap(1920, pixelHeight, scale * 96, scale * 96, PixelFormats.Pbgra32);
            scrolled.Render(surface);
            var scrolledEncoder = new PngBitmapEncoder();
            scrolledEncoder.Frames.Add(BitmapFrame.Create(scrolled));
            using (var output = File.Create(Path.Combine(directory, name + "-network.png")))
                scrolledEncoder.Save(output);
            surface.ScrollToHome();
            Layout(surface, 1920 / scale, pixelHeight / scale);
        }
    }

    [STAThread]
    public static int Main(string[] args)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.GetCultureInfo("en-US");
        string root = args[0], output = args[1];
        Directory.CreateDirectory(output);
        var settingsPath = Path.Combine(output, "unshown-window-state.json");
        var deck = new DeckWindow(root, null, false, settingsPath);
        var window = (Window)typeof(DeckWindow).GetField("window", Private).GetValue(deck);
        Check((int)typeof(DeckWindow).GetField("interval", Private).GetValue(deck) == 1000, "Default sampling must be one second");
        Check(((ComboBox)window.FindName("Interval")).SelectedIndex == 0, "Refresh selector must match sampling");
        var sample = FirmwareFixture();
        var history = (List<HistoryPoint>)typeof(DeckWindow).GetField("history", Private).GetValue(deck);
        var now = DateTime.UtcNow;
        for (int i = 119; i > 0; i--)
            history.Add(new HistoryPoint { Time = now.AddSeconds(-i), Cpu = 49 + Math.Sin(i / 9.0) * 8 + Math.Cos(i / 3.0) * 3, Gpu = 40 + Math.Sin(i / 13.0) * 4, Download = 800000 + 350000 * Math.Sin(i / 10.0) + (i > 48 && i < 75 ? 1200000 : 0), Upload = 35000 + 22000 * Math.Sin(i / 14.0) });
        Call(deck, "Update", sample);
        var fans = (UniformGrid)window.FindName("FanPanel");
        var firstFan = fans.Children[0];
        Call(deck, "Update", sample);
        Check(ReferenceEquals(firstFan, fans.Children[0]), "Regular refresh must reuse sensor controls");
        foreach (double scale in new[]
        {
            1.0,
            1.25,
            1.5
        }

        )
        {
            Render(deck, window, output, scale, true);
            Render(deck, window, output, scale, false);
        }

        Check(((TextBlock)window.FindName("DownloadChartCurrent")).Text == "1.3 MB/s", "Display current download in byte-per-second units");
        Check(((TextBlock)window.FindName("UploadChartCurrent")).Text == "42.0 KB/s", "Display upload independently of download");
        var viewport = (ScrollViewer)window.Content;
        var limits = (WrapPanel)window.FindName("CpuLimitsStrip");
        Layout(viewport, 1024, 620);
        CheckOcLayout(window, viewport, "Minimum window");
        Check(Grid.GetRow(limits) == 1 && viewport.ScrollableWidth < 1, "Narrow windows put CPU limits below the controls");
        // A smaller viewport keeps readable plots and exposes the lower row through scrolling.
        Layout((FrameworkElement)window.Content, 1536, 760);
        Check(Grid.GetRow(limits) == 0, "CPU limits return to the same row after widening the window");
        Check(((Grid)window.FindName("HistoryPanel")).ActualHeight == ((Grid)window.FindName("NetworkHistoryPanel")).ActualHeight, "Both history rows must shrink together");
        Check(((Canvas)window.FindName("GpuChart")).ActualHeight >= 90, "Adaptive charts must retain a readable plot");
        TestModeButtons(deck, window);
        TestCoolingOnly(deck, window);
        TestFirmwareState(deck, window);
        TestCpuLimitStrip(deck, window);
        TestGpuRecovery(deck, window);
        TestPowerLabels(deck, window);
        TestXtuOutage(deck, window);
        TestHistory(deck, window);
        TestSampleTime(deck, window);
        sample.CapturedAt = DateTime.UtcNow.ToString("o");
        Call(deck, "Update", sample);
        var selector = (ComboBox)window.FindName("Interval");
        selector.SelectedIndex = 2;
        Check((int)typeof(DeckWindow).GetField("interval", Private).GetValue(deck) == 5000, "Refresh selector must change the interval");
        selector.SelectedIndex = 0;
        typeof(DeckWindow).GetField("lastUpdate", Private).SetValue(deck, DateTime.UtcNow.AddSeconds(-30));
        Call(deck, "UpdateStatus");
        Check(((TextBlock)window.FindName("LiveState")).Text == "STALE DATA", "Stale readings must be flagged");
        sample.CapturedAt = DateTime.UtcNow.ToString("o");
        Call(deck, "Update", sample);
        Check(((TextBlock)window.FindName("LiveState")).Text == "LIVE", "Fresh readings must clear the stale indicator");
        sample.Sensors.Clear();
        sample.CpuTemperature = null;
        sample.CpuTemperatureSelection = "No AWCC temperature source available";
        sample.AwccStatus = "AWCC needs administrator access · Select Enable sensors";
        sample.ThermalMode = new ThermalModeState
        {
            CurrentName = "Disconnected",
            Presets = new List<ThermalPreset>()
        };
        Call(deck, "Update", sample);
        Layout((FrameworkElement)window.Content, 1280, 720);
        Check(fans.Children.Count == 2, "Missing AWCC must leave GPU and unavailable chassis tiles");
        Check(((UniformGrid)window.FindName("TemperaturePanel")).Visibility == Visibility.Collapsed, "Missing temperatures must not reserve an empty row");
        Check(new[] { "ModeQuiet", "ModeBalanced", "ModePerformance" }.All(name => !((Button)window.FindName(name)).IsEnabled), "Disconnected mode controls must remain disabled");
        Check(((ScrollViewer)window.Content).ScrollableWidth < 1, "Unavailable-sensor view must not overflow horizontally");
        sample.Network = new NetworkData
        {
            Status = "Disconnected",
            Detail = "No active physical network adapter",
            AdapterNames = new string[0]
        };
        Call(deck, "Update", sample);
        Check(((TextBlock)window.FindName("DownloadChartCurrent")).Text == "—" && ((TextBlock)window.FindName("UploadChartCurrent")).Text == "—", "Disconnected networking must not display stale or zero throughput");
        Check(((TextBlock)window.FindName("DownloadChartSummary")).Text.Contains("No active physical"), "Explain missing network connectivity");
        bool lateUpdate = false;
        Call(deck, "PostIfOpen", new Action(() => lateUpdate = true));
        ((System.Threading.CancellationTokenSource)typeof(DeckWindow).GetField("cancellation", Private).GetValue(deck)).Cancel();
        var frame = new System.Windows.Threading.DispatcherFrame();
        window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
        System.Windows.Threading.Dispatcher.PushFrame(frame);
        Check(!lateUpdate, "A queued result must not update a closing dashboard");
        Call(deck, "PostIfOpen", new Action(() => lateUpdate = true));
        Check(!lateUpdate, "New updates must be rejected after cancellation");
        window.Close();
        Check(!File.Exists(settingsPath), "Offscreen rendering must not save or replace user window preferences");
        Console.WriteLine(checks + " display, scaling and refresh checks passed. Images use sample data.");
        return 0;
    }
}
