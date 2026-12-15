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
    private readonly record struct FileOutput(string Path, bool Append, StringBuilder Buffer);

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
            Output.WriteErrorLine($"novsh: {error}");
            return ExitStatus.Usage;
        }
        int status = ExitStatus.Success;
        bool conditional = false;
        foreach (var command in commands)
        {
            if (!conditional || status == 0)
                status = CheckTerminal(command, interactive)
                    ? command.Operator == "&" ? StartBackgroundJob(command, parentPid, interactive)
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
                !stage.HasRedirection && !Output.HasPlainOutput)
                continue;

            Output.WriteErrorLine($"{entry.Name}: an interactive foreground terminal is required.");
            TestReport.Emit($"terminal required {entry.Name}");
            return false;
        }
        return true;
    }

    private static int StartBackgroundJob(Pipeline pipeline, int parentPid, bool interactive)
    {
        foreach (var stage in pipeline.Stages)
        {
            if (CmdRegistry.Get(stage.Args[0]) is { Name: "test" } entry && !IsHelpRequest(entry, stage.Args))
            {
                Output.WriteErrorLine("test: run the test suite in the foreground.", ConsoleColor.Yellow);
                return ExitStatus.Usage;
            }
        }
        var first = pipeline.Stages[0];
        string input = pipeline.Text;
        int pid;
        if (pipeline.Stages.Count == 1 && !first.HasRedirection &&
            CmdRegistry.Get(first.Args[0]) is { IsBuiltin: false } commandEntry)
            pid = PManager.Start(commandEntry.Name, first.Args,
                (child, arguments) => RunCommand(commandEntry, child, arguments), parentPid);
        else
            pid = PManager.Start(input, [], (child, _) =>
                PManager.Exit(child, ExecutePipeline(pipeline, child, reportBackground: interactive)), parentPid);
        if (pid <= 0)
        {
            Output.WriteErrorLine("novsh: cannot start background job");
            return ExitStatus.Failure;
        }

        JManager.Add(pid, input);
        if (interactive) TestReport.Emit($"job start {pid}");
        return ExitStatus.Success;
    }

    private static int ExecutePipeline(Pipeline pipeline, int parentPid, bool interactive = false, bool reportBackground = false)
    {
        var stages = pipeline.Stages;
        if (stages.Count > 1 && CanStream(stages))
            return StreamPipeline(stages, parentPid, interactive || reportBackground);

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
        string? inFile = stage.Input;
        if (inFile != null)
        {
            string path = ResolvePath(inFile);
            if (inFile.Length == 0 || !VfsManager.TryStat(path, out var stat) || stat.IsDirectory)
            {
                Output.WriteErrorLine($"novsh: cannot read '{inFile}'");
                return ExitStatus.Failure;
            }
            stdin = ReadFileText(path);
        }

        string[] args = stage.Args;
        if (args.Length == 0) return ExitStatus.Usage;

        var descriptors = new DescriptorTable();
        descriptors.BindText(stdin, pipeOutput);
        StringBuilder? pipe = descriptors.OutputCapture;
        if (!BindOutputRedirects(stage.Outputs, descriptors, out var files))
            return ExitStatus.Failure;

        CmdEntry? entry = CmdRegistry.Get(args[0]);
        bool decorate = interactive && !stage.HasRedirection && !pipeOutput;
        int status = ExitStatus.Success;
        if (entry == null || entry.IsBuiltin)
        {
            PInfo? process = PManager.Get(parentPid);
            if (process == null) return ExitStatus.Failure;
            DescriptorTable savedDescriptors = process.Descriptors;
            int savedStatus = process.BuiltinStatus;
            process.Descriptors = descriptors;
            process.BuiltinStatus = ExitStatus.Success;
            try
            {
                if (entry != null)
                    RunCommand(entry, parentPid, args, decorate);
                else
                {
                    Output.WriteErrorLine($"Unknown command: {args[0]}");
                    if (decorate && !Output.HasPlainOutput)
                        Output.WriteErrorLine("Type help to list commands.", ConsoleColor.Gray);
                    process.BuiltinStatus = ExitStatus.CommandNotFound;
                }
                status = process.BuiltinStatus;
            }
            catch (Exception ex)
            {
                OutputInfo.Error($"Command {args[0]} error: {ex.Message}");
                status = ExitStatus.Failure;
            }
            finally
            {
                process.Descriptors = savedDescriptors;
                process.BuiltinStatus = savedStatus;
            }
        }
        else
        {
            int pid = PManager.Start(entry.Name, args, (child, arguments) => RunCommand(entry, child, arguments, decorate),
                descriptors, parentPid, isWaited: true);
            if (pid <= 0 || !PManager.Wait(parentPid, pid, out status, out _, forwardKill: true)) return ExitStatus.Failure;
            if (PManager.IsKillReq(parentPid)) return ExitStatus.Killed;
        }

        nextInput = pipe?.ToString() ?? "";
        if (files == null) return status;

        foreach (var file in files)
        {
            if (WriteFileText(file.Path, file.Buffer.ToString(), file.Append)) continue;
            Output.WriteErrorLine($"novsh: cannot write '{file.Path}'");
            status = ExitStatus.Failure;
        }
        return status;
    }

    private static bool BindOutputRedirects(List<OutputRedirect> redirects, DescriptorTable descriptors,
        out List<FileOutput>? files)
    {
        files = null;
        foreach (var redirect in redirects)
        {
            if (redirect.Operator == "2>&")
            {
                descriptors.DuplicateOutputToError();
                continue;
            }

            string path = ResolvePath(redirect.Target);
            string directory = path[..Math.Max(1, path.LastIndexOf('/'))];
            if (!VfsManager.TryStat(directory, out var parent) || !parent.IsDirectory ||
                (VfsManager.TryStat(path, out var target) && target.IsDirectory))
            {
                Output.WriteErrorLine($"novsh: cannot write '{redirect.Target}'");
                return false;
            }

            files ??= new List<FileOutput>();
            int existing = files.FindIndex(file => file.Path == path);
            bool append = redirect.Operator == ">>";
            StringBuilder buffer;
            if (existing < 0)
            {
                buffer = new StringBuilder();
                files.Add(new FileOutput(path, append, buffer));
            }
            else
            {
                buffer = files[existing].Buffer;
                if (!append) files[existing] = new FileOutput(path, false, buffer);
            }
            descriptors.SetCapture(redirect.Operator == "2>" ? DescriptorTable.StandardError :
                DescriptorTable.StandardOutput, buffer);
        }
        return true;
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
            if (stage.Input != null) return false;
            if (i != stages.Count - 1 && stage.Outputs.Exists(redirect => redirect.Operator is ">" or ">>"))
                return false;
            var args = stage.Args;
            if (i == 0)
            {
                if (args[0] is not ("cat" or "echo" or "grep" or "head" or "tail" or "ls" or "find" or "tree" or "sleep")) return false;
                continue;
            }
            if (args[0] == "sleep") continue;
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

    private static int StreamPipeline(List<Stage> stages, int parent, bool interactive)
    {
        int last = stages.Count - 1;
        var pipes = new BytePipe[last];
        var descriptors = new DescriptorTable[stages.Count];
        var fileOutputs = new List<FileOutput>?[stages.Count];
        for (int i = 0; i < pipes.Length; i++) pipes[i] = new BytePipe();
        for (int i = 0; i < stages.Count; i++)
        {
            var table = new DescriptorTable();
            table.BindPipes(i == 0 ? null : pipes[i - 1], i == last ? null : pipes[i]);
            if (!BindOutputRedirects(stages[i].Outputs, table, out fileOutputs[i])) return ExitStatus.Failure;
            descriptors[i] = table;
        }

        var pids = new int[stages.Count];
        bool launchFailed = false;
        // Start the readers first. They can block for input while the remaining stages launch.
        for (int i = last; i >= 0; i--)
        {
            if (PManager.IsKillReq(parent)) break;
            var args = stages[i].Args;
            var entry = CmdRegistry.Get(args[0])!;
            var table = descriptors[i];
            int pid = PManager.Start(entry.Name, args, (child, arguments) => RunPipeStage(entry, child, arguments, table),
                table, parent, isWaited: true);
            if (pid <= 0)
            {
                launchFailed = true;
                Output.WriteErrorLine($"novsh: cannot start pipeline stage '{entry.Name}'");
                break;
            }
            pids[i] = pid;
            if (interactive) TestReport.Emit($"pipeline start {pid} {entry.Name}");
        }

        bool aborted = false;
        int status = ExitStatus.Success;
#if TEST_REPORTING
        bool readerWaitReported = false, writerWaitReported = false;
#endif
        for (int i = 0; i < pids.Length; i++)
        {
            if (!aborted && (launchFailed || PManager.IsKillReq(parent)))
            {
                aborted = true;
                PManager.MarkPipelineKilled(pids);
                foreach (var pipe in pipes)
                {
                    pipe.CloseReader();
                    pipe.CloseWriter();
                }
            }
            int pid = pids[i];
            if (pid <= 0) continue;

#if TEST_REPORTING
            if (interactive && !aborted)
            {
                if (!readerWaitReported && Array.Exists(pipes, pipe => pipe.IsReaderWaiting))
                {
                    readerWaitReported = true;
                    TestReport.Emit($"pipeline blocked {parent} reader");
                }
                if (!writerWaitReported && Array.Exists(pipes, pipe => pipe.IsWriterWaiting))
                {
                    writerWaitReported = true;
                    TestReport.Emit($"pipeline blocked {parent} writer");
                }
            }
#endif
            // The pipeline owner handles cancellation for the entire group before waking any stage.
            if (!PManager.Wait(parent, pid, out int code, callerPid: PManager.KernelPid, timeoutMs: 20))
            {
                // Continue checking cancellation while a stage is blocked in the channel.
                i--;
                continue;
            }
            if (interactive) TestReport.Emit($"pipeline reaped {pid} {stages[i].Args[0]} {code}");
            if (i == last) status = code;
        }
        if (PManager.IsKillReq(parent)) return ExitStatus.Killed;
        if (launchFailed) return ExitStatus.Failure;

        foreach (var files in fileOutputs)
        {
            if (files == null) continue;
            foreach (var file in files)
            {
                if (WriteFileText(file.Path, file.Buffer.ToString(), file.Append)) continue;
                Output.WriteErrorLine($"novsh: cannot write '{file.Path}'");
                status = ExitStatus.Failure;
            }
        }
        return status;
    }

    private static void RunPipeStage(CmdEntry entry, int pid, string[] args, DescriptorTable descriptors)
    {
        var writer = descriptors.GetWriter(DescriptorTable.StandardOutput);
        try
        {
            RunCommand(entry, pid, args);
        }
        catch (Exception ex)
        {
            PManager.Exit(pid, ExitStatus.Failure);
            OutputInfo.Error($"Command {entry.Name} error: {ex.Message}");
        }
        finally
        {
            descriptors.InputPipe?.CloseReader();
            writer?.Finish();
            if (PManager.IsKillReq(pid)) PManager.Exit(pid, ExitStatus.Killed);
        }
    }
}
