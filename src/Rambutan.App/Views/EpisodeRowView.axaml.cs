using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;

namespace Rambutan.App.Views;

public partial class EpisodeRowView : UserControl
{
    public static readonly StyledProperty<ICommand?> PlayCommandProperty =
        AvaloniaProperty.Register<EpisodeRowView, ICommand?>(nameof(PlayCommand));

    public static readonly StyledProperty<bool> ShowsCoverProperty =
        AvaloniaProperty.Register<EpisodeRowView, bool>(nameof(ShowsCover), true);

    public static readonly DirectProperty<EpisodeRowView, bool> IsNarrowProperty =
        AvaloniaProperty.RegisterDirect<EpisodeRowView, bool>(nameof(IsNarrow), v => v.IsNarrow);

    public static readonly DirectProperty<EpisodeRowView, double> ActionsWidthProperty =
        AvaloniaProperty.RegisterDirect<EpisodeRowView, double>(nameof(ActionsWidth), v => v.ActionsWidth);

    public static readonly DirectProperty<EpisodeRowView, double> ProgressWidthProperty =
        AvaloniaProperty.RegisterDirect<EpisodeRowView, double>(nameof(ProgressWidth), v => v.ProgressWidth);

    private const double NarrowWidth = 520;

    private bool _isNarrow;
    private double _actionsWidth = 80;
    private double _progressWidth = 72;

    public EpisodeRowView() => InitializeComponent();

    public ICommand? PlayCommand
    {
        get => GetValue(PlayCommandProperty);
        set => SetValue(PlayCommandProperty, value);
    }

    /// <summary>The words take the room, and Add to queue is in the row's menu only.</summary>
    public bool IsNarrow
    {
        get => _isNarrow;
        private set => SetAndRaise(IsNarrowProperty, ref _isNarrow, value);
    }

    public double ActionsWidth
    {
        get => _actionsWidth;
        private set => SetAndRaise(ActionsWidthProperty, ref _actionsWidth, value);
    }

    public double ProgressWidth
    {
        get => _progressWidth;
        private set => SetAndRaise(ProgressWidthProperty, ref _progressWidth, value);
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        IsNarrow = e.NewSize.Width < NarrowWidth;
        ActionsWidth = IsNarrow ? 54 : 80;
        ProgressWidth = IsNarrow ? 36 : 72;
    }

    /// <summary>Off in a show's own list, where each would be the page's cover.</summary>
    public bool ShowsCover
    {
        get => GetValue(ShowsCoverProperty);
        set => SetValue(ShowsCoverProperty, value);
    }
}
