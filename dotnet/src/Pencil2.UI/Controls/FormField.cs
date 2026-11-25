using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace Pencil2.UI.Controls;

/// <summary>Label above an input (Content), with a required marker, a hint and an inline error.</summary>
[TemplatePart(Name = ContentHostPartName, Type = typeof(ContentPresenter))]
[TemplatePart(Name = ErrorTextPartName, Type = typeof(TextBlock))]
public class FormField : ContentControl
{
    private const string ContentHostPartName = "PART_ContentHost";
    private const string ErrorTextPartName = "ErrorText";

    private static readonly DependencyPropertyDescriptor? ValidationErrorsDescriptor =
        DependencyPropertyDescriptor.FromProperty(Validation.ErrorsProperty, typeof(DependencyObject));

    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label), typeof(string), typeof(FormField), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty LabelStyleProperty = DependencyProperty.Register(
        nameof(LabelStyle), typeof(Style), typeof(FormField), new PropertyMetadata(null));

    public static readonly DependencyProperty IsRequiredProperty = DependencyProperty.Register(
        nameof(IsRequired), typeof(bool), typeof(FormField), new PropertyMetadata(false));

    public static readonly DependencyProperty HintProperty = DependencyProperty.Register(
        nameof(Hint), typeof(string), typeof(FormField), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty ErrorProperty = DependencyProperty.Register(
        nameof(Error), typeof(string), typeof(FormField), new PropertyMetadata(string.Empty, OnErrorChanged));

    private static readonly DependencyPropertyKey DisplayErrorPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(DisplayError),
        typeof(string),
        typeof(FormField),
        new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty DisplayErrorProperty = DisplayErrorPropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey HasErrorPropertyKey = DependencyProperty.RegisterAttachedReadOnly(
        nameof(HasError),
        typeof(bool),
        typeof(FormField),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    public static readonly DependencyProperty HasErrorProperty = HasErrorPropertyKey.DependencyProperty;

    private readonly HashSet<DependencyObject> _trackedElements = [];
    private readonly List<DependencyObject> _trackedOrder = [];
    private readonly Dictionary<DependencyObject, INotifyCollectionChanged> _trackedCollections = [];
    private readonly EventHandler _validationErrorsChangedHandler;
    private readonly EventHandler<NotifyCollectionChangedEventArgs> _errorCollectionChangedHandler;
    private ContentPresenter? _contentHost;
    private TextBlock? _errorText;

    static FormField() =>
        DefaultStyleKeyProperty.OverrideMetadata(typeof(FormField), new FrameworkPropertyMetadata(typeof(FormField)));

    public FormField()
    {
        _validationErrorsChangedHandler = OnDescendantValidationErrorsChanged;
        _errorCollectionChangedHandler = OnDescendantErrorCollectionChanged;

        // Establish local defaults so a valid inner FormField never inherits HasError = true from an outer FormField.
        SetValue(HasErrorPropertyKey, false);
        SetValue(DisplayErrorPropertyKey, string.Empty);

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public string Label
    {
        get => (string)GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    public Style? LabelStyle
    {
        get => (Style?)GetValue(LabelStyleProperty);
        set => SetValue(LabelStyleProperty, value);
    }

    public bool IsRequired
    {
        get => (bool)GetValue(IsRequiredProperty);
        set => SetValue(IsRequiredProperty, value);
    }

    public string Hint
    {
        get => (string)GetValue(HintProperty);
        set => SetValue(HintProperty, value);
    }

    /// <summary>Explicit validation message shown under the input (takes priority over descendant binding errors).</summary>
    public string Error
    {
        get => (string)GetValue(ErrorProperty);
        set => SetValue(ErrorProperty, value);
    }

    /// <summary>Effective inline error message shown in the template (explicit <see cref="Error"/> or owned descendant binding validation errors).</summary>
    public string DisplayError => (string)GetValue(DisplayErrorProperty);

    /// <summary>True while <see cref="DisplayError"/> is not empty.</summary>
    public bool HasError => (bool)GetValue(HasErrorProperty);

    public static bool GetHasError(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (bool)element.GetValue(HasErrorProperty);
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _contentHost = GetTemplateChild(ContentHostPartName) as ContentPresenter;
        _errorText = GetTemplateChild(ErrorTextPartName) as TextBlock;
        SyncTrackedDescendants();
        UpdateErrorState();
    }

    protected override void OnContentChanged(object oldContent, object newContent)
    {
        base.OnContentChanged(oldContent, newContent);
        SyncTrackedDescendants();
        UpdateErrorState();
    }

    protected override Size MeasureOverride(Size constraint)
    {
        Size desired = base.MeasureOverride(constraint);
        if (SyncTrackedDescendants())
        {
            UpdateErrorState();
        }

        return desired;
    }

    private static void OnErrorChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((FormField)d).UpdateErrorState();

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        SyncTrackedDescendants();
        UpdateErrorState();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) =>
        DetachAll();

    private void OnDescendantValidationErrorsChanged(object? sender, EventArgs e)
    {
        if (sender is DependencyObject element)
        {
            SyncCollectionSubscription(element);
        }

        UpdateErrorState();
    }

    private void OnDescendantErrorCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        UpdateErrorState();

    private bool SyncTrackedDescendants()
    {
        // Descriptor subscriptions keep their handlers alive; own them only while the field is mounted.
        if (!IsLoaded)
        {
            return false;
        }

        List<DependencyObject> currentOrder = CollectOwnedDescendants();
        HashSet<DependencyObject> currentSet = new(currentOrder);

        bool changed = _trackedOrder.Count != currentOrder.Count;
        if (!changed)
        {
            for (int index = 0; index < currentOrder.Count; index++)
            {
                if (!ReferenceEquals(_trackedOrder[index], currentOrder[index]))
                {
                    changed = true;
                    break;
                }
            }
        }

        if (!changed)
        {
            return false;
        }

        List<DependencyObject> removed = [];
        foreach (DependencyObject existing in _trackedElements)
        {
            if (!currentSet.Contains(existing))
            {
                removed.Add(existing);
            }
        }

        for (int index = 0; index < removed.Count; index++)
        {
            DetachElement(removed[index]);
        }

        _trackedOrder.Clear();
        _trackedOrder.AddRange(currentOrder);

        for (int index = 0; index < currentOrder.Count; index++)
        {
            DependencyObject element = currentOrder[index];
            if (_trackedElements.Add(element))
            {
                ValidationErrorsDescriptor?.AddValueChanged(element, _validationErrorsChangedHandler);
            }

            SyncCollectionSubscription(element);
        }

        return true;
    }

    private void DetachAll()
    {
        if (_trackedElements.Count == 0 && _trackedOrder.Count == 0 && _trackedCollections.Count == 0)
        {
            return;
        }

        foreach (DependencyObject element in _trackedElements)
        {
            ValidationErrorsDescriptor?.RemoveValueChanged(element, _validationErrorsChangedHandler);
        }

        foreach (INotifyCollectionChanged collection in _trackedCollections.Values)
        {
            CollectionChangedEventManager.RemoveHandler(collection, _errorCollectionChangedHandler);
        }

        _trackedElements.Clear();
        _trackedOrder.Clear();
        _trackedCollections.Clear();
    }

    private void DetachElement(DependencyObject element)
    {
        if (_trackedElements.Remove(element))
        {
            ValidationErrorsDescriptor?.RemoveValueChanged(element, _validationErrorsChangedHandler);
        }

        if (_trackedCollections.Remove(element, out INotifyCollectionChanged? collection))
        {
            CollectionChangedEventManager.RemoveHandler(collection, _errorCollectionChangedHandler);
        }
    }

    private void SyncCollectionSubscription(DependencyObject element)
    {
        ReadOnlyObservableCollection<ValidationError> errors = Validation.GetErrors(element);
        INotifyCollectionChanged? targetCollection = errors.Count > 0 ? errors : null;

        if (_trackedCollections.TryGetValue(element, out INotifyCollectionChanged? previous))
        {
            if (ReferenceEquals(previous, targetCollection))
            {
                return;
            }

            CollectionChangedEventManager.RemoveHandler(previous, _errorCollectionChangedHandler);
            _trackedCollections.Remove(element);
        }

        if (targetCollection is not null)
        {
            CollectionChangedEventManager.AddHandler(targetCollection, _errorCollectionChangedHandler);
            _trackedCollections[element] = targetCollection;
        }
    }

    private List<DependencyObject> CollectOwnedDescendants()
    {
        List<DependencyObject> result = [];
        HashSet<DependencyObject> visited = [];

        if (Content is DependencyObject contentObject)
        {
            CollectSubtree(contentObject, result, visited);
        }

        else if (Content is not null && _contentHost is not null && ReferenceEquals(_contentHost.Content, Content))
        {
            int count = VisualTreeHelper.GetChildrenCount(_contentHost);
            for (int index = 0; index < count; index++)
            {
                CollectSubtree(VisualTreeHelper.GetChild(_contentHost, index), result, visited);
            }
        }

        return result;
    }

    private void CollectSubtree(DependencyObject root, List<DependencyObject> result, HashSet<DependencyObject> visited)
    {
        if (IsNestedFormField(root) || !visited.Add(root))
        {
            return;
        }

        result.Add(root);

        foreach (object? logicalChild in LogicalTreeHelper.GetChildren(root))
        {
            if (logicalChild is DependencyObject logicalDependency)
            {
                CollectSubtree(logicalDependency, result, visited);
            }
        }

        if (root is Visual or Visual3D)
        {
            int visualCount = VisualTreeHelper.GetChildrenCount(root);
            for (int index = 0; index < visualCount; index++)
            {
                CollectSubtree(VisualTreeHelper.GetChild(root, index), result, visited);
            }
        }
    }

    private bool IsNestedFormField(DependencyObject candidate) =>
        candidate is FormField && !ReferenceEquals(candidate, this);

    private void UpdateErrorState()
    {
        string? explicitError = (string?)GetValue(ErrorProperty);
        string displayError = !string.IsNullOrEmpty(explicitError)
            ? explicitError
            : ResolveValidationError();
        bool hasError = !string.IsNullOrEmpty(displayError);

        string previousDisplayError = DisplayError;
        if (!string.Equals(previousDisplayError, displayError, StringComparison.Ordinal))
        {
            SetValue(DisplayErrorPropertyKey, displayError);
        }

        SetValue(HasErrorPropertyKey, hasError);

        if (IsLoaded
            && hasError
            && !string.Equals(previousDisplayError, displayError, StringComparison.Ordinal)
            && _errorText is not null)
        {
            UIElementAutomationPeer.FromElement(_errorText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }

    private string ResolveValidationError()
    {
        List<string> messages = [];
        HashSet<string> seen = new(StringComparer.Ordinal);

        for (int elementIndex = 0; elementIndex < _trackedOrder.Count; elementIndex++)
        {
            ReadOnlyObservableCollection<ValidationError> errors = Validation.GetErrors(_trackedOrder[elementIndex]);
            for (int errorIndex = 0; errorIndex < errors.Count; errorIndex++)
            {
                string? message = FormatValidationError(errors[errorIndex]);
                if (!string.IsNullOrWhiteSpace(message) && seen.Add(message))
                {
                    messages.Add(message);
                }
            }
        }

        return messages.Count == 0 ? string.Empty : string.Join(Environment.NewLine, messages);
    }

    private static string? FormatValidationError(ValidationError error)
    {
        if (error.ErrorContent is Exception contentException)
        {
            return contentException.Message;
        }

        string? content = error.ErrorContent?.ToString();
        if (!string.IsNullOrWhiteSpace(content))
        {
            return content;
        }

        return error.Exception?.Message;
    }
}
