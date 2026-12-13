// Manager.cs — CManager: command dispatcher, path resolution, redirection & pipelines
using System;
using System.Collections.Generic;
using System.Text;
using Cosmos.Kernel.HAL.Vfs;
using Cosmos.Kernel.System.Vfs;
using Novellium.IO;
using Novellium.IO.Cache;
using Novellium.Process;

namespace Novellium.Commands;

public static class CManager
{
    public static string CurrentDirectory
    {
        get => PManager.GetCwd(PManager.CurrentPid);
        set => PManager.SetCwd(PManager.CurrentPid, value);
    }

    public static string ResolvePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return CurrentDirectory;
        string p = path.Trim();
        if (p.StartsWith('/')) return NormalizePath(p);
        string b = CurrentDirectory.EndsWith('/') ? CurrentDirectory : CurrentDirectory + "/";
        return NormalizePath(b + p);
    }

    public static string NormalizePath(string path)
    {
        string[] parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var norm = new List<string>(parts.Length);
        foreach (string part in parts)
        {
            if (part == ".") continue;
            if (part == "..")
            {
                if (norm.Count > 0) norm.RemoveAt(norm.Count - 1);
            }
            else norm.Add(part);
        }
        return "/" + string.Join('/', norm);
    }

    public static string ReadFileText(string path)
    {
        string full = ResolvePath(path);
        if (VfsCacheEngine.TryReadFile(full, out var bytes) && bytes != null)
        {
            return Encoding.UTF8.GetString(bytes);
        }

        if (!VfsManager.TryStat(full, out VfsStat st) || st.IsDirectory) return string.Empty;
        if (!VfsManager.TryOpenFile(full, out var h) || h == null) return string.Empty;
        using (h)
        {
            byte[] buf = new byte[1024];
            StringBuilder sb = new();
            long read;
            while ((read = h.Read(buf)) > 0)
                sb.Append(Encoding.UTF8.GetString(buf, 0, (int)read));
            return sb.ToString();
        }
    }

    public static bool WriteFileText(string path, string text, bool append)
    {
        string full = ResolvePath(path);
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        if (!append)
            return VfsIO.Replace(full, h => bytes.Length == 0 || h.Write(bytes) == bytes.Length);

        lock (VfsCacheEngine.FileAccessLock)
        {
            if (!VfsManager.TryStat(full, out _) && !VfsManager.TryCreateFile(full, (VfsMode)420)) return false;
            if (!VfsManager.TryOpenFile(full, out var h) || h == null) return false;
            using (h)
            {
                if (!h.TrySeek(0, SeekWhence.End)) return false;
                VfsCacheEngine.Invalidate(full);
                return (bytes.Length == 0 || h.Write(bytes) == bytes.Length) && h.TryFlush();
            }
        }
    }

    public static string[] SplitArgs(string input)
    {
        var args = new List<string>();
        var current = new StringBuilder();
        bool inDouble = false, inSingle = false;
        bool tokenActive = false;

        for (int i = 0; i < input.Length; i++)
        {
            char c = input[i];
            if (c == '"' && !inSingle)
            {
                inDouble = !inDouble;
                tokenActive = true;
            }
            else if (c == '\'' && !inDouble)
            {
                inSingle = !inSingle;
                tokenActive = true;
            }
            else if (char.IsWhiteSpace(c) && !inDouble && !inSingle)
            {
                if (tokenActive)
                {
                    args.Add(current.ToString());
                    current.Clear();
                    tokenActive = false;
                }
            }
            else
            {
                current.Append(c);
                tokenActive = true;
            }
        }
        if (tokenActive) args.Add(current.ToString());
        return args.ToArray();
    }

    private struct CmdStatement
    {
        public string Text;
        public string Operator;
    }

    public static int Execute(string input, int parentPid)
    {
        int status = 0;
        string previousOperator = "";

        List<CmdStatement> statements = ParseStatements(input, out bool complete);
        if (!complete)
        {
            Output.WriteLine("novsh: unclosed quote", ConsoleColor.Red);
            return 2;
        }

        foreach (CmdStatement statement in statements)
        {
            if (string.IsNullOrWhiteSpace(statement.Text)) continue;
            if (previousOperator != "&&" || status == 0)
            {
                if (statement.Operator == "&")
                {
                    status = StartBackgroundJob(statement.Text, parentPid);
                }
                else
                {
                    status = ExecutePipeline(statement.Text, parentPid);
                }
            }

            previousOperator = statement.Operator;
        }

        return status;
    }

    private static List<CmdStatement> ParseStatements(string input, out bool complete)
    {
        var list = new List<CmdStatement>();
        var sb = new StringBuilder();
        bool inDouble = false, inSingle = false;

        for (int i = 0; i < input.Length; i++)
        {
            char c = input[i];
            if (c == '"' && !inSingle) { inDouble = !inDouble; sb.Append(c); }
            else if (c == '\'' && !inDouble) { inSingle = !inSingle; sb.Append(c); }
            else if (!inDouble && !inSingle)
            {
                if (c == '&')
                {
                    if (i + 1 < input.Length && input[i + 1] == '&')
                    {
                        list.Add(new CmdStatement { Text = sb.ToString().Trim(), Operator = "&&" });
                        sb.Clear();
                        i++;
                    }
                    else
                    {
                        list.Add(new CmdStatement { Text = sb.ToString().Trim(), Operator = "&" });
                        sb.Clear();
                    }
                }
                else if (c == ';')
                {
                    list.Add(new CmdStatement { Text = sb.ToString().Trim(), Operator = ";" });
                    sb.Clear();
                }
                else
                {
                    sb.Append(c);
                }
            }
            else
            {
                sb.Append(c);
            }
        }

        string remaining = sb.ToString().Trim();
        if (remaining.Length > 0)
        {
            list.Add(new CmdStatement { Text = remaining, Operator = "" });
        }

        complete = !inDouble && !inSingle;
        return list;
    }

    private static int StartBackgroundJob(string input, int parentPid)
    {
        // The integration suite pauses services and captures output across the shell.
        var stages = SplitPipeline(input);
        foreach (string stage in stages)
        {
            ParseRedirection(stage, out string command, out _, out _, out _);
            string[] args = SplitArgs(command);
            if (args.Length != 0 && CmdRegistry.Get(args[0]) is { Name: "test" } entry && !IsHelpRequest(entry, args))
            {
                Output.WriteLine("test: run the test suite in the foreground.", ConsoleColor.Yellow);
                return 2;
            }
        }

        // A standalone external command already has its own process.
        ParseRedirection(input, out string text, out var source, out var destination, out _);
        string[] argv = SplitArgs(text);
        int pid;
        if (stages.Count == 1 && source == null && destination == null && argv.Length > 0 &&
            CmdRegistry.Get(argv[0]) is { IsBuiltin: false } commandEntry)
        {
            pid = PManager.Start(commandEntry.Name, argv,
                (child, arguments) => RunCommand(commandEntry, child, arguments), parentPid);
        }
        else
        {
            pid = PManager.Start(input, [], (child, _) =>
                PManager.Exit(child, ExecutePipeline(input, child)), parentPid);
        }
        if (pid <= 0)
        {
            Output.WriteLine("novsh: cannot start background job", ConsoleColor.Red);
            return 1;
        }

        JManager.Add(pid, input);
        return 0;
    }

    private static int ExecutePipeline(string input, int parentPid)
    {
        List<string> stages = SplitPipeline(input);
        if (stages.Exists(string.IsNullOrWhiteSpace))
        {
            Output.WriteLine("novsh: empty pipeline stage", ConsoleColor.Red);
            return 2;
        }

        string? stdin = null;
        int status = 0;
        for (int i = 0; i < stages.Count; i++)
        {
            if (PManager.IsKillReq(parentPid)) return 137;
            status = ExecuteStage(stages[i], parentPid, stdin, i < stages.Count - 1, out stdin);
        }
        return status;
    }

    private static int ExecuteStage(string stage, int parentPid, string? stdin, bool pipeOutput, out string? nextInput)
    {
        nextInput = "";
        ParseRedirection(stage, out string command, out string? inFile, out string? outFile, out bool append);
        if (inFile != null)
        {
            string path = ResolvePath(inFile);
            if (inFile.Length == 0 || !VfsManager.TryStat(path, out var stat) || stat.IsDirectory)
            {
                Output.WriteLine($"novsh: cannot read '{inFile}'", ConsoleColor.Red);
                return 1;
            }
            stdin = ReadFileText(path);
        }

        string[] args = SplitArgs(command);
        if (args.Length == 0) return 2;

        CmdEntry? entry = CmdRegistry.Get(args[0]);
        if (entry == null)
        {
            Output.WriteLine($"Unknown command: {args[0]}", ConsoleColor.Red);
            return 127;
        }

        bool capture = pipeOutput || outFile != null;
        int status = 0;
        string output = "";
        if (entry.IsBuiltin)
        {
            PInfo? process = PManager.Get(parentPid);
            if (process == null) return 1;
            string savedInput = process.StdinText;
            var savedBuffer = process.StdoutBuffer;
            int savedStatus = process.BuiltinStatus;
            process.StdinText = stdin ?? "";
            process.StdoutBuffer = capture ? new StringBuilder() : null;
            process.BuiltinStatus = 0;
            try
            {
                RunCommand(entry, parentPid, args);
                status = process.BuiltinStatus;
                output = process.StdoutBuffer?.ToString() ?? "";
            }
            catch (Exception ex)
            {
                OutputInfo.Error($"Builtin {entry.Name} error: {ex.Message}");
                status = 1;
            }
            finally
            {
                process.StdinText = savedInput;
                process.StdoutBuffer = savedBuffer;
                process.BuiltinStatus = savedStatus;
            }
        }
        else
        {
            int pid = PManager.Start(entry.Name, args, (child, arguments) => RunCommand(entry, child, arguments),
                parentPid, isWaited: true, stdinText: stdin, captureStdout: capture);
            if (pid <= 0 || !PManager.Wait(parentPid, pid, out status, out output, forwardKill: true)) return 1;
            if (PManager.IsKillReq(parentPid)) return 137;
        }

        if (outFile == null)
        {
            nextInput = output;
        }
        else if (outFile.Length == 0 || !WriteFileText(outFile, output, append))
        {
            Output.WriteLine($"novsh: cannot write '{outFile}'", ConsoleColor.Red);
            return 1;
        }

        return status;
    }

    private static bool IsHelpRequest(CmdEntry entry, string[] args)
        => args.Length == 2 && (args[1] == "--help" ||
            (args[1] == "-h" && entry.Name is not ("df" or "free")));

    private static void RunCommand(CmdEntry entry, int pid, string[] args)
    {
        if (IsHelpRequest(entry, args))
            entry.HelpHandler();
        else
            entry.Handler(pid, args);
    }

    private static List<string> SplitPipeline(string input)
    {
        var stages = new List<string>();
        var current = new StringBuilder();
        bool inDouble = false, inSingle = false;

        for (int i = 0; i < input.Length; i++)
        {
            char c = input[i];
            if (c == '"' && !inSingle) { inDouble = !inDouble; current.Append(c); }
            else if (c == '\'' && !inDouble) { inSingle = !inSingle; current.Append(c); }
            else if (c == '|' && !inDouble && !inSingle)
            {
                stages.Add(current.ToString().Trim());
                current.Clear();
            }
            else current.Append(c);
        }
        stages.Add(current.ToString().Trim());
        return stages;
    }

    private static void ParseRedirection(string cmdStr, out string cleanCmd, out string? inFile, out string? outFile, out bool append)
    {
        inFile = null;
        outFile = null;
        append = false;

        var sb = new StringBuilder();
        bool inDouble = false, inSingle = false;

        for (int i = 0; i < cmdStr.Length; i++)
        {
            char c = cmdStr[i];
            if (c == '"' && !inSingle) { inDouble = !inDouble; sb.Append(c); }
            else if (c == '\'' && !inDouble) { inSingle = !inSingle; sb.Append(c); }
            else if (c == '>' && !inDouble && !inSingle)
            {
                append = (i + 1 < cmdStr.Length && cmdStr[i + 1] == '>');
                int start = append ? i + 2 : i + 1;
                outFile = ReadToken(cmdStr, ref start);
                i = start - 1;
            }
            else if (c == '<' && !inDouble && !inSingle)
            {
                int start = i + 1;
                inFile = ReadToken(cmdStr, ref start);
                i = start - 1;
            }
            else sb.Append(c);
        }

        cleanCmd = sb.ToString().Trim();
    }

    private static string ReadToken(string str, ref int index)
    {
        while (index < str.Length && char.IsWhiteSpace(str[index])) index++;
        var sb = new StringBuilder();
        bool inDouble = false, inSingle = false;
        while (index < str.Length)
        {
            char c = str[index];
            if (c == '"' && !inSingle) inDouble = !inDouble;
            else if (c == '\'' && !inDouble) inSingle = !inSingle;
            else if ((char.IsWhiteSpace(c) || c == '>' || c == '<' || c == '|') && !inDouble && !inSingle) break;
            else sb.Append(c);
            index++;
        }
        return sb.ToString().Trim('"', '\'');
    }
}
