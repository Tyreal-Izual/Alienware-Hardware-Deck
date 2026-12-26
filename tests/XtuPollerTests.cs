using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using HardwareDeck;

static class XtuPollerTests
{
    static int checks;
    static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
        checks++;
    }

    static void Wait(Func<bool> condition, string message)
    {
        Check(SpinWait.SpinUntil(condition, 6000), message);
    }

    static string Current(XtuPoller<string> poller, int mode, int revision)
    {
        string previous, issue;
        DateTime captured;
        return poller.Get(mode, revision, out previous, out captured, out issue);
    }

    static void TestDelayedCall()
    {
        int calls = 0, disposed = 0;
        long clock = 0;
        var events = new ConcurrentQueue<string>();
        using (var entered = new ManualResetEvent(false))
        using (var release = new ManualResetEvent(false))
        using (var poller = new XtuPoller<string>("test", () =>
        {
            int n = Interlocked.Increment(ref calls);
            if (n == 2)
            {
                entered.Set();
                release.WaitOne(6000);
            }
            return "frame" + n;
        }, value => null, () => Interlocked.Increment(ref disposed),
            () => Interlocked.Read(ref clock), (kind, detail) => events.Enqueue(kind)))
        {
            string previous, issue;
            DateTime captured;
            Check(Current(poller, 160, 0) == null, "Start without waiting for the first XTU call");
            Wait(() => Current(poller, 160, 0) == "frame1", "Receive the first reading");
            Check(entered.WaitOne(4000), "The next read blocks in the fixture");
            var timer = Stopwatch.StartNew();
            for (int i = 0; i < 1000; i++)
                Current(poller, 160, 0);
            Check(timer.ElapsedMilliseconds < 500 && calls == 2, "No blocking or overlapping calls during a stall");
            Interlocked.Exchange(ref clock, 4000);
            Check(poller.Get(160, 0, out previous, out captured, out issue) == null &&
                previous == "frame1" && issue != null, "Delayed data is available only as history");
            Interlocked.Exchange(ref clock, 15000);
            Check(poller.Get(160, 0, out previous, out captured, out issue) == null && previous == null,
                "History expires even if the underlying read has not returned");
            release.Set();
            Wait(() => events.Contains("test.failure"), "Discard late successful replies");
            Check(Current(poller, 160, 0) == null, "Late replies cannot become live");
            Wait(() => Current(poller, 160, 0) == "frame3", "Automatic recovery after bounded retry");
            Wait(() => events.Contains("test.recovered"), "Recovery is logged");
            poller.Dispose();
            poller.Dispose();
            Wait(() => Volatile.Read(ref disposed) == 1, "Cleanup runs once on the channel owner");
        }
    }

    static void TestInvalidation()
    {
        int calls = 0, disposed = 0;
        using (var entered = new ManualResetEvent(false))
        using (var release = new ManualResetEvent(false))
        using (var poller = new XtuPoller<string>("test", () =>
        {
            int n = Interlocked.Increment(ref calls);
            if (n == 1 || n == 5)
            {
                entered.Set();
                release.WaitOne(6000);
            }
            if (n == 3)
                throw new TimeoutException();
            return "frame" + n;
        }, value => null, () => Interlocked.Increment(ref disposed), null, (name, detail) => { }))
        {
            string previous, issue;
            DateTime captured;
            Current(poller, 160, 1);
            Check(entered.WaitOne(4000), "First read is in flight");
            Current(poller, 161, 1);
            Current(poller, 160, 1);
            entered.Reset();
            release.Set();
            Wait(() => Current(poller, 160, 1) == "frame2", "Discard an in-flight result even after B to P to B");
            release.Reset();
            Wait(() => poller.Get(160, 1, out previous, out captured, out issue) == null &&
                previous == "frame2" && issue == "TimeoutException", "Failure immediately removes authorization");
            Check(poller.Get(160, 2, out previous, out captured, out issue) == null && previous == null,
                "Worker completion drops history for the same cooling mode");
            Wait(() => Current(poller, 160, 2) == "frame4", "Invalidation wakes the retry wait");
            Check(poller.Get(161, 2, out previous, out captured, out issue) == null && previous == null,
                "Changed cooling cannot inherit the previous CPU settings");
            Check(entered.WaitOne(4000), "New cooling starts an uncached read");
            var timer = Stopwatch.StartNew();
            poller.Dispose();
            Check(timer.ElapsedMilliseconds < 500 && disposed == 0, "Close neither waits nor disposes an active channel");
            release.Set();
            Wait(() => Volatile.Read(ref disposed) == 1, "Blocked channel is cleaned up on return");
        }
    }

    public static void Run()
    {
        Check(new[] { 0, 1, 2, 3, 4, 100 }.Select(XtuPoller<string>.RetryMs)
            .SequenceEqual(new[] { 1000, 2000, 4000, 8000, 8000, 8000 }), "Polling and capped backoff");
        var events = new ConcurrentQueue<string>();
        var timing = new SensorTiming("fixture", (kind, text) => events.Enqueue(kind + " " + text));
        timing.Record(10);
        timing.Record(800);
        timing.Record(900);
        timing.Record(1600, "Timeout");
        timing.Record(1700, "Timeout");
        timing.Record(20);
        Check(events.SequenceEqual(new[] { "fixture.slow 800 ms", "fixture.failure 1600 ms · Timeout",
            "fixture.recovered 20 ms" }), "Timing logs include duration, throttle repeats and mark recovery");
        TestDelayedCall();
        TestInvalidation();
        Console.WriteLine("XTU background polling and sensor timing checks passed: " + checks);
    }
}
