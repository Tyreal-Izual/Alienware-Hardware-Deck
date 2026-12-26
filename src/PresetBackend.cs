using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace HardwareDeck
{
    internal sealed class LocalPresetBackend : IPresetBackend, IDisposable
    {
        readonly CpuPresetReader cpu = new CpuPresetReader();
        readonly AwccReader thermal = new AwccReader(new Dictionary<string, string>());
        readonly AwccPresetBridge bridge;
        internal LocalPresetBackend(IntPtr caller, int callerProcess)
        {
            bridge = new AwccPresetBridge(caller, callerProcess);
            thermal.Read();
        }

        public PresetState Read()
        {
            return PresetStateFactory.Create(cpu.Read(true), thermal.ReadMode());
        }

        public PresetState ReadCooling()
        {
            // The P command and its four WMI confirmations never wait for XTU.
            var mode = thermal.ReadMode();
            return new PresetState
            {
                Cooling = mode.CurrentId,
                CanSelectPerformanceCooling = PresetStateFactory.SupportsPerformance(mode)
            };
        }

        public void ApplyAwcc(int preset, Action beforeInvoke)
        {
            var mode = thermal.ReadMode();
            if (!mode.CanChange || !mode.Presets.Any(p => p.Id == preset))
                throw new InvalidOperationException("Requested cooling profile is unavailable");
            bridge.Apply(preset, delegate
            {
                if (!Read().CanChange)
                    throw new InvalidOperationException("CPU or cooling readback expired while opening AWCC");
                beforeInvoke();
            });
        }

        public void ApplyCooling(int preset)
        {
            AwccPresetBridge.ThrowIfStopping();
            var result = thermal.ApplyMode(preset);
            if (!result.Success)
                throw new InvalidOperationException(result.Message);
        }

        public void ApplyOc02(Action beforeCustom)
        {
            Action requirePerformance = delegate
            {
                AwccPresetBridge.ThrowIfStopping();
                var state = Read();
                if (!state.CanChange || !state.CanSelectPerformanceCooling || state.Cooling != PresetPolicy.Performance)
                    throw new InvalidOperationException("OC02 requires fresh Performance cooling readback");
            };
            requirePerformance();
            bridge.ApplyOc02(delegate
            {
                requirePerformance();
                beforeCustom();
            }, requirePerformance, delegate
            {
                // Entering Custom also applies its saved thermal policy. Reassert
                // and verify P before saving the explicitly requested CPU OC2.
                ApplyCooling(PresetPolicy.Performance);
                var verified = PresetReadback.WaitFor(this, state =>
                    state.Cooling == PresetPolicy.Performance && state.CpuReadable && state.PowerVerified);
                if (verified == null)
                    throw new InvalidOperationException("Performance cooling did not settle before OC02");
            });
        }

        public void Pause()
        {
            Thread.Sleep(300);
        }

        public void Dispose()
        {
            bridge.Dispose();
            cpu.Dispose();
            thermal.Dispose();
        }
    }

    internal static class PresetStateFactory
    {
        internal static bool SupportsPerformance(ThermalModeState thermal)
        {
            return thermal.CanChange && thermal.CurrentId.HasValue &&
                thermal.Presets != null && thermal.Presets.Any(p => p.Id == PresetPolicy.Performance);
        }

        internal static PresetState Create(CpuPresetReading cpu, ThermalModeState thermal)
        {
            return Create(cpu, thermal, AwccPresetBridge.AvailabilityIssue);
        }

        internal static PresetState Create(CpuPresetReading cpu, ThermalModeState thermal, string unavailable)
        {
            bool power = cpu.Readable && CoolingPowerPolicy.Matches(thermal.CurrentId, cpu.PowerLimitWatts, cpu.ShortPowerLimitWatts);
            string detail;
            if (!thermal.CanChange)
                detail = thermal.Detail;
            else if (!cpu.Readable || !cpu.ProfilesVerified)
                detail = cpu.Detail;
            else if (unavailable != null)
                detail = unavailable;
            else if (!power)
                detail = "Cooling power limits do not match the audited AWCC profile";
            else
                detail = cpu.Detail + " · Cooling power limits verified";

            return new PresetState
            {
                Cooling = thermal.CurrentId,
                Cpu = cpu.Level,
                CpuReadable = cpu.Readable,
                Limits = cpu.Readable ? cpu.Limits : null,
                FirmwareStartup = cpu.Readable && !cpu.Level.HasValue && cpu.FirmwareStartup &&
                    thermal.CurrentId == PresetPolicy.Balanced && power,
                CapturedAt = cpu.CapturedAt,
                PowerLimitWatts = cpu.PowerLimitWatts,
                ShortPowerLimitWatts = cpu.ShortPowerLimitWatts,
                PowerVerified = power,
                CanChange = cpu.ProfilesVerified && cpu.Readable && thermal.CanChange && thermal.CurrentId.HasValue && unavailable == null,
                CanSelectPerformanceCooling = SupportsPerformance(thermal),
                Detail = detail
            };
        }
    }
}
