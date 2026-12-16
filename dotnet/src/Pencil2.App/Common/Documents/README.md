# Common.Documents

## Overview

Provides shared document output, PDF preview, institutional branding, FlowDocument printing, and atomic PDF save infrastructure for `Pencil2.App` (`Pencil2.App.Common.Documents`). Manages single-instance WebView2-backed PDF preview admission, QuestPDF font registration and theme composition, isolated browser profile leases, and staged PDF saving with durable cleanup journaling.

## Interface

- `[DocumentOutputContracts.cs:PreviewAdmission]` — `public enum PreviewAdmission` (`Accepted`, `AlreadyOpen`, `Closing`, `Cancelled`).
- `[DocumentOutputContracts.cs:DocumentPreviewFeedback]` — `public static class DocumentPreviewFeedback` exposing `ClosingMessage` and `NotifyIfClosing(...)` for one normalized warning and optional inline status.
- `[DocumentOutputContracts.cs:PdfDocumentMetadata]` — `public sealed record PdfDocumentMetadata` (`Kind`, `Title`, `SchoolYear`, `Context`, `CapturedAt`, `SuggestedFileName`, `Cycle`, `IsDraft`, `RowCount`, `Branding`, `ShowSeal`).
- `[DocumentOutputContracts.cs:ISealToggleablePdfDocument]` — `public interface ISealToggleablePdfDocument : IDocument` exposing `Metadata`, `CanToggleSeal`, and `WithSeal(bool showSeal)`.
- `[DocumentOutputContracts.cs:PdfInputSize]` — `public readonly record struct PdfInputSize(int Items, int TextCharacters)`.
- `[DocumentOutputContracts.cs:PdfPreviewRequest]` — `public sealed record PdfPreviewRequest(PdfDocumentMetadata Metadata, IDocument Document, PdfInputSize InputSize)`.
- `[DocumentOutputContracts.cs:IDocumentOutputService]` — `public interface IDocumentOutputService` exposing `TryOpenPreviewAsync(PdfPreviewRequest, CancellationToken)` and `CloseAsync()`.
- `[IDocumentPreviewPresentation.cs:IDocumentPreviewPresentation]` — `public interface IDocumentPreviewPresentation : INotifyPropertyChanged` exposing `ActivePreview`, `IsPreviewVisible`, and `BeginClose()`.
- `[DocumentOutputService.cs:DocumentOutputService]` — `public sealed class DocumentOutputService : ObservableObject, IDocumentOutputService, IDocumentPreviewPresentation, IDisposable` managing single-preview admission, session ownership tracking, and staging/profile cleanup (`MaxPdfBytes = 64 * 1024 * 1024`, `MaxInputItems = 2000`, `MaxInputCharacters = 400_000`).
- `[DocumentOutputLimitException.cs:DocumentOutputLimitException]` — `internal sealed class DocumentOutputLimitException : UserFacingException` with `Code => "DocumentOutput.TooLarge"`.
- `[DocumentSnapshotFactory.cs:DocumentOutputTarget]` — `public enum DocumentOutputTarget` (`Print`, `Pdf`).
- `[DocumentSnapshotFactory.cs:IDocumentOutputSnapshot]` — `public interface IDocumentOutputSnapshot` exposing `DocumentSchoolYear`, `ShowSeal`, `RowCount`, `InputSize`, and `Branding`.
- `[DocumentSnapshotFactory.cs:DocumentSnapshotPreparation<TSnapshot>]` — `public sealed record DocumentSnapshotPreparation<TSnapshot>` configuring `ResolveSelectionAsync`, `CaptureSelection`, `IdentityStore`, `AttachBranding`, `AllowEmpty`, and `OnEmpty`.
- `[DocumentSnapshotFactory.cs:DocumentSnapshotFactory]` — `public static class DocumentSnapshotFactory` exposing `PrepareAsync<TSnapshot>(DocumentOutputTarget, DocumentSnapshotPreparation<TSnapshot>, CancellationToken)`.
- `[DirectorLicenseDocumentGate.cs:DirectorLicenseDocumentGate]` — `public sealed class DirectorLicenseDocumentGate` plus `IDirectorLicenseDocumentVerifier` / `PilotSessionDirectorLicenseVerifier`: opt-in (`ServerPilot:DirectorLicensingEnabled`, default false) fresh connected verification before display/print/export delivery and opaque SHA-256 temp-scope hashing per school/user/access-generation; disabled preserves legacy local-pin semantics exactly.
- `[FlowDocumentBrandingBuilder.cs:FlowDocumentBrandingBuilder]` — `public static class FlowDocumentBrandingBuilder` exposing `LetterheadBlockTag`, `ApprovalFooterBlockTag`, `AddLetterhead(...)`, `AddApprovalFooter(...)`, `BuildPreviewDocument(...)`, and `TryDecodeFrozenBitmap(...)` overloads.
- `[FlowDocumentPrintHelper.cs:FlowDocumentPrintHelper]` — `internal static class FlowDocumentPrintHelper` exposing `ResolveDocumentFont()`, `ResolveBrandingAsync(...)`, `PrintWithDialog(...)`, and `ApplyPrintableAreaAndPrint(...)`.
- `[PdfDocumentTheme.cs:PdfDocumentTheme]` — `public static class PdfDocumentTheme` exposing `ArabicFontFamily`, `WarningSymbolSvg`, `PortraitPage(...)`, `LandscapePage(...)`, `TableCell(...)`, `TableHeader(...)`, and `ComposeApprovalFooter(...)`.
- `[PdfPreviewView.xaml.cs:PdfPreviewView]` — `public partial class PdfPreviewView : UserControl, IDisposable` hosting the WebView2 PDF preview, optional seal toggle, save button, and retry flow (`[PdfPreviewView.xaml:PdfPreviewView]`).
- `[PdfViewerHost.cs:PdfViewerHost]` — `internal sealed class PdfViewerHost` wrapping `WebView2` initialization, single-URL in-memory PDF serving, and browser exit verification.
- `[PdfFontRegistry.cs:PdfFontRegistry]` — `internal static class PdfFontRegistry` exposing `EnsureRegistered()`.
- `[PdfRangeResponse.cs:PdfRangeResponse]` — `internal readonly record struct PdfRangeResponse` exposing `Describe(string? header, long length)`.
- `[PdfSaveWriter.cs:PdfSaveWriter]` — `internal static class PdfSaveWriter` exposing `Save(...)`, alongside `DestinationPolicy`, `SaveStatus`, `SaveFailure`, `SaveDestination`, `CommitBoundaryProbe`, `SaveResult`, and `PendingStageCleanup`.
- `[RetainedPdf.cs:RetainedPdf]` — `internal sealed class RetainedPdf(byte[] bytes)` exposing `Length` and read-only `Open(...)` stream slices.
- `[BrowserProfileLease.cs:BrowserProfileLease]` — `internal sealed class BrowserProfileLease` managing per-session WebView2 user-data directories under `LocalRoot` (`%LocalApplicationData%\Pencil2\DocumentPreview`) and orphaned profile cleanup.
- `[StagingCleanupJournal.cs:StagingCleanupJournal]` — `internal static class StagingCleanupJournal` exposing `Remember(PendingStageCleanup)` and `RetryPending()`.

## Invariants

- `[DocumentOutputContracts.cs:PdfPreviewRequest]` — Submitted `Document` instances must hold copied snapshot values only and must not retain a source page, page cancellation token, or live query callback.
- `[DocumentOutputService.cs:DocumentOutputService.TryOpenPreviewAsync]` — Requires `System.Windows.Application.Current` and `MainWindow`, marshals onto the application `Dispatcher`, admits at most one active `PdfPreviewView` at a time (returning `AlreadyOpen` or `Closing` when one is active, or `Cancelled` if cancelled), and rejects inputs exceeding `MaxInputItems` (2000) or `MaxInputCharacters` (400,000) with `DocumentOutputLimitException`.
- `[DocumentOutputService.cs:DocumentOutputService.OwnerChanged]` — Closes any open preview when `SessionContext.Generation` changes from the generation recorded at admission.
- `[DocumentSnapshotFactory.cs:DocumentSnapshotFactory.PrepareAsync]` — Invokes `OnEmpty` and returns `null` for zero rows when `AllowEmpty` is false. For PDF output, it checks size limits before reading school identity. It stamps branding with `DocumentSchoolYear` and `ShowSeal`.
- `[DocumentOutputContracts.cs:DocumentPreviewFeedback.NotifyIfClosing]` — Handles only `PreviewAdmission.Closing`, updates the optional page-local status, and emits exactly one `MessageSeverity.Warning` toast through `IMessageService` or falls back once to `IUserPrompts.Toast`.
- `[FlowDocumentBrandingBuilder.cs:FlowDocumentBrandingBuilder]` — Builds letterhead and approval footer strictly with `BlockUIContainer` blocks (zero `Section` blocks) and freezes decoded `BitmapImage` instances on load.
- `[PdfPreviewView.xaml:PdfPreviewView]` — Root layout enforces `FlowDirection="RightToLeft"` while `CapturedTime` and `BrowserHost` use `FlowDirection="LeftToRight"`.
- `[PdfPreviewView.xaml.cs:PdfPreviewView]` — Rejects generated PDFs larger than `DocumentOutputService.MaxPdfBytes`, invalidates `_pdf` before regenerating when toggling seal visibility, disables browser print/save/download shortcuts, and saves only `.pdf` paths with explicit overwrite confirmation (`DestinationPolicy.ConfirmedReplacement`).
- `[PdfViewerHost.cs:PdfViewerHost]` — Serves only `GET` requests matching the ephemeral `https://preview.pencil2.invalid/<guid>/document.pdf` URL (404 for other URIs, 405 for non-GET, 503 after 128 responses), cancels navigation to any other URL, and waits for browser process exit before releasing the `BrowserProfileLease`.
- `[PdfRangeResponse.cs:PdfRangeResponse.Describe]` — Rejects multi-range headers and out-of-bounds byte ranges with HTTP 416 (`bytes */{length}`).
- `[PdfSaveWriter.cs:PdfSaveWriter.Save]` — Stages output to `.pdf-stage-<guid>` with `FileShare.None` and `Flush(true)` before committing via `File.Move(..., overwrite: false)` (`NewTarget`) or `File.Replace` (`ConfirmedReplacement`).
- `[BrowserProfileLease.cs:BrowserProfileLease]` / `[StagingCleanupJournal.cs:StagingCleanupJournal]` / `[PdfSaveWriter.cs:PendingStageCleanup]` — Cleanup operations reject reparse points (`FileAttributes.ReparsePoint`), validate GUID token names and root ownership under `LocalRoot`, and delete at most 20 pending entries per pass.
- `[PdfFontRegistry.cs:PdfFontRegistry.EnsureRegistered]` — Thread-safely registers QuestPDF `LicenseType.Community`, disables system fonts, and loads the 5 bundled Arabic fonts once under lock.

## Side Effects

- `[DocumentOutputService.cs:DocumentOutputService]` — Subscribes to `SessionContext.Changed`, constructs and shows `PdfPreviewView`, updates `ActivePreview`/`IsPreviewVisible`, logs warnings via Serilog on close timeout or cleanup deferral, and invokes `StagingCleanupJournal.RetryPending()` and `BrowserProfileLease.CleanupInactive()`.
- `[PdfFontRegistry.cs:PdfFontRegistry.EnsureRegistered]` — Creates `%LocalApplicationData%\Pencil2\DocumentPreview\engine`, sets global `QuestPDF.Settings`, and registers fonts into QuestPDF `FontManager`.
- `[BrowserProfileLease.cs:BrowserProfileLease]` / `[StagingCleanupJournal.cs:StagingCleanupJournal]` — Creates, locks (`lease`), writes (`owner.json`, `<token>.json`), and deletes profile/staging directories and files under `%LocalApplicationData%\Pencil2\DocumentPreview`.
- `[PdfViewerHost.cs:PdfViewerHost]` — Spawns a WebView2 browser process bound to `_profile.BrowserDataPath`, navigates to the virtual PDF URL, and allocates `RetainedPdf` stream slices.
- `[PdfPreviewView.xaml.cs:PdfPreviewView]` — Runs background QuestPDF generation (`Task.Run`), displays `SaveFileDialog` and `MessageBox` overwrite prompts, writes staged/final `.pdf` files via `PdfSaveWriter.Save`, and logs failures to Serilog.
- `[FlowDocumentPrintHelper.cs:FlowDocumentPrintHelper.PrintWithDialog]` — Opens a WPF `PrintDialog`, mutates `FlowDocument.PageWidth`/`PageHeight`, and submits the document paginator to the print queue.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
