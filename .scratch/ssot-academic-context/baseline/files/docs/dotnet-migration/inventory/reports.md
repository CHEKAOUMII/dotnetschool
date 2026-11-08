# P0.9 — Reports / print inventory

Sources: `main/reports/*`, `js/print-system.js`, `system:print*` + `reports:*`
channels, `js/pages/reports-*.js`, `js/shared/orientation-topbar-print.js`.

## Main-side engine

`main/reports/`: `engine.js`, `letterhead.js`, `footer.js`, `identity.js`,
`html-escape.js`, `security.js`, `channels/`, `templates/` (incl. adminForms).
Channels: `reports:generateAdminForm/renderLetterhead/printDocument/getIdentity/
updateIdentity/getIdentityDiagnostics`, `system:printCurrentWindow/printHTML/printToPDF`.
Print window: `main/print-window.js`. Escape/XSS discipline: `html-escape.js` +
`tests/reports-html-escape-unit.test.js`, `tests/tafwij-xss-regression.test.js`.

## Renderer entry points

`window.PrintSystem` (`js/print-system.js`) + `window.print()` fallbacks; every print
call site must be routed through `IPrintService` (preview/PDF/print, letterhead) in F6.
Known print surfaces: reports-forms, reports-certificates, reports-semester,
absence-correspondence (letters in/out), orientation topbar print, staff-daily-report,
exam invitations/attendance, timetable views.

## Template parameters to capture per slice

Page size/orientation (A4 vs landscape), fonts (Arabic shaping — QuestPDF spike in
F6/F14), letterhead/footer/identity blocks from `school_identity`, bidi numerals
policy (§9.2-1: Western digits default). H1 owns visual verification; layouts are
our own design (R10), fields/content must match (functional parity).
