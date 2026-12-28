using System;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Rambutan.App.Controls;

/// <summary>
/// Delete removes a ListBox's selected row through <c>Command</c>, which gets the
/// row's item. The selection and the focus go to the row that takes its place, so
/// Delete can be pressed again; a row the command leaves in the list keeps both.
/// </summary>
public static class ItemRemoval
{
    public static readonly AttachedProperty<ICommand?> CommandProperty =
        AvaloniaProperty.RegisterAttached<ListBox, ICommand?>("Command", typeof(ItemRemoval));

    static ItemRemoval()
    {
        CommandProperty.Changed.AddClassHandler<ListBox>((list, e) =>
        {
            list.RemoveHandler(InputElement.KeyDownEvent, OnKeyDown);
            if (e.NewValue is not null)
                list.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Bubble);
        });
    }

    public static ICommand? GetCommand(ListBox control) => control.GetValue(CommandProperty);
    public static void SetCommand(ListBox control, ICommand? value) => control.SetValue(CommandProperty, value);

    private static void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key != Key.Delete || e.KeyModifiers != KeyModifiers.None ||
            sender is not ListBox { SelectedItem: { } item } list ||
            GetCommand(list) is not { } command || !command.CanExecute(item))
        {
            return;
        }

        e.Handled = true;
        var index = list.SelectedIndex;
        command.Execute(item);
        // The queue's rows follow its model in a pass posted later.
        Dispatcher.UIThread.Post(() => SelectReplacement(list, item, index), DispatcherPriority.Background);
    }

    private static void SelectReplacement(ListBox list, object item, int index)
    {
        if (list.ItemCount == 0 || list.Items.Contains(item))
            return;

        index = Math.Min(index, list.ItemCount - 1);
        list.SelectedIndex = index;
        list.ScrollIntoView(index);
        list.UpdateLayout();
        list.ContainerFromIndex(index)?.Focus(NavigationMethod.Directional);
    }
}
