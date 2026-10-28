# Import Center: PPR (ملف الوزارة) and FET (استعمال الزمن) import plan

Status: implemented (2026-10-26; review fixes 2026-10-27: sibling-field teachers XML, resolver order, PPR scope/affiliation safety, empty-Arabic label fallback, Massar year shape, multi-set students, source-hash stability, confirmation enforcement, migration downgrade; review fixes 2 (2026-10-27): FET summary strings, mapping candidates, birth-date range, multi-set class summary, cycle-unknown dedupe, FET card text).
Audience: the implementing agent.
Scope: `dotnet/` only. The legacy app (`D:\Projects\gestionScholaire3`) is reference, never edited.

Inputs used for this plan:
- Current .NET code (verified 2026-10-26).
- Sample files: `D:\Projects\10401E_20260901.xml`, `D:\Projects\IBN SINA …_data_and_timetable.fet`, `…_teachers.xml`, folder `D:\Projects\16`.
- Legacy page `settings-imports.html` / `js/pages/settings-imports.js`.
- Massar reverse-engineering report `massar-emploidutemps-fet-import-analysis.md` (workspace root), cited below as "Massar report §n".

## 0. Pre-implementation baseline

At the time this plan was written, neither import worked in the .NET app. Both cards were visible but hard-disabled
placeholders, and no reader, validator or committer existed for either kind.

| Item | Pre-implementation state | Location |
|---|---|---|
| PPR card | `IsEnabled = false`, reason `Import_Error_TEACHERS_UNAVAILABLE` | `src/Pencil2.App/ImportCenter/ImportCenterViewModel.cs` `InitializeCards()` (~L451-463) |
| FET card | `IsEnabled = false`, reason `Import_Error_TIMETABLE_UNAVAILABLE`; filter `*.xml` only (no `.fet`) | same, ~L465-476 |
| Readers / validators / committers | Only students, student status, grades registered | `src/Pencil2.App/Services/AppComposition.cs` ~L143-157 |
| `ApplyCommitterAvailability` | Also disables any card with no committer, so both cards stay off even if the flags are removed | `ImportCenterViewModel.cs` ~L527-545 |
| Timetable store | `timetable_data`, one JSON row per school year (`UNIQUE(school_year)`, no cycle), read by `JsonStaffTimetableReader`; nothing writes it | `src/Pencil2.Domain/Teachers/TimetableDataRow.cs`, `src/Pencil2.Infrastructure/Data/TimetableDataRowEntityConfiguration.cs`, `src/Pencil2.Infrastructure/Repositories/JsonStaffTimetableReader.cs` |
| `FetXmlParser` | Does not exist; only a stale comment in `src/Pencil2.App/Timetable/TimetableViewModel.cs` L2 | — |

Resolved in F0: `JsonStaffTimetableReader` now accepts legacy `H1`..`H8` slot keys as well as lowercase keys. The
original issue was that case-sensitive `TryGetProperty` calls missed uppercase slots in legacy timetable documents;
reader tests now cover mixed-case keys and reject out-of-range `H10`.

### 0.1 Sample files

| File | Facts the implementation must honour |
|---|---|
| `D:\Projects\10401E_20260901.xml` (PPR) | Root `DsAgentExport`, default namespace `http://tempuri.org/DsAgentExport.xsd`, inline `xs:schema` first child, no BOM, no XML declaration. 88 `DATAIDENTIFPERSONNEL`, 88 `ACTIVITE`, 176 `R_TABSERV`, plus `R_*` lookups. School code `10401E` (all `ACTIVITE.CD_ETAB`). Staff only: no students, classes or school name. `CINA` 1-2 letters (3 with a trailing space), `CINN` 4-6 digits stored as int. |
| `IBN SINA …_data_and_timetable.fet` | UTF-8 with BOM, `<fet version="7.10.1">`, `Mode=Mornings_Afternoons`, `Comments=14007Z`. 12 pseudo-days (`lundi_m, lundi_s, Mardi_m, …, Samedi_s`), 4 hours (H1-H4). 77 teachers named in Arabic (7 placeholders such as `MATH01`), 23 subjects (16 Arabic names, 7 numeric ministry codes such as `0014`), 9 years (long Arabic names) / 45 groups (`TCSF-4`, `1BACSEF-2`, …) / 74 subgroups (`<group>:G1/G2`), 1029 activities (1018 active). Solved: every active activity has exactly one `ConstraintActivityPreferredStartingTime` at weight 100 (`Permanently_Locked=false` for all, so don't depend on it). 928 have `ConstraintActivityPreferredRoom`; the 90 without are PE. |
| `…_teachers.xml` | `Teachers_Timetable > Teacher@name > Day@name > Hour@name > Activity@id, Subject@name, [Activity_Tag@name], Students@name, [Room@name]`. 1476 occupied slots (1018 activity ids; duration-2 activities repeat in two consecutive hours). Empty slot = whitespace-only `Hour`. Agrees 100% with the `.fet`. |
| `16\…_activities.xml` | `Activities_Timetable > Activity{Id, Day, Hour, Room}` ×1018, UTF-8 BOM. Placements only. Equals the `.fet` starting-time and room constraints 1:1. |
| `16\…_subgroups.xml`, HTML exports, `soft_conflicts.txt`, `random_seed_*.txt` | Not needed. |

The PPR sample (school `10401E`) and the FET sample (school `14007Z`) come from different schools. 0 of 77 FET teacher names match a PPR staff name. That's expected; don't tune the matcher to this pair.

### 0.2 What the Massar report adds

Massar's own page (RH → Emploi du temps FET) defines the workflow most schools will follow. Facts that change this plan:

1. **Massar exports an unsolved FET template** `Fet_<etab>__<yearId>.fet` (Massar report §6.3): `<fet xmlns:xsd=… xmlns:xsi=… version="5.27.3-morocco">`, single line, UTF-8, no XML declaration, no BOM. It contains the lists and pre-created activities (703 for 10401E, ids 1…703) but **no placements**.
2. **Massar teacher names are codes, not names**: e.g. `X100001`, `Z12345`, `XY1001` (synthetic examples; Massar report §6.3, §14.8). The format is 1-2 letters + digits, the same shape as a CIN (`CINA` + `CINN` in the PPR file). This is an inference to verify with a matching pair. If it holds, FET teachers can be matched to PPR teachers exactly, without name matching.
3. **Massar subjects are 4-digit ministry discipline codes** (`0011`…), the same codes as PPR `CD_DISCIP`. Years are level codes like `2A31101110` (the PPR `NEFSTAT10` shape: prefix `2A`/`3A` gives the cycle). Groups are class codes (`TCSF-3`, `1APIC-1`). Rooms look like `P-B-001`.
4. **One Massar export covers all cycles** (the cycle filter only offers `جميع الأسلاك`; 47 classes mixing collège `1APIC-*` and lycée `TC*`). With per-cycle storage the importer must split one file by cycle.
5. **Massar's own result import is `_activities.xml` keyed by activity `Id`** against the ids in its exported `.fet` (Massar report §7, §9). Unknown id → the whole file is rejected; an empty or partial file is accepted. So the natural user flow is: export `.fet` from Massar → solve in FET → we import the solved `…_data_and_timetable.fet`, **or** the Massar `.fet` plus FET's `…_activities.xml`.
6. `<Comments>` holds the establishment code (`10401E`, `14007Z`), but Massar doesn't enforce it (Massar report §8.4.3). A warning is the right level for us too.
7. Massar's `.fet` import is a full replace, and re-importing the same file is a byte-identical no-op (Massar report §8.4). That matches our replace semantics (D5) and the idempotency tests below.

Out of scope here, possible follow-up: generating an `_activities.xml` for upload back to Massar `/ImportActivities` (needs the Massar activity ids, so it only works when the imported project came from a Massar export).

## 1. Goals and non-goals

Goals:
1. PPR card: import `DsAgentExport` XML into `teachers` (+ aliases, ministry cycle affiliations) through the existing preview → stage → commit pipeline, idempotent on `(ppr, school_year)`.
2. FET card: import a solved timetable into `timetable_data` **per (school year, cycle)**, in the JSON shape `JsonStaffTimetableReader` consumes, with teacher resolution against `teachers` + `teacher_aliases`.
3. Manual mapping for unresolved FET teachers (saved as teacher aliases).
4. Card counts, import history and error messages for both kinds.

Non-goals:
- No timetable editor or `ITimetableQuery` adapter (the timetable page stays hidden).
- No import of FET constraints, rooms master data, students lists or HTML exports.
- No talking to Massar over HTTP. Files only.
- No deactivation/deletion of teachers missing from a newer PPR file (legacy parity; listed as a review warning).
- No "clear all teachers of the year" button on the PPR card.
- Never commit the real sample files. They hold personal data (CIN, phones, addresses, birth dates).

## 2. Decisions

| # | Decision | Reason |
|---|---|---|
| D1 | PPR identity key = `(Ppr, SchoolYear)`; PPR kept as a trimmed digit string (never parse to int). Rows without a PPR are rejected. | Existing partial unique index (migration 0003, `decisions.md` ~L476). |
| D2 | PPR merge rule = legacy `importBulk`: a non-empty incoming value overwrites, an empty one keeps the stored value. `IsSurplus`, `Active=true`, `Source="agent_xml"` are always overwritten. Exception: `Subject` is only filled when empty (`SpecialtySubject` always takes the ministry value). | Legacy overwrote `subject` with the specialty and wiped manual values. |
| D3 | **Confirmed: warn.** Institution code mismatch (PPR `ACTIVITE.CD_ETAB` majority, FET `<Comments>` when it looks like a code) vs `SchoolIdentity.SchoolCode` → *require review* (visible warning, explicit acknowledgement before commit), never a block. Missing configured code → same warning. School year from the PPR file (`ID_LAST_ANNEE`) → plain warning. | User decision. Massar doesn't enforce it either. |
| D4 | FET inputs accepted: (a) a solved `.fet`; (b) an unsolved `.fet` (e.g. the Massar export) **plus** an `_activities.xml` from the same folder; (c) a `*_teachers.xml` export (legacy parity). `_activities.xml` alone, `_subgroups.xml` and other roots are rejected with guidance. | §0.2 items 1 and 5. |
| D5 | **Confirmed: replace.** An FET commit replaces the stored timetable for each `(school_year, cycle)` it writes. No merge with previously stored teachers. A confirm prompt appears when a document already exists. | User decision. Legacy "استبدال" silently merged. |
| D6 | **Confirmed: per-cycle storage.** `timetable_data` gets `cycle_code`, unique `(school_year, cycle_code)`. The FET commit writes only the session cycle (the pipeline binds `ImportContext.CycleCode` to the actor's cycle). Slots whose class belongs to another cycle are skipped with a count warning telling the user to switch cycle and import the same file again. Readers read the session cycle. | User decision; legacy migration `2026-07-075-timetable-cycle-key` did the same. Keeps imports inside the actor's cycle authorization. |
| D7 | Slot keys written = legacy shape: `"H1".."H4"` under both `morning` and `afternoon`. The reader accepts both `H1-H4` and `h1-h8`, case-insensitively. | Byte-compatible with legacy documents, the golden fixture and `TimetableMoveLogic.Periods`. `TimetableSlots.SlotLabel` already handles both. |
| D8 | FET never creates or edits `teachers` rows. Unresolved teachers are stored with `teacherId: null` and listed in `unresolvedTeacherKeys`. Placeholders (`^[A-Z]{2,}\d{2}$`, e.g. `MATH01`) are never auto-matched. | Legacy parity; placeholders are vacant posts. |
| D9 | FET teacher resolution order: (1) teacher code = CIN → `Teacher.Cin` (exact after normalization, §5 F3); (2) alias exact; (3) name key (port of legacy `normalizeIdentityKey`). No fuzzy auto-match; fuzzy only produces suggestions. | §0.2 item 2; legacy has three diverging normalizers; edit distance gave a false positive on the sample pair. |
| D10 | Subject labels: Arabic names pass through; 4-digit codes are translated through a ministry discipline table (`CD_DISCIP` → Arabic label). Unknown codes stay raw with a warning. | §0.2 item 3; the Ibn Sina sample has 7 code-only subjects. |

## 3. Phase 0: groundwork

P0.1 Error codes and strings
- `src/Pencil2.Application/ImportCenter/ImportErrorCodes.cs`: add `TimetableUnavailable = "TIMETABLE_UNAVAILABLE"` (the resx key already exists) and the codes below. Each needs `Import_Error_<CODE>` (`ImportErrorCodes.MessageKey`) in `src/Pencil2.App/Resources/Strings.resx` (Arabic) and `Strings.fr.resx`.
  - PPR rejects: `PPR_MISSING`, `PPR_INVALID`, `PPR_DUPLICATE`, `TEACHER_NAME_MISSING`. Template: `PPR_NOT_MINISTRY_FILE`. Warnings: `PPR_CYCLE_EMPTY`, `PPR_CYCLE_UNKNOWN`, `PPR_CYCLE_NOT_IN_INSTITUTION`, `PPR_FUNCTION_EMPTY`, `PPR_TEACHER_NO_SERVICE`, `PPR_DATE_OUT_OF_RANGE`, `PPR_OTHER_SCHOOL`, `PPR_NOT_IN_FILE`.
  - FET blocks/rejects: `FET_NOT_SOLVED`, `FET_UNSUPPORTED_FILE`, `FET_UNSUPPORTED_MODE`, `FET_COMPANION_MISSING`, `FET_COMPANION_MISMATCH`, `FET_DAY_UNKNOWN`, `FET_HOUR_OUT_OF_RANGE`, `FET_SLOT_CONFLICT`, `FET_ACTIVITY_NO_TEACHER`. Warnings: `FET_TEACHER_UNMATCHED`, `FET_TEACHER_AMBIGUOUS`, `FET_TEACHER_PLACEHOLDER`, `FET_SUBJECT_CODE_UNKNOWN`, `FET_CLASS_CYCLE_UNKNOWN`, `FET_OTHER_CYCLE_SKIPPED`, `FET_REPLACES_EXISTING`.
  - Suggested Arabic texts:
    - `FET_NOT_SOLVED`: «ملف FET لا يحتوي على جدول محلول (مثل الملف المصدَّر من مسار). افتح الملف في FET وولِّد الجدول، ثم استورد الملف ‎…_data_and_timetable.fet أو ملف ‎…_activities.xml مع ملف ‎.fet.»
    - `FET_COMPANION_MISSING`: «لم يتم العثور على ملف ‎.fet المرافق لملف ‎_activities.xml في نفس المجلد.»
    - `FET_COMPANION_MISMATCH`: «ملف ‎_activities.xml لا يطابق ملف ‎.fet (أرقام حصص أو أيام أو ساعات غير موجودة).»
    - `FET_UNSUPPORTED_FILE`: «هذا الملف غير مدعوم. استعمل ملف ‎.fet أو ملف ‎_teachers.xml.»
    - `FET_OTHER_CYCLE_SKIPPED`: «تم تجاهل {0} حصة تخص سلكاً آخر. بدّل السلك ثم أعد استيراد نفس الملف.»
    - `PPR_NOT_MINISTRY_FILE`: «هذا ليس ملف بيانات الوزارة (DsAgentExport).»
- `ImportPipeline.PreviewWithRowsAsync` validator-failure switch (~L467): add `PprTeachers => TeachersUnavailable`, `FetTimetable => TimetableUnavailable`.

P0.2 Safe XML loading helper
- New `src/Pencil2.Infrastructure/ImportCenter/Readers/SafeXml.cs`: `XmlReaderSettings { DtdProcessing = Prohibit, XmlResolver = null, IgnoreComments = true, IgnoreProcessingInstructions = true, MaxCharactersInDocument ≈ 40M }`. Size cap 20 MB before opening (legacy `MAX_XML_IMPORT_SIZE`); oversize → `InvalidDataException`. Load through a `FileStream` (works with BOM, no BOM, no declaration, single-line files), off the UI thread, honouring the `CancellationToken`.
- Match elements by `LocalName`, `OrdinalIgnoreCase` (PPR uses a default namespace and mixed-case names such as `CD_Discip`/`CD_DISCIP`; the Massar `.fet` declares `xmlns:xsd`/`xmlns:xsi` on the root). Always read by element name, never by position (FET `Activity_Tag` is optional and in the middle).
- `XmlException` → `InvalidDataException` (pipeline → `FILE_READ_ERROR`). Wrong root → `ImportTemplateException` (→ `TEMPLATE_UNKNOWN`), with the specific code in the message details.

P0.3 Teacher name key
- New `src/Pencil2.Application/Teachers/TeacherNameKey.cs`: port `D:\Projects\gestionScholaire3\js\shared\teacher-identity.js` (`stripTitlePrefix`, `tokenizeName`, `isTitleToken`, `normalizeIdentityKey`, `buildNameVariants`) on top of `ImportNormalizer.FoldArabic`. Folding must cover tashkeel U+064B-065F, U+0670, tatweel U+0640, `أإآٱ→ا`, `ؤ→و`, `ئى→ي`, `ة→ه`, Arabic-Indic digits, NBSP, collapsed whitespace. Tokens split on `[^a-z0-9\u0600-\u06FF]+`; key = tokens sorted ordinally and joined by a space. If `FoldArabic` lacks a rule, extend it and re-run its other callers' tests.
- Golden tests from the legacy behaviour (title prefixes, reversed order, hamza/ta-marbuta variants; `عبد الله` vs `عبدالله` stay different under legacy rules, so only add a suggestion for that case).
- `TeacherCode.TryNormalizeCin(string?)`: upper-case letters + digits with leading zeros removed (`"Z "`+`"012345"` and `Z12345` both → `Z|12345`). Used on both `Teacher.Cin` and FET teacher names.

P0.4 Ministry discipline table (D10)
- New `src/Pencil2.Application/ImportCenter/Ministry/MinistryDisciplines.cs`: `CD_DISCIP` → (French, Arabic). Build it from the `R_Discip` table of the PPR sample (54 codes, French labels) plus legacy `translateSubject` in `D:\Projects\gestionScholaire3\js\data\ma-education-labels.js` for the Arabic side. Known from the samples: 0011 العربية, 0012 الفرنسية, 0013 الإنجليزية, 0014 الإسبانية, 0015 الألمانية, 0016 الإيطالية, 0018 الاجتماعيات, 0019 الرياضيات, 0020 علوم الحياة والأرض, 0023 الفيزياء والكيمياء, 0024 التربية الإسلامية, 0026 التربية البدنية, 0030 المعلوميات, 0036 الفلسفة, 0037 الترجمة, 0111 الثقافة الفنية. Agent verifies each against `R_Discip`; leave `0060`, `0132` unknown. Check `dotnet/src` for an existing subject label map first and reuse it if present.
- Reused by the PPR reader (`specialty_subject`) and the FET reader (code-only subjects).

P0.5 Class → cycle classifier (D6)
- New `src/Pencil2.Application/ImportCenter/Fet/FetCycleClassifier.cs`, `Classify(yearName, groupName) → CycleCodes.* | null`:
  1. Year name starting with a Massar level code `2A…` / `3A…` → `CycleCodes.Collegial` / `CycleCodes.Qualifiant` (reuse `NotesCcCycle` prefixes).
  2. Else group-name prefix (case-insensitive, after stripping `:G\d+`): `TC*`, `1BAC*`, `2BAC*` → qualifiant; `1AC*`, `2AC*`, `3AC*`, `1APIC*`, `2APIC*`, `3APIC*`, `*ASCG*` → collegial.
  3. Else `ImportPreflight.DetectCycleFromLevelLabel(yearName)` (Arabic labels such as «الجذع المشترك…»).
  4. Else null → `FET_CLASS_CYCLE_UNKNOWN` warning; such slots go to the session cycle.
- Check these prefixes against the section/level codes already used by the students import (Massar class codes) and keep one source of truth if a level catalog exists.

P0.6 Synthetic fixtures (committed)
- `dotnet/tests/Pencil2.Infrastructure.Tests/ImportCenter/Fixtures/` (make sure the csproj copies them):
  - `ppr-mini.xml`: same envelope as the sample (default namespace, inline `xs:schema`, no declaration), ~6 fake people: E001 with two `R_TABSERV` rows, E002 surplus, A003 admin without service, one without `CD_CYCLE`, one with `CINA="N "`, one with a different `CD_LAST_ETAB`; dates with `+01:00` and `+00:00`; one `DATEAFFIL=2500-08-18`; small `R_*` lookups (some `LA_*` empty).
  - `fet-mini.fet`: UTF-8 BOM, `7.10.1`, `Mornings_Afternoons`, the sample day casing, 4 hours; 3 Arabic-named teachers + placeholder `MATH01`; a 3-part split group, a duration-2 activity, a subgroup activity (`TCSF-1:G1`), an inactive activity, PE without room, a subject named `0014`; classes from both cycles (`TCSF-1`, `1APIC-1`).
  - `fet-mini_teachers.xml`: the `Teachers_Timetable` export equivalent to `fet-mini.fet`.
  - `massar-mini.fet`: Massar shape (single line, no declaration, `version="5.27.3-morocco"`, `xmlns:xsd`/`xmlns:xsi`), teachers as CIN-like codes, subjects as 4-digit codes, years as `2A…`/`3A…` level codes, activities without placements.
  - `massar-mini_activities.xml`: placements for `massar-mini.fet`; plus `massar-mini-bad_activities.xml` with an unknown id.
- Optional local-only test gated by env var `PENCIL2_SAMPLE_IMPORTS_DIR` (skip when unset) running the readers on the real samples and asserting the counts in §8.

## 4. Phase 1: PPR import

P1.1 Reader — `src/Pencil2.Infrastructure/ImportCenter/Readers/PprXmlReader.cs : IKindImportReader`
- `Kind = PprTeachers`; `CanRead` = `.xml`. Root local name must be `DsAgentExport` (else `ImportTemplateException`). Skip the `xs:schema` subtree.
- Lookups `code → (fr, ar)`: `R_GRADE(CD_GRADE, LL_GRADE, LA_GRADE)`, `R_CADRE`, `R_Discip(CD_Discip, LL_DISCIP, LA_DISCIP)`, `R_FONCT(CD_Fonc, LL_FONC, LA_Fonc)`, `R_SitFam(Sit_Fam, LL_SitFam)`, `R_Position`, `R_Statut`, `R_DipSCol(CD_DIPS, LL_DIPS, LA_DIPS)`, `R_DipProf(CD_DIPP, …)`. Trim labels; whitespace-only = missing.
- `ACTIVITE` grouped by PPR. "Best" activity like legacy (`settings-imports.js` L4040-4085): E002/surnombre wins, else latest `DATEAFFECT` (compare the `yyyy-MM-dd` prefix). Keep all activities for cycles and surplus detection.
- `R_TABSERV` grouped by `CD_ACTIVITES`: sum `NBR_HEURE_ENS`, `NBR_HEURE_SUP`, `NBR_CLASSE` (invariant culture); keep rows `(CD_NIVENS, CD_DISCIP, CD_FILIERE, NBR_HEURE_ENS, NBR_CLASSE, NEFSTAT10)`.
- One `ImportRow` per `DATAIDENTIFPERSONNEL` (RowNumber = 1-based ordinal). Value keys (strings; null when absent):

| Key | Source / rule |
|---|---|
| `ppr` | `PPR`, trimmed, Latin digits |
| `full_name` | `NOMA` + ' ' + `PRENOMA` (trim, collapse spaces); fallback `NOML` + `PRENOML` |
| `full_name_fr` | `PRENOML` + ' ' + `NOML` (only `NOML` in the sample) |
| `cin` | `CINA.Trim()` + `CINN.Trim()` when both present, upper-case |
| `gender` | `M`/`1` → `ذكر`, `F`/`2` → `أنثى`, else raw (matches `TeacherListPredicates.ClassifyGender`) |
| `birth_date` | `AN_NAIS-MOIS_NAIS-JOUR_NAIS` zero-padded; dropped if not a valid date |
| `birth_place`, `email` | `LIEU_NAIS`, `ADRESSE_ELEC` |
| `phone` | `TEL_PORTABLE` else `TEL_FIXE` |
| `address` | `ADRESSE, VILLE, CODE_POSTAL` joined with `, ` |
| `hire_date` | first 10 chars of `DATE_REC`. Never convert the offset to UTC (`+01:00` midnight would become the previous day). Year outside 1900-2100 → null + `PPR_DATE_OUT_OF_RANGE` |
| `grade`, `cadre`, `marital_status`, `position`, `statut` | lookup label: Arabic if present, else the translated French label, else French |
| `echelon` | `ECHELON` int |
| `specialty_subject`, `discipline_code` | `MinistryDisciplines` Arabic label (fallback `LA_DISCIP`, then French); raw `CD_DISCIP` |
| `function_code` | best activity `CD_FONC` |
| `function_title` | `مدرس (فائض)` when surplus, else `LA_Fonc`, else `LL_FONC` |
| `is_surplus` | any activity with `E002` or a function label matching `surnombre` |
| `scope_type` | `MinistryFunctionClassifier.Classify(function_code)` |
| `cycle_codes` | distinct mapped `ACTIVITE.CD_CYCLE` of all activities, comma-joined: `2A → CycleCodes.Collegial`, `3A → CycleCodes.Qualifiant`, `00`/`10` → `CycleCodes.Primary`; others → `unknown_cycle_codes` |
| `affiliation_reason` | `ministry_assignment` if any `CD_MODAFFE == "17"`, else `ministry_primary` |
| `last_etab` | `CD_LAST_ETAB` |
| `has_service` | any of the person's activities has `R_TABSERV` rows |
| `service_json` | compact JSON of the person's R_TABSERV rows (for P1.4b) |

- French → Arabic labels for grade/cadre/marital status: port only the needed maps from legacy `ma-education-labels.js` (`translateGrade`, `translateCadre`, `translateMaritalStatus`) into `src/Pencil2.Application/ImportCenter/Ministry/MinistryLabels.cs`, unless a port already exists.
- Metadata: `school_code` (majority `ACTIVITE.CD_ETAB`), `export_date` (file name `^(\d{5}[A-Z])_(\d{8})`), `ministry_year` (majority `ID_LAST_ANNEE`, e.g. `2025` → `2025/2026`), `persons`, `activities`, `service_rows`.

P1.2 Preflight — `src/Pencil2.Application/ImportCenter/ImportPreflight.cs`
- The institution-code check (~L312-346) is fed by `NotesCcMetadataKeys.SchoolCode`. Make it reusable for `PprTeachers` and `FetTimetable` with the reader's `school_code`, producing **RequireReview** on mismatch or missing (D3), never Block. Do not add these kinds to `HighRiskActions` (that would block). Year: plain warning.
- The UI's existing review acknowledgement must gate commit when this check fires. Read how `CanCommitCore` (~L425) handles review-required checks and reuse it.

P1.3 Validator — `src/Pencil2.Application/ImportCenter/Ppr/PprTeachersValidator.cs : IKindImportValidator`
- Row rejects: `PPR_MISSING`, `PPR_INVALID` (not `^\d{5,9}$`), `PPR_DUPLICATE` (second and later occurrence), `TEACHER_NAME_MISSING`.
- Warnings (in `Warnings`, with `RowNumber` and detail): unknown/empty cycle, cycle not in institution (`IAffiliationRepository.IsInstitutionCycleAsync`), empty function code, E001 without service, other school (`last_etab ≠ school_code`), out-of-range dates.
- Diff against the year's teachers (read-only): new / updated / unchanged counts, and `PPR_NOT_IN_FILE` for stored `agent_xml` teachers missing from the file (informational).
- `CanCommit = ValidRows > 0`. The validator runs again inside the commit unit (pipeline Task 19), so keep it deterministic and side-effect free.

P1.4 Committer — `src/Pencil2.Application/ImportCenter/Ppr/PprTeachersCommitter.cs : IImportCommitter`
- New async port `ITeacherImportStore` (`src/Pencil2.Application/Teachers/`), implemented in Infrastructure with `AmbientDbScope` so it joins the pipeline's `IUnitOfWork`. Don't create a fresh `IDbContextFactory` context (`DbContextLeaseAllowlistTests` forbids it). Methods: `ListByYearAsync(year)`, `AddAsync`, `UpdateAsync`, `ListAliasesAsync(year)`, `UpsertAliasAsync(teacherId, year, aliasName, source)`.
- Per valid row: find by PPR → update with D2 rules, or insert (`Source="agent_xml"`, `Active=true`). If the stored `FullName` changes, keep the old name as a `TeacherAlias` (source `agent_xml:rename`). Seed aliases for `FullName`, `FullNameFr` and the "last token first" variant unless another teacher of the year owns that key (legacy `main/teachers/identity.js` L61-115). `AliasNormalized = TeacherNameKey.Normalize(alias)`.
- Ministry affiliations: same rules as `AffiliationService.ApplyMinistryImportAsync` (`src/Pencil2.Application/Teachers/AffiliationService.cs` ~L157): upsert ministry rows for wanted cycles, never touch manual rows, set vanished ministry rows `IsActive=false`. Skip cycles not in the institution (already warned). Before calling the service, check that `IUnitOfWork.ExecuteAsync` nests inside the pipeline's unit and that import writers hold `TeachersWrite`. If either fails, extract the rule into a helper both paths call; don't duplicate it.
- P1.4b (optional): teaching assignments from `service_json` (`TeacherTeachingAssignment`, `DecisionSource="import_suggestion"`, `Confidence="review_required"`, `Source="agent_xml"`). Only if that table's `LevelCode`/`SubjectCode` use ministry codes (`3A1`, `0019`); check `AssignmentReviewService` and migration 0008. Never overwrite rows whose `DecisionSource` isn't `import_suggestion`.
- Return `ImportCommitResult(CommittedRows = inserted + updated, SkippedRows = rejected)`. Audit stays the `EfImportAuditSink` `"ImportRun"` entry (made visible in P4.3).

P1.5 Registration: `AppComposition.cs` (`IImportReader → PprXmlReader`, `IImportValidator → PprTeachersValidator`, `IImportCommitter → PprTeachersCommitter`); Infrastructure store in `src/Pencil2.Infrastructure/Data/ServiceCollectionExtensions.cs` next to `EfTeacherRepository` (~L56).

## 5. Phase 2: per-cycle timetable storage (D6)

Do this before the FET committer.

S1 Migration `0011_TimetableDataCycle` (latest existing is `20261025230951_0010_GradeAssessments`)
- `TimetableDataRow.CycleCode` (`cycle_code TEXT NOT NULL`). Drop the unique index on `school_year`; add unique `(school_year, cycle_code)`.
- Backfill existing rows: if the institution has exactly one active cycle configured, use it; else active qualifiant; else active collegial; else active primary; else secondary_qualifiant (legacy Electron default). Document it in the migration comment.
- Update `TimetableDataRowEntityConfiguration` and the header comments of `TimetableDataRow.cs` / `JsonStaffTimetableReader.cs`.
- Legacy data importer: `src/Pencil2.Infrastructure/Importer/ImportTables.cs` lists `timetable_data`. Make it carry the legacy `cycle_code` column (present since legacy migration 075) and map legacy cycle values to `CycleCodes.*` (check the legacy spelling, e.g. `qualifiant` vs `secondary_qualifiant`). Add or extend the importer test.

S2 Reader and consumers
- `IStaffTimetableReader` (`src/Pencil2.Application/Staff/StaffTimetable.cs`): add `cycleCode` to `HasTimetableDataAsync` and `GetTeacherLessonsAsync`. Update `NullStaffTimetableReader`, `JsonStaffTimetableReader.LoadAsync` (filter by year + cycle), and the callers: `StaffAttendanceService` (L91, L188, L288), `DailyReportService` (L73, L100; it already has `cycle`), `CompensationService` (L91). Callers pass the session cycle (`AccessPolicy.RequireCycle(_actor.Current)` or the existing cycle variable). Update their test fakes.

S3 Store port `ITimetableDataStore` (Application) + `EfTimetableDataStore` (Infrastructure, `AmbientDbScope`): `GetAsync(year, cycle)`, `UpsertAsync(year, cycle, json)`, `DeleteAsync(year, cycle)`; `UpdatedAt` from `TimeProvider`.

## 6. Phase 3: FET import

F0 Reader compatibility fix (small, separate commit, can go first)
- `JsonStaffTimetableReader.ReadPeriod`: enumerate the period object's properties and accept keys matching `^[hH][1-8]$`, keeping the stored key as `SlotKey`. Test with a legacy-shaped document (`morning.H1`, `afternoon.H1`) → two lessons with `DayPeriod.Morning`/`Afternoon`, and `TimetableSlots.SlotLabel` → `08:30-09:30` / `14:30-15:30`. Keep the lowercase test green.

F1 Parser — `src/Pencil2.Infrastructure/ImportCenter/Readers/Fet/FetDocumentParser.cs` (pure, unit-tested), neutral model:
```text
FetProject  { Version, Mode, InstitutionName, Comments, Days[], Hours[], Teachers[], Subjects[],
              Years[] {Name, Groups[] {Name, Subgroups[]}}, Activities[] {Id, Teachers[], Subject, Tag?,
              Students[], Duration, ActivityGroupId, Active}, Placements: Id → (Day, Hour, Room?) }
Day         { Name, Index, RealDay (DayOfWeek), Period (Morning|Afternoon) }
```
- `.fet`: read `Days_List`, `Hours_List`, `Teachers_List`, `Subjects_List`, `Students_List`, `Activities_List`, placements from `Time_Constraints_List/ConstraintActivityPreferredStartingTime` (`Weight_Percentage == 100`, `Active != false`, one Day + Hour) and rooms from `Space_Constraints_List/ConstraintActivityPreferredRoom` (weight 100). Accept any `version` (`7.10.1`, `5.27.3-morocco`) and root namespace declarations. Activities may have several `<Teacher>` / `<Students>`; support lists. Skip `Active=false`.
- `_activities.xml` (companion): `Activities_Timetable > Activity{Id, Day, Hour, Room}`; empty `Room` = none. Merged as placements over the project, overriding constraint placements.
- `Teachers_Timetable`: `Teacher@name > Day@name > Hour@name` in document order; `Activity@id`, `Subject@name`, `Activity_Tag@name`, `Students@name`, `Room@name`; whitespace-only `Hour` = empty. Each occupied hour = one slot, duration 1 (duration-2 activities already appear twice). No `Students_List` here, so the cycle classifier uses group names only.
- Day mapping (`FetDayMap`), case-insensitive: split a trailing `_m` (morning) / `_s` (afternoon) suffix, map the base by name (French `lundi…dimanche`, English, Arabic with and without hamza). In `Mornings_Afternoons` mode without suffixes, use `Real_Days_List` order plus even/odd position. A non-`Mornings_Afternoons` file with 8 hours/day: hours 1-4 morning, 5-8 afternoon. Anything else → `FET_UNSUPPORTED_MODE`. Unknown day → `FET_DAY_UNKNOWN` reject, never a silent drop (legacy quirk).
- Hour mapping by position in `Hours_List` (1-based), not by name; slot key `"H" + index` (D7). A duration that runs past the last hour of the half-day → `FET_HOUR_OUT_OF_RANGE`.

F2 Reader — `src/Pencil2.Infrastructure/ImportCenter/Readers/FetReader.cs : IKindImportReader`
- `Kind = FetTimetable`; `CanRead` = `.fet` or `.xml`.
- Input resolution (D4):
  1. `.fet` with placements for every active activity → solved, use it.
  2. `.fet` without (or with partial) placements → look in the same folder for a companion `_activities.xml`: `<stem>_activities.xml`, or FET's output naming (`<stem minus "_data_and_timetable">_activities.xml`), else the single `*_activities.xml` in the folder whose ids are all in the project. Found → merge; every id must exist in the project and every Day/Hour/Room token must be in its lists, otherwise `FET_COMPANION_MISMATCH` for the whole file (Massar's whole-file rule). Still unplaced active activities → `FET_NOT_SOLVED`. Not found → `FET_NOT_SOLVED` (message covers the Massar-export case).
  3. `_activities.xml` picked directly → locate the companion `.fet` the same way (prefer `<prefix>_data_and_timetable.fet`, else the single `.fet` in the folder). Not found → `FET_COMPANION_MISSING`.
  4. `Teachers_Timetable` root → legacy path.
  5. `Students_Timetable`, `Subgroups`, others → `FET_UNSUPPORTED_FILE`.
- Companion integrity: put `companion_path` and `companion_sha256` in metadata. Extend `ImportPipeline.SourceMatchesStageAsync` to also re-hash the companion when those keys are present, so a changed companion gives `SOURCE_CHANGED` at commit.
- One `ImportRow` per (teacher, slot): `teacher_raw`, `day_ar` (the reader's `DayNames` spelling: `الاثنين`, `الثلاثاء`, `الأربعاء`, `الخميس`, `الجمعة`, `السبت`, `الأحد`), `period` (`morning|afternoon`), `slot_key`, `subject_raw`, `subject` (D10 translation), `students` (first set), `students_all` (sets joined by ` + `), `class` (base group, `:G\d+` stripped), `class_cycle` (P0.5, empty when unknown), `room`, `activity_id`, `tag`.
- Metadata: `format` (`fet` | `fet+activities` | `teachers_xml`), `fet_version`, `mode`, `institution_name`, `school_code` (`Comments` when it matches `^\d{5}[A-Z]$`), `teachers`, `activities_active`, `placed`, `slots`, `source_kind` (`massar` when the version ends with `-morocco` or teacher names are CIN-shaped codes, else `fet`).

F3 Validator — `src/Pencil2.Application/ImportCenter/Fet/FetTimetableValidator.cs : IKindImportValidator`
- Cycle filter (D6): rows whose `class_cycle` is set and differs from `context.CycleCode` are dropped from the commit set and counted in one `FET_OTHER_CYCLE_SKIPPED` warning (not per-row rejects, so they don't look like errors). Unknown cycle → kept, `FET_CLASS_CYCLE_UNKNOWN` warning. If nothing remains for the session cycle → `CanCommit=false` with that message.
- Rejects: `FET_DAY_UNKNOWN`, `FET_HOUR_OUT_OF_RANGE`, `FET_ACTIVITY_NO_TEACHER`, `FET_SLOT_CONFLICT` (same teacher + day + period + slot twice: keep the first, reject the rest).
- Teacher resolution through `FetTeacherResolver` (Application, reused by F4 and Phase 4), in D9 order:
  1. `TeacherCode.TryNormalizeCin(teacher_raw)` matches exactly one teacher's normalized `Cin` → matched (`matchStatus="cin"`).
  2. Exactly one teacher owns an alias whose `TeacherNameKey` equals the key of `teacher_raw` → matched.
  3. `TeacherNameKey` of `FullName` / `FullNameFr` → one hit = matched, several = ambiguous.
  4. Placeholder pattern → `placeholder`; else unmatched.
  Recompute alias keys from `AliasName`; don't trust stored `AliasNormalized` written by another normalizer. Unresolved teachers are warnings (`FET_TEACHER_UNMATCHED`, `FET_TEACHER_AMBIGUOUS`, `FET_TEACHER_PLACEHOLDER`), never rejects (D8).
- Other warnings: `FET_SUBJECT_CODE_UNKNOWN`; `FET_REPLACES_EXISTING` when a row exists for `(year, cycle)`; institution code via preflight (D3).
- Review summary (typed extension like `GradeDiff`, or structured warnings): teachers total / matched by CIN / matched by name / ambiguous / unmatched / placeholders, slots kept, slots skipped for other cycles, subjects, classes.

F4 Committer — `src/Pencil2.Application/ImportCenter/Fet/FetTimetableCommitter.cs`
- Build the legacy version-2 document from the valid, session-cycle rows (`settings-imports.js` `buildTafwijStoragePayload` L1449):
```json
{
  "version": 2,
  "teachers": [ { "key": "tafwij:<raw>", "name": "tafwij:<raw>", "displayName": "...", "sourceName": "<raw>",
                  "sourceDisplayName": "<raw with _ → space>", "teacherId": 12, "teacherName": "...",
                  "matchStatus": "cin|matched|manual|ambiguous|unmatched|placeholder", "candidateTeacherIds": [] } ],
  "teacherMetaByKey": { "tafwij:<raw>": { "...same object..." } },
  "subjects": [], "classes": [],
  "timetables": { "tafwij:<raw>": { "الاثنين": { "morning": { "H1": { "subject": "", "students": "", "room": "" } }, "afternoon": {} } } },
  "unresolvedTeacherKeys": [],
  "source": { "format": "fet", "sourceKind": "fet|massar", "fetVersion": "", "fileName": "", "sha256": "",
              "companionFileName": "", "companionSha256": "", "schoolCode": "", "cycleCode": "",
              "importedAt": "", "importedBy": 0 }
}
```
  - Keep the `tafwij:` key prefix and these field names: `JsonStaffTimetableReader.TeacherMeta` reads `teacherId`, `teacherName`, `displayName`, `sourceDisplayName`, `sourceName`.
  - For a resolved teacher, `displayName`/`teacherName` = the stored `Teacher.FullName` (so Massar codes show as names).
  - `classes` = base group names; `teachers` sorted by `displayName` (Arabic culture compare).
- `System.Text.Json` with `JavaScriptEncoder.UnsafeRelaxedJsonEscaping` (readable Arabic). Refuse > 5 MB (legacy cap) with `ImportCommitException`.
- Replace (D5): `ITimetableDataStore.UpsertAsync(year, session cycle, json)` in the pipeline unit. The confirm prompt is in the VM (P5.2). Re-importing the same file must produce an identical document apart from `importedAt`/`importedBy`.

F5 Registration in `AppComposition.cs` and Infrastructure `ServiceCollectionExtensions.cs`. Remove the stale `FetXmlParser` comment in `TimetableViewModel.cs` L2.

## 7. Phase 4: FET teacher mapping panel

Legacy reference: `settings-imports.js` `renderTafwijMatchingPanel` (L1610), `buildTafwijTeacherOptions` (L1547), `finalizePendingTafwijImport` (L1665); `main/repos/staff.js` `saveTafwijAliases` (L731).

- Application service `FetTeacherMappingService` (session year + cycle):
  - `GetUnresolvedAsync()`: unresolved entries (key, source name, subjects and classes from its slots, candidates) and the year's teachers grouped as «اقتراحات تلقائية», «نفس المادة: X» (teacher `SubjectLabel` equal to a slot subject after `SubjectAveraging.NormalizeSubjectName`), then the rest by subject. For a CIN-shaped code with no CIN match, suggest teachers whose `Cin` is empty but whose subject matches (likely a teacher created manually without CIN); the CIN-less same-subject teachers are listed first, and the full teacher list always stays selectable.
  - `SaveAsync(IReadOnlyList<(key, teacherId)>)` in one unit of work. For each pair:
    - Refuse if the alias key already belongs to another teacher of the year («الاسم … مرتبط مسبقاً بالأستاذ …»).
    - Upsert `TeacherAlias` (source `manual:fet`).
    - Patch the stored document: `teacherMetaByKey[key]` (`teacherId`, `teacherName`, `displayName`, `matchStatus="manual"`) and the `teachers` array, and remove the key from `unresolvedTeacherKeys`.
    - Write one audit entry. Requires `TeachersWrite` or `ImportWrite`; pick one and test it.
- App: a panel in `ImportCenterView.xaml` under the review area.
  - When it shows: after an FET commit with unresolved keys, and on page activation when the session-cycle document has `unresolvedTeacherKeys`. The banner reads «يوجد N اسم من ملف FET لم تتم مطابقته بعد» with a «مراجعة الآن» button.
  - Columns: الاسم في FET | الحالة (غير مطابق / متعدد / منصب شاغر) | الاختيار (ComboBox with grouped items).
  - Buttons: «حفظ المطابقات», «تخطي مؤقت».
  - All strings in resx. Keyboard accessible; set `AutomationProperties.Name` on the ComboBoxes (follow the `.uitest/a11y.psm1` checks).
- Saved aliases make the next import (either cycle) auto-match the same names or codes.

## 8. Phase 5: Import Center wiring

P5.1 Cards (`ImportCenterViewModel.InitializeCards`)
- Remove the hard-coded `IsEnabled = false` / `DisabledReason` from both cards; `ApplyCommitterAvailability` keeps them off when a committer is missing.
- FET filter: `"FET (*.fet;*_teachers.xml;*_activities.xml)|*.fet;*_teachers.xml;*_activities.xml|XML (*.xml)|*.xml"`. Update `Import_Card_Fet_Desc`: «ملف ‎.fet المحلول، أو ملف مسار ‎.fet مع ‎_activities.xml، أو ‎_teachers.xml». Make sure the drop zone (`ImportCenterView.xaml.cs` `DropZone_Drop`) accepts `.fet`.
- `RefreshStateAsync`:
  - PPR card: `RecordCount` = teachers of the year with `Source == "agent_xml"`, Imported/NotImported, label «أستاذ (الوزارة)».
  - FET card: teacher keys in the session-cycle document; status «N أستاذ (M غير محسوم)» or «غير محمّل».
  - Read-only queries on the new stores. No new prerequisites. Show the legacy order hint: التلاميذ ← ملف الوزارة ← FET ← النقط ← الغياب.
- `ClearCommand` on the FET card: delete the `(year, session cycle)` row after a confirm prompt (audited). Hide or disable Clear on the PPR card.

P5.2 Preview/commit UX
- Show each kind's review summary (counts from §4/§6) in the existing review area, with Rejects/Warnings and report export/copy.
- `FET_REPLACES_EXISTING` and the D3 institution warning both need explicit confirmation before `CommitCommand` executes. Reuse the existing confirmation pattern (`ChangesConfirmed` / review acknowledgement); don't invent a new one.
- After an FET commit: if `FET_OTHER_CYCLE_SKIPPED` fired, show the switch-cycle hint. Reuse `SwitchDestinationCommand` / `ImportResumeSlot` so the user can switch and re-preview the same file in one click. If unresolved keys remain, open the Phase 4 panel.

P5.3 History
- `LoadRecentImportsAsync` filters `["Student", "Grade"]`. Add `"ImportRun"` and make sure `RecentImportItem` renders the kind. The audit payload must carry the `ImportKind`; check `EfImportAuditSink` (~L57) and add it if missing.

P5.4 Existing tests to update
- `tests/Pencil2.App.Tests/ImportCenter/ImportCenterViewModelTests.cs` ~L144-147 asserts the teachers card is disabled. Change it: enabled with a registered committer, disabled with `IMPORT_UNAVAILABLE` without one.

## 9. Tests (all green via `dotnet/build.ps1` or `dotnet test dotnet/Pencil2.sln`)

Unit / integration:
- `TeacherNameKeyTests`, `TeacherCodeTests` (CIN normalization incl. trailing space, leading zeros), `MinistryDisciplinesTests`, `FetCycleClassifierTests` (Massar level codes, group prefixes, Arabic labels, unknown).
- `PprXmlReaderTests` on `ppr-mini.xml`:
  - Parsing: row count, namespace handling, inline schema skipped, CIN trim, `+01:00` date kept as the same calendar day, out-of-range date dropped.
  - Mapping: surplus detection, best-activity choice, cycle mapping and `ministry_assignment` for `CD_MODAFFE=17`, metadata.
  - Failures: wrong root → `ImportTemplateException`; DTD → rejected; malformed → `InvalidDataException`.
- `PprTeachersValidatorTests`: each code, diff counts, deterministic re-run, institution mismatch = review not block.
- `PprTeachersCommitterTests` (SQLite, migrated context like `StaffRepositoriesRoundTripTests`):
  - insert;
  - re-import = 0 changes;
  - name change → alias;
  - empty incoming keeps stored value;
  - `Subject` not overwritten when set;
  - manual affiliation untouched;
  - vanished ministry cycle → `IsActive=false`;
  - soft-deleted teacher with the same PPR doesn't collide.
- Migration `0011` test: backfill, unique `(school_year, cycle_code)`, two cycles coexist for one year. Importer maps legacy `cycle_code`.
- `JsonStaffTimetableReader`: F0 legacy-key test; cycle filter (a document stored for collegial isn't returned for qualifiant).
- `FetDocumentParserTests`:
  - `fet-mini.fet` and `fet-mini_teachers.xml` give the same slots.
  - `massar-mini.fet` + `massar-mini_activities.xml` merge correctly.
  - Bad companion → `FET_COMPANION_MISMATCH`.
  - Unsolved Massar file alone → `FET_NOT_SOLVED`.
  - Inactive activities skipped; duration expansion; split groups; subgroup students kept; multi-teacher activity gives each teacher a slot.
  - Day casing variants, BOM / no declaration / single line, version `5.27.3-morocco` with `xmlns:xsd`.
- `FetReaderTests`: companion discovery for each naming rule; picking `_activities.xml` finds the `.fet`; companion hash in metadata; `SourceMatchesStageAsync` detects a changed companion.
- `FetTimetableValidatorTests`:
  - Resolution: CIN match, alias, name, ambiguous, unmatched, placeholder.
  - Cycle split: other-cycle count, nothing left → cannot commit.
  - Slot conflict; `FET_REPLACES_EXISTING`.
- `FetTimetableCommitterTests`:
  - The written JSON read back through `JsonStaffTimetableReader` gives the expected lessons by id and by name, including morning/afternoon `H1` labels.
  - Replace semantics per cycle (the other cycle's row untouched).
  - Re-import gives the same document; 5 MB cap.
- `FetTeacherMappingServiceTests`: alias saved, document patched, conflict refusal, the next import auto-matches.
- Pipeline: preview → commit for both kinds through `ImportPipeline` with the audit sink (see `ImportAuditAtomicityTests`); a committer failure rolls back everything.

Local-only acceptance (`PENCIL2_SAMPLE_IMPORTS_DIR=D:\Projects`, skipped in CI):
- `10401E_20260901.xml`: 88 rows, 0 rejects, `school_code=10401E`, `export_date=2026-09-01`, 71 people with service rows, cycles 3A ×54 / 2A ×32, 2 empty-cycle warnings.
- `…_data_and_timetable.fet` in session cycle qualifiant: 77 teachers, 1018 placed activities, 1476 slots, 0 rejects, 7 placeholder warnings, 0 other-cycle slots (lycée only), `school_code=14007Z`.
- Same `.fet` with session cycle collegial: everything skipped → cannot commit, with the switch-cycle message.
- `…_teachers.xml`: 1476 slots, same per-teacher slot sets as the `.fet`.
- `16\…_activities.xml` picked directly: companion `.fet` found in the folder, same 1476 slots.

## 10. Manual verification checklist

1. School code `10401E`, year active: PPR card enabled; the sample previews 88 valid rows plus warnings; commit; the staff page lists 88 teachers with source «الوزارة»; re-import shows 0 new / 0 updated.
2. Another school code configured: PPR preview shows the institution warning and needs acknowledgement, then commits.
3. FET card, cycle qualifiant: the Ibn Sina `.fet` previews 77 teachers, all unmatched (different school; expected), shows the institution warning (14007Z) and commits. The staff attendance page no longer shows `Staff.NoTimetable` for qualifiant and still shows it for collegial.
4. Mapping panel: map two names, save, re-import the same `.fet`: those two match automatically.
5. Pick `16\…_activities.xml`: same result as the `.fet`. Copy it alone to an empty folder and pick it: `FET_COMPANION_MISSING`.
6. Recent imports list shows the PPR and FET runs.
7. When a real Massar export of 10401E plus its solved output is available: teachers resolve by CIN against the imported PPR staff, and collège/lycée slots split across the two cycles.

## 11. Files to add or change

| Layer | Add | Change |
|---|---|---|
| Domain | — | `Teachers/TimetableDataRow.cs` (`CycleCode`) |
| Application | `Teachers/{TeacherNameKey, TeacherCode, ITeacherImportStore}.cs`; `ImportCenter/Ministry/{MinistryDisciplines, MinistryLabels}.cs`; `ImportCenter/Ppr/{PprTeachersValidator, PprTeachersCommitter}.cs`; `ImportCenter/Fet/{FetCycleClassifier, FetTimetableValidator, FetTimetableCommitter, FetTeacherResolver, FetTeacherMappingService, ITimetableDataStore}.cs` | `ImportCenter/ImportErrorCodes.cs`; `ImportCenter/ImportPipeline.cs` (switch, companion hash); `ImportCenter/ImportPreflight.cs`; `ImportCenter/ImportNormalizer.cs` (only if folding rules are missing); `Staff/StaffTimetable.cs`, `Staff/{StaffAttendanceService, DailyReportService, CompensationService}.cs` (cycle) |
| Infrastructure | `ImportCenter/Readers/{SafeXml, PprXmlReader, FetReader}.cs`; `ImportCenter/Readers/Fet/{FetDocumentParser, FetDayMap}.cs`; `Repositories/{EfTeacherImportStore, EfTimetableDataStore}.cs`; migration `0011_TimetableDataCycle` | `Repositories/JsonStaffTimetableReader.cs` (F0 + cycle); `Data/TimetableDataRowEntityConfiguration.cs`; `Data/ServiceCollectionExtensions.cs`; `Importer/ImportTables.cs` (+ mapping); `Audit/EfImportAuditSink.cs` (kind in payload, if missing) |
| App | mapping panel view-model + XAML section | `ImportCenter/ImportCenterViewModel.cs`; `ImportCenter/Views/ImportCenterView.xaml(.cs)`; `Services/AppComposition.cs`; `Resources/Strings.resx`; `Resources/Strings.fr.resx`; `Timetable/TimetableViewModel.cs` (comment) |
| Tests | fixtures + test classes from §9 | `ImportCenterViewModelTests.cs`; `StaffRepositoriesRoundTripTests.cs`; staff service test fakes (new cycle parameter) |
| Docs | — | `docs/dotnet-migration/status.md`; `import-center-improvement-plan.md` Phase D rows; `decisions.md` (D3, D5, D6 entries) |

Persisting extra ministry columns (`total_hours`, `diploma_*`, `source_activity_json`…, listed as dropped in `decisions.md` ~L478) is a separate change that needs explicit approval.

## 12. Order of work (each step builds and passes all tests before the next)

1. F0 reader key fix + test.
2. P0 groundwork (codes, strings, SafeXml, TeacherNameKey, TeacherCode, MinistryDisciplines, FetCycleClassifier, fixtures).
3. PPR: reader → preflight → validator → committer → registration → card enabled.
4. Storage S1-S3: migration, reader/consumer cycle parameter, store.
5. FET: parser → reader (companion logic, pipeline hash) → validator → committer → registration → card enabled.
6. Mapping panel.
7. History, counts, clear, switch-cycle hint, docs.

Don't stage anything from `D:\Projects` (sample files) or the Massar report's `_rea/` workspace.

## 13. Remaining open points (no answer needed to start)

- Massar teacher codes = CIN is inferred (Massar report §6.3 shows the code shape only). Verify with a real Massar export + PPR file of the same school; the name and alias fallbacks cover it if the inference is wrong.
- A same-school PPR + FET pair is still needed to judge name-matching quality on Arabic-named FET projects like the Ibn Sina one.
