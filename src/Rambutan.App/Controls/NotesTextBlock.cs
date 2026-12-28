using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using Rambutan.Core.Podcasts;

namespace Rambutan.App.Controls;

/// <summary>
/// Selectable show notes whose web addresses open with a click. The addresses aren't
/// tab stops: the page lists them as buttons for the keyboard.
/// </summary>
public sealed class NotesTextBlock : SelectableTextBlock
{
    public static readonly StyledProperty<string?> NotesProperty =
        AvaloniaProperty.Register<NotesTextBlock, string?>(nameof(Notes));

    /// <summary>Runs with the address clicked.</summary>
    public static readonly StyledProperty<ICommand?> LinkCommandProperty =
        AvaloniaProperty.Register<NotesTextBlock, ICommand?>(nameof(LinkCommand));

    private static readonly Cursor Hand = new(StandardCursorType.Hand);
    private static readonly Cursor Beam = new(StandardCursorType.Ibeam);

    private IReadOnlyList<NotesLink> _links = [];
    private NotesLink? _pressed;

    public string? Notes
    {
        get => GetValue(NotesProperty);
        set => SetValue(NotesProperty, value);
    }

    public ICommand? LinkCommand
    {
        get => GetValue(LinkCommandProperty);
        set => SetValue(LinkCommandProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(SelectableTextBlock);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == NotesProperty)
            Fill(change.GetNewValue<string?>() ?? "");
    }

    private void Fill(string notes)
    {
        _links = NotesText.Links(notes);
        var runs = new InlineCollection();
        var at = 0;
        foreach (var link in _links)
        {
            if (link.Start > at)
                runs.Add(new Run(notes[at..link.Start]));
            runs.Add(new Run(notes.Substring(link.Start, link.Length)) { TextDecorations = Avalonia.Media.TextDecorations.Underline });
            at = link.Start + link.Length;
        }
        if (at < notes.Length)
            runs.Add(new Run(notes[at..]));
        Inlines = runs;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        _pressed = e.GetCurrentPoint(this).Properties.IsLeftButtonPressed ? LinkAt(e.GetPosition(this)) : null;
        base.OnPointerPressed(e);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        Cursor = LinkAt(e.GetPosition(this)) is null ? Beam : Hand;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        // A drag that began on a link selects text.
        if (_pressed is { } link && SelectionStart == SelectionEnd && LinkAt(e.GetPosition(this)) == link)
            LinkCommand?.Execute(link.Url);
        _pressed = null;
    }

    private NotesLink? LinkAt(Point point)
    {
        if (_links.Count == 0)
            return null;
        var hit = TextLayout.HitTestPoint(point - new Point(Padding.Left, Padding.Top));
        if (!hit.IsInside)
            return null;
        var at = hit.TextPosition;
        return _links.Where(l => at >= l.Start && at < l.Start + l.Length).Select(l => (NotesLink?)l).FirstOrDefault();
    }
}
