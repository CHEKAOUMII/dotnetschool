# Desktop user management

Status: ready-for-agent
Blocked by: 01, 03

Projects: `Pencil2.App` and `Pencil2.UI`. Use the PostgreSQL server client and the [account rules](../spec.md#account-management).

## Work

- Show **إدارة المستخدمين** only to Directeur. Add search by full name, username or email and show role, status, password-change requirement and last login. Use Arabic labels from the server catalog.
- Require الاسم الكامل, اسم المستخدم, الدور and كلمة المرور المؤقتة on creation. Mark email optional. Clear credentials after submission. Omit cycle assignments and custom permission controls.
- Wire the selected account to edit, change role, reset password, disable, reactivate, sign out all sessions and history actions. Name the target in confirmations. Require explicit role selection on reactivation. Show validation errors and reload stale accounts before further edits.
- Use the session returned by forced password change. Clear cached access on sign-out. Support session cycle selection without user assignment rows. Use the same permission matrix in navigation, page actions and deep links.
- Show an Arabic update message for incompatible versions. Rebuild `dotnet/src/Pencil2.App/Pencil2.App.csproj` after desktop edits using the canonical Debug output.

## Acceptance

- Submit the real WPF form against an isolated PostgreSQL server. Create a Spécialiste without email, reload the directory, change the temporary password and verify a single successful session.
- Verify Home, تدبير التلاميذ and تدبير الغياب including parent letters. Verify school-file correspondence, grades and account administration stay unavailable.
- Exercise all selected-account actions, cancellation and stale edits. Changes persist after reload. Confirm other roles cannot open the users page.
