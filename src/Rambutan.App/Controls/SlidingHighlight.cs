using System;
using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Transformation;

namespace Rambutan.App.Controls;

/// <summary>
/// The fill behind the active entry of a vertical list of buttons. It lies in
/// the same cell as <see cref="Target"/>, under it, and moves to the child with
/// the class "active"; the style gives it the slide, and none under reduced
/// motion. Coming back after no entry was active, it appears in place.
/// </summary>
public sealed class SlidingHighlight : Border
{
    public static readonly StyledProperty<Panel?> TargetProperty =
        AvaloniaProperty.Register<SlidingHighlight, Panel?>(nameof(Target));

    private double _top = double.NaN;
    private bool _wasGone = true;

    public Panel? Target
    {
        get => GetValue(TargetProperty);
        set => SetValue(TargetProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != TargetProperty)
            return;
        if (change.OldValue is Panel old)
            Listen(old, on: false);
        if (change.NewValue is Panel target)
            Listen(target, on: true);
        Place();
    }

    private void Listen(Panel target, bool on)
    {
        if (on)
            target.LayoutUpdated += OnLayoutUpdated;
        else
            target.LayoutUpdated -= OnLayoutUpdated;
        foreach (var child in target.Children)
        {
            if (on)
                child.Classes.CollectionChanged += OnClassesChanged;
            else
                child.Classes.CollectionChanged -= OnClassesChanged;
        }
    }

    private void OnLayoutUpdated(object? sender, EventArgs e)
    {
        Place();
        _wasGone |= !IsVisible;
    }

    private void OnClassesChanged(object? sender, NotifyCollectionChangedEventArgs e) => Place();

    private void Place()
    {
        if (Active() is not { } active)
        {
            // Between two entries too, since one loses the class before the next
            // has it. Only a layout pass without one means it was really gone.
            IsVisible = false;
            return;
        }

        IsVisible = true;
        Height = active.Bounds.Height;
        if (_top == active.Bounds.Y)
        {
            _wasGone = false;
            return;
        }
        _top = active.Bounds.Y;
        var move = TransformOperations.CreateBuilder(1);
        move.AppendTranslate(0, _top);
        if (_wasGone)
            Transitions = null;
        RenderTransform = move.Build();
        if (_wasGone)
            ClearValue(TransitionsProperty);
        _wasGone = false;
    }

    private Control? Active()
    {
        if (Target is null)
            return null;
        foreach (var child in Target.Children)
        {
            if (child.IsVisible && child.Bounds.Height > 0 && child.Classes.Contains("active"))
                return child;
        }
        return null;
    }
}
