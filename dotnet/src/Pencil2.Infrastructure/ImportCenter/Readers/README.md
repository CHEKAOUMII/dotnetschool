# Readers

## Overview

File format readers and layout validators for Massar student rosters, NotesCC grade workbooks, Massar absence exports, FET timetable schedules, and ministry PPR XML exports (`Pencil2.Infrastructure.ImportCenter.Readers`).

Subcomponent:
- `Fet`: [./Fet/README.md](./Fet/README.md) — FET timetable XML parser and schedule day/hour mapping utilities.

## Interface

- `[CsvReader.cs:CsvReader]` — `public sealed class CsvReader : IImportReader` (`CanRead`, `ReadAsync`).
- `[FetReader.cs:FetReader]` — `public sealed class FetReader : IKindImportReader` (`Kind`, `CanRead`, `ReadAsync`, `ReadWithMetadataAsync`).
- `[MassarAbsenceLayout.cs:MassarAbsenceLayoutKind]` — `public enum MassarAbsenceLayoutKind` (`L1`, `L2`, `L3`, `L4`).
- `[MassarAbsenceLayout.cs:MassarAbsenceLayout]` — `public static class MassarAbsenceLayout` (`SheetName`, constants, regexes, metadata keys, `CanRead`, `FindDataSheet`, `DetectLayout`, `IsL1Layout`, `IsL2Layout`, `IsL3OrL4Header`, `HasStudentCodesInColumnD`, `IsStudentCode`, `GetCellInt`, `ParseArabicMonth`, `ExtractMonthFromFileName`, `ExtractGuidFromFileName`, `MonthBlock`, `FindMonthBlocks`, `FindL3TotalsColumn`, `ResolveL2TotalColumns`, `ReadRawValue`, `ReadMassarId`, `CombineNames`, `AreCodesEmpty`, `IsWorkbookFormatException`).
- `[MassarAbsenceReader.cs:MassarAbsenceReader]` — `public sealed class MassarAbsenceReader : IKindImportReader` (`Kind`, `CanRead`, `ReadAsync`, `ReadWithMetadataAsync`).
- `[NotesCcIdentityProbe.cs:NotesCcIdentityProbe]` — `public sealed class NotesCcIdentityProbe : INotesCcIdentityProbe` (`ReadIdentityAsync`).
- `[NotesCcLayout.cs:NotesCcLayout]` — `public static class NotesCcLayout` (row/column constants, `TagValue`, regexes, `IdentityCells`, `CanRead`, `FindSheet`, `OpenVerifiedSheet`, `EnsureFingerprint`, `CountTagCells`, `ReadMarkers`, `ReadMetadata`, `ReadCellText`, `ReadStudentCode`, `IsStudentCode`, `AreStudentCodesEmpty`, `ReadMassarId`, `ReadFullName`, `ReadBirthDate`, `ReadMark`, `ReadAbsence`, `ColumnLetter`, `IsWorkbookFormatException`, plus `NotesCcMarker`, `NotesCcMarkValue`, `NotesCcIdentityCell`).
- `[NotesCcReader.cs:NotesCcReader]` — `public sealed class NotesCcReader : IKindImportReader` (`Kind`, `CanRead`, `ReadAsync`, `ReadWithMetadataAsync`).
- `[PprXmlReader.cs:PprXmlReader]` — `public sealed class PprXmlReader : IKindImportReader` (`Kind`, `CanRead`, `ReadAsync`, `ReadWithMetadataAsync`).
- `[SafeXml.cs:SafeXml]` — `public static class SafeXml` exposing `MaximumFileSizeBytes = 20MB`, `MaximumCharactersInDocument = 40,000,000`, `LoadAsync(string, CancellationToken)`, `LoadAsync(string, string, CancellationToken)`, and `HasLocalName(XElement?, string)`.
- `[XlsReader.cs:XlsReader]` — `public sealed class XlsReader : IImportReader` (`CanRead`, `ReadAsync`).
- `[XlsxReader.cs:XlsxReader]` — `public sealed class XlsxReader : IImportReader` (`CanRead`, `ReadAsync`).
- Subdirectory: `./Fet/README.md` — FET timetable XML parser and schedule day/hour mapping utilities.

## Invariants

- `[CsvReader.cs:CsvReader.ParseCsvFileAsync]` — Enforces UTF-8 or Windows-1256 encoding without unmapped `\uFFFD` or null bytes (throwing `ImportValidationException` with `ImportErrorCodes.CsvInvalidEncoding`), detects delimiters (`,`, `\t`, `;`), and handles RFC-4180 escaped quotes.
- `[FetReader.cs:FetReader.ReadDocumentAsync]` / `[FetReader.cs:FetReader.LoadStableDocumentAsync]` — Validates root `<fet>`, `<Teachers_Timetable>`, or `<Activities_Timetable>`; requires all active activities to be placed (or resolves matching companion XML); ensures companion file stability during read via double SHA-256 verification (throwing `CompanionMismatch` if hashes differ).
- `[MassarAbsenceLayout.cs:MassarAbsenceLayout.DetectLayout]` — Detects layout `L1`, `L2`, `L3` or rejects `L4` with `ImportReadException` (`ImportErrorCodes.AbsenceSummaryNotImportable`) when summary is at school/establishment level; requires 28+ matched day columns for `L2`.
- `[NotesCcLayout.cs:NotesCcLayout.EnsureFingerprint]` — Fails closed with `ImportTemplateException` if the `NotesCC` worksheet is missing, contains fewer than 10 `sgs` tag cells in row 2, or lacks assessment markers matching `#\d+#` in row 15.
- `[SafeXml.cs:SafeXml.LoadDocumentAsync]` — Enforces `MaximumFileSizeBytes = 20MB` and `MaximumCharactersInDocument = 40,000,000`, configures `DtdProcessing = DtdProcessing.Prohibit`, and checks expected root element local name.
- `[XlsReader.cs:XlsReader.CanRead]` / `[XlsxReader.cs:XlsxReader.CanRead]` — Guards against non-matching extensions and ignores temporary Excel lock files (`~$*`).

## Side Effects

- `[CsvReader.cs:CsvReader.ParseCsvFileAsync]` / `[FetReader.cs:FetReader.ComputeSha256Async]` / `[SafeXml.cs:SafeXml.OpenXmlFile]` — Performs file I/O using asynchronous `FileStream` or `File.ReadAllBytesAsync`.
- `[NotesCcIdentityProbe.cs:NotesCcIdentityProbe]` / `[NotesCcReader.cs:NotesCcReader]` / `[MassarAbsenceReader.cs:MassarAbsenceReader]` / `[XlsxReader.cs:XlsxReader]` — Performs file I/O opening XLSX workbooks via ClosedXML `XLWorkbook`.
- `[XlsReader.cs:XlsReader.ReadWorkbook]` — Performs file I/O opening XLS workbooks via `ExcelReaderFactory.CreateReader`.
- `[CsvReader.cs:CsvReader..cctor]` / `[XlsReader.cs:XlsReader..cctor]` — Mutates process-wide encoding registration via `Encoding.RegisterProvider(CodePagesEncodingProvider.Instance)`.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj`
