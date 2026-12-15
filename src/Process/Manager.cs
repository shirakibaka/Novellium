// Manager.cs — PManager: process, thread, signal, and orphan zombie management
using System;
using System.Collections.Generic;
using System.Threading;
using Cosmos.Kernel.Core.Scheduler;
using Novellium.Commands;
using Novellium.IO;

namespace Novellium.Process;

public static class PManager
{
    public const int KernelPid = 1;
    public const int MaxProcesses = 64;

    private static readonly PInfo?[] Procs = new PInfo?[MaxProcesses];
    private static readonly (int ParentPid, int Code)[] ReapedExitCodes = new (int, int)[MaxProcesses];
    private static int NextPid = KernelPid + 1;
    private static int tableBusy;
    private static volatile bool reapPending;

    // Keep the short table update non-preemptible on Cosmos. Release the
    // interrupt mask before sleeping on contention from another CPU.
    private readonly ref struct TableGuard
    {
        private readonly InterruptMaskScope interruptMask;

        internal TableGuard(InterruptMaskScope interruptMask) => this.interruptMask = interruptMask;

        public void Dispose()
        {
            Volatile.Write(ref tableBusy, 0);
            interruptMask.Dispose();
        }
    }

    private static TableGuard LockTable()
    {
        while (true)
        {
            var interruptMask = SchedulerManager.MaskInterrupts();
            if (Interlocked.CompareExchange(ref tableBusy, 1, 0) == 0)
                return new TableGuard(interruptMask);

            interruptMask.Dispose();
            Thread.Sleep(1);
        }
    }

    public static int Count
    {
        get
        {
            using (LockTable())
            {
                int count = 0;
                for (int i = 0; i < MaxProcesses; i++)
                    if (Procs[i] != null) count++;
                return count;
            }
        }
    }

    public static bool AutomaticOrphanReaping { get; set; } = true;

    [ThreadStatic]
    private static int _currentThreadPid;

    public static int CurrentPid => _currentThreadPid != 0 ? _currentThreadPid : KernelPid;

    public static string GetCwd(int pid)
    {
        using (LockTable())
        {
            if (pid >= 0 && pid < MaxProcesses && Procs[pid] != null)
            {
                string cwd = Procs[pid]!.CurrentDirectory;
                return string.IsNullOrEmpty(cwd) ? "/" : cwd;
            }
        }
        return "/";
    }

    public static bool SetCwd(int pid, string cwd)
    {
        using (LockTable())
        {
            if (pid >= 0 && pid < MaxProcesses && Procs[pid] != null)
            {
                Procs[pid]!.CurrentDirectory = cwd;
                return true;
            }
        }
        return false;
    }

    public static int GetParentPid(int pid)
    {
        using (LockTable())
        {
            if (pid >= 0 && pid < MaxProcesses && Procs[pid] != null)
                return Procs[pid]!.ParentPid;
        }
        return 0;
    }

    public static bool Initialize()
    {
        PInfo kernel = new()
        {
            Pid = KernelPid,
            ParentPid = 0,
            Name = "kernel",
            State = PState.Running,
            ExitCode = ExitStatus.Success,
            CurrentDirectory = "/"
        };
        using (LockTable())
        {
            Array.Clear(Procs, 0, Procs.Length);
            Array.Clear(ReapedExitCodes);
            reapPending = false;
            NextPid = KernelPid + 1;
            Procs[KernelPid] = kernel;
        }
        return true;
    }

    public static int Start(string name, string[] args, Action<int, string[]> entry, int parentPid = KernelPid, bool isWaited = false, string? stdinText = null, bool captureStdout = false)
    {
        var descriptors = new DescriptorTable();
        descriptors.BindText(stdinText, captureStdout);
        return Start(name, args, entry, descriptors, parentPid, isWaited);
    }

    internal static int Start(string name, string[] args, Action<int, string[]> entry,
        DescriptorTable descriptors, int parentPid, bool isWaited)
    {
        int pid = -1;
        ReapOrphans();

        PInfo process = new()
        {
            ParentPid = parentPid,
            Name = name,
            State = PState.Created,
            IsWaited = isWaited,
            Descriptors = descriptors
        };
        Thread thread = new(() =>
        {
            _currentThreadPid = pid;
            SetState(pid, PState.Running);
            try
            {
                entry(pid, args);
            }
            catch (Exception ex)
            {
                OutputInfo.Error($"[PROCESS] PID: {pid} NAME: {name} error: {ex.Message}");
                Exit(pid, ExitStatus.Failure);
            }
            finally
            {
                Complete(process);
            }
        });
        process.Thread = thread;

        using (LockTable())
        {
            for (int attempts = 0; attempts < MaxProcesses - KernelPid - 1; attempts++)
            {
                int candidate = NextPid++;
                if (NextPid >= MaxProcesses) NextPid = KernelPid + 1;

                if (Procs[candidate] == null)
                {
                    pid = candidate;
                    break;
                }
            }

            if (pid == -1) return -1;

            ReapedExitCodes[pid] = default;
            process.Pid = pid;
            process.CurrentDirectory = parentPid >= 0 && parentPid < MaxProcesses
                ? Procs[parentPid]?.CurrentDirectory ?? "/" : "/";
            Procs[pid] = process;
        }

        try
        {
            thread.Start();
        }
        catch (Exception ex)
        {
            using (LockTable())
            {
                if (pid >= 0 && pid < MaxProcesses) Procs[pid] = null;
            }

            OutputInfo.Error($"[PROCESS] Failed to start thread for PID {pid} NAME {name}: {ex.Message}");
            return -1;
        }

        return pid;
    }

    public static string GetOutput(int pid)
    {
        using (LockTable())
        {
            if (pid >= 0 && pid < MaxProcesses && Procs[pid] != null)
                return Procs[pid]!.OutputBuffer;
        }
        return string.Empty;
    }

    public static PInfo? Get(int pid)
    {
        using (LockTable())
        {
            if (pid >= 0 && pid < MaxProcesses) return Procs[pid];
            return null;
        }
    }

    internal readonly record struct Snapshot(int Pid, int ParentPid, int? ThreadId,
        PState State, int ExitCode, string Name);

    internal static List<Snapshot> GetSnapshot()
    {
        List<Snapshot> snapshot = new(MaxProcesses);
        using (LockTable())
        {
            for (int i = 0; i < MaxProcesses; i++)
            {
                if (Procs[i] is not { } process) continue;
                snapshot.Add(new Snapshot(process.Pid, process.ParentPid,
                    process.Thread?.ManagedThreadId, process.State, process.ExitCode, process.Name));
            }
        }
        return snapshot;
    }

    public static bool Exit(int pid, int exitCode)
    {
        using (LockTable())
        {
            if (pid != CurrentPid || pid == KernelPid || Procs[pid] is not { State: PState.Running } process)
                return false;

            process.RequestedExitCode = exitCode;
            return true;
        }
    }

    private static void Complete(PInfo process)
    {
        int pid = process.Pid;
        string output = process.Descriptors.OutputCapture?.ToString() ?? "";
        process.Descriptors.Clear();
        Span<int> reparented = stackalloc int[MaxProcesses];
        int reparentedCount = 0;

        using (LockTable())
        {
            if (pid >= 0 && pid < MaxProcesses && Procs[pid] != null)
            {
                PInfo p = Procs[pid]!;
                if (p.State is PState.Zombie or PState.Terminated or PState.Failed)
                    return;

                // Reparent orphan children to PID 1 (kernel) upon parent exit
                for (int j = 0; j < MaxProcesses; j++)
                {
                    if (Procs[j] != null && Procs[j]!.ParentPid == pid)
                    {
                        Procs[j]!.ParentPid = KernelPid;
                        Procs[j]!.IsWaited = false;
                        reapPending = true;
                        reparented[reparentedCount++] = j;
                    }
                }

                p.OutputBuffer = output;
                p.ExitCode = p.RequestedExitCode ?? (p.KillReq ? ExitStatus.Killed : ExitStatus.Success);
                p.State = PState.Zombie;
                if (p.ParentPid == KernelPid && !p.IsWaited) reapPending = true;
            }
        }

        foreach (int childPid in reparented[..reparentedCount])
        {
            try { JManager.Remove(childPid, out _); } catch { }
        }
    }

    private static void SetState(int pid, PState state)
    {
        using (LockTable())
        {
            if (pid >= 0 && pid < MaxProcesses && Procs[pid] != null)
            {
                Procs[pid]!.State = state;
            }
        }
    }

    public static bool Reap(int parentPid, int pid, out int exitCode, bool keepStatus = false)
    {
        exitCode = 0;
        using (LockTable())
        {
            if (pid >= 0 && pid < MaxProcesses && Procs[pid] != null)
            {
                PInfo p = Procs[pid]!;
                if (p.ParentPid == parentPid && !p.WaitActive && p.State == PState.Zombie)
                {
                    exitCode = p.ExitCode;
                    if (keepStatus) ReapedExitCodes[pid] = (parentPid, exitCode);
                    Procs[pid] = null;
                    return true;
                }
            }
        }
        return false;
    }

    public static int ReapOrphans(bool force = false)
    {
        if (!force && (!AutomaticOrphanReaping || !reapPending)) return 0;

        int count = 0;
        Span<int> reaped = stackalloc int[MaxProcesses];

        using (LockTable())
        {
            reapPending = false;
            for (int i = 0; i < MaxProcesses; i++)
            {
                PInfo? p = Procs[i];
                if (p != null && p.Pid != KernelPid && p.ParentPid == KernelPid && p.State == PState.Zombie && !p.IsWaited)
                {
                    reaped[count++] = p.Pid;
                    ReapedExitCodes[p.Pid] = (KernelPid, p.ExitCode);
                    Procs[i] = null;
                }
            }
        }

        foreach (int pid in reaped[..count])
        {
            try { JManager.Remove(pid, out _); } catch { }
        }

        return count;
    }

    public static bool Kill(int pid)
    {
        if (pid == KernelPid) return false;

        DescriptorTable descriptors;
        using (LockTable())
        {
            if (MarkKilled(pid) is not { } process) return false;
            descriptors = process.Descriptors;
        }
        // Closing a pipe can wake another process. Keep that outside the process table lock.
        descriptors.ClosePipes();
        return true;
    }

    internal static void MarkPipelineKilled(ReadOnlySpan<int> pids)
    {
        using (LockTable())
            foreach (int pid in pids) MarkKilled(pid);
    }

    private static PInfo? MarkKilled(int pid)
    {
        if (pid <= KernelPid || pid >= MaxProcesses || Procs[pid] is not { } process ||
            process.State is PState.Zombie or PState.Terminated or PState.Failed)
            return null;

        process.KillReq = true;
        return process;
    }

    public static bool IsKillReq(int pid)
    {
        using (LockTable())
        {
            if (pid >= 0 && pid < MaxProcesses && Procs[pid] != null)
                return Procs[pid]!.KillReq;
        }
        return false;
    }

    public static bool Wait(int parentPid, int pid, out int exitCode, int callerPid = 0, int timeoutMs = -1)
        => Wait(parentPid, pid, out exitCode, out _, callerPid, timeoutMs);

    public static bool Wait(int parentPid, int pid, out int exitCode, out string output, int callerPid = 0, int timeoutMs = -1, bool forwardKill = false)
    {
        exitCode = 0;
        output = string.Empty;
        if (pid <= KernelPid || pid >= MaxProcesses) return false;
        int checkPid = callerPid != 0 ? callerPid : parentPid;

        PInfo? process;
        PInfo? caller;
        using (LockTable())
        {
            process = Procs[pid];
            if (process == null)
            {
                var reaped = ReapedExitCodes[pid];
                if (reaped.ParentPid == 0 || reaped.ParentPid != parentPid) return false;
                exitCode = reaped.Code;
                ReapedExitCodes[pid] = default;
                return true;
            }
            if (process.ParentPid != parentPid || process.WaitActive) return false;
            caller = checkPid > 0 && checkPid < MaxProcesses ? Procs[checkPid] : null;
            if (timeoutMs == 0)
            {
                // A poll checks and collects atomically. It never claims
                // the waiter slot of a process that is still running.
                if (caller?.KillReq == true)
                {
                    if (!forwardKill) return false;
                    process.KillReq = true;
                }
                if (process.State != PState.Zombie) return false;
                output = process.OutputBuffer;
                exitCode = process.ExitCode;
                Procs[pid] = null;
                return true;
            }
            process.WaitActive = true;
            process.IsWaited = true;
        }

        try
        {
            long start = Environment.TickCount64;
            int delay = 1;
            while (true)
            {
                // Poll the original object, never a new occupant of the same PID.
                if (process.ParentPid != parentPid) return false;
                if (caller?.KillReq == true)
                {
                    if (!forwardKill) return false;
                    process.KillReq = true;
                }
                if (process.State == PState.Zombie)
                {
                    using (LockTable())
                    {
                        if (Procs[pid] != process || process.ParentPid != parentPid) return false;
                        output = process.OutputBuffer;
                        exitCode = process.ExitCode;
                        Procs[pid] = null;
                        return true;
                    }
                }
                if (timeoutMs >= 0)
                {
                    long left = timeoutMs - (Environment.TickCount64 - start);
                    if (left <= 0) return false;
                    delay = (int)Math.Min(delay, left);
                }
                Thread.Sleep(delay);
                delay = Math.Min(16, delay * 2);
            }
        }
        finally
        {
            using (LockTable())
            {
                process.WaitActive = false;
                process.IsWaited = false;
                if (process.ParentPid == KernelPid && process.State == PState.Zombie)
                    reapPending = true;
            }
        }
    }
}
