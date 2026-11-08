import hashlib
import json
import pathlib
import re
import subprocess
import xml.etree.ElementTree as ET

root = pathlib.Path(__file__).resolve().parents[4]
feature = root / '.scratch/ssot-academic-context'
baseline = json.loads((feature / 'baseline/manifest.json').read_text(encoding='utf-8-sig'))
known = {item['Path']: item['SHA256'] for item in baseline}
snapshot_errors = [name for name, digest in known.items()
                   if not (feature / 'baseline/files' / name).is_file()
                   or hashlib.sha256((feature / 'baseline/files' / name).read_bytes()).hexdigest().upper() != digest]
print('Baseline snapshot mismatches:', len(snapshot_errors))
if snapshot_errors:
    raise SystemExit(snapshot_errors)
listed = subprocess.check_output(['git', 'ls-files', '-c', '-o', '--exclude-standard', '-z'], cwd=root).decode().split('\0')
scope = set(known) | {p for p in listed if p.startswith(('dotnet/src/', 'dotnet/tests/', 'docs/')) or p == 'GLOSSARY.md'}
delta = []
for name in sorted(scope):
    path = root / name
    if not path.is_file():
        if name in known:
            delta.append({'Kind': 'Missing', 'Path': name})
        continue
    digest = hashlib.sha256(path.read_bytes()).hexdigest().upper()
    kind = 'Added' if name not in known else 'Changed' if digest != known[name] else None
    if kind:
        delta.append({'Kind': kind, 'Path': name, 'SHA256': digest})
parent = feature / 'validation/parent'
(parent / 'delta.json').write_text(json.dumps(delta, indent=2) + '\n', encoding='utf-8')
print('Baseline entries:', len(known))
print('Delta:', {kind: sum(d['Kind'] == kind for d in delta) for kind in ('Changed', 'Added', 'Missing')})
print('Changed/added paths:')
for d in delta:
    print(d['Kind'], d['Path'])

ns = {'t': 'http://microsoft.com/schemas/VisualStudio/TeamTest/2010'}
totals = {}
for project in ('Domain', 'Application', 'Infrastructure', 'App'):
    path = parent / f'{project}.trx'
    if path.exists():
        tree = ET.parse(path)
        summary = tree.find('t:ResultSummary', ns)
        counters = summary.find('t:Counters', ns)
        totals[project] = {'outcome': summary.attrib['outcome'], **counters.attrib}
(parent / 'test-summary.json').write_text(json.dumps(totals, indent=2) + '\n', encoding='utf-8')
print('TRX counters:', json.dumps(totals))
tracked_delta = [d['Path'] for d in delta if d['Kind'] == 'Changed']
result = subprocess.run(['git', 'diff', '--check', '--', *tracked_delta], cwd=root, capture_output=True, text=True)
(parent / 'whitespace-check.log').write_text(result.stdout + result.stderr, encoding='utf-8')
print('git diff --check exit:', result.returncode)
link_errors = []
docs = [feature / 'implementation-report.md', feature / 'review-report.md', feature / 'resume.md',
        feature / 'core-review-disposition.md', feature / 'pages-review-disposition.md',
        *sorted((feature / 'issues').glob('*.md'))]
for doc in docs:
    for link in re.findall(r'\[[^\]]*\]\(([^)]+)\)', doc.read_text(encoding='utf-8-sig')):
        if ':' in link or link.startswith('#'):
            continue
        target = (doc.parent / link.split('#')[0]).resolve()
        if not target.exists():
            link_errors.append(f'{doc.relative_to(root)}: {link}')
(parent / 'documentation-link-check.json').write_text(json.dumps(link_errors, indent=2) + '\n', encoding='utf-8')
print('Broken local documentation links:', len(link_errors))
if link_errors:
    print('\n'.join(link_errors))
raise SystemExit(result.returncode or bool(link_errors))
