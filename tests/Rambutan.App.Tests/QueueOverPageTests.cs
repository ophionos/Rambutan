using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Rambutan.App.Controls;
using Rambutan.App.ViewModels;
using Rambutan.App.Views;

namespace Rambutan.App.Tests;

/// <summary>The queue in a window without room for it beside the page lies over the
/// page, which keeps its width, and closes as a menu does.</summary>
public class QueueOverPageTests
{
    private static (MainWindow Window, MainViewModel Vm) Show(double width)
    {
        AccessibleNames.Install();
        ShellResources.Ensure();
        var vm = new MainViewModel();
        var window = new MainWindow { DataContext = vm, Width = width, Height = 700 };
        window.Show();
        Settle(window);
        return (window, vm);
    }

    private static void Settle(Window window)
    {
        for (var i = 0; i < 3; i++)
        {
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static T Part<T>(Window window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static void Open(MainWindow window, MainViewModel vm)
    {
        vm.IsQueueOpen = false;
        Settle(window);
        vm.IsQueueOpen = true;
        Settle(window);
    }

    [Fact]
    public void ASmallWindow_KeepsThePagesWidth_AndAWideOneMakesRoom() => Headless.Run(() =>
    {
        foreach (var (width, over) in ((double, bool)[])[(700, true), (1280, false)])
        {
            var (window, vm) = Show(width);
            vm.IsQueueOpen = false;
            Settle(window);
            var page = Part<Border>(window, "ContentPanel");
            var alone = page.Bounds.Width;

            vm.IsQueueOpen = true;
            Settle(window);

            var queue = Part<Border>(window, "QueuePane");
            Assert.Equal(over, vm.IsQueueOver);
            Assert.Equal(over, Math.Abs(page.Bounds.Width - alone) < 1);
            Assert.True(queue.Bounds.Left >= 0 && queue.Bounds.Width >= 240);
            if (over)
                Assert.Equal(page.Bounds.Right, queue.Bounds.Right, 1);
            else
                Assert.True(queue.Bounds.Left >= page.Bounds.Right);
            window.Close();
        }
    });

    [Fact]
    public void Esc_ClosesIt_AndGivesTheFocusBack() => Headless.Run(() =>
    {
        var (window, vm) = Show(700);
        vm.IsQueueOpen = false;
        Settle(window);
        var before = Part<Control>(window, "QueueButton");
        before.Focus();
        vm.IsQueueOpen = true;
        Settle(window);
        Assert.True(Part<Border>(window, "QueuePane").IsKeyboardFocusWithin);

        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Settle(window);

        Assert.False(vm.IsQueueOpen);
        Assert.True(before.IsFocused);
        window.Close();
    });

    [Fact]
    public void APressBesideIt_ClosesIt_AndOneInItDoesNot() => Headless.Run(() =>
    {
        var (window, vm) = Show(700);
        Open(window, vm);
        var queue = Part<Border>(window, "QueuePane");
        var inside = queue.TranslatePoint(new Point(40, queue.Bounds.Height - 20), window)!.Value;
        window.MouseDown(inside, MouseButton.Left);
        window.MouseUp(inside, MouseButton.Left);
        Settle(window);
        Assert.True(vm.IsQueueOpen);

        var beside = queue.TranslatePoint(new Point(-30, 200), window)!.Value;
        window.MouseDown(beside, MouseButton.Left);
        window.MouseUp(beside, MouseButton.Left);
        Settle(window);
        Assert.False(vm.IsQueueOpen);
        window.Close();
    });

    [Fact]
    public void MoreRoom_PutsItBesideThePage() => Headless.Run(() =>
    {
        var (window, vm) = Show(700);
        Open(window, vm);
        Assert.True(vm.IsQueueOver);

        window.Width = 1280;
        Settle(window);

        Assert.True(vm.IsQueueOpen);
        Assert.False(vm.IsQueueOver);
        Assert.True(Part<Border>(window, "QueuePane").Bounds.Left >= Part<Border>(window, "ContentPanel").Bounds.Right);
        window.Close();
    });
}
