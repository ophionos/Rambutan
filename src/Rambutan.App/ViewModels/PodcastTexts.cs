using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows.Input;
using Rambutan.App.Converters;
using Rambutan.App.Localization;
using Rambutan.Core.Podcasts;
using Rambutan.Spoken.Podcasts;

namespace Rambutan.App.ViewModels;

/// <summary>How the podcasts' pages word dates, lengths and failures.</summary>
public static class PodcastTexts
{
    /// <summary>"Today", "Yesterday", "3 Nov", "3 Nov 2024", in the UI language's order.</summary>
    public static string Date(DateTimeOffset at, DateTimeOffset now)
    {
        var day = at.ToLocalTime().Date;
        var today = now.ToLocalTime().Date;
        if (day == today)
            return Strings.Get("podcasts.date.today");
        if (day == today.AddDays(-1))
            return Strings.Get("podcasts.date.yesterday");
        var culture = Strings.Culture;
        var monthFirst = culture.DateTimeFormat.MonthDayPattern.StartsWith('M');
        var thisYear = day.Year == today.Year;
        return day.ToString((monthFirst, thisYear) switch
        {
            (true, true) => "MMM d",
            (true, false) => "MMM d, yyyy",
            (false, true) => "d MMM",
            _ => "d MMM yyyy",
        }, culture);
    }

    /// <summary>One sentence, for beside what failed.</summary>
    public static string Failure(PodcastFailure failure) => Strings.Get(failure switch
    {
        PodcastFailure.Unreachable => "podcasts.failure.unreachable",
        PodcastFailure.NotFound => "podcasts.failure.notFound",
        PodcastFailure.NeedsSignIn => "podcasts.failure.needsSignIn",
        PodcastFailure.NotAFeed => "podcasts.failure.notAFeed",
        PodcastFailure.NotAudio => "podcasts.failure.notAudio",
        PodcastFailure.TooLarge => "podcasts.failure.tooLarge",
        PodcastFailure.Interrupted => "podcasts.failure.interrupted",
        PodcastFailure.DiskFull => "podcasts.failure.diskFull",
        PodcastFailure.Disk => "podcasts.failure.disk",
        _ => "podcasts.failure.serverError",
    });

    public static string Problem(EpisodeProblem problem) => Strings.Get(problem switch
    {
        EpisodeProblem.FeatureOff => "podcasts.problem.off",
        EpisodeProblem.NotFound => "podcasts.problem.notFound",
        EpisodeProblem.NeedsSignIn => "podcasts.problem.needsSignIn",
        EpisodeProblem.NotAudio => "podcasts.problem.notAudio",
        EpisodeProblem.ServerError => "podcasts.problem.serverError",
        _ => "podcasts.problem.gone",
    });

    /// <summary>A page's own failure, with the exception's text behind Details; that
    /// never holds an address.</summary>
    /// <param name="reasonKey">Its words, where "its server" would name nothing on the page.</param>
    public static LoadError Error(string titleKey, Exception error, ICommand? retry, string? reasonKey = null) => new(
        Strings.Get(titleKey),
        reasonKey is not null ? Strings.Get(reasonKey) : error is PodcastException podcast ? Failure(podcast.Failure) : Strings.Get("podcasts.failure.serverError"),
        error.Message, retry)
    {
        IsOffline = error is PodcastException { Failure: PodcastFailure.Unreachable },
    };

    /// <summary>"340 MB", "1.2 GB".</summary>
    public static string Size(long bytes) => bytes >= 1_000_000_000
        ? Strings.Format("podcasts.size.gb", ("size", (bytes / 1e9).ToString("0.0", Strings.Culture)))
        : Strings.Format("podcasts.size.mb", ("size", Math.Max(1, (int)Math.Round(bytes / 1e6)).ToString(CultureInfo.InvariantCulture)));

    public static string Join(IEnumerable<string?> parts)
    {
        var shown = new List<string>();
        foreach (var part in parts)
        {
            if (!string.IsNullOrEmpty(part))
                shown.Add(part);
        }
        return string.Join(" • ", shown);
    }

    public static string? Length(TimeSpan? length) => length is { } time && time > TimeSpan.Zero ? DurationFormat.Total(time) : null;
}
