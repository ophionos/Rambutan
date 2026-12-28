using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Rambutan.App.Controls;
using Rambutan.App.Services;
using Rambutan.Core.Appearance;

namespace Rambutan.App.Tests;

/// <summary>
/// The app's look for the theme's controls (Styles/Stock.axaml) reaches the
/// theme's template parts by name, and a renamed part keeps the theme's own
/// look without an error: these tests fail then.
/// </summary>
public class StockControlsTests
{
    private static Window Show(params Control[] controls)
    {
        ShellResources.Ensure();
        var panel = new StackPanel();
        panel.Children.AddRange(controls);
        var window = new Window { Width = 400, Height = 500, Content = panel };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static T Part<T>(Visual owner, string name) where T : Control =>
        owner.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static Color ColorOf(IBrush? brush) => Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;

    [Fact]
    public void WhatIsOn_FollowsTheUsersAccent_AndItsTextColour() => Headless.Run(() =>
    {
        var toggle = new ToggleSwitch { IsChecked = true };
        var check = new CheckBox { IsChecked = true };
        var radio = new RadioButton { IsChecked = true };
        var bar = new ProgressBar { Value = 40 };
        var window = Show(toggle, check, radio, bar);
        try
        {
            // Light enough that what is drawn on it is dark.
            var palette = AccentPalette.From(new Rgb(0xF5, 0xE0, 0x50));
            Assert.NotEqual(AccentPalette.White, palette.OnAccent);
            AccentResources.Apply(Application.Current!.Resources, palette);
            Dispatcher.UIThread.RunJobs();

            var accent = Color.FromRgb(palette.Base.R, palette.Base.G, palette.Base.B);
            var on = Color.FromRgb(palette.OnAccent.R, palette.OnAccent.G, palette.OnAccent.B);
            Assert.Equal(accent, ColorOf(Part<Border>(toggle, "SwitchKnobBounds").Background));
            Assert.Equal(on, ColorOf(Part<Ellipse>(toggle, "SwitchKnobOn").Fill));
            Assert.Equal(accent, ColorOf(Part<Border>(check, "NormalRectangle").Background));
            Assert.Equal(on, ColorOf(Part<Avalonia.Controls.Shapes.Path>(check, "CheckGlyph").Fill));
            Assert.Equal(accent, ColorOf(Part<Ellipse>(radio, "CheckOuterEllipse").Fill));
            Assert.Equal(on, ColorOf(Part<Ellipse>(radio, "CheckGlyph").Fill));
            Assert.Equal(accent, ColorOf(Part<Border>(bar, "PART_Indicator").Background));
        }
        finally
        {
            AccentResources.Apply(Application.Current!.Resources, AccentPalette.Default);
            window.Close();
        }
    });

    [Fact]
    public void WhatIsOff_IsSeenAgainstASettingsCard() => Headless.Run(() =>
    {
        var toggle = new ToggleSwitch();
        var check = new CheckBox();
        var radio = new RadioButton();
        var window = Show(toggle, check, radio);

        // A card on the panel: a 4 % white wash over #141418.
        var card = Over(Color.FromArgb(0x0A, 0xFF, 0xFF, 0xFF), new Rgb(0x14, 0x14, 0x18));
        foreach (var brush in new[]
                 {
                     Part<Border>(toggle, "OuterBorder").Background,
                     Part<Border>(check, "NormalRectangle").BorderBrush,
                     Part<Ellipse>(radio, "OuterEllipse").Stroke,
                 })
        {
            Assert.True(AccentPalette.ContrastRatio(Over(ColorOf(brush), card), card) >= 3);
        }
        var track = Over(ColorOf(Part<Border>(toggle, "OuterBorder").Background), card);
        var knob = Part<Ellipse>(toggle, "SwitchKnobOff");
        Assert.True(AccentPalette.ContrastRatio(Over(ColorOf(knob.Fill), track), track) >= 3);
        Assert.Equal(14, knob.Bounds.Width);
        window.Close();
    });

    private static Rgb Over(Color top, Rgb under)
    {
        byte Mix(byte t, byte u) => (byte)Math.Round(u + (t - u) * (top.A / 255.0));
        return new Rgb(Mix(top.R, under.R), Mix(top.G, under.G), Mix(top.B, under.B));
    }

    [Fact]
    public void ADropDown_TicksTheChosenRow_AndOnlyThat() => Headless.Run(() =>
    {
        var box = new ComboBox { ItemsSource = new[] { "One", "Two" }, SelectedIndex = 0 };
        var window = Show(box);
        box.IsDropDownOpen = true;
        Dispatcher.UIThread.RunJobs();
        bool[] Ticks() => [.. Enumerable.Range(0, 2).Select(i => Part<PathIcon>(box.ContainerFromIndex(i)!, "Tick").IsVisible)];
        Assert.Equal([true, false], Ticks());

        box.SelectedIndex = 1;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal([false, true], Ticks());
        window.Close();
    });

    [Fact]
    public void AMenusHeading_IsNamed_AndTheArrowKeysPassIt() => Headless.Run(() =>
    {
        var owner = new Button { Content = "Open" };
        var window = Show(owner);
        var heading = new MenuHeading("Instant Crush", "Daft Punk", null);
        var first = new MenuItem { Header = "Play next" };
        var last = new MenuItem { Header = "Share" };
        var flyout = new MenuFlyout { Items = { heading, new Separator(), first, last } };
        flyout.ShowAt(owner);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Instant Crush, Daft Punk", AutomationProperties.GetName(heading));
        Assert.Equal("Artist", AutomationProperties.GetName(new MenuHeading("Artist", null, null)));
        Assert.Contains(heading.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Instant Crush" && t.IsEffectivelyVisible);

        first.Focus();
        foreach (var expected in new[] { last, first })
        {
            window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            Dispatcher.UIThread.RunJobs();
            Assert.True(expected.IsFocused, (string)expected.Header!);
        }
        flyout.Hide();
        window.Close();
    });

    [Fact]
    public void ALoadingBar_StandsStillUnderReducedMotion() => Headless.Run(() =>
    {
        var bar = new ProgressBar { IsIndeterminate = true, Width = 100 };
        var window = Show(bar);
        var pulse = Part<Border>(bar, "Pulse");
        Assert.True(pulse.IsAnimating(Visual.OpacityProperty));

        window.Classes.Add("reducedmotion");
        Dispatcher.UIThread.RunJobs();
        Assert.False(pulse.IsAnimating(Visual.OpacityProperty));
        Assert.True(pulse.IsVisible);
        Assert.Equal(100, pulse.Bounds.Width);
        window.Close();
    });

    [Fact]
    public void TheFocusRing_HasTheControlsCorners() => Headless.Run(() =>
    {
        var box = new Button { Content = "Box", CornerRadius = new CornerRadius(4) };
        var pill = new Button { Content = "Pill" };
        var window = Show(box, pill);
        foreach (var (button, radius) in new[] { (box, 4.0), (pill, 999.0) })
        {
            button.Focus(NavigationMethod.Tab);
            Dispatcher.UIThread.RunJobs();
            var ring = AdornerLayer.GetAdornerLayer(button)!.GetVisualDescendants().OfType<FocusRing>().Single();
            Assert.Equal(new CornerRadius(radius), ring.CornerRadius);
            Assert.Equal(button.Bounds.Size, ring.Bounds.Size);
        }
        window.Close();
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AMenuFadesIn_UnlessTheMainWindowReducesMotion(bool reducedMotion) => Headless.Run(() =>
    {
        ShellResources.Ensure();
        PopupFade.Install();
        var main = new Window { Width = 300, Height = 300 };
        main.Classes.Set("reducedmotion", reducedMotion);
        main.Show();
        var menu = new ContextMenu { Items = { new MenuItem { Header = "One" } } };
        var owner = new Button { Content = "Owner", ContextMenu = menu };
        var dialog = new Window { Width = 200, Height = 200, Content = owner };
        dialog.Show(main);
        dialog.UpdateLayout();

        menu.Open(owner);
        var popup = menu.FindLogicalAncestorOfType<Popup>()!;
        Assert.Equal(!reducedMotion, PopupFade.Fades(popup));
        // A tooltip has its theme's own fade.
        Assert.False(PopupFade.Fades(new Popup { Child = new ToolTip() }));
        menu.Close();
        dialog.Close();
        main.Close();
    });
}
