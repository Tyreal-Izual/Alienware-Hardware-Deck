using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.ServiceModel;
using System.Runtime.Serialization;
using System.Threading;
using System.Web.Script.Serialization;

namespace HardwareDeck
{
    [ServiceContract(Name = "IXtuTuning", Namespace = "http://tempuri.org/")]
    public interface IXtuPresetReadOnly
    {
        [OperationContract]
        List<XtuControlValue> GetAllControls();
        // The installed service reads hardware and refreshes its cached values;
        // this operation never proposes or applies tuning settings.
        [OperationContract]
        void RefreshActiveValuesFromHardwareAccess();
    }

    [DataContract(Name = "XtuTuningControl", Namespace = "http://schemas.datacontract.org/2004/07/IronCity.Core")]
    public sealed class XtuControlValue
    {
        [DataMember]
        public decimal ActiveValue { get; set; }

        [DataMember]
        public uint Id { get; set; }

        bool isFavoredCore;
        [DataMember]
        public bool IsFavoredCore
        {
            get { return isFavoredCore; }
            set { isFavoredCore = value; HasFavoredCoreMetadata = true; }
        }

        // A missing wire field is different from an explicitly false flag.
        public bool HasFavoredCoreMetadata { get; private set; }
    }

    public sealed class CpuPresetReading
    {
        internal bool ProfilesVerified;
        public int? Level { get; set; }
        public bool Readable { get; set; }
        public bool FirmwareStartup { get; set; }
        public string Detail { get; set; }
        public string CapturedAt { get; set; }
        public decimal? PowerLimitWatts { get; set; }
        public decimal? ShortPowerLimitWatts { get; set; }
        public CpuLimitReading Limits { get; set; }

        // The dashboard only needs the classified result. Build the diagnostic
        // string-keyed view of the 53 values only when a caller requests it.
        internal Dictionary<uint, decimal> RawValues;
        Dictionary<string, decimal> checkedValues;
        [ScriptIgnore]
        public Dictionary<string, decimal> CheckedValues
        {
            get
            {
                if (checkedValues == null && RawValues != null)
                    checkedValues = RawValues.ToDictionary(p => p.Key.ToString(CultureInfo.InvariantCulture), p => p.Value);
                return checkedValues;
            }
            set
            {
                RawValues = null;
                checkedValues = value;
            }
        }
    }

    internal sealed class OemCpuProfile
    {
        internal decimal Ratio, Power, ShortPower, Current, Ecore;
        internal static OemCpuProfile Parse(Dictionary<string, object> profile)
        {
            var cpu = (Dictionary<string, object>)profile["cpu"];
            var controls = ((object[])profile["xtu"]).Cast<Dictionary<string, object>>().ToDictionary(x => Convert.ToInt32(x["id"]), x => Convert.ToDecimal(x["value"], CultureInfo.InvariantCulture));
            decimal ecore = controls[1500];
            if (Enumerable.Range(1500, 16).Concat(Enumerable.Range(4500, 16)).Any(id => !controls.ContainsKey(id) || controls[id] != ecore))
                throw new InvalidOperationException("OEM E-core profile layout changed");
            return new OemCpuProfile
            {
                Ratio = Convert.ToDecimal(cpu["frequency"], CultureInfo.InvariantCulture) * 10,
                Power = controls[48],
                ShortPower = controls[47],
                Current = controls[102],
                Ecore = controls[1500]
            };
        }

        internal bool Matches(IDictionary<uint, decimal> values)
        {
            // BIOS cooling profiles own the live PL1 value. OC fingerprints use
            // clocks, current and voltage; power is checked against cooling below.
            if (values[29] != Ratio || values[30] != Ratio || values[102] != Current || values[34] != 0 || values[88] != 0)
                return false;
            for (uint id = 1500; id <= 1515; id++)
                if (values[id] != Ecore || values[id + 3000] != Ecore)
                    return false;
            // The captured R16/14900KF OEM profile uses two favored P cores; read
            // all eight instead of assuming the favored core numbers are constant.
            var cores = Enumerable.Range(116, 8).Select(id => values[(uint)id]).ToArray();
            return cores.Count(v => v == Ratio) == 2 && cores.Count(v => v == 57) == 6 && new uint[]
            {
                31,
                32,
                42,
                43,
                96,
                97
            }.All(id => values[id] == 57);
        }
    }

    internal static class FirmwareStartupProfile
    {
        // Exact 53-control fingerprint observed after boot on the audited R16/14900KF.
        // This is a display classification, never an OEM OC level or a write target.
        static readonly Dictionary<uint, decimal> expected = CreateExpected();

        static Dictionary<uint, decimal> CreateExpected()
        {
            var values = new Dictionary<uint, decimal>
            {
                { 29, 60 }, { 30, 60 }, { 31, 57 }, { 32, 57 }, { 34, 0 },
                { 42, 57 }, { 43, 57 }, { 47, 253 }, { 48, 180 }, { 88, 0 },
                { 96, 57 }, { 97, 57 }, { 102, 316 }
            };
            for (uint id = 116; id <= 123; id++)
                values[id] = id == 120 || id == 121 ? 61 : 58;
            for (uint id = 1500; id <= 1515; id++)
            {
                values[id] = 44;
                values[id + 3000] = 44;
            }
            return values;
        }

        internal static bool Matches(IDictionary<uint, decimal> values)
        {
            return values != null && values.Count == expected.Count && expected.All(pair =>
            {
                decimal actual;
                return values.TryGetValue(pair.Key, out actual) && actual == pair.Value;
            });
        }
    }

    public sealed class CpuPresetReader : IDisposable
    {
        internal static readonly string AwccBase = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Alienware\Alienware Command Center\Subsystems\Performance\SubAgent\SCSubAgent");
        internal static readonly uint[] Controls = new uint[]
        {
            29,
            30,
            31,
            32,
            34,
            42,
            43,
            47,
            48,
            88,
            96,
            97,
            102
        }.Concat(Enumerable.Range(116, 8).Select(x => (uint)x)).Concat(Enumerable.Range(1500, 16).Select(x => (uint)x)).Concat(Enumerable.Range(4500, 16).Select(x => (uint)x)).ToArray();
        readonly XtuConnection<IXtuPresetReadOnly> connection;
        OemCpuProfile off, on, oc2;
        CpuPresetReading last;
        readonly Func<DateTime> utcNow;
        readonly bool administrator;
        bool disposed, hasCooling;
        int? lastCooling;
        DateTime lastRead;
        static int revision;
        internal static int Revision { get { return Thread.VolatileRead(ref revision); } }
        int observedRevision = -1;
        internal static void InvalidateAll()
        {
            Interlocked.Increment(ref revision);
        }

        public CpuPresetReader() : this(null, () => DateTime.UtcNow, Collector.IsAdmin, null, null, null) { }

        internal CpuPresetReader(int timeoutMs) : this(null, () => DateTime.UtcNow, Collector.IsAdmin, null, null, null, timeoutMs) { }

        internal CpuPresetReader(Func<IXtuPresetReadOnly> open, Func<DateTime> utcNow, bool administrator, OemCpuProfile off, OemCpuProfile on, OemCpuProfile oc2, int timeoutMs = 650)
        {
            connection = new XtuConnection<IXtuPresetReadOnly>(open, timeoutMs, 8388608, 65536);
            this.utcNow = utcNow;
            this.administrator = administrator;
            this.off = off;
            this.on = on;
            this.oc2 = oc2;
        }

        internal CpuPresetReading ReadForCooling(int? cooling)
        {
            bool changed = !hasCooling || lastCooling != cooling;
            hasCooling = true;
            lastCooling = cooling;
            return Read(changed);
        }

        public CpuPresetReading Read(bool force = false)
        {
            if (disposed)
                return new CpuPresetReading
                {
                    CapturedAt = utcNow().ToString("o"),
                    Detail = "CPU readback is closed"
                };
            int currentRevision = Revision;
            if (currentRevision != observedRevision)
            {
                force = true;
                observedRevision = currentRevision;
            }

            var now = utcNow();
            double age = (now - lastRead).TotalSeconds;
            if (!force && last != null && age >= 0 && age < (last.Readable ? 1 : 2))
                return last;
            var result = new CpuPresetReading
            {
                CapturedAt = now.ToString("o")
            };
            try
            {
                RequireProfiles();
                result.ProfilesVerified = true;
                var channel = connection.Get();
                channel.RefreshActiveValuesFromHardwareAccess();
                var all = channel.GetAllControls();
                if (all == null || all.Count == 0)
                    throw new InvalidOperationException("XTU returned an invalid control list");
                var available = new Dictionary<uint, XtuControlValue>(all.Count);
                foreach (var control in all)
                {
                    if (control == null || available.ContainsKey(control.Id))
                        throw new InvalidOperationException("XTU returned an invalid control list");
                    available.Add(control.Id, control);
                }
                var values = new Dictionary<uint, decimal>(Controls.Length);
                foreach (uint id in Controls)
                {
                    XtuControlValue control;
                    if (!available.TryGetValue(id, out control))
                        throw new InvalidOperationException("Required CPU readback controls are unavailable");
                    values[id] = control.ActiveValue;
                }

                result.RawValues = values;
                if (!ValidActiveValues(values))
                    throw new InvalidOperationException("XTU returned unavailable active settings");
                result.PowerLimitWatts = values[48];
                result.ShortPowerLimitWatts = values[47];
                result.Limits = CpuLimitReading.FromControls(available);
                result.Readable = true;
                result.Level = off.Matches(values) ? (int?)0 : on.Matches(values) ? (int?)1 : oc2.Matches(values) ? (int?)2 : null;
                result.FirmwareStartup = !result.Level.HasValue && FirmwareStartupProfile.Matches(values);
                result.Detail = result.Level.HasValue
                    ? "XTU readback: P/E-core ratios, IccMax and voltage mode/offset match OEM " + (result.Level == 0 ? "Off" : result.Level == 1 ? "OC01" : "OC02")
                    : result.FirmwareStartup
                        ? "Firmware / Startup state · Matches the observed R16 startup CPU settings"
                        : "CPU targets do not match OEM Off, OC01 or OC02; select a main preset to reset them";
            }
            catch (Exception error)
            {
                result.Readable = false;
                result.Level = null;
                result.FirmwareStartup = false;
                result.Limits = null;
                result.Detail = "CPU verification unavailable (" + error.GetType().Name + "): " + error.Message;
                connection.Reset();
            }

            lastRead = utcNow();
            last = result;
            return result;
        }

        // Validate the installed OEM layout independently of live XTU availability.
        void RequireProfiles()
        {
            if (disposed)
                throw new ObjectDisposedException("CpuPresetReader");
            if (!administrator)
                throw new InvalidOperationException("Enable sensors to verify CPU presets");
            if (off == null)
                LoadProfiles();
        }

        void LoadProfiles()
        {
            var data = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(Path.Combine(AwccBase, @"OCControlService\OCControl.Service.Overclocking.Data\Config.json"))) as Dictionary<string, object>;
            if (data == null || !ModeCatalog.SupportsPlatform(Convert.ToString(data["platform"]), Convert.ToString(data["processor"])))
                throw new InvalidOperationException("This CPU preset verifier supports the audited R16 / i9-14900KF configuration");
            var profiles = ((object[])data["predefined_profiles"]).Cast<Dictionary<string, object>>().ToArray();
            var stock = OemCpuProfile.Parse(profiles.Single(x => Convert.ToString(x["name"]) == "Off"));
            var oc = OemCpuProfile.Parse(profiles.Single(x => Convert.ToString(x["name"]) == "Overclock 01"));
            var ocTwo = OemCpuProfile.Parse(profiles.Single(x => Convert.ToString(x["name"]) == "Overclock 02"));
            if (stock.Ratio != 60 || oc.Ratio != 61 || stock.Ecore != 44 || oc.Ecore != 44 || stock.Power != 180 || oc.Power != 253 || stock.ShortPower != 253 || oc.ShortPower != 253 || ocTwo.Ratio != 61 || ocTwo.Ecore != 45 || ocTwo.Power != 253 || ocTwo.ShortPower != 253 || stock.Current != 307 || oc.Current != 316 || ocTwo.Current != 316)
                throw new InvalidOperationException("OEM profile layout changed; verification needs review");
            off = stock;
            on = oc;
            oc2 = ocTwo;
        }

        internal static bool ValidActiveValues(IDictionary<uint, decimal> values)
        {
            return Controls.All(id => values.ContainsKey(id) && (id == 34 || id == 88 || values[id] > 0));
        }

        public void Dispose()
        {
            disposed = true;
            connection.Reset();
        }
    }
}
