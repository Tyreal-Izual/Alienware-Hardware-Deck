using System;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Security.Principal;

namespace HardwareDeck
{
    public sealed class Collector : IDisposable
    {
        readonly SystemReader system = new SystemReader();
        readonly CpuTelemetryReader cpu = new CpuTelemetryReader();
        readonly NvidiaReader nvidia = new NvidiaReader();
        readonly NetworkReader network = new NetworkReader();
        readonly XtuPoller<CpuPresetReading> presets;
        readonly SensorTiming systemTiming = new SensorTiming("sensor.system");
        readonly SensorTiming gpuTiming = new SensorTiming("sensor.gpu");
        readonly SensorTiming awccTiming = new SensorTiming("sensor.awcc");
        readonly SensorTiming modeTiming = new SensorTiming("sensor.cooling");
        readonly SensorTiming networkTiming = new SensorTiming("sensor.network");
        readonly AwccReader awcc;
        readonly SensorConfiguration configuration;
        static readonly Lazy<string> cpuName = new Lazy<string>(() => Info("Win32_Processor", "Name"));
        static readonly Lazy<string> computerModel = new Lazy<string>(() => Info("Win32_ComputerSystem", "Model"));
        internal static bool SupportedPlatform
        {
            get { return ModeCatalog.SupportsPlatform(computerModel.Value, cpuName.Value); }
        }
        static readonly bool administrator = ReadAdministratorStatus();
        static bool ReadAdministratorStatus()
        {
            using (var identity = WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }

        public static bool IsAdmin
        {
            get
            {
                return administrator;
            }
        }

        public Collector(string root)
        {
            configuration = SensorConfiguration.Load(Path.Combine(root, "sensor-labels.json"));
            awcc = new AwccReader(configuration.Labels);
            // Only monitoring gets the longer timeout. The hardware worker
            // continues to use its own synchronous reader and forced readback.
            var reader = new CpuPresetReader(1500);
            presets = new XtuPoller<CpuPresetReading>("xtu.preset", () => reader.Read(true),
                sample => sample.Readable ? null : sample.Detail, reader.Dispose);
        }

        static string Info(string type, string property)
        {
            try
            {
                using (var search = new ManagementObjectSearcher("SELECT " + property + " FROM " + type))
                using (var rows = search.Get())
                    foreach (ManagementObject item in rows)
                    {
                        using (item)
                            return Convert.ToString(item[property]).Trim();
                    }
            }
            catch
            {
            }

            return "Unknown";
        }

        public Snapshot Sample()
        {
            var timer = Stopwatch.StartNew();
            int revision = CpuPresetReader.Revision;
            var result = new Snapshot
            {
                XtuRevision = revision,
                SchemaVersion = 1,
                CpuName = cpuName.Value,
                ComputerModel = computerModel.Value,
                Administrator = IsAdmin
            };
            systemTiming.Measure(() => { system.Read(result); return result.MemoryTotalGiB; },
                memory => memory.HasValue ? null : "Memory counters unavailable");
            result.Gpu = gpuTiming.Measure(nvidia.Read);
            result.Sensors = awccTiming.Measure(awcc.Read, list => list.Count == 0 ? awcc.Status : null);
            result.CpuTemperature = configuration.SelectCpuTemperature(result.Sensors);
            result.CpuTemperatureSensorId = configuration.CpuTemperatureSensorId ?? (result.CpuTemperature == null ? null : result.CpuTemperature.Id);
            result.CpuTemperatureSourceExplicit = configuration.CpuTemperatureSensorId != null;
            result.CpuTemperatureSelection = configuration.DescribeSelection(result.CpuTemperature);
            result.AwccStatus = awcc.Status;
            result.ThermalMode = modeTiming.Measure(awcc.ReadMode, mode => mode.CurrentId.HasValue ? null : mode.Detail);
            int? cooling = result.ThermalMode.CurrentId;
            result.Cpu = cpu.Read(cooling, revision);
            result.Network = networkTiming.Measure(network.Read, n => n.Status == "Unavailable" ? n.Detail : null);
            CpuPresetReading previous;
            DateTime captured;
            string issue;
            var reading = presets.Get(cooling, revision, out previous, out captured, out issue);
            result.PreviousCpuPreset = previous;
            result.Preset = PresetStateFactory.Create(reading ?? new CpuPresetReading
            {
                CapturedAt = DateTime.UtcNow.ToString("o"),
                Detail = issue
            }, result.ThermalMode);
            result.SampleMilliseconds = timer.Elapsed.TotalMilliseconds;
            result.CapturedAt = DateTime.UtcNow.ToString("o");
            return result;
        }

        public void Dispose()
        {
            awcc.Dispose();
            nvidia.Dispose();
            cpu.Dispose();
            presets.Dispose();
        }
    }
}
