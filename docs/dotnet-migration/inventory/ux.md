# P0.11 — UX contracts inventory

Sources: `js/ux-enhancements.js`, `js/message-system.js`, `js/sidebar.js`,
`js/shared/filter-manager.js`, `js/theme-boot.js`, `css/*`, `js/shared/chart-theme.js`.

## Message system (`js/message-system.js`)

Global API used by all pages: confirm dialogs (confirmBtn/confirmClass/confirmText),
toasts, loading overlays, action sheets, field validation (`clearFieldValidation`,
`validationCounter`). F6 `IMessageService` must mirror:
Confirm / Toast / Loading / Action / Validation, incl. focus trap + restore
(`ux-enhancements.js` keydown handler: Escape closes, Tab cycles with shift support).

## Navigation / shell

`sidebar.js` + `page-visibility-defaults.json` + `page_visibility` table +
`pageVisibility:*` channels; top-bar stage switcher states (0 / <2 / 2+ stages,
preview «قيد الإعداد»); dirty-page guard contract per slice (IDirtyAware in F5).

## Filter cascade (`js/shared/filter-manager.js`)

Level → Section → Subject/Teacher cascade component; covered by
`tests/shared-auth-session-filter-manager.test.js`. Port to `IFilterManager` (F6).

## Pagination / grids

Server paging (20/page), search, filters, sort, empty state, totals, RTL pager —
convention observed across list pages (students-list, teachers-list); enforce via DoD.

## Theming

`theme-boot.js` + `app-theme` key, light/dark tokens (Pencil Blue, warm neutrals),
Tailwind (`css/tailwind-input.css`, build via postcss) + custom `css/*`.
Bundled Arabic fonts in F3: IBM Plex Sans Arabic + Noto Kufi Arabic. Charts:
`js/shared/chart-theme.js` (+`tests/chart-theme-unit.test.js`) → LiveCharts2 default.

## Keyboard

Shortcuts dialog (`#shortcuts-btn`, "اختصارات لوحة المفاتيح"); Escape/Tab/Enter
conventions; full shortcut map deferred to F6 slice (grep per page).
