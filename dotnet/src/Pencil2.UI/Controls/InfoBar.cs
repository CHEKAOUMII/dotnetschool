using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace Pencil2.UI.Controls;

public enum InfoBarSeverity
{
    Info,
    Success,
    Warning,
    Danger,
}

/// <summary>Inline banner: severity icon, title, message, optional actions (Content) and a close button.</summary>
[TemplatePart(Name = "PART_CloseButton", Type = typeof(Button))]
[TemplatePart(Name = "MessageText", Type = typeof(TextBlock))]
public class InfoBar : ContentControl
{
    public static readonly DependencyProperty SeverityProperty = DependencyProperty.Register(
        nameof(Severity),
        typeof(InfoBarSeverity),
        typeof(InfoBar),
        new PropertyMetadata(InfoBarSeverity.Info, OnSeverityChanged));

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(InfoBar), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty MessageProperty = DependencyProperty.Register(
        nameof(Message),
        typeof(string),
        typeof(InfoBar),
        new PropertyMetadata(string.Empty, OnLiveContentChanged));

    public static readonly DependencyProperty IsClosableProperty = DependencyProperty.Register(
        nameof(IsClosable), typeof(bool), typeof(InfoBar), new PropertyMetadata(false));

    public static readonly DependencyProperty IsOpenProperty = DependencyProperty.Register(
        nameof(IsOpen),
        typeof(bool),
        typeof(InfoBar),
        new FrameworkPropertyMetadata(
            true,
            FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
            OnLiveContentChanged));

    private Button? _close;
    private TextBlock? _messageText;

    static InfoBar() =>
        DefaultStyleKeyProperty.OverrideMetadata(typeof(InfoBar), new FrameworkPropertyMetadata(typeof(InfoBar)));

    public InfoBar() => UpdateLiveSetting();

    public InfoBarSeverity Severity
    {
        get => (InfoBarSeverity)GetValue(SeverityProperty);
        set => SetValue(SeverityProperty, value);
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Message
    {
        get => (string)GetValue(MessageProperty);
        set => SetValue(MessageProperty, value);
    }

    public bool IsClosable
    {
        get => (bool)GetValue(IsClosableProperty);
        set => SetValue(IsClosableProperty, value);
    }

    public bool IsOpen
    {
        get => (bool)GetValue(IsOpenProperty);
        set => SetValue(IsOpenProperty, value);
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (_close is not null)
        {
            _close.Click -= OnCloseClick;
        }

        _close = GetTemplateChild("PART_CloseButton") as Button;
        _messageText = GetTemplateChild("MessageText") as TextBlock;
        if (_close is not null)
        {
            _close.Click += OnCloseClick;
        }

        UpdateLiveSetting();
    }

    protected override AutomationPeer OnCreateAutomationPeer() =>
        new FrameworkElementAutomationPeer(this);

    private static void OnSeverityChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((InfoBar)d).UpdateLiveSetting();

    private static void OnLiveContentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((InfoBar)d).RaiseLiveRegionChanged();

    private void UpdateLiveSetting()
    {
        AutomationLiveSetting liveSetting = Severity is InfoBarSeverity.Warning or InfoBarSeverity.Danger
            ? AutomationLiveSetting.Assertive
            : AutomationLiveSetting.Polite;
        AutomationProperties.SetLiveSetting(this, liveSetting);
        if (_messageText is not null)
        {
            AutomationProperties.SetLiveSetting(_messageText, liveSetting);
        }
    }

    private void RaiseLiveRegionChanged()
    {
        if (!IsLoaded || !IsOpen || string.IsNullOrEmpty(Message))
        {
            return;
        }

        if (!AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
        {
            return;
        }

        UIElement target = (UIElement?)_messageText ?? this;
        UIElementAutomationPeer.CreatePeerForElement(target)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => IsOpen = false;
}
