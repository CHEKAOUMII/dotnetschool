using System.Windows.Documents;
using Pencil2.App.Common.Documents;
using Pencil2.App.Grades.Documents;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Grades;
using Pencil2.Application.SettingsMin;
using Xunit;

namespace Pencil2.App.Tests.Grades;

public sealed class ExamPaperTrackingPdfDocumentTests
{
    [Fact]
    public void SnapshotAndPdfCaptureFilteredAndPendingScopesWithDynamicColumns()
    {
        var pendingRow = new ExamPaperTrackingRow(
            RowKey: "A:1:1AC-1:MATH",
            AssignmentId: 1,
            TeacherId: 1,
            TeacherName: "الأستاذ أحمد",
            SubjectCode: "MATH",
            SubjectLabel: "الرياضيات",
            Section: "1AC-1",
            LevelCode: "1AC",
            LevelLabel: "الأولى إعدادي",
            ExpectedExamCount: 5,
            HasMissingData: false,
            MissingDataReason: null,
            IsOrphanedHistorical: false,
            RowExpectedCount: 5,
            RowReceivedCount: 1,
            RowPendingCount: 4,
            Cells:
            [
                Cell(1, ExamPaperCellStatus.Received, ExamPaperTrackingService.StatusReceivedLabel),
                Cell(2, ExamPaperCellStatus.Pending, ExamPaperTrackingService.StatusPendingLabel),
                Cell(3, ExamPaperCellStatus.Pending, ExamPaperTrackingService.StatusPendingLabel),
                Cell(4, ExamPaperCellStatus.Pending, ExamPaperTrackingService.StatusPendingLabel),
                Cell(5, ExamPaperCellStatus.Pending, ExamPaperTrackingService.StatusPendingLabel),
            ]);

        var doneRow = new ExamPaperTrackingRow(
            RowKey: "A:2:1AC-2:AR",
            AssignmentId: 2,
            TeacherId: 2,
            TeacherName: "الأستاذة سلمى",
            SubjectCode: "AR",
            SubjectLabel: "اللغة العربية",
            Section: "1AC-2",
            LevelCode: "1AC",
            LevelLabel: "الأولى إعدادي",
            ExpectedExamCount: 2,
            HasMissingData: false,
            MissingDataReason: null,
            IsOrphanedHistorical: false,
            RowExpectedCount: 2,
            RowReceivedCount: 2,
            RowPendingCount: 0,
            Cells:
            [
                Cell(1, ExamPaperCellStatus.Received, ExamPaperTrackingService.StatusReceivedLabel),
                Cell(2, ExamPaperCellStatus.Received, ExamPaperTrackingService.StatusReceivedLabel),
                Cell(3, ExamPaperCellStatus.NotRequired, ExamPaperTrackingService.StatusNotRequiredLabel),
                Cell(4, ExamPaperCellStatus.NotRequired, ExamPaperTrackingService.StatusNotRequiredLabel),
                Cell(5, ExamPaperCellStatus.NotRequired, ExamPaperTrackingService.StatusNotRequiredLabel),
            ]);

        ExamPaperTrackingDocumentSnapshot pendingOnly = ExamPaperTrackingDocumentSnapshot.Capture(
            new ExamPaperTrackingDocumentSelection
            {
                DocumentSchoolYear = "2026/2027",
                CycleCode = "secondary_collegial",
                CycleLabel = "الثانوي الإعدادي",
                Semester = "2",
                FilterContext = "القسم: الكل — الأستاذ: الكل",
                ReportMode = ExamPaperTrackingReportMode.PendingOnly,
                MaxExamColumns = 5,
                Kpis = ExamPaperTrackingService.ComputeKpis([pendingRow, doneRow]),
                Rows = [pendingRow, doneRow],
            },
            DateTimeOffset.UnixEpoch,
            showSeal: true,
            branding: new DocumentBrandingSnapshot
            {
                SchoolName = "إعدادية الاختبار",
                DocumentSchoolYear = "2026/2027",
                SealBytes = [1, 2, 3],
            });

        Assert.Single(pendingOnly.Rows);
        Assert.Equal(5, pendingOnly.Kpis.ExpectedCount);
        Assert.Equal(4, pendingOnly.Kpis.PendingCount);
        Assert.Equal(5, pendingOnly.MaxExamColumns);
        Assert.Equal("الدورة الثانية", pendingOnly.SemesterLabel);

        ExamPaperTrackingPdfDocument pdf = pendingOnly.ToPdfDocument();
        Assert.Equal("2026/2027", pdf.Metadata.SchoolYear);
        Assert.True(pdf.Metadata.ShowSeal);
        ISealToggleablePdfDocument unsealed = pdf.WithSeal(false);
        Assert.False(unsealed.Metadata.ShowSeal);

        WpfTestApp.Run(() =>
        {
            FlowDocument flow = FlowDocumentExamPaperTrackingPrintService.BuildDocument(pendingOnly);
            Assert.Equal(System.Windows.FlowDirection.RightToLeft, flow.FlowDirection);
            Assert.NotEmpty(flow.Blocks);
        });
    }

    [Fact]
    public void EmptySnapshotThrowsOnPdfCreation()
    {
        ExamPaperTrackingDocumentSnapshot empty = ExamPaperTrackingDocumentSnapshot.Capture(
            new ExamPaperTrackingDocumentSelection
            {
                DocumentSchoolYear = "2026/2027",
                CycleCode = "secondary_collegial",
                CycleLabel = "الثانوي الإعدادي",
                Semester = "1",
                FilterContext = "القسم: الكل",
                ReportMode = ExamPaperTrackingReportMode.FilteredAll,
                MaxExamColumns = 4,
                Kpis = new ExamPaperTrackingKpis(0, 0, 0, 0, 0, 0),
                Rows = [],
            },
            DateTimeOffset.UnixEpoch,
            showSeal: false);

        Assert.Throws<ArgumentException>(() => empty.ToPdfDocument());
    }

    private static ExamPaperCell Cell(int examNumber, ExamPaperCellStatus status, string text) =>
        new(examNumber, status, text, null, null, null, null, null, null, null, null, null, null, false, null, []);
}
