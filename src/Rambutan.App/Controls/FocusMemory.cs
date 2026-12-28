using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Rambutan.App.ViewModels;

namespace Rambutan.App.Controls;

/// <summary>
/// Keeps which of a page's controls had the focus on its view model, so Back returns to
/// the card or row that was opened. A page's view is built anew on each visit, so the
/// control is known by what it shows, not by itself. The focus goes back only when it
/// was in the page being left, or nowhere: Back pressed on its button leaves it there.
/// </summary>
public sealed class FocusMemory
{
    /// <summary>A page that loads or scrolls to its old place takes a few layouts to
    /// have the control again; after this many looks it isn't coming.</summary>
    private const int Looks = 20;
    private static readonly TimeSpan Between = TimeSpan.FromMilliseconds(50);

    private readonly TopLevel _top;
    private readonly Control _host;
    private readonly NavigationService _navigation;
    private bool _goesBack;
    private int _visit;

    private FocusMemory(TopLevel top, Control host, NavigationService navigation)
    {
        _top = top;
        _host = host;
        _navigation = navigation;
        navigation.PropertyChanging += OnChanging;
        navigation.PropertyChanged += OnChanged;
    }

    /// <param name="host">What shows <see cref="NavigationService.Current"/>.</param>
    public static FocusMemory Attach(TopLevel top, Control host, NavigationService navigation) =>
        new(top, host, navigation);

    private InputElement? Focused => _top.FocusManager?.GetFocusedElement() as InputElement;

    private void OnChanging(object? sender, PropertyChangingEventArgs e)
    {
        if (e.PropertyName != nameof(NavigationService.Current))
            return;
        var focused = Focused;
        var inPage = focused is not null && _host.IsVisualAncestorOf(focused);
        // A page opened with nothing focused in it leaves the focus nowhere.
        _goesBack = inPage || focused is null || ReferenceEquals(focused, _top);
        if (_navigation.Current is not { } page || !inPage)
            return;
        var how = focused!.Classes.Contains(":focus-visible") ? NavigationMethod.Tab : NavigationMethod.Unspecified;
        var at = Alike(page, focused.GetType(), focused.Name, focused.DataContext).ToList().IndexOf(focused);
        page.SavedFocus = at < 0 ? null : new PageFocus(focused.GetType(), focused.Name, focused.DataContext, at, how);
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(NavigationService.Current))
            return;
        var visit = ++_visit;
        if (_goesBack && _navigation.Current is { SavedFocus: { } saved } page)
            Look(page, saved, visit, Looks, null);
    }

    private void Look(ViewModelBase page, PageFocus saved, int visit, int left, InputElement? expected) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (visit != _visit)
                return;
            var focused = Focused;
            // Moved on by the user meanwhile. A page's own first focus isn't theirs.
            if (left < Looks && focused is not null && focused != expected && focused.IsEffectivelyVisible)
                return;
            if (Alike(page, saved.Type, saved.Name, saved.Shows).ElementAtOrDefault(saved.At) is { } control &&
                control.Focus(saved.How))
            {
                // A list shows its place by the selection, not the focus alone.
                if (control is ListBoxItem row)
                    row.IsSelected = true;
                return;
            }
            if (left > 0)
                DispatcherTimer.RunOnce(() => Look(page, saved, visit, left - 1, focused), Between);
        }, DispatcherPriority.Background);

    private IEnumerable<InputElement> Alike(ViewModelBase page, Type type, string? name, object? shows) =>
        _host.GetVisualDescendants().OfType<UserControl>().FirstOrDefault(v => ReferenceEquals(v.DataContext, page))
            ?.GetVisualDescendants().OfType<InputElement>()
            .Where(c => c.GetType() == type && c.Name == name && ReferenceEquals(c.DataContext, shows) &&
                        c.Focusable && c.IsEffectivelyVisible && c.IsEffectivelyEnabled)
        ?? [];
}

/// <summary>A focused control as <see cref="FocusMemory"/> finds it again: the
/// <paramref name="At"/>th of its type and name that shows <paramref name="Shows"/>.</summary>
public sealed record PageFocus(Type Type, string? Name, object? Shows, int At, NavigationMethod How);
