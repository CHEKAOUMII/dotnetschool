# P0.19 — Timestamp inventory

Source: `main/db/time.js` (explicit 3-representation doc), `main/db/schema.js`
(49 `CURRENT_TIMESTAMP` refs), `tests/migration-*.test.js`.

## Representations today

1. **SQLite CURRENT_TIMESTAMP text** `'YYYY-MM-DD HH:MM:SS'` (UTC) — the default for
   `created_at`/`updated_at` DATETIME columns (49 occurrences in schema.js).
   Helper: `nowSqlDatetime()` / `toSqlDatetime()` (throws on invalid input).
2. **Epoch milliseconds (INTEGER)** — `notifications.created_at`,
   `school_identity.updated_at`. Helper: `nowEpochMs()` (= Date.now()).
3. **`datetime('now')`** — `support_sessions.created_at` (UTC).
4. **ISO-8601 strings** — sync `last_*_at` values (dropped with sync). Helper: `nowIso()`.

## Conversion rules for F10 (target: `yyyy-MM-ddTHH:mm:ss.fffZ` UTC text)

| Source | Rule |
|---|---|
| `CURRENT_TIMESTAMP` / `datetime('now')` text | parse as UTC → ISO-Z (append `T..Z`) |
| epoch-ms INTEGER | `DateTimeOffset.FromUnixTimeMilliseconds` → ISO-Z |
| ISO strings (kept tables) | normalize to `fffZ` form |
| local-time or unparseable | → rejects report, never guessed |
| missing `created_at` | `CreatedAt = import time`, flagged `imported`; `UpdatedAt = CreatedAt` |

`toSqlDatetime` throwing on invalid values is the model: F10 validates, rejects, never
coerces. Edge-sample tests required (leap seconds n/a; DST n/a — all UTC).
