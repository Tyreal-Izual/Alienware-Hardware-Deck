using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace HardwareDeck
{
    public sealed partial class DeckWindow
    {
        void MergePreset(Snapshot incoming)
        {
            var previous = latest == null ? null : latest.Preset;
            var next = incoming.Preset;
            if (previous == null || next == null)
                return;

            // Preserve a newer worker result, but do not pin a future timestamp
            // after the system clock moves backwards.
            DateTime prior = CaptureTime(previous.CapturedAt);
            DateTime current = CaptureTime(next.CapturedAt);
            if (previous.CpuReadable && current != DateTime.MinValue && current < prior && prior <= DateTime.UtcNow)
            {
                incoming.Preset = previous;
                return;
            }
            if (!modeBusy && (previous.Cpu != next.Cpu || previous.Cooling != next.Cooling ||
                previous.FirmwareStartup != next.FirmwareStartup || previous.CpuReadable != next.CpuReadable ||
                previous.PowerVerified != next.PowerVerified || previous.CanChange != next.CanChange))
                presetNotice = null;
        }

        bool PresetFresh(DateTime now)
        {
            if (latest.Preset == null || latest.PreviousCpuPreset != null)
                return false;
            double age = (now - CaptureTime(latest.Preset.CapturedAt)).TotalSeconds;
            return age >= 0 && age <= Math.Max(8, 3 * interval / 1000.0);
        }

        void RequestPreset(PresetRequest request)
        {
            var now = DateTime.UtcNow;
            if (modeBusy || !HasFreshSample(now))
                return;
            bool coolingOnly = PresetPolicy.IsPerformanceCooling(request);
            bool fresh = PresetFresh(now);
            if (!fresh && !coolingOnly)
                return;
            var mode = latest.ThermalMode;
            if (mode == null || !mode.CanChange || !mode.CurrentId.HasValue || mode.Presets == null)
                return;
            var state = latest.Preset;
            PresetTarget target;
            try
            {
                target = PresetPolicy.Resolve(request, state);
            }
            catch
            {
                return;
            }

            if (!mode.Presets.Any(p => p.Id == target.Cooling))
                return;
            if (target.Matches(state))
                return;
            modeBusy = true;
            pendingRequest = request;
            presetNotice = null;
            Text("ModeNotice", coolingOnly ? "Verifying Performance cooling..." : "Applying in background · Verifying CPU and cooling...");
            UpdateModeButtons(true, fresh);
            // Offscreen fixture/preview windows never launch a hardware worker.
            if (!window.IsVisible || !string.IsNullOrEmpty(preview))
                return;
            var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            Task.Run(() =>
            {
                PresetResult result;
                try
                {
                    result = PresetWorker.Execute(request, handle);
                }
                catch (Exception e)
                {
                    result = new PresetResult
                    {
                        Message = "Preset switch failed: " + e.Message
                    };
                }

                PostIfOpen(() => CompletePreset(result));
            });
        }

        void UpdateModeButtons(bool live, bool fresh)
        {
            var mode = latest == null ? null : latest.ThermalMode;
            var state = latest == null ? null : latest.Preset;
            bool thermalReady = live && state != null && mode != null && mode.CanChange && mode.CurrentId.HasValue && !modeBusy;
            bool enabled = thermalReady && fresh && state.CanChange && state.CpuReadable;
            bool allowP = thermalReady && state.CanSelectPerformanceCooling && state.Cooling.HasValue;
            int? cpu = fresh && state.CpuReadable ? state.Cpu : null;
            bool conflict = cpu > 0 && state.Cooling != PresetPolicy.Performance;
            bool firmware = fresh && state.CpuReadable && !state.Cpu.HasValue && state.PowerVerified &&
                state.Cooling == PresetPolicy.Balanced && state.FirmwareStartup;
            bool unknown = !firmware && cpu != 0 && cpu != 1 && cpu != 2;
            Text("ModeCurrent", previousCpu != null ? "XTU stale" :
                !fresh || !state.CpuReadable || !state.PowerVerified ? "Unverified" : conflict ? "Conflict" :
                firmware ? "Firmware / Startup state" : unknown ? "OC unknown" :
                state.LinkedPreset.HasValue ? "Linked" : "Independent");
            Find<TextBlock>("ModeCurrent").Foreground = Brush(previousCpu != null ? "#E4B77A" : "#E8F0F6");
            Find<TextBlock>("ModeCurrent").ToolTip = state == null ? "Waiting for CPU and cooling readback" : state.Detail;
            foreach (int id in PresetPolicy.CoolingModes)
            {
                string name = PresetPolicy.Name(id);
                bool supported = mode != null && mode.Presets != null && mode.Presets.Any(p => p.Id == id);
                SetPresetButton("Mode" + name, name, enabled && supported, fresh && state.LinkedPreset == id, "preset", id, "Apply the full AWCC " + name + " preset");
                bool performance = id == PresetPolicy.Performance;
                SetPresetButton("Cooling" + name, name.Substring(0, 1), supported && (performance ? allowP : enabled),
                    live && mode != null && mode.CurrentId.HasValue && state != null && state.Cooling == id, "cooling", id,
                    performance ? "Performance cooling only · No OC preset applied · PL1 may rise to 253 W" :
                    name + " cooling · CPU OC switches Off first");
            }

            SetPresetButton("CpuOff", "Off", enabled && state.Cooling.HasValue && PresetPolicy.IsCooling(state.Cooling.Value), cpu == 0, "cpu", 0, "OC Off · Retain cooling and its BIOS power policy");
            SetPresetButton("CpuOC01", "OC01", enabled && state.Cooling == PresetPolicy.Performance, cpu == 1, "cpu", 1, "CPU OC01 requires Performance cooling");
            SetPresetButton("CpuOC02", "OC02", enabled && state.Cooling == PresetPolicy.Performance, cpu == 2, "cpu", 2, "CPU OC02 · Manual only · Requires Performance cooling");
            SetOcStatus("CpuFirmware", firmware);
            SetOcStatus("CpuUnknown", unknown);
            Find<Label>("CpuUnknown").ToolTip = !unknown ? "Read only · Shown when the OC state cannot be identified." :
                !fresh ? "Read only · Waiting for fresh CPU readback." :
                !state.CpuReadable ? "Read only · CPU settings cannot be read." :
                "Read only · CPU settings do not match a recognized OC or startup state.";
            if (modeBusy)
                return;
            string notice;
            if (!live || state == null)
                notice = "Waiting for fresh CPU and cooling readback";
            else if (presetFailed && presetNotice != null)
                notice = presetNotice;
            else if (previousCpu != null)
            {
                string last = previousCpu.Level == 0 ? "Off" : previousCpu.Level == 1 ? "OC01" :
                    previousCpu.Level == 2 ? "OC02" : previousCpu.FirmwareStartup && state.Cooling == PresetPolicy.Balanced ?
                    "Firmware / Startup" : "unknown";
                notice = "XTU stale · Last OC state: " + last + " · Showing previous limits";
            }
            else if (fresh && state.CpuReadable && !state.CanChange && allowP)
                notice = state.Detail + " · Cooling P available";
            else if (state.Cooling == PresetPolicy.Performance && state.CanSelectPerformanceCooling &&
                (!fresh || !state.CpuReadable || !state.Cpu.HasValue || !state.PowerVerified))
            {
                notice = fresh && presetNotice != null ? presetNotice : "Performance cooling";
                if (!fresh || !state.CpuReadable || !state.Cpu.HasValue)
                    notice += " · OC unknown";
                if (!fresh || !state.CpuReadable || !state.PowerVerified)
                    notice += " · Power limits unverified";
            }
            else if (!fresh)
                notice = allowP ? "CPU readback unavailable · Cooling P available" : "Waiting for fresh CPU and cooling readback";
            else if (!state.CanChange || !state.CpuReadable)
                notice = presetNotice ?? (allowP ? "CPU readback unavailable · Cooling P available" : state.Detail);
            else if (conflict)
                notice = presetNotice ?? "CPU OC requires Performance cooling · Select a main preset";
            else
                notice = presetNotice ?? (firmware || !state.Cpu.HasValue || !state.PowerVerified ? state.Detail : "OC and cooling verified");
            Text("ModeNotice", notice);
        }

        void SetOcStatus(string name, bool current)
        {
            var label = Find<Label>(name);
            label.Tag = current ? "Current" : null;
            System.Windows.Automation.AutomationProperties.SetItemStatus(label, current ? "Current" : "Inactive");
        }

        void SetPresetButton(string control, string label, bool enabled, bool current, string kind, int value, string hint)
        {
            var button = Find<Button>(control);
            bool pending = modeBusy && pendingRequest != null && pendingRequest.Kind == kind && pendingRequest.Value == value;
            button.Tag = current ? "Current" : pending ? "Pending" : null;
            button.Content = label + (pending ? "…" : "");
            button.IsEnabled = enabled;
            button.ToolTip = modeBusy ? (PresetPolicy.IsPerformanceCooling(pendingRequest) ?
                "Waiting for Performance cooling verification" : "Waiting for CPU and cooling verification") : hint;
            System.Windows.Automation.AutomationProperties.SetName(button, hint);
            System.Windows.Automation.AutomationProperties.SetItemStatus(button, current ? "Current" : pending ? "Switching" : enabled ? "Available" : "Unavailable");
        }

        void CompletePreset(PresetResult result)
        {
            CpuPresetReader.InvalidateAll();
            modeBusy = false;
            pendingRequest = null;
            presetNotice = result.Message;
            presetFailed = !result.Success;
            if (latest != null)
            {
                latest.PreviousCpuPreset = null;
                if (latest.Cpu != null)
                {
                    latest.Cpu.VoltageVolts = null;
                    latest.Cpu.PreviousVoltageVolts = null;
                }
                latest.Preset = result.Actual ?? new PresetState
                {
                    CapturedAt = DateTime.UtcNow.ToString("o"),
                    Detail = result.Message
                };
            }

            Text("ModeNotice", result.Message);
            UpdateStatus();
        }
    }
}
