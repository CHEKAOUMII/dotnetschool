using System.Windows.Documents;
using Pencil2.App.StudentProfile;
using Pencil2.App.Tests.TestSupport;
using Xunit;

namespace Pencil2.App.Tests.StudentProfile;

/// <summary>
/// Exercises the production printer adapter's dialog/submission boundary with
/// a fake native dialog. No printer hardware or real OS dialog is involved.
/// </summary>
[Collection(WpfUiCollectionDefinition.Name)]
public sealed class StudentProfilePrintAdapterTests
{
    private sealed class RecordingPrintDialog : IProfilePrintDialog
    {
        public string? DestinationValue { get; init; } = "Selected_Queue";
        public double Width { get; init; } = 640.0;
        public double Height { get; init; } = 900.0;
        public bool Confirmed { get; init; } = true;
        public Action? OnPrint { get; init; }
        public int ShowDialogCount { get; private set; }
        public int PrintCount { get; private set; }
        public string? PrintedDescription { get; private set; }

        public bool? ShowDialog()
        {
            ShowDialogCount++;
            return Confirmed;
        }

        public string? Destination => DestinationValue;

        public double PrintableAreaWidth => Width;

        public double PrintableAreaHeight => Height;

        public void PrintDocument(DocumentPaginator paginator, string description)
        {
            ArgumentNullException.ThrowIfNull(paginator);
            PrintCount++;
            PrintedDescription = description;
            OnPrint?.Invoke();
        }
    }

    [Fact]
    public void SubmissionUsesTheAcceptedDialogQueueAndSettingsInsteadOfAFreshDefault()
    {
        WpfTestApp.Run(() =>
        {
            // The first dialog is the selection the user accepted. A second
            // dialog would stand for the old defect: a fresh default queue and
            // settings silently replacing the user's choice at submission.
            FlowDocument document = new(new Paragraph(new Run("الملف التربوي")))
            {
                PageWidth = 100.0,
                PageHeight = 200.0,
            };
            double? widthAtPrint = null;
            double? heightAtPrint = null;
            RecordingPrintDialog accepted = new()
            {
                DestinationValue = "Selected_Queue",
                Width = 640.0,
                Height = 900.0,
                OnPrint = () =>
                {
                    widthAtPrint = document.PageWidth;
                    heightAtPrint = document.PageHeight;
                },
            };
            RecordingPrintDialog freshDefault = new()
            {
                DestinationValue = "Default_Queue",
                Width = 793.7,
                Height = 1122.5,
            };
            int created = 0;
            WpfProfilePrinterAdapter adapter = new(() =>
            {
                created++;
                return created == 1 ? accepted : freshDefault;
            });

            PrintDialogResult result = adapter.ShowPrintDialog();

            Assert.True(result.Confirmed);
            Assert.Equal("Selected_Queue", result.Destination);
            Assert.Equal(640.0, result.PrintableAreaWidth);
            Assert.Equal(900.0, result.PrintableAreaHeight);
            Assert.Same(accepted, result.AcceptedDialog);

            adapter.PrintDocument(document, "الملف التربوي للتلميذ", result);

            Assert.Equal(1, created);
            Assert.Equal(1, accepted.ShowDialogCount);
            Assert.Equal(1, accepted.PrintCount);
            Assert.Equal("الملف التربوي للتلميذ", accepted.PrintedDescription);
            Assert.Equal(640.0, widthAtPrint);
            Assert.Equal(900.0, heightAtPrint);
            Assert.Equal(0, freshDefault.ShowDialogCount);
            Assert.Equal(0, freshDefault.PrintCount);
            Assert.Equal(100.0, document.PageWidth);
            Assert.Equal(200.0, document.PageHeight);
        });
    }

    [Fact]
    public void SubmissionRefusesAResultWithoutTheAcceptedDialog()
    {
        WpfTestApp.Run(() =>
        {
            int created = 0;
            WpfProfilePrinterAdapter adapter = new(() =>
            {
                created++;
                return new RecordingPrintDialog();
            });
            FlowDocument document = new(new Paragraph(new Run("الملف التربوي")));

            InvalidOperationException failure = Assert.Throws<InvalidOperationException>(() =>
                adapter.PrintDocument(
                    document,
                    "الملف التربوي للتلميذ",
                    new PrintDialogResult(Confirmed: true, Destination: "Office_LaserJet")));

            Assert.Contains("No accepted print dialog", failure.Message, StringComparison.Ordinal);
            Assert.Equal(0, created);
        });
    }
}
