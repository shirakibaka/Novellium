// Jobs.cs — jobs command: list active background jobs
using System;
using System.Collections.Generic;
using Novellium.IO;
using Novellium.Tui;

namespace Novellium.Commands;

public static class Jobs
{
    public static void Run(int pid, string[] args)
    {
        var jobs = JManager.GetSnapshot(pid);
        if (jobs.Count == 0) return;
        if (Output.HasPlainOutput)
        {
            foreach (var job in jobs)
                Output.WriteLine($"[{job.Id}] {job.Pid} {job.State} {job.Name}");
            return;
        }

        Column[] columns = Columns(jobs);
        Output.WriteLine(Table.Header(columns), Theme.Foreground(UiRole.Heading));
        foreach (var job in jobs)
            Output.WriteLine(Row(columns, job));
    }

    public static void Help()
    {
        Output.WriteLine("Usage: jobs", ConsoleColor.White);
        Output.WriteLine("Display status of jobs in the current active session.", ConsoleColor.Gray);
        Output.WriteLine();
        Output.WriteLine("Options:", ConsoleColor.White);
        Output.WriteLine("  -h, --help    display this help and exit", ConsoleColor.Gray);
    }

    internal static Column[] Columns(List<JManager.Snapshot> jobs)
    {
        int idWidth = 2;
        int pidWidth = 3;
        foreach (var job in jobs)
        {
            idWidth = Math.Max(idWidth, job.Id.ToString().Length);
            pidWidth = Math.Max(pidWidth, job.Pid.ToString().Length);
        }
        return [new("ID", idWidth, ColumnAlignment.Right), new("PID", pidWidth, ColumnAlignment.Right),
            new("STATE", 7), new("COMMAND")];
    }

    internal static string Row(Column[] columns, JManager.Snapshot job) =>
        Table.Row(columns, job.Id.ToString(), job.Pid.ToString(), job.State.ToString(), job.Name);
}
