using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace Rambutan.App.Controls;

/// <summary>One line of a <see cref="ChoiceMenu"/>.</summary>
/// <param name="Detail">Shown before the label (a chapter's time).</param>
public sealed record Choice(string Label, bool IsChosen, Action Choose, string? Detail = null);

/// <summary>A button's menu of choices of which one holds, made anew each time it
/// opens. It opens on the one that holds, which a long list scrolls to.</summary>
public static class ChoiceMenu
{
    /// <summary>The menu's own widest is 456, with its mark and padding.</summary>
    private const double MaxLabel = 380;

    public static void Attach(Button button, Func<IReadOnlyList<Choice>> choices) =>
        button.Click += (_, _) =>
        {
            var items = choices().Select(ItemFor).ToList();
            if (items.Count == 0)
                return;
            var menu = new MenuFlyout { Placement = PlacementMode.Top, ItemsSource = items };
            menu.Opened += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                if (items.FirstOrDefault(i => i.IsChecked) is not { } chosen)
                    return;
                chosen.BringIntoView();
                chosen.Focus();
            }, DispatcherPriority.Loaded);
            menu.ShowAt(button);
        };

    private static MenuItem ItemFor(Choice choice)
    {
        var text = choice.Detail is { } detail ? $"{detail}   {choice.Label}" : choice.Label;
        var item = new MenuItem
        {
            Header = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = MaxLabel },
            ToggleType = MenuItemToggleType.Radio,
            IsChecked = choice.IsChosen,
        };
        AutomationProperties.SetName(item, text);
        item.Click += (_, _) => choice.Choose();
        return item;
    }
}
