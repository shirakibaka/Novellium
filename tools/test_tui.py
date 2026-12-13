#!/usr/bin/env python3
"""Exercise dashboard through PS/2 input and capture the guest framebuffer."""
import argparse
import json
from pathlib import Path
import socket
import subprocess as sp
import tempfile
import time

from test import QEMU, ROOT, ASCII, UNTAG, digest


class Guest:
    def __init__(self, control, serial, directory):
        self.control = control
        self.serial = serial
        self.directory = directory
        self.pending = b''
        self.events = []
        self.receive(lambda message: 'QMP' in message)
        self.call('qmp_capabilities')

    def receive(self, predicate):
        while line := self.control.readline():
            message = json.loads(line)
            if 'error' in message:
                raise RuntimeError(message['error'])
            if predicate(message):
                return
        raise RuntimeError('QMP disconnected')

    def call(self, operation, **arguments):
        self.control.write(json.dumps(dict(execute=operation, arguments=arguments)).encode() + b'\n')
        self.control.flush()
        self.receive(lambda message: 'return' in message)

    def key(self, *codes):
        self.call('send-key', keys=[dict(type='qcode', data=code) for code in codes],
                  **{'hold-time': 30})
        time.sleep(0.09)

    def type(self, text):
        special = {' ': ('spc',), '/': ('slash',), '&': ('shift', '7'),
                   '>': ('shift', 'dot'), '<': ('shift', 'comma'),
                   '|': ('shift', 'backslash'), '-': ('minus',)}
        for character in text:
            self.key(*special.get(character, (character,)))

    def command(self, text):
        self.type(text)
        self.key('ret')

    def wait(self, expected, timeout=20):
        until = time.monotonic() + timeout
        while time.monotonic() < until:
            lines = (self.pending + self.serial.read().translate(UNTAG, ASCII)).split(b'\n')
            self.pending = lines.pop()
            self.events.extend(line[4:].decode() for line in lines if line.startswith(b'NV1 '))
            while self.events:
                event = self.events.pop(0)
                if event.startswith('panic '):
                    raise RuntimeError(event)
                if event.startswith(expected):
                    print(event, flush=True)
                    return
            time.sleep(0.05)
        raise TimeoutError(f'No guest event matching {expected!r}')

    def screenshot(self, name):
        self.call('screendump', filename=str(self.directory / f'{name}.ppm'))


def exercise(guest, disk, cycles, focus_switches):
    guest.wait('mounted' if disk else 'mount-error')
    guest.wait('ready')
    guest.screenshot('boot')
    if disk:
        guest.command('help')
        guest.wait('ready')
        guest.screenshot('help-report')
        guest.command('dmesg')
        guest.wait('ready')
        guest.screenshot('log-report')
        guest.command('help > /tmp/help-output')
        guest.wait('ready')
        guest.command('head -n 2 /tmp/help-output')
        guest.wait('ready')
        guest.screenshot('plain-help')

    if not disk:
        guest.command('dashboard')
        guest.wait('dashboard open ')
        guest.screenshot('no-root')
        guest.key('esc')
        guest.wait('dashboard closed')
        guest.wait('ready')
        return

    guest.command('dashboard --help')
    guest.wait('ready')

    for command in ('dashboard &', 'dashboard | cat', 'cat | dashboard',
                    'dashboard > /tmp/tui', 'dashboard >> /tmp/tui', 'dashboard < /etc/version'):
        guest.command(command)
        guest.wait('terminal required dashboard')
        guest.wait('ready')

    guest.command('cd /tmp')
    guest.wait('ready')
    guest.command('sleep 9 | echo background &')
    guest.wait('ready')
    guest.command('dashboard')
    guest.wait('dashboard open ')
    guest.screenshot('catalog')
    guest.key('tab')
    guest.wait('dashboard focus BootLog')
    guest.screenshot('log')
    guest.key('shift', 'tab')
    guest.wait('dashboard focus Catalog')
    guest.key('3')
    guest.wait('dashboard focus Jobs')
    guest.screenshot('running')
    guest.wait('dashboard [')
    guest.key('r')
    guest.wait('dashboard refreshed')
    guest.screenshot('done')
    guest.key('esc')
    guest.wait('dashboard closed')
    guest.wait('ready')
    guest.command('pwd')
    guest.wait('ready')
    guest.screenshot('shell')

    guest.command('sleep 4 &')
    guest.wait('ready')
    guest.type('cat /etc/')
    time.sleep(5)
    guest.screenshot('draft-restored')
    guest.command('version')
    guest.wait('ready')
    guest.screenshot('draft-executed')

    if focus_switches:
        guest.command('dashboard')
        guest.wait('dashboard open ')
        order = ('BootLog', 'Jobs', 'Catalog')
        for index in range(focus_switches):
            guest.key('tab')
            guest.wait('dashboard focus ' + order[index % len(order)])
        guest.key('esc')
        guest.wait('dashboard closed')
        guest.wait('ready')

    for _ in range(cycles):
        guest.command('dashboard')
        guest.wait('dashboard open ')
        guest.key('esc')
        guest.wait('dashboard closed')
        guest.wait('ready')


def run(iso, directory, disk, cycles=0, focus_switches=0, disk_image=ROOT / 'disk'):
    directory.mkdir()
    with tempfile.TemporaryDirectory() as temp, socket.socket(socket.AF_UNIX) as server:
        endpoint = temp + '/qmp'
        server.bind(endpoint)
        server.listen(1)
        server.settimeout(30)
        args = QEMU + ['-cdrom', str(iso), '-qmp', f'unix:{endpoint},server=off']
        if disk:
            overlay = Path(temp) / 'disk.qcow2'
            sp.run(['qemu-img', 'create', '-q', '-f', 'qcow2', '-F', 'raw',
                    '-b', str(disk_image), overlay], check=True)
            args += ['-device', 'ahci,id=ahci', '-drive',
                     f'id=disk,file={overlay},format=qcow2,if=none',
                     '-device', 'ide-hd,drive=disk,bus=ahci.0']
        serial_path = directory / 'serial.log'
        with serial_path.open('wb') as output, serial_path.open('rb') as serial, \
                (directory / 'qemu.log').open('wb') as errors, \
                sp.Popen(args, stdin=sp.DEVNULL, stdout=output, stderr=errors) as process:
            try:
                connection, _ = server.accept()
                with connection:
                    connection.settimeout(20)
                    with connection.makefile('rwb') as control:
                        guest = Guest(control, serial, directory)
                        try:
                            exercise(guest, disk, cycles, focus_switches)
                        except (RuntimeError, TimeoutError):
                            guest.screenshot('failure')
                            raise
            finally:
                process.terminate()
                try:
                    process.wait(timeout=3)
                except sp.TimeoutExpired:
                    process.kill()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('iso', type=Path, help='ISO built with NovelliumTestReporting=true')
    parser.add_argument('output', type=Path, help='new directory for logs and screenshots')
    parser.add_argument('--disk-image', type=Path, default=ROOT / 'disk', help='raw Ext2 backing image')
    parser.add_argument('--cycles', type=int, default=0, help='additional open and close cycles')
    parser.add_argument('--focus-switches', type=int, default=0, help='extra Tab presses in one session')
    args = parser.parse_args()
    if args.cycles < 0 or args.focus_switches < 0:
        parser.error('repeat counts must be non-negative')
    args.output.mkdir()
    disk_image = args.disk_image.resolve()
    original = digest(disk_image)
    run(args.iso.resolve(), args.output.resolve() / 'with-disk', True,
        args.cycles, args.focus_switches, disk_image)
    run(args.iso.resolve(), args.output.resolve() / 'without-disk', False)
    if original != digest(disk_image):
        raise RuntimeError('Original disk was modified')


if __name__ == '__main__':
    main()
