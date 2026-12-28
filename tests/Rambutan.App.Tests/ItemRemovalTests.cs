using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using Rambutan.App.Controls;

namespace Rambutan.App.Tests;

public class ItemRemovalTests
{
    private static (Window Window, ListBox List) Show(ObservableCollection<string> items, Action<string> remove)
    {
        var list = new ListBox { ItemsSource = items };
        ItemRemoval.SetCommand(list, new RelayCommand<string>(item => remove(item!)));
        var window = new Window { Width = 300, Height = 300, Content = list };
        window.Show();
        window.UpdateLayout();
        return (window, list);
    }

    private static void Delete(Window window)
    {
        window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
        window.KeyRelease(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public void Delete_RemovesTheSelectedRow_AndGoesOnFromTheNextOne() => Headless.Run(() =>
    {
        ObservableCollection<string> items = ["a", "b", "c", "d"];
        // Later, as the queue's rows follow its model.
        var (window, list) = Show(items, item => Dispatcher.UIThread.Post(() => items.Remove(item)));
        list.SelectedIndex = 1;
        list.ContainerFromIndex(1)!.Focus();

        Delete(window);
        Assert.Equal(["a", "c", "d"], items);
        Assert.Equal("c", list.SelectedItem);
        Assert.True(list.ContainerFromIndex(1)!.IsFocused);

        Delete(window);
        Delete(window);
        Assert.Equal(["a"], items);
        Assert.Equal("a", list.SelectedItem);
        window.Close();
    });

    [Fact]
    public void ARowTheCommandKeeps_StaysSelected() => Headless.Run(() =>
    {
        ObservableCollection<string> items = ["a", "b"];
        var (window, list) = Show(items, _ => { });
        list.SelectedIndex = 0;
        list.ContainerFromIndex(0)!.Focus();

        Delete(window);

        Assert.Equal("a", list.SelectedItem);
        Assert.True(list.ContainerFromIndex(0)!.IsFocused);
        window.Close();
    });
}
