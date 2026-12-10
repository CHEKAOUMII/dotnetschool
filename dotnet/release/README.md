# Windows x64 dependency materials

From the repository root, prepare a local package with an already downloaded
Evergreen Standalone Installer:

```powershell
pwsh -File dotnet/package-win-x64.ps1 -WebView2InstallerPath <installer-path>
```

The script verifies length, SHA-256 and Microsoft Authenticode signing against
`webview2-x64.json`, publishes the existing self-contained `win-x64` profile, and
includes the installer under `Dependencies/WebView2`. It also includes the Arabic
font and QuestPDF notices. It does not install a Runtime or deploy the application.
The default output is `dotnet/artifacts/win-x64`; `-OutputDirectory` selects another
local output folder. Keep the entire published folder together.

For a production central-server build, pass `-RequireProductionTransport`,
`-AllowedServerOrigins`, `-CertificateSpkiPinsSha256Base64`, and
`-CodeSigningCertificateThumbprint` to the packaging script. Supply each HTTPS
origin as a scheme, host, and optional port. Include the current and next
server certificate SPKI pins before rotating its key. The Windows SDK SignTool
uses the preinstalled certificate to sign and verify the executable and the
Pencil2 assemblies. Supply an approved RFC 3161 endpoint with `-TimestampServer`
to timestamp the signatures.

## Restore an encrypted backup

1. Close Pencil2. Keep the backup `.db`, its `.db.manifest.json`, and its `.db.keys.json` together. Have the recovery key that was valid when the backup was made available separately.
2. From the published folder, run `.\Pencil2.App.exe --restore-backup` in PowerShell. Select the backup `.db` and verify the destination path in the confirmation dialog. The destination follows the normal `DbPath` configuration. For a drill, specify an isolated path with `--DbPath="C:\path\to\drill\pencil2.db"`.
3. If Windows cannot unlock the destination automatically, enter the destination's recovery key. Then enter the backup's matching recovery key in the separate prompt. The progress window accepts cancellation until the restore starts replacing the destination.
4. After Pencil2 reports success, open it normally using the same destination configuration and sign in with an account from the restored database. Verify the intended data school year and records.

Recovery on a blank installation creates a new database encryption key. Windows DPAPI and the backup's matching recovery key can unlock it. Recovery over an existing installation preserves its database key and its destination recovery key and keeps a local pre-restore database copy. It retires the old database password slot because the restored accounts can differ. App sign-in uses the accounts and passwords stored in the backup.

Rehearse recovery from an off-machine copy with synthetic data before rollout. The [system design](../../docs/system-design.md#recovery-decision-and-acceptance) specifies the successful restore and failure checks.

### School pilot backup and recovery handoff

The designated Pencil2 app user owns the single-workstation pilot and can assign the backup, key custody, and restore tasks to named staff. The pilot owner records who can cover each task and where to find the backup sets. Record the key custodian's contact and storage location separately from the backup files.

- **Off-machine location.** The app user chooses a folder or USB drive that will remain accessible if the Pencil2 workstation or its disks are lost. Record the folder path or drive label.
- **Retention.** Keep each verified daily backup set for 30 calendar days. Keep the matching recovery key separately for as long as any retained backup needs it.
- **Acceptable data loss.** Up to one working day of entries.
- **Acceptable downtime.** Up to four working hours, from when Pencil2 becomes unavailable until an authorized user can sign in and verify the restored records. Include time to retrieve the backup and key and prepare a replacement PC.

| Task | Pilot schedule | Completion evidence |
| --- | --- | --- |
| Back up and copy | Click **نسخ احتياطي** (Backup) in the top bar and select the approved off-machine folder or USB drive at the end of each working day and after a bulk change that would be costly to repeat. Closing Pencil2 normally also creates a local exit backup. | A new encrypted `.db` and both matching `.db.manifest.json` and `.db.keys.json` files exist in the selected off-machine folder, verified against `Sha256` in its manifest. |
| Hold recovery keys | Record custody at setup and review it whenever keys or backup retention change. | The custodian can retrieve the key that matches each retained backup set. Keep recovery keys separate from the backup files. |
| Rehearse a restore | Before rollout, once per school term, and after a change to the recovery workflow or backup storage. | Restore an off-machine copy of a synthetic backup into an isolated `DbPath`. Record backup age, time to verified sign-in, and the student, absence, and grade checks. |

The default local folder for automatic exit backups is `%LOCALAPPDATA%\Pencil2\backups`. Clicking **نسخ احتياطي** (Backup) in the shell opens a folder browser and writes the encrypted database plus `.db.manifest.json` and `.db.keys.json` directly to the chosen folder without rotating or deleting other files there. If Pencil2 warns that an exit or manual backup failed or timed out, use the manifest timestamp to verify whether a usable new set exists before recording the checkpoint as complete. [Backup location](../src/Pencil2.App/Services/AppHostFactory.cs) · [Shell backup action](../src/Pencil2.App/Shell/ShellViewModel.cs) · [Normal shutdown](../src/Pencil2.App/Shell/ShutdownCoordinator.cs)

Before using school data, the pilot owner records the chosen location and next drill date, then signs off after a synthetic restore from that location meets the data-loss and downtime limits.

On 17 November 2026, a synthetic backup and both sidecars were copied to a separate local directory and all three hashes matched. The clean Windows Sandbox restore is recorded in the system design. Site sign-off requires verification using the location approved for the pilot. [Drill evidence](../../docs/system-design.md#recovery-decision-and-acceptance)

## Verify the packaged app

The source URL is Microsoft's rolling Evergreen x64 download. A newly downloaded
artifact may differ from this verified copy. Re-verify its signature and payload
on a clean test machine before updating the manifest. The recorded wrapper version
is not the embedded Runtime version; the manifest leaves the latter unset.

Before release, test the ordinary EXE on supported Windows installations, including
a machine without WebView2 and with networking disabled. Detect the missing Runtime,
install the bundled standalone dependency using Microsoft's documented procedure,
then retry PDF preview. Normal application use and existing physical printing must
remain available when the Runtime is missing. No Fixed Version fallback is included.

Also verify Arabic search/selection, all pages, zoom, keyboard and context menus,
blocked PDF print/save/download routes, the application's Save dialog and overwrite
confirmation, and close/shutdown behavior. Automated local API and storage checks
do not replace those UI checks. See `.scratch/shared-document-output/feasibility_results.md`
in the source checkout for measured results and remaining release gates.

Microsoft documentation:
[WebView2 distribution](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/distribution).
