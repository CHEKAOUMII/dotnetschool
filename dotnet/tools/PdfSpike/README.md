# PdfSpike

## Overview

Standalone architectural spike program validating QuestPDF rendering capabilities for Right-to-Left (RTL) Arabic typography, Moroccan educational letterheads, student demographic data cards, academic grades tables, and administrative certificates. Verifies custom IBM Plex Sans Arabic font registration, Tashkeel/diacritics rendering, bidirectional Unicode isolate handling, PDF generation, and 300 DPI PNG page rasterization.

## Interface

- `[Program.cs:Pencil2.Tools.PdfSpike.Program]` — Static entry point class.
- `[Program.cs:Program.Main]` — Entry point method configuring licensing, loading fonts, generating documents, and outputting PDF/PNG artifacts.
- `[Program.cs:Program.FindProjectDirectory]` — Directory resolution utility discovering project root containing `PdfSpike.csproj`.
- `[Program.cs:Program.CreateSpikeDocument]` — QuestPDF document construction factory returning configured A4 document layout.
- `[Program.cs:Program.ComposeLetterhead]` — Header layout composer rendering Moroccan kingdom and ministry letterhead.
- `[Program.cs:Program.ComposeStudentCard]` — Demographic block composer rendering student card metadata.
- `[Program.cs:Program.ComposeCertificateParagraph]` — Narrative block composer rendering Arabic administrative text with bidirectional isolates.
- `[Program.cs:Program.ComposeGradesTable]` — RTL table composer rendering subject rows, coefficients, exam marks, and summary council decisions.
- `[Program.cs:Program.ComposeSignatureBlock]` — Signature block composer rendering professor, council, and director stamp sections.
- `[Program.cs:Program.ComposeFooter]` — Footer composer rendering verification codes and page number indicators.

## Invariants

- `[Program.cs:Program.Main]` — Requires `QuestPDF.Settings.License = LicenseType.Community` before document generation.
- `[Program.cs:Program.Main]` — Requires `Fonts` directory containing `*.ttf` files in either the project directory or application base directory; throws `DirectoryNotFoundException` if absent.
- `[Program.cs:Program.CreateSpikeDocument]` — Document layout enforces RTL text direction (`DirectionFromRightToLeft()`, `ContentFromRightToLeft()`) using IBM Plex Sans Arabic font family on A4 page dimensions.
- `[Program.cs:Program.Main]` — External file lock tolerance: catches `IOException` when `arabic-spike.pdf` or `arabic-spike-page-1-300dpi.png` is locked by external viewing tools, logging a notice and retaining existing files.

## Side Effects

- `[Program.cs:Program.Main]` — Globally registers TrueType font files with QuestPDF `FontManager`.
- `[Program.cs:Program.Main]` — Creates `output` directory if absent, and writes generated PDF (`output/arabic-spike.pdf`) and PNG raster (`output/arabic-spike-page-1-300dpi.png`) to disk.
- `[Program.cs:Program.Main]` — Writes progress and output file byte sizes to standard output.

## Verification

- Run: `dotnet build dotnet/tools/PdfSpike/PdfSpike.csproj`
- Run: `dotnet run --project dotnet/tools/PdfSpike/PdfSpike.csproj`
