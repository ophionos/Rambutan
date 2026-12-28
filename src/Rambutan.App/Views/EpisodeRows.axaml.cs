using System.Collections.Generic;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Rambutan.App.ViewModels;

namespace Rambutan.App.Views;

public partial class EpisodeRows : UserControl
{
    public static readonly StyledProperty<IReadOnlyList<EpisodeRow>?> EpisodesProperty =
        AvaloniaProperty.Register<EpisodeRows, IReadOnlyList<EpisodeRow>?>(nameof(Episodes));

    public static readonly StyledProperty<string?> ListNameProperty =
        AvaloniaProperty.Register<EpisodeRows, string?>(nameof(ListName));

    public static readonly StyledProperty<ICommand?> PlayCommandProperty =
        AvaloniaProperty.Register<EpisodeRows, ICommand?>(nameof(PlayCommand));

    public EpisodeRows() => InitializeComponent();

    public IReadOnlyList<EpisodeRow>? Episodes
    {
        get => GetValue(EpisodesProperty);
        set => SetValue(EpisodesProperty, value);
    }

    public string? ListName
    {
        get => GetValue(ListNameProperty);
        set => SetValue(ListNameProperty, value);
    }

    public ICommand? PlayCommand
    {
        get => GetValue(PlayCommandProperty);
        set => SetValue(PlayCommandProperty, value);
    }
}
