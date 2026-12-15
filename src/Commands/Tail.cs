// Tail.cs — tail command: output the last part of files
using System;
using System.Collections.Generic;
using Novellium.IO;
using Novellium.Process;

namespace Novellium.Commands;

public static class Tail
{
    public static void Run(int pid, string[] args)
    {
        int count = 10;
        var files = new List<string>();

        for (int i = 1; i < args.Length; i++)
        {
            string a = args[i];
            if (a == "-n" && i + 1 < args.Length && int.TryParse(args[i + 1], out int parsed))
            {
                count = parsed;
                i++;
            }
            else if (a.StartsWith("-n") && int.TryParse(a[2..], out parsed)) count = parsed;
            else if (a.StartsWith('-') && a.Length > 1 && int.TryParse(a[1..], out parsed)) count = parsed;
            else if (a.StartsWith('-') && a.Length > 1)
            {
                Output.WriteErrorLine($"tail: invalid option -- '{a}'");
                Output.WriteErrorLine("Try 'tail --help' for more information.", ConsoleColor.Gray);
                PManager.Exit(pid, ExitStatus.Failure);
                return;
            }
            else files.Add(a);
        }

        if (files.Count == 0 || (files.Count == 1 && files[0] == "-"))
        {
            if (DescriptorTable.Current?.InputPipe is { } pipe)
            {
                if (count <= 0) return;
                var recent = new Queue<string>();
                PipeText.Lines(pipe, line =>
                {
                    if (recent.Count == count) recent.Dequeue();
                    recent.Enqueue(line);
                    return true;
                });
                foreach (string line in recent) Output.WriteLine(line);
            }
            else PrintTail(Output.GetStdin(), count);
            return;
        }

        foreach (string f in files)
        {
            if (Output.PipeStopped) break;
            string path = CManager.ResolvePath(f);
            if (!Cosmos.Kernel.System.Vfs.VfsManager.TryStat(path, out var st) || st.IsDirectory)
            {
                Output.WriteErrorLine($"tail: '{f}': No such file or directory");
                PManager.Exit(pid, ExitStatus.Failure);
                return;
            }
            if (files.Count > 1) Output.WriteLine($"==> {f} <==");
            if (!FileText.Lines(path, count, line => Output.WriteLine(line), tail: true))
            {
                Output.WriteErrorLine($"tail: read failed: {f}");
                PManager.Exit(pid, ExitStatus.Failure);
                return;
            }
        }
    }

    private static void PrintTail(string text, int count)
    {
        if (string.IsNullOrEmpty(text)) return;
        string[] raw = text.Split('\n');
        var lines = new List<string>();
        for (int i = 0; i < raw.Length; i++)
        {
            string line = raw[i].TrimEnd('\r');
            if (i == raw.Length - 1 && string.IsNullOrEmpty(line)) break;
            lines.Add(line);
        }

        int start = Math.Max(0, lines.Count - count);
        for (int i = start; i < lines.Count; i++)
        {
            Output.WriteLine(lines[i]);
        }
    }

    public static void Help()
    {
        Output.WriteLine("Usage: tail [OPTION]... [FILE]...", ConsoleColor.White);
        Output.WriteLine("Print the last 10 lines of each FILE to standard output.", ConsoleColor.Gray);
        Output.WriteLine();
        Output.WriteLine("Options:", ConsoleColor.White);
        Output.WriteLine("  -n NUM       output the last NUM lines instead of 10", ConsoleColor.Gray);
        Output.WriteLine("  -h, --help   display this help and exit", ConsoleColor.Gray);
    }
}
