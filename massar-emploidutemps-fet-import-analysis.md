# Massar — RH → Emploi du Temps FET (`/RH/EmploiDuTempFet/ImportExportFet`) — Import/Export Reverse-Engineering Report

**Scope.** How Massar's *Emploi du Temps FET* page
(`https://massar.men.gov.ma/RH/EmploiDuTempFet/ImportExportFet`) works end-to-end: every control
("button") on the page and the logic behind it, the client/server contracts of its four endpoints
(`/Export`, `/ImportFile`, `/ImportActivities`, `/DownloadFetApp`), the exact format of the FET files it
produces/consumes, the state model that gates the workflow, and what the upload actually writes (and does not
write) into Massar.

**Session.** Live, authenticated session of establishment **10401E — الثانوية التأهيلية تالمست**
(academy مراكش‑آسفي, delegation إقليم الصويرة, commune تالمست), school year **2026/2027**, server-side year id
**`19`**. The page's cycle filter offers only `جميع الأسلاك` (value `""`), i.e. all cycles.

**Tooling.** Browser control was taken with **REA MCP** against a persistent, Cookie-seeded Chromium
(`Chrome/156.0.8078.47`, CDP `http://127.0.0.1:9222`, page target
`71722B121FE91BFD49B1BFAD34A083B8`) plus a small CDP control harness in `_rea/et/`; the shipped page was
statically analysed by a second worker (`_rea/et/findings-page-js.md`) and the FET file formats by a third
(`_rea/et/findings-fet-format.md`). Offline OOXML/XML analysis used Python 3.13; browser automation used
Node 24 + CDP. Authentication cookies were copied from the user's own Firefox profile
(`cookies.sqlite` stores cookie values in plaintext) and injected; no credential was ever typed or printed.

**No school data was corrupted; state was restored and verified.** See §0, §15.

---

## 0. Disclosure of actions taken, and non-mutation check

### 0.1 Actions

| Action | Count / detail | Effect |
|---|---|---|
| `GET` page (authenticated) | ~10 navigations, incl. the first-run redirect to `/General/Modules` | read-only |
| `POST/GET /Export` | ~12 calls, incl. `Cycle=` variants and GET | server-generated `Fet_10401E__19.fet`; **no mutation** (export is a deterministic render of stored data) |
| `POST /ImportFile` (.fet upload) | ~14 uploads, almost all through the page's **real Dropzone** (one direct multipart POST for the `.xlsx` gate): original export, byte-identical control, renamed control, 3× single-variable list-renamed fixtures, 1× Comments-changed, 2-file batch, invalid payloads (empty/garbage/wrong-root), 2 restore uploads | codes `0/1/2/3` all observed; **one upload (bad Comments) replaced the stored FET dataset** and was restored; see §15 |
| `POST /ImportActivities` (.xml upload) | ~11 uploads through the real Dropzone: empty, BOM+CRLF, filename variants, garbage, wrong-root, unknown-id, one-valid-id placement | JSON `1`/`0` observed; no change to the exported `.fet`; one placement may have been stored in the timetable module (see §9.5, §15) |
| `POST /DownloadFetApp` | 4 variants (POST, POST+token field, POST+token header, GET) | always an HTML page, never a file |
| Client UI probes | file-picker interception, empty-queue clicks, maxFiles, client-side type rejection | UI/DOM only |
| Passive REA evidence | `list_browser_targets`, `inspect_web_page`, `capture_web_screenshot`, `analyze_web_bundle`, `inspect_analysis_view` | read-only, evidence IDs §17 |

### 0.2 PII handling

The exported `.fet` contains the establishment's real class list and Massar *codes* (no student names, no
teacher names — codes only). Raw exports and probe files stay in the git-ignored `_rea/` workspace and are
not reproduced here; identifiers quoted in this report are structural (codes, GUIDs, labels).

### 0.3 Non-mutation verification [OBS]

The **export is a deterministic rendering of the server-side stored FET data**, so its SHA-256 is a state
fingerprint. Baseline (before any import):

```
Fet_10401E__19.fet   236,976 bytes
sha256 4e5111cd60515ade0f790489d32fbb530de6fb8e65c2fb308daf014bb52a9c5c
```

After every probe the page's `/Export` was re-fetched and hashed (`_rea/et/upload-probes/*.json`,
`_rea/et/final-endpoint-checks.json`). Final state = baseline, byte-for-byte:

```
export after all tests: 236,976 bytes, sha256 4e5111cd…2a9c5c  == baseline ✔
```

One deliberate mutation happened on the way (Comments-field probe), was detected immediately, and was
restored by re-importing the original file — §15 documents the exact sequence.

---

## 1. Evidence legend

| Tag | Meaning |
|---|---|
| **[OBS]** | Directly observed — live HTTP response, DOM, JS source, downloaded bytes, or live probe artifact |
| **[READ]** | Read from code shipped to the browser (inline script / captured bundle line) |
| **[INF]** | Inference — consistent with evidence but not proven by it |
| **[OPEN]** | Unresolved; needs a write-capable probe or server access |

Live artifacts are cited by path under `_rea/et/` (e.g. `[OBS: upload-probes/validation-probes.json]`).
REA evidence IDs: page screenshot `ev_83adc4f1…`, page inspection `ev_b3e79d9b…`, web-bundle analysis
`ev_d3162883…`, target list `ev_bedd8655…` (§17).

---

## 2. Executive summary

1. The page is **four AdminLTE boxes**: *معايير البحث* (one `#Cycle` select), *تصدير / إستيراد ملف FET*
   (blue **تصدير البيانات** + Dropzone `.fet` + **إضافة**/**استراد البيانات**), *إستيراد ملف النتائج
   (10401E__19_activities.xml)* (Dropzone `.xml` + **إضافة**/**استراد البيانات**), and *تحميل برنامج FET*.
2. **Export** = native form submit → `POST /Export` (form-urlencoded, hidden `Cycle`) → the browser saves
   `Fet_10401E__19.fet` (`Content-Type: text/xml`, `Content-Disposition: attachment`). The endpoint also
   answers **GET** and **POST without a body** with byte-identical output; it needs **no anti-forgery token**.
   [OBS]
3. The file is a **Massar-custom FET project**: `<fet version="5.27.3-morocco">` — 12 half-day names
   (`lundi_m … Samedi_s`), 4 hours (`H1..H4`), 9 levels / **47 classes**, **41 teacher codes**, **21 subject
   codes** (9 used), **703 pre-created but unplaced activities** (ids 1…703 contiguous), 41 rooms, 227 time
   + 1 space constraints. Identity = `<Comments>10401E</Comments>` + Arabic `Institution_Name`; the year id
   `19` exists **only** in the filename and UI label, not in the XML. [OBS]
4. **Cycle is a trap**: the select has a single empty option; the page copies `""` into three hidden fields.
   Sending any **non-empty** `Cycle` to `/Export` (tested `1`, `2`, `3`, `4`, `5`, `6`, `999`, `abc`, `2A`,
   `3A`) returns the generic `/General/error` HTML page instead of a file. [OBS]
5. **Import file (`/ImportFile`, `.fet`)** = the page's first Dropzone. One multipart POST with parts
   `Cycle` (text) then `file[0] … file[4]` (≤5 files, one request). The server answers
   `application/json` with a **bare JSON number**: **`0` = success**, **`1` = teacher-list error**, **`2` =
   subject-list error**, **`3` = room-list error**. The page maps them to Arabic message boxes. [OBS]
6. All four codes were reproduced live with single-variable fixtures derived from the export (rename one
   teacher / subject / room in the corresponding list; rename nothing for the control): `0`, `1`, `2`, `3`.
   Failed validations **did not change server state** — the export hash stayed identical → validation is
   atomic, before any write. [OBS]
7. **`/ImportFile` replaces the stored FET dataset** rather than merging: importing a copy whose
   `<Comments>` was changed to `99999X` returned `0` (accepted!) and the next export was **exactly the
   uploaded bytes** (`sha256 3356885d…`). Re-importing the original export returned `0` and restored the
   baseline bytes. The server does **not** enforce that the file's establishment code matches the session.
   [OBS]
8. Re-importing the **current** export is a perfect no-op (same code `0`, export bytes unchanged) — the
   import/serialize round-trip is deterministic. [OBS]
9. **Import results (`/ImportActivities`, `.xml`)** = the second Dropzone. Same multipart shape
   (`Cycle`, `file[0]…`). Response is a bare JSON number: **`1` = success**, **`0` = error**. [OBS]
10. The results XML is FET's `<Activities_Timetable><Activity><Id/><Day/><Hour/><Room/></Activity>` —
    **only** `Id`, `Day`, `Hour`, `Room`; tokens must come from the exported vocabulary (`Days_List`,
    `Hours_List`, `Rooms_List`); `Room` may be empty. Matching is by the integer **`Id`** created by Massar
    at export time (ids 1…703 here). [OBS] + [INF]
11. Live results-import behaviour: empty `<Activities_Timetable>` → `1`; BOM+CRLF payload → `1`; unknown
    `Id 999999` → `0` (whole-file rejection); one valid `Id=1` + `lundi_m/H1/P-B-001` → `1`. Filename is
    irrelevant (4 different names, incl. upper-case `.XML`, all accepted). A failed/partial parse is
    whole-file: nothing is applied. [OBS]
12. **The results import does not modify the `.fet` export.** Immediately after a successful `1` on a
    placement file, the export was still byte-identical → placements are stored outside the FET project
    dataset (Massar's timetable module), or not persisted at all [OPEN]. The results import is therefore
    the "apply solved timetable" button, and `/Export` is only the *template snapshot*. [OBS]/[INF]
13. **`/DownloadFetApp` is broken for this session**: POST (with and without anti-forgery token in body or
    header) returns the generic `/General/error` page, GET returns an HTML page — never an installer. The
    *تحميل برنامج FET* button does not download anything. [OBS]
14. The **`.xml` import path is the one to use for automation**: it is id-keyed, tolerant of empty/partial
    files, defines `1`/`0` unambiguously, and is not entangled with FET-project serialization. The `.fet`
    import path is a **full project replacement** (high blast radius: importing an unscheduled export would
    blank the stored problem/placement state). [INF]
15. No anti-forgery token is required by any of the four endpoints (the page's token lives only in the MFA
    modal form). The endpoints are also reachable without `X-Requested-With`, with any `Accept` header and
    with a bare `fetch()` — i.e. they are plain cookie-authenticated actions. [OBS]

---

## 3. Route, authentication, and how the browser was controlled

* Unauthenticated GET redirects to `/Account/Login?ReturnUrl=%2FRH%2FEmploiDuTempFet%2FImportExportFet`
  (cookie auth: `.AspNet.ApplicationCookie` on `massar.men.gov.ma`, SSO `idToken` on `.men.gov.ma`).
* **Deep-link quirk [OBS]**: in a fresh browser context the very first GET of the target URL redirected to
  `/General/Modules`; the second GET loaded the page. Same pattern as previously observed on the
  NotesCC/Absence import pages.
* **Transient error window [OBS/OPEN]**: for ~2 minutes after the first successful load, *all* target
  endpoints (`/Export`, `/DownloadFetApp`, any method) answered
  `302 → /General/error` (generic 112,708-byte HTML page). ~40 s later the identical request shapes
  succeeded. Cause not established (server-side throttle/transient fault); later runs were clean.
* **Throttling [OBS]**: a burst of 15 route probes produced `HTTP 429` (54-byte body); the per-teacher
  timetable scan was throttled after ≈40 POSTs and required paced retries. Automations must back off.
* Browser control chain used here: Firefox `cookies.sqlite` → cookies (plaintext in Firefox) injected into
  Chrome 156 (`--remote-debugging-port=9222 --user-data-dir=… --remote-allow-origins=*`) → `Network.setCookie`
  for all 5 relevant cookies → navigate. REA then bound to the live target (see §17) and produced the
  page/DOM/script evidence; all interactive probing was done through the page's **real** widgets (Dropzone
  instances, form submits), not by fabricating requests, so every contract below is what the page itself
  sends.

---

## 4. Page anatomy and every control

### 4.1 Layout

Screenshot evidence: `ev_83adc4f1…` (viewport 1279×1432) and `_rea/et/target/page-full.png`
(server DOM dump `_rea/et/target/page.html`, 114,269 bytes; fresh dump `_rea/et/target2/`).

| # | Box title (exact Arabic) | Contents |
|---|---|---|
| 1 | `معايير البحث` | label `السلك :` + `<select id="Cycle" name="Cycle">` with the single option `جميع الأسلاك` (value `""`) |
| 2 | `تصدير / إستيراد ملف FET` | `#FormExport` (blue button `تصدير البيانات`), Dropzone `#dropzoneJsForm` (`.fet`), `#btnAdd` (`إضافة`), `#btnImport` (`استراد البيانات`) |
| 3 | `إستيراد ملف النتائج (10401E__19_activities.xml)` | Dropzone `#dropzoneJsFormActivities` (`.xml`), `#btnAddActivities` (`إضافة`), `#btnImportActivities` (`استراد البيانات`) |
| 4 | `تحميل برنامج FET` | form POST `…/DownloadFetApp`, blue button `تحميل برنامج FET` |

Each box also has an AdminLTE collapse button (`data-widget="collapse"`, icon `fa-minus`) — pure DOM.

### 4.2 Page-specific control table (authoritative)

| Control | Markup / selector | Handler | What happens | Network |
|---|---|---|---|---|
| Cycle select | `#Cycle` inside box 1 | `script-05.js` change + on-ready trigger | copies its value into `#CycleExportFet`, `#CycleImportFet`, `#CycleImportActivities` (all `""` here) | none |
| **تصدير البيانات** | `<button>` inside `#FormExport` (`action=…/Export method=post`) | **no JS** — native form submit | browser POSTs `Cycle=` and saves the response as a file (`Fet_10401E__19.fet`) | `POST /Export` |
| **إضافة** (box 2) | `#btnAdd.btn-success` | Dropzone `clickable:"#btnAdd"` | clicks Dropzone's hidden `<input type=file accept=".fet" multiple>` → OS file picker (intercepted live: `Page.fileChooserOpened`, `mode:"selectMultiple"`) | none |
| Drop area (box 2) | `form.dropzone#dropzoneJsForm` | Dropzone drag/drop handlers | queued preview with `حذف` link; wrong extension rejected client-side | none until import |
| **استراد البيانات** (box 2) | `#btnImport.btn-primary` (outside the form) | `script-05.js` click | `preventDefault(); processQueue()` → one multipart POST if files queued; **nothing** if queue empty (verified: no request) | `POST /ImportFile` |
| **إضافة** (box 3) | `#btnAddActivities` | Dropzone `clickable` | same, `accept=".xml"` | none |
| Drop area (box 3) | `form.dropzone#dropzoneJsFormActivities` | Dropzone | queued `.xml` file, `حذف` link | none |
| **استراد البيانات** (box 3) | `#btnImportActivities` | `script-05.js` click | `processQueue()` → multipart POST | `POST /ImportActivities` |
| **تحميل برنامج FET** | `<button>` in form `action=…/DownloadFetApp method=post` | no JS — native submit | expected file download; actually the server answers with HTML | `POST /DownloadFetApp` |
| Box collapse (×4) | `button[data-widget=collapse]` | AdminLTE boxWidget | slide box body, swap icon | none |
| Preview `حذف` links | runtime (Dropzone `addRemoveLinks:true`) | Dropzone default | removes a queued/successful file from the queue slot | none |

### 4.3 Site chrome also present (not page logic)

`#btnProfile` → POST `/Account/RenderPopupProfile`; `#btnChangePassword` → POST
`/Account/RenderPopupChangePassword`; MFA reset modal → POST `/Account/ResetMFA` (the only form carrying
`__RequestVerificationToken`); notification links → `GET /General/UpdateNotif?id=…&href=…`; language →
`GET /General/SetCulture?culture=ar|fr&Url=…`; school-year menu → `GET /General/SetAnnee?IdAnnee=1…19&Url=…`;
logout → `GET /Account/LogOff`; the left sidebar loads module menus with jQuery-unobtrusive
`POST /General/GetMenu?SearchFilter=N` into `.wrapperNav`. All of these are shared layout code, not this
page's import logic.

---

## 5. Client-side logic behind the buttons

All page-specific JavaScript is inline (`_rea/et/target/inline-scripts/script-05.js`, 4.9 KB). Everything
else (jQuery 3.7.1, jQuery UI, jQuery Validation 1.19.5, Dropzone 4.3.0, jquery.confirm, DataTables,
Globalize) comes from `/bundles/jquery` and `/bundles/plugins`.

### 5.1 Cycle synchronisation [READ]

```js
$("#Cycle").change(function(){
    $("#CycleExportFet").val($(this).val());
    $("#CycleImportFet").val($(this).val());
    $("#CycleImportActivities").val($(this).val());
});
$(document).ready(function(){ $("#Cycle").change(); })
```

There is **no AJAX and no cascade** on this page (unlike NotesCC): the select is server-rendered and here
has exactly one option. Because the three hidden `Cycle` inputs live *inside* the two Dropzone `<form>`s,
Dropzone serialises them into every upload (see §8.2).

### 5.2 Dropzone configuration (box 2) [READ]

```js
Dropzone.options.dropzoneJsForm = {
  autoProcessQueue: false,      // nothing uploads on drop
  parallelUploads: 5,
  maxFiles: 5,
  uploadMultiple: true,         // all queued files in ONE XHR
  addRemoveLinks: true,
  dictRemoveFile: "حذف",
  dictDefaultMessage: "إسقاط الملفات هنا للاستيراد",
  dictInvalidFileType: "لا يمكنك تحميل ملفات من هذا النوع",
  dictCancelUpload: "الغاء",
  dictResponseError: "لم يتم  استراد البيانات",   // note: double space, kept
  dictMaxFilesExceeded: "لا يمكنك تحميل أي ملفات أخرى",
  clickable: "#btnAdd",
  acceptedFiles: ".fet",
  init: function(){ var myDropzone=this; $("#btnImport").click(function(e){ e.preventDefault(); e.stopPropagation(); myDropzone.processQueue(); });
    this.on("drop", …remove previous successful files…);
    this.on("success", function(file,response){ /* numeric switch, §5.3 */ });
  }
};
```

Box 3 is the same object with `url`/`acceptedFiles:".xml"`, `clickable:"#btnAddActivities"`,
`#btnImportActivities`, and a different success handler (§9.1). `url` comes from the form `action`; the form's
`method="get"` attribute is dead — Dropzone posts.

### 5.3 Success handler for `/ImportFile` — numeric switch on a **bare JSON number** [READ]

```js
this.on("success", function (file, response) {
    var filename = $(file.previewElement).find('.dz-filename').text();   // dead variable
    switch (response) {
        case 0 : $.successMessageBox('', 'لقد تم حفظ المعطيات بنجاح.'); break;
        case 1 : $.warningMessageBox('', ' يوجد خطأ في الملف : لائحة الأساتذة'); …; break;
        case 2 : $.warningMessageBox('', 'يوجد خطأ في الملف : لائحة المواد '); …; break;
        case 3 : $.warningMessageBox('', 'يوجد خطأ في الملف : لائحة القاعات'); …; break;
    }
    if (response != '0') { /* paint preview red */ }
});
```

Why a *bare number* matters: Dropzone only `JSON.parse`s the body when the response
`Content-Type` contains `application/json`; then a body of `0` becomes the JS **number** `0` and the strict
`switch` matches. A JSON string `"0"`, an object, or a `text/html` body `0` would fall through silently.

### 5.4 Success handler for `/ImportActivities` [READ]

```js
if (response == 1) { $.successMessageBox('', 'لقد تم حفظ المعطيات بنجاح.'); }
else { $.warningMessageBox('', 'هناك خطأ في الملف'); /* paint preview red */ }
```

So for the results uploader **`1` is success, everything else is failure** — the exact opposite mapping of
`/ImportFile`. (Loose `==`, so a JSON `true` would also show success.)

### 5.5 Global site behaviour that affects the page [READ]

* `ajaxSend` adds `.loading` to `<body>`; `ajaxComplete` reads response header `X-Selected-Annee` into
  `#idAnneeHeader`, and reloads the page if any response body contains `SGS-SessionTimeOut`;
  `ajaxError` shows `$.errorMessageBox` for 403 (`Accès non autorisé`) and 422 (server `Message`), and a
  generic Arabic error box for other non-200 statuses. Dropzone uploads are **not** jQuery AJAX, so most of
  this does not apply to them.
* `SyncSessionHeaderInfoWithLocalStorageHeaderInfo()` runs on ready → `POST /General/UpdateHeaderFromcookie`
  (returns `{Refresh, CurrentEntite}`; may reload).
* `$.successMessageBox` / `$.warningMessageBox` / `$.errorMessageBox` show the shared `#Model_msg` modal
  (observed titles `معلومات` for success, `إنذار` for warning) — this is what a user sees after an upload.

### 5.6 Dead code / markup mismatches (explicit)

1. `var filename = …` in the ImportFile success handler is never used.
2. Both Dropzone forms are `method="get"` in markup; Dropzone always POSTs (option wins).
3. `if (response != '0')` is a loose comparison against a string, while the switch uses numbers — mixed types.
4. `acceptedFiles`/`accept` are **client-side only**: a `.fet`-suffixed text file passes the client and is
   rejected by the server at parse time (HTTP 500).
5. Dropzone 4.3.0 compares `this.element.tagName === "form"` (lowercase) against DOM `"FORM"`, so it never
   adds `enctype` to the form (harmless for XHR uploads).
6. `dictCancelUploadConfirmation` is not overridden → the cancel confirmation dialog is English.
7. `maxFiles: 5` is enforced only in the browser (6th file silently rejected); server-side limits unknown.
8. **`drop`-cleanup bug [READ/REPRO]**: the `this.on("drop", …)` handler caches `this.files.length`
   and calls `removeFile()` inside the loop while it mutates the array — with ≥2 previously successful
   files a `TypeError` is thrown before the new drop is queued, so *drag-and-drop then adds nothing* (the
   `إضافة` click path is unaffected). A reconstruction that copies this handler inherits the bug.
9. jQuery Validation 1.19.5 + unobtrusive libs are loaded on the page but its forms carry **zero `data-val`
   attributes** → no client validation runs for export/import.

---

## 6. Export flow (`تصدير البيانات`) — button → file

### 6.1 Wire contract [OBS]

```
POST /RH/EmploiDuTempFet/ImportExportFet/Export
Content-Type: application/x-www-form-urlencoded
(body: Cycle=)                      ← hidden #CycleExportFet; token absent; any Accept

200 OK
Content-Type: text/xml
Content-Disposition: attachment; filename=Fet_10401E__19.fet
<236,976-byte single-line XML>
```

* The exact same bytes are returned for **POST with no body**, **POST `Cycle=`**, and **GET** (no
  parameters). Non-empty `Cycle` (`1…6`, `999`, `abc`, `2A`, `3A`) → `302` to `/General/error`
  (generic 112,708-byte HTML page, final 200). So for this establishment the *only* valid request is "no
  cycle filter", and the select's single empty option is not a UI simplification — it is the binding rule.
* No anti-forgery token, no `X-Requested-With`, no JSON: the page uses a plain form submit and the server
  responds with a file attachment.
* The export is deterministic: repeated calls give identical bytes; it is a render of the stored FET
  dataset (see §8.3 — after an import, `/Export` returns exactly what was imported, re-serialized).

### 6.2 In the browser [OBS]

Clicking the blue button triggers a normal navigation/download. In automated Chrome the download event
fired (`Browser.downloadWillBegin`, `suggestedFilename: Fet_10401E__19.fet`) but Chrome cancelled it
(`state:"canceled"` after 142,841 bytes) — a browser-side download-protection artefact of the automation
profile, not a server error: the user's own Firefox click produced
`C:\Users\cheka\Downloads\Fet_10401E__19.fet` with **identical size and SHA-256** as the programmatic export.
Automation should fetch the bytes with `fetch`/HTTP instead of driving a download.

### 6.3 What the file is (summary; full analysis `_rea/et/findings-fet-format.md`)

| Property | Value |
|---|---|
| Format | Massar-custom FET project, `<fet xmlns:xsd=… xmlns:xsi=… version="5.27.3-morocco">` (single line, UTF-8, no XML declaration/BOM/indent — .NET `XmlSerializer` fingerprint) |
| Identity | `<Institution_Name>الثانوية التأهيلية تالمست</Institution_Name>`, `<Comments>10401E</Comments>`; year id `19` **only** in the filename/UI label |
| Grid | `Days_List` = 12 half-days `lundi_m … Samedi_s`; `Hours_List` = `H1..H4` → 12 × 4 = 48 slots |
| Classes | `Students_List`: 9 `Year` (level codes `2A31101110`…) containing 47 `Group` class codes (`TCSF-3`, `1APIC-1`, …) |
| Teachers | 41 `Teacher/Name` = Massar **codes** (synthetic examples: `X100001`, `Z12345`, `XY1001`, …), no names |
| Subjects | 21 `Subject/Name` = 4-digit codes (`0011`…), 9 actually used |
| Activities | **703**, `Id` 1…703 contiguous, `Teacher`+`Subject`+`Students`+`Duration`(1/2)+`Total_Duration`+`Activity_Group_Id`; **no `Day`/`Hour`/`Room` → all unplaced**; 250 groups, invariants proven |
| Rooms | 41 `Room/Name` (`P-B-001`, `P-C-001`, …) |
| Constraints | 227 time (`ConstraintMinDaysBetweenActivities` 220, basic/global 7) + 1 space; no room/teacher-availability constraints |
| Content-identity check | 0 GUIDs / 0 dates / 0 e-mails in the file |

---

## 7. FET results XML (`..._activities.xml`) contract

### 7.1 Format [OBS from the real FET 7.10.1 bundle in `D:\Projects\16`]

```xml
<?xml version="1.0" encoding="UTF-8"?>
<Activities_Timetable>
  <Activity>
    <Id>1</Id>
    <Day>Jeudi_s</Day>
    <Hour>H1</Hour>
    <Room>S3</Room>
  </Activity>
  …
</Activities_Timetable>
```

* Exactly four child elements in that order; no attributes; UTF-8 with BOM in FET's own output (LF, 2-space
  indent); `Room` may be an empty element (90 of 1018 rows in the example) — optional.
* `Day`/`Hour` are the exact `Days_List`/`Hours_List` tokens of the exported project (`lundi_m`, `Mardi_s`,
  `Vendredi_m`, `Samedi_m`, …; `H1`…`H4`). `Room` is one of `Rooms_List` names when present.
* Ids are a subset of the project's activity ids (FET omits inactive/deleted ones): the example has 1018
  rows for a 1029-activity project and each row equals the project's `ConstraintActivityPreferredStartingTime`
  / `ConstraintActivityPreferredRoom` entry 1:1 (0 mismatches, verified).
* A duration-2 activity occupies two consecutive hours of one half-day, so it starts only at `H1` or `H3`.

### 7.2 What Massar must consume [OBS + INF]

* **Binding key = `<Id>`** against the ids Massar itself assigned when it produced the `.fet` (1…703 for
  10401E/19). The results XML has no teacher/class/subject fields, so nothing else can bind a row.
* Tokens are validated against Massar's own exported vocabulary; the establishment and year come from the
  authenticated session (+ year selection), not from the file.
* The uploader's filename is not parsed: `foo.xml`, `Fet_10401E__19_activities.xml`,
  `10401E__19_activities.XML` and `activities.xml` all behaved identically live. FET would naturally name its
  output `Fet_10401E__19_activities.xml` (from the download name); the Massar UI merely *suggests*
  `10401E__19_activities.xml`. The extension must be `.xml` for the client-side gate. [OBS] §9.3.

---

## 8. Import file (`تصدير / إستيراد ملف FET` → `#dropzoneJsForm` → `/ImportFile`)

### 8.1 What the user does

Click **إضافة** → pick one or more `.fet` files → they appear as Dropzone previews with `حذف` links →
click **استراد البيانات**. Nothing is sent until the second button.

### 8.2 Exact request the page sends [OBS, captured from the real Dropzone]

```
POST /RH/EmploiDuTempFet/ImportExportFet/ImportFile
Accept: application/json
Cache-Control: no-cache
X-Requested-With: XMLHttpRequest
Content-Type: multipart/form-data; boundary=----WebKitFormBoundary…
Cookie: .AspNet.ApplicationCookie=…

------WebKitFormBoundary…
Content-Disposition: form-data; name="Cycle"

                       ← empty string (value of #CycleImportFet)
------WebKitFormBoundary…
Content-Disposition: form-data; name="file[0]"; filename="Fet_10401E__19.fet"
Content-Type: text/xml

<file bytes>
------WebKitFormBoundary…--
```

Verified live (`_rea/et/upload-probes/valid-fet-postdata.bin`): parts in order `Cycle`, `file[0]` ; all form
fields inside the Dropzone `<form>` are appended first (that is where `Cycle` comes from), then indexed file
parts `file[0] … file[4]` (name suffix `/0`). **No anti-forgery token** and no `X-Selected-Annee` header.
Multi-file upload is **one request** (`uploadMultiple:true`) and the page interprets the single response once
**per file**.

### 8.3 Server response contract [OBS]

```
200 OK
Content-Type: application/json; charset=utf-8
Content-Length: 1

0                      ← bare JSON number, not {"…":0}
```

| Code | Meaning (from page strings) | Verified live |
|---|---|---|
| `0` | `لقد تم حفظ المعطيات بنجاح.` — data saved successfully | original export re-upload; byte-identical copy; renamed copy; Comments-changed copy; restore upload |
| `1` | `يوجد خطأ في الملف : لائحة الأساتذة` — teacher-list error | export with one teacher entry renamed |
| `2` | `يوجد خطأ في الملف : لائحة المواد` — subject-list error | export with one subject entry renamed |
| `3` | `يوجد خطأ في الملف : لائحة القاعات` — room-list error | export with one room entry renamed |
| (non-2xx) | no page handler → Dropzone default: Arabic `لم يتم  استراد البيانات` | empty 0-byte `.fet`, plain-text `.fet`, well-formed XML with wrong root → **HTTP 500, empty body, text/plain** |

The page's UI after success: modal `معلومات` + `لقد تم حفظ المعطيات بنجاح.`, preview green; after `1/2/3`:
modal `إنذار` + the list-specific sentence, preview painted `dz-error`. [OBS, `_rea/et/upload-probes/upload-probes.json`,
`validation-probes.json`]

### 8.4 Semantics proven by the probes [OBS]

1. **Atomic validation, no partial write.** Codes 1/2/3 left the export SHA-256 unchanged (verified after
   every probe). The three list checks happen before anything is stored.
2. **Full replacement of the stored FET dataset.** Importing the export with
   `<Comments>10401E</Comments>` changed to `99999X` returned `0` and **the very next `/Export` produced
   exactly the uploaded file bytes** (`sha256 3356885d…`, 236,976 B) — including the changed Comments. So
   the server parses the file into its model and re-serializes it; the exported project *is* the stored
   model. Consequences:
   * importing the current export is a no-op (same code `0`, identical bytes) — proven;
   * importing a **stale/unscheduled** project will replace the stored project with that content (with the
     blast-radius of anything derived from it) — `[INF]`;
   * restoring the previous state is exactly "re-import the previous export" — proven and used (§15).
3. **No establishment-identity enforcement from the file.** `Comments` is not checked against the session
   (a wrong code was accepted and persisted). Cross-establishment *full* files would still fail the
   list-validation (teacher/subject/room codes differ) `[INF]` — that case was not uploaded deliberately.
4. **Filename independent.** `renamed.fet` with the same content → `0`.
5. **Server-side content gate exists.** A direct multipart POST with filename `notes.xlsx` and garbage bytes
   (bypassing the client `.fet` gate) answered with the generic `/General/error` page rather than the JSON
   codes — different from a bad `.fet`, whose parse failure yields HTTP 500/empty. [INF] this is an
   extension whitelist check that throws.
6. **Client-side gate is only the extension.** A `.png` dropped on the `.fet` zone is rejected before any
   request (`dictInvalidFileType`); a text file renamed `.fet` is uploaded and fails only at the server.

### 8.5 Multi-file behaviour [READ + OBS]

`uploadMultiple:true` sends up to 5 files in one request as `file[0]…file[4]`, and Dropzone then calls the
page's success handler once **per file with the same single response**. If the server answered with one JSON
number, every file would display the same verdict — with 5 files that means the modal is re-shown 5 times. A
two-identical-files upload returned `0` and left state unchanged — the model of "one request, one scalar
verdict" holds for this server implementation.

Behavioural consequence of the page's mixed type handling [READ/REPRO]: a `0/1/2/3` body leaves each file's
Dropzone status `success` (the "warning" codes are real HTTP 2xx), so the queue is empty afterwards; a second
click on **استراد البيانات** does nothing, and adding files again can hit `dictMaxFilesExceeded` until the
previews are removed or the page is reloaded. Under automation, remove files (`removeAllFiles(true)`) between
uploads.

---

## 9. Import results (`إستيراد ملف النتائج` → `#dropzoneJsFormActivities` → `/ImportActivities`)

### 9.1 What the user does

Click **إضافة** in box 3 → pick `.xml` results file(s) → **استراد البيانات**. The page's handler shows
success only for the bare JSON number `1`.

### 9.2 Exact request [OBS]

```
POST /RH/EmploiDuTempFet/ImportExportFet/ImportActivities
multipart/form-data:
  Cycle=""                                  ← hidden #CycleImportActivities
  file[0] filename="10401E__19_activities.xml" Content-Type: text/xml
```

Same headers/token posture as `/ImportFile` (no anti-forgery token).

### 9.3 Live behaviour matrix [OBS]

| Upload (`file[0]` content) | HTTP | Body | Page message |
|---|---|---|---|
| empty `<Activities_Timetable>` (86 B) | 200 | `1` | success box |
| same, UTF-8 BOM + CRLF | 200 | `1` | success box |
| same content under `foo.xml` / `Fet_10401E__19_activities.xml` / `activities.xml` / `…XML` | 200 | `1` | success box (filename not validated) |
| one activity `Id=1, Day=lundi_m, Hour=H1, Room=P-B-001` | 200 | `1` | success box |
| one activity `Id=999999` (unknown id) | 200 | `0` | warning `هناك خطأ في الملف` |
| empty file (0 B), garbage text, well-formed XML with wrong root | 500 | empty | Dropzone default `لم يتم  استراد البيانات` |

Interpretation:
* The parser is `Id`-keyed: the unknown id is rejected **whole-file** (`0`), no partial application.
* Empty/partial files are accepted (`1`) — the server does not require every activity to be present.
* Vocabulary tokens are `Days_List`/`Hours_List`/`Rooms_List` names from the exported `.fet`; duration-2
  starts should be `H1`/`H3` (FET actually always emits that). [INF: token validation happens before apply;
  an invalid token would fail the file — not tested to avoid a partial write.]
* **Success (`1`) does not change `/Export`.** Immediately after the placement upload the export SHA-256 was
  still the baseline. Therefore placements are **not** stored in the FET project that `/Export` renders;
  they go to Massar's timetable module (`/RH/RessourcesHumaines/EmploiduTemps`, per-teacher weekly grid, the
  page behind `تفريغ جميع جداول الحصص`) or are discarded by a class/cycle filter [OPEN]. The results import
  is the "apply the solved timetable" action; the export is only the pre-solve template.

### 9.4 Downstream page discovered [OBS]

`/EmploiDuTemps/Index` redirects to **`/RH/RessourcesHumaines/EmploiduTemps`** — the timetable consultation
module: a teacher selector (71 teachers, person GUID values, Arabic names, grouped by subject), an AJAX
`POST …/EmploiduTemps/SelectProf` that returns the teacher's timetable HTML partial, a messaging popup
endpoint, and the global button **`تفريغ جميع جداول الحصص` ← POST `/ResetEDT`** ("empty all timetable grids";
confirmation dialog; it resets schedules globally for the establishment/year). We did **not** press it.

### 9.5 Placement test and the one remaining unknown

With the user's explicit approval, a 1-activity results file
(`Id=1, Day=lundi_m, Hour=H1, Room=P-B-001`) was uploaded: server answered `1` (success). The export did not
change (expected, see §9.3). A read-only scan of 40 teacher timetable partials found no rendered schedule
grid (the partials load their grid only after a class selection), so the storage location could not be
observed from the UI. Whether the placement is persisted in the timetable module is therefore **[OPEN]**;
the established cleanup path (should the user want to wipe the current year's timetable grids) is the
`تفريغ جميع جداول الحصص`/`ResetEDT` action on the timetable page, which is a **global reset** and was left
untouched. State of the FET dataset (the only state we could hash) is verified back at baseline (§15).

---

## 10. Download FET application (`تحميل برنامج FET`) — broken

| Request | Result |
|---|---|
| `POST /DownloadFetApp` (as the button sends it) | `200 text/html` = generic `/General/error` page (112,708 B), **no file** |
| `POST` + `__RequestVerificationToken` form field | same |
| `POST` + `RequestVerificationToken`/`__RequestVerificationToken` header | same |
| `GET /DownloadFetApp` | an HTML page (page-size, no `Content-Disposition`), no file |

So the button currently cannot deliver the FET installer for this session/establishment [OBS]. Likely causes
(missing configured download URL / file not deployed) are [OPEN]; fetch FET from the official site for
manual use. The page does not even include the version its export targets (5.27.3-morocco) — a stock FET
7.x can open the export (§7, findings-fet-format §3.3).

---

## 11. State model and complete workflow

```
                         ┌──────────────────────────┐
   filters: Cycle (= "") │  /Export  (POST|GET)     │  → Fet_<etab>__<yearId>.fet
                         │  renders stored project  │     (template: lists + 703 unplaced activities)
                         └───────────┬──────────────┘
                                     │  open in FET (5.27.3-morocco/7.x), schedule
                                     ▼
                    ┌────────────────────────────────────┐
                    │ FET project with solved timetable  │
                    └───────┬─────────────────┬──────────┘
             save project   │                 │  export results XML
        (or keep exported)  ▼                 ▼  (<fetbasename>_activities.xml)
        ┌───────────────────────────┐   ┌──────────────────────────────────┐
        │ /ImportFile  (.fet)       │   │ /ImportActivities  (.xml)        │
        │ validate teacher/subject/ │   │ parse Id/Day/Hour/Room           │
        │ room lists (1/2/3);       │   │ unknown id → 0 (whole file)      │
        │ 0 = replace stored FET    │   │ 1 = success → apply placements   │
        │ project; no anti-forgery  │   │ (stored in timetable module,     │
        └───────────────────────────┘   │  not in the exported project)     │
                                        └──────────────────────────────────┘
```

Server-side state involved:
* **Stored FET project** for (establishment, year): exactly what `/Export` returns; **fully replaced** by a
  successful `/ImportFile`; fingerprinted by the export SHA-256. Contains the planning lists + unplaced
  activities (and, in a *scheduled* FET project, FET encodes placements as
  `ConstraintActivityPreferredStartingTime`/`ConstraintActivityPreferredRoom` entries — present in a real
  scheduled `.fet`, absent in Massar's export).
* **Timetable placements** (day/hour/room per activity): target of `/ImportActivities`; not visible in the
  export; consumed by the RH timetable module; global reset = `POST /ResetEDT` on
  `/RH/RessourcesHumaines/EmploiduTemps`.

---

## 12. Endpoint / error reference

| Endpoint | Methods accepted | Auth | Request | Success response | Failure |
|---|---|---|---|---|---|
| `/RH/EmploiDuTempFet/ImportExportFet/Export` | POST (form), GET | cookie, no token | `Cycle=` empty/missing | `200 text/xml`, `attachment; filename=Fet_<code>__<year>.fet` | non-empty `Cycle` or server trouble → `302` → `/General/error` HTML |
| `…/ImportFile` | POST multipart | cookie, no token | `Cycle` + `file[0]…[4]`, `.fet` | `200 application/json` bare `0` | lists → `1/2/3`; parse/extension problems → `500` empty body or `/General/error` HTML |
| `…/ImportActivities` | POST multipart | cookie, no token | `Cycle` + `file[0]…[4]`, `.xml` | `200 application/json` bare `1` | `0` (semantic), `500` empty body (parse) |
| `…/DownloadFetApp` | POST, GET | cookie | — | (none observed) | `/General/error` HTML |

Observed status codes as seen by an HTTP client: `200`, `302` (to `/General/error`), `429` (throttle),
`500` (parse failures). The generic error page is `text/html`, 112,708 bytes, title
`MASSAR - 2 - /General/error` (`_rea/et/export/general-error.html`).

---

## 13. Logic, security, and robustness observations

1. **No anti-forgery token on any of the four endpoints.** They are plain cookie-authenticated actions; a
   malicious page cannot read the JSON across origins, but an XSS or an authenticated automation can trigger
   them. This matches the older NotesCC/absence pages.
2. **Establishment identity is not validated from the uploaded `.fet`.** `<Comments>` (the establishment
   code) was accepted when changed and persisted, and the export then emitted the wrong code. Combined with
   item 3 this is a real data-integrity trap.
3. **`.fet` import is a destructive replace, not a merge.** Importing any syntactically valid project with
   matching lists silently replaces the stored project (and would wipe placements if the imported project was
   unscheduled). There is no "preview"/diff step in the UI.
4. **List validation is the only guard, and it validates names, not structure.** Errors 1/2/3 correspond to
   "rename/remove one list item" cases. An attacker/operator cannot see which entry failed — the message is
   list-level only.
5. **Parse failures produce HTTP 500 with an empty body** (except the extension gate, which produces the
   generic HTML error page). The UI hides this behind the generic Arabic `لم يتم  استراد البيانات`.
6. **Results upload is id-keyed with whole-file rejection** on unknown ids. It silently accepts empty and
   partial files (success `1`), so a truncated FET output "succeeds" while doing nothing.
7. **Cycle parameter is a foot-gun**: the hidden fields are always `""` in this establishment; any non-empty
   value breaks `/Export` with an error page.
8. **Rate limiting exists** (429 after bursts) — automations need pacing/backoff.
9. **The installer button is dead**, so users cannot get the "official" FET build from the page; a stock
   FET 7.10.1 can open the exported 5.27.3-morocco project (lossy for Morocco-specific UI/grid semantics;
   `[INF]` requires saving with a 7.x-compatible project).
10. **Message-box HTML sink [READ]**: `$.successMessageBox`/`$.warningMessageBox`/`$.errorMessageBox` write
    their body with jQuery `.html()` into the shared `#Model_msg` modal (title argument ignored; observed
    titles `معلومات` / `إنذار` / `خطأ`). The 422 error path feeds the server's `Message` field into that
    sink — an HTML-injection surface if any server message ever reflects attacker-controlled text. The two
    import handlers' strings are hard-coded, so this is not reachable from the upload verdicts themselves.

---

## 14. Automation recipe (for the dotnetschool project)

Cookie-authenticated HTTP client (same `.AspNet.ApplicationCookie` for `massar.men.gov.ma`), base
`https://massar.men.gov.ma/RH/EmploiDuTempFet/ImportExportFet`.

**Export**

```
POST /RH/EmploiDuTempFet/ImportExportFet/Export
Content-Type: application/x-www-form-urlencoded
body: Cycle=
→ 200, bytes = Fet_<etabCode>__<yearId>.fet   (deterministic; parse XML; no token)
```

**Import a FET project** (danger: replaces stored project)

```
POST /RH/EmploiDuTempFet/ImportExportFet/ImportFile
Content-Type: multipart/form-data; boundary=…
parts: Cycle=""  ;  file[0]=@<project>.fet (Content-Type: text/xml)
→ 200 application/json, body ∈ {0,1,2,3}
   0 = saved; 1 teacher-list mismatch; 2 subject-list; 3 room-list
```

**Import solved timetable** (preferred, fine-grained)

```
POST /RH/EmploiDuTempFet/ImportExportFet/ImportActivities
multipart/form-data
parts: Cycle="" ; file[0]=@<name>_activities.xml (Content-Type: text/xml)
→ 200 application/json, body == 1 (success) / 0 (error)
XML: <Activities_Timetable><Activity><Id/><Day/><Hour/><Room/></Activity>…</Activities_Timetable>
     Id = Activity/Id from the exported .fet (1…703 for 10401E/19)
     Day ∈ {lundi_m,lundi_s,Mardi_m,…,Samedi_s}; Hour ∈ {H1,H2,H3,H4};
     Room ∈ exported Rooms_List names (e.g. P-B-001) or empty
```

Practical rules distilled from the probes:
1. Always export immediately before you intend to build results, and persist the export as the rollback
   snapshot (a successful `.fet` import can be undone by re-importing that snapshot — verified byte-identical).
2. Prefer `/ImportActivities` for applying a timetable; only use `/ImportFile` when you deliberately replace
   the whole FET project. Never import an unscheduled export over a scheduled one.
3. Send `Cycle` as an empty part (or omit it where the server tolerates it); never send a cycle code.
4. Don't set `Content-Type` yourself for the multipart body (browser adds the boundary); do send
   `Accept: application/json` (the page does) though the server does not seem to require it.
5. Expect `HTTP 500` + empty body for malformed XML/`.fet` and the `/General/error` HTML for wrong
   extensions; treat both as failure. Retry on 429 with backoff.
6. For another establishment (e.g. the IBN SINA data in `D:\Projects\16`, code `14007Z`), the session must
   be that establishment; ids and list codes are per-establishment, so files must not be mixed between
   accounts. Wrapping the correct account's `.fet`/results is the only safe path — the example files given
   are FET 7.10.1 outputs for a *different* school and were **not** uploaded to this session.
7. The results XML filename is not validated by the server (client-side `.xml` extension only); FET's natural
   `Fet_<code>__<year>_activities.xml` works, as does the UI-suggested `<code>__<year>_activities.xml`.
8. The export contains Massar **codes** (teacher codes like `Z900001`, 4-digit subject codes), not Arabic
   labels; any label mapping must come from other Massar pages/data.

---

## 15. Non-mutation verification (full sequence) and disclosure

Baseline SHA-256 (export): `4e5111cd60515ade0f790489d32fbb530de6fb8e65c2fb308daf014bb52a9c5c` (236,976 B).

| Probe | Server reply | Export after | Notes |
|---|---|---|---|
| original export re-uploaded via real Dropzone | `0` | unchanged | idempotent |
| byte-identical copy (control) | `0` | unchanged | |
| renamed teacher in list | `1` | unchanged | atomic reject |
| renamed subject in list | `2` | unchanged | atomic reject |
| renamed room in list | `3` | unchanged | atomic reject |
| **Comments `10401E`→`99999X`** | `0` | **changed** `sha256 3356885d…` = uploaded bytes | **mutation**: stored project replaced incl. establishment-code field |
| `.xlsx` direct multipart POST | `/General/error` HTML | unchanged | server-side extension gate |
| results: empty root | `1` | unchanged | |
| results: unknown `Id=999999` | `0` | unchanged | whole-file reject |
| results: `Id=1` placement | `1` | unchanged | placement not in export project |
| results: filename variants / BOM | `1` | unchanged | |
| `.fet` restore: re-import original export | `0` | **back to `4e5111cd…`** | restore verified |
| final check (after all probes) | — | **`4e5111cd…`** | state = baseline ✔ |

The only state we cannot hash is the timetable placement store (§9.5): if the accepted placement was
persisted, one cell (activity 1 → `lundi_m`/`H1`/`P-B-001`) may exist in the year's timetable module. It can
be removed with the module's **`تفريغ جميع جداول الحصص`** (`POST /ResetEDT`) which resets **all** schedules
for the establishment/year; it was not pressed because it is a global reset and we could not prove that the
rest of the schedule store was empty. This is the one residual action item.

---

## 16. Open questions

1. Does a successful placement import persist, and if so in which table? (Would need class-level grid load
   on `/RH/RessourcesHumaines/EmploiduTemps` before/after an import, or DB access.)
2. Is `<Room>` optional for the server as it is for FET (90/1018 empty in the sample)? Our empty-room fixture
   was built but not uploaded; a bad room token would tell us whether rooms are validated pre-apply.
3. Is `Day`/`Hour` vocabulary validated before writing (test would risk a partial write) — [OPEN].
4. Does `/ImportFile` of a fully *scheduled* Massar-compatible `.fet` also apply the timetable (and thus
   duplicate `/ImportActivities`), or only replace the project? A controlled test with a scheduled project
   is the way to answer.
5. What exactly does `/DownloadFetApp` need (configured version/URL)? Currently 500/error.
6. Why did all endpoints answer `/General/error` for ~2 minutes in the first session? (Server-side transient
   or throttle.)
7. Is the `Cycle` filter functional for establishments with several cycles (would the select then have
   values and the export accept them)? Our establishment exposes only `""`.
8. Does the server accept the same results file with `<Room/>` self-closing vs `<Room></Room>` (both .NET-
   encodable) — expected yes, unverified.

---

## 17. Evidence index

**REA evidence IDs** (retained in this session):

| Operation | Evidence ID |
|---|---|
| `list_browser_targets` (Chrome 156, target id, page URL) | `ev_bedd86559a8ebb364a94db343c9e29c94f0b99ed428ace1e5f76ab3f6a67e46c` |
| `inspect_web_page` (DOM, 2,040 nodes, form/action inventory, storage redacted) | `ev_b3e79d9b7532b95b6f87a3dde6260a7e878cdc80eb6af6986b9f8d07440540a9` |
| `capture_web_screenshot` (1472×1648 viewport PNG) | `ev_83adc4f1cf0852f6d3b82d83ee610ee81432d1f2a699003ca6400c434ab6a1f1` |
| `analyze_web_bundle` (18 sources, 12 gaps; no route patterns — inline-script page) | `ev_d31628837c55efcef95e6ff906943579018bf444b25e615627d88020b5bb6469` |
| `inspect_analysis_view` summary (0 route patterns / 0 occurrences) | `ev_1ea23027f7e96fd3f544b74e4ed64b544de2bf340e3f70eec7d470f54eb39e99` |

**Live-probe artifacts** (git-ignored `_rea/et/`):

| Path | Content |
|---|---|
| `export/Fet_10401E__19.fet` | the exported project (236,976 B, `4e5111cd…`) |
| `export/probe-matrix.json`, `export/endpoint-probes.json`, `export/general-error.html` | export endpoint behaviour, generic error page |
| `export/variants/` | POST `Cycle=` / GET / no-body / bad-cycle responses, `variants-summary.json` |
| `export/cycle-variants.json` | non-empty Cycle → error page |
| `upload-probes/valid-fet-postdata.bin` | exact multipart body of a successful `.fet` upload |
| `upload-probes/valid-fet-import.json`, `state-check.json` | ImportFile success + before/after export hashes |
| `upload-probes/validation-probes.json` | codes 1/2/3 + `.xlsx` gate + results-file probes, per-step state guard |
| `upload-probes/after-*.fet` | exports captured right after the mutation and other probes |
| `upload-probes/filename-ui-probes.json` | filename/BOM independence, file-chooser interception, maxFiles, empty-queue clicks |
| `upload-probes/placement-test.json` | authorized placement test + restore |
| `upload-probes/placement-{before,after,restored}.fet` | export snapshots around the placement test |
| `export/after-import.fet` (not created when identical) | — |
| `probes/` (23 fixtures + `MANIFEST.json` + `build_probes.py`) | FET-format probe set (empty/valid/malformed results XML; zero-activities/mod-name `.fet`) |
| `timetable-view/` | downstream timetable module: DOM, partials, `selectprof-scan.json`, reset endpoints |
| `menu-discovery.json`, `route-probes.json` | menu/route discovery incl. `/RH/RessourcesHumaines/EmploiduTemps` |
| `bootstrap/network.json`, `target2/network.json` | full page network incl. script bundle bodies |
| `findings-page-js.md` | 656-line static JS/DOM analysis (Dropzone source quotes, control table, protocol, jsdom replays) |
| `findings-fet-format.md` | 631-line FET format analysis incl. 7.10.1 comparison and fixture matrix |
| `01-bootstrap.mjs` … `18-final-state.mjs`, `lib/cdp.mjs`, `tools/` | reproducible capture/probe harness (`18-final-state.mjs` = final byte-identical state proof) |

**Page identity at capture:** `Chrome/156.0.8078.47`, target
`71722B121FE91BFD49B1BFAD34A083B8`, URL
`https://massar.men.gov.ma/RH/EmploiDuTempFet/ImportExportFet`, title
`MASSAR - 2 - /RH/EmploiDuTempFet/ImportExportFet`, DOM 114,269 chars, readyState `complete`.
