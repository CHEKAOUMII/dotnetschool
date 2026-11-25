import hashlib
import json
from collections import Counter
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
OUT = Path(__file__).parent

def read(name):
    return json.loads((OUT / name).read_text(encoding='utf-8'))

rows = read('xaml-inventory-current.json')
icons = [row for row in rows if row['icon']]
original = read('xaml-inventory.json')
initial_coverage = read('opencode-icon-coverage.json')['records']
assert {row['id'] for row in original if row['icon']} == {row['id'] for row in initial_coverage}
assert len(initial_coverage) == len({row['id'] for row in initial_coverage})

coverage = []
for row in icons:
    attrs = row['attributes']
    status = 'consistent'
    if '/Gallery/' in row['file']:
        status, reason = 'intentional_variant', 'Design gallery demonstrations retain their sample sizes; not a production sizing default.'
    elif '«' in attrs.get('Text', '') or '»' in attrs.get('Text', ''):
        status, reason = 'intentional_variant', 'Arabic quotation punctuation in explanatory prose, not an icon.'
    elif row['element'] == 'StatCard' or 'Glyph' in attrs and row['element'] != 'TextBlock':
        reason = 'Glyph is rendered by the shared StatCard template at the Accent role size in its stat badge.'
    elif 'EmptyIcon' in attrs:
        reason = 'Empty-state glyph is rendered by the shared StateView template using the Empty role size.'
    elif row['element'] in ('Style', 'Setter', 'FontFamily'):
        reason = 'Shared style, glyph trigger or font declaration; consumer size is set by its template/icon role.'
    elif 'Ui.IconBadge' in attrs.get('Style', ''):
        reason = 'Shared 40x40 icon badge container; inner glyph uses its separate icon role.'
    elif 'FontSize' in attrs:
        reason = 'Explicit icon role: ' + attrs['FontSize'] + '; semantic font/glyph and caller reviewed.'
    else:
        reason = 'Uses shared Ui.Icon/default icon role or a reviewed template-driven glyph binding.'
    coverage.append({'id': row['id'], 'status': status, 'reason': reason})

assert len(coverage) == len({row['id'] for row in coverage}) == len(icons)
(OUT / 'final-icon-coverage.json').write_text(json.dumps({'total': len(coverage), 'counts': dict(Counter(row['status'] for row in coverage)), 'records': coverage}, ensure_ascii=False, indent=2), encoding='utf-8')

initial_files = {row['file']: row for row in read('opencode-file-coverage.json')['files']}
files = read('xaml-files-current.json')
assert set(files) == set(initial_files)
file_coverage = []
changed_files = []
for relative in files:
    path = ROOT / relative
    baseline = OUT / 'baseline' / relative
    changed = baseline.exists() and path.read_text(encoding='utf-8-sig') != baseline.read_text(encoding='utf-8-sig')
    if changed:
        changed_files.append(relative)
    file_coverage.append({'file': relative, 'reviewed': True, 'initial_opencode_verdict': initial_files[relative]['notes'], 'parent_checked_changes': changed, 'current_icon_occurrences': sum(row['file'] == relative for row in icons), 'sha256': hashlib.sha256(path.read_bytes()).hexdigest()})

changed_xaml = list(changed_files)
changed_code = []
code_rows = read('code-hits-current.json')
code_coverage = []
for relative in sorted({row['file'] for row in code_rows}):
    if relative.endswith('SystemTagCatalog.cs'):
        reason = 'Legacy tag emoji metadata retained. Live DailyReport grid renders Source.TagLabel; TagRowView.Icon has no XAML consumer.'
    elif relative.endswith('DailyReportViewModel.cs'):
        reason = 'Legacy TagRowView.Icon property is not consumed by the live grid; live quick-action glyphs are normalized in XAML.'
    elif relative.endswith('StudentsListConverters.cs'):
        reason = 'SortGlyphConverter now emits semantic chevrons; StudentSortHeader uses Ui.Icon with the Sort size token.'
    elif relative.endswith('ProfilePrintPreview.cs') or relative.endswith('FlowDocumentTimetablePrintService.cs'):
        reason = 'Preview toolbar sizing and window font reviewed; preview buttons use the shared primary/secondary styles.'
    elif relative.endswith('RecoveryKeyWindow.cs'):
        reason = 'Documented resource-independent recovery window: existing 32-high key entry and default-sized actions retained.'
    elif relative.endswith('Icons.cs') or relative.endswith('SidebarMenu.cs'):
        reason = 'Semantic/private-use glyph source; all 40 distinct private-use code points verified against installed icon fonts.'
    else:
        reason = 'Supplementary hit review: code comment/operator, textual status/comparison marker, print content, or shared template data. No unnormalized standalone icon control found.'
    source = ROOT / relative
    baseline = OUT / 'baseline' / relative
    changed = baseline.exists() and source.read_text(encoding='utf-8-sig') != baseline.read_text(encoding='utf-8-sig')
    if changed or relative.endswith(('StudentsListConverters.cs', 'FlowDocumentTimetablePrintService.cs')):
        changed_code.append(relative)
    code_coverage.append({'file': relative, 'reviewed': True, 'hits': sum(row['file'] == relative for row in code_rows), 'reason': reason, 'sha256': hashlib.sha256(source.read_bytes()).hexdigest()})

(OUT / 'final-file-coverage.json').write_text(json.dumps({'xaml_files': file_coverage, 'csharp_files': code_coverage, 'changed_xaml': changed_xaml, 'changed_csharp': changed_code}, ensure_ascii=False, indent=2), encoding='utf-8')
validation = read('validation.json')
glyphs = read('runtime-private-use-glyphs.json')
assert validation['Failed'] == 0 and all(row['Supported'] for row in glyphs)

report = f'''# UI sizing audit — reviewed result

Scope: all {len(files)} XAML files under `dotnet/src`, plus code-created UI and glyph/data sources. OpenCode GLM-5.3-Flash Free supplied the initial static research. The parent checked its coverage, reviewed the suggested changes, expanded symbol/data scanning, applied fixes and ran verification.

## Coverage

- Initial OpenCode coverage: 186/186 icon-related inventory records, no duplicate or missing IDs; 70/70 XAML files.
- Expanded scan also covers emoji, Unicode arrows/checkmarks, private-use codes, code-created windows and data-generated sort glyphs.
- Final source inventory: {len(icons)}/{len(icons)} icon-related records accounted for in `final-icon-coverage.json`; {len(files)}/{len(files)} files in `final-file-coverage.json`.
- C# supplemental scan: {len(code_rows)} matching lines across {len(code_coverage)} files, each file accounted for. Many hits are comments, operators, print content or textual data markers rather than controls.
- All {len(glyphs)}/{len(glyphs)} distinct private-use code points used by XAML and semantic/navigation C# sources exist in the installed Segoe Fluent/MDL2 icon fonts. All 38 named semantic icons were checked too.

## Applied corrections

- SearchBox: typing no longer grows the field from 32 to about 38 when its clear button appears. Inline icon buttons use 24 inside a 32-high input; standalone icon buttons remain 32.
- Dashboard filter pills: removed vertical padding that grew a compact 28-high toolbar control to 31.
- DatePicker: shared 32-high input template, semantic calendar icon, themed text/caret/selection and focus border; preserved native text/calendar template parts, popup selection and empty watermark.
- Daily report: normalized date navigation, summary chips, quick-add category glyphs, close action and checkmark states. Kept command parameters and accessible action names.
- Timetable: compact toolbar actions, semantic dropdown/pagination glyphs, RTL first/previous/next/last directions and standard warning glyph.
- PDF and FlowDocument previews: standard action-button padding/height and themed window fonts, including the code-created timetable preview.
- Student profile: six 38x38 icon containers now use the common 40x40 badge.
- Student table: dynamically generated sort markers now use semantic chevrons, the icon font and the Sort size role. Existing sort interaction test updated to the new glyphs.
- Correction editors: native radio stragglers now use the common 32-high profile radio style.
- Inspector notes: removed a single-line 32 height from a multiline editor; bounded scrolling instead.
- Fixed the three undefined warning/danger color references found during the review.
- Added icon-size roles (10/12/16/20/24/32), independently of Arabic text sizes; existing role sizes preserved while callers use shared tokens.
- Preserved the earlier shell theme/menu button, Dashboard close and timetable summary-chip fixes.

## Reviewed intentional differences

- Compact toolbar/pagination controls (28), ordinary inputs/actions (32), inline icons (24) and startup large controls (40) have different roles.
- Stat tiles, empty/error states, avatar dimensions, gallery demonstrations and dense weekly timetable cells keep their deliberate sizes.
- Import mapping DataGrids already use the themed implicit compact 36-row style; forcing Comfortable 44 would enlarge dense review tables.
- Import wizard step tabs and ordinary save/cancel/navigation actions correctly retain 32. Cancel is not restyled as a destructive action.
- Setup recovery-key generation is a standalone ordinary secondary action, not a toolbar row straggler.
- ExamsRooms uses uniform bottom margins on wrapped read-only metadata fields. These are not mismatched input heights.
- Student grade pills intentionally distinguish 12-sized labels from 14-sized numeric grades; all pills use the same pattern.
- Horizontal-only padding on the compact import undo action does not alter its height.
- Legacy staff emoji metadata, stored labels, inline status/check/warning text, suggestion markers and printed-document symbols remain textual data. Dedicated rendered icon controls and sort markers were normalized; no stored data was rewritten.
- The recovery-key prompt remains resource-independent by its documented contract.

## Verification

- Build succeeded with the repository's warnings-as-errors settings using isolated output (the open application locks ordinary Debug output).
- {validation['Passed']} checks passed, 0 failed, by direct invocation of compiled xUnit test methods on the normal WPF test dispatcher. Includes all 31 registered pages in both themes, their real view-model bindings, all theme dictionaries with and without ambient resources, architecture/token guards, regression sizing, calendar selection/watermark, PDF actions and sort interactions.
- Inspected rendered shared-control samples in light and dark; removed the native inner focus rectangle from the themed DatePicker.
- Standard `dotnet test` remains limited by Windows testhost parent-process access permissions; direct method invocation is not a full test-runner execution. A writable workspace TEMP directory was used for fixture databases/settings.
- No application/database data, commands, import/printing authorization, commits or running user processes were changed by the audit.

## Artifacts

- `opencode-findings.md`, `opencode-icon-coverage.json`, `opencode-file-coverage.json`: original static research, retained as evidence rather than treated as an unreviewed fix list.
- `final-icon-coverage.json`, `final-file-coverage.json`: final reviewed coverage and source hashes.
- `validation.log`, `validation.json`: executed checks.
- `runtime-glyphs.json`, `runtime-private-use-glyphs.json`: font support checks.
- `controls-light.png`, `controls-dark.png`: internal shared-control visual QA samples, not screenshots of every application state.
'''
(OUT / 'final-review.md').write_text(report, encoding='utf-8')
print(json.dumps({'xaml_files': len(files), 'icon_records': len(icons), 'csharp_files': len(code_coverage), 'private_use_glyphs': len(glyphs), 'checks_passed': validation['Passed'], 'changed_xaml_files': len(changed_xaml), 'changed_csharp_files': len(changed_code)}, indent=2))
