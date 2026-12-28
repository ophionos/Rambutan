using Avalonia.Controls;
using Rambutan.App.ViewModels;

namespace Rambutan.App.Views;

public partial class PodcastShowPage : UserControl
{
    public PodcastShowPage()
    {
        InitializeComponent();
        // Show more only where the short form leaves something out; the layout says so.
        LayoutUpdated += (_, _) => DescriptionToggle.IsVisible =
            DataContext is PodcastShowPageViewModel { Description: not null } vm && (vm.IsDescriptionOpen || IsCut(ShortDescription));
    }

    private static bool IsCut(TextBlock text) =>
        text.TextLayout.TextLines is { Count: > 0 } lines &&
        (lines[^1].HasCollapsed || lines[^1].FirstTextSourceIndex + lines[^1].Length < (text.Text?.Length ?? 0));
}
