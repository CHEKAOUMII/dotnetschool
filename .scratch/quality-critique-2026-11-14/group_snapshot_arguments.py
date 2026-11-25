from pathlib import Path
import re

root = Path('dotnet')
app = root / 'src/Pencil2.App'
tests = root / 'tests/Pencil2.App.Tests'

def arguments(text, start):
    depth, quote, escaped, parts, last = 1, None, False, [], start
    for i in range(start, len(text)):
        c = text[i]
        if quote:
            if escaped: escaped = False
            elif c == '\\': escaped = True
            elif c == quote: quote = None
            continue
        if c in ('"', "'"): quote = c
        elif c in '([{': depth += 1
        elif c in ')]}':
            depth -= 1
            if depth == 0:
                parts.append(text[last:i].strip())
                return parts, i + 1
        elif c == ',' and depth == 1:
            parts.append(text[last:i].strip())
            last = i + 1
    raise ValueError('Unclosed invocation')

def unpack(parts, names):
    mapped = {}
    for i, part in enumerate(parts):
        named = re.match(r'^(\w+)\s*:\s*(.*)$', part, re.S)
        mapped[named[1] if named else names[i]] = named[2] if named else part
    return mapped

def rewrite_calls(path, pattern, transform):
    text = path.read_text(encoding='utf-8-sig')
    matches = list(re.finditer(pattern, text))
    for match in reversed(matches):
        parts, end = arguments(text, match.end())
        text = text[:match.start()] + transform(parts) + text[end:]
    path.write_text(text, encoding='utf-8')

for feature, snapshot, rowtype, props, oldnames in [
    ('Students', 'StudentListDocumentSnapshot', 'StudentDto',
     ['Rows', 'DocumentSchoolYear', 'SelectedClass', 'SelectedLevel', 'SelectedGender', 'SearchText', 'SortColumn', 'SortDescending'],
     ['filteredStudents', 'documentSchoolYear', 'selectedClass', 'selectedLevel', 'selectedGender', 'searchText', 'sortColumn', 'sortDescending']),
    ('Teachers', 'TeacherListDocumentSnapshot', 'TeacherListItem',
     ['Rows', 'DocumentSchoolYear', 'Cycle', 'SearchText', 'GenderFilter', 'SubjectFilter', 'CadreFilter', 'SourceFilter', 'FunctionFilter', 'SurplusOnly', 'ReviewOnly'],
     ['filteredTeachers', 'documentSchoolYear', 'cycle', 'searchText', 'genderFilter', 'subjectFilter', 'cadreFilter', 'sourceFilter', 'functionFilter', 'surplusOnly', 'reviewOnly']),
]:
    selection = snapshot.replace('Snapshot', 'Selection')
    count = len(props)
    names = oldnames + ['capturedAt', 'showSeal', 'branding']
    def convert(parts, prefix=snapshot + '.Capture('):
        values = unpack(parts, names)
        fields = ',\n                '.join(f'{p} = {values[n]}' for p, n in zip(props, oldnames))
        tail = ', '.join(values[n] for n in names[count:] if n in values)
        return prefix + f'new {selection}\n            {{\n                {fields}\n            }},\n            ' + tail + ')'
    for path in [app / feature / (feature + 'ListViewModel.cs' if feature == 'Students' else 'TeachersViewModel.cs'),
                 tests / 'Common/Documents/DocumentSnapshotFactoryTests.cs']:
        rewrite_calls(path, re.escape(snapshot + '.Capture('), convert)
    path = app / feature / (snapshot + '.cs')
    if feature == 'Students':
        rewrite_calls(path, r'return Capture\(', lambda parts: convert(parts, 'return Capture('))
    text = path.read_text(encoding='utf-8')
    start = text.index('    public static ' + snapshot + ' Capture(')
    end = text.index('    public static ' + snapshot + ' FromPrintRequest', start)
    body = text[start:end]
    open_brace = body.index('    {')
    body = f'    public static {snapshot} Capture(\n        {selection} selection,\n        DateTimeOffset capturedAt,\n        bool showSeal,\n        DocumentBrandingSnapshot? branding = null)\n' + body[open_brace:]
    for name, prop in zip(oldnames, props):
        body = re.sub(r'\b' + name + r'\b', 'selection.' + prop, body)
    body = re.sub(r'(selection\.\w+) \?\? string.Empty', r'\1', body)
    text = text[:start] + body + text[end:]
    declarations = []
    for prop in props:
        if prop == 'Rows': kind, default = f'IReadOnlyList<{rowtype}>', '[]'
        elif prop in ['SortDescending', 'SurplusOnly', 'ReviewOnly']: kind, default = 'bool', 'false'
        elif prop == 'SortColumn': kind, default = 'string?', 'null'
        else: kind, default = 'string', 'string.Empty'
        declarations.append(f'    public {kind} {prop} {{ get; init; }} = {default};')
    record = f'public sealed record {selection}\n{{\n' + '\n'.join(declarations) + '\n}\n\n'
    text = text.replace('public sealed record ' + snapshot, record + 'public sealed record ' + snapshot, 1)
    path.write_text(text, encoding='utf-8')

factory = app / 'Common/Documents/DocumentSnapshotFactory.cs'
text = factory.read_text(encoding='utf-8')
record = '''public sealed record DocumentSnapshotPreparation<TSnapshot> where TSnapshot : class
{
    public Func<CancellationToken, Task>? ResolveSelectionAsync { get; init; }
    public required Func<TSnapshot> CaptureSelection { get; init; }
    public ISchoolIdentityStore? IdentityStore { get; init; }
    public required Func<TSnapshot, DocumentBrandingSnapshot?, TSnapshot> AttachBranding { get; init; }
    public Action? OnEmpty { get; init; }
}

'''
text = text.replace('public static class DocumentSnapshotFactory', record + 'public static class DocumentSnapshotFactory')
start = text.index('        Func<CancellationToken, Task>? resolveSelectionAsync,')
end = text.index('        CancellationToken ct = default)', start)
text = text[:start] + '        DocumentSnapshotPreparation<TSnapshot> preparation,\n' + text[end:]
for old, new in [('resolveSelectionAsync', 'ResolveSelectionAsync'), ('captureSelection', 'CaptureSelection'), ('identityStore', 'IdentityStore'), ('attachBranding', 'AttachBranding'), ('onEmpty', 'OnEmpty')]:
    text = re.sub(r'\b' + old + r'\b', 'preparation.' + new, text)
factory.write_text(text, encoding='utf-8')
for path, typename in [(app / 'Students/StudentsListViewModel.cs', 'StudentListDocumentSnapshot'),
                       (app / 'Teachers/TeachersViewModel.cs', 'TeacherListDocumentSnapshot'),
                       (tests / 'Common/Documents/DocumentSnapshotFactoryTests.cs', 'StubSnapshot')]:
    def prepare(parts):
        names = ['target', 'resolveSelectionAsync', 'captureSelection', 'identityStore', 'attachBranding', 'onEmpty', 'ct']
        values = unpack(parts, names)
        mapping = [('resolveSelectionAsync', 'ResolveSelectionAsync'), ('captureSelection', 'CaptureSelection'), ('identityStore', 'IdentityStore'), ('attachBranding', 'AttachBranding'), ('onEmpty', 'OnEmpty')]
        fields = ',\n                '.join(f'{p} = {values[n]}' for n, p in mapping if n in values)
        tail = ',\n            ' + values['ct'] if 'ct' in values else ''
        return f'DocumentSnapshotFactory.PrepareAsync(\n            {values["target"]},\n            new DocumentSnapshotPreparation<{typename}>\n            {{\n                {fields}\n            }}' + tail + ')'
    rewrite_calls(path, re.escape('DocumentSnapshotFactory.PrepareAsync('), prepare)

print('Grouped snapshot selection and preparation arguments.')
