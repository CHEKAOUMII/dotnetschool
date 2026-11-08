# Threat model — local encryption, keys and backups

Hardening-pass scope: the SQLCipher database, the `keys.json` key hierarchy, online backups/restores and the audit
trail. It does not restate the functional migration plan.

## 1. System and trust boundaries

Pencil2 is a single-user Windows desktop application. All data lives on the local machine; there is no server or
network synchronization.

```
  [ Windows user session ]                     [ filesystem ]                    [ removable media ]
            |                                       |                                     |
   app process + DPAPI  ---- keys.json ---->  pencil2.db (SQLCipher)  --VACUUM INTO--> backups\*.db
            |                                 keys.json (live)                        *.manifest.json
            |                                                                         *.keys.json (copy)
       audit rows in the same DB
```

Trusted:

- The Windows account that runs the app, and the OS user profile/DPAPI boundary.
- The machine while the app is running; malware with the user's privileges is outside the defence.

Untrusted / at risk:

- A copied `pencil2.db`, `keys.json`, backup directory, or backup media.
- Anyone who obtains an old copy of `keys.json` or an old password/recovery key.
- A backup produced by a newer app build, or a damaged/tampered backup.

## 2. Assets

| Asset | Why it matters |
|---|---|
| `pencil2.db` | Student records, grades, absences, users, settings, audit log. Personal data. |
| `keys.json` | Wrapped master key and wrapped DB key; the only way to open the live DB. |
| Admin password | Human secret that unwraps `keys.json`; also the login credential. |
| Recovery key | 160-bit secret that unwraps `keys.json`; printed/stored by the owner. |
| Backups (`*.db`, `*.keys.json`) | Historical copies of all of the above. |
| Audit log | Who changed what; supports accountability, not tamper evidence. |

## 3. Key hierarchy (v2)

- The DB key is a random 256-bit SQLCipher key.
- A random 256-bit **master key** is wrapped three ways in `keys.json`:
  DPAPI `CurrentUser`, PBKDF2-SHA256 (600,000 iterations) of the admin password, and PBKDF2-SHA256 (100,000
  iterations) of the recovery key.
- The DB key is sealed under the master with AES-256-GCM. The master itself never touches disk unwrapped.
- Rotation (password change or confirmed recovery regeneration) writes a `Pending` record, rekeys the database in
  place, then promotes the pending record. Unlock promotes a confirmed pending record if a crash interrupted those
  steps.
- Recovery-key regeneration is two-phase (D-RF4). The new recovery slot is first written as a recovery-only
  `Pending` record and shown to the user; the DB key rotates and the slot is promoted only after the user confirms
  the key is saved, which first takes a pre-rotation backup. Unlock drops a recovery-only pending record and never
  adopts it, so a key the user never confirmed can never become an unlock secret.
- Every backup writes a **portable** sidecar beside the `.db` containing the DPAPI slot **and the confirmed
  recovery-key slot** (`DatabaseKeyManager.WriteBackupKeyFile`). The password slot is stripped, and an unconfirmed
  Task 13 pending recovery slot is never exported. A later rotation therefore does not orphan the backup, and another
  PC/profile can open it with the recovery key that was valid when the backup was made. Restore tries the live key,
  then the sidecar through DPAPI, then prompts for that recovery key; a cancelled prompt fails without touching the
  live database. The staged copy is rekeyed to the current live key before the swap.

## 4. Threats and mitigations

| # | Threat | Mitigation | Residual |
|---|---|---|---|
| T1 | Offline theft of `pencil2.db` | SQLCipher page encryption; key is not stored in the DB. | A weak user password can be attacked offline; the DB key itself is 256-bit random. |
| T2 | Theft of `keys.json` alone | DPAPI binds one slot to the Windows user; the other slots need the password or recovery key. AES-GCM authenticates the wrapped material. | An attacker with the file can run an offline password/recovery guess. |
| T3 | Offline password guessing | PBKDF2-SHA256, 600,000 iterations, 16-byte salt per slot; stored iteration counts are capped at 2,000,000. | GPU/ASIC guessing remains possible for weak passwords; login lockout only protects the running app. |
| T4 | Old `keys.json` or old password after a change | Password change and confirmed recovery regeneration rotate the DB key and update the live key source. | **D-HP1:** v2 uses one stable master. An old `keys.json` plus its old password/recovery key reveals that master permanently; if the attacker also obtains the current `keys.json`, they can unseal the current DB key. The old password alone cannot open the current database without the current key file. |
| T5 | Rollback to an old `keys.json` + old DB pair | Both are required to match; a stale pair opens only stale data. | No anti-rollback counter: a user who restores both old files deliberately gets old data. This is indistinguishable from restoring a backup. |
| T6 | Theft of a backup and its sidecar | The backup is encrypted with the key that was current when it was made. The sidecar contains DPAPI plus the confirmed recovery slot, never the password slot. DPAPI does not transfer to another machine/user; the recovery key does, by design (D-RF3). | A backup plus sidecar plus its recovery key opens anywhere. Without the recovery key, a copied sidecar still fails DPAPI off the original Windows account. Treat the backup, sidecar and recovery key as one sensitive set. |
| T7 | Tampered or corrupt backup | SHA-256 manifest covers the `.db`; `integrity_check` runs on a temporary copy; restore stages and revalidates before swapping. | The manifest is an unkeyed hash. An attacker who can rewrite the backup can also rewrite the manifest; SQLCipher page authentication still rejects arbitrary bit-flips. |
| T8 | Backup from a newer app/schema | Restore compares the newest migration id in the backup with the newest one compiled into the running app and refuses a newer schema. | A backup with no `__EFMigrationsHistory` is treated as unknown and allowed (development/test databases). |
| T9 | Tampered backup sidecar | Sidecar unlock validates the JSON shape and AES-GCM tags; failure is a clean refusal, never a partial restore. | A copied sidecar from another user/machine fails DPAPI, but its matching recovery key is the portable path (D-RF3); a wrong recovery key is refused cleanly. |
| T10 | Keys in memory, swap or crash dumps | Key buffers are owned by callers and zeroed after use; keys reach SQLCipher through `sqlite3_key`/`sqlite3_rekey` spans, not command text; pooled handles are cleared on lock/logout. | .NET may copy buffers, and the OS may page memory or write a crash dump while the app is unlocked. Full memory protection needs OS-level controls. |
| T11 | Recovery key exposure | 160-bit random secret; stored offline by the owner; regeneration stages a new slot and rotates the DB key only after the operator confirms the key is saved. An unconfirmed staged slot is discarded at the next unlock. Backup sidecars capture the recovery slot valid at backup time, so an old backup remains openable by that old recovery key even after regeneration. | **D-HP1:** an old recovery key plus an old `keys.json` still unwraps the stable master. If the current `keys.json` is also obtained, the old recovery key opens the current DB key; regeneration alone does not revoke it. Old backups are not revoked either. |
| T12 | Plaintext fallback | Encryption is on by default. Startup asserts `PRAGMA cipher_version` is non-empty and fails closed before opening the DB. | `Encryption.Enabled=false` is a deliberate dev/test mode and provides no confidentiality. |
| T13 | Audit log manipulation | Audit rows share the database transaction with the change (hardening Tasks 6–8), so a failed change does not leave a phantom row. | A user who can open the DB can edit or delete audit rows; the log is not cryptographically tamper-evident. |
| T14 | Restore of a backup encrypted with a rotated-away key | Live key, then sidecar DPAPI, then an `IRecoveryKeyPrompt` for the recovery key that was valid at backup time; the staged copy is rekeyed to the current key and the live `keys.json` is not modified. | Without the sidecar (pre-H8 backup), without DPAPI, and without the matching recovery key, restore is refused. A new recovery key does not open an old backup; the old backup keeps the key that was current when it was made. |

## 5. D-HP1 residual risk (stable master key)

`keys.json` v2 wraps a **stable** master key. Password changes rewrap the password slot and rotate the DB key, but
the recovery secret is not held in memory, so the recovery slot cannot be rewrapped during a password change.
A regeneration stages the new recovery slot and rotates the DB key only when the operator confirms the key is saved;
after that confirmation the residual below applies exactly as for a password change.

This means R4 is **not fully met** by the current v2 design. An attacker who keeps an old `keys.json` plus the old
password or recovery key can unwrap the stable master permanently. If they also obtain the current `keys.json`, they
can use that master to unseal the current DB key and open the live database. Rotation therefore does not revoke a
secret that has already been used to copy `keys.json`.

Interim mitigation: backup sidecars still exclude the password slot, so a pre-rotation backup sidecar cannot be
opened with the old admin password. D-RF3 requires portability, so sidecars now also carry the confirmed recovery slot;
an old recovery key plus a pre-rotation backup sidecar can therefore unwrap the stable master, but it only opens
backups made while that recovery key was current. This does **not** fix the stable-master weakness for copies of
`keys.json`.

Planned fix: generate a new master on every rotation and wrap the recovery slot asymmetrically, for example by
deriving an ECDH P-256 key pair from the recovery secret and encrypting each new master to its public key. Until that
design is implemented and tested, treat every copy of `keys.json` as a permanent credential to all later data keys.

## 6. Out of scope

- A compromised Windows account, keylogger, debugger, or malicious process running as the same user.
- Physical access while the app is unlocked.
- Network sync, multi-user server deployment, and remote backup storage.
- Denial of service (file deletion, disk-full, backup-media failure).
- Legal retention requirements; see `legal.md`.
