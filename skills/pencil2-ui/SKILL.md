---
name: pencil2-ui
description: Author and verify native Pencil2 WPF XAML and UI contracts without duplicating mutable design values.
---

# Pencil2 UI

## Read before editing

- `UI-UX.md`, especially §§2, 3, 5, 7, 9, and 10.
- `.impeccable.md`
- `GLOSSARY.md`
- `dotnet/docs/ui/ux-rules.md`
- `dotnet/docs/ui/design-system.md`
- Re-audit the current source; do not rely on old screenshots or review claims.

## Canonical contracts

- Use `Pencil.*` dynamic theme resources and `Ui.*` static control/styles through the existing design-system dictionaries.
- Never hardcode App XAML hex colors or copy mutable token values/counts into prose or tests.
- Keep each `Pencil.*` key available in the merged UI dictionaries and present in both `Colors.Light.xaml` and `Colors.Dark.xaml` when it is a color key.
- Use existing `XamlDesignRulesTests`; do not create a competing XAML scanner.
- Preserve the existing grade correction card, embedded `TeacherDetailView`, numeric tabular styles, resolved footer, and any already-resolved resource keys.

## Layout and year semantics

- Every page is one `ui:PageScaffold`; no nested scaffold.
- Arabic RTL is primary; codes, dates, numbers, and metrics use isolated LTR/tabular presentation.
- Display dates as `dd/MM/yyyy`; persist canonical interchange values only in persistence/export formats.
- Do not put counts, readiness, or export status in the school-year badge.
- Name the year concept explicitly:
  - Session: `سنة الجلسة`
  - Current: `السنة الدراسية الحالية`
  - Data: `سنة البيانات`
  - Document: `سنة الوثيقة`

## Component workflow

- Reuse `PageScaffold`, `FormField`, `StateView`, `InfoBar`, `Card`, `Chip`, `PagerControl`, and existing implicit styles.
- Keep one Primary action per page header; put secondary actions before it in RTL reading order.
- For blocking/validation/loading/empty states, provide the existing recovery action and preserve scope and focus.
- Do not adopt `LookupPicker`, grid behaviors, timetable palette moves, or agent-write bridges outside their adoption gates.

## Verification

- Extend existing tests in `dotnet/tests/Pencil2.App.Tests`.
- For this scope, run the narrow XAML, Exams, Grades, and relevant ViewSmoke tests before the larger suite.
- Verify Light and Dark source parity, not a hardcoded token count.
