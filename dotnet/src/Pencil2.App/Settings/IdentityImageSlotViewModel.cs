using System.Windows.Input;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Documents;
using Pencil2.Application.SettingsMin;

namespace Pencil2.App.Settings;

internal sealed class IdentityImageSlotViewModel
{
    private readonly Func<int, int> _clampScale;
    private readonly Func<int, int> _resolvePreviewSize;
    private readonly Func<bool> _canModify;
    private readonly ISchoolIdentityImagePicker _imagePicker;
    private readonly ISchoolIdentityImageNormalizer _imageNormalizer;
    private readonly Action<string> _notifyProperty;
    private readonly Action _onAssetMutated;
    private readonly Action _onScaleMutated;
    private readonly string _base64Property;
    private readonly string _hasProperty;
    private readonly string _previewProperty;
    private readonly string _scaleProperty;
    private readonly string _previewSizeProperty;
    private readonly string _errorProperty;
    private readonly IRelayCommand _chooseCommand;
    private readonly IRelayCommand _removeCommand;
    private readonly IRelayCommand _resetScaleCommand;

    private string _base64 = string.Empty;
    private BitmapImage? _preview;
    private int _scale = SchoolIdentity.DefaultScale;
    private string? _error;

    public IdentityImageSlotViewModel(
        Func<int, int> clampScale,
        Func<int, int> resolvePreviewSize,
        Func<bool> canModify,
        ISchoolIdentityImagePicker imagePicker,
        ISchoolIdentityImageNormalizer imageNormalizer,
        Func<Action, Func<bool>, IRelayCommand> createGuardedCommand,
        Action<string> notifyProperty,
        Action onAssetMutated,
        Action onScaleMutated,
        string base64Property,
        string hasProperty,
        string previewProperty,
        string scaleProperty,
        string previewSizeProperty,
        string errorProperty)
    {
        _clampScale = clampScale;
        _resolvePreviewSize = resolvePreviewSize;
        _canModify = canModify;
        _imagePicker = imagePicker;
        _imageNormalizer = imageNormalizer;
        _notifyProperty = notifyProperty;
        _onAssetMutated = onAssetMutated;
        _onScaleMutated = onScaleMutated;
        _base64Property = base64Property;
        _hasProperty = hasProperty;
        _previewProperty = previewProperty;
        _scaleProperty = scaleProperty;
        _previewSizeProperty = previewSizeProperty;
        _errorProperty = errorProperty;

        _chooseCommand = createGuardedCommand(Choose, _canModify);
        _removeCommand = createGuardedCommand(Remove, () => _canModify() && HasImage);
        _resetScaleCommand = createGuardedCommand(ResetScale, () => _canModify() && Scale != SchoolIdentity.DefaultScale);
    }

    public ICommand ChooseCommand => _chooseCommand;
    public ICommand RemoveCommand => _removeCommand;
    public ICommand ResetScaleCommand => _resetScaleCommand;

    public string Base64 => _base64;
    public bool HasImage => !string.IsNullOrWhiteSpace(_base64);
    public BitmapImage? Preview => _preview;
    public int Scale
    {
        get => _scale;
        set
        {
            int clamped = _clampScale(value);
            if (_scale == clamped)
            {
                return;
            }

            _scale = clamped;
            _notifyProperty(_scaleProperty);
            _notifyProperty(_previewSizeProperty);
            _onScaleMutated();
        }
    }

    public int PreviewSize => _resolvePreviewSize(_scale);
    public string? Error => _error;

    public void LoadFromStored(string? rawBase64, int rawScale, string corruptMessage)
    {
        _scale = _clampScale(rawScale);
        _preview = null;
        _error = null;
        if (string.IsNullOrWhiteSpace(rawBase64))
        {
            _base64 = string.Empty;
            return;
        }

        _base64 = rawBase64;
        if (!SchoolIdentityImageInspector.TryDecodeBase64(rawBase64, out byte[] decoded))
        {
            _error = corruptMessage;
            return;
        }

        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            _preview = FlowDocumentBrandingBuilder.TryDecodeFrozenBitmap(decoded);
            if (_preview is null)
            {
                _error = corruptMessage;
            }
        }
    }

    public void ApplySaved(string base64, int scale)
    {
        _base64 = base64;
        _scale = scale;
    }

    public void NotifyLoadedProperties()
    {
        _notifyProperty(_scaleProperty);
        _notifyProperty(_previewSizeProperty);
        _notifyProperty(_base64Property);
        _notifyProperty(_hasProperty);
        _notifyProperty(_previewProperty);
        _notifyProperty(_errorProperty);
    }

    public void NotifySavedProperties()
    {
        _notifyProperty(_base64Property);
        _notifyProperty(_hasProperty);
        _notifyProperty(_scaleProperty);
        _notifyProperty(_previewSizeProperty);
    }

    public void NotifyCommands()
    {
        _chooseCommand.NotifyCanExecuteChanged();
        _removeCommand.NotifyCanExecuteChanged();
        _resetScaleCommand.NotifyCanExecuteChanged();
    }

    public void Choose()
    {
        if (!_canModify())
        {
            return;
        }

        byte[]? raw = _imagePicker.PickImageBytes(out string? pickError);
        if (raw is null)
        {
            if (!string.IsNullOrWhiteSpace(pickError))
            {
                SetError(pickError);
            }

            return;
        }

        ApplyPickedBytes(raw);
    }

    public bool ApplyPickedBytes(byte[] rawBytes)
    {
        if (!_canModify())
        {
            return false;
        }

        SchoolIdentityImageResult normalized = _imageNormalizer.ValidateAndNormalizeToPng(rawBytes);
        if (!normalized.Succeeded)
        {
            SetError(normalized.ErrorMessage ?? "تعذر قراءة الصورة المحددة.");
            return false;
        }

        BitmapImage? preview = Thread.CurrentThread.GetApartmentState() == ApartmentState.STA
            ? FlowDocumentBrandingBuilder.TryDecodeFrozenBitmap(normalized.PngBytes)
            : null;

        SetBase64(normalized.NormalizedBase64);
        SetPreview(preview);
        SetError(null);
        _onAssetMutated();
        return true;
    }

    private void Remove()
    {
        if (!_canModify())
        {
            return;
        }

        bool changed = HasImage || _error is not null;
        SetBase64(string.Empty);
        SetPreview(null);
        SetError(null);
        if (changed)
        {
            _onAssetMutated();
        }
    }

    private void ResetScale() => Scale = SchoolIdentity.DefaultScale;

    private void SetBase64(string value)
    {
        if (string.Equals(_base64, value, StringComparison.Ordinal))
        {
            return;
        }

        _base64 = value;
        _notifyProperty(_base64Property);
        _notifyProperty(_hasProperty);
        NotifyCommands();
    }

    private void SetPreview(BitmapImage? value)
    {
        if (ReferenceEquals(_preview, value))
        {
            return;
        }

        _preview = value;
        _notifyProperty(_previewProperty);
    }

    private void SetError(string? value)
    {
        if (string.Equals(_error, value, StringComparison.Ordinal))
        {
            return;
        }

        _error = value;
        _notifyProperty(_errorProperty);
    }
}
