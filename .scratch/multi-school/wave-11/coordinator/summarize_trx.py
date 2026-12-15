#!/usr/bin/env python3
"""Wave-11 coordinator: inventory preserved TRX files (counters + sha256)
and extract O06 measurement lines. Read-only; prints JSON to stdout."""
import hashlib
import json
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

root = Path(sys.argv[1]) if len(sys.argv) > 1 else Path('.scratch/multi-school/wave-11/coordinator-runs')
out = []
for trx in sorted(root.rglob('*.trx')):
    data = trx.read_bytes()
    sha = hashlib.sha256(data).hexdigest().upper()
    counters = {}
    results = []
    try:
        tree = ET.parse(trx)
        for el in tree.getroot().iter():
            if el.tag.rsplit('}', 1)[-1] == 'Counters':
                counters = dict(el.attrib)
            if el.tag.rsplit('}', 1)[-1] == 'UnitTestResult':
                stdout_el = None
                for child in el.iter():
                    if child.tag.rsplit('}', 1)[-1] == 'StdOut':
                        stdout_el = child
                results.append({
                    'testName': el.get('testName'),
                    'outcome': el.get('outcome'),
                    'duration': el.get('duration'),
                    'stdoutHead': (stdout_el.text or '')[:2000] if stdout_el is not None and stdout_el.text else '',
                })
    except Exception as exc:  # keep inventory honest even on parse issues
        counters = {'parseError': str(exc)}
    out.append({
        'file': str(trx.relative_to(root.parent.parent.parent.parent)) if False else trx.name,
        'path': str(trx),
        'sha256': sha,
        'counters': counters,
        'results': results if trx.name.startswith('o06') or trx.name.startswith('t02') else len(results),
    })
print(json.dumps(out, ensure_ascii=False, indent=1))
