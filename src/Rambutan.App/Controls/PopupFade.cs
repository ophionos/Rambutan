using System;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.LogicalTree;
using Avalonia.Rendering.Composition;

namespace Rambutan.App.Controls;

/// <summary>
/// Menus, drop-downs and flyouts fade in as they open. The compositor runs it:
/// a style's animation draws the first frame at full opacity, and doesn't run
/// again for a menu that opens a second time.
/// </summary>
public static class PopupFade
{
    private static readonly TimeSpan Duration = TimeSpan.FromMilliseconds(120);
    private static bool _installed;

    /// <summary>For every popup of the process, from here on.</summary>
    public static void Install()
    {
        if (_installed)
            return;
        _installed = true;
        // After Popup's own handler, which attaches the child to its window.
        Popup.IsOpenProperty.Changed.AddClassHandler<Popup>(static (popup, change) =>
        {
            if (change.NewValue is true && Fades(popup))
                Start(popup.Child!);
        });
    }

    /// <summary>Not a tooltip, whose theme fades it, and nothing under reduced
    /// motion, which only the main window carries: a dialog's owner says it.</summary>
    internal static bool Fades(Popup popup)
    {
        if (popup.Child is null or ToolTip)
            return false;
        for (var window = popup.FindLogicalAncestorOfType<Window>(); window is not null; window = window.Owner as Window)
        {
            if (window.Classes.Contains("reducedmotion"))
                return false;
        }
        return true;
    }

    private static void Start(Control child)
    {
        // Without a compositing desktop a popup's window is opaque, and white
        // where nothing is drawn yet: a fade there would be a flash.
        if (TopLevel.GetTopLevel(child) is PopupRoot root && root.ActualTransparencyLevel == WindowTransparencyLevel.None)
            return;
        if (ElementComposition.GetElementVisual(child) is not { } visual)
            return;
        var fade = visual.Compositor.CreateScalarKeyFrameAnimation();
        fade.Duration = Duration;
        fade.InsertKeyFrame(0, 0);
        fade.InsertKeyFrame(1, 1, new CubicEaseOut());
        visual.StartAnimation("Opacity", fade);
    }
}
