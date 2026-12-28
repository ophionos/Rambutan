using System.Linq;
using Avalonia.Controls;
using Avalonia.Threading;
using Rambutan.App.ViewModels;

namespace Rambutan.App.Views;

public partial class AudiobookPage : UserControl
{
    public AudiobookPage()
    {
        InitializeComponent();
        // Only the laid-out text knows whether there is more of it than shows.
        ShortDescription.SizeChanged += (_, _) => Dispatcher.UIThread.Post(MeasureDescription);
        // The dialog needs a window, which only the view has.
        DataContextChanged += (_, _) =>
        {
            if (DataContext is AudiobookPageViewModel page)
                page.ShowConnect = again => ConnectAudiobooksDialog.ShowAsync(this, page.NewConnect(again));
        };
    }

    private void MeasureDescription()
    {
        if (DataContext is not AudiobookPageViewModel { IsDescriptionOpen: false } page || !ShortDescription.IsEffectivelyVisible)
            return;
        var lines = ShortDescription.TextLayout.TextLines;
        // A text cut between two paragraphs has no line marked as cut.
        page.CanExpandDescription = lines.Any(l => l.HasCollapsed || l.HasOverflowed)
            || lines.Sum(l => l.Length) < page.Description.TrimEnd().Length;
    }
}
