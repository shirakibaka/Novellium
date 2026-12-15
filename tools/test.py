#!/usr/bin/env python3
"""Run the real novsh test command via QMP and verify its COM1 transcript."""
import argparse
import hashlib
import json
import math
import os
from pathlib import Path
import secrets
import selectors
import socket
import subprocess as sp
import tempfile
import time

if __package__:
    from .report import render
else:
    from report import render

ROOT = Path(__file__).resolve().parents[1]
CHECKS = Path(__file__).with_name('checks.txt').read_text().splitlines()
CLOCK = time.monotonic
UNTAG = bytes(i & 127 for i in range(256))
ASCII = bytes(range(128))
QEMU = ['qemu-system-x86_64', '-M', 'pc', '-cpu', 'qemu64', '-m', '512M',
        '-smp', '2', '-display', 'none', '-nic', 'none', '-serial', 'stdio',
        '-monitor', 'none', '-no-reboot']


def save(path, data):
    path.write_text(json.dumps(data, indent=2) + '\n')


def digest(path):
    with path.open('rb') as f:
        return hashlib.file_digest(f, 'sha256').hexdigest()


def transcript(path):
    """Replay the complete raw capture, rejecting partial or extra frames."""
    data = path.read_bytes().translate(UNTAG, ASCII)
    if not data.startswith(b'\nNV1 ') or not data.endswith(b'\n'):
        return []
    return data[5:-1].decode('ascii').split('\n\nNV1 ')


# Independent oracle for the guest's scheduler. Slices refer to checks.txt.
GROUPS = {
    'kernel': (6, ()),
    'processes': (13, ('kernel',)),
    'paths': (13, ('kernel',)),
    'ext2': (9, ('kernel',)),
    'workflow': (12, ('processes', 'ext2', 'cd', 'files')),
    'cd': (10, ('paths',)),
    'files': (12, ('paths', 'ext2')),
    'system': (8, ('kernel',)),
    'unix': (34, ('processes', 'ext2')),
    'byte-pipe': (4, ('processes',)),
    'find': (7, ('ext2', 'files')),
    'copy': (4, ('ext2', 'files')),
    'clock': (8, ('kernel',)),
    'dd': (7, ('ext2', 'clock')),
    'vfs': (12, ('ext2', 'clock')),
}


def shuffle(seed):
    order = []
    while len(order) < len(GROUPS):
        ready = [name for name, (_, deps) in GROUPS.items()
                 if name not in order and all(d in order for d in deps)]
        if not ready:
            raise ValueError('Cycle in test dependencies')
        seed ^= (seed << 13) & 0xffffffff
        seed ^= seed >> 17
        seed ^= (seed << 5) & 0xffffffff
        order.append(ready[seed % len(ready)])
    return order


def stress_suite(rounds):
    events = [f'stress {rounds}']
    index = 0
    for number in range(1, rounds + 1):
        events.append(f'round {number}')
        for task in ('process burst', 'cache churn', 'Ext2 rewrite'):
            index += 1
            events.append(f'check {index} 1 Round {number} {task}')
    return events


def expected_suite(seed, rounds=None, checks=CHECKS):
    if rounds:
        return stress_suite(rounds)
    if not seed:
        return [f'check {i} 1 {name}' for i, name in enumerate(checks, 1)]
    blocks = {}
    offset = 0
    for name, (size, _) in GROUPS.items():
        blocks[name] = checks[offset:offset + size]
        offset += size
    if offset != len(checks):
        raise ValueError('Update GROUPS to match checks.txt')
    events = [f'shuffle {seed}']
    index = 0
    for group in shuffle(seed):
        events.append('group ' + group)
        for check in blocks[group]:
            index += 1
            events.append(f'check {index} 1 {check}')
    return events


def is_panic(event):
    return event.startswith(('panic boot ', 'panic run ', 'panic shutdown '))


def panic_evidence(raw):
    # A complete tagged record can survive a simultaneous QMP disconnect.
    frames = raw.translate(UNTAG, ASCII).split(b'\n')
    for frame in frames[:-1]:
        if frame.startswith(b'NV1 ') and is_panic(frame[4:].decode('ascii')):
            return frame[4:].decode('ascii')
    # A lone mention in a console/log message does not confirm a Cosmos panic.
    lines = raw.translate(None, bytes(range(128, 256))).splitlines()
    for i, line in enumerate(lines):
        if (line.strip() == b'KERNEL PANIC' and i > 0
                and lines[i - 1].strip() == b'=' * 40
                and any(s.strip() == b'System halted.' for s in lines[i + 1:i + 33])):
            return 'Cosmos: KERNEL PANIC / System halted.'
    return None


def verdict(events, seed=None, rounds=None, checks=CHECKS):
    if any(is_panic(event) for event in events):
        return 'PANIC'
    if any(e.startswith('mount-error') for e in events):
        return 'BOOT_ERROR'
    if any(e.startswith('exception ') or (e.startswith('check ') and
           e.split(' ', 3)[2:3] == ['0']) for e in events):
        return 'FAIL'
    expected = ['boot', 'mounted', 'ready', 'start']
    suite = expected_suite(seed, rounds, checks)
    expected.extend(suite)
    count = sum(event.startswith('check ') for event in suite)
    expected.extend([f'total {count} 0', 'exit 0', 'ready'])
    if count and events == expected:
        return 'PASS'
    return 'INCOMPLETE'


def drive(vm, control, log, result, boot_timeout, test_timeout, started):
    events = result['events']
    deadline = started + boot_timeout
    sent = None
    negotiated = False
    keys = []
    next_key = 0
    pending = {control: b'', vm.stdout: b''}

    def send(command, **args):
        control.sendall(json.dumps(dict(execute=command, arguments=args)).encode() + b'\n')

    with selectors.DefaultSelector() as selector:
        for fd in pending:
            selector.register(fd, selectors.EVENT_READ)
        while True:
            remaining = deadline - CLOCK()
            if remaining <= 0:
                return 'TIMEOUT'
            # Bound bursts to fit the emulated PS/2 FIFO. Keep draining COM1
            # while QEMU releases the previous chord and novsh polls input.
            if keys:
                if CLOCK() >= next_key:
                    send('send-key', keys=keys[:4], **{'hold-time': 30})
                    del keys[:4]
                    next_key = CLOCK() + 0.12
                if keys:
                    remaining = min(remaining, max(0, next_key - CLOCK()))
            for key, _ in selector.select(remaining):
                fd = key.fileobj
                data = os.read(fd.fileno(), 65536)
                if not data:
                    return 'QEMU_ERROR'
                if fd is vm.stdout:
                    log.write(data)
                    data = data.translate(UNTAG, ASCII)
                    if not data:
                        continue
                lines = (pending[fd] + data).split(b'\n')
                pending[fd] = lines.pop()
                for line in lines:
                    if fd is control:
                        msg = json.loads(line)
                        if 'QMP' in msg:
                            send('qmp_capabilities')
                        elif 'error' in msg:
                            result['error'] = msg['error']
                            return 'QEMU_ERROR'
                        elif 'return' in msg:
                            negotiated = True
                        continue
                    if not line.startswith(b'NV1 '):
                        continue
                    event = line[4:].rstrip(b'\r').decode('ascii', 'replace')
                    events.append(event)
                    if is_panic(event):
                        result['panic'] = event
                        return 'PANIC'
                    if event.startswith('mount-error'):
                        return 'BOOT_ERROR'
                    if event == 'ready':
                        if sent is not None:
                            result['test_s'] = CLOCK() - sent
                            return verdict(events, result.get('seed'), result.get('rounds'))
                        if events != ['boot', 'mounted', 'ready'] or not negotiated:
                            return 'INCOMPLETE'
                        sent = CLOCK()
                        result['boot_s'] = sent - started
                        deadline = sent + test_timeout
                        codes = ['spc' if c == ' ' else c for c in result['input']] + ['ret']
                        keys = [dict(type='qcode', data=k) for k in codes]


def run(directory, iso, boot_timeout, test_timeout, disk=True, crash=False, seed=None, rounds=None, disk_image=None):
    directory.mkdir()
    result = dict(events=[], status='QEMU_ERROR', input='test')
    if seed:
        result.update(seed=seed, order=shuffle(seed), input=f'test shuffle {seed}')
    elif rounds:
        result.update(rounds=rounds, input=f'test stress {rounds}')
    started = CLOCK()
    cpu = time.process_time()
    try:
        with (directory / 'serial.log').open('wb') as log, (directory / 'qemu.log').open('wb') as err, \
                socket.socket(socket.AF_UNIX) as server, tempfile.TemporaryDirectory() as tmp:
            server.bind(tmp + "/control")
            server.listen(1)
            server.settimeout(boot_timeout)
            cmd = QEMU + ['-cdrom', str(iso), '-qmp', f'unix:{tmp}/control,server=off']
            if disk:
                overlay = Path(tmp) / 'disk.qcow2'
                sp.run(['qemu-img', 'create', '-q', '-f', 'qcow2', '-F', 'raw',
                        '-b', str(disk_image or ROOT / 'disk'), overlay], check=True, stderr=err)
                cmd += ['-device', 'ahci,id=ahci', '-drive',
                        f'id=disk,file={overlay},format=qcow2,if=none',
                        '-device', 'ide-hd,drive=disk,bus=ahci.0']
            result['command'] = cmd
            boot_start = CLOCK()
            with sp.Popen(cmd, stdin=sp.DEVNULL, stdout=sp.PIPE, stderr=err,
                          close_fds=True) as vm:
                try:
                    host, _ = server.accept()
                    with host:
                        if crash:
                            vm.kill()
                        result['status'] = drive(vm, host, log, result, boot_timeout, test_timeout, boot_start)
                except TimeoutError:
                    result['status'] = 'TIMEOUT' if vm.poll() is None else 'QEMU_ERROR'
                finally:
                    if vm.poll() is None:
                        vm.terminate()
                    elif result['status'] == 'PASS':
                        result['status'] = 'QEMU_ERROR'
                    try:
                        tail, _ = vm.communicate(timeout=3)
                    except sp.TimeoutExpired:
                        vm.kill()
                        tail, _ = vm.communicate()
                        result['status'] = 'QEMU_ERROR'
                    log.write(tail)
                    result['qemu_returncode'] = vm.returncode
                    if vm.returncode != 0 and result['status'] == 'PASS':
                        result['status'] = 'QEMU_ERROR'
        if result['status'] == 'PASS' and transcript(directory / 'serial.log') != result['events']:
            result.update(status='INCOMPLETE', error='Raw capture differs from live events')
    except (OSError, ValueError, sp.SubprocessError) as exc:
        result.update(status='QEMU_ERROR', error=str(exc))
    capture = directory / 'serial.log'
    if capture.is_file():
        evidence = result.get('panic') or panic_evidence(capture.read_bytes())
        if evidence:
            result.update(status='PANIC', panic=evidence)
    result.update(elapsed_s=CLOCK() - started, python_cpu_s=time.process_time() - cpu)
    (directory / "events.log").write_text("".join(e + "\n" for e in result["events"]))
    save(directory / 'result.json', result)
    print(directory.name, result['status'], round(result['elapsed_s'], 2), flush=True)
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--mode', choices=['regression', 'shuffle', 'stress'], default='regression')
    parser.add_argument('--rounds', type=int, help='stress rounds per boot (1..100, default 10)')
    parser.add_argument('--seed', type=int, help='first shuffle seed (1..2147483647)')
    parser.add_argument('--disk-image', help='raw Ext2 backing image (default: repository disk)')
    parser.add_argument('--runs', type=int, default=1)
    parser.add_argument('--boot-timeout', type=float, default=60)
    parser.add_argument('--test-timeout', type=float, default=300)
    args = parser.parse_args()
    if args.runs < 1 or any(not math.isfinite(t) or t <= 0 for t in (args.boot_timeout, args.test_timeout)):
        parser.error('runs and timeouts must be positive and finite')
    if args.seed is not None and (args.mode != 'shuffle' or not 1 <= args.seed <= 2147483647):
        parser.error('--seed requires shuffle mode and a value in 1..2147483647')
    if args.rounds is not None and (args.mode != 'stress' or not 1 <= args.rounds <= 100):
        parser.error('--rounds requires stress mode and a value in 1..100')
    checks = CHECKS
    if args.mode == 'stress':
        args.rounds = args.rounds or 10
        checks = [event.split(' ', 3)[3] for event in stress_suite(args.rounds)
                  if event.startswith('check ')]
        print(f'Stress: {args.rounds} rounds per boot', flush=True)
    if args.mode == 'shuffle':
        args.seed = args.seed or secrets.randbelow(2147483647) + 1
        expected_suite(args.seed)
        print(f'Shuffle seed {args.seed}', flush=True)
    disk = Path(args.disk_image).resolve() if args.disk_image else ROOT / 'disk'
    if args.disk_image:
        args.disk_image = str(disk)
    if not disk.is_file():
        parser.error(f'raw Ext2 image not found: {disk}')
    os.chdir(ROOT)
    out = ROOT / 'test-results' / str(time.time_ns())
    out.mkdir(parents=True)
    print(out, flush=True)
    summary = dict(options=vars(args), runs=[], status='ERROR',
                   git=sp.check_output(['git', 'rev-parse', 'HEAD'], text=True).strip(),
                   changes=sp.check_output(['git', 'status', '--short'], text=True).splitlines(),
                   qemu=sp.check_output([QEMU[0], '--version'], text=True).splitlines()[0],
                   checks=checks)
    save(out / 'summary.json', summary)
    build = ['dotnet', 'publish', '-c', 'Debug', '-r', 'linux-x64', '-o', str(out / 'build'),
             '-p:NovelliumTestReporting=true', '-p:UseSharedCompilation=false', '-p:NuGetAudit=false']
    env = os.environ.copy()
    env['PATH'] += os.pathsep + str(Path.home() / '.dotnet/tools')
    started = CLOCK()
    with (out / 'build.log').open('wb') as log:
        sp.run(build, env=env, stdout=log, stderr=sp.STDOUT, check=True)
    summary['build_s'] = CLOCK() - started
    iso = out / 'build/Novellium.iso'
    summary['iso_sha256'] = digest(iso)
    summary['before'] = digest(disk)
    runs = summary['runs']
    started = CLOCK()
    cpu = time.process_time()
    try:
        for i in range(1, args.runs + 1):
            seed = (args.seed + i - 2) % 2147483647 + 1 if args.seed else None
            result = run(out / f'run-{i:03}', iso, args.boot_timeout, args.test_timeout,
                         seed=seed, rounds=args.rounds, disk_image=disk)
            runs.append({k: v for k, v in result.items() if k not in ('events', 'command')})
            save(out / 'summary.json', summary)
    finally:
        summary['python_cpu_s'] = time.process_time() - cpu
        summary['series_s'] = CLOCK() - started
        summary['after'] = digest(disk)
        save(out / 'summary.json', summary)
    passed = sum(r['status'] == 'PASS' for r in runs)
    ok = passed == args.runs and summary['after'] == summary['before']
    summary['status'] = 'PASS' if ok else 'FAIL'
    save(out / 'summary.json', summary)
    render(out)
    return int(not ok)


if __name__ == '__main__':
    raise SystemExit(main())
