# Pencil2 UX rules

Status: proposed, awaiting approval (Checkpoint 1).

## Open questions

- (a) Date display format: keep `yyyy-MM-dd`, or switch to `dd/MM/yyyy` (common in Moroccan school documents)? Applied the same everywhere.
- (b) Are the glossary words below approved by a native-speaking staff member?
- (c) L2: Arabic only vs ar/fr. Not blocking.

## Page layout
- Every page uses `PageScaffold`: one title, optional subtitle, actions at the end edge (visual left in RTL), filters, body, footer.
- At most one Primary button per page header and one per dialog. Destructive page actions use `DangerOutline`.
- Header action order in reading order (right to left): secondary actions first, Primary last, so Primary sits at the far (left) end.

## Dialogs
- Confirm only destructive or hard-to-undo actions: delete, clear imported data, overwriting import commit, bulk status changes. Do not confirm reversible saves.
- Buttons align to the end edge (left). Reading order: Primary first, then Cancel. Danger dialogs focus Cancel; others focus Primary. Esc always cancels.
- Labels are verbs from the glossary, ideally with the object ("حذف 12 تلميذًا"). Never "OK", "نعم" or "لا" for actions.

## Forms and validation
- Every input is in a `FormField`: label above, `*` for required, hint below.
- Validate on save, not per keystroke (except format masks). On failed save: inline error under each field; `InfoBar Danger` summary at the top when 2+ errors; focus the first invalid field; Save stays enabled.
- Error text says what is wrong and how to fix it ("رقم مسار يجب أن يتكون من حرف و9 أرقام"). Never show exception messages or codes alone.

## Feedback
- Success: Success toast, auto-dismissed after 5 s.
- Failure: Danger toast (stays until closed) for background/one-off actions; `InfoBar Danger` in the page when the page is unusable until fixed.
- Loading under ~300 ms: show nothing. Longer: `StateView` busy (inline for page loads, overlay for blocking operations like import). The rest of the app stays usable.

## Empty states
- Separate "no data yet" (icon, one sentence, the creating action, e.g. "استيراد التلاميذ") from "no results for these filters" (one sentence plus "مسح التصفية").

## Tables
- Row height 36 (44 with avatars). No zebra striping; hover and selection highlights.
- Text columns align to start; numbers, dates, codes and counts are centered and LTR. Header alignment matches its column.
- 20 rows per page with `PagerControl` at the bottom: "عرض 1–20 من N".
- Date format per question (a).

## Keyboard and accessibility
- Everything is reachable by Tab in visual reading order with a visible focus ring.
- Shortcuts, same everywhere they apply: `Ctrl+F` search, `Enter` in search applies, `Esc` closes drawer/dialog, `Ctrl+S` save in editors, `Ctrl+P` print, `F5` refresh.
- Icon-only buttons need `ToolTip` and `AutomationProperties.Name`.
- Contrast per design-system.md §1. Never convey state by color alone; pair with icon or text.
- Full WCAG conformance needs manual assistive-technology testing; these rules cover the basics only.

## Glossary (to be confirmed)

| Action | Arabic label | Notes |
|---|---|---|
| Save | حفظ | Editors |
| Save changes | حفظ التعديلات | Editing existing data |
| Cancel | إلغاء | Dialogs, editors |
| Close | إغلاق | Panels, drawers, read-only dialogs |
| Add / New | إضافة | Replaces "جديد" |
| Edit | تعديل | |
| Delete | حذف | Always confirm |
| Search | بحث | Label; placeholder describes the fields |
| Filter / Clear filters | تصفية / مسح التصفية | |
| Refresh | تحديث | |
| Import | استيراد | |
| Export | تصدير | |
| Print / Print preview | طباعة / معاينة الطباعة | |
| Preview and check (import) | معاينة وتدقيق | |
| Commit import | اعتماد الاستيراد | Replaces "اعتماد وحفظ" |
| Confirm | تأكيد | Generic Primary only when no better verb exists |
| Retry | إعادة المحاولة | Error states |
| Previous / Next | السابق / التالي | Pager, wizards |
| Back | رجوع | |
| Loading | جارٍ التحميل… | Default busy text |
