# Massar — Monthly Absence (`ImportExportAbsenceMensuelles`) Import/Export: Reverse-Engineering Report

**Scope.** How Massar's *Evaluation → Absence → استيراد وتصدير الغياب الشهري* page
(`https://massar.men.gov.ma/Evaluation/Absence/ImportExportAbsenceMensuelles`) works: every control on the
page, the client/server logic behind it, the exact HTTP contracts of the three live endpoints
(`/Export`, `/CheckForErrors`, `/ImportFile`), the hidden Excel template contract, and the state model that
gates the workflow.

**Session.** Live, authenticated session of the establishment `الثانوية التأهيلية تالمست` (code `10401E`),
school year `2026/2027` (`IdAnnee=19`), first session (`الدورة الأولى`).

**Tooling.** REA (browser scenario capture, screenshot, CDP probes) + the user's own Firefox session cookies
injected into an isolated controlled Chromium 156 profile; offline OOXML/JS analysis on the captured bytes.

**No school data was written.** Read-only validation queries and server-generated export files were produced;
the import endpoint was exercised only with **deliberately invalid workbooks** (see §0). State was re-verified
afterwards (§0.3).

---

## 0. Disclosure of actions taken, and non-mutation check

### 0.1 Actions

| Action | Count / detail | Effect |
|---|---|---|
| `GET` page (authenticated) | several navigations | read-only |
| `POST /CheckForErrors` | ~40 queries (validation only) | read-only verdicts `{"error":…,"message":…}` |
| `POST /Export` | 13 exports (October/September, 1APIC-1/TCSF-1/2APIC-1, Session 1/2/3, parameter edge cases) | server-generated `.xlsx` downloads; **no mutation** |
| `POST /ImportFile` | 5 requests, **all deliberately invalid files** (`garbage.xlsx` = plain text, `minimal.xlsx` = unrelated openpyxl workbook, `empty.xlsx` = 0 bytes, one 2-file request) | every file rejected (MessageType 2); **no valid import ever submitted** |
| Page interaction | select changes, export-button clicks, Dropzone queue/clear | UI state only |

### 0.2 PII handling

The exported workbooks contain the real class roster (names, Massar codes, internal ids). They are kept only
under `_rea/downloads/` (git-ignored) and are **not** reproduced in this report. Every identifier below is
either a structural value (code/GUID/label) or masked.

### 0.3 Non-mutation verification (after all probes) **[OBS]**

`POST /CheckForErrors` re-run against the classes used in the import probes:

| Target | Before | After |
|---|---|---|
| 1APIC-1, month 10 (invalid imports attempted here) | `{"error":false,"message":-1}` | `{"error":false,"message":-1}` |
| 1APIC-1, month 9 (already entered) | `{"error":true,"message":4}` | `{"error":true,"message":4}` |
| TCSF-1, month 10 (exports only) | `{"error":false,"message":-1}` | `{"error":false,"message":-1}` |

Import verdicts were per-file rejections, and the month-10 "not entered" business state is unchanged.

---

## 1. Evidence legend

| Tag | Meaning |
|---|---|
| **[OBS]** | Directly observed — captured HTTP response, DOM, JS source, OOXML bytes, or live probe |
| **[READ]** | Read from code shipped to the browser |
| **[INF]** | Inference — consistent with evidence but not proven by it |
| **[OPEN]** | Unresolved; needs a write-capable test or server access |

Live-probe artifacts are cited by file name under `_rea/` (e.g. `[OBS: probe3.json]`). The browser capture is
Evidence `ev_d469f2472e8441f8d36c29858ff487d178e9e560b66cc8049532eff60a97b1c9`; the screenshot is
`ev_bd9bc317193a3121a443fddbf568cc056f4096ace9ae5c065df83bf3f1f36c64`.

---

## 2. Executive summary

1. The page is a **two-box screen**: *معايير البحث* (filter panel + blue **تصدير البيانات** export button) and
   *استيراد البيانات* (Dropzone import area + green **إضافة** and blue **استراد البيانات** buttons). Screenshot:
   `_rea/page-full.png`.
2. The filter panel's four-level cascade (**نوع التعليم → السلك → المستوى → القسم**) is **100 % client-side**.
   The server ships the selects empty; JS fills them from three arrays embedded in the page:
   `ListeNiveau` (334 national levels, ~48.6 KB), `ListeClasse` (47 classes of this establishment, GUID + `nefstat`
   + Arabic label), `CyclesEtab` (2 cycles). No AJAX exists for filtering on this page (unlike the NotesCC page).
3. Month (`Mois`) and session (`Session`) are ordinary server-rendered selects: **11 months** with values
   `9,10,11,12,1,2,3,4,5,6,7` (September→July, August absent) and currently **one session** (`1 = الدورة الأولى`).
4. **Export button** → jQuery submit handler → **synchronous** `POST /CheckForErrors` with the six form fields →
   if `error:false`, the browser's unobtrusive validation runs (`#Classe` required, `المرجو ملء القسم`) → native
   **`POST /Export`** → `.xlsx` download. Any `error:true` blocks the download and shows `erros[message]`.
5. `CheckForErrors` returns **`{"error":false,"message":-1}`** normally and **`{"error":true,"message":4}`**
   when the selected class+month has **already had its monthly absence entered**. Evidence: all 2A classes
   blocked for September (already entered) while 3A classes are not; every other month is `-1`.
6. The **Excel template is not a per-day grid**. It is a **single visible sheet `Data`** carrying, per student,
   **four numeric aggregate counters**: justified days (F), justified hours (G), unjustified days (H),
   unjustified hours (I). There is no `مبرر` dropdown, no per-day columns, no marker rows.
7. Which grid the file targets is told by a **hidden identity row 2**: `C2` establishment code, `E2` class GUID,
   `F2` month, `G2` school-year id, `H2` `nefstat`, `I2` session. Everything else (labels, header, roster) is
   display/roster data. The identity row is byte-for-byte the same scheme used by the NotesCC template.
8. **Export is deterministic and read-only**: two exports of the same context produce **byte-identical OOXML
   parts** (only ZIP entry timestamps differ). Exports include already-stored absence values (e.g. September's
   hours), so the export reflects state — it does not initialise it.
9. **Server-side parameter binding** is looser than the UI: `Classe`, `Niveau`, `Mois`, `Session` are required
   (missing → generic `/General/error` page); **`Cycle` and `TypeEnseignement` are ignored** (byte-identical
   output with them missing or wrong). `Niveau` drives the level label + identity `H2` + **roster filtering**;
   `Classe` drives the class label + identity `E2`. A mismatch produces a template with **zero students**.
10. **The business gate is client-side only.** With `CheckForErrors` bypassed, `/Export` still produces a file
    for the blocked month (September). This is a real logic/security gap in the application.
11. **Import**: Dropzone posts **one multipart request** with field names `file[0]`…`file[4]` (up to 5 `.xlsx`),
    **no antiforgery token**, and receives a **JSON array** — one verdict per file:
    `[{"FileName","Message","MessageType","Load"}]`. Observed invalid files → `MessageType: 2` with the generic
    `لم يتم  استراد البيانات` (double space). The page renders `MessageType` 5/3 as success styling,
    4 as warning styling, anything else as error styling; `Load` is never read by the page.
12. **State model**: a monthly absence entry exists per (establishment, class, month, session, year). It is
    either *not entered* (template F–I blank) or *entered* (values present). The export gate exists to prevent
    re-issuing a template for a month already recorded; its Arabic warning text is inherited from the **daily**
    absence page and is misleading here.

---

## 3. Route, authentication and capture conditions

* Unauthenticated `GET` of the page redirects to
  `/Account/Login?ReturnUrl=%2FEvaluation%2FAbsence%2FImportExportAbsenceMensuelles` **[OBS at earlier
  NotesCC investigation and consistent here]**.
* Authentication is **cookie-based**: `.AspNet.ApplicationCookie` for `massar.men.gov.ma` plus the SSO
  `idToken` for `.men.gov.ma`. No bearer token, no antiforgery token required for any of the three endpoints.
* **Deep-link quirk [OBS]**: in a fresh session, the very first `GET` of the target URL landed on
  `/General/Modules`. After visiting `https://massar.men.gov.ma/` and `/General/Modules` in the same session, the
  direct `GET` returns `200` with the page. Cause **[INF]**: the application's "current establishment" context
  (set by `/General/UpdateHeaderFromcookie` and the header flow) is required by the absence controller; a bare
  deep link in a cold session has no establishment scope. Any automation must reproduce normal app navigation.
* Page identity **[OBS]**: HTTP body 183,988 B; post-JS DOM 177,576 B, sha256
  `61a420082fbafd6907e46db38aabda6b0db17a0062e86616b85d690424166f37`; title
  `MASSAR - 2 - /Evaluation/Absence/ImportExportAbsenceMensuelles`; `lang="ar" dir="rtl"`.
* Server responses echo the year: header **`x-selected-annee: 2026/2027`** (seen on the error page and AJAX
  responses) **[OBS]**.

---

## 4. Page anatomy

Screenshot: [`_rea/page-full.png`](_rea/page-full.png) (clean state, 1APIC-1 / أكتوبر selected).

### 4.1 Regions **[OBS]**

| Region | Contents |
|---|---|
| Box 1 `معايير البحث` (yellow) | 6 selects: نوع التعليم, السلك, المستوى, القسم, الشهر, الدورة; blue button **تصدير البيانات** (fa-download) |
| Box 2 `استيراد البيانات` (blue) | Dropzone area (`<form class="dropzone" id="dropzoneJsForm" action="…/ImportFile" method="get">`), green button **إضافة** (`#btnAdd`, fa-plus), blue button **استراد البيانات** (`#btnImport`, fa-upload) |
| Global chrome | year dropdown `#idAnneeHeader` (`2026/2027`; links `/General/SetAnnee?IdAnnee=19…14&Url=…`), language dropdown (`/General/SetCulture?culture=ar|fr`), notifications (8 items linking `/General/UpdateNotif?…&href=%2FTayssir%2FAbsence%2FSuiviAbsenceEtablissement`), help, establishment switcher, profile menu (`/Account/RenderPopupProfile`, `/Account/RenderPopupChangePassword`, `/Account/ResetMFA`, `/Account/LogOff`), collaboration sidebar. |

### 4.2 Forms **[OBS]** (`_rea/page-parts/forms.json`)

| Form | Action | Method | Token | Reality |
|---|---|---|---|---|
| `#FormExport` | `/Evaluation/Absence/ImportExportAbsenceMensuelles/Export` | `post` | **none** | live; the export form |
| `#dropzoneJsForm` | `/Evaluation/Absence/ImportExportAbsenceMensuelles/ImportFile` | markup `get`, **Dropzone forces POST** | **none** | live; import |
| `form.formEtab` | `/General/SaveHeader` | `post` | none | **dead** — fields are disabled labels only |
| `#antiForgeryForm` | — | — | **the only `__RequestVerificationToken` on the page** (108-char hidden input) | used only by the `/Account/ResetMFA` popup |

### 4.3 Page script stack **[OBS]**

The page uses the site's global bundles (`/bundles/jquery`, `bootstrap`, `plugins`, `gridmvc`, `timePicker`,
`globalize`, `/ScriptIntegration/...`, DataTables, TinyMCE, toastr) plus **11 inline script blocks** (76,386 B
total, `_rea/page-parts/inline-scripts.js`). All page logic is inline; there is no page-local `.js`. Dropzone +
jQuery-Validate-unobtrusive + the `$.infoMessageBox`/`$.warningMessageBox`/`$.errorMessageBox` helpers come from
`/bundles/plugins` — its body was cache-served and **not captured** **[OPEN, low risk: behaviour observed live]**.

---

## 5. Filter panel and embedded catalogs

### 5.1 The six selects **[OBS]**

| id / name | Options (source) | Values |
|---|---|---|
| `TypeEnseignement` | server-rendered | `1 = عام`, `5 = مهني` |
| `Cycle` | **empty in server HTML**, JS-filled from `CyclesEtab` | `2A = الثانوي الاعدادي`, `3A = الثانوي التأهيلي` |
| `Niveau` | **empty in server HTML**, JS-filled from `ListeNiveau` | `nefstat` values (e.g. `2A31101110`); on load with type=1/cycle=2A the DOM shows the 11 matching levels |
| `Classe` | **empty in server HTML**, JS-filled from `ListeClasse` | `idClasse` GUIDs; label = `LibelleClasse`; `data-val-required="المرجو ملء القسم"` |
| `Mois` | server-rendered | `9 شتنبر, 10 أكتوبر, 11 نونبر, 12 دجنبر, 1 يناير, 2 فبراير, 3 مارس, 4 أبريل, 5 ماي, 6 يونيو, 7 يوليوز` |
| `Session` | server-rendered | `1 = الدورة الأولى` (only option at this point of the year) |

### 5.2 Embedded arrays **[OBS]** (`_rea/js/data-arrays.json`)

| Array | Rows | Shape | Scope |
|---|---|---|---|
| `ListeNiveau` | **334** | `{nefstat, CD_CYCLE, id_typeEnseignement, libformat}` | entire national referential |
| `ListeClasse` | **47** | `{nefstat, idClasse(GUID), LibelleClasse}` | **this establishment only**: 1APIC-1…10, 2APIC-1…7, 3APIC-1…6, TCSF-1…5, TCLSH-1…7, 1BACSH-1…2, 2BACSH-1…4, 1BACSEF-1…3, 2BACSPF-1…3 |
| `CyclesEtab` | 2 | `{Text, Value}` | `2A`, `3A` (labels carry a leading space) |
| `CyclesPostBac` | 0 | `[]` | dead branch (`TypeEnseignement=='7'` unreachable) |
| flags | — | `ClasseIsRequired=true`, `NotDisplayClasse=false`, `NiveauIsNotRequired=false`, `CycleNotRequired=false` | generic filter-partial flags |

The full 47-row class table with GUIDs is in `_rea/findings-page-js.md` Appendix C.

### 5.3 Cascade mechanics — all client-side **[OBS]**

```
#TypeEnseignement change → empty #Cycle → append CyclesEtab → restore sessionStorage.ZoneRechercheCycle
                          → trigger #Cycle change
#Cycle change            → filtreNiveau(): grep ListeNiveau on (id_typeEnseignement, CD_CYCLE)
                          → append #Niveau → restore ZoneRechercheNiveau → trigger #Niveau change
#Niveau change           → filtreClasse(): grep ListeClasse on nefstat
                          → append #Classe → restore ZoneRechercheClasse → trigger #Classe change
#Classe change           → save sessionStorage.ZoneRechercheClasse (no network)
```

* `sessionStorage` keys: `ZoneRechercheTypeenseignement`, `ZoneRechercheCycle`, `ZoneRechercheNiveau`,
  `ZoneRechercheClasse` (string `"null"` when empty) **[OBS, captured live]**.
* **Only 9 of the 334 levels have classes at this establishment.** The default level `2A31101010`
  (`الأولى إعدادي عام`) has **none**, so `#Classe` is empty on page open and the export is blocked by validation
  until the user picks a level that has classes. This is exactly why a naive automation that tries to
  `select_option` a class hangs. **[OBS]**
* The four selects therefore have **no server-side cascade** on this page; the only server calls on the whole
  page are the three absence endpoints (§6–§8) plus the site header's `/General/UpdateHeaderFromcookie`
  (`{"CurrentEntite":"الثانوية التأهيلية تالمست","Refresh":false}`).
* Code smells **[READ]**: ~20 dead handlers/endpoints exist in the inline blocks (header académie→délégation
  cascade `/General/FiltreProvince|FiltreCommune|FiltreEtab`, profile popups only on click, `GetGestionProgRes`,
  `GetEspaceCollaboratif`, `GetSideBar`); duplicate `#Niveau` change handlers; `console.log` noise;
  `CyclesPostBac` dead; the markup lies about the import form (`method=get`, `#btnImport type=submit` outside any
  form). Unlike the NotesCC page there is **no assignment-in-condition bug** here — the `'True'` flags are
  compared with `==` but are dead anyway.

---

## 6. The Export path — every control and the logic behind it

### 6.1 Button **[OBS]**

```html
<div class="blocBtn">
  <button class="btn btn-primary"><i class="fa fa-download"></i> تصدير البيانات</button>
</div>
```

No `id`, no `name`, no `type` → it is a **submit** button of `#FormExport`.

### 6.2 Execution chain (in order) **[READ/OBS]**

1. Native submit starts.
2. `#FormExport.submit` handler (`inline-scripts.js:547–574`, bound at parse time) runs:
   * local advisory check: `if (Classe=="" || Mois=="" || Cycle=="") $.errorMessageBox(…)` — **no return**, so the
     AJAX still runs;
   * **synchronous** (`async:false`) `POST …/CheckForErrors` with `$(this).serialize()` = the six fields;
   * response `{error: bool, message: int}`: `error:true` ⇒ `canSubmit=false`, show `erros[message]` via
     `$.infoMessageBox` (or `$.warningMessageBox` when `message==4`); `error:false` ⇒ `canSubmit=true`;
   * empty `error:` callback swallows transport failures (silent block).
3. `return canSubmit` — `false` cancels the native POST.
4. jQuery-unobtrusive validation also runs on the same submit event: `#Classe` required with Arabic message
   `المرجو ملء القسم` rendered into `<span data-valmsg-for="Classe">`; `novalidate` was injected at runtime by the
   plugin. Live proof: clicking export with an empty class leaves the URL on the page, shows no download, and
   flips that span to `field-validation-error` with the Arabic text (`_rea/ui-empty-classe-trace.json`).
5. Both gates pass → native **`POST /Export`** → download; page does not navigate.

Client `erros[]` table (`inline-scripts.js:541–545`) **[OBS]**:

| index | text (verbatim) |
|---|---|
| 0 | `".لا يمكن مسك الغياب بالنسبة لهذه الأيام لأنها ليست أيام دراسية"` (leading period is in the source) |
| 1 | `"لا يمكن مسك الغياب بالنسبة للايام المقبلة"` |
| 2 | `"الرجاء اختيار معايير البحث"` |
| 3 | `"لا يمكن مسك الغياب في أيام عطلة."` |
| 4 | `"لا يمكن مسك الغياب اليومي لهذا القسم.تم مسبقا ادخال الغياب الشهري"` |

Only `4` and `-1` were ever returned by this endpoint; whether the server enum aligns with 0–3 is **[OPEN]**.

### 6.3 `POST /CheckForErrors` — contract **[OBS]** (`_rea/export-trace.json`, `check-errors-matrix.json`, `probe3.json`)

| Property | Value |
|---|---|
| URL / method | `/Evaluation/Absence/ImportExportAbsenceMensuelles/CheckForErrors`, `POST` |
| Body | `TypeEnseignement=1&Cycle=2A&Niveau=2A31101110&Classe=<GUID>&Mois=10&Session=1` (form-urlencoded, exact DOM field order) |
| Headers | `X-Requested-With: XMLHttpRequest`, `Content-Type: application/x-www-form-urlencoded; charset=UTF-8`; **no antiforgery token** |
| Response | `200 application/json` — `{"error":false,"message":-1}` (28 B) or `{"error":true,"message":4}` (26 B) |
| Trigger | only `#FormExport` submit (export button). **Not** part of import. |
| Server validation | **does not** enforce required-ness: empty `Classe`/`Mois`/`Cycle` or a bogus GUID all return `error:false` |

Observed matrix:

| Selection | Verdict |
|---|---|
| 1APIC-1 / month 10 (and 11,12,1,2,3,4,5,6,7) | `false, -1` |
| 1APIC-1, 1APIC-4, 2APIC-1 / **month 9** | `true, 4` |
| TCSF-1, TCSF-5 / month 9 | `false, -1` |
| 1APIC-1 / month 9 / Session=2 | `true, 4` |
| empty/bogus class, empty month/cycle, mismatched cycle/level, Session=2 | `false, -1` |
| rapid-fire burst | HTTP **429** `The custom error module does not recognize this error.` (server throttling) |

**Meaning [OBS+INF]:** `message 4` = *the monthly absence for this class+month is already entered*. September is
already recorded for the 2A classes but not for the 3A classes at this establishment. The gate therefore guards
"do not re-issue a template for a month that already has recorded absence" (the Arabic text is inherited from the
daily-absence screen and reads oddly here).

### 6.4 `POST /Export` — request contract **[OBS]**

Form POST, `application/x-www-form-urlencoded`, six fields. Server-side parameter behaviour (probe `probe5.json`,
`probe6.json`):

| Parameter | Required? | Effect on the workbook |
|---|---|---|
| `Classe` (GUID) | **YES** — missing/bogus → generic error page | class label `G6` + identity `E2` |
| `Niveau` (`nefstat`) | **YES** — missing/bogus → error page | level label `D6` + identity `H2` + **student roster filter** |
| `Mois` | **YES** — missing/invalid/8/0/13 → error page | month label `D7` + identity `F2` + filename |
| `Session` | **YES** — missing → error page | identity `I2`; **any integer accepted** (`1`, `2`, `3` all exported) |
| `Cycle` | **ignored** | absent or wrong ⇒ byte-identical file |
| `TypeEnseignement` | **ignored** | absent or wrong ⇒ byte-identical file |

* A mismatched `Classe` + `Niveau` pair produces a template whose class label and level label disagree and whose
  **roster is empty** (12,770 B vs 13,989 B) — the roster comes from the intersection of class and level.
* Missing/invalid selection returns **HTTP 200 `text/html`** (112,708 B, gzip), the application's generic
  `/General/error` page with `x-selected-annee: 2026/2027` — no friendly message. GET on `/ImportFile` behaves the
  same way; `/ImportFile` with no files returns `200 application/json` `[]`.
* Only months `9,10,11,12,1,2,3,4,5,6,7` are valid; `8`, `0`, `13` → error page. **[OBS]**

### 6.5 `POST /Export` — response contract **[OBS]**

| Header | Value |
|---|---|
| Status | `200` |
| `Content-Type` | **`application/vnd.ms-excel`** (note: not the OOXML MIME) |
| `Content-Disposition` | `attachment; filename=export_abs_mois_<Mois>.xlsx` |
| `Content-Length` | 13,989 (1APIC-1 Oct) / 14,137 (1APIC-1 Sep) / 14,154 (TCSF-1 Oct) / 13,988 (Session=2) |
| Body | PK zip (xlsx) |

* **Filename carries only the month** — no class, year or establishment — so exporting several classes produces
  same-named downloads. **[OBS]**
* **Determinism [OBS]**: two exports of the same context (`export_via_fetch.xlsx` vs the user's own download)
  have **all 10 OOXML parts byte-identical**; only the ZIP local-header timestamps differ.
* **Server gate gap [OBS]**: `CheckForErrors` blocked month 9, but a direct `/Export` POST for month 9 still
  returned a valid 14,137 B workbook. The business rule is enforced only in the page.
* Rate limiting: bursts of ~20 rapid POSTs trigger HTTP **429** with a plain-text IIS body. **[OBS]**

---

## 7. The Excel template contract (single visible `Data` sheet)

Source workbook: the user's `export_abs_mois_10.xlsx` (13,989 B, sha256 `7E55D797…C343B`) plus 13 freshly
exported comparison files. Full machine-readable contract: `_rea/findings-xlsx-contract.md` and
`_rea/xlsx/contract.json`.

### 7.1 Package **[OBS]**

| Fact | Value |
|---|---|
| Sheets | **one**, `Data`, visible, `A1:M110`, `rightToLeft` |
| Hidden rows | **1** and **2** only |
| Hidden columns | **A** only |
| Workbook protection | `lockStructure="1"`, SHA-512, spinCount 100000 |
| Sheet protection | present (SHA-512, spin 100000, `sheet=1 objects=1 scenarios=1`) |
| Defined names / formulas | none / **zero formulas in the whole workbook** |
| Authoring origin | `absPath = D:\Massar\MASSAR_MVC\MEN.SGS\MEN.SGS.Web\ExportTemplates\` (server-side template) |
| docProps | template constants (created 2013, modified 2017, `lastModifiedBy` fixed) |

### 7.2 Hidden identity row 2 (the "which grid" contract) **[OBS]**

| Cell | Example | Meaning | Proof |
|---|---|---|---|
| `C2` | `10401E` | establishment code | matches header `CurrentEntite`/code |
| `D2` | `"    "` (4 spaces) | spacer | — |
| `E2` | `bc7abddf-5b85-4b5d-b848-15dfab6ef794` | **`idClasse`** | equals `ListeClasse` GUID of `1APIC-1` |
| `F2` | `10` | **month number** | equals `Mois` param (`9` for September export) |
| `G2` | `19` | **`IdAnnee`** (2026/2027) | equals the header year id |
| `H2` | `2A31101110` | **`nefstat`** | equals `Niveau` param |
| `I2` | `1` | **`Session`** (1 = الدورة الأولى) | **proven by direct diff**: exporting with `Session=2` changed only `I2`→`2` (and the file size by 1 byte) |

`TypeEnseignement` and `Cycle` appear nowhere in the workbook — consistent with them being ignored by the server.

### 7.3 Visible structure **[OBS]**

* Rows 4–7 (labels): `C4 أكاديمية :`→`D4 مراكش - آسفي`; `F4 المديرية الإقليمية :`→`G4 إقليم: الصويرة`;
  `C5 مؤسسة  :`→`D5 الثانوية التأهيلية تالمست`; `F5 السنة الدراسية`→`G5 2026/2027`; `C6 المستوى :`→`D6`;
  `F6  القسم :`→`G6 1APIC-1`; `C7 الشهر:`→`D7 أكتوبر`; `F7 الدورة :`→`G7 الدورة الأولى`. Values live in merged
  `D4:E4 … G7:H7`.
* Rows 9–10 (headers): `B=ر.ت`, `C=رقم التلميذ`, `D=النسب بالعربية`, `E=الإسم بالعربية`;
  `F9:G9 = غياب مبرر` with `F10=عدد الأيام`, `G10=عدد الساعات`;
  `H9:I9 = غياب غير مبرر` with `H10=عدد الأيام`, `I10=عدد الساعات`.
* Data band rows 11–44 (34 students in 1APIC-1); conditional formatting extends to row 109 → intended capacity
  **≤ 99 students**.
* Hidden column A = internal student id (8-digit int, matches the NotesCC hidden-B ids); `C` = Massar national
  code as **text** `G#########`; `D`/`E` Arabic surname/first name; `B` (`ر.ت`) is **left empty** by the exporter
  (anomaly: only `B42:B44 = 4,5,6`, template residue).
* Value formats: everything General except `G6` text (`@`) and `F11`/`H11` `0`.
* Only unlocked cells: **`F`–`I` in the data band**; A–E, identity row, labels and headers are locked.
* Data validation: **one leftover** custom rule on `G6` (`VALUE(G6)>0`) — a template bug; **nothing** on `F–I`.
* Merges (14): `B9:B10 C9:C10 D9:D10 E9:E10 F9:G9 H9:I9 D4:E4 G4:H4 D5:E5 G5:H5 D6:E6 G6:H6 D7:E7 G7:H7`.

### 7.4 What a "month of absence" actually is **[OBS]**

Per student the template carries **four integer aggregate counters**, not days:

| Column | Header | Meaning |
|---|---|---|
| F | غياب مبرر — عدد الأيام | justified absence **days** |
| G | غياب مبرر — عدد الساعات | justified absence **hours** |
| H | غياب غير مبرر — عدد الأيام | unjustified absence **days** |
| I | غياب غير مبرر — عدد الساعات | unjustified absence **hours** |

* In a **not-yet-entered** month the counters are **blank** (October export: F–I empty for all 34 students).
* In an **already-entered** month they hold stored values — September's export has e.g. `H=0, I=6/7/9…`
  (unjustified hours only) for many students, with `F=G=0`, and `D7=شتنبر`. **[OBS]**
* Therefore: **blank ≠ zero**; blank means "no value/months not entered". A reconstruction that needs to
  express "0 absences" must decide whether to write `0` or leave blank — the safest is to leave blank for none.
* There is **no per-day encoding, no half-day flag, no justified/unjustified dropdown** — the four counters are
  the entire payload.

### 7.5 Cross-checks and corrections

* **Correction to the sibling NotesCC report** (`massar-notes-import-analysis.md` §7.4): in the NotesCC template
  the identity slot **`G5` is the session**, not `TypeEnseignement`. Evidence: across 12 historical
  `export_notesCC_*.xlsx` files, `G5=2` exactly when the visible `D11 = الدورة الثانية` (and `G5=1` for
  `الدورة الأولى`); `I5` is `0` in those files and remains unexplained. The same session slot in this absence
  template is `I2`, proven by parameter diff (§7.2). The rest of the NotesCC identity mapping (`C5` établissement,
  `E5` class GUID, `K5` subject code, `M5` year, `O5` nefstat) stands.
* The absence identity cells `C2/E2/G2/H2` are **byte-identical in value** to the NotesCC `C5/E5/M5/O5` — the same
  identity scheme is reused across Massar templates.

---

## 8. The Import path — every control and the logic behind it

### 8.1 Controls **[OBS]**

| Control | Markup | Behaviour |
|---|---|---|
| `#btnAdd` (green **إضافة**) | `<button type="button" class="btn btn-success dz-clickable" id="btnAdd">` | Dropzone `clickable: "#btnAdd"` → opens the OS file picker via a hidden `input.dz-hidden-input[accept=".xlsx"][multiple]` appended to `<body>` |
| drop zone | `<form class="dropzone" id="dropzoneJsForm" …>` | accepting `.xlsx` by **extension** (`acceptedFiles: ".xlsx"`, not the commented-out MIME) |
| `#btnImport` (blue **استراد البيانات**) | `<button type="submit" … id="btnImport">` but **outside the form** | handler `preventDefault(); stopPropagation(); myDropzone.processQueue();` |
| per-file link | Dropzone `addRemoveLinks: true`, `dictRemoveFile: "حذف"` | removes the file from the queue |

Dropzone options are **verbatim** (runtime-confirmed): `autoProcessQueue:false`, `parallelUploads:5`, `maxFiles:5`,
`uploadMultiple:true`, `addRemoveLinks:true`, `dictRemoveFile:"حذف"`,
`dictDefaultMessage:"إسقاط الملفات هنا للاستيراد"`, `dictInvalidFileType:"لا يمكنك تحميل ملفات من هذا النوع"`,
`dictCancelUpload:"الغاء"`, `dictResponseError:"لم يتم  استراد البيانات"` (double space),
`dictMaxFilesExceeded:"لا يمكنك تحميل أي ملفات أخرى"`, `clickable:"#btnAdd"`, `acceptedFiles:".xlsx"`.
An extra `"drop"` handler removes files already in status `success` while iterating `this.files` (mutating a live
array) **[READ]**.

### 8.2 Request **[OBS]** (`_rea/import-probe.json`, `_rea/probe3.json`)

| Property | Value |
|---|---|
| Method / URL | `POST /Evaluation/Absence/ImportExportAbsenceMensuelles/ImportFile` (Dropzone forces POST although the form says GET) |
| Encoding | `multipart/form-data; boundary=----WebKitFormBoundary…` |
| Parts | `file[0]`, `file[1]`, … (verified by a real 2-file UI upload); each part `Content-Type: application/vnd.openxmlformats-officedocument.spreadsheetml.sheet` and the original filename |
| Other fields | **none** — no antiforgery token, no selection params |
| Max files | 5 (`maxFiles`, `parallelUploads`), one request for the queue |

### 8.3 Response and rendering **[OBS]**

Response body is a **JSON array**, one object per uploaded file:

```json
[{"FileName":"garbage.xlsx","Message":"لم يتم  استراد البيانات","MessageType":2,"Load":false}]
```

Observed for every invalid probe (plain text, unrelated workbook, empty file): status `200 application/json`,
`MessageType: 2`, `Message` = the same generic error string used as `dictResponseError`, `Load: false`.
A fileless POST returns `[]`. GET returns the `/General/error` HTML page. There is **no antiforgery token** —
an authenticated session is the only protection on this write endpoint.

Client `success` handler **[READ]** (`inline-scripts.js:618–661`): it scans the array for
`obj.FileName ==` the preview's `.dz-filename` text, then:

| MessageType | UI behaviour |
|---|---|
| `5` | mark preview as success (`dz-success-message`), **no popup** |
| `3` | `$.infoMessageBox` + success mark |
| `4` | `$.warningMessageBox` + error styling |
| anything else (`2` observed) | strip classes, add `dz-preview dz-file-preview dz-error dz-complete`, show `Message` |

`Load` is **never read** by this page **[READ]**; if no array element matches the filename, `res` is `undefined`
and the handler throws (`Cannot read properties of undefined`) **[READ/INF]**. Verdicts are **per file**, never
per row.

### 8.4 What the importer expects from the file **[INF, grounded in §7 + rejection evidence]**

* A **server-generated template** (the export). A structurally unrelated but valid `.xlsx` is rejected with the
  generic `MessageType 2` — the importer validates structure, not just file format.
* The identity row 2 to resolve *which* class/month/year/session grid to write.
* The roster rows 11+ and the four counters F–I as the payload; the blank template therefore writes "no absence".
* Whether rows are matched to students by the **hidden column A (internal id)** or the **visible column C
  (Massar national code)** is **[OPEN]** — NotesCC precedent and stability argue for column C, with A preserved
  for traceability, but this was not tested because a valid import would write real absence data.

---

## 9. State model and the business logic behind the page

```
school year (server session state; IdAnnee=19 ↔ 2026/2027; header /General/SetAnnee)
   └─ establishment (server session state; 10401E)
        └─ class (idClasse GUID; from ListeClasse; chosen in the filter panel)
             └─ month (9..7) × session (1..2+)
                  └─ monthly-absence record: NOT ENTERED (F–I blank) | ENTERED (F–I values)
```

* **Export** produces the template for the selected class × month × session. It is deterministic, includes the
  current stored values, and creates nothing.
* **The gate** (`CheckForErrors`) blocks export when the record is **already entered** (`message 4`). The
  intended teacher workflow is therefore *one template per class-month, issued before entry, edited, imported*.
* **Import** is the only write in the flow: it uploads template(s), which the server maps back onto the grid
  resolved from the hidden identity row.
* **Month semantics**: past month already entered (September, for 2A classes) → blocked; the current month
  (October) open; future months currently exportable (they are not yet entered). August is not offered at all.
* **Session semantics**: only `الدورة الأولى` is offered now; the server accepts `Session=2` (and even `3`),
  writing `I2` accordingly — weak validation that a reconstruction should not copy.
* **Daily vs monthly**: the warning texts (`messages 0/1/3/4`) belong to the **daily** absence feature (the header
  notifications link `/Tayssir/Absence/SuiviAbsenceEtablissement`); the two mechanisms are mutually exclusive per
  class+month in principle — message 4's text is the daily page's explanation that the monthly entry already
  exists.
* **Client/server split**: required-ness and the business gate exist **only in the page**; the server enforces only
  that the four key values are present/valid for `/Export` and (presumably) resolves them on import.

---

## 10. End-to-end journeys

**Export (user clicks تصدير البيانات)**

```
select type (عام) → cycle (2A) → level (has classes) → class (1APIC-1) → month (أكتوبر) → session (الدورة الأولى)
click → [client] local advisory check → [server] POST CheckForErrors → {error:false,-1}
     → [client] unobtrusive validation (#Classe present, novalidate) → [server] POST /Export
     → 200, application/vnd.ms-excel, attachment; filename=export_abs_mois_10.xlsx
     → teacher edits ONLY F–I in Excel (sheet/workbook protected: A–E and identity locked)
```

**Import (user drops edited files and clicks استراد البيانات)**

```
إضافة (or drag&drop) → hidden input accept .xlsx, multi → queue (≤5)
استراد البيانات → preventDefault + processQueue()
  POST /ImportFile multipart file[0]..file[4]  (no token)
  → 200 JSON array [{FileName, Message, MessageType, Load}] → per-file rendering
  MessageType 5/3 = success styling, 4 = warning, 2/other = error + Message text
```

**Blocked export**: month for a class already entered → sync `CheckForErrors` returns `{error:true,message:4}` →
warning modal with `erros[4]` text (`لا يمكن مسك الغياب اليومي لهذا القسم.تم مسبقا ادخال الغياب الشهري`) and **no
download** (verified live: `_rea/ui-click-trace.json`).

**Empty class**: export click → span `المرجو ملء القسم` + local advisory box; no navigation/download.

**Bad selection reaching the server** (e.g. scripted): 200 `text/html` `/General/error` page replaces the screen.

---

## 11. Practical rules for a .NET reimplementation

**Generate the export**
1. **Patch a genuine export; do not build the workbook from scratch.** Keep the package parts, single sheet
   `Data`, hidden rows 1–2, hidden column A, RTL view, merges, styles/protection, conditional formatting.
2. Write identity row 2 exactly: `C2` establishment code, `E2` class GUID, `F2` month, `G2` year id, `H2` nefstat,
   `I2` session.
3. Keep labels rows 4–7 and headers 9–10; fill only the four counters `F`–`I` (integers; blank for none).
4. Match students by **column C (Massar national code)** if you must re-key, but preserve `A` (internal id) and
   the original row order; keep the roster identical to what the server would emit (class ∩ level).
5. A filename `export_abs_mois_<Mois>.xlsx` matches the server's `Content-Disposition`; the server tolerates any
   filename on import (matches by `FileName` echo only) **[OPEN on server side]**.

**Call the endpoints**
6. `POST /Export` with exactly `TypeEnseignement, Cycle, Niveau, Classe, Mois, Session` (form-urlencoded);
   `Niveau` must be the class's real `nefstat` and `Classe` its GUID, otherwise the roster is empty or an error
   page comes back.
7. `POST /ImportFile` as `multipart/form-data` with parts **`file[0]…file[4]`**, file part content type
   `application/vnd.openxmlformats-officedocument.spreadsheetml.sheet`, and the session cookie. Parse the JSON
   array and map **per file** by `FileName`; treat `MessageType != 3/4/5` as failure. Do not rely on `Load`.
8. Do not reproduce the app's weak checks: validate `Classe/Niveau/Mois/Session` locally, validate
   the month set (9–7), and treat `CheckForErrors` as authoritative for the "already entered" business rule.
9. Do **not** rely on server enforcement of the gate — it does not exist; if your tool exports, it must gate
   itself or it will regenerate templates for recorded months.

**Do not**
10. Do not use `Cycle`/`TypeEnseignement` as authoritative for the server export.
11. Do not allow arbitrary `Session` values, and do not assume the UI's month/session lists are complete rules.
12. Do not import a fabricated workbook: the importer validates structure; and
13. **Do not import a valid workbook into a real class/month until the match key and the "already entered"
    behaviour are confirmed on a scratch class** — this is the one action the investigation deliberately did not
    perform.

---

## 12. Open questions

| # | Question | How to settle |
|---|---|---|
| 1 | Import match key: hidden `A` (internal id) or visible `C` (national code)? | one import on a scratch class with one row's A vs C altered (write-capable test) |
| 2 | What are `MessageType` 3 / 4 / 5, and what do row-level errors look like? | a valid import of an edited template (scratch class) |
| 3 | Does the importer reject a workbook for a month already entered, overwrite it, or merge? | same write-capable test |
| 4 | Is `Load` meaningful (e.g. daily-absence import variant)? | server code / another page's response |
| 5 | Does the server enum behind `CheckForErrors.message` align with the client `erros[]` indices 0–3? | trigger codes 0–3 (daily page?) or server source |
| 6 | Does the importer verify protection hashes / `t=` encodings / sharedStrings at all? | import a rebuilt package (scratch) |
| 7 | Why is `Session=2` not offered although accepted? When does the UI switch session? | observe later in the year / server logic |
| 8 | Exact rate-limit policy (429) | timing probes |
| 9 | Is the `G6` data-validation rule (`VALUE(G6)>0`) a bug or intentional? | server template source |
| 10 | Do multi-session exports (`Session=2`) import into the right session? | write-capable test |
| 11 | Are `B42:B44 = 4,5,6` residues read by the importer? | import test |

---

## 13. Reproduction appendix

### 13.1 Artifacts on disk (all under `_rea/`, git-ignored)

| Path | Contents |
|---|---|
| `evidence/capture-page.json` | full REA browser capture (DOM, 217 events, response bodies; Evidence `ev_d469…b1c9`) |
| `page.html`, `page-parts/` | captured DOM + forms/buttons/selects/inline-scripts split |
| `captures/`, `network-manifest.json`, `storage.json` | captured response bodies (JS bundles, CSS, images) and the network ledger |
| `js/` | full arrays, snippets, server-vs-DOM diff, endpoint TSV (page-js-analyst) |
| `xlsx/`, `findings-xlsx-contract.md` | OOXML contract + decoded grid/styles/validations (xlsx-analyst) |
| `findings-page-js.md` | front-end map, control inventory, 47-class appendix, code smells |
| `downloads/` | 13 exported workbooks (contain real roster PII — do not share/commit) |
| `*probe*.json`, `export-trace.json`, `ui-*.json` | live HTTP/CDP probe results used above |
| `page-full.png`, `page-import-section.png` | screenshots of the page |

### 13.2 Browser capture shape that works

```json
{
  "browser": { "mode": "connect", "cdp_endpoint": "http://127.0.0.1:9222", "target_id": "<page target>" },
  "start_url": { "url": "https://massar.men.gov.ma/Evaluation/Absence/ImportExportAbsenceMensuelles" },
  "actions": [ { "step_id": "load", "action": "wait_for_timeout", "duration_ms": 7000 } ],
  "capture": {
    "after_each_step": ["dom","url"], "at_end": ["dom","url","storage"],
    "events": ["console","network","page-errors"],
    "network": { "request_body": true, "response_body": true, "header_values": true }
  }
}
```

Costly lessons: the session cookie must come from a live browser; the first deep link in a cold session lands on
`/General/Modules`; the default level has no classes so `select_option` on `#Classe` hangs until the level is set;
REA's default 64 KiB body cap drops the page HTML unless raised.

### 13.3 Tooling used

| Step | Tool |
|---|---|
| Live page, DOM, storage, screenshot | REA `capture_browser_scenario` / `capture_web_screenshot` over CDP |
| Live HTTP contracts, validation matrix, button behaviours | CDP `Network`/`Runtime`/`DOM` probes (`_rea/cdp-*.mjs`) |
| Workbook internals | Python `zipfile` + raw OOXML + `openpyxl` 3.1.5 |
| JS/HTML analysis | offline parsing of the captured bytes (page-js-analyst) |

---

*Report generated from REA-tooled observation plus offline OOXML/JS analysis. No student absence record was
created, modified or deleted; only invalid import payloads were submitted and were rejected by the server.*
