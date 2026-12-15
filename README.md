# Novellium OS

Novellium is an x86_64 operating system built on Cosmos Gen3 (.NET NativeAOT) using the Limine bootloader. It is written in a procedural C-like style with minimal OOP overhead, featuring preemptive multi-threading, an Ext2 virtual filesystem, an autonomous logging daemon (`syslogd`), an interactive shell (`novsh`), and a built-in command registry.

## Architecture

- **Kernel Entry (`Kernel.cs`, `src/System/Init.cs`):** Subsystem initialization, Ext2 mounting, MOTD display, and shell startup.
- **Process Management (`src/Process/Manager.cs`):** Preemptive multi-threading, process table tracking (`Created`, `Running`, `Terminated`, `Zombie`, `Failed`), signal handling (`KillReq`), orphan reparenting to PID 1, and zombie reaping.
- **Filesystem (`ext2`):** Ext2 driver mounted at `/` with standard hierarchy (`/bin`, `/etc`, `/home/user`, `/var/log`, `/tmp`, `/dev`, `/proc`). System configurations in `/etc/` (`hostname`, `version`, `motd`, `os-release`). Filesystem initialization is idempotent across boots.
- **Syslog Daemon (`src/Services/Syslogd.cs`):** Background logging service flushing to `/var/log/syslog` with a 200-entry in-memory ring buffer accessible via `dmesg`.
- **Shell (`src/Commands/Novsh.cs`, `src/Commands/JManager.cs`):** Interactive prompt (`root:~/path $ `), foreground/background (`&`) execution, job tracking (`jobs`), and path resolution (`.`, `..`).

## Commands

Run `dashboard` at the novsh prompt to view the current directory, system
log and jobs. Use Tab or Shift+Tab to switch panels, 1–3 to select a panel,
R to refresh and Esc to return to novsh.

The console uses [Spleen 8×16](Fonts/README.md) with CP437 box-drawing
glyphs for the dashboard frames. In interactive novsh, reports such as
`help`, `dmesg` and long listings get a frame from six lines when the
result fits the terminal. Reports that exceed the space get a section
heading. Redirected and piped output uses the command's plain format.

Use `help` for the registry, `help NAME` or `NAME --help` for details.
The short form `-h` also shows help except for `df` and `free`, where it
selects human-readable sizes.

| Command syntax | Purpose |
|---|---|
| `help [command]` | List registered commands or show help for one command |
| `dashboard` | Open the interactive directory, system log and jobs dashboard |
| `ls [-al1] [path]...` | List directory contents |
| `cat [-n] [file]...` | Concatenate and display files |
| `cd [directory]` | Change the current working directory |
| `pwd` | Print the current working directory |
| `touch [file]...` | Create missing files, leave existing files unchanged |
| `mkdir [-p] dir...` | Create directory |
| `rm [-f] [file]...` | Remove (unlink) file |
| `rmdir dir...` | Remove empty directory |
| `df [-h\|-k\|-m]` | Show filesystem disk space usage |
| `stat file...` | Display file or filesystem status |
| `uname [-asnrvm]` | Print system and kernel information |
| `uptime` | Show system uptime and process count |
| `free [-h\|-m\|-k\|-b]` | Display memory and heap usage |
| `ps` | Report snapshot of current processes |
| `jobs` | List active background jobs |
| `kill <pid>` | Request termination by PID |
| `wait <pid>` | Collect a child exit status once |
| `sleep <seconds>` | Delay for a specified number of seconds |
| `dmesg [-c\|--clear]` | Print and optionally clear the in-memory syslog ring |
| `clear` | Clear the terminal screen |
| `echo [-n] [string]...` | Print text to output |
| `grep [-i] [-v] [-n] pattern [file]...` | Print lines matching a pattern |
| `head [-n NUM] [file]...` | Output the first part of files |
| `tail [-n NUM] [file]...` | Output the last part of files |
| `wc [-l] [-w] [-c] [file]...` | Print line, word, and byte counts |
| `tee [-a] [file]...` | Read from standard input and write to standard output and files |
| `find [path] [-name pattern] [-type f\|d] [-maxdepth n]` | Search for files in a directory hierarchy |
| `tree [path] [-L depth] [-d]` | List contents of directories in a tree-like format |
| `cp [-r] [-f] [-v] source... dest` | Copy files and directories |
| `mv [-f] [-v] source... dest` | Move (rename) files and directories |
| `fallocate -l LENGTH FILE` | Preallocate space to a file |
| `dd [if=FILE] [of=FILE] [bs=BYTES] [count=N]` | Copy data, specifying at least one of if= or of= |
| `cache [stats\|latency\|bench\|flush\|fill\|--on\|--off\|--verbose]` | Inspect block cache statistics and run benchmarks |
| `test [shuffle <seed> \| stress <rounds>]` | Run foreground regression, shuffle or stress tests |

`wait` takes one child PID and returns that child's status. A second wait
on the same completed child fails. `dmesg -c` reads and clears the in-memory
ring without removing the log file or resetting the dropped-entry counter.
Plain `test` runs the full regression in fixed order. Only foreground runs
are supported. Shuffle accepts seeds 1–2147483647 and stress accepts 1–100 rounds.

### Command redirection

Standard output uses descriptor 1 and diagnostics use descriptor 2. A pipeline
receives standard output by default. Use `2> errors.txt` to write diagnostics
to a file or `2>&1` to send them to the current standard output destination.
novsh applies output redirections from left to right.

```sh
cat input.txt missing.txt > output.txt 2> errors.txt
cat input.txt missing.txt > combined.txt 2>&1
cat missing.txt 2>&1 | grep 'No such file'
```

In `cat input.txt missing.txt 2>&1 > output.txt`, diagnostics keep the original
destination of standard output, usually the terminal.

When both descriptors name the same file, novsh collects their writes in one
buffer and publishes the file after the command.

Supported streaming pipelines, such as `cat big.txt | head -n 1`, run in
separate processes connected by 4 KiB byte pipes. When `head` has enough
input, it closes its end of the pipe and novsh collects both stages before
displaying the next prompt. Other pipelines, including stages that change
the shell state or redirect intermediate standard output, use sequential
execution.

To cancel a background pipeline, run `kill <pid>` with the job PID printed
when the pipeline starts. novsh closes both ends of each pipe, collects the
stages and reports status 137 for the job.

### Exit status and fatal diagnostics

The shared values in `src/Process/ExitStatus.cs` are 0 for success, 1 for
command failure (also no match for grep), 2 for shell syntax errors or
invalid test invocation, 127 for an unknown command and 137 for a killed
process without its own exit code. Commands may return other codes.
A failed command does not imply a kernel panic.

An exception escaping a Novellium kernel lifecycle callback is reported
on screen and rethrown to Cosmos. Reporting builds also emit a tagged COM1
panic record with the phase and message. The host reports `PANIC` only for
a complete record or a Cosmos panic banner with its halt message in the
serial capture. Native failures that leave neither signal remain a
`TIMEOUT` or `QEMU_ERROR`. Inspect the raw capture in that case.

## Pre-built Images

For immediate testing without building from source:
- **Bootable ISO:** [Novellium 0.2.0 x86_64](dist/Novellium.iso).
- **Storage disk:** [disk.gz](disk.gz) contains a clean 512 MiB Ext2 image. Novellium creates its directory tree and release files on first boot. Keep an existing working disk to retain its data.
  - When cloning from Git, unpack the compressed image:
    ```bash
    gzip -d -k disk.gz
    ```

## Build & Run

### Prerequisites
- .NET 10.0 SDK
- Cosmos SDK 3.0.88
- Clang / LLVM & `xorriso`

### Build
```bash
PATH="$HOME/.dotnet/tools:$PATH" dotnet build
```
Output ISO: `bin/Debug/net10.0/linux-x64/cosmos/Novellium.iso`

In VS Code, the **Build x64** task publishes `output-x64/Novellium.iso`. Use the Cosmos extension to boot that image with the 512 MiB `disk` attached as AHCI.

### Run (QEMU)

Launch Novellium with the AHCI SATA storage controller, the 512 MiB disk image, and the bootable ISO:

```bash
qemu-system-x86_64 \
    -enable-kvm \
    -cpu host \
    -smp 2 \
    -m 512M \
    -vga virtio \
    -display sdl,gl=on \
    -device ahci,id=ahci \
    -drive id=disk,file=disk,format=raw,if=none \
    -device ide-hd,drive=disk,bus=ahci.0 \
    -cdrom bin/Debug/net10.0/linux-x64/cosmos/Novellium.iso \
    -boot d
```

> **Display Fallback:** If SDL or OpenGL is not installed on your host, use `-display gtk` or omit the `-display` option.
>
> Enter `test` at the Novellium prompt to run the integration suite.

### Headless x64 regression

Use Linux, Python 3.11+, QEMU (including `qemu-img`), Git, the x64 build
prerequisites and the extracted 512 MiB raw Ext2 image named `disk`.
Keep the source image idle during the run. From the repository root:

```bash
python3 tools/test.py --runs 10
```

If another VM has the raw disk open, extract an independent copy from
`disk.gz` and pass its path through `--disk-image`. The runner creates a
fresh qcow2 overlay per boot and checks the backing image hash.

The VS Code task **Regression x64 (10 boots)** runs the same command.
Defaults are one boot, `--boot-timeout 60` and `--test-timeout 300` (seconds).

Use `python3 tools/test.py --mode shuffle --runs 10` to reorder dependent
groups in a valid sequence. Use `--seed 847291` to reproduce a particular
order. Each subsequent boot increments the seed, wrapping at 2147483647.

Use `python3 tools/test.py --mode stress --rounds 10 --runs 1` for repeated
load inside one VM. Each boot starts with a fresh overlay. Each round starts
eight children and collects their exit codes, exercises 1024 page insertions
in a 128-slot cache, and rewrites and appends to a temporary Ext2 file four
times. The suite stops after a failed round. The report counts completed
rounds separately from individual checks. The timeout covers all rounds
in one boot. Increase it for longer sessions. Stress accepts 1–100 rounds
(default 10) and runs independently of the 159 regression checks.
Inside novsh the commands are `test stress 10` and `test shuffle 847291`.
The runner publishes one Debug ISO with `-p:NovelliumTestReporting=true`.
Each headless VM uses two CPUs, 512 MiB RAM and an independent temporary
qcow2 overlay backed by the raw disk on AHCI. QMP sends the selected
`test` command after the first shell prompt. The VM stops after the next prompt
or on failure. Only the runner's own QEMU process is terminated.

The runner prints a compact Russian summary and a local link to `report.html`
under `test-results/`. Expand a run to see its checks and logs. Failed runs
open automatically. To refresh the HTML and text views from saved JSON
without starting QEMU, run `python3 tools/report.py test-results/<series-id>`.

Inspect
`summary.json` for hashes, versions and timings, `report.txt` for the
overall verdict, and each run's `events.log`, `result.json`, `qemu.log`
and binary `serial.log` for evidence. COM1 carries ASCII Cosmos diagnostics
and high-bit-tagged NV1 records so concurrent diagnostics can be filtered
out. Use ASCII check names and update `tools/checks.txt` in execution order
when changing the suite. The runner requires an exact match, zero failures,
exit code zero and a new prompt. Any failed attempt or disk hash change
returns a nonzero process status. Build errors are recorded in `build.log`.

To exercise the runner's failure paths on a completed series with a passing
first run, use `python3 tools/verify_runner.py test-results/<series-id>`.
This replays altered transcripts and boots separate VMs for missing disk,
timeout and forced termination. Results are saved under `negative/`.

The suite pauses syslogd disk flushing. These results do not cover concurrent
log writes, power loss or sustained stress. Rebuild normally before using
the intermediate ISO in `bin/` for interactive work.

### Dashboard acceptance in QEMU

Pass the reporting ISO from a regression run and a new output directory
to the dashboard test.

```bash
python3 tools/test_tui.py test-results/<series-id>/build/Novellium.iso test-results/tui
```

The test drives the guest via QMP with and without the Ext2 disk. It saves
framebuffer captures and checks focus, refresh, completion of a background
job, return to novsh and rejection of pipeline, background and redirected
dashboard invocations. Use `--cycles 50 --focus-switches 100` to repeat
opening, closing and switching panels in the same guest.
