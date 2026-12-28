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

    public static readonly DirectProperty<EpisodeRowView, bool> IsTightProperty =
        AvaloniaProperty.RegisterDirect<EpisodeRowView, bool>(nameof(IsTight), v => v.IsTight);

    public static readonly DirectProperty<EpisodeRowView, double> MarkWidthProperty =
        AvaloniaProperty.RegisterDirect<EpisodeRowView, double>(nameof(MarkWidth), v => v.MarkWidth);

    private const double NarrowWidth = 520;
    private const double TightWidth = 320;

    private bool _isNarrow;
    private bool _isTight;
    private double _markWidth = 28;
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

    /// <summary>No room for buttons: a double click or Enter plays, and the row's menu
    /// has the rest.</summary>
    public bool IsTight
    {
        get => _isTight;
        private set => SetAndRaise(IsTightProperty, ref _isTight, value);
    }

    /// <summary>NaN in a tight row, where only a mark that shows takes room.</summary>
    public double MarkWidth
    {
        get => _markWidth;
        private set => SetAndRaise(MarkWidthProperty, ref _markWidth, value);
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
        IsTight = e.NewSize.Width < TightWidth;
        MarkWidth = IsTight ? double.NaN : 28;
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
