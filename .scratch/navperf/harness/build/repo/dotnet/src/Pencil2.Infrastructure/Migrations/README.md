# Migrations (F7/F8)

Per the plan, the baseline migration `0001_Baseline` is created **after F8**
(encryption design, this package) **and** after all module entities have landed
(students-core, absences-core, rules-grades-core, people-risk-staff, …),
so the schema is born complete on the encrypted file.

## Creating the baseline (once entities exist)

```powershell
cd dotnet/src/Pencil2.Infrastructure
dotnet ef migrations add 0001_Baseline --startup-project ../Pencil2.App
```

The design-time factory (`Pencil2DesignTimeDbContextFactory`) uses a plaintext
dev database; encryption is a runtime connection concern, not a schema concern.

## Required Infrastructure packages (for shell-foundation csproj)

- `Microsoft.EntityFrameworkCore.Sqlite` (v10 line, matches net10.0)
- `Microsoft.EntityFrameworkCore.Design` (migrations tooling)
- `Microsoft.Data.Sqlite` (comes transitively; used directly by backup/encryption)
- `SQLitePCLRaw.bundle_e_sqlcipher` (SQLCipher encryption provider)
- `System.Security.Cryptography.ProtectedData` (DPAPI key slot, Windows-only)

## Conventions enforced by this package

- All `DateTime`/`DateTime?` → ISO-8601 UTC TEXT (`yyyy-MM-ddTHH:mm:ss.fffZ`).
- `ISoftDeletable` entities get a global `DeletedAt == null` filter; logical
  UNIQUEs must be partial indexes (`WHERE DeletedAt IS NULL`) — define them in
  each entity configuration.
- `Delete` on soft-deletable entities is converted to a `DeletedAt` update by
  `AuditSaveChangesInterceptor`; transient tables use plain POCOs + real DELETE.

## Resetting a development database (D1 — 2026-10-19 baseline replacement)

**Decision D1: recreate every existing dev DB.** The baseline has been
regenerated several times while the project is still pre-release; the current id
is `20261021034657_0001_Baseline` (hardening Task 8: rule natural-key
indexes are partial on `deleted_at`). A
database created from an older baseline still lists the old migration id in
`__EFMigrationsHistory`, so the next startup sees the new baseline as *pending*
and tries to re-create tables that already exist. There is deliberately **no
bridging migration** for dev machines.

Reset steps (Windows, per developer machine):

1. Close Pencil2 (check Task Manager for a leftover `Pencil2.App.exe`).
2. Optional but recommended: back up the whole data folder
   `%LocalAppData%\Pencil2` somewhere else first.
3. Delete the encrypted database **and its key file**:
   - `%LocalAppData%\Pencil2\pencil2.db`
   - `%LocalAppData%\Pencil2\pencil2.db-wal` (if present)
   - `%LocalAppData%\Pencil2\pencil2.db-shm` (if present)
   - `%LocalAppData%\Pencil2\keys.json` (and `keys.json.bak`, `keys.json.tmp`)
4. Start the app and complete the first-run setup (it creates a new database,
   a new random DB key and the first admin account).

⚠ Deleting `keys.json` makes every existing backup in `backups\` unreadable,
because each backup is encrypted with the key that file wraps. Keep the backup
folder only if you also kept a copy of the matching `keys.json`.

Other data directories (e.g. the `DbPath` override in `appsettings.json`) follow
the same rule: delete `<db>`, `<db>-wal`, `<db>-shm` and the `keys.json` beside
them.

