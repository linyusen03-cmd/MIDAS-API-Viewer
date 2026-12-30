using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

// Timestamps are local wall-clock for export and monotonic ticks for durations.
internal sealed class NativeSignal
{
    public readonly long Id = EventNumber.Next();
    public readonly DateTime Received = DateTime.Now;
    public readonly long Entered = Stopwatch.GetTimestamp();
    public string Source, Kind, Text, Control, Context;
    public IntPtr Window;
    public int ObjectId, ChildId;
    public double? SourceMs, CaptureMs;
    public ResultStamp File;
    public PanelState Panel;
    public double? SnapshotAge;
    public int OptionsVersion;
    public string Identity;
    public DateTime Occurred { get { return Received.AddMilliseconds(-(SourceMs ?? 0)); } }

    public NativeSignal(string source, string kind, string text, string control = "")
    {
        Source = source; Kind = kind; Text = text ?? ""; Control = control ?? "";
    }

    public void Stamp(uint tick)
    {
        uint age = unchecked((uint)Environment.TickCount - tick);
        if (age <= 600000) SourceMs = age;
    }
}

internal static class EventNumber
{
    private static long last;
    public static long Next() { return Interlocked.Increment(ref last); }
    public static double Elapsed(long ticks)
    {
        return Math.Max(0, (Stopwatch.GetTimestamp() - ticks) * 1000.0 / Stopwatch.Frequency);
    }
}

internal sealed class Timings
{
    private readonly double[] ring = new double[2048];
    private int pos;
    private int count;
    public void Add(double milliseconds)
    {
        lock (ring)
        {
            ring[pos++] = milliseconds;
            if (pos == ring.Length) pos = 0;
            if (count < ring.Length) count++;
        }
    }
    public string Read()
    {
        double[] values;
        lock (ring) values = ring.Take(count).ToArray();
        if (values.Length == 0) return "待采集";
        Array.Sort(values);
        double p=values[(int)Math.Ceiling(values.Length * .95)-1];
        return (p==0 ? "0（同一时钟刻度）" : p.ToString("0.000")) + " ms / " + values.Length;
    }
}

internal sealed class NativeMetrics
{
    public readonly Timings Enqueue = new Timings(), Arrive = new Timings(), Capture = new Timings(), Display = new Timings();
    public long Received, Processed, Dropped, Errors, Duplicates, Uncertain, Emitted, Timeouts;
    public int Peak;
    public volatile string Win = "等待", Uia = "等待", Files = "等待", Panel = "等待", Mode = "等待读取";
    public string Summary(int depth)
    {
        return "WinEvent " + Win + "  ·  UIA " + Uia + "  ·  控件 " + Panel + "  ·  文件 " + Files + "  ·  模式 " + Mode +
            "\r\n队列 " + depth + "  峰值 " + Peak + "  收到 " + Received + "  处理 " + Processed +
            "  合并重复通知 " + Duplicates + "  生成记录 " + Emitted +
            "\r\n丢弃 " + Dropped + "  异常 " + Errors + "  控件超时 " + Timeouts + "  未确认 " + Uncertain +
            "\r\nP95 / 样本数（各项最近 2048 个样本）\r\n入队 " + Enqueue.Read() +
            "  ·  WinEvent 产生至接收 " + Arrive.Read() +
            "\r\n控件采集 " + Capture.Read() + "  ·  接收到列表更新 " + Display.Read();
    }
}

// No API round trips, file hashing, cross-process reads or UI calls under this queue's lock.
internal sealed class SignalBus : IDisposable
{
    private readonly BlockingCollection<NativeSignal> inbox;
    private readonly Action<NativeSignal> process;
    public readonly NativeMetrics Metrics;
    private readonly Task worker;
    private readonly Action idle;
    private int pending;
    private volatile bool closing;
    public int Pending { get { return Volatile.Read(ref pending); } }
    public SignalBus(Action<NativeSignal> consumer, NativeMetrics metrics, int capacity = 8192, Action onIdle=null)
    {
        process = consumer;
        idle=onIdle;
        Metrics = metrics;
        inbox = new BlockingCollection<NativeSignal>(capacity);
        worker = Task.Factory.StartNew(Drain, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    public void Push(NativeSignal mark)
    {
        if (closing) return;
        Interlocked.Increment(ref Metrics.Received);
        long started = Stopwatch.GetTimestamp();
        int size = Interlocked.Increment(ref pending);
        try
        {
            if (inbox.TryAdd(mark))
            {
                Metrics.Enqueue.Add(EventNumber.Elapsed(started));
                int prior;
                while (size > (prior = Metrics.Peak) && Interlocked.CompareExchange(ref Metrics.Peak, size, prior) != prior) { }
                return;
            }
        }
        catch (InvalidOperationException) { }
        Interlocked.Increment(ref Metrics.Dropped);
        Interlocked.Decrement(ref pending);
    }

    private void Drain()
    {
        while (!inbox.IsCompleted)
        {
            if(idle!=null)
            {
                try{idle();}catch(Exception){Interlocked.Increment(ref Metrics.Errors);}
            }
            NativeSignal signal;
            if(!inbox.TryTake(out signal,idle==null?Timeout.Infinite:15))continue;
            try
            {
                if (signal.SourceMs.HasValue) Metrics.Arrive.Add(signal.SourceMs.Value);
                process(signal);
            }
            catch (Exception) { Interlocked.Increment(ref Metrics.Errors); }
            finally
            {
                Interlocked.Increment(ref Metrics.Processed);
                Interlocked.Decrement(ref pending);
            }
        }
    }

    public void Dispose()
    {
        if (closing) return;
        closing = true;
        inbox.CompleteAdding();
        worker.ContinueWith(t => inbox.Dispose(), TaskScheduler.Default);
    }
}
