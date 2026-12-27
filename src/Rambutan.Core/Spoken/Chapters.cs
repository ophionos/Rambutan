namespace Rambutan.Core.Spoken;

public sealed record Chapter(TimeSpan Start, string Title);

public static class Chapters
{
    /// <summary>How far into a chapter Previous still means the chapter before it.</summary>
    private static readonly TimeSpan RestartsThreshold = TimeSpan.FromSeconds(3);

    /// <summary>The chapter that plays at <paramref name="position"/>, or -1 before the
    /// first one. The chapters are in order of their start.</summary>
    public static int IndexAt(IReadOnlyList<Chapter> chapters, TimeSpan position)
    {
        for (var i = chapters.Count - 1; i >= 0; i--)
        {
            if (chapters[i].Start <= position)
                return i;
        }
        return -1;
    }

    /// <summary>Where Next goes: the next chapter's start, or null in the last one.</summary>
    public static TimeSpan? Next(IReadOnlyList<Chapter> chapters, TimeSpan position)
    {
        var next = IndexAt(chapters, position) + 1;
        return next < chapters.Count ? chapters[next].Start : null;
    }

    /// <summary>Where Previous goes: this chapter's start, or from just after it, the
    /// one before; null when there is nothing before.</summary>
    public static TimeSpan? Previous(IReadOnlyList<Chapter> chapters, TimeSpan position)
    {
        var current = IndexAt(chapters, position);
        if (current >= 0 && position - chapters[current].Start <= RestartsThreshold)
            current--;
        return current >= 0 ? chapters[current].Start : null;
    }
}
