using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;

namespace Rambutan.App.Views;

public partial class PodcastCard : UserControl
{
    public static readonly StyledProperty<ICommand?> OpenCommandProperty =
        AvaloniaProperty.Register<PodcastCard, ICommand?>(nameof(OpenCommand));

    public static readonly StyledProperty<ICommand?> FollowCommandProperty =
        AvaloniaProperty.Register<PodcastCard, ICommand?>(nameof(FollowCommand));

    public PodcastCard() => InitializeComponent();

    public ICommand? OpenCommand
    {
        get => GetValue(OpenCommandProperty);
        set => SetValue(OpenCommandProperty, value);
    }

    public ICommand? FollowCommand
    {
        get => GetValue(FollowCommandProperty);
        set => SetValue(FollowCommandProperty, value);
    }
}
