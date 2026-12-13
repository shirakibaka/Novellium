"""Exercise the failure paths against an existing regression build and log."""
import json
import sys
import time
from pathlib import Path
from test import panic_evidence, run, save, transcript, verdict


def verify(series):
    source = series / 'run-001/serial.log'
    events = transcript(source)
    control = json.loads((source.parent / 'result.json').read_text())
    seed, rounds = control.get('seed'), control.get('rounds')
    summary = json.loads((series / 'summary.json').read_text())
    checks = summary['checks']
    if verdict(events, seed, rounds, checks) != 'PASS':
        raise SystemExit('Expected a complete passing run-001 as the control')
    dest = series / 'negative'
    if dest.exists():
        dest = series / f'negative-{time.time_ns()}'
    dest.mkdir()
    print(dest, flush=True)
    iso = series / 'build/Novellium.iso'
    failed = events.copy()
    first = next(i for i, e in enumerate(events) if e.startswith('check '))
    failed[first] = failed[first].replace('check 1 1 ', 'check 1 0 ')
    cases = {
        'original': (events, 'PASS'),
        'kernel_panic': (events[:first] + ['panic run fatal error'], 'PANIC'),
        'command_exception': (events[:first] + ['exception test failure'], 'FAIL'),
        'truncated': (events[:-1], 'INCOMPLETE'),
        'missing': (events[:first] + events[first + 1:], 'INCOMPLETE'),
        'duplicate': (events[:first + 1] + events[first:], 'INCOMPLETE'),
        'false_total': (failed, 'FAIL'),
        'wrong_exit': (events[:-2] + ['exit 1', 'ready'], 'INCOMPLETE'),
        'wrong_count': (events[:-3] + ['total 1 0'] + events[-2:], 'INCOMPLETE'),
    }
    if seed:
        cases['wrong_seed'] = (events[:4] + ['shuffle 0'] + events[5:], 'INCOMPLETE')
        swapped = events.copy()
        groups = [i for i, event in enumerate(events) if event.startswith('group ')]
        a, b = groups[:2]
        swapped[a], swapped[b] = swapped[b], swapped[a]
        cases['wrong_order'] = (swapped, 'INCOMPLETE')
    if rounds:
        cases['wrong_rounds'] = (events[:4] + ['stress 0'] + events[5:], 'INCOMPLETE')
        cases['missing_round'] = (events[:5] + events[6:], 'INCOMPLETE')
        cases['wrong_round'] = (events[:5] + ['round 2'] + events[6:], 'INCOMPLETE')
    results = {name: (verdict(data, seed, rounds, checks), expected) for name, (data, expected) in cases.items()}
    marker = b'=' * 40 + b'\nKERNEL PANIC\nSystem halted.\n'
    tagged = bytes(c | 128 for c in b'\nNV1 panic boot fatal error\n')
    for name, raw, expected in [('cosmos_banner', marker, True), ('tagged', tagged, True),
                                ('truncated_panic', tagged[:-1], False),
                                ('ordinary_text', b'KERNEL PANIC\n', False)]:
        results[name] = (bool(panic_evidence(raw)), expected)
    disk_image = summary.get('options', {}).get('disk_image')
    for name, timeout, options, expected in [
        ('no_disk', 30, dict(disk=False), 'BOOT_ERROR'),
        ('timeout', 0.001, {}, 'TIMEOUT'),
        ('crash', 30, dict(crash=True), 'QEMU_ERROR'),
    ]:
        result = run(dest / name, iso, 60, timeout, seed=seed, rounds=rounds, disk_image=disk_image, **options)
        results[name] = (result['status'], expected)
    save(dest / 'results.json', results)
    print(results)
    return int(any(actual != expected for actual, expected in results.values()))


if __name__ == '__main__':
    raise SystemExit(verify(Path(sys.argv[1])))
