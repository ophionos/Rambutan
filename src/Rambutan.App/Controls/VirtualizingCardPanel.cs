using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Rambutan.Core.Layout;

namespace Rambutan.App.Controls;

/// <summary>
/// The items panel of a long grid of equal cards inside a page's ScrollViewer. It
/// builds only the rows in view and one spare row at each edge
/// (<see cref="CardGrid"/>), and its height is that of all of them, so the scroll
/// bar, the paging and <see cref="ScrollMemory"/> see the whole grid.
/// The card that last had the focus stays built wherever the page scrolls: an
/// arrow key goes on from it, and Tab comes back to it (<see cref="RovingFocus"/>).
/// All cards take the size of the largest one measured.
/// </summary>
public class VirtualizingCardPanel : VirtualizingPanel
{
    public static readonly StyledProperty<double> ItemSpacingProperty =
        AvaloniaProperty.Register<VirtualizingCardPanel, double>(nameof(ItemSpacing));

    public static readonly StyledProperty<double> LineSpacingProperty =
        AvaloniaProperty.Register<VirtualizingCardPanel, double>(nameof(LineSpacing));

    private static readonly AttachedProperty<object?> RecycleKeyProperty =
        AvaloniaProperty.RegisterAttached<VirtualizingCardPanel, Control, object?>("RecycleKey");

    private readonly SortedDictionary<int, Control> _built = [];
    private readonly List<Control> _spare = [];
    private Rect _viewport;
    private Size _card;
    private CardGrid _grid;
    private Control? _lastFocused;
    private (int First, int End) _wanted;

    static VirtualizingCardPanel() =>
        AffectsMeasure<VirtualizingCardPanel>(ItemSpacingProperty, LineSpacingProperty);

    public VirtualizingCardPanel()
    {
        EffectiveViewportChanged += OnEffectiveViewportChanged;
        AddHandler(GotFocusEvent, OnChildGotFocus, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    /// <summary>The gap between two cards in a row.</summary>
    public double ItemSpacing
    {
        get => GetValue(ItemSpacingProperty);
        set => SetValue(ItemSpacingProperty, value);
    }

    /// <summary>The gap between two rows.</summary>
    public double LineSpacing
    {
        get => GetValue(LineSpacingProperty);
        set => SetValue(LineSpacingProperty, value);
    }

    /// <summary>
    /// The cards an arrow key, Home or End can go to from <paramref name="from"/>,
    /// built if they weren't. Null when <paramref name="from"/> isn't in a card here.
    /// </summary>
    public IReadOnlyList<Control>? Reachable(Visual from, Key key)
    {
        if (CardOf(from) is not { } card || IndexFromContainer(card) is var index && index < 0)
            return null;

        var range = key switch
        {
            Key.Home => (0, 1),
            Key.End => (_grid.Count - 1, _grid.Count),
            Key.Up => _grid.Around(index, 1, 0),
            Key.Down => _grid.Around(index, 0, 1),
            _ => _grid.Around(index, 0, 0),
        };
        return Build(range);
    }

    /// <summary>Lays out now with these cards built too. They stay until the next
    /// layout, by when the focus or the scroll position holds them.</summary>
    private List<Control> Build((int First, int End) range)
    {
        _wanted = range;
        InvalidateMeasure();
        UpdateLayout();
        _wanted = default;
        InvalidateMeasure();
        return _built.Where(b => b.Key >= range.First && b.Key < range.End).Select(b => b.Value).ToList();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var count = Items.Count;
        if (count == 0)
        {
            RecycleAll();
            _grid = default;
            return default;
        }

        if (_card == default)
        {
            MeasureCard(Realize(0));
        }

        // Again when a card turns out larger than those before it.
        Size before;
        do
        {
            before = _card;
            _grid = CardGrid.Fit(count, availableSize.Width, _card.Width, _card.Height, ItemSpacing, LineSpacing);
            var view = _grid.InView(_viewport.Top, _viewport.Bottom);

            foreach (var index in _built.Keys.ToArray())
            {
                if (!Within(index, view) && !Within(index, _wanted) && !ReferenceEquals(_built[index], _lastFocused))
                    Recycle(index);
            }
            for (var i = view.First; i < view.End; i++)
                Realize(i);
            for (var i = _wanted.First; i < Math.Min(_wanted.End, count); i++)
                Realize(i);
            foreach (var card in _built.Values)
                MeasureCard(card);
        }
        while (_card != before);

        KeepInOrder();
        return new Size(
            double.IsFinite(availableSize.Width) ? availableSize.Width : _card.Width,
            _grid.Height);
    }

    private static bool Within(int index, (int First, int End) range) => index >= range.First && index < range.End;

    private void MeasureCard(Control card)
    {
        card.Measure(Size.Infinity);
        _card = new Size(
            Math.Max(_card.Width, card.DesiredSize.Width), Math.Max(_card.Height, card.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var (index, card) in _built)
        {
            var (x, y) = _grid.PositionOf(index);
            card.Arrange(new Rect(x, y, _card.Width, _card.Height));
        }
        return finalSize;
    }

    /// <summary>The children in the items' order, the hidden spare ones last: Tab
    /// and a screen reader go by it. A move, unlike a removal, leaves the card
    /// attached.</summary>
    private void KeepInOrder()
    {
        var at = 0;
        foreach (var card in _built.Values)
        {
            if (!ReferenceEquals(Children[at], card))
                Children.Move(Children.IndexOf(card), at);
            at++;
        }
    }

    private Control Realize(int index)
    {
        if (_built.TryGetValue(index, out var built))
            return built;

        var item = Items[index];
        var generator = ItemContainerGenerator!;
        // A catalog entry is never a control, so each one takes a container.
        generator.NeedsContainer(item, index, out var key);
        var spareAt = _spare.FindLastIndex(c => Equals(c.GetValue(RecycleKeyProperty), key));
        Control card;
        if (spareAt >= 0)
        {
            card = _spare[spareAt];
            _spare.RemoveAt(spareAt);
            card.SetCurrentValue(IsVisibleProperty, true);
            generator.PrepareItemContainer(card, item, index);
        }
        else
        {
            card = generator.CreateContainer(item, index, key);
            card.SetValue(RecycleKeyProperty, key);
            generator.PrepareItemContainer(card, item, index);
            AddInternalChild(card);
        }
        _built[index] = card;
        generator.ItemContainerPrepared(card, item, index);
        return card;
    }

    private void Recycle(int index)
    {
        if (!_built.Remove(index, out var card))
            return;
        if (ReferenceEquals(card, _lastFocused))
            _lastFocused = null;
        ItemContainerGenerator!.ClearItemContainer(card);
        card.SetCurrentValue(IsVisibleProperty, false);
        _spare.Add(card);
    }

    private void RecycleAll()
    {
        foreach (var index in _built.Keys.ToArray())
            Recycle(index);
    }

    protected override void OnItemsChanged(IReadOnlyList<object?> items, NotifyCollectionChangedEventArgs e)
    {
        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add:
                Shift(e.NewStartingIndex, e.NewItems!.Count);
                break;
            case NotifyCollectionChangedAction.Remove:
                for (var i = 0; i < e.OldItems!.Count; i++)
                    Recycle(e.OldStartingIndex + i);
                Shift(e.OldStartingIndex, -e.OldItems.Count);
                break;
            case NotifyCollectionChangedAction.Replace:
                for (var i = 0; i < e.OldItems!.Count; i++)
                    Recycle(e.OldStartingIndex + i);
                break;
            default:
                RecycleAll();
                break;
        }
        InvalidateMeasure();
    }

    private void Shift(int from, int by)
    {
        var moved = _built.Where(b => b.Key >= from).ToArray();
        foreach (var (index, _) in moved)
            _built.Remove(index);
        foreach (var (index, card) in moved)
        {
            _built[index + by] = card;
            ItemContainerGenerator!.ItemContainerIndexChanged(card, index, index + by);
        }
    }

    private void OnEffectiveViewportChanged(object? sender, EffectiveViewportChangedEventArgs e)
    {
        var before = _grid.InView(_viewport.Top, _viewport.Bottom);
        _viewport = e.EffectiveViewport;
        if (_grid.InView(_viewport.Top, _viewport.Bottom) != before)
            InvalidateMeasure();
    }

    private void OnChildGotFocus(object? sender, FocusChangedEventArgs e)
    {
        if (e.Source is not Visual source || CardOf(source) is not { } card || ReferenceEquals(card, _lastFocused))
            return;
        // The card that had it before may be far from the view.
        _lastFocused = card;
        InvalidateMeasure();
    }

    private Control? CardOf(Visual source) =>
        source.GetSelfAndVisualAncestors().OfType<Control>().FirstOrDefault(c => ReferenceEquals(c.GetVisualParent(), this));

    protected override Control? ScrollIntoView(int index)
    {
        if (index < 0 || index >= Items.Count)
            return null;
        var card = Build((index, index + 1)).FirstOrDefault();
        card?.BringIntoView();
        return card;
    }

    protected override Control? ContainerFromIndex(int index) => _built.GetValueOrDefault(index);

    protected override int IndexFromContainer(Control container)
    {
        foreach (var (index, card) in _built)
        {
            if (ReferenceEquals(card, container))
                return index;
        }
        return -1;
    }

    protected override IEnumerable<Control> GetRealizedContainers() => _built.Values;

    // RovingFocus moves the focus: it knows the play button inside a card too.
    protected override IInputElement? GetControl(NavigationDirection direction, IInputElement? from, bool wrap) => null;
}
