// Grep.cs — grep command: print lines matching a pattern
using System;
using System.Collections.Generic;
using Novellium.IO;
using Novellium.Process;

namespace Novellium.Commands;

public static class Grep
{
    public static void Run(int pid, string[] args)
    {
        bool ignoreCase = false;
        bool invert = false;
        bool lineNum = false;
        string? pattern = null;
        var files = new List<string>();

        for (int i = 1; i < args.Length; i++)
        {
            string a = args[i];
            if (a is "-i" or "--ignore-case") ignoreCase = true;
            else if (a is "-v" or "--invert-match") invert = true;
            else if (a is "-n" or "--line-number") lineNum = true;
            else if (a.StartsWith('-') && a.Length > 1)
            {
                Output.WriteErrorLine($"grep: invalid option -- '{a}'");
                Output.WriteErrorLine("Try 'grep --help' for more information.", ConsoleColor.Gray);
                PManager.Exit(pid, ExitStatus.Failure);
                return;
            }
            else if (pattern == null) pattern = a;
            else files.Add(a);
        }

        if (pattern == null)
        {
            Output.WriteErrorLine("usage: grep [OPTION]... PATTERN [FILE]...", ConsoleColor.Yellow);
            Output.WriteErrorLine("Try 'grep --help' for more information.", ConsoleColor.Gray);
            PManager.Exit(pid, ExitStatus.Failure);
            return;
        }

        StringComparison comp = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        if (files.Count == 0 || (files.Count == 1 && files[0] == "-"))
        {
            if (DescriptorTable.Current?.InputPipe is { } pipe)
            {
                int number = 0;
                bool matched = false;
                PipeText.Lines(pipe, line =>
                {
                    number++;
                    if (line.Contains(pattern, comp) != invert)
                    {
                        matched = true;
                        Output.WriteLine(lineNum ? $"{number}:{line}" : line);
                    }
                    return !Output.PipeStopped;
                });
                if (!matched) PManager.Exit(pid, ExitStatus.Failure);
                return;
            }
            string stdin = Output.GetStdin();
            if (!ProcessText(stdin, pattern, comp, invert, lineNum, prefix: null)) PManager.Exit(pid, ExitStatus.Failure);
            return;
        }

        bool found = false;
        bool showPrefix = files.Count > 1;
        foreach (string f in files)
        {
            if (Output.PipeStopped) break;
            string path = CManager.ResolvePath(f);
            if (!Cosmos.Kernel.System.Vfs.VfsManager.TryStat(path, out var st) || st.IsDirectory)
            {
                Output.WriteErrorLine($"grep: '{f}': No such file or directory");
                PManager.Exit(pid, ExitStatus.Failure);
                return;
            }
            int number = 0;
            if (!FileText.Lines(path, int.MaxValue, line =>
            {
                number++;
                if (line.Contains(pattern, comp) == invert) return;
                found = true;
                string prefix = showPrefix ? f + ":" : "";
                Output.WriteLine(prefix + (lineNum ? number + ":" : "") + line);
            }))
            {
                Output.WriteErrorLine($"grep: read failed: {f}");
                PManager.Exit(pid, ExitStatus.Failure);
                return;
            }
        }
        if (!found) PManager.Exit(pid, ExitStatus.Failure);
    }

    private static bool ProcessText(string text, string pattern, StringComparison comp, bool invert, bool lineNum, string? prefix)
    {
        if (string.IsNullOrEmpty(text)) return false;
        bool found = false;
        string[] lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].TrimEnd('\r');
            if (i == lines.Length - 1 && string.IsNullOrEmpty(line)) break;

            bool matches = line.Contains(pattern, comp);
            if (invert) matches = !matches;

            if (matches)
            {
                found = true;
                string pref = prefix != null ? $"{prefix}:" : "";
                string numStr = lineNum ? $"{i + 1}:" : "";
                Output.WriteLine($"{pref}{numStr}{line}");
            }
        }
        return found;
    }

    public static void Help()
    {
        Output.WriteLine("Usage: grep [OPTION]... PATTERN [FILE]...", ConsoleColor.White);
        Output.WriteLine("Search for PATTERN in each FILE or standard input.", ConsoleColor.Gray);
        Output.WriteLine();
        Output.WriteLine("Options:", ConsoleColor.White);
        Output.WriteLine("  -i, --ignore-case   ignore case distinctions", ConsoleColor.Gray);
        Output.WriteLine("  -v, --invert-match  select non-matching lines", ConsoleColor.Gray);
        Output.WriteLine("  -n, --line-number   print line number with output lines", ConsoleColor.Gray);
        Output.WriteLine("  -h, --help          display this help and exit", ConsoleColor.Gray);
    }
}
