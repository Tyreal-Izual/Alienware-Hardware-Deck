using System;
using System.Diagnostics;

namespace HardwareDeck
{
    // Each instance belongs to one sampling thread. Log transitions, not every frame.
    internal sealed class SensorTiming
    {
        internal readonly string Source;
        readonly Action<string, string> write;
        string state;
        long nextReport;

        internal SensorTiming(string source, Action<string, string> write = null)
        {
            Source = source;
            this.write = write ?? DiagnosticLog.Write;
        }

        internal T Measure<T>(Func<T> read, Func<T, string> failure = null)
        {
            var timer = Stopwatch.StartNew();
            try
            {
                var result = read();
                Record(timer.ElapsedMilliseconds, failure == null ? null : failure(result));
                return result;
            }
            catch (Exception error)
            {
                Record(timer.ElapsedMilliseconds, error.GetType().Name);
                throw;
            }
        }

        internal void Record(long milliseconds, string error = null)
        {
            string next = error != null ? "failure" : milliseconds >= 750 ? "slow" : null;
            long now = Stopwatch.GetTimestamp();
            if (next == state && (next == null || now < nextReport))
                return;
            state = next;
            nextReport = now + 30 * Stopwatch.Frequency;
            try
            {
                write(Source + "." + (next ?? "recovered"), milliseconds + " ms" +
                    (error == null ? "" : " · " + error));
            }
            catch { }
        }
    }
}
