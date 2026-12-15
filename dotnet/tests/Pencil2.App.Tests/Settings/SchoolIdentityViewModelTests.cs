using CommunityToolkit.Mvvm.Input;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Extensions.Time.Testing;
using Pencil2.App.Common.Documents;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Settings;
using Pencil2.App.Settings.Views;
using Pencil2.App.Students;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Xunit;

namespace Pencil2.App.Tests.Settings;

public sealed class SchoolIdentityViewModelTests
{
    private sealed class FakeSchoolIdentityStore : ISchoolIdentityStore
    {
        public SchoolIdentity Current { get; set; } = SchoolIdentity.Defaults;

        public Task<SchoolIdentity> GetAsync(CancellationToken ct = default) => Task.FromResult(Current);

        public Task SaveAsync(SchoolIdentity identity, CancellationToken ct = default)
        {
            Current = identity;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeActorProvider : IActorProvider
    {
        public ActorContext Current { get; set; }
        public FakeActorProvider(ActorContext current) => Current = current;
    }

    private sealed class FakeUserPrompts : IUserPrompts
    {
        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default) => Task.FromResult(true);
        public void Toast(string message, bool isError = false) { }
    }

    private sealed class LockedSchoolCodeIdentityService(FakeSchoolIdentityStore store)
        : ISchoolIdentityService, ISchoolIdentitySchoolCodeLock
    {
        public bool IsSchoolCodeReadOnly => true;
        public string? RegisteredSchoolCode => "CODE-B";

        public Task<SchoolIdentity> GetAsync(CancellationToken ct = default) => store.GetAsync(ct);

        public Task<SchoolIdentity> SaveAsync(SchoolIdentitySaveCommand command, CancellationToken ct = default)
        {
            store.Current = store.Current with
            {
                SchoolName = command.SchoolName,
                SchoolCode = command.SchoolCode,
            };
            return Task.FromResult(store.Current);
        }

        public Task<DocumentBrandingSnapshot> CaptureBrandingAsync(
            string? documentSchoolYear = null,
            bool showSeal = false,
            string? documentRef = null,
            CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class TrackingSchoolYearProvider : ISchoolYearProvider
    {
        public string? ActiveYear { get; set; } = "2024/2025";
        public event Action<string>? ActiveYearChanged;

        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult(ActiveYear);
        public Task<IReadOnlyList<string>> ListAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<string>>([]);

        public Task SetActiveAsync(string schoolYear, CancellationToken ct = default)
        {
            ActiveYear = schoolYear;
            ActiveYearChanged?.Invoke(schoolYear);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task AdminSavePreservesIdentityStoreYearAndDoesNotChangeSchoolYearProvider()
    {
        FakeSchoolIdentityStore store = new()
        {
            Current = SchoolIdentity.Defaults with { SchoolYear = "2024/2025" }
        };

        FakeActorProvider actor = new(new ActorContext(1, "college", new HashSet<string> { "directeur" }));
        FakeUserPrompts prompts = new();
        TrackingSchoolYearProvider yearProvider = new();

        string? changedYear = null;
        yearProvider.ActiveYearChanged += year => changedYear = year;

        SchoolIdentityViewModel vm = new(store, actor, prompts, new RecordingErrorSink(), yearProvider);
        await vm.LoadAsync();

        Assert.Equal("2024/2025", vm.SchoolYear);

        vm.SchoolName = "مدرسة جديدة";
        await vm.SaveAsync();

        Assert.Equal("2024/2025", store.Current.SchoolYear);
        Assert.Equal("2024/2025", yearProvider.ActiveYear);
        Assert.Null(changedYear);
    }

    [Fact]
    public async Task NonAdminSaveThrowsAuthorizationException()
    {
        FakeSchoolIdentityStore store = new();
        FakeActorProvider actor = new(new ActorContext(2, "college", new HashSet<string> { "teacher" }));
        FakeUserPrompts prompts = new();
        TrackingSchoolYearProvider yearProvider = new();

        SchoolIdentityViewModel vm = new(store, actor, prompts, new RecordingErrorSink(), yearProvider);
        await Assert.ThrowsAsync<AuthorizationException>(() => vm.SaveAsync());
    }

    [Fact]
    public async Task ActivationLoadsStoredValuesAndEnablesSave()
    {
        FakeSchoolIdentityStore store = new()
        {
            Current = SchoolIdentity.Defaults with { SchoolName = "مدرسة الاختبار", SchoolYear = "2024/2025" }
        };
        FakeActorProvider actor = new(new ActorContext(1, "college", new HashSet<string> { "directeur" }));
        SchoolIdentityViewModel vm = new(store, actor, new FakeUserPrompts(), new RecordingErrorSink(), new TrackingSchoolYearProvider());

        // C1: the page used to open empty with Save executable.
        Assert.False(vm.SaveCommand.CanExecute(null));

        await vm.ActivateAsync();

        Assert.True(vm.IsLoaded);
        Assert.Equal("مدرسة الاختبار", vm.SchoolName);
        Assert.Equal("2024/2025", vm.SchoolYear);
        Assert.False(vm.IsDirty);
        Assert.True(vm.SaveCommand.CanExecute(null));
    }

    [Fact]
    public async Task ExternalGuardianSeesReadOnlyIdentityAndSaveStaysDisabled()
    {
        FakeSchoolIdentityStore store = new()
        {
            Current = SchoolIdentity.Defaults with { SchoolName = "مدرسة", SchoolYear = "2024/2025" }
        };
        FakeActorProvider actor = new(new ActorContext(3, "college", new HashSet<string> { "external-guardian" }));
        SchoolIdentityViewModel vm = new(
            store, actor, new FakeUserPrompts(), new RecordingErrorSink(), new TrackingSchoolYearProvider());

        await vm.ActivateAsync();

        Assert.False(vm.CanWrite);
        Assert.True(vm.IsReadOnly);
        Assert.False(vm.SaveCommand.CanExecute(null));
        await Assert.ThrowsAsync<AuthorizationException>(() => vm.SaveAsync());
    }

    [Fact]
    public async Task PrincipalCanSaveSchoolIdentity()
    {
        FakeSchoolIdentityStore store = new()
        {
            Current = SchoolIdentity.Defaults with { SchoolName = "مدرسة", SchoolYear = "2024/2025" }
        };
        FakeActorProvider actor = new(new ActorContext(4, "college", new HashSet<string> { "directeur" }));
        SchoolIdentityViewModel vm = new(
            store, actor, new FakeUserPrompts(), new RecordingErrorSink(), new TrackingSchoolYearProvider());

        await vm.ActivateAsync();
        vm.SchoolName = "مدرسة جديدة";
        await vm.SaveAsync();

        Assert.True(vm.CanWrite);
        Assert.False(vm.IsReadOnly);
        Assert.Equal("مدرسة جديدة", store.Current.SchoolName);
    }

    [Fact]
    public async Task SavingAfterEditingOneFieldLeavesTheOtherFieldsUnchanged()
    {
        SchoolIdentity stored = SchoolIdentity.Defaults with
        {
            Country = "المغرب",
            Ministry = "التربية الوطنية",
            Academy = "أكاديمية جهة",
            Directorate = "المديرية الإقليمية",
            SchoolName = "ثانوية",
            SchoolCode = "X1",
            DirectorName = "المدير",
            DirectorTitle = "مدير",
            City = "الرباط",
            Commune = "أكدال",
            SchoolYear = "2024/2025",
            FooterText = "تذييل",
        };
        FakeSchoolIdentityStore store = new() { Current = stored };
        FakeActorProvider actor = new(new ActorContext(1, "college", new HashSet<string> { "directeur" }));
        SchoolIdentityViewModel vm = new(store, actor, new FakeUserPrompts(), new RecordingErrorSink(), new TrackingSchoolYearProvider());
        await vm.ActivateAsync();

        vm.SchoolName = "ثانوية جديدة";
        await vm.SaveAsync();

        Assert.Equal("ثانوية جديدة", store.Current.SchoolName);
        Assert.Equal("المغرب", store.Current.Country);
        Assert.Equal("التربية الوطنية", store.Current.Ministry);
        Assert.Equal("أكاديمية جهة", store.Current.Academy);
        Assert.Equal("المديرية الإقليمية", store.Current.Directorate);
        Assert.Equal("X1", store.Current.SchoolCode);
        Assert.Equal("المدير", store.Current.DirectorName);
        Assert.Equal("مدير", store.Current.DirectorTitle);
        Assert.Equal("الرباط", store.Current.City);
        Assert.Equal("أكدال", store.Current.Commune);
        Assert.Equal("تذييل", store.Current.FooterText);
    }

    [Theory]
    [InlineData("2024/2025")]
    [InlineData("2027/2028")]
    [InlineData("")]
    [InlineData(" ")]
    public async Task SavingIdentityPreservesLatestStoredSchoolYearAndNeverChangesSessionYear(string storedYear)
    {
        FakeSchoolIdentityStore store = new()
        {
            Current = SchoolIdentity.Defaults with { SchoolYear = "2024/2025" }
        };
        FakeActorProvider actor = new(new ActorContext(1, "college", new HashSet<string> { "directeur" }));
        FakeUserPrompts prompts = new();
        TrackingSchoolYearProvider yearProvider = new() { ActiveYear = "2026/2027" };

        SchoolIdentityViewModel vm = new(store, actor, prompts, new RecordingErrorSink(), yearProvider);
        await vm.LoadAsync();

        Assert.Equal("2024/2025", vm.SchoolYear);
        vm.SchoolName = "مدرسة السلام";
        store.Current = store.Current with { SchoolYear = storedYear };
        await vm.SaveAsync();

        Assert.Equal(storedYear, store.Current.SchoolYear);
        Assert.Equal("2026/2027", yearProvider.ActiveYear);
    }

    [Fact]
    public async Task RegisteredSchoolCodeLocksFieldWhileUnrelatedEditsStillSave()
    {
        FakeSchoolIdentityStore store = new()
        {
            Current = SchoolIdentity.Defaults with
            {
                SchoolName = "مدرسة",
                SchoolCode = "CODE-B",
                SchoolYear = "2024/2025",
            },
        };
        FakeActorProvider actor = new(new ActorContext(1, "college", new HashSet<string> { "directeur" }));
        SchoolIdentityViewModel vm = new(
            store, actor, new FakeUserPrompts(), new RecordingErrorSink(), new TrackingSchoolYearProvider(),
            new LockedSchoolCodeIdentityService(store));

        await vm.ActivateAsync();

        Assert.True(vm.IsSchoolCodeReadOnly);
        Assert.True(vm.IsSchoolCodeFieldReadOnly);
        Assert.Contains("سجل المنصة", vm.SchoolCodeHint, StringComparison.Ordinal);

        vm.SchoolCode = "CODE-A";
        Assert.Equal("CODE-B", vm.SchoolCode);
        vm.SchoolCode = string.Empty;
        Assert.Equal("CODE-B", vm.SchoolCode);

        vm.SchoolName = "مدرسة محدثة";
        await vm.SaveAsync();

        Assert.Equal("مدرسة محدثة", store.Current.SchoolName);
        Assert.Equal("CODE-B", store.Current.SchoolCode);
    }

    [Fact]
    public async Task SingleSchoolCodeStaysEditableWithoutLockState()
    {
        FakeSchoolIdentityStore store = new()
        {
            Current = SchoolIdentity.Defaults with { SchoolCode = "OLD-1", SchoolYear = "2024/2025" },
        };
        FakeActorProvider actor = new(new ActorContext(1, "college", new HashSet<string> { "directeur" }));
        SchoolIdentityViewModel vm = new(
            store, actor, new FakeUserPrompts(), new RecordingErrorSink(), new TrackingSchoolYearProvider());

        await vm.ActivateAsync();

        Assert.False(vm.IsSchoolCodeReadOnly);
        Assert.False(vm.IsSchoolCodeFieldReadOnly);
        vm.SchoolCode = "NEW-9";
        Assert.Equal("NEW-9", vm.SchoolCode);
        await vm.SaveAsync();
        Assert.Equal("NEW-9", store.Current.SchoolCode);
    }
}

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class SchoolIdentityImageAndPreviewTests
{
    private sealed class FakeSchoolIdentityStore : ISchoolIdentityStore
    {
        public SchoolIdentity Current { get; set; } = SchoolIdentity.Defaults;
        public int SaveCount { get; private set; }
        public Exception? ThrowOnSave { get; set; }

        public Task<SchoolIdentity> GetAsync(CancellationToken ct = default) => Task.FromResult(Current);

        public Task SaveAsync(SchoolIdentity identity, CancellationToken ct = default)
        {
            if (ThrowOnSave is not null)
            {
                throw ThrowOnSave;
            }

            Current = identity;
            SaveCount++;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeActorProvider(ActorContext current) : IActorProvider
    {
        public ActorContext Current { get; } = current;
    }

    private sealed class FakeUserPrompts : IUserPrompts
    {
        public List<(string Message, bool IsError)> Toasts { get; } = [];
        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default) => Task.FromResult(true);
        public void Toast(string message, bool isError = false) => Toasts.Add((message, isError));
    }

    private sealed class LockedSchoolCodeIdentityService(FakeSchoolIdentityStore store)
        : ISchoolIdentityService, ISchoolIdentitySchoolCodeLock
    {
        public bool IsSchoolCodeReadOnly => true;
        public string? RegisteredSchoolCode => "CODE-B";

        public Task<SchoolIdentity> GetAsync(CancellationToken ct = default) => store.GetAsync(ct);

        public Task<SchoolIdentity> SaveAsync(SchoolIdentitySaveCommand command, CancellationToken ct = default)
        {
            store.Current = store.Current with
            {
                SchoolName = command.SchoolName,
                SchoolCode = command.SchoolCode,
            };
            return Task.FromResult(store.Current);
        }

        public Task<DocumentBrandingSnapshot> CaptureBrandingAsync(
            string? documentSchoolYear = null,
            bool showSeal = false,
            string? documentRef = null,
            CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class FakeImagePicker : ISchoolIdentityImagePicker
    {
        public Func<(byte[]? Bytes, string? Error)>? NextPick { get; set; }

        public byte[]? PickImageBytes(out string? errorMessage)
        {
            if (NextPick is null)
            {
                errorMessage = null;
                return null;
            }

            (byte[]? bytes, string? error) = NextPick();
            errorMessage = error;
            return bytes;
        }
    }

    [Fact]
    public void WpfImageNormalizerConvertsJpegPreservingAspectRatioAndPreservesPngTransparency()
    {
        WpfTestApp.Run(() =>
        {
            var normalizer = new WpfSchoolIdentityImageNormalizer();

            byte[] jpeg = CreateJpegBytes(80, 40);
            SchoolIdentityImageResult jpegResult = normalizer.ValidateAndNormalizeToPng(jpeg);
            Assert.True(jpegResult.Succeeded);
            Assert.Equal(80, jpegResult.Width);
            Assert.Equal(40, jpegResult.Height);
            Assert.Equal("PNG", SchoolIdentityImageInspector.Inspect(jpegResult.PngBytes).Format);

            byte[] transparentPng = CreateTransparentPngBytes(32, 24);
            SchoolIdentityImageResult pngResult = normalizer.ValidateAndNormalizeToPng(transparentPng);
            Assert.True(pngResult.Succeeded);
            Assert.Equal(32, pngResult.Width);
            Assert.Equal(24, pngResult.Height);

            using var decodedStream = new MemoryStream(pngResult.PngBytes, writable: false);
            BitmapFrame frame = BitmapDecoder.Create(
                decodedStream,
                BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.PreservePixelFormat,
                BitmapCacheOption.OnLoad).Frames[0];
            var bgra = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
            byte[] pixels = new byte[bgra.PixelWidth * bgra.PixelHeight * 4];
            bgra.CopyPixels(pixels, bgra.PixelWidth * 4, 0);
            // Corner pixel (0,0) has alpha 0, center pixel (16,12) has non-zero alpha.
            Assert.Equal(0, pixels[3]);
            int centerOffset = ((12 * 32) + 16) * 4;
            Assert.Equal(180, pixels[centerOffset + 3]);
        });
    }

    [Fact]
    public void WpfImageNormalizerRejectsCorruptOrOversizedDataWithoutThrowing()
    {
        WpfTestApp.Run(() =>
        {
            var normalizer = new WpfSchoolIdentityImageNormalizer();

            byte[] fakePng = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0xFF, 0xFF, 0x00];
            SchoolIdentityImageResult corrupt = normalizer.ValidateAndNormalizeToPng(fakePng);
            Assert.False(corrupt.Succeeded);
            Assert.False(string.IsNullOrWhiteSpace(corrupt.ErrorMessage));

            byte[] oversized = new byte[SchoolIdentityImageInspector.MaxFileBytes + 1];
            SchoolIdentityImageResult tooBig = normalizer.ValidateAndNormalizeToPng(oversized);
            Assert.False(tooBig.Succeeded);
            Assert.False(string.IsNullOrWhiteSpace(tooBig.ErrorMessage));
        });
    }

    [Fact]
    public async Task SlidersResizeTheImageCardsAndSaveTheThreeIndependentScales()
    {
        string png = Convert.ToBase64String(WpfTestApp.Run(() => CreateTransparentPngBytes(36, 36)));
        var store = new FakeSchoolIdentityStore
        {
            Current = SchoolIdentity.Defaults with
            {
                SchoolName = "ثانوية الفارابي",
                MinistryLogoBase64 = png,
                LogoBase64 = png,
                SealBase64 = png,
            },
        };
        var actor = new FakeActorProvider(new ActorContext(1, "college", new HashSet<string> { "directeur" }));

        await WpfTestApp.Run(async () =>
        {
            using var vm = new SchoolIdentityViewModel(store, actor, new FakeUserPrompts(), new RecordingErrorSink());
            await vm.LoadAsync();
            var view = new SchoolIdentityView { DataContext = vm };
            var bounds = new Size(1500, 900);
            ArrangeView();

            SetSlider("حجم شعار الوزارة", 400);
            SetSlider("حجم شعار المؤسسة", 225);
            SetSlider("حجم طابع المؤسسة", 180);
            Assert.Equal(400, vm.MinistryLogoScale);
            Assert.Equal(225, vm.LogoScale);
            Assert.Equal(180, vm.SealScale);
            ArrangeView();

            Assert.Equal(320, CardImage("معاينة شعار الوزارة").ActualWidth, 0);
            Assert.Equal(180, CardImage("معاينة شعار المؤسسة").ActualWidth, 0);
            Assert.Equal(130, CardImage("معاينة طابع المؤسسة").ActualWidth, 0);
            Assert.Equal(100, store.Current.MinistryLogoScale);
            Assert.Equal(100, store.Current.LogoScale);
            Assert.Equal(100, store.Current.SealScale);

            await vm.SaveAsync();
            var branding = DocumentBrandingSnapshot.FromIdentity(await store.GetAsync());
            Assert.Equal(400, branding.MinistryLogoScale);
            Assert.Equal(225, branding.InstitutionLogoScale);
            Assert.Equal(180, branding.SealScale);

            await vm.LoadAsync();
            Assert.Equal(400, vm.MinistryLogoScale);
            Assert.Equal(225, vm.LogoScale);
            Assert.Equal(180, vm.SealScale);

            void ArrangeView()
            {
                view.Measure(bounds);
                view.Arrange(new Rect(bounds));
                view.UpdateLayout();
            }
            void SetSlider(string name, double value) => VisualElements<Slider>(view)
                .Single(slider => System.Windows.Automation.AutomationProperties.GetName(slider) == name)
                .SetCurrentValue(Slider.ValueProperty, value);
            Image CardImage(string name) => VisualElements<Image>(view)
                .Single(image => System.Windows.Automation.AutomationProperties.GetName(image) == name);
        });
    }

    private static IEnumerable<T> VisualElements<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T element)
        {
            yield return element;
        }
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            foreach (T child in VisualElements<T>(VisualTreeHelper.GetChild(root, index)))
            {
                yield return child;
            }
        }
    }

    [Fact]
    public async Task ChoosingCancelingFailingAndRemovingAssetsMaintainsDraftStateAndSavedIsolation()
    {
        byte[] ministryPng = WpfTestApp.Run(() => CreateTransparentPngBytes(36, 36));
        byte[] institutionJpeg = WpfTestApp.Run(() => CreateJpegBytes(60, 30));
        byte[] sealPng = WpfTestApp.Run(() => CreateTransparentPngBytes(44, 44));
        string savedInstitutionBase64 = Convert.ToBase64String(WpfTestApp.Run(() => CreateTransparentPngBytes(20, 20)));

        var store = new FakeSchoolIdentityStore
        {
            Current = SchoolIdentity.Defaults with
            {
                SchoolName = "ثانوية الفارابي",
                SchoolYear = "2025/2026",
                LogoBase64 = savedInstitutionBase64,
                LogoScale = 110,
            }
        };
        var picker = new FakeImagePicker();
        var normalizer = new WpfSchoolIdentityImageNormalizer();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 3, 10, 10, 0, 0, TimeSpan.Zero));
        var actor = new FakeActorProvider(new ActorContext(1, "college", new HashSet<string> { "directeur" }));

        await WpfTestApp.Run(async () =>
        {
            var vm = new SchoolIdentityViewModel(
                store, actor, new FakeUserPrompts(), new RecordingErrorSink(),
                imagePicker: picker, imageNormalizer: normalizer, clock: clock);

            await vm.LoadAsync();
            Assert.False(vm.IsDirty);
            Assert.True(vm.HasLogo);
            Assert.False(vm.HasMinistryLogo);
            Assert.False(vm.HasSeal);
            Assert.Equal(1, CountFlowDocumentImages(vm.PreviewDocument));

            // 1. User cancels file dialog -> no error, not dirty, saved state intact
            picker.NextPick = () => (null, null);
            vm.ChooseMinistryLogoCommand.Execute(null);
            Assert.False(vm.IsDirty);
            Assert.Null(vm.MinistryLogoError);
            Assert.False(vm.HasMinistryLogo);

            // 2. Corrupt upload fails clearly and never overwrites saved institution logo
            picker.NextPick = () => (new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2 }, null);
            vm.ChooseLogoCommand.Execute(null);
            Assert.False(string.IsNullOrWhiteSpace(vm.LogoError));
            Assert.Equal(savedInstitutionBase64, vm.LogoBase64);
            Assert.Equal(savedInstitutionBase64, store.Current.LogoBase64);

            // 3. Valid uploads across all 3 independent slots update unsaved preview immediately
            picker.NextPick = () => (ministryPng, null);
            vm.ChooseMinistryLogoCommand.Execute(null);
            picker.NextPick = () => (institutionJpeg, null);
            vm.ChooseLogoCommand.Execute(null);
            picker.NextPick = () => (sealPng, null);
            vm.ChooseSealCommand.Execute(null);

            Assert.True(vm.IsDirty);
            Assert.True(vm.HasMinistryLogo);
            Assert.True(vm.HasLogo);
            Assert.True(vm.HasSeal);
            Assert.Null(vm.MinistryLogoError);
            Assert.Null(vm.LogoError);
            Assert.Null(vm.SealError);

            // Before SaveAsync, store retains previous value
            Assert.Equal(savedInstitutionBase64, store.Current.LogoBase64);
            // Preview reflects unsaved ministry + institution logo immediately, seal hidden while ShowSealInPreview == false
            Assert.Equal(2, CountFlowDocumentImages(vm.PreviewDocument));

            // Toggle seal preview ON -> live preview now shows ministry + institution + seal
            vm.ShowSealInPreview = true;
            Assert.Equal(3, CountFlowDocumentImages(vm.PreviewDocument));

            // Adjust scales and reset individually
            vm.MinistryLogoScale = 180;
            vm.SealScale = 220;
            Assert.True(vm.ResetMinistryLogoScaleCommand.CanExecute(null));
            vm.ResetMinistryLogoScaleCommand.Execute(null);
            Assert.Equal(SchoolIdentity.DefaultScale, vm.MinistryLogoScale);

            // Remove seal removes only seal
            vm.RemoveSealCommand.Execute(null);
            Assert.False(vm.HasSeal);
            Assert.True(vm.HasMinistryLogo);
            Assert.True(vm.HasLogo);
            Assert.Equal(2, CountFlowDocumentImages(vm.PreviewDocument));

            // Save persists normalized assets & clears dirty state
            await vm.SaveAsync();
            Assert.False(vm.IsDirty);
            Assert.Equal(1, store.SaveCount);
            Assert.False(string.IsNullOrEmpty(store.Current.MinistryLogoBase64));
            Assert.False(string.IsNullOrEmpty(store.Current.LogoBase64));
            Assert.True(string.IsNullOrEmpty(store.Current.SealBase64));
            Assert.Equal(SchoolIdentity.DefaultScale, store.Current.MinistryLogoScale);
        });
    }

    [Fact]
    public async Task ReadOnlyActorCannotChooseRemoveResetOrSaveAssets()
    {
        byte[] validPng = WpfTestApp.Run(() => CreateTransparentPngBytes(24, 24));
        string validBase64 = Convert.ToBase64String(validPng);
        var store = new FakeSchoolIdentityStore
        {
            Current = SchoolIdentity.Defaults with
            {
                MinistryLogoBase64 = validBase64,
                MinistryLogoScale = 140,
                LogoBase64 = validBase64,
                SealBase64 = validBase64,
            }
        };
        var actor = new FakeActorProvider(new ActorContext(2, "college", new HashSet<string> { "teacher" }));

        await WpfTestApp.Run(async () =>
        {
            var vm = new SchoolIdentityViewModel(store, actor, new FakeUserPrompts(), new RecordingErrorSink());
            await vm.ActivateAsync();

            Assert.True(vm.IsReadOnly);
            Assert.False(vm.ChooseMinistryLogoCommand.CanExecute(null));
            Assert.False(vm.RemoveMinistryLogoCommand.CanExecute(null));
            Assert.False(vm.ResetMinistryLogoScaleCommand.CanExecute(null));
            Assert.False(vm.ChooseSealCommand.CanExecute(null));
            Assert.False(vm.RemoveSealCommand.CanExecute(null));
            Assert.False(vm.ChooseLogoCommand.CanExecute(null));
            Assert.False(vm.RemoveLogoCommand.CanExecute(null));
            Assert.False(vm.SaveCommand.CanExecute(null));
        });
    }

    [Fact]
    public async Task RegisteredSchoolCodeRendersReadOnlyInViewWhileNameStaysEditable()
    {
        var store = new FakeSchoolIdentityStore
        {
            Current = SchoolIdentity.Defaults with
            {
                SchoolName = "مدرسة",
                SchoolCode = "CODE-B",
                SchoolYear = "2024/2025",
            },
        };
        var actor = new FakeActorProvider(new ActorContext(1, "college", new HashSet<string> { "directeur" }));

        await WpfTestApp.Run(async () =>
        {
            var vm = new SchoolIdentityViewModel(
                store, actor, new FakeUserPrompts(), new RecordingErrorSink(),
                identityService: new LockedSchoolCodeIdentityService(store));
            await vm.LoadAsync();
            var view = new SchoolIdentityView { DataContext = vm };
            var bounds = new Size(1500, 900);
            view.Measure(bounds);
            view.Arrange(new Rect(bounds));
            view.UpdateLayout();

            TextBox codeBox = VisualElements<TextBox>(view)
                .Single(box => System.Windows.Automation.AutomationProperties.GetName(box) == "رمز المؤسسة");
            Assert.True(codeBox.IsReadOnly);

            TextBox nameBox = VisualElements<TextBox>(view)
                .Single(box => System.Windows.Automation.AutomationProperties.GetName(box) == "اسم المؤسسة");
            Assert.False(nameBox.IsReadOnly);
        });
    }

    [Theory]
    [InlineData("not-base64")]
    [InlineData("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAAAAAAAAAAAABJRU5ErkJggg==")]
    public async Task EditingTextPreservesCorruptStoredImagesUntilExplicitRemoval(string corruptImage)
    {
        var store = new FakeSchoolIdentityStore
        {
            Current = SchoolIdentity.Defaults with { LogoBase64 = corruptImage },
        };
        var actor = new FakeActorProvider(new ActorContext(1, "college", new HashSet<string> { "directeur" }));
        await WpfTestApp.Run(async () =>
        {
            var vm = new SchoolIdentityViewModel(store, actor, new FakeUserPrompts(), new RecordingErrorSink());
            await vm.LoadAsync();
            Assert.NotNull(vm.LogoError);
            Assert.Null(vm.LogoPreview);
            vm.SchoolName = "المؤسسة المعدلة";
            await vm.SaveAsync();
            Assert.Equal("المؤسسة المعدلة", store.Current.SchoolName);
            Assert.Equal(corruptImage, store.Current.LogoBase64);
            Assert.NotNull(vm.LogoError);
            vm.RemoveLogoCommand.Execute(null);
            Assert.Equal(corruptImage, store.Current.LogoBase64);
            await vm.SaveAsync();
            Assert.Empty(store.Current.LogoBase64);
        });
    }

    [Fact]
    public async Task CompressedJpegWhosePngExceedsLimitRemainsSavableAndReloadable()
    {
        var actor = new FakeActorProvider(new ActorContext(1, "college", new HashSet<string> { "directeur" }));
        var store = new FakeSchoolIdentityStore();
        await WpfTestApp.Run(async () =>
        {
            const int width = 1600;
            const int height = 800;
            byte[] pixels = new byte[width * height * 3];
            new Random(42).NextBytes(pixels);
            BitmapSource source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Rgb24, null, pixels, width * 3);
            var encoder = new JpegBitmapEncoder { QualityLevel = 50 };
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            byte[] jpeg = stream.ToArray();
            Assert.True(jpeg.Length < SchoolIdentityImageInspector.MaxFileBytes);

            var vm = new SchoolIdentityViewModel(store, actor, new FakeUserPrompts(), new RecordingErrorSink());
            await vm.LoadAsync();
            Assert.True(vm.ApplyPickedImageBytes(SchoolIdentityImageSlot.MinistryLogo, jpeg));
            await vm.SaveAsync();
            Assert.Equal(1, store.SaveCount);
            Assert.True(SchoolIdentityImageInspector.TryDecodeBase64(store.Current.MinistryLogoBase64, out byte[] png));
            SchoolIdentityImageInspection inspected = SchoolIdentityImageInspector.Inspect(png);
            Assert.Equal("PNG", inspected.Format);
            Assert.InRange(inspected.Width / (double)inspected.Height, 1.99, 2.01);
            await vm.LoadAsync();
            Assert.NotNull(vm.MinistryLogoPreview);
            Assert.True(vm.DraftSnapshot.HasMinistryLogo);
        });
    }

    [Fact]
    public async Task SaveAsyncNotifiesScaleAndPreviewSizePropertiesAndHidesSchoolYearMutation()
    {
        var actor = new FakeActorProvider(new ActorContext(1, "college", new HashSet<string> { "directeur" }));
        var store = new FakeSchoolIdentityStore();
        await WpfTestApp.Run(async () =>
        {
            var vm = new SchoolIdentityViewModel(store, actor, new FakeUserPrompts(), new RecordingErrorSink());
            await vm.LoadAsync();

            List<string?> changed = [];
            vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

            await vm.SaveAsync();

            Assert.Contains(nameof(SchoolIdentityViewModel.MinistryLogoScale), changed);
            Assert.Contains(nameof(SchoolIdentityViewModel.MinistryLogoPreviewSize), changed);
            Assert.Contains(nameof(SchoolIdentityViewModel.SealScale), changed);
            Assert.Contains(nameof(SchoolIdentityViewModel.SealPreviewSize), changed);
            Assert.Contains(nameof(SchoolIdentityViewModel.LogoScale), changed);
            Assert.Contains(nameof(SchoolIdentityViewModel.LogoPreviewSize), changed);
            Assert.Null(typeof(SchoolIdentityViewModel).GetProperty("SchoolYearError"));
            Assert.True(typeof(SchoolIdentityViewModel).GetProperty(nameof(SchoolIdentityViewModel.SchoolYear))!.SetMethod?.IsPrivate);
        });
    }

    [Fact]
    public async Task LoadAsyncAndSaveAsyncDoNotReportCancellationToErrorSink()
    {
        var actor = new FakeActorProvider(new ActorContext(1, "college", new HashSet<string> { "directeur" }));
        var store = new CancelingSchoolIdentityStore();
        var errors = new RecordingErrorSink();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await WpfTestApp.Run(async () =>
        {
            var vm = new SchoolIdentityViewModel(store, actor, new FakeUserPrompts(), errors);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => vm.LoadAsync(cts.Token));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => vm.SaveAsync(cts.Token));

            Assert.Empty(errors.Reported);
        });
    }

    [Fact]
    public async Task UnsetSchoolNameShowsFallbackLabelSeparatesAdminNameAndSupportsActionsWithoutSavingPlaceholder()
    {
        var actor = new FakeActorProvider(new ActorContext(1, "collegial", new HashSet<string> { "directeur" }));
        var metadataService = new FakeMetadataIdentityService(
            SchoolIdentity.Defaults with
            {
                Country = "المملكة المغربية",
                Ministry = "وزارة التربية الوطنية",
                Academy = "الرباط",
                Directorate = "الرباط",
                SchoolName = string.Empty,
                SchoolCode = "55443A",
                IsSchoolNameProvisional = false,
            },
            administrativeName: "الثانوية الإدارية المرجعية");
        var nav = new RecordingNavigationService();

        await WpfTestApp.Run(async () =>
        {
            var vm = new SchoolIdentityViewModel(
                new FakeSchoolIdentityStore(),
                actor,
                new FakeUserPrompts(),
                new RecordingErrorSink(),
                identityService: metadataService,
                navigation: nav);

            await vm.LoadAsync();

            Assert.True(vm.IsSchoolNameUnset);
            Assert.Equal(SchoolIdentity.UnsetDisplayLabel, vm.SchoolNameDisplayLabel);
            Assert.Equal(string.Empty, vm.SchoolName);
            Assert.True(vm.HasAdministrativeName);
            Assert.Equal("الثانوية الإدارية المرجعية", vm.AdministrativeName);
            Assert.Equal(string.Empty, vm.DraftSnapshot.SchoolName);

            bool focused = false;
            vm.FocusSchoolNameRequested += (_, _) => focused = true;
            vm.FocusManualSchoolNameCommand.Execute(null);
            Assert.True(focused);

            await ((IAsyncRelayCommand)vm.OpenImportCenterCommand).ExecuteAsync(null);
            Assert.Contains("settings-imports", nav.NavigatedPages);

            // Typing the UI placeholder label must never be saved as a real school name.
            vm.SchoolName = SchoolIdentity.UnsetDisplayLabel;
            vm.IsSchoolNameProvisional = true;
            await vm.SaveAsync();

            Assert.NotNull(metadataService.LastSavedCommand);
            Assert.Equal(string.Empty, metadataService.LastSavedCommand!.SchoolName);
            Assert.True(vm.IsSchoolNameUnset);
            Assert.False(vm.IsSchoolNameProvisional);
            Assert.Equal(string.Empty, vm.DraftSnapshot.SchoolName);

            // Saving a non-empty provisional name keeps IsSchoolNameProvisional=true and separates Official Code.
            vm.SchoolName = "ثانوية مؤقتة";
            vm.IsSchoolNameProvisional = true;
            await vm.SaveAsync();
            Assert.Equal("ثانوية مؤقتة", metadataService.LastSavedCommand!.SchoolName);
            Assert.True(vm.IsSchoolNameProvisional);
            Assert.False(vm.IsSchoolNameUnset);
            Assert.Equal("55443A", vm.SchoolCode);
        });
    }

    private sealed class FakeMetadataIdentityService(SchoolIdentity initial, string? administrativeName)
        : ISchoolIdentityService, ISchoolIdentitySchoolCodeLock, ISchoolIdentityMetadata
    {
        private SchoolIdentity _current = initial;

        public bool IsSchoolCodeReadOnly => true;
        public string? RegisteredSchoolCode => _current.SchoolCode;
        public string? AdministrativeName { get; } = administrativeName;
        public bool IsSchoolNameProvisional => _current.IsSchoolNameProvisional;
        public SchoolIdentitySaveCommand? LastSavedCommand { get; private set; }

        public Task<SchoolIdentity> GetAsync(CancellationToken ct = default) => Task.FromResult(_current);

        public Task<SchoolIdentity> SaveAsync(SchoolIdentitySaveCommand command, CancellationToken ct = default)
        {
            LastSavedCommand = command;
            string normalizedName = SchoolIdentity.NormalizeDocumentSchoolName(command.SchoolName);
            _current = _current with
            {
                SchoolName = normalizedName,
                IsSchoolNameProvisional = normalizedName.Length > 0 && command.IsSchoolNameProvisional,
            };
            return Task.FromResult(_current);
        }

        public Task<DocumentBrandingSnapshot> CaptureBrandingAsync(
            string? documentSchoolYear = null, bool showSeal = false, string? documentRef = null, CancellationToken ct = default) =>
            Task.FromResult(DocumentBrandingSnapshot.FromIdentity(_current, documentSchoolYear, showSeal, documentRef));
    }

    private sealed class RecordingNavigationService : INavigationService
    {
        public List<string> NavigatedPages { get; } = [];
        public string? CurrentPageId => "settings-school";
        public object? CurrentViewModel => null;
        public IReadOnlyCollection<string> RegisteredPageIds => ["settings-school", "settings-imports"];
        public event EventHandler<string>? Navigated { add { } remove { } }
        public void RegisterFactory(string pageId, Func<object> viewModelFactory) { }
        public Task<bool> CanLeaveAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> NavigateAsync(string pageId, CancellationToken ct = default)
        {
            NavigatedPages.Add(pageId);
            return Task.FromResult(true);
        }
    }

    private sealed class CancelingSchoolIdentityStore : ISchoolIdentityStore
    {
        public Task<SchoolIdentity> GetAsync(CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(SchoolIdentity.Defaults);
        }

        public Task SaveAsync(SchoolIdentity identity, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
    }

    private static byte[] CreateJpegBytes(int width, int height)
    {
        var visual = new DrawingVisual();
        using (DrawingContext ctx = visual.RenderOpen())
        {
            ctx.DrawRectangle(Brushes.Navy, null, new Rect(0, 0, width, height));
        }

        var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        var encoder = new JpegBitmapEncoder { QualityLevel = 90 };
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    private static byte[] CreateTransparentPngBytes(int width, int height)
    {
        int stride = width * 4;
        byte[] pixels = new byte[stride * height];
        for (int y = height / 4; y < (height * 3) / 4; y++)
        {
            for (int x = width / 4; x < (width * 3) / 4; x++)
            {
                int i = (y * stride) + (x * 4);
                pixels[i] = 200;     // B
                pixels[i + 1] = 80;  // G
                pixels[i + 2] = 40;  // R
                pixels[i + 3] = 180; // Semi-transparent A
            }
        }

        BitmapSource bmp = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    private static int CountFlowDocumentImages(FlowDocument? doc)
    {
        if (doc is null)
        {
            return 0;
        }

        int count = 0;
        foreach (Block block in doc.Blocks)
        {
            if (block is BlockUIContainer container && container.Child is DependencyObject root)
            {
                count += CountVisualOrLogicalImages(root);
            }
        }

        return count;
    }

    private static int CountVisualOrLogicalImages(DependencyObject node)
    {
        int count = node is Image ? 1 : 0;
        foreach (object child in LogicalTreeHelper.GetChildren(node))
        {
            if (child is DependencyObject dep)
            {
                count += CountVisualOrLogicalImages(dep);
            }
        }

        return count;
    }
}
