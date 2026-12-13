// Cp.cs — cp command: copy files and directories
using System;
using System.Collections.Generic;
using Cosmos.Kernel.HAL.Vfs;
using Cosmos.Kernel.System.Vfs;
using Novellium.IO;
using Novellium.IO.Cache;
using Novellium.Process;

namespace Novellium.Commands;

public static class Cp
{
    public static void Run(int pid, string[] args)
    {
        bool recursive = false, verbose = false;
        var sources = new List<string>();
        string target = string.Empty;

        for (int i = 1; i < args.Length; i++)
        {
            string a = args[i];
            if (a.StartsWith("--"))
            {
                if (a == "--recursive") recursive = true;
                else if (a == "--verbose") verbose = true;
                else if (a != "--force")
                {
                    Output.WriteLine($"cp: unrecognized option '{a}'", ConsoleColor.Red);
                    Output.WriteLine("Try 'cp --help' for more information.", ConsoleColor.Gray);
                    PManager.Exit(pid, ExitStatus.Failure);
                    return;
                }
            }
            else if (a.StartsWith('-') && a.Length > 1)
            {
                for (int j = 1; j < a.Length; j++)
                {
                    char c = a[j];
                    if (c is 'r' or 'R') recursive = true;
                    else if (c == 'v') verbose = true;
                    else if (c != 'f')
                    {
                        Output.WriteLine($"cp: invalid option -- '{c}'", ConsoleColor.Red);
                        Output.WriteLine("Try 'cp --help' for more information.", ConsoleColor.Gray);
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
            Output.WriteLine("usage: cp [OPTION]... SOURCE... DEST", ConsoleColor.Yellow);
            Output.WriteLine("Try 'cp --help' for more information.", ConsoleColor.Gray);
            PManager.Exit(pid, ExitStatus.Failure);
            return;
        }

        target = sources[^1];
        sources.RemoveAt(sources.Count - 1);

        string targetPath = CManager.ResolvePath(target);
        bool targetIsDir = VfsManager.TryStat(targetPath, out VfsStat targetStat) && targetStat.IsDirectory;

        if (sources.Count > 1 && !targetIsDir)
        {
            Output.WriteLine($"cp: target '{target}' is not a directory", ConsoleColor.Red);
            PManager.Exit(pid, ExitStatus.Failure);
            return;
        }

        bool hasError = false;
        foreach (string src in sources)
        {
            string srcPath = CManager.ResolvePath(src);
            if (!VfsManager.TryStat(srcPath, out VfsStat srcStat))
            {
                Output.WriteLine($"cp: cannot stat '{src}': No such file or directory", ConsoleColor.Red);
                hasError = true;
                continue;
            }

            string destPath = targetPath;
            if (targetIsDir)
            {
                string name = GetFileName(srcPath);
                destPath = targetPath == "/" ? "/" + name : targetPath + "/" + name;
            }

            if (srcStat.IsDirectory)
            {
                if (!recursive)
                {
                    Output.WriteLine($"cp: -r not specified; omitting directory '{src}'", ConsoleColor.Red);
                    hasError = true;
                    continue;
                }
                if (!CopyDir(srcPath, destPath, verbose))
                {
                    Output.WriteLine($"cp: cannot copy '{srcPath}' to '{destPath}'", ConsoleColor.Red);
                    hasError = true;
                }
            }
            else
            {
                if (!CopyFile(srcPath, destPath, verbose))
                {
                    Output.WriteLine($"cp: cannot copy '{srcPath}' to '{destPath}'", ConsoleColor.Red);
                    hasError = true;
                }
            }
        }

        if (hasError) PManager.Exit(pid, ExitStatus.Failure);
    }

    private static bool CopyFile(string srcPath, string destPath, bool verbose)
    {
        if (srcPath == destPath) return true;

        lock (VfsCacheEngine.FileAccessLock)
        {
            if (!VfsManager.TryStat(srcPath, out var srcStat) || srcStat.IsDirectory) return false;
            if (VfsManager.TryStat(destPath, out var existing) && existing.IsDirectory) return false;

            string directory = destPath[..(destPath.LastIndexOf('/') + 1)];
            string temporary = directory + ".cp-" + Guid.NewGuid().ToString("N");
            if (!VfsManager.TryOpenFile(srcPath, out var input) || input == null) return false;
            using (input)
            {
                if (!VfsManager.TryCreateFile(temporary, srcStat.Mode)) return false;
                try
                {
                    if (!VfsManager.TryOpenFile(temporary, out var output) || output == null) return false;
                    using (output)
                    {
                        byte[] buffer = new byte[16 * 1024];
                        ulong remaining = srcStat.Size;
                        while (remaining > 0)
                        {
                            int count = (int)Math.Min((ulong)buffer.Length, remaining);
                            long read = input.Read(buffer.AsSpan(0, count));
                            if (read <= 0 || output.Write(buffer.AsSpan(0, (int)read)) != read) return false;
                            remaining -= (ulong)read;
                        }
                        if (!output.TryFlush()) return false;
                    }

                    VfsCacheEngine.Invalidate(destPath);
                    if (!VfsManager.TryRename(temporary, destPath)) return false;
                }
                finally
                {
                    if (VfsManager.TryStat(temporary, out _)) VfsManager.TryUnlink(temporary);
                }
            }
        }

        if (verbose) Output.WriteLine($"'{srcPath}' -> '{destPath}'", ConsoleColor.Gray);
        return true;
    }

    private static bool CopyDir(string srcPath, string destPath, bool verbose)
    {
        if (srcPath == destPath || srcPath == "/" || destPath.StartsWith(srcPath + "/", StringComparison.Ordinal))
            return false;

        if (VfsManager.TryStat(destPath, out VfsStat destStat))
        {
            if (!destStat.IsDirectory) return false;
        }
        else if (!VfsManager.TryStat(srcPath, out var source) ||
                 !VfsManager.TryCreateDirectory(destPath, source.Mode))
        {
            return false;
        }

        if (verbose) Output.WriteLine($"'{srcPath}' -> '{destPath}'", ConsoleColor.Gray);

        if (!VfsManager.TryOpenDirectory(srcPath, out var dir) || dir == null) return false;

        IReadOnlyList<IVfsInode>? entries = null;
        using (dir)
        {
            if (!dir.TryReadDir(out entries)) return false;
        }

        if (entries == null) return false;

        bool allOk = true;
        foreach (var e in entries)
        {
            if (e == null || string.IsNullOrEmpty(e.Name) || e.Name == "." || e.Name == "..") continue;

            string childSrc = srcPath == "/" ? "/" + e.Name : srcPath + "/" + e.Name;
            string childDest = destPath == "/" ? "/" + e.Name : destPath + "/" + e.Name;

            if (VfsManager.TryStat(childSrc, out VfsStat childStat))
            {
                if (childStat.IsDirectory)
                {
                    if (!CopyDir(childSrc, childDest, verbose)) allOk = false;
                }
                else
                {
                    if (!CopyFile(childSrc, childDest, verbose)) allOk = false;
                }
            }
            else allOk = false;
        }
        return allOk;
    }

    private static string GetFileName(string path)
    {
        int slash = path.LastIndexOf('/');
        return (slash >= 0 && slash < path.Length - 1) ? path[(slash + 1)..] : path;
    }

    public static void Help()
    {
        Output.WriteLine("Usage: cp [OPTION]... SOURCE... DEST", ConsoleColor.White);
        Output.WriteLine("Copy SOURCE to DEST, or multiple SOURCE(s) to DIRECTORY.", ConsoleColor.Gray);
        Output.WriteLine();
        Output.WriteLine("Options:", ConsoleColor.White);
        Output.WriteLine("  -r, -R, --recursive   copy directories recursively", ConsoleColor.Gray);
        Output.WriteLine("  -f, --force           force overwrite existing destination files", ConsoleColor.Gray);
        Output.WriteLine("  -v, --verbose         explain what is being done", ConsoleColor.Gray);
        Output.WriteLine("  -h, --help            display this help and exit", ConsoleColor.Gray);
    }
}
