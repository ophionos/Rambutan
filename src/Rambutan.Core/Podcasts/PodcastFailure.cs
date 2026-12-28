namespace Rambutan.Core.Podcasts;

/// <summary>Why a feed, an episode or the directory couldn't be had.</summary>
public enum PodcastFailure
{
    /// <summary>No answer: offline, no such host, a dropped connection, a timeout.</summary>
    Unreachable,
    NotFound,
    /// <summary>A private feed whose address or sign-in the server doesn't take.</summary>
    NeedsSignIn,
    /// <summary>An answer that isn't what was asked for, such as "try later".</summary>
    ServerError,
    /// <summary>It answered with something that isn't a podcast's feed.</summary>
    NotAFeed,
    /// <summary>An episode's address that answers with a page instead of audio.</summary>
    NotAudio,
    TooLarge,
    /// <summary>The transfer ended before the end, again and again.</summary>
    Interrupted,
    DiskFull,
    /// <summary>Its file couldn't be written.</summary>
    Disk,
}

/// <summary>The message is for the log and never holds an address.</summary>
public sealed class PodcastException(PodcastFailure failure, string message, Exception? inner = null)
    : Exception(message, inner)
{
    public PodcastFailure Failure { get; } = failure;
}
