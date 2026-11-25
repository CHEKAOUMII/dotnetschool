// School identity viewmodel (settings-school page).
// Loads/saves school identity text fields, branding logos/seal assets, scales,
// dirty tracking, capability gating (SchoolSettingsWrite), and live experimental preview.

using System.Runtime.CompilerServices;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Documents;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.Application.Auth;
using Pencil2.Application.Common;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;

namespace Pencil2.App.Settings;

public enum SchoolIdentityImageSlot
{
    MinistryLogo,
    Seal,
    InstitutionLogo,
}

public sealed class SchoolIdentityViewModel : PageViewModel, IPageActivation
{
    private const string CorruptStoredImageMessage = "بيانات الصورة المحفوظة غير صالحة أو تالفة؛ يمكنك استبدالها بصورة أخرى أو إزالتها.";

    private readonly ISchoolIdentityStore _store;
    private readonly ISchoolIdentityService _identityService;
    private readonly IActorProvider _actor;
    private readonly IUserPrompts _prompts;
    private readonly ISchoolYearProvider? _schoolYears;
    private readonly ISchoolIdentityImagePicker _imagePicker;
    private readonly ISchoolIdentityImageNormalizer _imageNormalizer;
    private readonly TimeProvider _clock;

    private readonly IAsyncRelayCommand _saveCommand;
    private readonly IRelayCommand _chooseMinistryLogoCommand;
    private readonly IRelayCommand _removeMinistryLogoCommand;
    private readonly IRelayCommand _resetMinistryLogoScaleCommand;
    private readonly IRelayCommand _chooseSealCommand;
    private readonly IRelayCommand _removeSealCommand;
    private readonly IRelayCommand _resetSealScaleCommand;
    private readonly IRelayCommand _chooseLogoCommand;
    private readonly IRelayCommand _removeLogoCommand;
    private readonly IRelayCommand _resetLogoScaleCommand;

    private string _signatureBase64 = string.Empty;
    private int _signatureScale = SchoolIdentity.DefaultScale;

    public SchoolIdentityViewModel(
        ISchoolIdentityStore store,
        IActorProvider actor,
        IUserPrompts prompts,
        ICommandErrorSink errors,
        ISchoolYearProvider? schoolYears = null,
        ISchoolIdentityService? identityService = null,
        ISchoolIdentityImagePicker? imagePicker = null,
        ISchoolIdentityImageNormalizer? imageNormalizer = null,
        TimeProvider? clock = null)
        : base(errors)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _actor = actor ?? throw new ArgumentNullException(nameof(actor));
        _prompts = prompts ?? throw new ArgumentNullException(nameof(prompts));
        _schoolYears = schoolYears;
        _imageNormalizer = imageNormalizer ?? new WpfSchoolIdentityImageNormalizer();
        _identityService = identityService ?? new SchoolIdentityService(_store, _actor, _imageNormalizer);
        _imagePicker = imagePicker ?? new WpfSchoolIdentityImagePicker();
        _clock = clock ?? TimeProvider.System;

        CanWrite = IsWriteAllowed(_actor);
        LoadCommand = GuardedCommand(ct => LoadAsync(ct));
        _saveCommand = GuardedCommand(ct => SaveAsync(ct), () => IsLoaded && CanWrite);

        _chooseMinistryLogoCommand = GuardedSyncCommand(() => ChooseAsset(SchoolIdentityImageSlot.MinistryLogo), () => IsLoaded && CanWrite);
        _removeMinistryLogoCommand = GuardedSyncCommand(() => RemoveAsset(SchoolIdentityImageSlot.MinistryLogo), () => IsLoaded && CanWrite && HasMinistryLogo);
        _resetMinistryLogoScaleCommand = GuardedSyncCommand(() => MinistryLogoScale = SchoolIdentity.DefaultScale, () => IsLoaded && CanWrite && MinistryLogoScale != SchoolIdentity.DefaultScale);

        _chooseSealCommand = GuardedSyncCommand(() => ChooseAsset(SchoolIdentityImageSlot.Seal), () => IsLoaded && CanWrite);
        _removeSealCommand = GuardedSyncCommand(() => RemoveAsset(SchoolIdentityImageSlot.Seal), () => IsLoaded && CanWrite && HasSeal);
        _resetSealScaleCommand = GuardedSyncCommand(() => SealScale = SchoolIdentity.DefaultScale, () => IsLoaded && CanWrite && SealScale != SchoolIdentity.DefaultScale);

        _chooseLogoCommand = GuardedSyncCommand(() => ChooseAsset(SchoolIdentityImageSlot.InstitutionLogo), () => IsLoaded && CanWrite);
        _removeLogoCommand = GuardedSyncCommand(() => RemoveAsset(SchoolIdentityImageSlot.InstitutionLogo), () => IsLoaded && CanWrite && HasLogo);
        _resetLogoScaleCommand = GuardedSyncCommand(() => LogoScale = SchoolIdentity.DefaultScale, () => IsLoaded && CanWrite && LogoScale != SchoolIdentity.DefaultScale);
    }

    public ICommand LoadCommand { get; }
    public ICommand SaveCommand => _saveCommand;

    public ICommand ChooseMinistryLogoCommand => _chooseMinistryLogoCommand;
    public ICommand RemoveMinistryLogoCommand => _removeMinistryLogoCommand;
    public ICommand ResetMinistryLogoScaleCommand => _resetMinistryLogoScaleCommand;

    public ICommand ChooseSealCommand => _chooseSealCommand;
    public ICommand RemoveSealCommand => _removeSealCommand;
    public ICommand ResetSealScaleCommand => _resetSealScaleCommand;

    public ICommand ChooseLogoCommand => _chooseLogoCommand;
    public ICommand RemoveLogoCommand => _removeLogoCommand;
    public ICommand ResetLogoScaleCommand => _resetLogoScaleCommand;

    public bool CanWrite { get; }
    public bool IsReadOnly => !CanWrite;

    private bool _isLoaded;
    public bool IsLoaded
    {
        get => _isLoaded;
        private set
        {
            if (SetProperty(ref _isLoaded, value))
            {
                NotifyAssetCommands();
            }
        }
    }

    private string _country = string.Empty;
    public string Country { get => _country; set => SetTracked(ref _country, value); }

    private string _ministry = string.Empty;
    public string Ministry { get => _ministry; set => SetTracked(ref _ministry, value); }

    private string _academy = string.Empty;
    public string Academy { get => _academy; set => SetTracked(ref _academy, value); }

    private string _directorate = string.Empty;
    public string Directorate { get => _directorate; set => SetTracked(ref _directorate, value); }

    private string _schoolName = string.Empty;
    public string SchoolName { get => _schoolName; set => SetTracked(ref _schoolName, value); }

    private string _schoolCode = string.Empty;
    public string SchoolCode { get => _schoolCode; set => SetTracked(ref _schoolCode, value); }

    private string _directorName = string.Empty;
    public string DirectorName { get => _directorName; set => SetTracked(ref _directorName, value); }

    private string _directorTitle = string.Empty;
    public string DirectorTitle { get => _directorTitle; set => SetTracked(ref _directorTitle, value); }

    private string _city = string.Empty;
    public string City { get => _city; set => SetTracked(ref _city, value); }

    private string _commune = string.Empty;
    public string Commune { get => _commune; set => SetTracked(ref _commune, value); }

    private string _schoolYear = string.Empty;
    public string SchoolYear
    {
        get => _schoolYear;
        set
        {
            if (SetProperty(ref _schoolYear, value))
            {
                SchoolYearError = null;
                MarkDirty();
                RefreshPreview();
            }
        }
    }

    private string? _schoolYearError;
    public string? SchoolYearError
    {
        get => _schoolYearError;
        private set => SetProperty(ref _schoolYearError, value);
    }

    private string _footerText = string.Empty;
    public string FooterText { get => _footerText; set => SetTracked(ref _footerText, value); }

    private string _ministryLogoBase64 = string.Empty;
    public string MinistryLogoBase64
    {
        get => _ministryLogoBase64;
        private set
        {
            if (SetProperty(ref _ministryLogoBase64, value))
            {
                OnPropertyChanged(nameof(HasMinistryLogo));
                NotifyAssetCommands();
            }
        }
    }

    public bool HasMinistryLogo => !string.IsNullOrWhiteSpace(_ministryLogoBase64);

    private BitmapImage? _ministryLogoPreview;
    public BitmapImage? MinistryLogoPreview
    {
        get => _ministryLogoPreview;
        private set => SetProperty(ref _ministryLogoPreview, value);
    }

    private int _ministryLogoScale = SchoolIdentity.DefaultScale;
    public int MinistryLogoScale
    {
        get => _ministryLogoScale;
        set
        {
            int clamped = SchoolIdentity.ClampScale(value);
            if (SetProperty(ref _ministryLogoScale, clamped))
            {
                MarkDirty();
                NotifyAssetCommands();
                RefreshPreview();
            }
        }
    }

    private string? _ministryLogoError;
    public string? MinistryLogoError
    {
        get => _ministryLogoError;
        private set => SetProperty(ref _ministryLogoError, value);
    }

    private string _sealBase64 = string.Empty;
    public string SealBase64
    {
        get => _sealBase64;
        private set
        {
            if (SetProperty(ref _sealBase64, value))
            {
                OnPropertyChanged(nameof(HasSeal));
                NotifyAssetCommands();
            }
        }
    }

    public bool HasSeal => !string.IsNullOrWhiteSpace(_sealBase64);

    private BitmapImage? _sealPreview;
    public BitmapImage? SealPreview
    {
        get => _sealPreview;
        private set => SetProperty(ref _sealPreview, value);
    }

    private int _sealScale = SchoolIdentity.DefaultScale;
    public int SealScale
    {
        get => _sealScale;
        set
        {
            int clamped = SchoolIdentity.ClampScale(value);
            if (SetProperty(ref _sealScale, clamped))
            {
                MarkDirty();
                NotifyAssetCommands();
                RefreshPreview();
            }
        }
    }

    private string? _sealError;
    public string? SealError
    {
        get => _sealError;
        private set => SetProperty(ref _sealError, value);
    }

    private string _logoBase64 = string.Empty;
    public string LogoBase64
    {
        get => _logoBase64;
        private set
        {
            if (SetProperty(ref _logoBase64, value))
            {
                OnPropertyChanged(nameof(HasLogo));
                NotifyAssetCommands();
            }
        }
    }

    public bool HasLogo => !string.IsNullOrWhiteSpace(_logoBase64);

    private BitmapImage? _logoPreview;
    public BitmapImage? LogoPreview
    {
        get => _logoPreview;
        private set => SetProperty(ref _logoPreview, value);
    }

    private int _logoScale = SchoolIdentity.DefaultScale;
    public int LogoScale
    {
        get => _logoScale;
        set
        {
            int clamped = SchoolIdentity.ClampScale(value);
            if (SetProperty(ref _logoScale, clamped))
            {
                MarkDirty();
                NotifyAssetCommands();
                RefreshPreview();
            }
        }
    }

    private string? _logoError;
    public string? LogoError
    {
        get => _logoError;
        private set => SetProperty(ref _logoError, value);
    }

    private bool _showSealInPreview;
    public bool ShowSealInPreview
    {
        get => _showSealInPreview;
        set
        {
            if (SetProperty(ref _showSealInPreview, value))
            {
                RefreshPreview();
            }
        }
    }

    private DocumentBrandingSnapshot _draftSnapshot = DocumentBrandingSnapshot.Empty;
    public DocumentBrandingSnapshot DraftSnapshot
    {
        get => _draftSnapshot;
        private set => SetProperty(ref _draftSnapshot, value);
    }

    private FlowDocument? _previewDocument;
    public FlowDocument? PreviewDocument
    {
        get => _previewDocument;
        private set => SetProperty(ref _previewDocument, value);
    }

    public Task ActivateAsync(CancellationToken ct = default) => LoadAsync(ct);

    public async Task LoadAsync(CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        try
        {
            SchoolIdentity identity = await _identityService.GetAsync(ct);

            _country = identity.Country;
            _ministry = identity.Ministry;
            _academy = identity.Academy;
            _directorate = identity.Directorate;
            _schoolName = identity.SchoolName;
            _schoolCode = identity.SchoolCode;
            _directorName = identity.DirectorName;
            _directorTitle = identity.DirectorTitle;
            _city = identity.City;
            _commune = identity.Commune;
            _schoolYear = identity.SchoolYear;
            _footerText = identity.FooterText;
            _signatureBase64 = identity.SignatureBase64;
            _signatureScale = SchoolIdentity.ClampScale(identity.SignatureScale);

            _ministryLogoScale = SchoolIdentity.ClampScale(identity.MinistryLogoScale);
            _sealScale = SchoolIdentity.ClampScale(identity.SealScale);
            _logoScale = SchoolIdentity.ClampScale(identity.LogoScale);

            LoadAssetSlot(identity.MinistryLogoBase64, ref _ministryLogoBase64, out BitmapImage? ministryBmp, out string? ministryErr);
            MinistryLogoPreview = ministryBmp;
            MinistryLogoError = ministryErr;

            LoadAssetSlot(identity.SealBase64, ref _sealBase64, out BitmapImage? sealBmp, out string? sealErr);
            SealPreview = sealBmp;
            SealError = sealErr;

            LoadAssetSlot(identity.LogoBase64, ref _logoBase64, out BitmapImage? logoBmp, out string? logoErr);
            LogoPreview = logoBmp;
            LogoError = logoErr;

            NotifyAllLoadedProperties();
            MarkClean();
            IsLoaded = true;
            RefreshPreview();
        }
        catch (Exception ex)
        {
            ReportError(ex);
        }
    }

    public async Task SaveAsync(CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Capability.SchoolSettingsWrite);
        using IDisposable busy = BeginBusy();

        try
        {
            var command = new SchoolIdentitySaveCommand(
                Country,
                Ministry,
                Academy,
                Directorate,
                SchoolName,
                SchoolCode,
                DirectorName,
                DirectorTitle,
                City,
                Commune,
                FooterText,
                MinistryLogoBase64,
                MinistryLogoScale,
                LogoBase64,
                LogoScale,
                SealBase64,
                SealScale);

            SchoolIdentity saved = await _identityService.SaveAsync(command, ct);
            _ministryLogoBase64 = saved.MinistryLogoBase64;
            _sealBase64 = saved.SealBase64;
            _logoBase64 = saved.LogoBase64;
            _ministryLogoScale = saved.MinistryLogoScale;
            _sealScale = saved.SealScale;
            _logoScale = saved.LogoScale;

            NotifyAssetCommands();
            OnPropertyChanged(nameof(MinistryLogoBase64));
            OnPropertyChanged(nameof(HasMinistryLogo));
            OnPropertyChanged(nameof(SealBase64));
            OnPropertyChanged(nameof(HasSeal));
            OnPropertyChanged(nameof(LogoBase64));
            OnPropertyChanged(nameof(HasLogo));

            _prompts.Toast("تم حفظ هوية المؤسسة");
            MarkClean();
            RefreshPreview();
        }
        catch (AuthorizationException)
        {
            throw;
        }
        catch (ApplicationValidationException ex)
        {
            ReportError(ex);
        }
        catch (Exception ex)
        {
            ReportError(ex);
        }
    }

    private void ChooseAsset(SchoolIdentityImageSlot slot)
    {
        if (!IsLoaded || !CanWrite)
        {
            return;
        }

        byte[]? raw = _imagePicker.PickImageBytes(out string? pickError);
        if (raw is null)
        {
            if (!string.IsNullOrWhiteSpace(pickError))
            {
                SetSlotError(slot, pickError);
            }

            return;
        }

        ApplyPickedImageBytes(slot, raw);
    }

    internal bool ApplyPickedImageBytes(SchoolIdentityImageSlot slot, byte[] rawBytes)
    {
        if (!IsLoaded || !CanWrite)
        {
            return false;
        }

        SchoolIdentityImageResult normalized = _imageNormalizer.ValidateAndNormalizeToPng(rawBytes);
        if (!normalized.Succeeded)
        {
            SetSlotError(slot, normalized.ErrorMessage ?? "تعذر قراءة الصورة المحددة.");
            return false;
        }

        BitmapImage? preview = Thread.CurrentThread.GetApartmentState() == ApartmentState.STA
            ? FlowDocumentBrandingBuilder.TryDecodeFrozenBitmap(normalized.PngBytes)
            : null;

        switch (slot)
        {
            case SchoolIdentityImageSlot.MinistryLogo:
                MinistryLogoBase64 = normalized.NormalizedBase64;
                MinistryLogoPreview = preview;
                MinistryLogoError = null;
                break;
            case SchoolIdentityImageSlot.Seal:
                SealBase64 = normalized.NormalizedBase64;
                SealPreview = preview;
                SealError = null;
                break;
            case SchoolIdentityImageSlot.InstitutionLogo:
                LogoBase64 = normalized.NormalizedBase64;
                LogoPreview = preview;
                LogoError = null;
                break;
        }

        MarkDirty();
        RefreshPreview();
        return true;
    }

    private void RemoveAsset(SchoolIdentityImageSlot slot)
    {
        if (!IsLoaded || !CanWrite)
        {
            return;
        }

        bool changed = false;
        switch (slot)
        {
            case SchoolIdentityImageSlot.MinistryLogo:
                changed = HasMinistryLogo || MinistryLogoError is not null;
                MinistryLogoBase64 = string.Empty;
                MinistryLogoPreview = null;
                MinistryLogoError = null;
                break;
            case SchoolIdentityImageSlot.Seal:
                changed = HasSeal || SealError is not null;
                SealBase64 = string.Empty;
                SealPreview = null;
                SealError = null;
                break;
            case SchoolIdentityImageSlot.InstitutionLogo:
                changed = HasLogo || LogoError is not null;
                LogoBase64 = string.Empty;
                LogoPreview = null;
                LogoError = null;
                break;
        }

        if (changed)
        {
            MarkDirty();
            RefreshPreview();
        }
    }

    private void SetSlotError(SchoolIdentityImageSlot slot, string? error)
    {
        switch (slot)
        {
            case SchoolIdentityImageSlot.MinistryLogo:
                MinistryLogoError = error;
                break;
            case SchoolIdentityImageSlot.Seal:
                SealError = error;
                break;
            case SchoolIdentityImageSlot.InstitutionLogo:
                LogoError = error;
                break;
        }
    }

    private static void LoadAssetSlot(
        string? rawBase64,
        ref string field,
        out BitmapImage? preview,
        out string? error)
    {
        preview = null;
        error = null;
        if (string.IsNullOrWhiteSpace(rawBase64))
        {
            field = string.Empty;
            return;
        }

        if (!SchoolIdentityImageInspector.TryDecodeBase64(rawBase64, out byte[] decoded))
        {
            field = rawBase64;
            error = CorruptStoredImageMessage;
            return;
        }

        field = rawBase64;
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            preview = FlowDocumentBrandingBuilder.TryDecodeFrozenBitmap(decoded);
            if (preview is null)
            {
                error = CorruptStoredImageMessage;
            }
        }
    }

    private void RefreshPreview()
    {
        SchoolIdentity draft = new(
            Country, Ministry, Academy, Directorate, SchoolName, SchoolCode,
            DirectorName, DirectorTitle, City, Commune, SchoolYear,
            LogoScale, SealScale, _signatureScale, FooterText)
        {
            MinistryLogoScale = MinistryLogoScale,
            MinistryLogoBase64 = MinistryLogoBase64,
            LogoBase64 = LogoBase64,
            SealBase64 = SealBase64,
            SignatureBase64 = _signatureBase64,
        };

        string yearForPreview = SchoolYear;
        DocumentBrandingSnapshot snapshot = DocumentBrandingSnapshot.FromIdentity(
            draft,
            documentSchoolYear: yearForPreview,
            showSeal: ShowSealInPreview,
            documentRef: "PREVIEW-01");

        DraftSnapshot = snapshot;

        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            PreviewDocument = FlowDocumentBrandingBuilder.BuildPreviewDocument(
                snapshot,
                _clock.GetLocalNow(),
                ShowSealInPreview);
        }
    }

    private void SetTracked<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (SetProperty(ref field, value, name))
        {
            MarkDirty();
            RefreshPreview();
        }
    }

    private void NotifyAllLoadedProperties()
    {
        OnPropertyChanged(nameof(Country));
        OnPropertyChanged(nameof(Ministry));
        OnPropertyChanged(nameof(Academy));
        OnPropertyChanged(nameof(Directorate));
        OnPropertyChanged(nameof(SchoolName));
        OnPropertyChanged(nameof(SchoolCode));
        OnPropertyChanged(nameof(DirectorName));
        OnPropertyChanged(nameof(DirectorTitle));
        OnPropertyChanged(nameof(City));
        OnPropertyChanged(nameof(Commune));
        OnPropertyChanged(nameof(SchoolYear));
        OnPropertyChanged(nameof(FooterText));
        OnPropertyChanged(nameof(MinistryLogoScale));
        OnPropertyChanged(nameof(MinistryLogoBase64));
        OnPropertyChanged(nameof(HasMinistryLogo));
        OnPropertyChanged(nameof(SealScale));
        OnPropertyChanged(nameof(SealBase64));
        OnPropertyChanged(nameof(HasSeal));
        OnPropertyChanged(nameof(LogoScale));
        OnPropertyChanged(nameof(LogoBase64));
        OnPropertyChanged(nameof(HasLogo));
    }

    private void NotifyAssetCommands()
    {
        _saveCommand.NotifyCanExecuteChanged();
        _chooseMinistryLogoCommand.NotifyCanExecuteChanged();
        _removeMinistryLogoCommand.NotifyCanExecuteChanged();
        _resetMinistryLogoScaleCommand.NotifyCanExecuteChanged();
        _chooseSealCommand.NotifyCanExecuteChanged();
        _removeSealCommand.NotifyCanExecuteChanged();
        _resetSealScaleCommand.NotifyCanExecuteChanged();
        _chooseLogoCommand.NotifyCanExecuteChanged();
        _removeLogoCommand.NotifyCanExecuteChanged();
        _resetLogoScaleCommand.NotifyCanExecuteChanged();
    }

    private static bool IsWriteAllowed(IActorProvider actor)
    {
        try
        {
            return AccessPolicy.IsAllowed(actor.Current, Capability.SchoolSettingsWrite);
        }
        catch (AuthorizationException)
        {
            return false;
        }
    }
}
