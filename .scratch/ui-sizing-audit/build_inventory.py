import csv
import json
import re
import subprocess
import sys
import unicodedata
from collections import Counter
from pathlib import Path
from xml.parsers import expat

ROOT = Path(__file__).resolve().parents[2]
OUT = Path(__file__).parent
SUFFIX = sys.argv[1] if len(sys.argv) > 1 else ''
FILES = subprocess.check_output(
    ['rg', '--files', 'dotnet/src', '-g', '*.xaml', '-g', '*.cs'], cwd=ROOT, text=True
).splitlines()
CONTROLS = {
    'Button', 'ToggleButton', 'RepeatButton', 'RadioButton', 'CheckBox', 'MenuItem',
    'TextBox', 'PasswordBox', 'ComboBox', 'DatePicker', 'SearchBox', 'DateRangePicker',
    'PagerControl', 'StatCard', 'FormField', 'Image', 'Path', 'DrawingImage',
}
SYMBOLS = set('▾▴◐☀☾×✕✖⌕⚙↻☰«‹›»')
rows = []
xaml_files = []

for relative in sorted(FILES):
    if not relative.endswith('.xaml'):
        continue
    xaml_files.append(relative.replace('\\', '/'))
    parser = expat.ParserCreate(namespace_separator='|')
    stack = []

    def start(name, attributes):
        tag = name.split('|')[-1]
        attrs = {key.split('|')[-1]: value for key, value in attributes.items()}
        icon = any(
            any(marker in value for marker in ('Icons.', 'Ui.Icon', 'FontIcons'))
            or any(0xE000 <= ord(char) <= 0xF8FF or char in SYMBOLS
                   or ord(char) >= 0x2000 and unicodedata.category(char).startswith('S') for char in value)
            for value in attrs.values()
        ) or any(key in attrs for key in ('Glyph', 'EmptyIcon'))
        chip = 'Ui.Chip' in attrs.get('Style', '')
        if icon or chip or tag in CONTROLS:
            rows.append({
                'id': f'{relative.replace(chr(92), "/")}:{parser.CurrentLineNumber}:{tag}',
                'file': relative.replace('\\', '/'),
                'line': parser.CurrentLineNumber,
                'element': tag,
                'icon': icon,
                'chip': chip,
                'ancestors': list(stack),
                'attributes': attrs,
            })
        stack.append(tag)

    parser.StartElementHandler = start
    parser.EndElementHandler = lambda name: stack.pop()
    parser.Parse((ROOT / relative).read_bytes(), True)

code_hits = []
pattern = re.compile(r'Icons\.|FontIcons|Segoe (?:Fluent|MDL2)|new\s+(?:Button|TextBlock|ComboBox|TextBox|Image|Path|Window)\b|\b(?:Button|TextBlock|ComboBox|TextBox|Window|Image|Path)\s+\w+\s*=\s*new\b|\\u[EeFf][0-9a-fA-F]{3}|[\ue000-\uf8ff▾▴◐☀☾×✕✖⌕⚙↻☰]')
for relative in sorted(FILES):
    if relative.endswith('.cs'):
        for number, line in enumerate((ROOT / relative).read_text(encoding='utf-8-sig').splitlines(), 1):
            if pattern.search(line) or any(ord(char) >= 0x2000 and unicodedata.category(char).startswith('S') for char in line):
                code_hits.append({'file': relative.replace('\\', '/'), 'line': number, 'text': line.strip()})

(OUT / f'xaml-inventory{SUFFIX}.json').write_text(json.dumps(rows, ensure_ascii=False, indent=2), encoding='utf-8')
(OUT / f'xaml-files{SUFFIX}.json').write_text(json.dumps(xaml_files, indent=2), encoding='utf-8')
(OUT / f'code-hits{SUFFIX}.json').write_text(json.dumps(code_hits, ensure_ascii=False, indent=2), encoding='utf-8')
summary = {
    'xaml_files': len(xaml_files),
    'xaml_occurrences': len(rows),
    'icon_occurrences': sum(row['icon'] for row in rows),
    'chip_occurrences': sum(row['chip'] for row in rows),
    'code_hits': len(code_hits),
    'elements': dict(Counter(row['element'] for row in rows)),
}
(OUT / f'inventory-summary{SUFFIX}.json').write_text(json.dumps(summary, indent=2), encoding='utf-8')
print(json.dumps(summary, indent=2))
