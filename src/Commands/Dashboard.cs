using System;
using System.Collections.Generic;
using System.Threading;
using Cosmos.Kernel.System.Vfs;
using Novellium.IO;
using Novellium.Process;
using Novellium.Services;
using Novellium.System;
using Novellium.Tui;

namespace Novellium.Commands;

internal static class Dashboard
{
    private enum Pane { Catalog, BootLog, Jobs }

    private sealed class State(string directory)
    {
        internal readonly string Directory = directory;
        internal Pane Focus;
        internal List<Ls.Entry>? Catalog;
        internal string? CatalogError;
        internal IReadOnlyList<LogEntry> Log = [];
        internal List<JManager.Snapshot> Jobs = [];
        internal string Status = "";

        internal void RefreshCatalog()
        {
            if (Init.RootMountError != null)
            {
                Catalog = null;
                CatalogError = "Root disk unavailable";
            }
            else if (!VfsManager.TryStat(Directory, out var stat) || !stat.IsDirectory)
            {
                Catalog = null;
                CatalogError = "Cannot access directory";
            }
            else
                Catalog = Ls.ReadDirectory(Directory, stat, showAll: false, out CatalogError);
        }

        internal void RefreshJobs(int pid)
        {
            var completed = JManager.CollectFinished(pid);
            if (completed != null)
            {
                foreach (var item in completed)
                {
                    Status = item.Message;
                    TestReport.Emit("dashboard " + Status);
                    // Keeps the shell transcript, even if several jobs finish in one poll.
                    Output.WriteLine(Status);
                }
            }
            Jobs = JManager.GetSnapshot(pid);
        }
    }

    internal static void Help()
    {
        Output.WriteLine("Usage: dashboard");
        Output.WriteLine("Show snapshots of the current directory, system log and background jobs.");
        Output.WriteLine("Tab: next panel. Shift+Tab or P: previous panel.");
        Output.WriteLine("1: Catalog. 2: Boot log. 3: Jobs. R: refresh. Esc: return to novsh.");
    }

    internal static void Run(int pid, string[] args)
    {
        if (args.Length != 1)
        {
            Output.WriteLine("Usage: dashboard");
            SetStatus(pid, ExitStatus.Usage);
            return;
        }

        try
        {
            Terminal terminal = new(pid);
            Rect[]? panels = Layout.Panels(terminal.Width, terminal.Height);
            if (panels == null)
            {
                Output.WriteLine("dashboard: terminal is too small.");
                SetStatus(pid, ExitStatus.Failure);
                return;
            }
            if (!terminal.TryOpen())
            {
                Output.WriteLine("dashboard: terminal is unavailable.");
                SetStatus(pid, ExitStatus.Failure);
                return;
            }

            using (terminal)
                RunScreen(pid, terminal, panels);
            TestReport.Emit("dashboard closed");
        }
        catch (Exception ex)
        {
            Output.WriteLine($"dashboard: {ex.Message}");
            SetStatus(pid, ExitStatus.Failure);
        }
    }

    private static void SetStatus(int pid, int status)
    {
        if (PManager.Get(pid) is { } process) process.BuiltinStatus = status;
    }

    private static void RunScreen(int pid, Terminal terminal, Rect[] panels)
    {
        State state = new(CManager.CurrentDirectory);
        Renderer renderer = new(terminal);
        bool refreshAll = true;
        bool first = true;
        long nextJobs = 0, nextLog = 0;

        while (!PManager.IsKillReq(pid))
        {
            bool focusChanged = false;
            bool refreshPressed = false;
            bool redraw = false;
            if (Terminal.KeyAvailable)
            {
                ConsoleKeyInfo key = Terminal.ReadKey();
                if (key.Key == ConsoleKey.Escape) return;
                Pane previous = state.Focus;
                state.Focus = key.Key switch
                {
                    ConsoleKey.P => (Pane)(((int)state.Focus + 2) % 3),
                    ConsoleKey.Tab => (Pane)(((int)state.Focus +
                        ((key.Modifiers & ConsoleModifiers.Shift) != 0 ? 2 : 1)) % 3),
                    ConsoleKey.D1 => Pane.Catalog,
                    ConsoleKey.D2 => Pane.BootLog,
                    ConsoleKey.D3 => Pane.Jobs,
                    _ => state.Focus
                };
                refreshPressed = key.Key == ConsoleKey.R;
                refreshAll |= refreshPressed;
                focusChanged = previous != state.Focus;
                redraw = focusChanged;
            }

            long now = Environment.TickCount64;
            if (refreshAll)
                state.RefreshCatalog();
            if (refreshAll || now >= nextJobs)
            {
                nextJobs = now + 250;
                state.RefreshJobs(pid);
                redraw = true;
            }
            if (refreshAll || now >= nextLog)
            {
                nextLog = now + 1000;
                state.Log = Syslogd.GetRecentLogs(clear: false);
                redraw = true;
            }
            refreshAll = false;

            if (redraw)
            {
                Draw(renderer.BeginFrame(), panels, state);
                renderer.Present();
                if (focusChanged) TestReport.Emit($"dashboard focus {state.Focus}");
                if (refreshPressed) TestReport.Emit("dashboard refreshed");
                if (first)
                {
                    first = false;
                    TestReport.Emit($"dashboard open {terminal.Width}x{terminal.Height}");
                }
            }
            Thread.Sleep(20);
        }
    }

    private static void Draw(Surface surface, Rect[] panels, State state)
    {
        Rect catalog = Widgets.Frame(surface, panels[0], "Catalog " + state.Directory, state.Focus == Pane.Catalog);
        if (state.CatalogError != null)
        {
            surface.Write(catalog, 0, state.CatalogError, UiRole.Error);
            if (Init.RootMountError != null)
                surface.Write(catalog, 1, "Use dmesg for details.", UiRole.Hint);
        }
        else if (state.Catalog is { Count: > 0 } entries)
        {
            int visible = VisibleRows(catalog, entries.Count);
            for (int i = 0; i < visible; i++)
            {
                var entry = entries[i];
                surface.Write(catalog, i, entry.Name + (entry.Stat.IsDirectory ? "/" : ""));
            }
            DrawRemaining(surface, catalog, entries.Count, visible);
        }
        else
            surface.Write(catalog, 0, "(empty directory)", UiRole.Secondary);

        Rect log = Widgets.Frame(surface, panels[1], "Boot log", state.Focus == Pane.BootLog);
        if (state.Log.Count == 0) surface.Write(log, 0, "No log entries", UiRole.Secondary);
        int start = Math.Max(0, state.Log.Count - log.Height);
        for (int i = start; i < state.Log.Count; i++)
        {
            LogEntry entry = state.Log[i];
            string prefix = log.Width >= 48 ? $"[{entry.Timestamp:HH:mm:ss}] " : "";
            surface.Write(log, i - start, $"{prefix}[{Dmesg.LevelTag(entry.Level)}] {entry.Message}");
        }

        Rect jobs = Widgets.Frame(surface, panels[2], "Jobs", state.Focus == Pane.Jobs);
        if (state.Jobs.Count == 0) surface.Write(jobs, 0, "No running jobs", UiRole.Secondary);
        else
        {
            Column[] columns = Jobs.Columns(state.Jobs);
            surface.Write(jobs, 0, Table.Header(columns), UiRole.Heading);
            Rect rows = new(jobs.X, jobs.Y + 1, jobs.Width, jobs.Height - 1);
            int visible = VisibleRows(rows, state.Jobs.Count);
            for (int i = 0; i < visible; i++)
                surface.Write(rows, i, Jobs.Row(columns, state.Jobs[i]));
            DrawRemaining(surface, rows, state.Jobs.Count, visible);
        }

        surface.Write(new Rect(0, surface.Height - 2, surface.Width, 1), 0, state.Status);
        Widgets.KeyBar(surface, surface.Height - 1);
    }

    private static int VisibleRows(Rect bounds, int count) =>
        count <= bounds.Height ? count : Math.Max(0, bounds.Height - 1);

    private static void DrawRemaining(Surface surface, Rect bounds, int count, int visible)
    {
        if (visible < count)
            surface.Write(bounds, visible, $"... {count - visible} more", UiRole.Secondary);
    }

}
