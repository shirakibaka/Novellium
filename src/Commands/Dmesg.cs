// Dmesg.cs — dmesg command: inspect and control the syslog ring buffer
using System;
using System.Collections.Generic;
using Novellium.IO;
using Novellium.Process;
using Novellium.Services;

namespace Novellium.Commands;

public static class Dmesg
{
    private const int LevelWidth = 6;

    public static void Run(int pid, string[] args)
    {
        bool clear = false;
        for (int i = 1; i < args.Length; i++)
        {
            string a = args[i];
            if (a is "-c" or "--clear") clear = true;
            else
            {
                Output.WriteLine($"dmesg: invalid option '{a}'", ConsoleColor.Red);
                Output.WriteLine("Try 'dmesg --help' for more information.", ConsoleColor.Gray);
                PManager.Exit(pid, ExitStatus.Failure);
                return;
            }
        }

        long dropped = Syslogd.DroppedEntries;
        if (dropped > 0) Output.WriteLine($"syslogd: {dropped} disk queue entries dropped since boot", ConsoleColor.Yellow);
        IReadOnlyList<LogEntry> logs = Syslogd.GetRecentLogs(clear);
        if (logs.Count == 0)
        {
            Output.WriteLine("dmesg: log buffer is empty", ConsoleColor.DarkGray);
        }
        else
        {
            int facilityWidth = 0;
            foreach (var log in logs)
                facilityWidth = Math.Max(facilityWidth, log.Facility.Length);

            foreach (var log in logs)
            {
                string time = $"[{log.Timestamp.Year:D4}-{log.Timestamp.Month:D2}-{log.Timestamp.Day:D2} {log.Timestamp.Hour:D2}:{log.Timestamp.Minute:D2}:{log.Timestamp.Second:D2}]";
                Output.Write(time + " ", ConsoleColor.DarkGray);

                var (col, tag) = log.Level switch
                {
                    LogLevel.Ok => (ConsoleColor.Green, "OK"),
                    LogLevel.Info => (ConsoleColor.Cyan, "INFO"),
                    LogLevel.Warning => (ConsoleColor.Yellow, "WARN"),
                    LogLevel.Error => (ConsoleColor.Red, "ERROR"),
                    LogLevel.Debug => (ConsoleColor.Magenta, "DEBUG"),
                    _ => (ConsoleColor.White, "LOG")
                };

                int leftPadding = (LevelWidth - tag.Length) / 2;
                string centeredTag = tag.PadLeft(tag.Length + leftPadding).PadRight(LevelWidth);
                Output.Write($"[{centeredTag}] ", col);
                Output.Write($"[{log.Facility.PadRight(facilityWidth)}] ", ConsoleColor.Gray);
                Output.WriteLine(log.Message, ConsoleColor.White);
            }
        }

        if (clear)
        {
            Output.WriteLine("dmesg: log buffer cleared", ConsoleColor.Yellow);
        }
    }

    public static void Help()
    {
        Output.WriteLine("Usage: dmesg [-c|--clear]", ConsoleColor.White);
        Output.WriteLine("Print the in-memory syslog ring and report dropped disk queue entries.", ConsoleColor.Gray);
        Output.WriteLine();
        Output.WriteLine("Options:", ConsoleColor.White);
        Output.WriteLine("  -c, --clear   read and clear the ring without deleting /var/log/syslog", ConsoleColor.Gray);
        Output.WriteLine("  -h, --help    display this help and exit", ConsoleColor.Gray);
    }
}
