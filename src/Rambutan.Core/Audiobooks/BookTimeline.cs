using Rambutan.Core.Spoken;

namespace Rambutan.Core.Audiobooks;

/// <summary>A book's files and chapters on one clock, which some servers don't keep.</summary>
public static class BookTimeline
{
    /// <summary>The file that plays at <paramref name="position"/> and the place in it;
    /// null for a book without files.</summary>
    public static (BookFile File, TimeSpan Offset)? Locate(IReadOnlyList<BookFile> files, TimeSpan position)
    {
        if (files.Count == 0)
            return null;
        var file = files[0];
        foreach (var next in files)
        {
            if (next.Start > position)
                break;
            file = next;
        }
        var offset = position - file.Start;
        if (offset < TimeSpan.Zero)
            offset = TimeSpan.Zero;
        if (file.Duration > TimeSpan.Zero && offset > file.Duration)
            offset = file.Duration;
        return (file, offset);
    }

    /// <summary>The place in the whole book, or null when the file isn't one of its.</summary>
    public static TimeSpan? PositionOf(IReadOnlyList<BookFile> files, string fileId, TimeSpan offset)
    {
        foreach (var file in files)
        {
            if (file.Id == fileId)
                return file.Start + offset;
        }
        return null;
    }

    /// <summary>What the player shows as chapters: the book's own, else one for each
    /// file of several. A single file without chapters has none.</summary>
    /// <param name="untitled">What to call one without a title, by its number.</param>
    public static IReadOnlyList<Chapter> Chapters(IReadOnlyList<Chapter> own, IReadOnlyList<BookFile> files, Func<int, string> untitled)
    {
        var chapters = own.Where(c => c.Start >= TimeSpan.Zero).OrderBy(c => c.Start).ToList();
        if (chapters.Count == 0 && files.Count > 1)
        {
            var names = files.Select(f => WithoutExtension(f.Title)).ToList();
            var isNumbered = DifferOnlyInNumbers(names);
            chapters = [.. files.Select((f, i) => new Chapter(f.Start, isNumbered ? "" : names[i]))];
        }
        for (var i = 0; i < chapters.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(chapters[i].Title))
                chapters[i] = chapters[i] with { Title = untitled(i + 1) };
        }
        return chapters;
    }

    /// <summary>"The Book - 01", "The Book - 02": the number at the end of a long name is all they say.</summary>
    private static bool DifferOnlyInNumbers(IReadOnlyList<string> names)
    {
        var shared = names[0].Length;
        foreach (var name in names)
            shared = Math.Min(shared, names[0].AsSpan().CommonPrefixLength(name));
        return names.All(n => n.AsSpan(shared).IndexOfAnyExceptInRange('0', '9') < 0);
    }

    private static string WithoutExtension(string name)
    {
        var dot = name.LastIndexOf('.');
        return dot > 0 && name.Length - dot is > 1 and <= 5 ? name[..dot] : name;
    }
}
