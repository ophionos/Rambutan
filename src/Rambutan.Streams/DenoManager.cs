using System.IO.Compression;
using Rambutan.Core.Diagnostics;

namespace Rambutan.Streams;

/// <summary>
/// Manages Deno, the JavaScript runtime yt-dlp solves YouTube's challenges with
/// (yt-dlp gives it neither the network nor the file system). One pinned release,
/// checked by SHA-256 before it is extracted. Nothing waits for it: until it is
/// there, and where there is no build of it (macOS), yt-dlp runs without one.
/// </summary>
public sealed class DenoManager(string toolsDirectory, HttpClient? http = null)
{
    // Change the version and both hashes together; each asset's hash is in the
    // .sha256sum file beside it in the release. yt-dlp's EJS wiki page names the
    // oldest version it takes.
    internal const string Version = "2.9.9";

    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(10);

    private readonly HttpClient _http = http ?? new HttpClient();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _root = Path.Combine(toolsDirectory, "deno");

    /// <summary>The pinned release's archive for a platform, and its SHA-256.</summary>
    internal static (string Url, string Sha256) Asset(bool isWindows)
    {
        const string assetBase = $"https://github.com/denoland/deno/releases/download/v{Version}/deno-x86_64-";
        return isWindows
            ? ($"{assetBase}pc-windows-msvc.zip", "efdeb5d780faba02b4af2dddaaae6b360c188f97f0e43774df56e0240b7aeade")
            : ($"{assetBase}unknown-linux-gnu.zip", "96d071a7efe3104f3aab665ea4cfd7be8268a9b0e1ecdb4648b0108da91dd909");
    }

    private static string BinaryName => OperatingSystem.IsWindows() ? "deno.exe" : "deno";

    // The version is in the path, so a new pin never takes an older build for its own.
    internal string BinaryPath => Path.Combine(_root, Version, BinaryName);

    /// <summary>The runtime to give yt-dlp, or null while it isn't installed.</summary>
    public string? InstalledPath => File.Exists(BinaryPath) ? BinaryPath : null;

    /// <summary>Installs the pinned release unless it is there. Does nothing on macOS.</summary>
    /// <exception cref="SidecarIntegrityException">The download isn't the published file.</exception>
    public async Task EnsureAsync(CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux())
            return;

        await _gate.WaitAsync(ct);
        try
        {
            if (InstalledPath is null)
                await InstallAsync(ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Extracts into a staging folder and renames it into place, so an
    /// interrupted install never leaves a partial executable at the final path.</summary>
    private async Task InstallAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(toolsDirectory);
        var archive = Path.Combine(toolsDirectory, "deno.download.zip");
        var staging = Path.Combine(toolsDirectory, "deno.extract");
        try
        {
            await DownloadAsync(archive, ct);

            DeleteDirectory(staging);
            Directory.CreateDirectory(staging);
            using (var zip = ZipFile.OpenRead(archive))
            {
                var entry = zip.GetEntry(BinaryName)
                    ?? throw new InvalidOperationException($"Deno was not installed: its archive has no {BinaryName}.");
                var binary = Path.Combine(staging, BinaryName);
                entry.ExtractToFile(binary);
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(binary,
                        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                        UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                        UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                }
            }

            // Other versions go; so does a folder of this one without its executable.
            DeleteDirectory(_root);
            Directory.CreateDirectory(_root);
            Directory.Move(staging, Path.Combine(_root, Version));
        }
        finally
        {
            DeleteDirectory(staging);
            try
            {
                File.Delete(archive);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private async Task DownloadAsync(string path, CancellationToken ct)
    {
        // HttpClient.Timeout covers headers only for streamed bodies.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(DownloadTimeout);
        var (url, expected) = Asset(OperatingSystem.IsWindows());
        try
        {
            var actual = await VerifiedDownload.ToFileAsync(_http, url, path, timeout.Token);
            VerifiedDownload.Require("Deno", expected, actual, path);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"Deno download timed out after {DownloadTimeout.TotalMinutes:0} minutes.");
        }
    }

    /// <summary>Best effort: another instance may be running the executable in it.</summary>
    private static void DeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Write("sidecar", $"couldn't remove '{Path.GetFileName(path)}': {ex.Message}");
        }
    }
}
