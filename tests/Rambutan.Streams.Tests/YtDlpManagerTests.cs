using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Rambutan.Streams.Tests;

/// <summary>Installing and updating yt-dlp: which release runs, and that nothing runs
/// before it is checked against its release's list of hashes.</summary>
public sealed class YtDlpManagerTests : IDisposable
{
    private readonly string _toolsDir = Path.Combine(
        Path.GetTempPath(), "rambutan-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_toolsDir, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Sha256(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    /// <summary>What this platform downloads, holding <paramref name="text"/> as its executable.</summary>
    private static byte[] Asset(string text)
    {
        if (!YtDlpManager.AssetName.EndsWith(".zip", StringComparison.Ordinal))
            return Encoding.ASCII.GetBytes(text);
        using var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var name in (string[])[YtDlpManager.BinaryName, "_internal/base_library.zip"])
            {
                using var entry = new StreamWriter(zip.CreateEntry(name).Open());
                entry.Write(text);
            }
        }
        return bytes.ToArray();
    }

    /// <summary>GitHub: "latest" redirects to <see cref="Tag"/>, whose files it serves.</summary>
    private sealed class Release(string tag) : HttpMessageHandler
    {
        public string Tag { get; set; } = tag;
        public string? Checksums { get; init; }
        public List<string> Downloads { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            const string releases = "https://github.com/yt-dlp/yt-dlp/releases/";
            var url = request.RequestUri!.ToString();
            var asset = Asset(Tag);
            if (url == releases + "latest")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = new HttpRequestMessage(HttpMethod.Head, releases + "tag/" + Tag),
                });
            }

            Downloads.Add(url);
            HttpContent? content =
                url == $"{releases}download/{Tag}/{YtDlpManager.ChecksumsName}"
                    ? new StringContent(Checksums ?? $"{Sha256([1])}  other-file\n{Sha256(asset)}  {YtDlpManager.AssetName}\n")
                : url == $"{releases}download/{Tag}/{YtDlpManager.AssetName}" ? new ByteArrayContent(asset)
                : null;
            return Task.FromResult(content is null
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    private YtDlpManager Manager(Release release, Func<string, bool>? starts = null) =>
        new(_toolsDir, new HttpClient(release))
        {
            StartCheck = (path, _) => Task.FromResult(starts?.Invoke(path) ?? true),
        };

    private string[] Installed() => Directory.Exists(Path.Combine(_toolsDir, "ytdlp"))
        ? [.. Directory.EnumerateDirectories(Path.Combine(_toolsDir, "ytdlp")).Select(p => Path.GetFileName(p)).Order()]
        : [];

    [Fact]
    public async Task The_first_use_installs_the_latest_release_in_its_own_folder()
    {
        var release = new Release("2026.12.12");
        var manager = Manager(release);

        var path = await manager.EnsureAsync(Ct);

        Assert.Equal(manager.BinaryPathFor("2026.12.12"), path);
        Assert.Equal("2026.12.12", await File.ReadAllTextAsync(path, Ct));
        Assert.Equal(["2026.12.12"], Installed());
        Assert.Equal(path, await manager.EnsureAsync(Ct));
        Assert.Equal(2, release.Downloads.Count);
    }

    [Fact]
    public async Task A_newer_release_is_used_at_once_and_the_older_one_goes_at_the_next_update()
    {
        var release = new Release("2026.12.12");
        var manager = Manager(release);
        await manager.EnsureAsync(Ct);

        release.Tag = "2027.01.02";
        await manager.UpdateAsync(Ct);

        Assert.Equal(manager.BinaryPathFor("2027.01.02"), await manager.EnsureAsync(Ct));
        Assert.Equal(["2026.12.12", "2027.01.02"], Installed()); // a run may still use the older one

        await manager.UpdateAsync(Ct);
        Assert.Equal(["2027.01.02"], Installed());
    }

    [Theory]
    [InlineData("2026.12.12")]
    [InlineData("2026.11.01")] // a release withdrawn since
    public async Task A_release_that_is_not_newer_downloads_nothing(string latest)
    {
        var release = new Release("2026.12.12");
        var manager = Manager(release);
        await manager.EnsureAsync(Ct);
        release.Downloads.Clear();

        release.Tag = latest;
        await manager.UpdateAsync(Ct);

        Assert.Empty(release.Downloads);
        Assert.Equal(["2026.12.12"], Installed());
    }

    [Fact]
    public async Task A_same_day_release_counts_as_newer()
    {
        var release = new Release("2026.12.12");
        var manager = Manager(release);
        await manager.EnsureAsync(Ct);

        release.Tag = "2026.12.12.1";
        await manager.UpdateAsync(Ct);

        Assert.Equal(manager.BinaryPathFor("2026.12.12.1"), await manager.EnsureAsync(Ct));
    }

    [Fact]
    public async Task The_single_file_of_older_builds_is_used_until_a_release_is_in()
    {
        var release = new Release("2026.12.12");
        var manager = Manager(release);
        Directory.CreateDirectory(_toolsDir);
        await File.WriteAllTextAsync(manager.SingleFilePath, "single", Ct);

        Assert.Equal(manager.SingleFilePath, await manager.EnsureAsync(Ct));
        Assert.Empty(release.Downloads);

        await manager.UpdateAsync(Ct);
        Assert.Equal(manager.BinaryPathFor("2026.12.12"), await manager.EnsureAsync(Ct));
        Assert.True(File.Exists(manager.SingleFilePath));

        await manager.UpdateAsync(Ct);
        Assert.False(File.Exists(manager.SingleFilePath));
    }

    [Fact]
    public async Task A_release_that_does_not_start_leaves_the_installed_one_in_use()
    {
        var release = new Release("2026.12.12");
        var broken = false;
        var manager = Manager(release, path => !broken || path == Path.Combine(_toolsDir, "ytdlp", "2026.12.12", YtDlpManager.BinaryName));
        var installed = await manager.EnsureAsync(Ct);

        broken = true;
        release.Tag = "2027.01.02";
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.UpdateAsync(Ct));

        Assert.Equal(installed, await manager.EnsureAsync(Ct));
        Assert.Equal(["2026.12.12"], Installed());
    }

    [Fact]
    public async Task An_installed_release_that_no_longer_starts_is_installed_again()
    {
        var release = new Release("2026.12.12");
        var manager = Manager(release, path => File.ReadAllText(path) != "damaged");
        var path = await manager.EnsureAsync(Ct);
        await File.WriteAllTextAsync(path, "damaged", Ct);

        await manager.UpdateAsync(Ct);

        Assert.Equal("2026.12.12", await File.ReadAllTextAsync(path, Ct));
        Assert.Equal(["2026.12.12"], Installed());
    }

    [Fact]
    public async Task A_download_that_differs_from_the_list_is_never_extracted_or_run()
    {
        var release = new Release("2026.12.12") { Checksums = $"{Sha256([1, 2, 3])}  {YtDlpManager.AssetName}\n" };
        var ran = false;
        var manager = Manager(release, _ => ran = true);

        await Assert.ThrowsAsync<SidecarIntegrityException>(() => manager.EnsureAsync(Ct));

        Assert.False(ran);
        Assert.Empty(Installed());
    }

    [Fact]
    public async Task A_list_without_the_file_installs_nothing_and_downloads_nothing()
    {
        // Another file's line must not count.
        var release = new Release("2026.12.12")
        {
            Checksums = $"{Sha256(Asset("2026.12.12"))}  x{YtDlpManager.AssetName}\n",
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => Manager(release).EnsureAsync(Ct));

        Assert.Single(release.Downloads);
        Assert.Empty(Installed());
    }

    [Theory]
    [InlineData("latest")]
    [InlineData("..")]
    [InlineData("2026.12")]
    [InlineData("2026.12.12-rc")]
    public async Task A_tag_that_is_no_version_is_refused(string tag)
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Manager(new Release(tag)).EnsureAsync(Ct));
        Assert.Empty(Installed());
    }

    [Theory]
    [InlineData("e51e69e89489f199530f13d32a4342da3ddb2cf34842f364603a066db05afbf3  yt-dlp", "yt-dlp", true)]
    [InlineData("e51e69e89489f199530f13d32a4342da3ddb2cf34842f364603a066db05afbf3 *yt-dlp", "yt-dlp", true)]
    [InlineData("E51E69E89489F199530F13D32A4342DA3DDB2CF34842F364603A066DB05AFBF3  yt-dlp\r", "yt-dlp", true)]
    [InlineData("e51e69e89489f199530f13d32a4342da3ddb2cf34842f364603a066db05afbf3  yt-dlp.exe", "yt-dlp", false)]
    [InlineData("e51e69e89489f199530f13d32a4342da3ddb2cf34842f364603a066db05afbf3  yt-dlp", "yt-dlp.exe", false)]
    [InlineData("e51e69e8  yt-dlp", "yt-dlp", false)]
    [InlineData("zzze69e89489f199530f13d32a4342da3ddb2cf34842f364603a066db05afbf3  yt-dlp", "yt-dlp", false)]
    [InlineData("", "yt-dlp", false)]
    public void HashFor_TakesOnlyAWholeLineForTheExactName(string line, string name, bool found) =>
        Assert.Equal(found, VerifiedDownload.HashFor("junk\n" + line + "\nmore junk\n", name) is not null);
}
