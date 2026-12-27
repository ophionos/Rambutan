using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;

namespace Rambutan.App.Controls;

/// <summary>
/// Numbers a list's rows from their position, for surfaces whose items carry no
/// number of their own (a playlist's tracks; an album's come from the catalog).
/// <code>
/// &lt;ListBox controls:RowNumber.IsEnabled="True" … /&gt;
/// &lt;TextBlock Text="{Binding $parent[ListBoxItem].(controls:RowNumber.Number)}" /&gt;
/// </code>
/// The number lives on the container, set when the container is prepared for an
/// item and moved when its index changes, so appended pages (Load more) continue
/// the count and a removed row renumbers the rows after it.
/// </summary>
public static class RowNumber
{
    public static readonly AttachedProperty<bool> IsEnabledProperty =
        AvaloniaProperty.RegisterAttached<ItemsControl, bool>("IsEnabled", typeof(RowNumber));

    /// <summary>The number of the item a container currently shows: its 1-based
    /// position, or its own from <see cref="NumbersProperty"/>.</summary>
    public static readonly AttachedProperty<int> NumberProperty =
        AvaloniaProperty.RegisterAttached<Control, int>("Number", typeof(RowNumber));

    /// <summary>The number of each row, where that isn't its position: a filtered
    /// or sorted playlist's rows keep the ones they have in the playlist. Null for
    /// positions.</summary>
    public static readonly AttachedProperty<IReadOnlyList<int>?> NumbersProperty =
        AvaloniaProperty.RegisterAttached<ItemsControl, IReadOnlyList<int>?>("Numbers", typeof(RowNumber));

    static RowNumber()
    {
        // It arrives after the rows it belongs to.
        NumbersProperty.Changed.AddClassHandler<ItemsControl>((list, _) =>
        {
            foreach (var container in list.GetRealizedContainers())
                SetNumber(container, NumberAt(list, list.IndexFromContainer(container)));
        });
        IsEnabledProperty.Changed.AddClassHandler<ItemsControl>((list, e) =>
        {
            list.ContainerPrepared -= OnPrepared;
            list.ContainerIndexChanged -= OnIndexChanged;
            if (e.NewValue is not true)
                return;
            list.ContainerPrepared += OnPrepared;
            list.ContainerIndexChanged += OnIndexChanged;
        });
    }

    public static bool GetIsEnabled(ItemsControl list) => list.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(ItemsControl list, bool value) => list.SetValue(IsEnabledProperty, value);

    public static int GetNumber(Control container) => container.GetValue(NumberProperty);

    public static void SetNumber(Control container, int value) => container.SetValue(NumberProperty, value);

    public static IReadOnlyList<int>? GetNumbers(ItemsControl list) => list.GetValue(NumbersProperty);

    public static void SetNumbers(ItemsControl list, IReadOnlyList<int>? value) => list.SetValue(NumbersProperty, value);

    private static int NumberAt(ItemsControl list, int index) =>
        GetNumbers(list) is { } numbers && index >= 0 && index < numbers.Count ? numbers[index] : index + 1;

    private static void OnPrepared(object? sender, ContainerPreparedEventArgs e) =>
        SetNumber(e.Container, NumberAt((ItemsControl)sender!, e.Index));

    private static void OnIndexChanged(object? sender, ContainerIndexChangedEventArgs e) =>
        SetNumber(e.Container, NumberAt((ItemsControl)sender!, e.NewIndex));
}
