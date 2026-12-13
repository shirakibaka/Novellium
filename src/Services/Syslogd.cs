// Syslogd.cs — System logging daemon (/var/log/syslog)
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using Cosmos.Kernel.HAL.Vfs;
using Cosmos.Kernel.System.Vfs;
using Novellium.IO.Cache;
using Novellium.Process;

namespace Novellium.Services;

public enum LogLevel { Debug, Info, Ok, Warning, Error }

public readonly struct LogEntry
{
    public readonly DateTime Timestamp;
    public readonly LogLevel Level;
    public readonly string Facility;
    public readonly string Message;

    public LogEntry(DateTime timestamp, LogLevel level, string facility, string message)
    {
        Timestamp = timestamp;
        Level = level;
        Facility = facility;
        Message = message;
    }

    public override string ToString()
    {
        string lvl = Level switch
        {
            LogLevel.Debug => "DEBUG",
            LogLevel.Info => "INFO",
            LogLevel.Ok => "OK",
            LogLevel.Warning => "WARN",
            LogLevel.Error => "ERROR",
            _ => "LOG"
        };
        return $"[{Timestamp.Year:D4}-{Timestamp.Month:D2}-{Timestamp.Day:D2} {Timestamp.Hour:D2}:{Timestamp.Minute:D2}:{Timestamp.Second:D2}] [{lvl,-5}] [{Facility}] {Message}";
    }
}

public static class Syslogd
{
    public const string LogFilePath = "/var/log/syslog";
    private const int MaxRing = 200;
    private const int MaxQueuedEntries = 500;
    private const int MaxBatchEntries = 32;

    private static bool _pauseDiskFlushing = false;
    private static readonly object FlushLock = new();

    public static bool PauseDiskFlushing
    {
        get
        {
            lock (Lock) return _pauseDiskFlushing;
        }
        set
        {
            lock (Lock)
            {
                _pauseDiskFlushing = value;
            }
            if (value)
            {
                lock (FlushLock) { }
            }
        }
    }

    private static readonly object Lock = new();
    private static readonly Queue<LogEntry> Queue = new();
    private static readonly Queue<LogEntry> Ring = new(MaxRing);
    private static long dropped;
    public static long DroppedEntries { get { lock (Lock) return dropped; } }

    // The active batch survives failed opens, partial writes and failed flushes.
    // These fields are accessed only under FlushLock.
    private static byte[]? _pendingBytes;
    private static int _pendingOffset;

    public static int Pid { get; private set; } = -1;

    public static bool IsRunning
    {
        get
        {
            if (Pid <= 0) return false;
            PInfo? p = PManager.Get(Pid);
            return p != null && p.State == PState.Running;
        }
    }

    public static int Start()
    {
        if (IsRunning) return Pid;
        Pid = PManager.Start("syslogd", ["syslogd"], Run, PManager.KernelPid);
        return Pid;
    }

    public static void Log(LogLevel level, string facility, string msg)
    {
        var entry = new LogEntry(DateTime.UtcNow, level, facility, msg);
        lock (Lock)
        {
            if (Queue.Count == MaxQueuedEntries)
            {
                Queue.Dequeue();
                dropped++;
            }
            Queue.Enqueue(entry);
            if (Ring.Count == MaxRing) Ring.Dequeue();
            Ring.Enqueue(entry);
        }
    }

    public static IReadOnlyList<LogEntry> GetRecentLogs(bool clear = false)
    {
        lock (Lock)
        {
            var snapshot = Ring.ToArray();
            if (clear) Ring.Clear();
            return snapshot;
        }
    }

    public static void Run(int pid, string[] args)
    {
        int delay = 50;
        while (!PManager.IsKillReq(pid))
        {
            if (FlushQueue())
            {
                delay = 50;
                Thread.Sleep(1);
            }
            else
            {
                Thread.Sleep(delay);
                delay = Math.Min(500, delay * 2);
            }
        }
        // Bound shutdown even if producers are still active.
        for (int i = 0; i <= MaxQueuedEntries / MaxBatchEntries && FlushQueue(); i++) { }
    }

    private static bool EnsureLogFile()
    {
        if (VfsManager.TryStat(LogFilePath, out var file)) return !file.IsDirectory;
        if (!VfsManager.TryStat("/var/log", out var directory) || !directory.IsDirectory)
        {
            VfsManager.TryCreateDirectory("/var", (VfsMode)493);
            VfsManager.TryCreateDirectory("/var/log", (VfsMode)493);
        }
        return VfsManager.TryCreateFile(LogFilePath, (VfsMode)420);
    }

    private static bool FlushQueue()
    {
        lock (FlushLock)
        {
            if (PauseDiskFlushing) return false;

            try
            {
                if (_pendingBytes == null)
                {
                    List<LogEntry> entries;
                    lock (Lock)
                    {
                        if (Queue.Count == 0) return false;
                        int count = Math.Min(Queue.Count, MaxBatchEntries);
                        entries = new(count);
                        for (int i = 0; i < count; i++) entries.Add(Queue.Dequeue());
                    }

                    var text = new StringBuilder();
                    foreach (var entry in entries) text.AppendLine(entry.ToString());
                    _pendingBytes = Encoding.UTF8.GetBytes(text.ToString());
                    _pendingOffset = 0;
                }

                lock (VfsCacheEngine.FileAccessLock)
                {
                    if (!EnsureLogFile() || !VfsManager.TryOpenFile(LogFilePath, out var handle) || handle == null)
                        return false;

                    using (handle)
                    {
                        if (_pendingOffset < _pendingBytes.Length)
                        {
                            if (!handle.TrySeek(0, SeekWhence.End)) return false;
                            VfsCacheEngine.Invalidate(LogFilePath);
                            long written = handle.Write(_pendingBytes.AsSpan(_pendingOffset));
                            if (written <= 0) return false;
                            _pendingOffset += (int)written;
                        }

                        if (!handle.TryFlush() || _pendingOffset < _pendingBytes.Length) return false;
                        _pendingBytes = null;
                        return true;
                    }
                }
            }
            catch
            {
                return false; // Retry the pending bytes on the next pass. Logging the failure here
                // would feed another entry into the queue that cannot be written.
            }
        }
    }
}
