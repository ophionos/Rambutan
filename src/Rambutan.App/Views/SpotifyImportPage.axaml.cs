using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Rambutan.App.Localization;
using Rambutan.App.ViewModels;

namespace Rambutan.App.Views;

public partial class SpotifyImportPage : UserControl
{
    /// <summary>The least height the lists, the two steps and some songs need.</summary>
    internal const double MinReviewHeight = 300;

    /// <summary>The review's narrowest width with the songs beside the lists.</summary>
    internal const double SideBySideWidth = 700;

    public SpotifyImportPage()
    {
        InitializeComponent();
        PageScroll.SizeChanged += (_, _) => Fit();
        Header.SizeChanged += (_, _) => Fit();
        Review.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty)
                Fit();
        };
    }

    /// <summary>Gives the page the pane's height, so the lists scroll and the
    /// buttons under them stay in view, unless too little would be left below the
    /// header: then the page is taller and scrolls as a whole.</summary>
    private void Fit()
    {
        var stacked = PageScroll.Bounds.Width < SideBySideWidth;
        if (stacked != (Review.RowDefinitions.Count == 2))
        {
            Review.ColumnDefinitions = new ColumnDefinitions(stacked ? "*" : "340,*");
            Review.RowDefinitions = new RowDefinitions(stacked ? "*,*" : "*");
            Grid.SetColumn(Songs, stacked ? 0 : 1);
            Grid.SetRow(Songs, stacked ? 1 : 0);
            Songs.Margin = new Thickness(0, stacked ? 20 : 0, 0, 0);
        }
        var needed = Header.Bounds.Height + Header.Margin.Bottom +
                     (Review.IsVisible ? MinReviewHeight * (stacked ? 2 : 1) : 0);
        Body.Height = Math.Max(PageScroll.Bounds.Height, needed);
    }

    protected override void OnDataContextChanged(System.EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is not SpotifyImportViewModel vm)
            return;
        vm.PickFile = async () =>
        {
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanOpen: true } storage)
                return null;
            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Strings.Get("import.pickTitle"),
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType(Strings.Get("import.fileType")) { Patterns = ["*.zip", "*.json", "*.csv", "*.tsv", "*.txt"] },
                    FilePickerFileTypes.All,
                ],
            });
            return files.Count == 0 ? null : new PickedFile(files[0].TryGetLocalPath());
        };
    }
}
