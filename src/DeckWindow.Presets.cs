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
            if (current != DateTime.MinValue && current < prior && prior <= DateTime.UtcNow)
            {
                incoming.Preset = previous;
                return;
            }
            if (!modeBusy && (previous.Cpu != next.Cpu || previous.Cooling != next.Cooling ||
                previous.FirmwareStartup != next.FirmwareStartup))
                presetNotice = null;
        }

        bool PresetFresh(DateTime now)
        {
            if (latest.Preset == null)
                return false;
            double age = (now - CaptureTime(latest.Preset.CapturedAt)).TotalSeconds;
            return age >= 0 && age <= Math.Max(8, 3 * interval / 1000.0);
        }

        void RequestPreset(PresetRequest request)
        {
            var now = DateTime.UtcNow;
            if (modeBusy || !HasFreshSample(now) || !PresetFresh(now))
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

            if (latest.ThermalMode == null || latest.ThermalMode.Presets == null || !latest.ThermalMode.Presets.Any(p => p.Id == target.Cooling))
                return;
            if (target.Matches(state))
                return;
            modeBusy = true;
            pendingRequest = request;
            presetNotice = null;
            Text("ModeNotice", "Applying in background · Verifying CPU and cooling...");
            UpdateModeButtons(true);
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

        void UpdateModeButtons(bool fresh)
        {
            var mode = latest == null ? null : latest.ThermalMode;
            var state = latest == null ? null : latest.Preset;
            bool enabled = fresh && state.CanChange && mode != null && mode.CanChange && !modeBusy;
            bool conflict = fresh && state.Cpu > 0 && state.Cooling != PresetPolicy.Performance;
            bool firmware = fresh && state.CpuReadable && !state.Cpu.HasValue && state.PowerVerified &&
                state.Cooling == PresetPolicy.Balanced && state.FirmwareStartup;
            Text("ModeCurrent", !fresh || !state.CpuReadable || !state.PowerVerified ? "Unverified" : conflict ? "Conflict" :
                firmware ? "Firmware / Startup state" : state.LinkedPreset.HasValue ? "Linked" : "Independent");
            Find<TextBlock>("ModeCurrent").ToolTip = state == null ? "Waiting for CPU and cooling readback" : state.Detail;
            foreach (int id in PresetPolicy.CoolingModes)
            {
                string name = PresetPolicy.Name(id);
                bool supported = mode != null && mode.Presets != null && mode.Presets.Any(p => p.Id == id);
                SetPresetButton("Mode" + name, name, enabled && supported, fresh && state.LinkedPreset == id, "preset", id, "Apply the full AWCC " + name + " preset");
                SetPresetButton("Cooling" + name, name.Substring(0, 1), enabled && supported && (id != PresetPolicy.Performance || state.Cpu.HasValue), fresh && state.Cooling == id, "cooling", id, name + " cooling" + (id == PresetPolicy.Performance ? " · Preserve CPU Off / OC01 / OC02" : " · CPU OC switches Off first"));
            }

            SetPresetButton("CpuOff", "Off", enabled && state.Cooling.HasValue && PresetPolicy.IsCooling(state.Cooling.Value), fresh && state.CpuReadable && state.Cpu == 0, "cpu", 0, "OC Off · Retain cooling and its BIOS power policy");
            SetPresetButton("CpuOC01", "OC01", enabled && state.Cooling == PresetPolicy.Performance, fresh && state.CpuReadable && state.Cpu == 1, "cpu", 1, "CPU OC01 requires Performance cooling");
            SetPresetButton("CpuOC02", "OC02", enabled && state.Cooling == PresetPolicy.Performance, fresh && state.CpuReadable && state.Cpu == 2, "cpu", 2, "CPU OC02 · Manual only · Requires Performance cooling");
            if (!modeBusy)
                Text("ModeNotice", state != null && !state.CanChange ? state.Detail : !fresh ? "Waiting for fresh CPU and cooling readback" : conflict ? "CPU OC requires Performance cooling · Select a main preset" :
                    firmware ? presetNotice ?? state.Detail : !state.Cpu.HasValue || !state.PowerVerified ? state.Detail : presetNotice ?? "OC and cooling verified");
        }

        void SetPresetButton(string control, string label, bool enabled, bool current, string kind, int value, string hint)
        {
            var button = Find<Button>(control);
            bool pending = modeBusy && pendingRequest != null && pendingRequest.Kind == kind && pendingRequest.Value == value;
            button.Tag = current ? "Current" : pending ? "Pending" : null;
            button.Content = label + (pending ? "…" : "");
            button.IsEnabled = enabled;
            button.ToolTip = modeBusy ? "Waiting for CPU and cooling verification" : hint;
            System.Windows.Automation.AutomationProperties.SetName(button, hint);
            System.Windows.Automation.AutomationProperties.SetItemStatus(button, current ? "Current" : pending ? "Switching" : enabled ? "Available" : "Unavailable");
        }

        void CompletePreset(PresetResult result)
        {
            CpuPresetReader.InvalidateAll();
            modeBusy = false;
            pendingRequest = null;
            presetNotice = result.Message;
            if (latest != null)
            {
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
