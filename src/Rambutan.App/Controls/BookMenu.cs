using Avalonia;
using Avalonia.Controls;
using Rambutan.App.ViewModels;

namespace Rambutan.App.Controls;

/// <summary>
/// An audiobook card's context menu (<see cref="AudiobookActions.MenuFor"/>):
/// <code>
/// &lt;Panel controls:BookMenu.Card="{Binding}" /&gt;
/// </code>
/// The flyout and its keyboard route are <see cref="ContextMenuHost"/>'s.
/// </summary>
public static class BookMenu
{
    public static readonly AttachedProperty<BookCardViewModel?> CardProperty =
        AvaloniaProperty.RegisterAttached<Control, BookCardViewModel?>("Card", typeof(BookMenu));

    static BookMenu()
    {
        ContextMenuHost.AddSource(
            owner => GetCard(owner) is { } card ? card.Actions.MenuFor(card) : [],
            owner => GetCard(owner) is { } card ? new MenuHeading(card.Title, card.Authors, card.CoverUrl) : null);
        CardProperty.Changed.AddClassHandler<Control>((control, e) =>
        {
            if (e.NewValue is not null)
                ContextMenuHost.Install(control);
        });
    }

    public static BookCardViewModel? GetCard(Control control) => control.GetValue(CardProperty);
    public static void SetCard(Control control, BookCardViewModel? value) => control.SetValue(CardProperty, value);
}
