using System;
using System.Diagnostics;
using System.Globalization;
using System.Management;

namespace HardwareDeck
{
    public sealed class CpuTelemetry
    {
        public double? FrequencyGHz { get; set; }
        public double? PowerWatts { get; set; }
        public double? VoltageVolts { get; set; }
        public double? PreviousVoltageVolts { get; set; }
        public string VoltageCapturedAt { get; set; }
        public string FrequencySource { get; set; }
        public string PowerSource { get; set; }
        public string VoltageSource { get; set; }
        public string VoltageLabel { get; set; }
    }

    public sealed class CpuTelemetryReader : IDisposable
    {
        PerformanceCounter nominal, performance;
        ManagementObject powerSensor;
        ManagementObject voltageSensor;
        DateTime nextPowerProbe = DateTime.MinValue, nextVoltageProbe = DateTime.MinValue;
        string voltageName;
        bool powerPrimed;
        readonly SensorTiming frequencyTiming = new SensorTiming("sensor.frequency");
        readonly SensorTiming powerTiming = new SensorTiming("sensor.power");
        readonly XtuVoltageReader xtuVoltage = new XtuVoltageReader();
        readonly XtuPoller<CpuTelemetry> voltage;
        public CpuTelemetryReader()
        {
            voltage = new XtuPoller<CpuTelemetry>("xtu.voltage", ReadVoltage,
                sample => sample.VoltageVolts.HasValue ? null : sample.VoltageSource, ReleaseVoltage);
            try
            {
                nominal = new PerformanceCounter("Processor Information", "Processor Frequency", "_Total", true);
                performance = new PerformanceCounter("Processor Information", "% Processor Performance", "_Total", true);
                performance.NextValue();
            }
            catch
            {
                if (nominal != null)
                    nominal.Dispose();
                if (performance != null)
                    performance.Dispose();
                nominal = null;
                performance = null;
            }
        }

        public static double? Frequency(double baseMHz, double percent)
        {
            var value = Values.Range(baseMHz * percent / 100000.0, 0.05, 10);
            return baseMHz > 0 && percent > 0 ? value : null;
        }

        public static double? RaplPower(double raw)
        {
            // This R16 provider occasionally emits an invalid startup spike.
            // Reject it; never clamp it into a plausible-looking reading.
            return Values.Range(raw / 10.0, 0, 500);
        }

        void FindPower()
        {
            if (powerSensor != null || DateTime.UtcNow < nextPowerProbe)
                return;
            nextPowerProbe = DateTime.UtcNow.AddMinutes(1);
            try
            {
                string processor = null;
                using (var search = new ManagementObjectSearcher("SELECT DeviceID,Name FROM Win32_PnPEntity WHERE Name LIKE '%Processor Participant%'"))
                using (var rows = search.Get())
                    foreach (ManagementObject row in rows)
                        using (row)
                        {
                            processor = Convert.ToString(row["DeviceID"]);
                            break;
                        }

                if (string.IsNullOrEmpty(processor))
                    return;
                using (var definition = new ManagementClass(@"root\wmi:EsifDeviceInformation"))
                {
                    definition.Options.UseAmendedQualifiers = true;
                    definition.Get();
                    var description = Convert.ToString(definition.Properties["Power"].Qualifiers["Description"].Value);
                    if (description.IndexOf(".1 Watts", StringComparison.OrdinalIgnoreCase) < 0)
                        return;
                }

                using (var search = new ManagementObjectSearcher(@"root\wmi", "SELECT * FROM EsifDeviceInformation"))
                using (var rows = search.Get())
                    foreach (ManagementObject row in rows)
                    {
                        string instance = Convert.ToString(row["InstanceName"]);
                        if (string.Equals(instance, processor + "_0", StringComparison.OrdinalIgnoreCase))
                        {
                            powerSensor = row;
                            powerPrimed = false;
                            break;
                        }

                        row.Dispose();
                    }
            }
            catch
            {
                powerSensor = null;
            }
        }

        void FindVoltage()
        {
            if (voltageSensor != null || DateTime.UtcNow < nextVoltageProbe)
                return;
            nextVoltageProbe = DateTime.UtcNow.AddMinutes(1);
            // Optional existing provider only. This does not install/start a sensor driver.
            foreach (string provider in new[]
            {
                "LibreHardwareMonitor",
                "OpenHardwareMonitor"
            })
            {
                try
                {
                    using (var search = new ManagementObjectSearcher(@"root\" + provider, "SELECT * FROM Sensor WHERE SensorType='Voltage'"))
                    using (var rows = search.Get())
                        foreach (ManagementObject row in rows)
                        {
                            string parent = Convert.ToString(row["Parent"]), name = Convert.ToString(row["Name"]);
                            if (parent.IndexOf("intelcpu", StringComparison.OrdinalIgnoreCase) >= 0 && (name.Equals("CPU Core", StringComparison.OrdinalIgnoreCase) || name.Equals("CPU VCore", StringComparison.OrdinalIgnoreCase)))
                            {
                                voltageSensor = row;
                                voltageName = provider + " · " + name;
                                return;
                            }

                            row.Dispose();
                        }
                }
                catch
                {
                }
            }
        }

        public CpuTelemetry Read()
        {
            return Read(null, CpuPresetReader.Revision);
        }

        internal CpuTelemetry Read(int? cooling, int revision)
        {
            var value = new CpuTelemetry
            {
                FrequencySource = "Estimated from Windows performance counters",
                PowerSource = "Intel IPF · RAPL / CPU participant 0",
                VoltageLabel = "Voltage"
            };
            var timer = Stopwatch.StartNew();
            string frequencyError = null;
            if (nominal != null && performance != null)
            {
                try
                {
                    value.FrequencyGHz = Frequency(nominal.NextValue(), performance.NextValue());
                }
                catch (Exception ex)
                {
                    frequencyError = ex.GetType().Name;
                }
            }
            frequencyTiming.Record(timer.ElapsedMilliseconds,
                value.FrequencyGHz.HasValue ? null : frequencyError ?? "Frequency counters unavailable");

            timer.Restart();
            FindPower();
            string powerError = powerSensor == null ? "Power sensor unavailable" : null;
            if (powerSensor != null)
            {
                try
                {
                    powerSensor.Get();
                    if (powerPrimed && powerSensor["Power"] != null)
                        value.PowerWatts = RaplPower(Convert.ToDouble(powerSensor["Power"], CultureInfo.InvariantCulture));
                    if (powerPrimed && !value.PowerWatts.HasValue)
                        powerError = "Invalid power sample";
                    powerPrimed = true;
                }
                catch (Exception ex)
                {
                    powerError = ex.GetType().Name;
                    powerSensor.Dispose();
                    powerSensor = null;
                }
            }
            powerTiming.Record(timer.ElapsedMilliseconds, powerError);

            CpuTelemetry previous;
            DateTime captured;
            string issue;
            var current = voltage.Get(cooling, revision, out previous, out captured, out issue);
            if (current != null || previous != null)
                value.VoltageCapturedAt = captured.ToString("o");
            value.VoltageVolts = current == null ? null : current.VoltageVolts;
            value.PreviousVoltageVolts = previous == null ? null : previous.VoltageVolts;
            value.VoltageSource = current == null ? issue : current.VoltageSource;
            return value;
        }

        // Both the XTU channel and the optional WMI fallback belong to this poller.
        CpuTelemetry ReadVoltage()
        {
            var value = new CpuTelemetry();
            value.VoltageVolts = xtuVoltage.Read();
            value.VoltageSource = xtuVoltage.Status;
            if (!value.VoltageVolts.HasValue)
            {
                FindVoltage();
                if (voltageSensor != null)
                {
                    try
                    {
                        voltageSensor.Get();
                        value.VoltageVolts = Values.Range(Convert.ToDouble(voltageSensor["Value"], CultureInfo.InvariantCulture), 0.1, 2.5);
                        if (value.VoltageVolts.HasValue)
                            value.VoltageSource = voltageName;
                    }
                    catch
                    {
                        voltageSensor.Dispose();
                        voltageSensor = null;
                    }
                }
            }

            return value;
        }

        public void Dispose()
        {
            if (nominal != null)
                nominal.Dispose();
            if (performance != null)
                performance.Dispose();
            if (powerSensor != null)
                powerSensor.Dispose();
            voltage.Dispose();
        }

        void ReleaseVoltage()
        {
            if (voltageSensor != null)
                voltageSensor.Dispose();
            xtuVoltage.Dispose();
        }
    }
}
