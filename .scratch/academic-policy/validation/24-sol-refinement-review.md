# Sol triage of the remaining three historical facts

Date: 2026-11-06. Research delivery read/cancelled. Original five documents preserved in checkpoints/24-refinement-research-20261106. Parent checked the actual source, then replaced issues29/30/31 with authoritative ready-for-agent specifications. This is specification/triage, not implementation or passing-test evidence.

##29: actual file-cell UI and audit boundaries

StudentFilesView.xaml has a read-only student/count grid; it does not render individual editable cells. ToggleDocumentAsync exists in the VM but is not wired as a rendered checkbox. The implementation must add an actual student/document selection and one-cell correction surface. StudentFile documents that DocKey is opaque; neither its domain type nor current command defines the draft's birth_certificate/photo/vaccination enum. Preserve exact trimmed case-sensitive keys, including deliberate unrecorded-cell input under existing semantics. The canonical correction target needs full key/descriptor equality, not StartsWith(studentId).

StudentFile IS IAudited. AuditSaveChangesInterceptor captures/stamps, saves the entity, creates an audit using its real generated row ID, and saves again. That is useful existing behavior, not automatic exact-effect proof. It does not own a nested savepoint when a transaction already exists. The new store/plan must wrap actual savepoint/rollback, independently bind the one generated audit and verify row/audit scope at final commit. No duplicate manual audit or unconditional interceptor exemption. CreatedAt/UpdatedAt are non-null DateTime, unlike the draft's nullable list.

##30: canonical teacher identity only

Actual manager roles are Admin, Principal and Developer (AssignmentReviewService.IsManager); Roles.Director is nonexistent. The selected grade ID is a real GradesSheets SelectedRow seam. Preserve all mapped grade/provenance values, excluding transient NotMapped HasCellValue from persistent fingerprints. New target name/resolution derive from a reviewed fresh canonical annual teacher and actual eligibility/affiliation; they are not arbitrary caller-editable strings. Old legacy resolution text stays in the full fingerprint rather than assuming a database enum constraint. Primary GradesWrite operation plus independent TeachersWrite/YearReopen checks replaces the draft's OR-capability hook. Any explicit-audit suppression is exact-managed-plan scoped.

##31: owner-resolved latest movement and explicit enrollment state

The owner selected: «تصحيح أحدث حركة مع مراجعة واعتماد قسم التلميذ ووضعيته صراحةً، دون إعادة حساب بقية الحركات».

AddMovementAsync applies student effects at insertion, regardless of MovementDate; ListMovementsAsync only sorts date descending/Id descending. A chronologically terminal row therefore does not prove which action created current Student.Status/Section. The draft's automatic deterministic inverse and unrestricted date-only isolation claims are unsafe.

The final scope permits only the latest live movement for that annual student, with full timeline/current-student fingerprints and explicitly reviewed proposed Section/Status. Keep its proposed date inside the year and latest ordering. Older rows stay unchanged; no replay, compensation insert, deletion or invented prior state. Require actual ordinary movement consistency where established, known enum values, existing canonical changed sections and no implicit section creation. Movement Notes must be hashed/minimized in audit; ordinary automatic raw-note snapshots are not acceptable merely because entities are IAudited. Exact managed-entry suppression plus one bounded audit may be justified via a parent patch.

29 is the next implementation on the same owner-selected AGY-CHEKAOUMI-PRO Gemini High provider;30/31 remain queued.26 repair and27 keep their leaves. Shared guards/interceptor/DbContext/publisher/DI and all normal build/tests remain parent-owned. No new schema/dependency/live DB/git publication or runtime pass is claimed by this triage.
