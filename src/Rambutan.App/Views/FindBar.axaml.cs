using System;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Rambutan.App.Localization;
using Rambutan.App.ViewModels;

namespace Rambutan.App.Views;

/// <summary>
/// The filter field and the sort button at the head of a page's long list, over
/// its <see cref="ListFinder"/>. Ctrl+F comes to the field
/// (<see cref="Controls.PageFilter"/>). Esc empties it, and on an empty field
/// goes to the list, as Enter and Down do.
/// </summary>
public partial class FindBar : UserControl
{
    /// <summary>The list, or the cards, it filters.</summary>
    public static readonly StyledProperty<Control?> ListProperty =
        AvaloniaProperty.Register<FindBar, Control?>(nameof(List));

    private const double FieldWidth = 260;
    private const double FieldMinWidth = 140;

    /// <summary>Held for the "12 of 140 shown" even while it is empty, or the field
    /// would shrink under what is typed.</summary>
    private const double StatusWidth = 124;

    private readonly MenuFlyout _sorts = new() { Placement = PlacementMode.BottomEdgeAlignedLeft };
    private ListFinder? _finder;

    public FindBar()
    {
        InitializeComponent();
        // Tunnel: the field takes Down for its caret.
        Field.AddHandler(KeyDownEvent, OnFieldKeyDown, RoutingStrategies.Tunnel);
        // The button goes with the text, and the focus with it.
        ClearButton.Click += (_, _) => Field.Focus();
        SortButton.Click += OnSortClick;
        Strings.WhenChanged(this, static bar => bar.NameSort());
    }

    public Control? List
    {
        get => GetValue(ListProperty);
        set => SetValue(ListProperty, value);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (VisualRoot is not null || _finder is not null)
            Watch(DataContext as ListFinder);
    }

    // The finder lives with its page's view model, longer than this view.
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Watch(DataContext as ListFinder);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Watch(null);
    }

    private void Watch(ListFinder? finder)
    {
        if (ReferenceEquals(finder, _finder))
            return;
        if (_finder is not null)
        {
            _finder.Replaced -= ScrollToTop;
            _finder.PropertyChanged -= OnFinderChanged;
        }
        _finder = finder;
        if (_finder is not null)
        {
            _finder.Replaced += ScrollToTop;
            _finder.PropertyChanged += OnFinderChanged;
        }
        NameSort();
    }

    private void OnFinderChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ListFinder.SortName))
            NameSort();
    }

    private void NameSort() =>
        AutomationProperties.SetName(SortButton, _finder is null
            ? null
            : Strings.Format("find.sort.name", ("order", _finder.SortName)));

    /// <summary>The field gives way on a narrow pane, then the count goes under it; the sort
    /// button keeps its size.</summary>
    protected override Size MeasureOverride(Size availableSize)
    {
        if (!double.IsInfinity(availableSize.Width))
        {
            SortButton.Measure(availableSize);
            var room = availableSize.Width - (SortButton.IsVisible ? SortButton.DesiredSize.Width : 0);
            var below = room < FieldMinWidth + StatusWidth;
            Field.Width = Math.Clamp(below ? room : room - StatusWidth, FieldMinWidth, FieldWidth);
            Grid.SetRow(StatusLine, below ? 1 : 0);
            Grid.SetColumn(StatusLine, below ? 0 : 2);
            Grid.SetColumnSpan(StatusLine, below ? 3 : 1);
            StatusLine.Margin = below ? new Thickness(12, 6, 0, 0) : new Thickness(12, 0, 0, 0);
        }
        return base.MeasureOverride(availableSize);
    }

    private ScrollViewer? Scroller =>
        List is ListBox list ? list.Scroll as ScrollViewer : List?.FindAncestorOfType<ScrollViewer>(includeSelf: true);

    private void ScrollToTop()
    {
        if (Scroller is { } scroll)
            scroll.Offset = scroll.Offset.WithY(0);
    }

    private void OnFieldKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || _finder is null)
            return;
        switch (e.Key)
        {
            // Blank text filters nothing, but Esc empties it all the same.
            case Key.Escape when !string.IsNullOrEmpty(Field.Text):
                Field.Text = "";
                break;
            case Key.Escape or Key.Enter or Key.Down:
                _ = FocusListAsync(_finder);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    /// <summary>To the selected row, else the first, once the list shows what was
    /// typed; with none to go to, the focus stays.</summary>
    private async Task FocusListAsync(ListFinder finder)
    {
        await finder.Settled;
        if (!ReferenceEquals(finder, _finder) || !Field.IsFocused)
            return;
        if (List is ListBox list)
        {
            if (list.ItemCount == 0)
                return;
            if (list.SelectedIndex < 0)
                list.SelectedIndex = 0;
            list.ScrollIntoView(list.SelectedIndex);
            list.UpdateLayout();
            list.ContainerFromIndex(list.SelectedIndex)?.Focus(NavigationMethod.Tab);
            return;
        }
        List?.UpdateLayout();
        List?.GetVisualDescendants().OfType<InputElement>()
            .FirstOrDefault(c => c.Focusable && KeyboardNavigation.GetIsTabStop(c) && c.IsEffectivelyVisible && c.IsEffectivelyEnabled)
            ?.Focus(NavigationMethod.Tab);
    }

    // Filled before it shows, as ActionRow's: a menu filled from its Opening
    // event reported open and never appeared on X11.
    private void OnSortClick(object? sender, RoutedEventArgs e)
    {
        if (_sorts.IsOpen)
        {
            _sorts.Hide();
            return;
        }
        _sorts.Items.Clear();
        foreach (var entry in BuildSorts())
            _sorts.Items.Add(entry);
        _sorts.ShowAt(SortButton);
    }

    internal MenuItem[] BuildSorts() => _finder is not { } finder ? [] : finder.Choices
        .Select(choice =>
        {
            var item = new MenuItem
            {
                Header = choice.Name,
                ToggleType = MenuItemToggleType.Radio,
                IsChecked = choice.IsCurrent,
            };
            item.Click += (_, _) => finder.Sort = choice.Sort;
            return item;
        })
        .ToArray();
}
