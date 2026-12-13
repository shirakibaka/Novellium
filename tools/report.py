"""Render a saved Novellium regression without rebuilding or starting QEMU."""
import json
from html import escape
from pathlib import Path
from statistics import mean
from string import Template


def seconds(value):
    if value is None:
        return '—'
    minutes, rest = divmod(round(value, 2), 60)
    return (f'{int(minutes)} мин ' if minutes else '') + f'{rest:.2f} с'


def inspect_run(folder, run, checks):
    """Count only unique, named checks from the manifest saved with this ISO."""
    events = json.loads((folder / 'result.json').read_text())['events']
    seen = {}
    names = set(checks)
    issues = []
    for event in events:
        if event.startswith('mount-error '):
            issues.append('Не удалось подключить Ext2 — ' + event[12:])
        if event.startswith('exception '):
            issues.append('Исключение — ' + event[10:])
        if not event.startswith('check '):
            continue
        parts = event.split(' ', 3)
        if len(parts) != 4 or not parts[1].isascii() or not parts[1].isdigit():
            issues.append(event)
            continue
        _, number, flag, name = parts
        idx = int(number)
        if not 1 <= idx <= len(checks) or name not in names or idx in seen:
            issues.append('Неожиданная запись — ' + event)
            continue
        names.remove(name)
        seen[idx] = flag
        if flag != '1':
            issues.append(f'№{idx} · {name}')
    if run['status'] == 'PANIC':
        issues.insert(0, 'Паника ядра · ' + run['panic'])
    if run['status'] == 'TIMEOUT':
        stage = 'выполнения test' if 'boot_s' in run else 'загрузки'
        issues.append('Истекло время ожидания ' + stage)
    if run['status'] == 'QEMU_ERROR' and run.get('qemu_returncode'):
        issues.append(f"QEMU завершился с кодом {run['qemu_returncode']}")
    if run.get('error'):
        issues.append(str(run['error']))
    if run['status'] != 'PASS' and not issues:
        issues.append('Последнее событие — ' + events[-1] if events else 'Событий COM1 нет')
    return sum(flag == '1' for flag in seen.values()), issues, events


def stress_progress(events, checks, rounds):
    """Only credit consecutive rounds with all three expected successes."""
    completed = 0
    labels = ('процессы', 'кэш', 'Ext2')
    stream = iter(events)
    if not any(e == f'stress {rounds}' for e in stream):
        return 0, 'Нет подтверждения старта нагрузки'
    for number in range(1, rounds + 1):
        if next(stream, None) != f'round {number}':
            return completed, f'Раунд {number} не подтверждён'
        for offset, label in enumerate(labels):
            idx = (number - 1) * 3 + offset
            if next(stream, None) != f'check {idx + 1} 1 {checks[idx]}':
                return completed, f'Раунд {number} · {label} · нет подтверждения успеха'
        completed += 1
    return completed, ''


def render(out):
    data = json.loads((out / 'summary.json').read_text())
    runs, checks = data['runs'], data['checks']
    count = data['options']['runs']
    mode = data['options'].get('mode', 'regression')
    info = mode
    if mode == 'shuffle':
        orders = {tuple(r['order']) for r in runs if r['status'] == 'PASS'}
        info += f" · seed {data['options']['seed']} · уникальных успешных порядков {len(orders)}"
    passed = sum(r['status'] == 'PASS' for r in runs)
    status = data['status']
    disk = 'нет данных'
    if data.get('before') and data.get('after'):
        disk = 'без изменений' if data['before'] == data['after'] else 'SHA-256 изменился'
    problems, rows = [], []
    successful_rounds = 0
    total = 0
    longest = max((r['elapsed_s'] for r in runs), default=0) or 1
    for i, run in enumerate(runs, 1):
        key = f'run-{i:03}'
        n, issues, events = inspect_run(out / key, run, checks)
        total += n
        state = run['status']
        if issues:
            problems.append(f'{key}  {state}  {issues[0]}')
        issues_html = ''.join(f'<p class="issue">{escape(note)}</p>' for note in issues)
        links = ' · '.join(f'<a href="{key}/{path}">{label}</a>' for path, label in
                           [('events.log', 'События'), ('qemu.log', 'QEMU'), ('serial.log', 'COM1'),
                            ('result.json', 'JSON')])
        text = escape('\n'.join(events))
        detail = badge = ''
        if mode == 'stress':
            rounds = int(data['options']['rounds'])
            done, note = stress_progress(events, checks, rounds)
            successful_rounds += done
            badge = f'<small>Раунды {done}/{rounds}</small>'
            detail = (f'<p>Успешные раунды · {done} из {rounds}</p>'
                      '<p>Каждый раунд · 8 дочерних процессов, 1024 записи в кэш, '
                      '4 цикла перезаписи и дозаписи на Ext2.</p>'
                      f'<code>python3 tools/test.py --mode stress --rounds {rounds}</code>')
            if note:
                detail += f'<p class="issue">{escape(note)}</p>'
                if issues:
                    problems[-1] += ' · ' + note
        if run.get('seed'):
            seed = int(run['seed'])
            badge = f'<small>seed {seed}</small>'
            actual = [event[6:] for event in events if event.startswith('group ')]
            detail = '<p>Порядок групп · ' + escape(' → '.join(actual) or '—') + '</p>'
            if actual != run['order']:
                detail += '<p>Ожидалось · ' + escape(' → '.join(run['order'])) + '</p>'
            detail += f'<code>python3 tools/test.py --mode shuffle --seed {seed}</code>'
            if issues:
                problems[-1] += f' · seed {seed}'
        width = 100 * run['elapsed_s'] / longest
        rows.append(f"""
        <details class="run {'good' if state == 'PASS' else 'bad'}" {'' if state == 'PASS' else 'open'}>
          <summary><b>#{i:02}</b><strong>{escape(state)}</strong><span>{n} / {len(checks)}</span>{badge}
            <i><s style="width:{width:.2f}%"></s></i><time>{seconds(run['elapsed_s'])}</time></summary>
          <div class="body">{issues_html}
            Загрузка {seconds(run.get('boot_s'))} · Тесты {seconds(run.get('test_s'))}
            {detail}<nav>{links}</nav>
            <details><summary>Все события и проверки</summary><pre>{text}</pre></details>
          </div>
        </details>""")
    if mode == 'stress':
        rounds = int(data['options']['rounds'])
        info += f' · {rounds} раундов на загрузку · успешно {successful_rounds}/{count * rounds}'
    if len(runs) < count:
        problems.append(f'Нет результатов для {count - len(runs)} из {count} запусков')
    series = data.get('series_s')
    cpu = data.get('python_cpu_s')
    cpu_share = f'{100 * cpu / series:.2f}%' if series and cpu is not None else '—'
    completed = [r for r in runs if r['status'] == 'PASS']
    def average(field):
        return seconds(mean(r[field] for r in completed)) if completed else '—'

    values = dict(info=escape(info), status=escape(status), tone='good' if status == 'PASS' else 'bad',
                  runs=f'{passed} / {count}', checks=f'{total} / {len(checks) * count}',
                  disk=disk, series=seconds(series), build=seconds(data.get('build_s')),
                  boot=average('boot_s'), test=average('test_s'), elapsed=average('elapsed_s'),
                  cpu=cpu_share, rows=''.join(rows), git=escape(data['git'][:10]),
                  dirty=' · локальные изменения' if data['changes'] else '',
                  qemu=escape(data['qemu']), iso=escape(data.get('iso_sha256', '—')))
    report = """Novellium  /  x64                           {status}
{info}
────────────────────────────────────────────────────
Успешные прогоны    {runs}
Проверки пройдены   {checks}
Диск Ext2           {disk}

Сборка              {build}
Серия               {series}    Python CPU  {cpu}
В среднем за успешный прогон  {elapsed}
  Загрузка {boot}  ·  Тесты {test}""".format(**values)
    if problems:
        report += '\n\nТребуют внимания\n' + '\n'.join(problems)
    report += '\n\nПодробности     report.html  ·  summary.json\n'
    template = Template(Path(__file__).with_name('report.html').read_text())
    (out / 'report.html').write_text(template.substitute(values))
    (out / 'report.txt').write_text(report)
    print('\n' + report + '\n' + (out / 'report.html').resolve().as_uri())


if __name__ == '__main__':
    import argparse
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('series', type=Path)
    render(parser.parse_args().series)
