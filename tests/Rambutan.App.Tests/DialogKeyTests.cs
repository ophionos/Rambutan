using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Rambutan.App.ViewModels;
using Rambutan.App.Views;
using Rambutan.Core.Models;

namespace Rambutan.App.Tests;

/// <summary>The dialogs that ask for a name or a playlist: Enter and Esc do what
/// their buttons do, and a button with nothing to act on is off.</summary>
public class DialogKeyTests
{
    private static T Shown<T>(T dialog) where T : Window
    {
        ShellResources.Ensure();
        dialog.Show();
        dialog.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        return dialog;
    }

    private static void Press(Window window, Key key, PhysicalKey physical)
    {
        window.KeyPress(key, RawInputModifiers.None, physical, null);
        // A key that closes the dialog is released on nothing.
        if (window.IsVisible)
            window.KeyRelease(key, RawInputModifiers.None, physical, null);
        Dispatcher.UIThread.RunJobs();
    }

    private static T Named<T>(Window window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static PlaylistPickDialog Picker(bool canCreate = true) => Shown(new PlaylistPickDialog(new(
        OffersYouTube: true,
        [
            new PlaylistEntry { Title = "One", PlaylistId = "PL1" },
            new PlaylistEntry { Title = "Two", PlaylistId = "PL2" },
        ],
        YouTubeNote: null, CanCreateOnYouTube: canCreate,
        OffersLocal: false, [], LocalNote: null, LocalReadOnly: false)));

    [Fact]
    public void AnEmptyName_CannotBeAccepted() => Headless.Run(() =>
    {
        var dialog = Shown(new TextPromptDialog("New profile", ""));
        var closed = false;
        dialog.Closed += (_, _) => closed = true;
        var accept = Named<Button>(dialog, "AcceptButton");
        var box = Named<TextBox>(dialog, "InputBox");

        Press(dialog, Key.Enter, PhysicalKey.Enter);
        Assert.False(closed);
        Assert.False(accept.IsEnabled);
        box.Text = "  ";
        Assert.False(accept.IsEnabled);

        box.Text = "Work";
        Press(dialog, Key.Enter, PhysicalKey.Enter);
        Assert.True(closed);
    });

    [Fact]
    public void Renaming_StartsWithTheOldNameSelected() => Headless.Run(() =>
    {
        var dialog = Shown(new TextPromptDialog("Rename", "Work"));
        var box = Named<TextBox>(dialog, "InputBox");

        Assert.Equal("Rename", Avalonia.Automation.AutomationProperties.GetName(box));
        Assert.True(box.IsFocused);
        Assert.Equal("Work", box.SelectedText);
        Press(dialog, Key.Escape, PhysicalKey.Escape);
        Assert.False(dialog.IsVisible);
    });

    [Fact]
    public void ThePlaylistPicker_StartsInTheList_AndEnterAddsToTheChosenOne() => Headless.Run(() =>
    {
        var dialog = Picker();
        var list = Named<ListBox>(dialog, "YouTubeList");
        var add = Named<Button>(dialog, "AddButton");
        Assert.True(list.IsKeyboardFocusWithin);
        Assert.False(add.IsEnabled);
        Assert.False(Named<Button>(dialog, "YouTubeCreateButton").IsEnabled);

        Press(dialog, Key.Down, PhysicalKey.ArrowDown);
        Assert.NotNull(list.SelectedItem);
        Assert.True(add.IsEnabled);
        Press(dialog, Key.Enter, PhysicalKey.Enter);
        Assert.False(dialog.IsVisible);
    });

    [Fact]
    public void EnterInTheNameBox_CreatesThePlaylist_AndNeverAddsToTheSelectedOne() => Headless.Run(() =>
    {
        var dialog = Picker();
        Named<ListBox>(dialog, "YouTubeList").SelectedIndex = 0;
        var box = Named<TextBox>(dialog, "YouTubeNameBox");
        box.Focus();

        Press(dialog, Key.Enter, PhysicalKey.Enter);
        Assert.True(dialog.IsVisible);

        box.Text = "Three";
        Dispatcher.UIThread.RunJobs();
        Assert.True(Named<Button>(dialog, "YouTubeCreateButton").IsEnabled);
        Press(dialog, Key.Enter, PhysicalKey.Enter);
        Assert.False(dialog.IsVisible);
    });
}
