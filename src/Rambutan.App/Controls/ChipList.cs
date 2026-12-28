using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Interactivity;

namespace Rambutan.App.Controls;

/// <summary>
/// A row of chips or segments (Search filters, Library tabs): exactly one is on, and it
/// is bound with <see cref="Chosen"/>, never <c>SelectedItem</c>.
///
/// A plain <see cref="ListBox"/> lets Ctrl+click or Ctrl+Space clear the selected
/// item, and with <c>AlwaysSelected</c> it then jumps to the first one, so the page
/// silently switched filters. Here any gesture on the chip that is already on does
/// nothing; picking another chip and the arrow keys work as in a ListBox.
///
/// It also selects the first one whenever its items arrive before the selection, and a
/// two-way binding wrote that to the view model: coming back to Search on Songs ran a
/// search of All, then another of Songs.
/// </summary>
public sealed class ChipList : ListBox
{
    public static readonly StyledProperty<object?> ChosenProperty =
        AvaloniaProperty.Register<ChipList, object?>(nameof(Chosen), defaultBindingMode: BindingMode.TwoWay);

    // The selection moves for the list's own reasons, not the user's.
    private int _settling;

    public ChipList()
    {
        SelectionMode = SelectionMode.AlwaysSelected;
        SelectionChanged += (_, _) =>
        {
            if (_settling == 0 && SelectedItem is { } item)
                SetCurrentValue(ChosenProperty, item);
        };
    }

    public object? Chosen
    {
        get => GetValue(ChosenProperty);
        set => SetValue(ChosenProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(ListBox);

    public override bool UpdateSelectionFromEvent(Control container, RoutedEventArgs eventArgs) =>
        container is ListBoxItem { IsSelected: true } || base.UpdateSelectionFromEvent(container, eventArgs);

    protected override void OnDataContextBeginUpdate()
    {
        _settling++;
        base.OnDataContextBeginUpdate();
    }

    protected override void OnDataContextEndUpdate()
    {
        base.OnDataContextEndUpdate();
        ShowChosen();
        _settling--;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property != ItemsSourceProperty && change.Property != ChosenProperty)
        {
            base.OnPropertyChanged(change);
            return;
        }
        _settling++;
        base.OnPropertyChanged(change);
        ShowChosen();
        _settling--;
    }

    private void ShowChosen()
    {
        if (Chosen is { } chosen && !Equals(SelectedItem, chosen) && Items.Contains(chosen))
            SelectedItem = chosen;
    }
}
