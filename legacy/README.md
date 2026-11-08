# legacy

## Overview

Legacy JavaScript modules providing client-side and Node-compatible utilities for grades workbook importing, parse diagnostics codes, Moroccan educational terminology/cadre/grade localization, data normalization, and qualifiant secondary school level resolution.

## Interface

- `[grades-import-parser.js:parseGradesSheets]` — `function parseGradesSheets(input)`: Parses spreadsheet workbook sheets into validated grade records (`records`), workbook metadata (`metadata`), diagnostic reports (`diagnostics`), and summary counts (`counts`).
- `[grades-import-parser.js:normalizeStudentCode]` — `function normalizeStudentCode(value)`: Re-exports the canonical student code normalizer.
- `[import-diagnostics-codes.js:ImportCenterDiagnostics]` — Dual-export namespace (`window.ImportCenterDiagnostics` / `module.exports`) exposing `CODES`, `has`, and direct diagnostic code constants.
- `[import-diagnostics-codes.js:CODES]` — Frozen map of diagnostic code string constants: `INVALID_GRADE`, `STUDENT_CODE_COLUMN_MISSING`, `LEVEL_UNRESOLVED`, `DUPLICATE_STUDENT_CODE`, `NO_VALID_STUDENTS`, `SCHOOL_NAME_MISSING`, `CONFIGURED_SCHOOL_MISSING`, `MULTIPLE_SCHOOLS`, `SCHOOL_MISMATCH`, `SEMESTER_UNRESOLVED`, `SUBJECT_UNRESOLVED`, `GRADE_COLUMNS_NOT_FOUND`, `ASSESSMENT_UNRESOLVED`, `STUDENT_CODE_MISSING`, `UNKNOWN_STUDENT`, `MISSING_CODE_HEADER`, `WEAK_GRADES_HEADERS`, `WEAK_ABSENCE_HEADERS`, `WEAK_STATUS_HEADER`, `MISSING_CODE`, `INVALID_HOURS`, `DUPLICATE_CODE`, `UNRESOLVED_NAME`, `NAME_MATCH`, `ZERO_VALID_ROWS`, `UNKNOWN_XML_ROOT`, `MISSING_TEACHER_ELEMENTS`, `WEAK_AGENT_STRUCTURE`, `AMBIGUOUS_HEADER_BINDING`, `XML_TRUNCATED`, and `DUPLICATE_GRADE`.
- `[import-diagnostics-codes.js:has]` — `function has(code)`: Validates whether a given code string belongs to `CODES`.
- `[ma-education-labels.js:SUBJECT_LABELS]` — Frozen dictionary mapping French and abbreviated subject names to canonical Arabic subject names.
- `[ma-education-labels.js:SUBJECT_ORDER]` — Frozen array defining the official Moroccan curriculum subject ordering for display and sorting.
- `[ma-education-labels.js:CADRE_LABELS]` — Frozen dictionary mapping French civil service cadre strings to Arabic titles.
- `[ma-education-labels.js:GRADE_LABELS]` — Frozen dictionary mapping French civil service grade strings to Arabic titles.
- `[ma-education-labels.js:MARITAL_LABELS]` — Frozen dictionary mapping French marital status strings and numeric codes to Arabic labels.
- `[ma-education-labels.js:translateSubject]` — `function translateSubject(raw)`: Translates French subject names or canonicalizes Arabic subject names.
- `[ma-education-labels.js:translateGrade]` — `function translateGrade(raw)`: Translates civil service grade labels to Arabic with fallback substring search.
- `[ma-education-labels.js:translateCadre]` — `function translateCadre(raw)`: Translates civil service cadre labels to Arabic with fallback substring search.
- `[ma-education-labels.js:translateMaritalStatus]` — `function translateMaritalStatus(raw)`: Translates marital status strings or codes to Arabic.
- `[ma-education-labels.js:compareSubjects]` — `function compareSubjects(a, b)`: Comparator sorting subjects by `SUBJECT_ORDER` with Arabic locale comparison fallback.
- `[ma-education-labels.js:sortSubjects]` — `function sortSubjects(subjects)`: Returns a new shallow-copied array sorted by `compareSubjects`.
- `[ma-education-labels.js:normalizeSubjectName]` — `function normalizeSubjectName(subject)`: Strips evaluation/exam suffixes from subject names and delegates to `translateSubject`.
- `[normalize.js:ImportCenterNormalize]` — Dual-export namespace (`window.ImportCenterNormalize` / `module.exports`) exposing text, digit, code, date, and number normalization functions.
- `[normalize.js:text]` — `function text(value)`: Trims whitespace and coerces `null` or `undefined` to empty string.
- `[normalize.js:toLatinDigits]` — `function toLatinDigits(value)`: Converts Arabic-Indic and Eastern Arabic-Indic digits to ASCII Latin digits.
- `[normalize.js:normalizeKey]` — `function normalizeKey(value)`: Decomposes diacritics, unifies Arabic letter variants, strips non-alphanumeric characters, and lowercases text.
- `[normalize.js:foldArabic]` — `function foldArabic(value)`: Normalizes Arabic text by decomposing diacritics and unifying letter variants without lowercasing or whitespace removal.
- `[normalize.js:normalizeStudentCode]` — `function normalizeStudentCode(value)`: Canonicalizes student Massar/CNE codes by converting digits, stripping quotes/whitespace/float artifacts, and uppercasing.
- `[normalize.js:excelDateToIso]` — `function excelDateToIso(value)`: Converts Excel serial date numbers or string date representations to ISO `YYYY-MM-DD`.
- `[normalize.js:parseStrictNumber]` — `function parseStrictNumber(value)`: Parses decimal strings with comma or period separators into JavaScript numbers, returning `NaN` for invalid input.
- `[qualifiant-levels.js:EducationQualifiantLevels]` — Dual-export namespace (`global.EducationQualifiantLevels` / `module.exports`) exposing level definitions and matching utilities.
- `[qualifiant-levels.js:QUALIFIANT_LEVELS]` — Frozen array of 41 frozen level descriptor objects (`{ code, name, order }`) for Moroccan qualifying secondary education streams.
- `[qualifiant-levels.js:LEVEL_CODE_TO_AR]` — Frozen dictionary mapping uppercase level codes to frozen `{ name, order }` descriptors.
- `[qualifiant-levels.js:LEVEL_KEYS_DESC]` — Frozen array of level code keys sorted by descending string length.
- `[qualifiant-levels.js:matchLevelFromSection]` — `function matchLevelFromSection(section)`: Resolves a class/section code into `{ code, name, order }`.

## Invariants

- `[grades-import-parser.js:parseGradesSheets]` — Restricts header row detection and labeled metadata extraction to the first 60 rows (`MAX_SCAN_ROWS = 60`); skips sheets without matching student code markers (`CODE_MARKERS`).
- `[grades-import-parser.js:parseGradesSheets]` — Requires resolvable `semester` (1 or 2) and `subject`; records blocking diagnostics `SEMESTER_UNRESOLVED` and `SUBJECT_UNRESOLVED` and aborts sheet parsing when unresolved.
- `[grades-import-parser.js:parseGradesSheets]` — Requires at least one valid grade column via `getGradeColumns`, rejecting attendance columns (`'تغيب'`, `'غياب'`, `'absence'`, etc.) and teacher notes columns (`'ملاحظات'`, `'observations'`, etc.); emits blocking `GRADE_COLUMNS_NOT_FOUND` if none found.
- `[grades-import-parser.js:parseGradesSheets]` — Emits blocking diagnostic `ASSESSMENT_UNRESOLVED` if an assessment type cannot be resolved from column header, secondary header, or source filename.
- `[grades-import-parser.js:parseGradesSheets]` — Enforces student existence against provided `students` roster; emits blocking `STUDENT_CODE_MISSING` if code is blank while grades are present, or blocking `UNKNOWN_STUDENT` if code is not found in the roster.
- `[grades-import-parser.js:parseGradesSheets]` — Enforces numerical grade boundaries in range `[0, 20]`; invalid or non-finite grades emit non-blocking `INVALID_GRADE` diagnostics and are excluded from output records.
- `[grades-import-parser.js:parseGradesSheets]` — Deduplicates records on composite key `${school_year}||${student_code}||${subject}||${assessment}||${semester}`, keeping the last encountered value, incrementing `duplicateInputRows`, and recording non-blocking `DUPLICATE_GRADE` warnings.
- `[grades-import-parser.js:parseGradesSheets]` — Computes `valid` strictly as `uniqueRecords.length > 0 && !diagnostics.some((item) => item.blocking)`.
- `[grades-import-parser.js:canonicalAssessment]` — Infers assessment fallback label: returns empty string if only one grade column exists, `'الفرض الأول'` for index 0, `'الفرض الثاني'` for index 1, and `'التقييم ${position + 1}'` for subsequent columns.
- `[grades-import-parser.js:parseSemester]` — Normalizes Arabic, French, and English semester markers to integer `1` or `2`, returning `null` if unresolvable.
- `[grades-import-parser.js:parseSchoolYear]` — Extracts academic year formatted as `YYYY/YYYY` from patterns matching `\b(20\d{2})\s*[/-]\s*(20\d{2})\b`, returning empty string if unmatched.
- `[import-diagnostics-codes.js:CODES]` — `CODES` object and exported `api` object are deeply frozen with `Object.freeze`.
- `[import-diagnostics-codes.js:has]` — Checks code membership using `Object.prototype.hasOwnProperty.call(CODES, code)`.
- `[ma-education-labels.js:SUBJECT_LABELS]` / `[ma-education-labels.js:CADRE_LABELS]` / `[ma-education-labels.js:GRADE_LABELS]` / `[ma-education-labels.js:MARITAL_LABELS]` / `[ma-education-labels.js:SUBJECT_ORDER]` — Dictionaries and subject order array are frozen via `Object.freeze`.
- `[ma-education-labels.js:translateSubject]` — Returns input directly if falsy; checks memoization cache `_translateCache`; non-Latin inputs are normalized and mapped via `_ARABIC_CANONICAL`; Latin inputs are matched against `SUBJECT_LABELS` or iterated through `_SUBJECT_SORTED_ENTRIES` (length > 3) for exact, stripped, or substring match, falling back to original `raw`.
- `[ma-education-labels.js:translateGrade]` / `[ma-education-labels.js:translateCadre]` — Converts input to uppercase, strips combining diacritics via NFD, trims, checks exact dictionary match, and falls back to descending length key substring search; returns `raw` if unmatched.
- `[ma-education-labels.js:compareSubjects]` — Items present in `SUBJECT_ORDER` precede unlisted items; listed items order by index, unlisted items sort via `a.localeCompare(b, 'ar')`.
- `[ma-education-labels.js:sortSubjects]` — Clones array `[...subjects]` before sorting to guarantee input immutability.
- `[ma-education-labels.js:normalizeSubjectName]` — Caches results in `_normalizeCache`; strips regex patterns `/\s*\(\s*(?:فرض|نشط)\s*[0-9\u0660-\u0669]+\s*\)\s*$/i`, `/\s*\(الأنشطة المندمجة\)\s*$/i`, and `/\s*[—–-]\s*(?:الفرض\s*(?:الأول|الاول|الثاني|الثالث|[0-9\u0660-\u0669]+)|الأنشطة\s*المندمجة|التقييم(?:\s*[0-9\u0660-\u0669]+)?)\s*$/i` before passing to `translateSubject`.
- `[normalize.js:text]` — Coerces `null` and `undefined` to `''` and trims whitespace.
- `[normalize.js:toLatinDigits]` — Maps Arabic-Indic `[٠-٩]` (`0x0660-0x0669`) and Eastern Arabic-Indic `[۰-۹]` (`0x06f0-0x06f9`) digits to ASCII `'0'`-`'9'`.
- `[normalize.js:normalizeKey]` — Applies NFD decomposition, removes diacritics `[\u0300-\u036f]`, removes tashkeel/tatweel `[\u064B-\u065F\u0670\u0640]`, unifies alef (`[\u0623\u0625\u0622\u0671] -> \u0627`), waw (`\u0624 -> \u0648`), yeh (`[\u0626\u0649] -> \u064A`), heh (`\u0629 -> \u0647`), lowercases, and strips characters outside `[a-z0-9\u0600-\u06FF]`.
- `[normalize.js:normalizeStudentCode]` — Converts digits to Latin, strips leading apostrophes `^'+`, removes internal whitespace, removes trailing float artifacts `\.0+$`, and uppercases.
- `[normalize.js:excelDateToIso]` — Accepts numeric serials in range `[20000, 60000]` or date strings in `YYYY-MM-DD`, `YYYY/MM/DD`, or `DD/MM/YYYY`; validates month `[1, 12]` and day `[1, 31]`; returns `''` on invalid formats.
- `[normalize.js:parseStrictNumber]` — Replaces commas with dots; validates `/^-?(?:\d+)(?:\.\d+)?$/`; returns `NaN` for non-numeric or non-finite values.
- `[qualifiant-levels.js:QUALIFIANT_LEVELS]` / `[qualifiant-levels.js:LEVEL_CODE_TO_AR]` / `[qualifiant-levels.js:LEVEL_KEYS_DESC]` — Catalogs and entry objects are frozen with `Object.freeze`.
- `[qualifiant-levels.js:LEVEL_KEYS_DESC]` — Sorted in descending order of key length (`b.length - a.length`) to ensure longest prefix matching.
- `[qualifiant-levels.js:matchLevelFromSection]` — Strips trailing section numbers (`/[-_\s]?\d+$/`), matches against `LEVEL_KEYS_DESC` (returning lowercased code), falls back to cycle prefixes (`TC` -> `tc`, `1BAC` -> `1bac`, `2BAC` -> `2bac`), or returns `{ code: 'other', name: section || 'أخرى', order: 99 }`.

## Side Effects

- In browser/global runtimes, attaches global exports: `window.ImportCenterDiagnostics` (`import-diagnostics-codes.js`), `window.ImportCenterNormalize` (`normalize.js`), `global.EducationQualifiantLevels` (`qualifiant-levels.js`), and `window.GradesImportParser` (`grades-import-parser.js`).
- Mutates module-scoped in-memory lookup caches: `_translateCache` and `_normalizeCache` in `ma-education-labels.js`.
- No database, filesystem, or network I/O.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Domain.Tests/Pencil2.Domain.Tests.csproj`
