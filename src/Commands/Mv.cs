// Mv.cs — mv command: move (rename) files and directories
using System;
using System.Collections.Generic;
using Cosmos.Kernel.HAL.Vfs;
using Cosmos.Kernel.System.Vfs;
using Novellium.IO;
using Novellium.IO.Cache;
using Novellium.Process;

namespace Novellium.Commands;

public static class Mv
{
    public static void Run(int pid, string[] args)
    {
        bool verbose = false;
        var sources = new List<string>();
        string target = string.Empty;

        for (int i = 1; i < args.Length; i++)
        {
            string a = args[i];
            if (a.StartsWith("--"))
            {
                if (a == "--verbose") verbose = true;
                else if (a != "--force")
                {
                    Output.WriteLine($"mv: unrecognized option '{a}'", ConsoleColor.Red);
                    Output.WriteLine("Try 'mv --help' for more information.", ConsoleColor.Gray);
                    PManager.Exit(pid, ExitStatus.Failure);
                    return;
                }
            }
            else if (a.StartsWith('-') && a.Length > 1)
            {
                for (int j = 1; j < a.Length; j++)
                {
                    char c = a[j];
                    if (c == 'v') verbose = true;
                    else if (c != 'f')
                    {
                        Output.WriteLine($"mv: invalid option -- '{c}'", ConsoleColor.Red);
                        Output.WriteLine("Try 'mv --help' for more information.", ConsoleColor.Gray);
                        PManager.Exit(pid, ExitStatus.Failure);
                        return;
                    }
                }
            }
            else
            {
                sources.Add(a);
            }
        }

        if (sources.Count < 2)
        {
            Output.WriteLine("usage: mv [OPTION]... SOURCE... DEST", ConsoleColor.Yellow);
            Output.WriteLine("Try 'mv --help' for more information.", ConsoleColor.Gray);
            PManager.Exit(pid, ExitStatus.Failure);
            return;
        }

        target = sources[^1];
        sources.RemoveAt(sources.Count - 1);

        string targetPath = CManager.ResolvePath(target);
        bool targetIsDir = VfsManager.TryStat(targetPath, out VfsStat targetStat) && targetStat.IsDirectory;

        if (sources.Count > 1 && !targetIsDir)
        {
            Output.WriteLine($"mv: target '{target}' is not a directory", ConsoleColor.Red);
            PManager.Exit(pid, ExitStatus.Failure);
            return;
        }

        bool hasError = false;
        foreach (string src in sources)
        {
            string srcPath = CManager.ResolvePath(src);
            if (!VfsManager.TryStat(srcPath, out _))
            {
                Output.WriteLine($"mv: cannot stat '{src}': No such file or directory", ConsoleColor.Red);
                hasError = true;
                continue;
            }

            string destPath = targetPath;
            if (targetIsDir)
            {
                string name = GetFileName(srcPath);
                destPath = targetPath == "/" ? "/" + name : targetPath + "/" + name;
            }

            if (!MoveItem(srcPath, destPath, verbose)) hasError = true;
        }

        if (hasError) PManager.Exit(pid, ExitStatus.Failure);
    }

    private static bool MoveItem(string srcPath, string destPath, bool verbose)
    {
        if (srcPath == destPath) return true;

        lock (VfsCacheEngine.FileAccessLock)
        {
            if (VfsManager.TryStat(srcPath, out var srcStat) && srcStat.IsDirectory)
            {
                VfsCacheEngine.Clear();
            }
            else
            {
                VfsCacheEngine.Invalidate(srcPath);
                VfsCacheEngine.Invalidate(destPath);
            }

            if (VfsManager.TryRename(srcPath, destPath))
            {
                if (verbose) Output.WriteLine($"renamed '{srcPath}' -> '{destPath}'", ConsoleColor.Gray);
                return true;
            }
        }

        Output.WriteLine($"mv: cannot move '{srcPath}' to '{destPath}': Operation failed", ConsoleColor.Red);
        return false;
    }

    private static string GetFileName(string path)
    {
        int slash = path.LastIndexOf('/');
        return (slash >= 0 && slash < path.Length - 1) ? path[(slash + 1)..] : path;
    }

    public static void Help()
    {
        Output.WriteLine("Usage: mv [OPTION]... SOURCE... DEST", ConsoleColor.White);
        Output.WriteLine("Rename SOURCE to DEST, or move SOURCE(s) to DIRECTORY.", ConsoleColor.Gray);
        Output.WriteLine();
        Output.WriteLine("Options:", ConsoleColor.White);
        Output.WriteLine("  -f, --force     do not prompt before overwriting", ConsoleColor.Gray);
        Output.WriteLine("  -v, --verbose   explain what is being done", ConsoleColor.Gray);
        Output.WriteLine("  -h, --help      display this help and exit", ConsoleColor.Gray);
    }
}
