using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Rambutan.App.Controls;
using Rambutan.App.Localization;
using Rambutan.App.ViewModels;

namespace Rambutan.App.Views;

public partial class PodcastsPage : UserControl
{
    public PodcastsPage()
    {
        InitializeComponent();
        ShowsList.LayoutUpdated += (_, _) => ShowsGate.Focusable = !ShowsList.GetRealizedContainers().Any();
    }

    private void OnShowsGateFocused(object? sender, FocusChangedEventArgs e)
    {
        if (ShowsList.ItemCount == 0)
            return;
        ShowsList.ScrollIntoView(0);
        if (ShowsList.ContainerFromIndex(0) is { } card && RovingFocus.Stops(card).FirstOrDefault() is { } stop)
            stop.Focus(NavigationMethod.Tab);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is not PodcastsPageViewModel vm)
            return;
        vm.PickImportFile = PickImportFileAsync;
        vm.PickExportFile = PickExportFileAsync;
    }

    private void OnFieldKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not PodcastsPageViewModel vm)
            return;
        if (e.Key is Key.Enter)
        {
            vm.SearchCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key is Key.Escape && (vm.IsSearchOpen || vm.Query.Length > 0))
        {
            vm.CloseSearchCommand.Execute(null);
            e.Handled = true;
        }
    }

    private async Task<Stream?> PickImportFileAsync()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanOpen: true } storage)
            return null;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Strings.Get("podcasts.import.pickTitle"),
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(Strings.Get("podcasts.import.fileType")) { Patterns = ["*.opml", "*.xml"] },
                new FilePickerFileType(Strings.Get("podcasts.import.allFiles")) { Patterns = ["*"] },
            ],
        });
        return files.Count == 0 ? null : await files[0].OpenReadAsync();
    }

    private async Task<Stream?> PickExportFileAsync(string suggested)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanSave: true } storage)
            return null;
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Strings.Get("podcasts.export.pickTitle"),
            SuggestedFileName = suggested,
            DefaultExtension = "opml",
            FileTypeChoices = [new FilePickerFileType(Strings.Get("podcasts.import.fileType")) { Patterns = ["*.opml"] }],
        });
        return file is null ? null : await file.OpenWriteAsync();
    }
}
