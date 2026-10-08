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
