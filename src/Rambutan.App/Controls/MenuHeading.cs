using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;

namespace Rambutan.App.Controls;

/// <summary>
/// What a context menu acts on, above its entries: the cover, the title and a
/// line under it. A <see cref="Separator"/>, so the arrow keys and a click pass
/// over it; its look is in Styles/Stock.axaml.
/// </summary>
public sealed class MenuHeading : Separator
{
    public static readonly DirectProperty<MenuHeading, string> TitleProperty =
        AvaloniaProperty.RegisterDirect<MenuHeading, string>(nameof(Title), o => o.Title);

    public static readonly DirectProperty<MenuHeading, string?> SubtitleProperty =
        AvaloniaProperty.RegisterDirect<MenuHeading, string?>(nameof(Subtitle), o => o.Subtitle);

    public static readonly DirectProperty<MenuHeading, string?> CoverUrlProperty =
        AvaloniaProperty.RegisterDirect<MenuHeading, string?>(nameof(CoverUrl), o => o.CoverUrl);

    public MenuHeading(string title, string? subtitle, string? coverUrl, bool isRound = false)
    {
        Title = title;
        Subtitle = subtitle;
        CoverUrl = coverUrl;
        Classes.Set("round", isRound);
        AutomationProperties.SetName(this, string.IsNullOrEmpty(subtitle) ? title : $"{title}, {subtitle}");
    }

    public string Title { get; }

    public string? Subtitle { get; }

    public string? CoverUrl { get; }

    // Else it would be styled and themed as a separator's line.
    protected override Type StyleKeyOverride => typeof(MenuHeading);
}
