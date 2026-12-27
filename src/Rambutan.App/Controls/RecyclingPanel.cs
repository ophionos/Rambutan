using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Rambutan.Core.Layout;

namespace Rambutan.App.Controls;

/// <summary>
/// An items panel for equal items in a ScrollViewer that builds only those in view
/// and a few spare ones (<see cref="CardGrid"/>); its size is that of all of them,
/// so the scroll bar, the paging and <see cref="ScrollMemory"/> see the whole list.
/// All items take the size of the largest one measured.
/// <para>
/// An item that leaves the view is hidden, still attached and with its content,
/// and the next one to come in takes it over: only its bindings change. Avalonia's
/// own panels take the container out of the tree and clear its content, so each
/// row scrolled in is built and styled anew, about ten times the work. What an
/// item shows must therefore follow its DataContext.
/// </para>
/// </summary>
public abstract class RecyclingPanel : VirtualizingPanel
{
    private static readonly AttachedProperty<object?> RecycleKeyProperty =
        AvaloniaProperty.RegisterAttached<RecyclingPanel, Control, object?>("RecycleKey");

    private readonly SortedDictionary<int, Control> _built = [];
    private readonly List<Control> _spare = [];
    private Size _cell;
    private (int First, int End) _wanted;
    private bool _inLayout;

    protected RecyclingPanel()
    {
        EffectiveViewportChanged += OnEffectiveViewportChanged;
        AddHandler(GotFocusEvent, OnChildGotFocus, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    protected CardGrid Grid { get; private set; }

    protected Size Cell => _cell;

    protected Rect Viewport { get; private set; }

    /// <summary>The item that last had the focus. It stays built wherever the list
    /// scrolls: an arrow key goes on from it, and Tab comes back to it.</summary>
    protected Control? LastFocused { get; private set; }

    protected abstract CardGrid FitGrid(int count, Size available, Size cell);

    /// <summary>What an item is measured with.</summary>
    protected abstract Size ItemConstraint(Size available);

    /// <summary>The items to build for a viewport.</summary>
    protected abstract (int First, int End) InView(CardGrid grid, Rect viewport);

    protected abstract Rect PlaceOf(int index, Size final);

    protected abstract Size TotalSize(Size available);

    /// <summary>The items <paramref name="key"/> can reach from the one at
    /// <paramref name="index"/>.</summary>
    protected abstract (int First, int End) Around(int index, Key key);

    /// <summary>Whether an item out of view stays built.</summary>
    protected virtual bool Keeps(Control card) => ReferenceEquals(card, LastFocused);

    protected virtual void OnRecycled(Control card)
    {
    }

    /// <summary>
    /// The items an arrow key, Home or End can go to from <paramref name="from"/>,
    /// built if they weren't. Null when <paramref name="from"/> isn't in an item here.
    /// </summary>
    public IReadOnlyList<Control>? Reachable(Visual from, Key key)
    {
        if (CardOf(from) is not { } card || IndexFromContainer(card) is var index && index < 0)
            return null;

        var range = key switch
        {
            Key.Home => (0, 1),
            Key.End => (Grid.Count - 1, Grid.Count),
            _ => Around(index, key),
        };
        Build(range);
        _wanted = default;
        InvalidateMeasure();
        return _built.Where(b => Within(b.Key, range)).Select(b => b.Value).ToList();
    }

    /// <summary>Lays out now with these items built too. They stay for as long as
    /// <see cref="_wanted"/> names them, then until the next layout, by when the
    /// focus or the scroll position holds them.</summary>
    private void Build((int First, int End) range)
    {
        _wanted = range;
        InvalidateMeasure();
        UpdateLayout();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var count = Items.Count;
        if (count == 0)
        {
            RecycleAll();
            Grid = default;
            return default;
        }

        _inLayout = true;
        try
        {
            var constraint = ItemConstraint(availableSize);
            if (_cell == default)
                MeasureItem(Realize(0), constraint);

            // Again when an item turns out larger than those before it.
            Size before;
            do
            {
                before = _cell;
                Grid = FitGrid(count, availableSize, _cell);
                var view = InView(Grid, Viewport);

                foreach (var index in _built.Keys.ToArray())
                {
                    if (!Within(index, view) && !Within(index, _wanted) && !Keeps(_built[index]))
                        Recycle(index);
                }
                for (var i = view.First; i < view.End; i++)
                    Realize(i);
                for (var i = _wanted.First; i < Math.Min(_wanted.End, count); i++)
                    Realize(i);
                foreach (var card in _built.Values)
                    MeasureItem(card, constraint);
            }
            while (_cell != before);

            KeepInOrder();
            return TotalSize(availableSize);
        }
        finally
        {
            _inLayout = false;
        }
    }

    private static bool Within(int index, (int First, int End) range) => index >= range.First && index < range.End;

    private void MeasureItem(Control card, Size constraint)
    {
        card.Measure(constraint);
        _cell = new Size(
            Math.Max(_cell.Width, card.DesiredSize.Width), Math.Max(_cell.Height, card.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var (index, card) in _built)
            card.Arrange(PlaceOf(index, finalSize));
        return finalSize;
    }

    /// <summary>The built children in the items' order (the hidden ones lie
    /// anywhere among them): Tab and a screen reader go by it. A move, unlike a
    /// removal, leaves the item attached; only those out of order are moved.</summary>
    private void KeepInOrder()
    {
        var cards = _built.Values.ToArray();
        var at = new int[cards.Length];
        for (var i = 0; i < cards.Length; i++)
            at[i] = Children.IndexOf(cards[i]);

        var stays = LongestIncreasing(at);
        for (var i = 0; i < cards.Length; i++)
        {
            if (stays[i])
                continue;
            var from = Children.IndexOf(cards[i]);
            var to = i == 0 ? 0 : Children.IndexOf(cards[i - 1]) + 1;
            if (from < to)
                to--;
            if (from != to)
                Children.Move(from, to);
        }
    }

    /// <summary>Marks the values of a longest increasing run, which can stay where
    /// they are. A few dozen at most, so the plain quadratic search does.</summary>
    internal static bool[] LongestIncreasing(int[] values)
    {
        var length = new int[values.Length];
        var previous = new int[values.Length];
        var last = -1;
        for (var i = 0; i < values.Length; i++)
        {
            length[i] = 1;
            previous[i] = -1;
            for (var j = 0; j < i; j++)
            {
                if (values[j] < values[i] && length[j] >= length[i])
                {
                    length[i] = length[j] + 1;
                    previous[i] = j;
                }
            }
            if (last < 0 || length[i] > length[last])
                last = i;
        }
        var marks = new bool[values.Length];
        for (; last >= 0; last = previous[last])
            marks[last] = true;
        return marks;
    }

    private Control Realize(int index)
    {
        if (_built.TryGetValue(index, out var built))
            return built;

        var item = Items[index];
        var generator = ItemContainerGenerator!;
        // An item is a model, never a control, so each one takes a container.
        generator.NeedsContainer(item, index, out var key);
        var spareAt = _spare.FindLastIndex(c => Equals(c.GetValue(RecycleKeyProperty), key));
        Control card;
        if (spareAt >= 0)
        {
            card = _spare[spareAt];
            _spare.RemoveAt(spareAt);
            // Before the generator, which leaves content that is set alone.
            if (card is ContentControl control)
                control.SetCurrentValue(ContentControl.ContentProperty, item);
            else if (card is ContentPresenter presenter)
                presenter.SetCurrentValue(ContentPresenter.ContentProperty, item);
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

    /// <summary>The generator's ClearItemContainer would take the content apart, so
    /// it is not called, and the list raises no ContainerClearing.</summary>
    private void Recycle(int index)
    {
        if (!_built.Remove(index, out var card))
            return;
        if (ReferenceEquals(card, LastFocused))
            LastFocused = null;
        if (ItemsControl is { } list && ReferenceEquals(KeyboardNavigation.GetTabOnceActiveElement(list), card))
            KeyboardNavigation.SetTabOnceActiveElement(list, null);
        // No longer in _built, so the list doesn't take it for the item deselected.
        card.ClearValue(SelectingItemsControl.IsSelectedProperty);
        card.SetCurrentValue(IsVisibleProperty, false);
        _spare.Add(card);
        OnRecycled(card);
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
            case NotifyCollectionChangedAction.Move when e.OldStartingIndex >= 0:
                for (var i = 0; i < e.OldItems!.Count; i++)
                    Recycle(e.OldStartingIndex + i);
                Shift(e.OldStartingIndex, -e.OldItems.Count);
                Shift(e.NewStartingIndex, e.OldItems.Count);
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
        var before = InView(Grid, Viewport);
        Viewport = e.EffectiveViewport;
        if (InView(Grid, Viewport) != before)
            InvalidateMeasure();
    }

    private void OnChildGotFocus(object? sender, FocusChangedEventArgs e)
    {
        if (e.Source is not Visual source || CardOf(source) is not { } card || ReferenceEquals(card, LastFocused))
            return;
        // The item that had it before may be far from the view.
        LastFocused = card;
        InvalidateMeasure();
    }

    private Control? CardOf(Visual source) =>
        source.GetSelfAndVisualAncestors().OfType<Control>().FirstOrDefault(c => ReferenceEquals(c.GetVisualParent(), this));

    protected override Control? ScrollIntoView(int index)
    {
        if (_inLayout || index < 0 || index >= Items.Count || !IsEffectivelyVisible)
            return null;

        if (!_built.TryGetValue(index, out var card))
        {
            Build((index, index + 1));
            if (!_built.TryGetValue(index, out card))
                return null;
        }
        card.BringIntoView();
        // The scrolled view holds it only once the layout has seen the new offset.
        _wanted = (index, index + 1);
        UpdateLayout();
        _wanted = default;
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

    // RovingFocus moves the focus: it knows the buttons inside an item too.
    protected override IInputElement? GetControl(NavigationDirection direction, IInputElement? from, bool wrap) => null;
}
