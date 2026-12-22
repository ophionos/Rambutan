using System.IO.Compression;
using System.Net;

namespace Rambutan.Streams.Tests;

public sealed class DenoManagerTests : IDisposable
{
    private readonly string _toolsDir = Path.Combine(
        Path.GetTempPath(), "rambutan-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_toolsDir))
            Directory.Delete(_toolsDir, recursive: true);
    }

    [Theory]
    [InlineData(true, "pc-windows-msvc.zip")]
    [InlineData(false, "unknown-linux-gnu.zip")]
    public void The_pin_is_one_release_with_a_hash_never_latest(bool isWindows, string platform)
    {
        var (url, sha256) = DenoManager.Asset(isWindows);

        Assert.Equal(
            $"https://github.com/denoland/deno/releases/download/v{DenoManager.Version}/deno-x86_64-{platform}", url);
        Assert.Matches("^[0-9a-f]{64}$", sha256);
    }

    [Fact]
    public async Task An_installed_runtime_is_used_without_a_download()
    {
        var handler = new RecordingHandler([]);
        var manager = new DenoManager(_toolsDir, new HttpClient(handler));
        Assert.Null(manager.InstalledPath);
        Directory.CreateDirectory(Path.GetDirectoryName(manager.BinaryPath)!);
        await File.WriteAllBytesAsync(manager.BinaryPath, [], TestContext.Current.CancellationToken);

        await manager.EnsureAsync(TestContext.Current.CancellationToken);

        Assert.Equal(manager.BinaryPath, manager.InstalledPath);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task A_download_that_is_not_the_pinned_file_is_deleted_and_never_extracted()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux())
            return; // No build for macOS.
        var manager = new DenoManager(_toolsDir, new HttpClient(new RecordingHandler(ArchiveWithRuntime())));

        var error = await Assert.ThrowsAsync<SidecarIntegrityException>(
            () => manager.EnsureAsync(TestContext.Current.CancellationToken));

        Assert.Contains(DenoManager.Asset(OperatingSystem.IsWindows()).Sha256, error.Message);
        Assert.Null(manager.InstalledPath);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_toolsDir));
    }

    // A real zip with the executable's name: without the check it would install.
    private static byte[] ArchiveWithRuntime()
    {
        using var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            zip.CreateEntry("deno.exe");
            zip.CreateEntry("deno");
        }
        return bytes.ToArray();
    }

    private sealed class RecordingHandler(byte[] body) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
        }
    }
}
