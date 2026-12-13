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
        var text = new StringBuilder();
        return FileText.Chunks(full, chunk => text.Append(chunk)) ? text.ToString() : string.Empty;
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

    public static string[] SplitArgs(string input) => ShellParser.Words(input);

    public static int Execute(string input, int parentPid, bool interactive = false)
    {
        string? error = ShellParser.Parse(input, out var commands);
        if (error != null)
        {
            Output.WriteLine($"novsh: {error}", ConsoleColor.Red);
            return ExitStatus.Usage;
        }
        int status = ExitStatus.Success;
        bool conditional = false;
        foreach (var command in commands)
        {
            if (!conditional || status == 0)
                status = CheckTerminal(command, interactive)
                    ? command.Operator == "&" ? StartBackgroundJob(command, parentPid)
                        : ExecutePipeline(command, parentPid, interactive)
                    : ExitStatus.Usage;
            conditional = command.Operator == "&&";
        }
        return status;
    }

    private static bool CheckTerminal(Pipeline pipeline, bool interactive)
    {
        foreach (var stage in pipeline.Stages)
        {
            var entry = CmdRegistry.Get(stage.Args[0]);
            if (entry == null || !entry.RequiresInteractiveTerminal || IsHelpRequest(entry, stage.Args)) continue;
            if (interactive && pipeline.Operator != "&" && pipeline.Stages.Count == 1 &&
                stage.Input == null && stage.Output == null && !Output.HasPlainOutput)
                continue;

            Output.WriteLine($"{entry.Name}: an interactive foreground terminal is required.");
            TestReport.Emit($"terminal required {entry.Name}");
            return false;
        }
        return true;
    }

    private static int StartBackgroundJob(Pipeline pipeline, int parentPid)
    {
        foreach (var stage in pipeline.Stages)
        {
            if (CmdRegistry.Get(stage.Args[0]) is { Name: "test" } entry && !IsHelpRequest(entry, stage.Args))
            {
                Output.WriteLine("test: run the test suite in the foreground.", ConsoleColor.Yellow);
                return ExitStatus.Usage;
            }
        }
        var first = pipeline.Stages[0];
        string input = pipeline.Text;
        int pid;
        if (pipeline.Stages.Count == 1 && first.Input == null && first.Output == null &&
            CmdRegistry.Get(first.Args[0]) is { IsBuiltin: false } commandEntry)
            pid = PManager.Start(commandEntry.Name, first.Args,
                (child, arguments) => RunCommand(commandEntry, child, arguments), parentPid);
        else
            pid = PManager.Start(input, [], (child, _) =>
                PManager.Exit(child, ExecutePipeline(pipeline, child)), parentPid);
        if (pid <= 0)
        {
            Output.WriteLine("novsh: cannot start background job", ConsoleColor.Red);
            return ExitStatus.Failure;
        }

        JManager.Add(pid, input);
        return ExitStatus.Success;
    }

    private static int ExecutePipeline(Pipeline pipeline, int parentPid, bool interactive = false)
    {
        var stages = pipeline.Stages;
        if (stages.Count > 1 && CanStream(stages))
            return StreamPipeline(stages, parentPid);

        string? stdin = null;
        int status = ExitStatus.Success;
        for (int i = 0; i < stages.Count; i++)
        {
            if (PManager.IsKillReq(parentPid)) return ExitStatus.Killed;
            status = ExecuteStage(stages[i], parentPid, stdin, i < stages.Count - 1, out stdin, interactive && stages.Count == 1);
        }
        return status;
    }

    private static int ExecuteStage(Stage stage, int parentPid, string? stdin, bool pipeOutput, out string? nextInput, bool interactive)
    {
        nextInput = "";
        string? inFile = stage.Input, outFile = stage.Output;
        bool append = stage.Append;
        if (inFile != null)
        {
            string path = ResolvePath(inFile);
            if (inFile.Length == 0 || !VfsManager.TryStat(path, out var stat) || stat.IsDirectory)
            {
                Output.WriteLine($"novsh: cannot read '{inFile}'", ConsoleColor.Red);
                return ExitStatus.Failure;
            }
            stdin = ReadFileText(path);
        }

        string[] args = stage.Args;
        if (args.Length == 0) return ExitStatus.Usage;

        CmdEntry? entry = CmdRegistry.Get(args[0]);
        if (entry == null)
        {
            Output.WriteLine($"Unknown command: {args[0]}");
            if (interactive && inFile == null && outFile == null && !Output.HasPlainOutput)
                Output.WriteLine("Type help to list commands.", ConsoleColor.Gray);
            return ExitStatus.CommandNotFound;
        }

        bool capture = pipeOutput || outFile != null;
        bool decorate = interactive && inFile == null && !capture;
        int status = ExitStatus.Success;
        string output = "";
        if (entry.IsBuiltin)
        {
            PInfo? process = PManager.Get(parentPid);
            if (process == null) return ExitStatus.Failure;
            string savedInput = process.StdinText;
            var savedBuffer = process.StdoutBuffer;
            int savedStatus = process.BuiltinStatus;
            process.StdinText = stdin ?? "";
            process.StdoutBuffer = capture ? new StringBuilder() : null;
            process.BuiltinStatus = ExitStatus.Success;
            try
            {
                RunCommand(entry, parentPid, args, decorate);
                status = process.BuiltinStatus;
                output = process.StdoutBuffer?.ToString() ?? "";
            }
            catch (Exception ex)
            {
                OutputInfo.Error($"Builtin {entry.Name} error: {ex.Message}");
                status = ExitStatus.Failure;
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
            int pid = PManager.Start(entry.Name, args, (child, arguments) => RunCommand(entry, child, arguments, decorate),
                parentPid, isWaited: true, stdinText: stdin, captureStdout: capture);
            if (pid <= 0 || !PManager.Wait(parentPid, pid, out status, out output, forwardKill: true)) return ExitStatus.Failure;
            if (PManager.IsKillReq(parentPid)) return ExitStatus.Killed;
        }

        if (outFile == null)
        {
            nextInput = output;
        }
        else if (outFile.Length == 0 || !WriteFileText(outFile, output, append))
        {
            Output.WriteLine($"novsh: cannot write '{outFile}'", ConsoleColor.Red);
            return ExitStatus.Failure;
        }

        return status;
    }

    private static bool IsHelpRequest(CmdEntry entry, string[] args)
        => args.Length == 2 && (args[1] == "--help" ||
            (args[1] == "-h" && entry.Name is not ("df" or "free")));

    private static void RunCommand(CmdEntry entry, int pid, string[] args, bool decorate = false)
    {
        bool help = IsHelpRequest(entry, args);
        string? title = help ? "Help: " + entry.Name : entry.Name switch
        {
            "help" => args.Length == 1 ? "Novellium Commands" : "Help: " + args[1],
            "ps" => "Processes",
            "jobs" => "Jobs",
            "dmesg" => "System log",
            "ls" => "Directory listing",
            "tree" => "Directory tree",
            "find" => "Search results",
            "stat" => "File information",
            _ => null
        };
        bool report = decorate && title != null && !Output.HasPlainOutput;
        if (report) Output.BeginReport(title!);
        try
        {
            if (help) entry.HelpHandler();
            else entry.Handler(pid, args);
        }
        finally
        {
            if (report) Output.EndReport();
        }
    }

    // Keep parent-mutating builtins and intermediate redirects on the sequential path.
    // Downstream commands must be stdin filters with no separate file operands.
    private static bool CanStream(List<Stage> stages)
    {
        for (int i = 0; i < stages.Count; i++)
        {
            var stage = stages[i];
            if (stage.Input != null || (stage.Output != null && i != stages.Count - 1)) return false;
            var args = stage.Args;
            if (i == 0)
            {
                if (args[0] is not ("cat" or "echo" or "grep" or "head" or "tail" or "ls" or "find" or "tree")) return false;
                continue;
            }
            if (args[0] is not ("grep" or "head" or "tail" or "wc")) return false;
            if (args.Length == 2 && args[1] is "-h" or "--help") return false;
            int operands = 0;
            for (int j = 1; j < args.Length; j++)
            {
                if (args[0] is "head" or "tail" && args[j] == "-n" && j + 1 < args.Length &&
                    int.TryParse(args[j + 1], out _)) { j++; continue; }
                if (!args[j].StartsWith('-') || args[j] == "-") operands++;
            }
            if (operands != (args[0] == "grep" ? 1 : 0)) return false;
        }
        return true;
    }

    private static int StreamPipeline(List<Stage> stages, int parent)
    {
        int last = stages.Count - 1;
        var pipes = new TextPipe[last];
        string? target = stages[last].Output;
        int pid = PManager.Start("pipeline", [], (child, _) =>
        {
            try
            {
                // Register consumers in reverse, then let the source drive them.
                TextPipe? next = null;
                for (int i = last; i > 0; i--)
                {
                    var pipe = pipes[i - 1] = new TextPipe(next);
                    TextPipe.Input = pipe;
                    TextPipe.Output = next;
                    var stage = stages[i];
                    RunCommand(CmdRegistry.Get(stage.Args[0])!, child, stage.Args);
                    if (pipe.Consume == null && !pipe.Closed)
                    {
                        PManager.Exit(child, ExitStatus.Failure);
                        return;
                    }
                    next = pipe;
                }
                TextPipe.Input = null;
                TextPipe.Output = next;
                var source = stages[0];
                if (!pipes[0].Stopped)
                    RunCommand(CmdRegistry.Get(source.Args[0])!, child, source.Args);
                foreach (var pipe in pipes) pipe.Complete();
                PManager.Exit(child, PManager.IsKillReq(child) ? ExitStatus.Killed : pipes[last - 1].Status);
            }
            finally { TextPipe.Input = TextPipe.Output = null; }
        }, parent, isWaited: true, captureStdout: target != null);
        if (pid <= 0 || !PManager.Wait(parent, pid, out int status, out string result, forwardKill: true)) return ExitStatus.Failure;
        if (PManager.IsKillReq(parent) || status == ExitStatus.Killed) return ExitStatus.Killed;
        if (target != null && !WriteFileText(target, result, stages[last].Append))
        {
            Output.WriteLine($"novsh: cannot write '{target}'", ConsoleColor.Red);
            return ExitStatus.Failure;
        }
        return status;
    }
}
