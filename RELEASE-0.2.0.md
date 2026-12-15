## Novellium 0.2.0 · Streams

Novellium 0.2.0 brings parallel text pipelines, separate error output and a new terminal dashboard to the x86_64 shell.

### What's new

- **Parallel pipelines.** Supported commands run in separate processes connected by 4 KiB byte pipes. In `cat big.txt | head -n 1`, the reader closes after one line and the writer stops reading early. The shell collects both processes before returning to the prompt.
- **Standard streams.** Each process has descriptors for stdin, stdout and stderr. Use `2> errors.txt` to capture diagnostics or `2>&1` to send them to the current stdout destination. Redirections apply from left to right.
- **Job control.** Run `kill <pid>` with the background job PID to cancel a pipeline, including stages waiting on an empty or full buffer. Use `wait <pid>` to collect status 137.
- **Terminal.** The new `dashboard` displays the current directory, system log and jobs. The shell uses Spleen 8×16, frames long interactive reports and restores typed commands after background notifications. The `root:~/ $` prompt highlights the current path in cyan.
- **Storage.** File utilities read pages on demand, cache keys preserve case and file replacement uses a temporary file followed by flush and rename. The log daemon retries partial writes in order and reports dropped entries.
- **Diagnostics.** Boot failures include the mount error. The QEMU runner supports regression, seeded shuffle, stress tests and HTML reports.

### Getting started

Download **Novellium-0.2.0-x86_64.zip** from the release assets. Extract it and run these commands from the extracted directory on Linux.

```sh
sha256sum -c SHA256SUMS
gzip -dk disk.gz
qemu-system-x86_64 -M pc -cpu qemu64 -m 512M -smp 2 -boot d \
  -cdrom Novellium.iso -device ahci,id=ahci \
  -drive id=disk,file=disk,format=raw,if=none \
  -device ide-hd,drive=disk,bus=ahci.0
```

The archive includes a Release ISO and a clean 512 MiB Ext2 disk. First boot creates the system directories and release files. To upgrade an existing installation, attach your existing disk to the new ISO. The system updates the stock 0.1.0 version files at startup.

### Verification and limitations

The Release ISO booted twice in QEMU and retained a file across boots. The diagnostic build passed 159 checks on each of three boots. Interactive checks covered blocked readers and writers, cancellation, EOF, error redirection and dashboard operation with and without a disk.

Pipelines that change shell state or redirect intermediate stdout still run sequentially. File redirection buffers output until command completion. The built-in suite pauses syslogd disk writes. Concurrent log writes, prolonged mixed workloads and disk fault handling still need dedicated validation.

[Full comparison with the previous main branch](https://github.com/shirakibaka/Novellium/compare/eb25ee2...v0.2.0)
