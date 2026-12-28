namespace Rambutan.Spoken.Audiobooks;

/// <summary>What went wrong with a server, for the app to put into words.</summary>
public enum AudiobookProblem
{
    /// <summary>The text isn't an address.</summary>
    NotAnAddress,
    /// <summary>No answer: a wrong address, a server that is off, no network.</summary>
    Unreachable,
    /// <summary>Its certificate isn't one this computer trusts.</summary>
    Certificate,
    /// <summary>Something answers there, but neither of the two servers.</summary>
    NotAServer,
    /// <summary>It answers from another address. Detail: which.</summary>
    Redirected,
    /// <summary>An older version than the app can use. Detail: the one it needs.</summary>
    TooOld,
    WrongPassword,
    /// <summary>The server doesn't take the API key: mistyped, expired, revoked or turned off.</summary>
    KeyRefused,
    /// <summary>Too many wrong passwords; the account is closed for some minutes.</summary>
    AccountLocked,
    PasswordSignInOff,
    /// <summary>The account still has the password it was made with, which has to be changed on the server.</summary>
    DefaultPassword,
    TooManyAttempts,
    /// <summary>The saved sign-in is no longer good.</summary>
    SignInAgain,
    /// <summary>Signed in, but not allowed to do this.</summary>
    Refused,
    /// <summary>The API key may only read, so places can't be saved.</summary>
    ReadOnlyKey,
    NotFound,
    /// <summary>The book has no audio files on the server.</summary>
    NoAudio,
    /// <summary>The server doesn't know how long the book's files are, so they can't be joined.</summary>
    UnknownLengths,
    /// <summary>An answer that isn't what this version of the app understands.</summary>
    BadAnswer,
    ServerError,
    /// <summary>Audiobooks are turned off.</summary>
    Off,
    /// <summary>The book's server isn't connected any more.</summary>
    NotConnected,
}

/// <summary>A request to an audiobook server that didn't work. Its message is for the
/// log and holds no address, book or credential.</summary>
public sealed class AudiobookException(AudiobookProblem problem, string? detail = null, Exception? inner = null)
    : Exception($"{problem}", inner)
{
    public AudiobookProblem Problem => problem;

    public string? Detail => detail;
}
