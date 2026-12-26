using System;
using System.Diagnostics;
using System.Threading;

namespace HardwareDeck
{
    // One owner and at most one outstanding call per synchronous WCF channel.
    // No hardware, logging or cleanup runs under the collector's cache lock.
    internal sealed class XtuPoller<T> : IDisposable where T : class
    {
        internal const int MaxReadMs = 4000;
        internal const int RetainMs = 15000;
        readonly object gate = new object();
        readonly Func<T> read;
        readonly Func<T, string> failure;
        readonly Action release;
        readonly SensorTiming timing;
        readonly Func<long> milliseconds;
        Thread thread;
        bool closed;
        int generation, revision;
        int? cooling;
        T last;
        long lastStart;
        DateTime captured;
        string problem;

        internal XtuPoller(string source, Func<T> read, Func<T, string> failure, Action release,
            Func<long> milliseconds = null, Action<string, string> log = null)
        {
            this.read = read;
            this.failure = failure;
            this.release = release;
            timing = new SensorTiming(source, log);
            this.milliseconds = milliseconds ?? MonotonicMilliseconds;
        }

        static long MonotonicMilliseconds()
        {
            return (long)(Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency);
        }

        internal static int RetryMs(int failures)
        {
            return 1000 << Math.Min(3, Math.Max(0, failures));
        }

        internal T Get(int? mode, int currentRevision, out T previous, out DateTime timestamp, out string issue)
        {
            lock (gate)
            {
                if (closed)
                    throw new ObjectDisposedException("XtuPoller");
                if (thread == null || cooling != mode || revision != currentRevision)
                {
                    cooling = mode;
                    revision = currentRevision;
                    generation++;
                    last = null;
                    captured = DateTime.MinValue;
                    problem = "Waiting for fresh XTU readback";
                    if (thread == null)
                    {
                        thread = new Thread(Run) { IsBackground = true, Name = timing.Source };
                        thread.Start();
                    }
                    else
                        Monitor.Pulse(gate);
                }
                long age = milliseconds() - lastStart;
                if (last != null && problem == null && age >= MaxReadMs)
                    problem = "XTU readback delayed";
                if (age >= RetainMs)
                    last = null;
                issue = problem;
                timestamp = last == null ? DateTime.MinValue : captured;
                previous = issue == null ? null : last;
                return issue == null ? last : null;
            }
        }

        void Run()
        {
            try
            {
                int failures = 0;
                while (true)
                {
                    int token;
                    lock (gate)
                    {
                        if (closed)
                            return;
                        token = generation;
                    }

                    long started = milliseconds();
                    DateTime utc = DateTime.UtcNow;
                    T value = null;
                    string error;
                    try
                    {
                        value = read();
                        error = value == null ? "No XTU response" : failure(value);
                    }
                    catch (Exception ex)
                    {
                        error = ex.GetType().Name;
                    }
                    long elapsed = milliseconds() - started;
                    if (error == null && elapsed >= MaxReadMs)
                        error = "Late XTU response discarded";
                    failures = error == null ? 0 : Math.Min(3, failures + 1);
                    lock (gate)
                    {
                        if (closed)
                            return;
                        if (token == generation)
                        {
                            problem = error;
                            if (error == null)
                            {
                                last = value;
                                captured = utc;
                                lastStart = started;
                            }
                        }
                    }
                    timing.Record(elapsed, error);
                    lock (gate)
                    {
                        if (closed)
                            return;
                        if (token == generation)
                            Monitor.Wait(gate, RetryMs(failures));
                        if (token != generation)
                            failures = 0;
                    }
                }
            }
            finally
            {
                try { release(); }
                catch (Exception ex) { timing.Record(0, ex.GetType().Name); }
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (closed)
                    return;
                closed = true;
                Monitor.Pulse(gate);
                if (thread != null)
                    return; // Its finally block owns cleanup, even during a blocked read.
            }
            release();
        }
    }
}
