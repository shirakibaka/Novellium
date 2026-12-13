// JManager.cs — Shell background job manager for novsh
using System.Collections.Generic;
using Novellium.IO;
using Novellium.Process;

namespace Novellium.Commands;

public static class JManager
{
    private struct Job { public int Id, Pid; public string Name; public bool IsWaited; }

    private static readonly object Lock = new();
    private static readonly List<Job> Jobs = new();
    private static int NextId = 1;

    public static void Init()
    {
        lock (Lock) { Jobs.Clear(); NextId = 1; }
    }

    public static void Add(int pid, string name)
    {
        int id;
        lock (Lock)
        {
            id = NextId++;
            Jobs.Add(new Job { Id = id, Pid = pid, Name = name, IsWaited = false });
        }
        Output.WriteLine($"[{id}] {pid} started");
    }

    internal static int FindPid(int parentPid, string name)
    {
        List<Job> snapshot;
        lock (Lock) snapshot = new(Jobs);
        foreach (Job job in snapshot)
            if (job.Name == name && PManager.GetParentPid(job.Pid) == parentPid) return job.Pid;
        return -1;
    }

    public static bool SetWaited(int pid, bool waited)
    {
        lock (Lock)
        {
            for (int i = 0; i < Jobs.Count; i++)
            {
                if (Jobs[i].Pid == pid)
                {
                    Job j = Jobs[i];
                    j.IsWaited = waited;
                    Jobs[i] = j;
                    return true;
                }
            }
            return false;
        }
    }

    public static bool Remove(int pid, out int id)
    {
        lock (Lock)
        {
            for (int i = 0; i < Jobs.Count; i++)
            {
                if (Jobs[i].Pid == pid)
                {
                    id = Jobs[i].Id;
                    Jobs.RemoveAt(i);
                    return true;
                }
            }
            id = 0;
            return false;
        }
    }

    internal readonly record struct Completion(int Id, int Pid, int Code)
    {
        internal string Message => $"[{Id}] {Pid} done ({Code})";
    }

    internal readonly record struct Snapshot(int Id, int Pid, PState State, string Name);

    internal static List<Completion>? CollectFinished(int parentPid)
    {
        List<Job> snap;
        lock (Lock) snap = new(Jobs);

        List<Completion>? done = null;
        foreach (Job j in snap)
        {
            if (j.IsWaited) continue;

            PInfo? p = PManager.Get(j.Pid);
            if (p == null)
            {
                Remove(j.Pid, out _);
                continue;
            }

            if (p.ParentPid != parentPid || p.State != PState.Zombie) continue;
            if (!PManager.Reap(parentPid, j.Pid, out int code, keepStatus: true)) continue;

            done ??= new();
            done.Add(new Completion(j.Id, j.Pid, code));
            Remove(j.Pid, out _);
        }

        return done;
    }

    public static int Update(int parentPid, bool separateFromPrompt = false)
    {
        var done = CollectFinished(parentPid);
        if (done == null) return 0;
        if (separateFromPrompt) Output.WriteLine();
        foreach (var item in done)
            Output.WriteLine(item.Message);
        return done.Count;
    }

    internal static List<Snapshot> GetSnapshot(int parentPid)
    {
        List<Job> snap;
        lock (Lock) snap = new(Jobs);

        List<Snapshot> result = new();
        foreach (Job job in snap)
        {
            PInfo? process = PManager.Get(job.Pid);
            if (process != null && process.ParentPid == parentPid)
                result.Add(new Snapshot(job.Id, job.Pid, process.State, job.Name));
        }
        return result;
    }
}
