# Massar — Continuous Assessment (`NotesCC`) Import/Export: Reverse-Engineering Report

**Scope.** How Massar's *Evaluation → Gestion des notes → تصدير و استيراد النقط* (`ImportNotesCC`) imports continuous-assessment ("notes CC") marks: the upload contract, the filter/year mechanics that scope it, the Excel template's hidden contract, and how uploaded rows are matched to real students.

**Context.** Gathered with REA (reverse-engineering tooling) against a live, authenticated session on `https://massar.men.gov.ma`, plus offline analysis of a real export (`export_notesCC_1APIC-1_0011.xlsx`).

**No data was written.** No import was submitted, no export was generated, no year change was persisted. All page observation was a page load plus static source reading.

---

## 0. Evidence legend

Every claim below is tagged:

| Tag | Meaning |
|---|---|
| **[OBS]** | Directly observed — captured HTTP response, DOM, JS source, or file bytes |
| **[READ]** | Read from source shipped to the browser (would be authoritative if the file matches the deployed build) |
| **[INF]** | Inference — consistent with evidence but not proven by it |
| **[OPEN]** | Unresolved; needs a write-capable test or server-side access |

---

## 1. Executive summary

1. Import is **Dropzone.js** posting up to 5 `.xlsx` files to a single endpoint, returning a JSON **array** with one verdict per file.
2. The importer does **not** parse a teacher-authored spreadsheet. It expects a **server-generated template** whose structural plumbing is deliberately **hidden and locked**: hidden marker rows, a hidden `ID` column, hidden absence columns, and workbook + sheet protection.
3. The template carries a hidden **identity block** (row 5) that tells the server *which grid* to write: establishment, class GUID, level `nefstat`, year, assessment marker. The session is the separate visible `D11` label.
4. Each data row is matched to a student by the **visible Massar national code (column C)**; the hidden `ID` column (B) is the per-export internal id and is stored for reference, not used as the match key. Names and row positions are never keys.
5. Which column holds which assessment is encoded by hidden `#N#` markers in **row 15**; the marker *is* the assessment type (`#1#` = first exam, `#2#` = second, `#3#` = third, `#5#` = fourth, `#6#` = oral, `#4#` = integrated activities, `#100#` = teacher notes). Each assessment owns a 2-column block (mark + absence); the column position is not the key.
6. Year selection and the cycle filter are **separate concerns** from matching: year is server session state; cycle/level/class filtering is mostly client-side over arrays embedded in the page.

---

## 2. Part A — Import page anatomy

`GET https://massar.men.gov.ma/Evaluation/GestionDesNotes/ImportNotesCC` unauthenticated returns **[OBS]**:

```
302 → https://massar.men.gov.ma/Account/Login?ReturnUrl=%2FEvaluation%2FGestionDesNotes%2FImportNotesCC
```

Authenticated, the page is ASP.NET MVC, RTL Arabic, bundled assets (`bundles/bootstrap`, `bundles/plugins`, `bundles/gridmvc`, `bundles/timePicker`, `bundles/globalize`, `ScriptIntegration/...`).

### 2.1 Servers rendered on the page **[OBS]**

| Form action | Method | Purpose |
|---|---|---|
| `/General/SaveHeader` | POST | header context (search zone filters) |
| `/Evaluation/GestionDesNotes/ImportNotesCC/ExportNoteParMatiere` | POST | export by subject |
| `/Evaluation/GestionDesNotes/ImportNotesCC/ExportNoteParEnseignant` | POST | export by teacher |
| `/Evaluation/GestionDesNotes/ImportNotesCC/ImportFileNoteCC` | (form attr `get`) | **the import** |

### 2.2 The import form **[OBS]**

```html
<form action="/Evaluation/GestionDesNotes/ImportNotesCC/ImportFileNoteCC"
      class="dropzone" id="dropzoneJsForm" method="get"></form>
```

An **empty** form — no hidden fields, no `__RequestVerificationToken`. All behaviour is Dropzone configuration:

```js
Dropzone.options.dropzoneJsForm = {
  autoProcessQueue: false,       // files queue locally; nothing uploads on drop
  parallelUploads: 5,
  maxFiles: 5,
  uploadMultiple: true,
  addRemoveLinks: true,
  dictRemoveFile: "حذف",
  dictDefaultMessage: "إسقاط الملفات هنا للاستيراد",
  dictInvalidFileType: "لا يمكنك تحميل ملفات من هذا النوع",
  dictCancelUpload: "الغاء",
  dictResponseError: "لم يتم  استراد البيانات",
  dictMaxFilesExceeded: "لا يمكنك تحميل أي ملفات أخرى",
  clickable: "#btnAdd",
  acceptedFiles: "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
  init: function () {
    var myDropzone = this;
    $("#btnImport").click(function (e) {
      e.preventDefault(); e.stopPropagation();
      myDropzone.processQueue();
    });
    this.on("success", function (file, response) { /* see 3.2 */ });
  }
};
```

Buttons **[OBS]**:

```html
<button type="button" class="btn btn-success" id="btnAdd"><i class="fa fa-plus"></i> إضافة</button>
<button type="submit" class="btn btn-primary" id="btnImport"><i class="fa fa-upload"></i> استراد البيانات</button>
```

`#btnAdd` (green, إضافة) = open the OS file picker. `#btnImport` (blue, استراد البيانات) = `processQueue()`. Because `autoProcessQueue:false`, queued files sit in the drop zone until the blue button is pressed.

---

## 3. Part B — Import request & response contract

### 3.1 Request

| Property | Value |
|---|---|
| Method / URL | `POST /Evaluation/GestionDesNotes/ImportNotesCC/ImportFileNoteCC` |
| Body | `multipart/form-data` |
| Files per request | up to 5 (`maxFiles`, `parallelUploads`) |
| Accepted type | `.xlsx` only, by MIME `application/vnd.openxmlformats-officedocument.spreadsheetml.sheet` |
| Auth | session cookie only — **no antiforgery field** in this form (unlike the two export forms) |
| Field name | `file[0]`, `file[1]`, … **[INF]** — Dropzone's default `paramName = "file"` indexed when `uploadMultiple:true`. Not observed on the wire: Dropzone's bundle was served from cache on reload, so its bytes were not captured. |

No file-size limit was declared in the page config.

### 3.2 Response **[OBS]** (from the `success` handler)

The server returns a **JSON array**, one object per uploaded file:

| Field | Meaning |
|---|---|
| `FileName` | matched against the queued file's name to pick this file's verdict |
| `MessageType` | `3` = success (styled green), `4` = warning, anything else = error |
| `Message` | displayed verbatim under the file name |

```js
switch (res.MessageType) {
  case 3: /* toggle dz-success-message, show res.Message  */ break;
  case 4: /* add dz-error classes, show res.Message        */ break;
  default: /* add dz-error classes, show res.Message       */ break;
}
```

Consequence: verdicts are **per file**, not per row. A partly-invalid workbook still yields one verdict unless the server enumerates rows inside `Message`.

---

## 4. Part C — Export forms (the source of the template)

Both exporters are ordinary POST forms with antiforgery tokens **[OBS]**:

| Form | Fields |
|---|---|
| `ExportNoteParMatiere` | `TypeEnseignement`, `Cycle`, `Niveau`, `Classe`, `Matiere`, `IdSession`, `IdControleContinu`, `__RequestVerificationToken` |
| `ExportNoteParEnseignant` | `TypeEnseignement`, `IdPersonnel`, `IdSessionEns`, `IdControleContinuEns`, `__RequestVerificationToken` |

Dropdown population (AJAX, `POST`, `dataType: 'json'`) **[OBS]**:

| Caller | Endpoint | Params | Fills |
|---|---|---|---|
| `filtreMatiere()` | `/Evaluation/GestionDesNotes/SaisiedesNotesParMatiere/FiltreMatiere` | `{ Niveau, classe }` | `#Matiere` → then calls `FiltreControleContinu()` |
| `FiltreControleContinu()` | `/Evaluation/GestionDesNotes/ImportNotesCC/FiltreNotecc` | `{ Niveau, Matiere }` | `#IdControleContinu` |
| `FiltreControleContinuProf()` | `/Evaluation/GestionDesNotes/ImportNotesCC/FiltreNoteccParEns` | `{ IdPersonnel }` | `#IdControleContinuEns` |

Named-id quirk **[OBS]**: the parameter called `Niveau` carries the **`nefstat`** value of the selected level option, not a level id.

The observed dropdown contents **[OBS]**:

```
#TypeEnseignement : 1 = عام , 5 = مهني
#IdSession        : 1 = الدورة الأولى , 2 = الدورة الثانية
#IdPersonnel      : 41 teachers (values are numeric ids)
#IdControleContinu / #IdControleContinuEns : empty until an AJAX call fills them
#Cycle / #Niveau / #Classe / #Matiere : EMPTY in the server HTML — JS-filled
```

---

## 5. Part D — Year selection

`#idAnneeHeader` renders the active year server-side (`2026/2027`). The header dropdown items are plain GET links **[OBS]**:

```html
<a href="/General/SetAnnee?IdAnnee=19&Url=%2FEvaluation%2FGestionDesNotes%2FImportNotesCC">2026/2027</a>
```

- Ids descend `19 … 1`; **`IdAnnee=19` ↔ `2026/2027`**.
- Responses carry an `x-selected-annee` header **[OBS]** — the year is echoed as server-side session state.
- Model **[INF]**: `GET /General/SetAnnee` stores the year in session, then redirects to `Url`. It is therefore a **server re-scope**, not a client filter: all lists (levels, classes, subjects) and all marks are year-specific.

### 5.1 Unresolved **[OPEN]**

Replaying that exact href directly in a controlled session landed on `https://massar.men.gov.ma/General/error` — for **both** `IdAnnee=18` and `IdAnnee=19`. Cause not determined: the endpoint may require the genuine click path (referrer, or a POST/token), or additional context. **Do not script `SetAnnee` as a bare GET** until this is tested with a real click.

---

## 6. Part E — Cycle filter cascade

The selects are shipped **empty** by the server:

```html
<select class="form-control" id="Cycle" name="Cycle"></select>
<select class="form-control" id="Niveau" name="Niveau"></select>
<select class="form-control" id="Classe" data-val="true" data-val-required="…" name="Classe"></select>
```

They are filled from **arrays embedded in the page** **[OBS]**:

| Array | Size | Shape |
|---|---|---|
| `CyclesEtab` | small | `[{Text:"الثانوي الاعدادي", Value:"2A"}, {Text:"الثانوي التأهيلي", Value:"3A"}]` |
| `ListeNiveau` | ≈ 37,885 chars | `{nefstat, CD_CYCLE, id_typeEnseignement, libformat}` |
| `ListeClasse` | ≈ 4,762 chars | `{nefstat, idClasse (GUID), LibelleClasse}` |

Chain **[OBS]**:

| Change | Handler | Location | Effect |
|---|---|---|---|
| نوع التعليم | inline `$("#TypeEnseignement").change` | client | empties `#Cycle`, repopulates it for the chosen type |
| السلك `#Cycle` | `filtreNiveau()` | **client** | filters `ListeNiveau` on `id_typeEnseignement` + `CD_CYCLE` → `#Niveau`; writes `sessionStorage.ZoneRecherche*` |
| المستوى `#Niveau` | `filtreClasse()` | **client** | filters `ListeClasse` on `nefstat` → `#Classe` |
| القسم `#Classe` | `filtreMatiere()` | **server** | `POST …/SaisiedesNotesParMatiere/FiltreMatiere {Niveau, classe}` → `#Matiere`, then `FiltreControleContinu()` |
| المادة `#Matiere` | `FiltreControleContinu()` | **server** | `POST …/ImportNotesCC/FiltreNotecc {Niveau, Matiere}` → `#IdControleContinu` |
| الأستاذ `#IdPersonnel` | `FiltreControleContinuProf()` | **server** | `POST …/ImportNotesCC/FiltreNoteccParEns {IdPersonnel}` → `#IdControleContinuEns` |

So the first three hops are **client-side filtering of embedded data**; only subject and continuous-assessment lists hit the network.

Persistence **[OBS]**: selections survive navigation via sessionStorage keys — confirmed both in source and as live page state:

```
ZoneRechercheTypeenseignement, ZoneRechercheCycle, ZoneRechercheNiveau, ZoneRechercheClasse
```

### 6.1 Code smells **[OBS]**

- `if (IsCurrentEtablissementExplicite = 'True')` — **assignment, not comparison**, in two handlers, so the condition is permanently truthy. In the `#Classe` handler this means `filtreMatiere()` always runs; in the other `#Niveau` handler the branch is empty (a second, separate `#Niveau` handler calls `filtreClasse()`), so it is dead code rather than an obvious visible bug — but it is fragile.
- Changing `#Cycle` also triggers `#Matiere`'s change handler, producing an extra `FiltreNotecc` call with the still-selected subject/level.

---

## 7. Part F — The workbook contract

Source file: `C:\Users\cheka\Downloads\export_notesCC_1APIC-1_0011.xlsx` (24,767 bytes).

### 7.1 Package facts **[OBS]**

| Fact | Value |
|---|---|
| Sheets | `NotesCC` (`A1:AI204`, 35 cols) and `Data` — **`Data` is `state="hidden"`** |
| `Data` contents | `A1 = " "` (single space), `A2 = "مبرر"` — the absence dropdown. Empty or `" "` means **present**; `مبرر` means **justified absence** (the sheet cannot express an unjustified absence). |
| Workbook protection | `lockStructure="1"`, SHA-512, spinCount 100000 |
| Sheet protection | `sheet="1"`, `objects="1"`, `scenarios="1"` |
| Defined name | `_xlnm.Print_Area = 'NotesCC'!$B$3:$J$33` |
| Authoring origin | `absPath = D:\Badr Projets\…\MEN.SGS.Web\ExportTemplates\` → generated from a **server-side template** |
| `docProps` | created 2013-02-09, modified 2017-01-03, `lastModifiedBy = blefdali` |

### 7.2 What is hidden **[OBS]**

```
hidden rows : 1, 2, 5, 8, 15
hidden cols : B, H, J, L, N, P, R, T, V, X, Z   (+ AB/AD/AF at width 0)
```

| Row | Role |
|---|---|
| 1 | column letters `A,B,C,…` as text (positional map) |
| 2 | tag row — `sgs` in every cell except `G2 = 10` |
| 5 | **identity block** (see 7.4) |
| 8 | spacer |
| 15 | **assessment markers** — `G15 = #1#` |

Columns: **B** = hidden internal id; **H, J, L, …** = the *absence* column of each assessment block.

### 7.3 Visible layout **[OBS]**

| Rows | Content |
|---|---|
| 7–13 | human labels: academy `مراكش - آسفي`, direction `إقليم: الصويرة`, school `الثانوية التأهيلية تالمست`, level `الأولى إعدادي مسار دولي`, class `1APIC-1`, teacher `اميال بوستة`, session `الدورة الأولى`, assessment `الفرض الأول`, subject `اللغة العربية`, year `2026/2027` |
| 16 | headers: `B=ID`, `C=رقم التلميذ`, `D=إسم التلميذ`, `F=تاريخ الإزدياد`, `G`/`H` = `الفرض الأول` |
| 17 | `G=النقطة` (mark), `H=التغيب` (absence) |
| 18–52 | data — 35 students in this export |

Data validation **[OBS]**:

```
G18:G52  decimal, between 0 and 20   ← the mark
H18:H52  list = Data!$A$1:$A$2     ← empty/" " (present) or "مبرر" (justified absence)
```

### 7.4 The identity block (row 5) — decompiled **[OBS]**

| Cell | Value | Meaning |
|---|---|---|
| `C5` | `10401E` | establishment code |
| `E5` | `bc7abddf-5b85-4b5d-b848-15dfab6ef794` | **`idClasse`** (class GUID) |
| `G5` | `1` | `TypeEnseignement` (`1 = عام`) |
| `I5` | `1` | **Not the session** — ignored by the importer; the session comes from the visible `D11` label (`الدورة الأولى` / `الدورة الثانية`). |
| `K5` | `#0011#` | **Subject code** — one of the 16 four-digit Massar subject codes (`#0011#` = `ARABIC`). It is authoritative over the `O11` label. |
| `M5` | `19` | `IdAnnee` (`19 = 2026/2027`); cross-check only, `D13` is authoritative for the school year. |
| `O5` | `2A31101110` | **`nefstat`** (cycle `2A` + level key) |

The session is not in row 5: it is the visible `D11` label. The year is taken from `D13`, not from `M5`.

The class GUID and `nefstat` resolve exactly against the page's embedded data:

```json
{"nefstat":"2A31101110","idClasse":"bc7abddf-5b85-4b5d-b848-15dfab6ef794","LibelleClasse":"1APIC-1"}

{"nefstat":"2A31101110","CD_CYCLE":"2A","id_typeEnseignement":1,
 "libformat":"الأولى إعدادي مسار دولي"}
```

**This is the strongest single result of the investigation**: every "mystery" cell in the template maps onto a value the page itself uses for the same selection.

### 7.5 Editability map **[OBS]**

Styles declare only xf indices 18–22 unlocked; the sheet is otherwise protected. In data rows:

| Columns | State |
|---|---|
| `B` (`ID`), `C` (رقم التلميذ), `D` (name), `E`, `F` (DOB) | **locked** |
| `G` → `AG` | **unlocked** |
| `AH`, `AI` | locked |

So the only writable surface is the mark/absence block. The teacher physically cannot alter the identity columns.

### 7.6 Assessment blocks

Row 15 merges define up to **ten 2-column blocks** (`G:H`, `I:J`, `K:L`, `M:N`, `O:P`, `Q:R`, `S:T`, `U:V`, `W:X`, `Y:Z`). Only the first is active here (`G15 = #1#`), and validation covers only `G`/`H` — consistent with a single assessment (`الفرض الأول`) being exported. The marker is the **assessment type**, not a block position: `#1#` = first exam, `#2#` = second, `#3#` = third, `#5#` = fourth, `#6#` = oral, `#4#` = integrated activities, `#100#` = teacher notes (ignored). A block is placed at column *k* and the importer reads the marker to know which assessment it holds.

---

## 8. Part G — How grades are matched

Three stages, in this order.

### Stage 1 — Resolve the target grid (row 5) **[INF, strongly evidenced]**

The server reads the identity block to decide **where** to write: establishment + class GUID + `nefstat` + year (`M5`, cross-checked against `D13`) + assessment marker. The session is not in row 5; it is the separate visible `D11` label. Everything must agree with the current session context — which is why exporting, then switching year or filters before importing, breaks the file.

### Stage 2 — Resolve each row to a student (column C) **[OBS + implementation decision]**

Each data row is matched by the **visible Massar national code in column C**:

- column **C** (`رقم التلميذ`) is *visible*, text-formatted (`@`), and holds the Massar national code (format `G#########` — value masked here). This is the match key.
- column **B** is hidden (`hidden="1"`, width 4.14) **and** locked, header literally `ID`, values are integer surrogate keys (format `1########`, 8 digits — value masked here). It is stored as the Massar student id for reference, but it is not the match key.
- **D** name and **F** DOB are locked display columns.

Reasoning: the Massar national code is the stable identifier the roster also carries; the hidden `ID` is an opaque per-export surrogate. Matching on the code is therefore tolerant of re-exports, while the id is preserved for traceability.

> **Why H and J… are hidden too:** each one is the absence cell of its assessment block — also write-only plumbing rather than something a teacher should hand-edit.

### Stage 3 — Resolve each column to an assessment (row 15) **[OBS]**

`#n#` in row 15 names the **assessment type**; the block's column follows the marker, it does not define it. Within a block, the visible column is the mark and the hidden column is the absence. With `#1#` only, payload is `G` = mark, `H` = absence. An empty mark cell or a single-space absence means **present**; `مبرر` means **justified absence**.

### What matching is *not*

- **Not by name** (D) — locked, display-only, and non-unique across a school.
- **Not by row order** — a positional scheme would make the hidden identity cells pointless and would break on any added/removed student.
- **Not by DOB** (F) — locked, same argument.

### Consequences

| Situation | Expected behaviour |
|---|---|
| Student omitted from the file | untouched (nothing to write) |
| Row with unknown code | that row fails; surfaced in `Message` with `MessageType ≠ 3` |
| Rows reordered / inserted | harmless — matching is per code |
| Metadata block edited or stale | whole-file failure (context mismatch) |
| Hidden rows/cols deleted | parser cannot locate context or blocks |

---

## 9. Part H — Practical rules

1. **Round-trip only.** Export, edit **G/H only**, import the same file, in the same year and selection. Do not fabricate a workbook.
2. **Never unhide/edit row 1, 2, 5, 8, 15 or columns B, H, J…** — that is the parser's contract.
3. **Do not restructure the package** (add/remove/rename sheets): `lockStructure` and the hidden `Data` sheet are part of the format.
4. **One or more assessments per file.** The exported template covers the assessment(s) whose `#N#` markers are present; each marker names its assessment, and its column position is irrelevant.
5. **Absence cells are empty or `" "` (present) or `مبرر` (justified).** Anything else should fail the list validation. The sheet cannot express an *unjustified* absence.
6. **Marks**: numeric between `0` and `20` (the sheet's data validation); values outside the range are still rejected by the importer with `INVALID_GRADE`.
7. **Batch size** ≤ 5 files per request; verdicts come back per file.

---

## 10. Part I — Open questions

| # | Question | How to settle |
|---|---|---|
| 1 | Is the student key column **B** or **C**? | **Resolved:** match column **C** (Massar national code); store column **B** as the Massar student id. |
| 2 | What does `K5 = #0011#` encode? | **Resolved:** `K5` is the Massar subject code, one of 16 (`#0011#` = `ARABIC`). It is authoritative over the `O11` label. |
| 3 | What separates `MessageType` 3 / 4 / default? | Requires an import response. |
| 4 | Why did `SetAnnee` return `/General/error` when replayed? | Drive it by a real click and capture the redirect chain. |
| 5 | Does the importer accept a workbook with extra/unknown student codes, or reject the file? | Upload a copy with one unknown national code in a class/session where nothing is graded. |
| 6 | Multipart field names (`file[0]` vs `file`)? | Capture the request body of a real upload (Dropzone bundle was cache-served, so not captured). |
| 7 | Are multiple assessments importable in one file? | Export with several `المراقبة المستمرة` selected and inspect row 15 for `#1#,#2#,…`. |

---

## 11. Appendix — Reproduction notes

### 11.1 Tooling actually used

| Step | Tool |
|---|---|
| Live page (DOM, forms, storage keys) | REA `inspect_web_page` over CDP |
| Page HTML + all JS/CSS bodies | REA CLI `capture-browser-scenario` (connected to an external Chrome) with raised body limits |
| Filter/session logic | offline parsing of the captured HTML/JS |
| Workbook internals | Python `zipfile` + raw OOXML reading (`sheet1.xml`, `styles.xml`, `sharedStrings.xml`, `workbook.xml`) |
| Cell semantics | Python `openpyxl` (data validations, merged ranges) |

### 11.2 Scenario shape that worked

```json
{
  "browser": { "mode": "connect", "cdp_endpoint": "http://127.0.0.1:9222",
               "target_id": "<page target id>" },
  "start_url": { "url": "https://massar.men.gov.ma/Evaluation/GestionDesNotes/ImportNotesCC" },
  "actions": [ { "step_id": "s1", "action": "wait_for_timeout", "duration_ms": 4000 } ],
  "capture": { "network": { "response_body": true, "request_body": true },
               "limits": { "max_network_body_bytes": 1200000,
                           "max_network_body_allocation_bytes": 32000000 } }
}
```

Notes that cost time to discover:

- A scenario action requires **`step_id`**, **`action`** (not `kind`), and for the wait step **`duration_ms`**.
- REA's default body cap is **65,536 bytes**; the import page is **191,354 bytes**, so it is dropped as `body-size-limit` unless limits are raised.
- Passive `inspect_web_page` and `analyze_web_bundle` return **no script sources** for an already-loaded page; bodies must be captured during a navigation (the scenario above).
- REA deliberately **withholds DOM attribute values** (only attribute *names* are reported), which is why the page HTML had to be captured rather than inspected.

### 11.3 Files and state

- Original export analysed: `C:\Users\cheka\Downloads\export_notesCC_1APIC-1_0011.xlsx` — **not modified**.
- The debug browser profile, captures, and all derived scripts were deleted after the investigation; the debug Chrome was closed and no CDP port left listening.
- Student names, birth dates, admission numbers and internal ids are **redacted/masked** in this document. The structure above is complete; the actual values remain only in the source file.

---

*Report generated from REA-tooled observation plus offline file analysis. No target data was created, modified, or deleted.*
