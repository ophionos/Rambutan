using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Rambutan.App.Controls;
using Xunit;

namespace Rambutan.App.Tests;

public class SlidingHighlightTests
{
    private static readonly string[] Names = ["one", "two", "three"];

    private static void Run(bool reducedMotion, Action<Window, SlidingHighlight, Button[]> check) => Headless.Run(() =>
    {
        ShellResources.Ensure();
        var buttons = Names.Select(n => new Button { Content = n, Height = 40 }).ToArray();
        var list = new StackPanel();
        list.Children.AddRange(buttons);
        var highlight = new SlidingHighlight { Target = list };
        var window = new Window { Width = 200, Height = 300, Content = new Panel { Children = { highlight, list } } };
        window.Classes.Set("reducedmotion", reducedMotion);
        window.Show();
        Settle(window);
        check(window, highlight, buttons);
        window.Close();
    });

    private static void Settle(Window window)
    {
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static double Top(SlidingHighlight highlight) => highlight.RenderTransform?.Value.M32 ?? 0;

    [Fact]
    public void ItLiesUnderTheActiveEntry_AndHidesWithoutOne() => Run(reducedMotion: true, (window, highlight, buttons) =>
    {
        Assert.False(highlight.IsVisible);

        buttons[2].Classes.Add("active");
        Settle(window);
        Assert.True(highlight.IsVisible);
        Assert.Equal(buttons[2].Bounds.Y, Top(highlight));
        Assert.Equal(40, highlight.Bounds.Height);

        buttons[2].Classes.Remove("active");
        buttons[0].Classes.Add("active");
        Settle(window);
        Assert.Equal(0, Top(highlight));

        buttons[0].Classes.Remove("active");
        Settle(window);
        Assert.False(highlight.IsVisible);
    });

    [Fact]
    public void AnEntryAboveComingOrGoing_TakesItAlong() => Run(reducedMotion: true, (window, highlight, buttons) =>
    {
        buttons[2].Classes.Add("active");
        Settle(window);
        buttons[0].IsVisible = false;
        Settle(window);
        Assert.Equal(40, Top(highlight));
    });

    [Fact]
    public void ItSlidesBetweenEntries_ButComesBackInPlace() => Run(reducedMotion: false, (window, highlight, buttons) =>
    {
        buttons[0].Classes.Add("active");
        Settle(window);
        Assert.NotNull(highlight.Transitions);

        buttons[0].Classes.Remove("active");
        buttons[2].Classes.Add("active");
        Assert.True(Top(highlight) < 80);

        buttons[2].Classes.Remove("active");
        Settle(window);
        buttons[1].Classes.Add("active");
        Assert.Equal(40, Top(highlight));
        Assert.NotNull(highlight.Transitions);
    });

    [Fact]
    public void ReducedMotion_HasNoSlide() =>
        Run(reducedMotion: true, (_, highlight, _) => Assert.Null(highlight.Transitions));
}
