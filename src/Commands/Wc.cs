// Wc.cs — wc command: print line, word, and byte counts
using System;
using System.Collections.Generic;
using System.Text;
using Novellium.IO;
using Novellium.Process;

namespace Novellium.Commands;

public static class Wc
{
    public static void Run(int pid, string[] args)
    {
        bool linesOnly = false, wordsOnly = false, bytesOnly = false;
        var files = new List<string>();

        for (int i = 1; i < args.Length; i++)
        {
            string a = args[i];
            if (a == "-l") linesOnly = true;
            else if (a == "-w") wordsOnly = true;
            else if (a == "-c") bytesOnly = true;
            else if (a.StartsWith('-') && a.Length > 1)
            {
                Output.WriteLine($"wc: invalid option -- '{a}'", ConsoleColor.Red);
                Output.WriteLine("Try 'wc --help' for more information.", ConsoleColor.Gray);
                PManager.Exit(pid, ExitStatus.Failure);
                return;
            }
            else files.Add(a);
        }

        if (!linesOnly && !wordsOnly && !bytesOnly)
        {
            linesOnly = wordsOnly = bytesOnly = true;
        }

        if (files.Count == 0 || (files.Count == 1 && files[0] == "-"))
        {
            if (TextPipe.Input is { } pipe)
            {
                var totals = new Counts();
                long bytes = 0;
                var encoder = Encoding.UTF8.GetEncoder();
                byte[] buffer = new byte[Encoding.UTF8.GetMaxByteCount(8192)];
                pipe.Consume = chunk =>
                {
                    totals.Add(chunk);
                    bytes += encoder.GetBytes(chunk.AsSpan(), buffer, false);
                };
                pipe.Finish = () =>
                {
                    bytes += encoder.GetBytes(ReadOnlySpan<char>.Empty, buffer, true);
                    PrintCounts(totals.Lines, totals.Words, bytes, null, linesOnly, wordsOnly, bytesOnly);
                };
            }
            else CountAndPrint(Output.GetStdin(), label: null, linesOnly, wordsOnly, bytesOnly);
            return;
        }

        long totLines = 0, totWords = 0, totBytes = 0;
        foreach (string f in files)
        {
            string path = CManager.ResolvePath(f);
            if (!Cosmos.Kernel.System.Vfs.VfsManager.TryStat(path, out var st) || st.IsDirectory)
            {
                Output.WriteLine($"wc: '{f}': No such file or directory", ConsoleColor.Red);
                PManager.Exit(pid, ExitStatus.Failure);
                return;
            }
            long b = (long)st.Size;
            var counts = new Counts();
            if ((linesOnly || wordsOnly) && !FileText.Chunks(path, counts.Add))
            {
                Output.WriteLine($"wc: read failed: {f}", ConsoleColor.Red);
                PManager.Exit(pid, ExitStatus.Failure);
                return;
            }
            long l = counts.Lines, w = counts.Words;
            totLines += l; totWords += w; totBytes += b;
            PrintCounts(l, w, b, f, linesOnly, wordsOnly, bytesOnly);
        }

        if (files.Count > 1)
        {
            PrintCounts(totLines, totWords, totBytes, "total", linesOnly, wordsOnly, bytesOnly);
        }
    }

    private sealed class Counts
    {
        private bool inWord, partial;
        private long breaks;
        public long Lines => breaks + (partial ? 1 : 0);
        public long Words { get; private set; }

        public void Add(string chunk)
        {
            foreach (char c in chunk)
            {
                partial = c != '\n';
                if (!partial) breaks++;
                bool word = !char.IsWhiteSpace(c);
                if (word && !inWord) Words++;
                inWord = word;
            }
        }
    }

    private static void CountAndPrint(string text, string? label, bool l, bool w, bool b)
    {
        var counts = new Counts();
        counts.Add(text);
        PrintCounts(counts.Lines, counts.Words, Encoding.UTF8.GetByteCount(text), label, l, w, b);
    }

    private static void PrintCounts(long lines, long words, long bytes, string? label, bool showL, bool showW, bool showB)
    {
        StringBuilder sb = new();
        if (showL) sb.Append($"{lines,8} ");
        if (showW) sb.Append($"{words,8} ");
        if (showB) sb.Append($"{bytes,8} ");
        if (label != null) sb.Append(label);
        Output.WriteLine(sb.ToString());
    }

    public static void Help()
    {
        Output.WriteLine("Usage: wc [OPTION]... [FILE]...", ConsoleColor.White);
        Output.WriteLine("Print newline, word, and byte counts for each FILE.", ConsoleColor.Gray);
        Output.WriteLine();
        Output.WriteLine("Options:", ConsoleColor.White);
        Output.WriteLine("  -l           print the newline counts", ConsoleColor.Gray);
        Output.WriteLine("  -w           print the word counts", ConsoleColor.Gray);
        Output.WriteLine("  -c           print the byte counts", ConsoleColor.Gray);
        Output.WriteLine("  -h, --help   display this help and exit", ConsoleColor.Gray);
    }
}
