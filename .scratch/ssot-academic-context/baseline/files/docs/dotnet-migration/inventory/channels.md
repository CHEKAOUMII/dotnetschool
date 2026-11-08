# P0.2 — IPC channel matrix (251 channels, 48 namespaces)

Source: `preload.js` (`invoke('…')` strings), `main/ipc/*.js` (44 files), `main/ipc/ipc-helpers.js`.
Auth wrappers: `handleRead`, `handleAuthedRead`, `handleWrite`, `handleWriteSoftAuth`,
`requireSchoolYear`. Registration: `main/ipc/registerAll.js`.

**DROP** = no .NET use case (sync cloud, licensing, telemetry, updater, diagnostics?).
`supportSessions`/`systemTags` need owner confirmation (used by real pages).

| Namespace | # | IPC file → repo/tables | Verdict |
|---|---:|---|---|
| teachers | 20 | teachers (ipc inline?) → teachers, teacher_aliases, teacher_cycle_affiliations, teacher_teaching_assignments | KEEP → Teachers/Staff use cases |
| auth | 15 | auth.js → users, login_attempts, link requests | KEEP (link/PIN subset → review; no Firebase) |
| students | 12 | students.js → students.js, student-cycle | KEEP → Students use cases |
| sync | 11 | sync.js → sync_*, owner_sync_* | **DROP** (design note F16 only) |
| licensing | 11 | licensing.js → licenses, license_*, linked_devices, device_otp | **DROP** (H9 later, asymmetric) |
| absences | 11 | absences.js → absences | KEEP → Absences use cases |
| grades | 9 | grades.js → grades, subject_coefficients | KEEP → Grades use cases |
| institution | 7 | institution.js → institution_config, institution_cycles, school_identity | KEEP (identity/change-request flow) |
| system | 7 | system*.js → backup/restore/print/visibility | KEEP (print/backup/restore; visibility→settings) |
| examProctors | 6 | exams.js → exam_proctors | KEEP → Exams slice |
| notifications | 6 | notifications.js → notifications | KEEP (local in-app only) |
| cycles | 6 | cycles.js → cycles.js, institution_cycles | KEEP → cycle/stage infra |
| systemTags | 6 | system-tags.js → system_tags_v3 | KEEP? confirm use (teacher perf) |
| reports | 6 | reports.js → reports engine + school_identity | KEEP → Reports slice |
| examAttendance | 6 | exams.js → exam_attendance | KEEP → Exams slice |
| supportSessions | 6 | support-sessions.js → support_sessions | KEEP? confirm (prototype page?) |
| orientation | 5 | orientation.js → student_orientation | KEEP → Orientation slice |
| stageRules | 5 | stage-rules.js → stage_rule_sets, subject_*, exam_count_rules | KEEP → Stage rules slice |
| users | 5 | users (settings-ipc?) → users, page_role_access, user_cycle_access | KEEP → Settings-users |
| inspectors | 5 | inspectors.js → inspectors | KEEP → Small domains |
| compensation | 5 | compensation.js → compensation_tracking | KEEP → Staff slice |
| appDefaults | 5 | appDefaults.js → settings, exam_count_rules, page access map | KEEP → Settings-defaults |
| staffAttendance | 4 | staffAttendance.js → staff_attendance | KEEP → Staff slice |
| ownerTelemetry | 4 | ownerTelemetry.js → telemetry store | **DROP** |
| correspondence | 4 | (absences.js?) → correspondence | KEEP → Absences slice |
| diagnostics | 4 | diagnostics.js → log files | **DROP?** (keep renderer-error report? confirm §9.2-9) |
| studentFiles | 4 | (students.js?) → student_files | KEEP → Students slice |
| examConfigData | 4 | exam-config-data.js → exam_config_data | KEEP → Exams slice |
| examInvitations | 4 | exams.js → exam_invitations | KEEP → Exams slice |
| examRooms | 3 | exams.js → exam_rooms | KEEP → Exams slice |
| exams | 3 | exams.js → exams | KEEP → Exams slice |
| appAdmin | 3 | app-admin.js → identity change requests | **DROP?** confirm scope (§9.2-9) |
| timetableData | 3 | timetable-data.js → timetable_data | KEEP → Timetable slice |
| updater | 3 | updater.js → electron-updater | **DROP** (Velopack/MSIX instead) |
| teacherAbsences | 3 | teacher-absences.js → teacher_absences | KEEP → Teachers slice |
| tests | 3 | (exams.js?) → tests | KEEP → Exams slice |
| studentProfile | 3 | student-profile.js → student_profile_data(_v2), student_risk_snapshot | KEEP → Profile slice |
| cycleAccess | 3 | cycle-access.js → user_cycle_access | KEEP → Settings-users |
| stageConfig | 3 | (stage-config?) → stage config tables | KEEP → Stage rules slice |
| settings | 3 | settings-ipc.js → settings | KEEP → Settings infra |
| studentMovements | 3 | (students.js?) → student_movements | KEEP → Students slice |
| schoolEvents | 2 | (schoolOps.js?) → school_events | KEEP → Small domains |
| pageVisibility | 2 | pageVisibility.js → page_visibility | KEEP → Settings infra |
| systemLogs | 2 | (system?) → system_logs | KEEP → Settings-logs/audit |
| classes | 1 | catalog.js → sections/education_levels | KEEP → catalog infra |
| dailyReport | 1 | daily-report.js → aggregates | KEEP → Staff slice |
| stats | 1 | (?) → aggregates | KEEP → Dashboard |
| stageTransition | 1 | stage-transition.js → student_stage_transitions | KEEP → Orientation slice |
| app | 1 | app:quit | KEEP (shell) |
| subjects | 1 | catalog.js → education_subjects | KEEP → catalog infra |

Full channel list (251, from `preload.js`): see `channels-full.md` appendix below
(marked inline). DROP total ≈ 29 channels (sync 11 + licensing 11 + ownerTelemetry 4 +
updater 3); diagnostics/appAdmin/supportSessions/systemTags pending confirmation (≈19 more).

## Appendix — full channel list

```
absences:delete, absences:deleteByYear, absences:getAll, absences:getBySection,
absences:getByStudent, absences:getByStudentCode, absences:getStats,
absences:getSummaryByStudent, absences:replaceByYear, absences:save, absences:saveBulk,
app:quit, appAdmin:approveIdentityChangeRequest, appAdmin:listIdentityChangeRequests,
appAdmin:rejectIdentityChangeRequest, appDefaults:getPageAccessMap, appDefaults:listLevels,
appDefaults:listPages, appDefaults:saveExamCounts, appDefaults:savePageAccess,
auth:changePassword, auth:getAllowedPages, auth:getPinStatus, auth:getSession,
auth:listLinkRequests, auth:lockSession, auth:login, auth:logout, auth:register,
auth:removePin, auth:resolveLinkRequest, auth:setupPin, auth:submitLinkRequest,
auth:unlockWithPassword, auth:verifyPin, classes:getAll, compensation:getAll,
compensation:getByDate, compensation:getPending, compensation:saveBatch,
compensation:toggleCompensated, correspondence:getAll, correspondence:getByStudent,
correspondence:markPrinted, correspondence:save, cycleAccess:list, cycleAccess:setCycles,
cycleAccess:setUsers, cycles:add, cycles:getActive, cycles:getCatalog, cycles:list,
cycles:setActive, cycles:setEnabled, dailyReport:getData, diagnostics:exportLog,
diagnostics:getRecent, diagnostics:reportRendererError, diagnostics:revealLog,
examAttendance:bulkUpsert, examAttendance:delete, examAttendance:deleteAll,
examAttendance:getAll, examAttendance:getBySession, examAttendance:upsert,
examConfigData:delete, examConfigData:get, examConfigData:getAll, examConfigData:save,
examInvitations:delete, examInvitations:deleteAll, examInvitations:getAll,
examInvitations:upsert, examProctors:bulkImport, examProctors:delete, examProctors:deleteAll,
examProctors:generateRoundRobin, examProctors:getAll, examProctors:saveManual,
examRooms:delete, examRooms:getAll, examRooms:save, exams:delete, exams:getAll,
exams:save, grades:deleteBySemester, grades:deleteByYear, grades:getAll,
grades:getByStudentCode, grades:getZeroStudents, grades:list, grades:reassignTeacherBulk,
grades:save, grades:saveBulk, inspectors:add, inspectors:delete, inspectors:getAll,
inspectors:getStats, inspectors:update, institution:applyApprovedIdentityChange,
institution:getIdentityChangeRequests, institution:get-status, institution:relink,
institution:setup-new, institution:submitIdentityChangeRequest, institution:updateMassarCode,
licensing:activatePublic, licensing:adminRevokeDevice, licensing:deactivateCurrentDevice,
licensing:getActivationRequest, licensing:getPlans, licensing:getPublicStatus,
licensing:getStatus, licensing:getTrialStatus, licensing:listDevices,
licensing:refreshValidation, licensing:setTrialDuration, notifications:deleteOld,
notifications:getRecent, notifications:markAllRead, notifications:markRead,
notifications:send, notifications:unreadCount, orientation:bulkUpsert, orientation:clearYear,
orientation:delete, orientation:list, orientation:stats, ownerTelemetry:getConfig,
ownerTelemetry:getDevices, ownerTelemetry:getOverview, ownerTelemetry:syncNow,
pageVisibility:getMap, pageVisibility:setVisibility, reports:generateAdminForm,
reports:getIdentity, reports:getIdentityDiagnostics, reports:printDocument,
reports:renderLetterhead, reports:updateIdentity, schoolEvents:delete, schoolEvents:save,
settings:get, settings:set, settings:setSchoolYear, staffAttendance:delete,
staffAttendance:getAll, staffAttendance:save, staffAttendance:update, stageConfig:get,
stageConfig:list, stageConfig:save, stageRules:getActive, stageRules:resetToOfficial,
stageRules:saveAll, stageRules:saveCoefficients, stageRules:saveExamCounts,
stageTransition:transferStudent, stats:get, studentFiles:getByYear,
studentFiles:setDocumentStatus, studentFiles:upsert, studentFiles:upsertBulk,
studentMovements:add, studentMovements:getAll, studentMovements:getStats,
studentProfile:getAllTabs, studentProfile:saveRiskSnapshot, studentProfile:saveTab,
students:add, students:addBulk, students:delete, students:deleteByYear, students:getAll,
students:getByCode, students:getByStatus, students:getCodesByYear, students:list,
students:search, students:update, students:updateStatusBulk, subjects:getAll,
supportSessions:add, supportSessions:delete, supportSessions:export, supportSessions:import,
supportSessions:list, supportSessions:stats, sync:classifyLegacyBulk, sync:getConfig,
sync:getConflictForensics, sync:getConflictLog, sync:getOutboxHealth, sync:getStatus,
sync:quarantineLegacyBulk, sync:resolveConflict, sync:setConfig, sync:testConnection,
sync:triggerNow, system:backupDb, system:printCurrentWindow, system:printHTML,
system:printToPDF, system:restoreDb, system:restoreDbContent,
system:savePageVisibilityDefaults, systemLogs:add, systemLogs:getAll, systemTags:delete,
systemTags:deleteByGroup, systemTags:getByDate, systemTags:getTeacherTags, systemTags:save,
systemTags:saveNote, teacherAbsences:delete, teacherAbsences:getAll, teacherAbsences:save,
teachers:add, teachers:addCycleAffiliation, teachers:delete, teachers:deleteByYear,
teachers:deleteNameAlias, teachers:getAll, teachers:getAssignments,
teachers:getCycleAffiliations, teachers:getFromGrades, teachers:getNameAliases,
teachers:getReviewQueue, teachers:getScoped, teachers:importBulk,
teachers:removeCycleAffiliation, teachers:resolveAssignmentReview,
teachers:reviewAssignment, teachers:saveNameAlias, teachers:saveTafwijAliases,
teachers:setScope, teachers:update, tests:delete, tests:getAll, tests:save,
timetableData:delete, timetableData:get, timetableData:save, updater:checkForUpdates,
updater:downloadUpdate, updater:installUpdate, users:add, users:disable, users:getAll,
users:resetAdminPassword, users:updateRole
```
