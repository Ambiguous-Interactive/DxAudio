namespace WallstopStudios.DxAudio.Tests
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Diagnostics.Tracing;
    using System.Threading;

    /// <summary>Names the methods that the JIT compiled on the calling thread inside an allocation window, for the failure message (#477).</summary>
    /// <remarks>The runtime delivers its JIT events later and on its own thread, so a window stores only its times, and a failed check then waits for the names.</remarks>
    internal sealed class JitMethodLog : EventListener
    {
        private const string RuntimeSource = "Microsoft-Windows-DotNETRuntime";
        private const EventKeywords JitKeyword = (EventKeywords)0x10;
        private const int DeliveryTimeoutMilliseconds = 5_000;

        // The base constructor already delivers events, so the state it uses is static and made first.
        private static readonly List<(long Thread, DateTime Time, string Name)> Compiled = new();
        private static readonly EventSource ThreadProbe = new("DxAudio-JitMethodLog");
        private static readonly JitMethodLog Listener = new();

        [ThreadStatic]
        private static List<(DateTime Start, DateTime End, long Compiled)> _windows;

        [ThreadStatic]
        private static long _threadId;

        /// <summary>Starts the log on its first call, and returns the start time of a window on the calling thread.</summary>
        internal static DateTime StartWindow()
        {
            if (_threadId == 0L)
            {
                // A managed event reaches the listener on the thread that writes it, with the thread id that the JIT events carry.
                Listener.EnableEvents(ThreadProbe, EventLevel.LogAlways);
                ThreadProbe.Write("Thread");
                _ = System.Runtime.JitInfo.GetCompiledMethodCount(currentThread: true);
            }

            return DateTime.UtcNow;
        }

        /// <summary>Stores a window in which the JIT compiled methods on the calling thread.</summary>
        internal static void AddWindow(DateTime start, DateTime end, long compiled)
        {
            _windows ??= new List<(DateTime Start, DateTime End, long Compiled)>();
            _windows.Add((start, end, compiled));
        }

        /// <summary>Names the methods of the calling thread's latest windows, back until they hold <paramref name="compiled"/> methods.</summary>
        internal static string Describe(long compiled)
        {
            List<string> names = new();
            long remaining = compiled;
            for (int index = (_windows?.Count ?? 0) - 1; 0 <= index && 0L < remaining; --index)
            {
                (DateTime start, DateTime end, long count) = _windows[index];
                AddNames(names, start, end, count);
                remaining -= count;
            }

            return names.Count == 0 ? "no JIT event arrived" : string.Join(", ", names);
        }

        private static object Field(EventWrittenEventArgs eventData, string field)
        {
            return eventData.Payload[eventData.PayloadNames.IndexOf(field)];
        }

        private static void AddNames(List<string> names, DateTime start, DateTime end, long expected)
        {
            int first = names.Count;
            Stopwatch wait = Stopwatch.StartNew();
            while (true)
            {
                lock (Compiled)
                {
                    foreach ((long thread, DateTime time, string name) in Compiled)
                    {
                        if (thread == _threadId && start <= time && time <= end)
                        {
                            names.Add(name);
                        }
                    }
                }

                if (expected <= names.Count - first || DeliveryTimeoutMilliseconds < wait.ElapsedMilliseconds)
                {
                    return;
                }

                names.RemoveRange(first, names.Count - first);
                Thread.Sleep(10);
            }
        }

        protected override void OnEventSourceCreated(EventSource eventSource)
        {
            if (string.Equals(eventSource.Name, RuntimeSource, StringComparison.Ordinal))
            {
                EnableEvents(eventSource, EventLevel.Verbose, JitKeyword);
            }
        }

        protected override void OnEventWritten(EventWrittenEventArgs eventData)
        {
            if (eventData.EventSource == ThreadProbe)
            {
                _threadId = eventData.OSThreadId;
                return;
            }

            if (eventData.EventName?.StartsWith("MethodLoadVerbose", StringComparison.Ordinal) != true)
            {
                return;
            }

            string name = $"{Field(eventData, "MethodNamespace")}.{Field(eventData, "MethodName")}";
            lock (Compiled)
            {
                Compiled.Add((eventData.OSThreadId, eventData.TimeStamp, name));
            }
        }
    }
}
