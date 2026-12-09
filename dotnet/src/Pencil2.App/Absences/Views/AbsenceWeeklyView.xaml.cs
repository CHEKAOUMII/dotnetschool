using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Pencil2.App.Absences.Documents;
using Pencil2.App.Common.Documents;
using Pencil2.Application.SettingsMin;

namespace Pencil2.App.Absences.Views;

public partial class AbsenceWeeklyView : UserControl
{
    private const double A4PortraitDipWidth = 794.0;
    private const double MinZoomFactor = 0.60;
    private const double MaxZoomFactor = 2.00;
    private const double ZoomStep = 0.15;

    private AbsenceWeeklyViewModel? _observedViewModel;
    private CancellationTokenSource? _renderCts;
    private int _renderGeneration;
    private bool _fitToWidth = true;
    private double _zoomFactor = 1.15;

    public AbsenceWeeklyView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Unloaded += OnUnloaded;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        DetachViewModel();
        if (e.NewValue is AbsenceWeeklyViewModel vm)
        {
            _observedViewModel = vm;
            _observedViewModel.PropertyChanged += OnViewModelPropertyChanged;
            RefreshPreviewPages();
        }
        else
        {
            SheetPagesHost.ItemsSource = null;
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => DetachViewModel();

    private void DetachViewModel()
    {
        _renderGeneration++;
        _renderCts?.Cancel();
        _renderCts?.Dispose();
        _renderCts = null;

        if (_observedViewModel is not null)
        {
            _observedViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _observedViewModel = null;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AbsenceWeeklyViewModel.CurrentSheet)
            or nameof(AbsenceWeeklyViewModel.Sheets)
            or nameof(AbsenceWeeklyViewModel.PreviewBranding))
        {
            RefreshPreviewPages();
        }
    }

    private void RefreshPreviewPages()
    {
        int generation = ++_renderGeneration;
        _renderCts?.Cancel();
        _renderCts?.Dispose();
        _renderCts = null;

        WeeklyAbsenceSheetData? sheet = _observedViewModel?.CurrentSheet;
        DocumentBrandingSnapshot? branding = _observedViewModel?.PreviewBranding;
        if (sheet is null || sheet.IsEmpty || System.Windows.Application.Current is null)
        {
            SheetPagesHost.ItemsSource = null;
            return;
        }

        PdfFontRegistry.EnsureRegistered();
        var cts = new CancellationTokenSource();
        _renderCts = cts;
        CancellationToken token = cts.Token;

        TaskScheduler uiScheduler = SynchronizationContext.Current is not null
            ? TaskScheduler.FromCurrentSynchronizationContext()
            : TaskScheduler.Default;

        Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                IReadOnlyList<byte[]> pngPages =
                    WeeklyAbsenceSheetPdfDocument.RenderPreviewPages(sheet, branding, dpi: 150);
                List<BitmapImage> images = new(pngPages.Count);
                foreach (byte[] png in pngPages)
                {
                    token.ThrowIfCancellationRequested();
                    using var stream = new MemoryStream(png, writable: false);
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.StreamSource = stream;
                    bitmap.EndInit();
                    bitmap.Freeze();
                    images.Add(bitmap);
                }

                return images;
            }, token)
            .ContinueWith(task =>
            {
                if (task.IsCanceled || generation != _renderGeneration)
                {
                    AggregateException? _ = task.Exception;
                    return;
                }

                if (task.IsFaulted)
                {
                    AggregateException? _ = task.Exception;
                    SheetPagesHost.ItemsSource = null;
                    return;
                }

                if (!Dispatcher.CheckAccess())
                {
                    Dispatcher.BeginInvoke(() => ApplyRenderedImages(generation, task.Result));
                    return;
                }

                ApplyRenderedImages(generation, task.Result);
            }, CancellationToken.None, TaskContinuationOptions.None, uiScheduler);
    }

    private void ApplyRenderedImages(int generation, List<BitmapImage> images)
    {
        if (generation != _renderGeneration)
        {
            return;
        }

        SheetPagesHost.ItemsSource = images;
        PreviewScrollViewer.ScrollToTop();
        ApplyZoom();
    }

    private void ZoomOut_Click(object sender, RoutedEventArgs e)
    {
        double current = _fitToWidth ? EffectiveFitZoomFactor() : _zoomFactor;
        _fitToWidth = false;
        _zoomFactor = Math.Clamp(current - ZoomStep, MinZoomFactor, MaxZoomFactor);
        ApplyZoom();
    }

    private void ZoomIn_Click(object sender, RoutedEventArgs e)
    {
        double current = _fitToWidth ? EffectiveFitZoomFactor() : _zoomFactor;
        _fitToWidth = false;
        _zoomFactor = Math.Clamp(current + ZoomStep, MinZoomFactor, MaxZoomFactor);
        ApplyZoom();
    }

    private void ZoomFit_Click(object sender, RoutedEventArgs e)
    {
        _fitToWidth = true;
        ApplyZoom();
    }

    private void PreviewScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_fitToWidth)
        {
            ApplyZoom();
        }
    }

    private double EffectiveFitZoomFactor()
    {
        double targetWidth = PreviewScrollViewer.ViewportWidth > 100
            ? Math.Clamp(PreviewScrollViewer.ViewportWidth - 48, 740, 1060)
            : 900;
        return Math.Clamp(targetWidth / A4PortraitDipWidth, MinZoomFactor, MaxZoomFactor);
    }

    private void ApplyZoom()
    {
        if (_fitToWidth)
        {
            double viewport = PreviewScrollViewer.ViewportWidth > 100
                ? PreviewScrollViewer.ViewportWidth - 48
                : 900;
            SheetPagesHost.Width = Math.Clamp(viewport, 740, 1060);
            ZoomLabel.Text = "ملاءمة";
        }
        else
        {
            SheetPagesHost.Width = Math.Round(A4PortraitDipWidth * _zoomFactor);
            ZoomLabel.Text = $"{Math.Round(_zoomFactor * 100)}%";
        }
    }
}
