// Ps.cs — ps command: report a snapshot of active processes
using System;
using Novellium.IO;
using Novellium.Process;
using Novellium.Tui;

namespace Novellium.Commands;

public static class Ps
{
    private static readonly Column[] Columns =
    [
        new("PID", 5, ColumnAlignment.Right), new("PPID", 5, ColumnAlignment.Right),
        new("THREAD", 14, ColumnAlignment.Right), new("STATE", 10),
        new("EXIT", 11, ColumnAlignment.Right), new("NAME")
    ];

    public static void Run(int pid, string[] args)
    {
        var processes = PManager.GetSnapshot();
        bool plain = Output.HasPlainOutput;
        if (plain)
            Output.WriteLine($"{"PID",-6}{"PPID",-6}{"THREAD",-8}{"STATE",-12}{"EXIT",-7}NAME");
        else
            Output.WriteLine(Table.Header(Columns), Theme.Foreground(UiRole.Heading));

        foreach (var process in processes)
        {
            string thread = process.ThreadId is int id ? $"TID:{id}" : "-";
            Output.WriteLine(plain
                ? $"{process.Pid,-6}{process.ParentPid,-6}{thread,-8}{process.State,-12}{process.ExitCode,-7}{process.Name}"
                : Table.Row(Columns, process.Pid.ToString(), process.ParentPid.ToString(), thread,
                    process.State.ToString(), process.ExitCode.ToString(), process.Name));
        }
    }

    public static void Help()
    {
        Output.WriteLine("Usage: ps", ConsoleColor.White);
        Output.WriteLine("Report a snapshot of the current processes.", ConsoleColor.Gray);
        Output.WriteLine();
        Output.WriteLine("Options:", ConsoleColor.White);
        Output.WriteLine("  -h, --help    display this help and exit", ConsoleColor.Gray);
    }
}