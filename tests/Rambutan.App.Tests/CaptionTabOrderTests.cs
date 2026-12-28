using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Rambutan.App.Controls;
using Rambutan.App.Services;
using Rambutan.App.ViewModels;
using Rambutan.App.Views;

namespace Rambutan.App.Tests;

/// <summary>
/// The drawn caption's buttons (Avalonia 12 draws them on Windows) sit in a layer
/// beside the window, under its <c>TopLevelHost</c>: a key pressed on one never
/// reaches <see cref="MainWindow"/>'s shortcuts, and Tab didn't leave the layer.
/// The headless platform draws no decorations, so these tests ask the host for
/// them through its internal <c>UpdateDrawnDecorations</c>; a rename in Avalonia
/// fails here.
/// </summary>
public class CaptionTabOrderTests
{
    private static readonly string[] CaptionButtons =
    [
        "PART_FullScreenButton", "PART_MinimizeButton", "PART_MaximizeButton",
        "PART_CloseButton", "PART_PopoverFullScreenButton", "PART_PopoverCloseButton",
    ];

    private static (MainWindow Window, MainViewModel Vm, Visual Host) ShowWithCaption()
    {
        AccessibleNames.Install();
        ShellResources.Ensure();
        var vm = new MainViewModel();
        var window = new MainWindow { DataContext = vm };
        window.Show();
        Settle(window);

        var host = window.GetVisualParent()!;
        Assert.Equal("Avalonia.Controls.TopLevelHost", host.GetType().FullName);
        var update = host.GetType().GetMethod("UpdateDrawnDecorations",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.NotNull(update);
        var parts = typeof(Window).Assembly.GetType("Avalonia.Controls.Chrome.DrawnWindowDecorationParts");
        Assert.NotNull(parts);
        var theme = window.TryFindResource(typeof(WindowDrawnDecorations), out var found)
            ? found as ControlTheme
            : null;
        Assert.NotNull(theme);
        update.Invoke(host, [Enum.Parse(parts, "All"), WindowState.Normal, theme]);
        Settle(window);
        return (window, vm, host);
    }

    private static void Settle(Window window)
    {
        for (var i = 0; i < 3; i++)
        {
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [Fact]
    public void TheCaptionButtons_AreNoTabStops() => Headless.Run(() =>
    {
        var (window, _, host) = ShowWithCaption();

        var buttons = host.GetVisualDescendants().OfType<Button>()
            .Where(b => !window.IsVisualAncestorOf(b))
            .ToDictionary(b => b.Name ?? "");
        foreach (var name in CaptionButtons)
        {
            Assert.True(buttons.ContainsKey(name), name);
            Assert.False(KeyboardNavigation.GetIsTabStop(buttons[name]), name);
        }
        window.Close();
    });

    [Fact]
    public void TheCaptionButtons_AreDrawnByTheApp_AndTakeTheWholeButtonsClick() => Headless.Run(() =>
    {
        var (window, _, host) = ShowWithCaption();
        var buttons = host.GetVisualDescendants().OfType<Button>().Where(b => b.Name is not null)
            .ToLookup(b => b.Name!);
        foreach (var name in CaptionButtons)
            Assert.IsAssignableFrom<Avalonia.Media.Geometry>(buttons[name].First().Tag);

        // A maximized window's close button reaches the screen's corner, and the
        // pointer thrown there has to land on it.
        var close = buttons["PART_CloseButton"].First();
        var glyph = close.GetVisualDescendants().OfType<PathIcon>().Single(p => p.Name == "Glyph");
        Assert.Same(close.Tag, glyph.Data);
        // The headless platform doesn't hit-test this layer; what takes the
        // pointer is the template's filled root.
        var surface = Assert.IsType<Panel>(close.GetVisualChildren().Single());
        Assert.NotNull(surface.Background);
        Assert.Equal(new Rect(close.Bounds.Size), surface.Bounds);

        var maximize = buttons["PART_MaximizeButton"].First();
        var shown = maximize.Tag;
        window.WindowState = WindowState.Maximized;
        Settle(window);
        Assert.NotSame(shown, maximize.Tag);
        window.Close();
    });

    [Fact]
    public void Tab_StaysInTheWindow_AndTheShortcutsStillWork() => Headless.Run(() =>
    {
        var (window, vm, _) = ShowWithCaption();

        // Twice round the window's Tab order, which is 16 stops on an empty Home.
        for (var n = 1; n <= 40; n++)
        {
            window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            Settle(window);
            var focused = window.FocusManager?.GetFocusedElement() as Visual;
            Assert.True(focused is not null && window.IsVisualAncestorOf(focused),
                $"Tab {n} left the window: {focused?.GetType().Name} {(focused as Control)?.Name}");
        }

        window.KeyPress(Key.M, RawInputModifiers.Control, PhysicalKey.M, "m");
        Settle(window);
        Assert.True(vm.IsMiniPlayer);
        window.KeyPress(Key.M, RawInputModifiers.Control, PhysicalKey.M, "m");
        Settle(window);
        Assert.False(vm.IsMiniPlayer);

        window.KeyPress(Key.F11, RawInputModifiers.None, PhysicalKey.F11, null);
        Settle(window);
        Assert.Equal(WindowState.FullScreen, window.WindowState);
        window.Close();
    });
}
