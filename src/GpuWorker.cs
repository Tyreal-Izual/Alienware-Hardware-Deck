using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace HardwareDeck
{
    internal interface IGpuSampleSource : IDisposable
    {
        GpuData Read();
    }

    // One reader per pipe. Keep bytes after a newline for the next frame and
    // decode across partial UTF-8 sequences without waiting for a full buffer.
    internal sealed class GpuLineReader
    {
        readonly Stream stream;
        readonly int maximum;
        readonly Decoder decoder = Encoding.UTF8.GetDecoder();
        readonly byte[] bytes = new byte[1024];
        readonly char[] chars = new char[Encoding.UTF8.GetMaxCharCount(1024)];
        int offset, count;
        bool first = true;

        internal GpuLineReader(Stream stream, int maximum)
        {
            this.stream = stream;
            this.maximum = maximum;
        }

        internal async Task<string> ReadLine()
        {
            var line = new StringBuilder();
            while (true)
            {
                if (offset == count)
                {
                    int length = await stream.ReadAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
                    if (length == 0)
                    {
                        if (line.Length != 0 || decoder.GetCharCount(bytes, 0, 0, true) != 0)
                            throw new InvalidDataException("GPU worker response was truncated");
                        return null;
                    }
                    count = decoder.GetChars(bytes, 0, length, chars, 0);
                    offset = 0;
                    if (count == 0)
                        continue;
                    if (first && chars[0] == '\uFEFF')
                        offset++;
                    first = false;
                }

                int end = Array.IndexOf(chars, '\n', offset, count - offset);
                int size = (end < 0 ? count : end) - offset;
                if (line.Length + size > maximum)
                    throw new InvalidDataException("GPU worker response exceeds its size limit");
                line.Append(chars, offset, size);
                offset += size;
                if (end >= 0)
                {
                    offset++;
                    return line.ToString().TrimEnd('\r');
                }
            }
        }
    }

    internal static class GpuWorker
    {
        internal const string Handshake = "HardwareDeck.Gpu/1";
        internal const int MaximumLine = 16384;

        [DllImport("kernel32.dll")]
        static extern uint SetErrorMode(uint mode);

        internal static GpuData Parse(string line)
        {
            if (string.IsNullOrEmpty(line) || line.Length > MaximumLine)
                throw new InvalidDataException("GPU worker returned an empty or oversized response");
            var data = new JavaScriptSerializer { MaxJsonLength = MaximumLine }.Deserialize<GpuData>(line);
            if (data == null || (data.Name != null && data.Name.Length > 256) || (data.Error != null && data.Error.Length > 4096))
                throw new InvalidDataException("GPU worker returned invalid data");
            var values = new[] { data.Temperature, data.Load, data.FanPercent, data.PowerWatts,
                data.PowerLimitWatts, data.ClockMHz, data.MemoryUsedMiB, data.MemoryTotalMiB };
            if (values.Any(v => v.HasValue && (double.IsNaN(v.Value) || double.IsInfinity(v.Value) || v.Value < 0)) ||
                data.Load > 100 || data.FanPercent > 100 || data.Temperature > 150 || data.MemoryUsedMiB > data.MemoryTotalMiB)
                throw new InvalidDataException("GPU worker returned invalid readings");
            if (string.IsNullOrEmpty(data.Error) && !data.Temperature.HasValue && !data.Load.HasValue && !data.MemoryTotalMiB.HasValue)
                throw new InvalidDataException("GPU worker returned no readings");
            return data;
        }

        internal static int Run()
        {
            return Run(() => new NvmlReader());
        }

        internal static int Run(Func<IGpuSampleSource> open)
        {
            // Only this disposable reader process suppresses native fault dialogs.
            SetErrorMode(0x0001 | 0x0002 | 0x8000);
            if (!Console.IsInputRedirected || !Console.IsOutputRedirected)
                return 2;
            try
            {
                // Use the streams directly: Console.In's synchronized wrapper can
                // block ReadAsync before the handshake timeout even starts.
                // A winexe also has no console code page to change.
                using (var input = Console.OpenStandardInput())
                using (var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true })
                {
                    var handshake = new GpuLineReader(input, 64).ReadLine();
                    if (!handshake.Wait(5000) || handshake.Result != Handshake)
                        return 2;
                    using (var reader = open())
                    {
                        var serializer = new JavaScriptSerializer();
                        while (true)
                        {
                            GpuData data;
                            try { data = reader.Read(); }
                            catch (Exception error) { data = new GpuData { Error = error.Message }; }
                            output.WriteLine(serializer.Serialize(data));
                            if (!string.IsNullOrEmpty(data.Error))
                                return 1;
                            Thread.Sleep(1000);
                        }
                    }
                }
            }
            catch
            {
                return 2; // Broken parent pipes and malformed startup are quiet failures.
            }
        }
    }
}
