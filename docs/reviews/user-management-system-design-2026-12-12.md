# User management system design review

**Pencil2 · 12 December 2026 · Working tree based on `cc745556`**

An application administrator can view the user directory, but **the desktop page cannot complete account creation or manage existing accounts**. The form omits a required education-cycle selection. The server already implements most account changes, but the page provides no controls for them. The first priority is to complete these workflows through the existing server API.

This review covers the local WPF client, application services, server, persistence mappings and automated tests. It includes uncommitted changes present during the review. No production accounts were inspected or changed. The deployed server version and live PostgreSQL behavior remain unverified.

## What administrators can do today

The **إدارة المستخدمين** page (`settings-users`) shows a read-only directory and a new-user form. The directory displays ID, name, email, role, disabled status, password-change requirement and last login. It omits education cycles, even though the server returns them.

| Task | Desktop experience | Server support |
|---|---|---|
| View or reload the directory | Available | Lists accounts and assigned cycles |
| Create an account | Form submission fails because the cycle list is empty | Accepts a valid request with cycle assignments |
| Change a role | No action for the selected user | Updates the role and revokes sessions |
| Disable or reactivate an account | Status is visible but read-only | Updates account status and revokes sessions on disable |
| Change education cycles | No selector or assignment summary | Replaces assignments and revokes sessions |
| Reset a password | No action for the selected user | Requires a password change at next sign-in and revokes sessions |
| Sign a user out of all sessions | No action | Dedicated revocation endpoint |
| Edit name or email | No action | No update operation in the reviewed directory API |
| Review account changes | No history on the page | Audit records exist for role, password and cycle changes |

Sources include the [WPF page](../../dotnet/src/Pencil2.App/Settings/Views/UsersAdminView.xaml), [view model](../../dotnet/src/Pencil2.App/Settings/UsersAdminViewModel.cs), [server endpoints](../../dotnet/src/Pencil2.Server/Endpoints/CalendarAndSettingsEndpoints.cs#L448) and [identity audit tests](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/IdentityAuditTests.cs).

## How the system works

The [desktop configuration](../../dotnet/src/Pencil2.App/appsettings.json) enables server mode against `https://nibras.flashhub.net/`. [ADR 0003](../adr/0003-postgresql-and-central-server.md) places production persistence behind Pencil2.Server and reserves SQLite for automated tests.

```mermaid
flowchart TD
    A["WPF · UsersAdminView"] --> B["UsersAdminViewModel"]
    B --> C["PilotUserAdminDirectory"]
    C -->|"HTTPS /api/v1/admin/users"| D["Pencil2.Server"]
    D -->|"List accounts"| F["EfUserAdminStore"]
    D -->|"Change accounts"| E["UserAdminService"]
    E --> F
    F --> G[("PostgreSQL · users and user_cycle_access")]
    D -->|"Revoke sessions"| H["Server session store"]
```

The [desktop composition](../../dotnet/src/Pencil2.App/Services/AppComposition.cs#L405) supplies the [server-backed directory](../../dotnet/src/Pencil2.App/Services/Pilot/PilotUserAdminDirectory.cs) to the view model. The [application service](../../dotnet/src/Pencil2.Application/SettingsMin/UserAdmin.cs#L143) validates changes. The [EF store](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfIdentityStores.cs#L328) saves accounts and cycle assignments. The [server middleware](../../dotnet/src/Pencil2.Server/Security/ServerContextMiddleware.cs#L195) rechecks account status, role and education cycles on authenticated requests.

### Accounts, roles and education cycles

Each [account](../../dotnet/src/Pencil2.Domain/Identity/IdentityRecords.cs#L11) has one stored role. Separate rows associate an account with education cycles. Disabling an account preserves its history. The service prevents self-disablement and rejects disabling or demoting the last active application administrator.

| Stored role | Arabic label | Education-cycle access | Manage users |
|---|---|---|---|
| `admin` | مدير التطبيق | All | Yes |
| `principal` | مدير المؤسسة | All | No |
| `supervisor` | الناظر | Assigned | No |
| `external-guardian` | الحارس العام للخارجية | Assigned | No |
| `internal-guardian` | الحارس العام للداخلية | Assigned | No |
| `admin-assistant` | مساعد إداري | Assigned | No |
| `educational-specialist` | مختص تربوي | Assigned | No |
| `social-specialist` | مختص اجتماعي | Assigned | No |
| `teacher` | أستاذ | Assigned | No |
| `viewer` | مشاهد فقط | Assigned | No |

The [role catalog](../../dotnet/src/Pencil2.Application/Auth/Roles.cs) excludes `developer` from stored roles. [Role capabilities](../../dotnet/src/Pencil2.Application/Auth/RoleCapabilities.cs#L188) govern user administration independently of [education-cycle access](../../dotnet/src/Pencil2.Application/Auth/CycleAccess.cs#L29). A school principal can work across all cycles and still cannot administer accounts.

## Findings and recommended changes

### 1. Restore account creation first

The [form](../../dotnet/src/Pencil2.App/Settings/Views/UsersAdminView.xaml#L70) collects name, email, role and password. [NewCycleAccess](../../dotnet/src/Pencil2.App/Settings/UsersAdminViewModel.cs#L84) starts empty and no control populates it. The view model submits it unchanged. [Server validation](../../dotnet/src/Pencil2.Application/SettingsMin/UserAdmin.cs#L354) rejects the request with `LAST_USABLE_CYCLE`, including for roles with automatic access to all cycles.

Add an education-cycle selector and show validation before submission. For roles with automatic access, display “جميع الأسلاك” and align the request with the agreed server rule. Clear the selection after a successful creation so the next account starts with a fresh form.

### 2. Connect existing account actions

The [view model](../../dotnet/src/Pencil2.App/Settings/UsersAdminViewModel.cs#L127) implements role changes, disablement, reactivation, cycle changes and password resets. The page binds only Load and Create. Add actions for the selected account, show its name in confirmations and refresh its row after a successful change. Session revocation also needs a desktop client operation.

### 3. Define a usable education cycle consistently

The [desktop catalog](../../dotnet/src/Pencil2.App/Services/Session.cs#L26) supports secondary collegial and secondary qualifiant. Primary is marked as preview. The service checks that the list has entries, while [session initialization](../../dotnet/src/Pencil2.App/Services/Session.cs#L104) selects only a supported cycle. A primary-only assignment can leave a restricted user with no active cycle.

Use one rule for creation, role changes and cycle changes. Require at least one supported cycle for restricted roles. When moving an administrator or principal to a restricted role, confirm the resulting assignments before saving.

### 4. Clarify first sign-in behavior

The creation form calls the password temporary. [Account creation](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfIdentityStores.cs#L381) leaves `MustChangePassword` false, while [password reset](../../dotnet/src/Pencil2.Application/SettingsMin/UserAdmin.cs#L312) sets it to true. The recommended policy is to require a change on first sign-in for administrator-issued temporary passwords. This would change existing behavior and requires updated tests.

## Verification and delivery order

The targeted automated runs produced **107 passes and 2 failures** across 109 tests. Both failures reproduced at the [sidebar ordering assertion](../../dotnet/tests/Pencil2.App.Tests/Pilot/ServerPilotIntegrationTests.cs#L626) for the two simulated server versions.

| Test area | Passed | Failed |
|---|---:|---:|
| Application rules and permissions | 47 | 0 |
| Server endpoints and sessions | 19 | 0 |
| Desktop and server integration | 25 | 2 |
| Account lifecycle | 5 | 0 |
| Identity storage and auditing | 11 | 0 |

The [account lifecycle tests](../../dotnet/tests/Pencil2.App.Tests/UserAccountTests.cs#L42) supply cycles directly to the service. The [page test](../../dotnet/tests/Pencil2.App.Tests/Settings/UsersAdminViewXamlTests.cs) checks the password control. Neither exercises submission through the actual form. The [server test fixture](../../dotnet/tests/Pencil2.Server.Tests/Pencil2ServerTestFactory.cs#L62) uses SQLite.

| Order | Work | Acceptance check |
|---|---|---|
| 1 | Complete creation and cycle validation | An administrator creates a teacher through WPF, reloads the directory and verifies the teacher can sign in to the assigned supported cycle. |
| 2 | Expose account actions | Role, status, cycles and password changes persist after reload. Existing sessions end when required. Self-disablement and last-administrator checks still hold. |
| 3 | Verify the server workflow | Run the lifecycle against an isolated PostgreSQL test deployment with synthetic accounts. Confirm a principal cannot administer users and changes appear in the audit trail. |
| 4 | Improve directory usability | Add Arabic role labels, search and filters. Add name and email editing and account history once the required server operations are available. |

These are recommendations. No application changes or deployment were made as part of this review.
