using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Rambutan.App.Localization;

namespace Rambutan.App.Controls;

/// <summary>
/// A setting's help in two parts: a short line, and the full wording behind a
/// button under it. The short line names what is sent and to whom, so nothing
/// that matters for switching the setting on is only behind the button.
/// </summary>
public sealed class HelpDetails : StackPanel
{
    public static readonly StyledProperty<string?> SummaryProperty =
        AvaloniaProperty.Register<HelpDetails, string?>(nameof(Summary));

    public static readonly StyledProperty<string?> DetailsProperty =
        AvaloniaProperty.Register<HelpDetails, string?>(nameof(Details));

    public static readonly StyledProperty<string?> ButtonTextProperty =
        AvaloniaProperty.Register<HelpDetails, string?>(nameof(ButtonText));

    public static readonly StyledProperty<string?> SubjectProperty =
        AvaloniaProperty.Register<HelpDetails, string?>(nameof(Subject));

    private readonly TextBlock _summary = new() { Classes = { "settinghelp" } };
    private readonly TextBlock _details = new() { Classes = { "settinghelp", "details" }, IsVisible = false };
    private readonly TextBlock _label = new();
    private readonly ToggleButton _button;
    private bool _isRevealed;

    public HelpDetails()
    {
        _button = new ToggleButton
        {
            Classes = { "helpdetails" },
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                Children = { new PathIcon { Classes = { "chevron" } }, _label },
            },
        };
        _button.IsCheckedChanged += (_, _) => ShowDetails();
        Children.AddRange([_summary, _button, _details]);
    }

    public string? Summary
    {
        get => GetValue(SummaryProperty);
        set => SetValue(SummaryProperty, value);
    }

    public string? Details
    {
        get => GetValue(DetailsProperty);
        set => SetValue(DetailsProperty, value);
    }

    /// <summary>The button's words, such as "What is sent".</summary>
    public string? ButtonText
    {
        get => GetValue(ButtonTextProperty);
        set => SetValue(ButtonTextProperty, value);
    }

    /// <summary>The setting this is about, for the button's screen-reader name:
    /// the page has several buttons with the same words.</summary>
    public string? Subject
    {
        get => GetValue(SubjectProperty);
        set => SetValue(SubjectProperty, value);
    }

    /// <summary>Shows the details whatever the button says, while the page's
    /// filter matches words that are only in them.</summary>
    public bool IsRevealed
    {
        get => _isRevealed;
        set
        {
            if (_isRevealed == value)
                return;
            _isRevealed = value;
            ShowDetails();
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SummaryProperty)
            _summary.Text = Summary;
        else if (change.Property == DetailsProperty)
            _details.Text = Details;
        else if (change.Property == ButtonTextProperty || change.Property == SubjectProperty)
        {
            _label.Text = ButtonText;
            AutomationProperties.SetName(_button, string.IsNullOrEmpty(Subject)
                ? ButtonText ?? ""
                : Strings.Format("settings.details.name", ("button", ButtonText ?? ""), ("setting", Subject)));
        }
    }

    private void ShowDetails()
    {
        _details.IsVisible = _isRevealed || _button.IsChecked == true;
        _button.Classes.Set("open", _details.IsVisible);
    }
}
