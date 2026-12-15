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
using Pencil2.Application.SettingsMin;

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

    private readonly ISchoolIdentityService _identityService;
    private readonly IActorProvider _actor;
    private readonly IUserPrompts _prompts;
    private readonly TimeProvider _clock;
    private readonly INavigationService? _navigation;

    private readonly IAsyncRelayCommand _saveCommand;
    private readonly IAsyncRelayCommand _openImportCenterCommand;
    private readonly ICommand _focusManualSchoolNameCommand;
    private readonly IdentityImageSlotViewModel _ministryLogoSlot;
    private readonly IdentityImageSlotViewModel _sealSlot;
    private readonly IdentityImageSlotViewModel _institutionLogoSlot;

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
        TimeProvider? clock = null,
        INavigationService? navigation = null)
        : base(errors)
    {
        ArgumentNullException.ThrowIfNull(store);
        _ = schoolYears;
        _actor = actor ?? throw new ArgumentNullException(nameof(actor));
        _prompts = prompts ?? throw new ArgumentNullException(nameof(prompts));
        ISchoolIdentityImageNormalizer normalizer = imageNormalizer ?? new WpfSchoolIdentityImageNormalizer();
        _identityService = identityService ?? new SchoolIdentityService(store, _actor, normalizer);
        ISchoolIdentityImagePicker picker = imagePicker ?? new WpfSchoolIdentityImagePicker();
        _clock = clock ?? TimeProvider.System;
        _navigation = navigation;

        CanWrite = IsWriteAllowed(_actor);
        LoadCommand = GuardedCommand(ct => LoadAsync(ct));
        _saveCommand = GuardedCommand(ct => SaveAsync(ct), () => IsLoaded && CanWrite);
        _openImportCenterCommand = GuardedCommand(
            ct => _navigation is null ? Task.CompletedTask : _navigation.NavigateAsync("settings-imports", ct),
            () => _navigation is not null && CanWrite);
        _focusManualSchoolNameCommand = GuardedSyncCommand(
            () => FocusSchoolNameRequested?.Invoke(this, EventArgs.Empty),
            () => CanWrite);

        Func<bool> canEdit = () => IsLoaded && CanWrite;
        _ministryLogoSlot = new IdentityImageSlotViewModel(
            SchoolIdentity.ClampMinistryLogoScale,
            DocumentBrandingSnapshot.ResolveMinistryLogoPixelSize,
            canEdit,
            picker,
            normalizer,
            GuardedSyncCommand,
            OnPropertyChanged,
            OnSlotAssetMutated,
            OnSlotScaleMutated,
            nameof(MinistryLogoBase64),
            nameof(HasMinistryLogo),
            nameof(MinistryLogoPreview),
            nameof(MinistryLogoScale),
            nameof(MinistryLogoPreviewSize),
            nameof(MinistryLogoError));

        _sealSlot = new IdentityImageSlotViewModel(
            SchoolIdentity.ClampScale,
            scale => DocumentBrandingSnapshot.ResolvePixelSize(DocumentBrandingSnapshot.DefaultSealBasePx, scale),
            canEdit,
            picker,
            normalizer,
            GuardedSyncCommand,
            OnPropertyChanged,
            OnSlotAssetMutated,
            OnSlotScaleMutated,
            nameof(SealBase64),
            nameof(HasSeal),
            nameof(SealPreview),
            nameof(SealScale),
            nameof(SealPreviewSize),
            nameof(SealError));

        _institutionLogoSlot = new IdentityImageSlotViewModel(
            SchoolIdentity.ClampScale,
            scale => DocumentBrandingSnapshot.ResolvePixelSize(DocumentBrandingSnapshot.DefaultLogoBasePx, scale),
            canEdit,
            picker,
            normalizer,
            GuardedSyncCommand,
            OnPropertyChanged,
            OnSlotAssetMutated,
            OnSlotScaleMutated,
            nameof(LogoBase64),
            nameof(HasLogo),
            nameof(LogoPreview),
            nameof(LogoScale),
            nameof(LogoPreviewSize),
            nameof(LogoError));
    }

    public ICommand LoadCommand { get; }
    public ICommand SaveCommand => _saveCommand;

    public ICommand ChooseMinistryLogoCommand => _ministryLogoSlot.ChooseCommand;
    public ICommand RemoveMinistryLogoCommand => _ministryLogoSlot.RemoveCommand;
    public ICommand ResetMinistryLogoScaleCommand => _ministryLogoSlot.ResetScaleCommand;

    public ICommand ChooseSealCommand => _sealSlot.ChooseCommand;
    public ICommand RemoveSealCommand => _sealSlot.RemoveCommand;
    public ICommand ResetSealScaleCommand => _sealSlot.ResetScaleCommand;

    public ICommand ChooseLogoCommand => _institutionLogoSlot.ChooseCommand;
    public ICommand RemoveLogoCommand => _institutionLogoSlot.RemoveCommand;
    public ICommand ResetLogoScaleCommand => _institutionLogoSlot.ResetScaleCommand;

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
    public string SchoolName
    {
        get => _schoolName;
        set
        {
            if (SetProperty(ref _schoolName, value))
            {
                OnPropertyChanged(nameof(IsSchoolNameUnset));
                OnPropertyChanged(nameof(SchoolNameDisplayLabel));
                MarkDirty();
                RefreshPreview();
            }
        }
    }

    private bool _isSchoolNameProvisional;

    /// <summary>True when the descriptive school name is saved as provisional until verified against an official file.</summary>
    public bool IsSchoolNameProvisional
    {
        get => _isSchoolNameProvisional;
        set => SetTracked(ref _isSchoolNameProvisional, value);
    }

    /// <summary>True when the optional document school name is unset (blank or UI placeholder).</summary>
    public bool IsSchoolNameUnset => string.IsNullOrEmpty(SchoolIdentity.NormalizeDocumentSchoolName(SchoolName));

    /// <summary>UI display label when school name is unset; never saved to DB or printed on documents.</summary>
    public string SchoolNameDisplayLabel => IsSchoolNameUnset ? SchoolIdentity.UnsetDisplayLabel : SchoolName.Trim();

    private string? _administrativeName;

    /// <summary>Optional administrative/reference label separated from the document name and official code.</summary>
    public string? AdministrativeName
    {
        get => _administrativeName;
        private set
        {
            if (SetProperty(ref _administrativeName, value))
            {
                OnPropertyChanged(nameof(HasAdministrativeName));
            }
        }
    }

    public bool HasAdministrativeName => !string.IsNullOrWhiteSpace(AdministrativeName);

    public bool CanOpenImportCenter => _navigation is not null && CanWrite;

    public ICommand OpenImportCenterCommand => _openImportCenterCommand;

    public ICommand FocusManualSchoolNameCommand => _focusManualSchoolNameCommand;

    public event EventHandler? FocusSchoolNameRequested;

    private string _schoolCode = string.Empty;
    public string SchoolCode
    {
        get => _schoolCode;
        set
        {
            // A registry-locked code cannot be edited even programmatically;
            // LoadAsync writes the field directly, so loading stays intact.
            if (IsSchoolCodeReadOnly && !string.Equals(value, _schoolCode, StringComparison.Ordinal))
            {
                return;
            }

            SetTracked(ref _schoolCode, value);
        }
    }

    private bool _isSchoolCodeReadOnly;

    /// <summary>
    /// True when the server reported the official school code as registered in
    /// the central tenant registry. The code field is then read-only and the
    /// generic save refuses changes; corrections go through the registry.
    /// </summary>
    public bool IsSchoolCodeReadOnly
    {
        get => _isSchoolCodeReadOnly;
        private set
        {
            if (SetProperty(ref _isSchoolCodeReadOnly, value))
            {
                OnPropertyChanged(nameof(IsSchoolCodeFieldReadOnly));
                OnPropertyChanged(nameof(SchoolCodeHint));
            }
        }
    }

    /// <summary>Read-only state for the code text box: role read-only or registry-locked.</summary>
    public bool IsSchoolCodeFieldReadOnly => IsReadOnly || IsSchoolCodeReadOnly;

    /// <summary>Hint under the code field, explaining the lock when registered.</summary>
    public string SchoolCodeHint => IsSchoolCodeReadOnly
        ? "رمز رسمي مسجّل في سجل المنصة — للتصحيح راجع مشغّل المنصة"
        : "مثال: 123456";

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
        private set
        {
            if (SetProperty(ref _schoolYear, value))
            {
                RefreshPreview();
            }
        }
    }

    private string _footerText = string.Empty;
    public string FooterText { get => _footerText; set => SetTracked(ref _footerText, value); }

    public string MinistryLogoBase64 => _ministryLogoSlot.Base64;
    public bool HasMinistryLogo => _ministryLogoSlot.HasImage;
    public BitmapImage? MinistryLogoPreview => _ministryLogoSlot.Preview;
    public int MinistryLogoScale
    {
        get => _ministryLogoSlot.Scale;
        set => _ministryLogoSlot.Scale = value;
    }
    public int MinistryLogoPreviewSize => _ministryLogoSlot.PreviewSize;
    public double MaximumMinistryLogoScale { get; } = SchoolIdentity.MaxMinistryLogoScale;
    public string? MinistryLogoError => _ministryLogoSlot.Error;

    public string SealBase64 => _sealSlot.Base64;
    public bool HasSeal => _sealSlot.HasImage;
    public BitmapImage? SealPreview => _sealSlot.Preview;
    public int SealScale
    {
        get => _sealSlot.Scale;
        set => _sealSlot.Scale = value;
    }
    public int SealPreviewSize => _sealSlot.PreviewSize;
    public string? SealError => _sealSlot.Error;

    public string LogoBase64 => _institutionLogoSlot.Base64;
    public bool HasLogo => _institutionLogoSlot.HasImage;
    public BitmapImage? LogoPreview => _institutionLogoSlot.Preview;
    public int LogoScale
    {
        get => _institutionLogoSlot.Scale;
        set => _institutionLogoSlot.Scale = value;
    }
    public int LogoPreviewSize => _institutionLogoSlot.PreviewSize;
    public string? LogoError => _institutionLogoSlot.Error;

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
            RefreshSchoolCodeLock();
            RefreshIdentityMetadata(identity);

            _country = identity.Country;
            _ministry = identity.Ministry;
            _academy = identity.Academy;
            _directorate = identity.Directorate;
            _schoolName = SchoolIdentity.NormalizeDocumentSchoolName(identity.SchoolName);
            _schoolCode = identity.SchoolCode;
            _directorName = identity.DirectorName;
            _directorTitle = identity.DirectorTitle;
            _city = identity.City;
            _commune = identity.Commune;
            _schoolYear = identity.SchoolYear;
            _footerText = identity.FooterText;
            _signatureBase64 = identity.SignatureBase64;
            _signatureScale = SchoolIdentity.ClampScale(identity.SignatureScale);

            _ministryLogoSlot.LoadFromStored(identity.MinistryLogoBase64, identity.MinistryLogoScale, CorruptStoredImageMessage);
            _sealSlot.LoadFromStored(identity.SealBase64, identity.SealScale, CorruptStoredImageMessage);
            _institutionLogoSlot.LoadFromStored(identity.LogoBase64, identity.LogoScale, CorruptStoredImageMessage);

            NotifyAllLoadedProperties();
            MarkClean();
            IsLoaded = true;
            RefreshPreview();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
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
            var command = new SchoolIdentitySaveCommand
            {
                Country = Country,
                Ministry = Ministry,
                Academy = Academy,
                Directorate = Directorate,
                SchoolName = SchoolIdentity.NormalizeDocumentSchoolName(SchoolName),
                IsSchoolNameProvisional = IsSchoolNameProvisional,
                SchoolCode = SchoolCode,
                DirectorName = DirectorName,
                DirectorTitle = DirectorTitle,
                City = City,
                Commune = Commune,
                FooterText = FooterText,
                MinistryLogoBase64 = MinistryLogoBase64,
                MinistryLogoScale = MinistryLogoScale,
                LogoBase64 = LogoBase64,
                LogoScale = LogoScale,
                SealBase64 = SealBase64,
                SealScale = SealScale,
            };

            SchoolIdentity saved = await _identityService.SaveAsync(command, ct);
            RefreshSchoolCodeLock();
            RefreshIdentityMetadata(saved);
            _schoolName = SchoolIdentity.NormalizeDocumentSchoolName(saved.SchoolName);
            OnPropertyChanged(nameof(SchoolName));
            OnPropertyChanged(nameof(IsSchoolNameUnset));
            OnPropertyChanged(nameof(SchoolNameDisplayLabel));
            _ministryLogoSlot.ApplySaved(saved.MinistryLogoBase64, saved.MinistryLogoScale);
            _sealSlot.ApplySaved(saved.SealBase64, saved.SealScale);
            _institutionLogoSlot.ApplySaved(saved.LogoBase64, saved.LogoScale);

            NotifyAssetCommands();
            _ministryLogoSlot.NotifySavedProperties();
            _sealSlot.NotifySavedProperties();
            _institutionLogoSlot.NotifySavedProperties();

            _prompts.Toast("تم حفظ هوية المؤسسة");
            MarkClean();
            RefreshPreview();
        }
        catch (AuthorizationException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ReportError(ex);
        }
    }

    private void RefreshSchoolCodeLock()
    {
        IsSchoolCodeReadOnly =
            (_identityService as ISchoolIdentitySchoolCodeLock)?.IsSchoolCodeReadOnly ?? false;
    }

    private void RefreshIdentityMetadata(SchoolIdentity identity)
    {
        ISchoolIdentityMetadata? meta = _identityService as ISchoolIdentityMetadata;
        _isSchoolNameProvisional = identity.IsSchoolNameProvisional || (meta?.IsSchoolNameProvisional ?? false);
        OnPropertyChanged(nameof(IsSchoolNameProvisional));
        AdministrativeName = string.IsNullOrWhiteSpace(meta?.AdministrativeName)
            ? null
            : meta!.AdministrativeName!.Trim();
    }

    internal bool ApplyPickedImageBytes(SchoolIdentityImageSlot slot, byte[] rawBytes) =>
        ResolveSlot(slot).ApplyPickedBytes(rawBytes);

    private IdentityImageSlotViewModel ResolveSlot(SchoolIdentityImageSlot slot) => slot switch
    {
        SchoolIdentityImageSlot.MinistryLogo => _ministryLogoSlot,
        SchoolIdentityImageSlot.Seal => _sealSlot,
        SchoolIdentityImageSlot.InstitutionLogo => _institutionLogoSlot,
        _ => throw new ArgumentOutOfRangeException(nameof(slot)),
    };

    private void OnSlotAssetMutated()
    {
        MarkDirty();
        RefreshPreview();
    }

    private void OnSlotScaleMutated()
    {
        MarkDirty();
        NotifyAssetCommands();
        RefreshPreview();
    }

    private void RefreshPreview()
    {
        SchoolIdentity draft = new(
            Country, Ministry, Academy, Directorate,
            SchoolIdentity.NormalizeDocumentSchoolName(SchoolName), SchoolCode,
            DirectorName, DirectorTitle, City, Commune, SchoolYear,
            LogoScale, SealScale, _signatureScale, FooterText)
        {
            MinistryLogoScale = MinistryLogoScale,
            MinistryLogoBase64 = MinistryLogoBase64,
            LogoBase64 = LogoBase64,
            SealBase64 = SealBase64,
            SignatureBase64 = _signatureBase64,
            IsSchoolNameProvisional = IsSchoolNameProvisional,
        };

        DocumentBrandingSnapshot snapshot = DocumentBrandingSnapshot.FromIdentity(
            draft,
            documentSchoolYear: SchoolYear,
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
        OnPropertyChanged(nameof(IsSchoolNameUnset));
        OnPropertyChanged(nameof(SchoolNameDisplayLabel));
        OnPropertyChanged(nameof(IsSchoolNameProvisional));
        OnPropertyChanged(nameof(AdministrativeName));
        OnPropertyChanged(nameof(HasAdministrativeName));
        OnPropertyChanged(nameof(SchoolCode));
        OnPropertyChanged(nameof(DirectorName));
        OnPropertyChanged(nameof(DirectorTitle));
        OnPropertyChanged(nameof(City));
        OnPropertyChanged(nameof(Commune));
        OnPropertyChanged(nameof(SchoolYear));
        OnPropertyChanged(nameof(FooterText));
        _ministryLogoSlot.NotifyLoadedProperties();
        _sealSlot.NotifyLoadedProperties();
        _institutionLogoSlot.NotifyLoadedProperties();
    }

    private void NotifyAssetCommands()
    {
        _saveCommand.NotifyCanExecuteChanged();
        _ministryLogoSlot.NotifyCommands();
        _sealSlot.NotifyCommands();
        _institutionLogoSlot.NotifyCommands();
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
