// Dd.cs — dd command: convert and copy a file with block cache integration
using System;
using System.Text;
using Cosmos.Kernel.HAL.Vfs;
using Cosmos.Kernel.System.Vfs;
using Novellium.IO;
using Novellium.IO.Cache;
using Novellium.Process;

namespace Novellium.Commands;

public static class Dd
{
    private static readonly Random Rnd = new(42);

    public static void Run(int pid, string[] args)
    {
        string? inFile = null;
        string? outFile = null;
        long blockSize = 512;
        long count = long.MaxValue;

        for (int i = 1; i < args.Length; i++)
        {
            string a = args[i];
            if (a.StartsWith("if=")) inFile = a[3..];
            else if (a.StartsWith("of=")) outFile = a[3..];
            else if (a.StartsWith("bs=")) blockSize = ParseSize(a[3..]);
            else if (a.StartsWith("count=")) count = ParseSize(a[6..]);
            else if (a is "-h" or "--help")
            {
                Help();
                return;
            }
        }

        if (string.IsNullOrEmpty(inFile) && string.IsNullOrEmpty(outFile))
        {
            Help();
            PManager.Exit(pid, ExitStatus.Failure);
            return;
        }

        bool random = inFile is "/dev/urandom" or "urandom";
        bool generated = random || inFile is "/dev/zero" or "zero";
        if (blockSize <= 0 || count < 0 || (count != long.MaxValue && count > long.MaxValue / blockSize))
        {
            Output.WriteLine("dd: invalid size or count", ConsoleColor.Red);
            PManager.Exit(pid, ExitStatus.Failure);
            return;
        }
        long limit = count == long.MaxValue ? (generated ? blockSize : long.MaxValue) : blockSize * count;
        long bytesToWrite = 0;
        bool Copy(IVfsFileHandle? output)
        {
            var decoder = output == null ? Encoding.UTF8.GetDecoder() : null;
            char[] chars = output == null ? new char[Encoding.UTF8.GetMaxCharCount(4096)] : Array.Empty<char>();
            bool Send(byte[] buffer, int n, bool last)
            {
                if (PManager.IsKillReq(pid)) return false;
                if (output != null)
                {
                    if (output.Write(buffer.AsSpan(0, n)) != n) return false;
                }
                else
                {
                    int used = decoder!.GetChars(buffer, 0, n, chars, 0, last);
                    Output.Write(new string(chars, 0, used));
                }
                bytesToWrite += n;
                return true;
            }

            if (!generated && !string.IsNullOrEmpty(inFile))
            {
                return VfsCacheEngine.Read(CManager.ResolvePath(inFile), pages =>
                {
                    long end = Math.Min(limit, pages.Length);
                    for (long i = 0; bytesToWrite < end; i++)
                    {
                        int n = pages.Load(i);
                        if (n <= 0) return false;
                        n = (int)Math.Min(n, end - bytesToWrite);
                        if (!Send(pages.Buffer, n, bytesToWrite + n == end)) return false;
                    }
                    return true;
                });
            }

            byte[] data = new byte[4096];
            byte[]? stdin = generated ? null : Encoding.UTF8.GetBytes(Output.GetStdin());
            long total = stdin == null ? limit : Math.Min(limit, stdin.Length);
            while (bytesToWrite < total)
            {
                int n = (int)Math.Min(data.Length, total - bytesToWrite);
                if (random) Rnd.NextBytes(data);
                if (stdin != null) stdin.AsSpan((int)bytesToWrite, n).CopyTo(data);
                if (!Send(data, n, bytesToWrite + n == total)) return false;
            }
            return true;
        }

        bool stdout = string.IsNullOrEmpty(outFile);
        if (!(stdout ? Copy(null) : VfsIO.Replace(CManager.ResolvePath(outFile!), Copy)))
        {
            Output.WriteLine("dd: copy failed", ConsoleColor.Red);
            PManager.Exit(pid, ExitStatus.Failure);
            return;
        }
        if (stdout) Output.WriteLine();
        long recordsIn = bytesToWrite / blockSize;
        int partial = bytesToWrite % blockSize == 0 ? 0 : 1;

        // Print dd summary stats
        Output.WriteLine($"{recordsIn}+{partial} records in", ConsoleColor.Gray);
        Output.WriteLine($"{recordsIn}+{partial} records out", ConsoleColor.Gray);
        Output.Write($"{bytesToWrite} bytes ", ConsoleColor.Gray);
        Output.Write($"({FmtBytes(bytesToWrite)})", ConsoleColor.Green);
        Output.WriteLine(" copied", ConsoleColor.Gray);
    }

    private static long ParseSize(string s)
    {
        s = s.Trim().ToUpperInvariant();
        long multiplier = 1;

        if (s.EndsWith("GI")) { multiplier = 1024L * 1024 * 1024; s = s[..^2]; }
        else if (s.EndsWith("G")) { multiplier = 1024L * 1024 * 1024; s = s[..^1]; }
        else if (s.EndsWith("MI")) { multiplier = 1024L * 1024; s = s[..^2]; }
        else if (s.EndsWith("M")) { multiplier = 1024L * 1024; s = s[..^1]; }
        else if (s.EndsWith("KI")) { multiplier = 1024L; s = s[..^2]; }
        else if (s.EndsWith("K")) { multiplier = 1024L; s = s[..^1]; }
        else if (s.EndsWith("B")) { multiplier = 1L; s = s[..^1]; }

        return long.TryParse(s, out long val) && val >= 0 && val <= long.MaxValue / multiplier ? val * multiplier : -1;
    }

    private static string FmtBytes(long b)
    {
        if (b >= 1024L * 1024 * 1024) return $"{b / (1024L * 1024 * 1024)} GiB";
        if (b >= 1024L * 1024) return $"{b / (1024L * 1024)} MiB";
        if (b >= 1024L) return $"{b / 1024L} KiB";
        return $"{b} B";
    }

    public static void Help()
    {
        Output.WriteLine("Usage: dd [if=FILE] [of=FILE] [bs=BYTES] [count=N]", ConsoleColor.White);
        Output.WriteLine("Copy a file, converting and formatting according to the operands.", ConsoleColor.Gray);
        Output.WriteLine();
        Output.WriteLine("Operands:", ConsoleColor.White);
        Output.WriteLine("  Specify at least one of if= or of=.", ConsoleColor.Gray);
        Output.WriteLine("  if=FILE    read from FILE instead of standard input (e.g. /dev/urandom, /dev/zero)", ConsoleColor.Gray);
        Output.WriteLine("  of=FILE    write to FILE instead of standard output", ConsoleColor.Gray);
        Output.WriteLine("  bs=BYTES   read and write up to BYTES bytes at a time (default: 512)", ConsoleColor.Gray);
        Output.WriteLine("  count=N    copy only N input blocks", ConsoleColor.Gray);
        Output.WriteLine("  -h, --help display this help and exit", ConsoleColor.Gray);
    }
}
