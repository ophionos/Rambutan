using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;
using Rambutan.Core.Diagnostics;

namespace Rambutan.Streams;

/// <summary>
/// Manages yt-dlp: installed on first use and kept at its latest release (keeping
/// it current IS the countermeasure strategy). It is the unpacked build, since the
/// single-file one extracts itself on each run, about a second on Windows. That
/// build can't update itself, so this does: each release gets a folder of its own,
/// and a run in progress never has its files replaced.
/// </summary>
/// <remarks>
/// Older builds of the app kept the single file directly in the tools folder. It is
/// used until the first unpacked release is in, and removed at a later update.
/// </remarks>
public sealed partial class YtDlpManager(string toolsDirectory, HttpClient? http = null)
{
    private const string Releases = "https://github.com/yt-dlp/yt-dlp/releases/";
    internal const string ChecksumsName = "SHA2-256SUMS";
    private const string RetiredSuffix = ".old";
    private const string StagingSuffix = ".new";
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan StartTimeout = TimeSpan.FromMinutes(1);

    // An install takes minutes at most; an older staging folder is a crash's.
    private static readonly TimeSpan StagingAge = TimeSpan.FromDays(1);

    private readonly HttpClient _http = http ?? new HttpClient();
    private readonly SemaphoreSlim _gate = new(1, 1);

    // Not "yt-dlp": on Linux that is the older builds' file.
    private readonly string _root = Path.Combine(toolsDirectory, "ytdlp");

    /// <summary>For tests: whether an installed yt-dlp starts.</summary>
    internal Func<string, CancellationToken, Task<bool>> StartCheck { get; init; } = StartsAsync;

    /// <summary>The release's file for this platform. macOS keeps the single file:
    /// its archive has symbolic links, which .NET doesn't extract.</summary>
    internal static string AssetName =>
        OperatingSystem.IsWindows() ? "yt-dlp_win.zip"
        : OperatingSystem.IsMacOS() ? "yt-dlp_macos"
        : "yt-dlp_linux.zip";

    internal static string BinaryName =>
        OperatingSystem.IsWindows() ? "yt-dlp.exe"
        : OperatingSystem.IsMacOS() ? "yt-dlp_macos"
        : "yt-dlp_linux";

    internal string SingleFilePath { get; } = Path.Combine(toolsDirectory,
        OperatingSystem.IsWindows() ? "yt-dlp.exe"
        : OperatingSystem.IsMacOS() ? "yt-dlp_macos"
        : "yt-dlp");

    internal string BinaryPathFor(string version) => Path.Combine(_root, version, BinaryName);

    /// <summary>The yt-dlp to run now; installs the latest release when there is none.
    /// Ask again for each run: an update changes the answer.</summary>
    public async Task<string> EnsureAsync(CancellationToken ct = default)
    {
        if (Current() is { } current)
            return current;

        await _gate.WaitAsync(ct);
        try
        {
            return Current() ?? await InstallAsync(await LatestVersionAsync(ct), ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Installs the latest release when it is newer than the installed one, or when
    /// that one no longer starts. Returns what it did, for the log; a failure throws
    /// and leaves the installed one in use. Older releases are removed at the start,
    /// not after an install, so the one just replaced can finish its runs.
    /// </summary>
    public async Task<string> UpdateAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            RemoveOlder();
            var latest = await LatestVersionAsync(ct);
            if (NewestInstalled() is { } installed && Parse(latest)! <= Parse(installed)! &&
                await StartCheck(BinaryPathFor(installed), ct))
                return $"{installed} is up to date";

            await InstallAsync(latest, ct);
            return $"installed {latest}";
        }
        finally
        {
            _gate.Release();
        }
    }

    private string? Current() =>
        NewestInstalled() is { } version ? BinaryPathFor(version)
        : File.Exists(SingleFilePath) ? SingleFilePath
        : null;

    private string? NewestInstalled() =>
        Directory.Exists(_root)
            ? Directory.EnumerateDirectories(_root)
                .Select(path => Path.GetFileName(path))
                .Where(name => Parse(name) is not null && File.Exists(BinaryPathFor(name)))
                .MaxBy(Parse)
            : null;

    /// <summary>A release's tag as a version to compare, or null when it isn't one:
    /// the tag becomes a folder's name, so nothing else is taken.</summary>
    internal static Version? Parse(string tag) =>
        TagRegex().IsMatch(tag) && Version.TryParse(tag, out var version) ? version : null;

    [GeneratedRegex(@"\A[0-9]{4}\.[0-9]{2}\.[0-9]{2}(\.[0-9]{1,9})?\z")]
    private static partial Regex TagRegex();

    /// <summary>The tag that the "latest release" page redirects to. The page has no
    /// rate limit, as GitHub's API has.</summary>
    private async Task<string> LatestVersionAsync(CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Head, Releases + "latest");
        using var response = await _http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        var tag = response.RequestMessage?.RequestUri?.Segments[^1] ?? "";
        return Parse(tag) is not null
            ? tag
            : throw new InvalidOperationException($"yt-dlp's latest release has an unexpected name: '{tag}'.");
    }

    /// <summary>Puts a release together in a staging folder, checks it, and renames it
    /// into place, so a partial install is never taken for one.</summary>
    private async Task<string> InstallAsync(string version, CancellationToken ct)
    {
        // A name of its own: another instance may be installing beside this one.
        var staging = Path.Combine(_root, Guid.NewGuid().ToString("N") + StagingSuffix);
        Directory.CreateDirectory(staging);
        try
        {
            var download = Path.Combine(staging, "download");
            await DownloadAsync(version, download, ct);

            var build = Path.Combine(staging, "build");
            var binary = Path.Combine(build, BinaryName);
            Directory.CreateDirectory(build);
            if (AssetName.EndsWith(".zip", StringComparison.Ordinal))
                await Task.Run(() => ZipFile.ExtractToDirectory(download, build), ct);
            else
                File.Move(download, binary);
            if (!OperatingSystem.IsWindows() && File.Exists(binary))
            {
                File.SetUnixFileMode(binary,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                    UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }
            if (!File.Exists(binary) || !await StartCheck(binary, ct))
                throw new InvalidOperationException($"yt-dlp {version} was not installed: it doesn't start here.");

            var target = Path.Combine(_root, version);
            if (Directory.Exists(target))
                Retire(target); // One that no longer starts, or lost its executable.
            Directory.Move(build, target);
            return BinaryPathFor(version);
        }
        finally
        {
            Delete(staging);
        }
    }

    private async Task DownloadAsync(string version, string path, CancellationToken ct)
    {
        // HttpClient.Timeout covers headers only for streamed bodies; the linked
        // timeout keeps a stalled connection from hanging first-run setup forever.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(DownloadTimeout);
        var release = $"{Releases}download/{version}/";
        try
        {
            // The release's own list, from the same host: it catches a damaged
            // download and a swapped file, not a release that is itself bad.
            var checksums = await _http.GetStringAsync(release + ChecksumsName, timeout.Token);
            var expected = VerifiedDownload.HashFor(checksums, AssetName)
                ?? throw new InvalidOperationException(
                    $"yt-dlp was not installed: its release's {ChecksumsName} has no line for {AssetName}.");
            var actual = await VerifiedDownload.ToFileAsync(_http, release + AssetName, path, timeout.Token);
            VerifiedDownload.Require("yt-dlp", expected, actual, path);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"yt-dlp download timed out after {DownloadTimeout.TotalMinutes.ToString("0", CultureInfo.InvariantCulture)} minutes.");
        }
    }

    private static async Task<bool> StartsAsync(string binary, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(StartTimeout);
        try
        {
            return (await ProcessRunner.RunAsync(binary, ["--version"], timeout.Token)).ExitCode == 0;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            AppLog.Write("sidecar", $"yt-dlp doesn't start: {ex.Message}");
            return false;
        }
    }

    /// <summary>Removes what the newest installed release replaced, and what an
    /// interrupted install or removal left.</summary>
    private void RemoveOlder()
    {
        if (NewestInstalled() is not { } newest)
            return;

        foreach (var path in Directory.GetDirectories(_root))
        {
            var name = Path.GetFileName(path);
            if (name.EndsWith(RetiredSuffix, StringComparison.Ordinal) ||
                (name.EndsWith(StagingSuffix, StringComparison.Ordinal) &&
                 Directory.GetCreationTimeUtc(path) < DateTime.UtcNow - StagingAge))
                Delete(path);
            else if (Parse(name) is { } version && version < Parse(newest))
                Retire(path);
        }

        try
        {
            File.Delete(SingleFilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Renames the folder before it deletes it: on Windows the rename fails
    /// while another instance runs from it, and then it stays whole.</summary>
    private static void Retire(string path)
    {
        var retired = $"{path}-{Guid.NewGuid():N}{RetiredSuffix}";
        try
        {
            Directory.Move(path, retired);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }
        Delete(retired);
    }

    private static void Delete(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
