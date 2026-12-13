// Test.cs — test command: execute internal system and command test suites
using System;
using Novellium.IO;
using Novellium.Tests;
using Novellium.Process;

namespace Novellium.Commands;

public static class Test
{
    public static void Run(int pid, string[] args)
    {
        int seed = 0, rounds = 0;
        if (args.Length != 1)
        {
            int value = 0;
            bool valid = args.Length == 3 && int.TryParse(args[2], out value) && value > 0;
            if (valid && args[1] == "shuffle") seed = value;
            else if (valid && args[1] == "stress" && value <= 100) rounds = value;
            else
            {
                Help();
                PManager.Exit(pid, ExitStatus.Usage);
                return;
            }
        }
        if (!MainTest.Run(seed, rounds)) PManager.Exit(pid, ExitStatus.Failure);
    }

    public static void Help()
    {
        Output.WriteLine("Usage: test [shuffle <seed> | stress <rounds>]", ConsoleColor.White);
        Output.WriteLine("Run in the foreground. With no arguments, use fixed regression order.", ConsoleColor.Gray);
        Output.WriteLine();
        Output.WriteLine("  shuffle <seed>    reorder independent groups (1..2147483647)", ConsoleColor.Gray);
        Output.WriteLine("  stress <rounds>   process, cache and Ext2 load (1..100 rounds)", ConsoleColor.Gray);
        Output.WriteLine("Options:", ConsoleColor.White);
        Output.WriteLine("  -h, --help    display this help and exit", ConsoleColor.Gray);
    }
}
