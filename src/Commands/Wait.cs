// Wait.cs — wait command: wait for background process completion
using System;
using Novellium.IO;
using Novellium.Process;

namespace Novellium.Commands;

public static class Wait
{
    public static void Run(int pid, string[] args)
    {
        PInfo? caller = PManager.Get(pid);
        if (caller == null) return;
        caller.BuiltinStatus = ExitStatus.Failure;

        if (args.Length != 2)
        {
            Output.WriteLine("usage: wait <pid>", ConsoleColor.Yellow);
            Output.WriteLine("Try 'wait --help' for more information.", ConsoleColor.Gray);
            return;
        }

        if (!int.TryParse(args[1], out int targetPid) || targetPid <= 0)
        {
            Output.WriteLine("wait: invalid pid", ConsoleColor.Red);
            return;
        }

        if (targetPid == pid)
        {
            Output.WriteLine("wait: cannot wait for itself", ConsoleColor.Red);
            return;
        }

        JManager.SetWaited(targetPid, true);

        try
        {
            if (!PManager.Wait(pid, targetPid, out int exitCode))
            {
                if (PManager.IsKillReq(pid)) return;
                Output.WriteLine($"wait: process {targetPid} not found", ConsoleColor.Red);
                return;
            }

            JManager.Remove(targetPid, out _);
            Output.WriteLine($"wait: process {targetPid} exited with {exitCode}");
            caller.BuiltinStatus = exitCode;
        }
        finally
        {
            JManager.SetWaited(targetPid, false);
        }
    }

    public static void Help()
    {
        Output.WriteLine("Usage: wait <pid>", ConsoleColor.White);
        Output.WriteLine("Collect one child exit status and return it to the shell.", ConsoleColor.Gray);
        Output.WriteLine();
        Output.WriteLine("Arguments:", ConsoleColor.White);
        Output.WriteLine("  <pid>         child PID, not a job number. Each status is collected once.", ConsoleColor.Gray);
        Output.WriteLine();
        Output.WriteLine("Options:", ConsoleColor.White);
        Output.WriteLine("  -h, --help    display this help and exit", ConsoleColor.Gray);
    }
}
