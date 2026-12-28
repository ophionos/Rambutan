using System.Net;
using System.Net.Http.Headers;
using Rambutan.Core.Diagnostics;
using Rambutan.Core.Podcasts;
using Rambutan.Core.Spoken;

namespace Rambutan.Spoken.Podcasts;

public enum EpisodeDownloadKind { None, Queued, Downloading, Downloaded, Failed }

/// <param name="Fraction">0 to 1 while downloading; null when the server doesn't say how long it is.</param>
public readonly record struct EpisodeDownload(EpisodeDownloadKind Kind, double? Fraction = null, PodcastFailure? Failure = null);

/// <summary>
/// Episodes kept on this computer, in <c>podcasts/audio/&lt;show&gt;/&lt;episode&gt;.&lt;ext&gt;</c>
/// under the profile's folder. The files are the only record: a whole one is a
/// download, a <c>.part</c> one is a download that goes on when the feature starts.
/// They are fetched one at a time. <see cref="Changed"/> comes on any thread.
/// </summary>
public sealed class EpisodeDownloads : IDisposable
{
    private const string PartSuffix = ".part";
    private const string ChaptersSuffix = ".chapters";
    private const long MaxBytes = 4L * 1024 * 1024 * 1024;

    /// <summary>What stays free on the disk for everything else.</summary>
    private const long SpareBytes = 100L * 1024 * 1024;

    /// <summary>How much of the end of a partial file is asked for again and compared.
    /// Hosts put other advertisements in at each request, and two such files joined
    /// would play as noise; a server's own word that a file is the same isn't kept
    /// between runs, and many give none.</summary>
    internal const int OverlapBytes = 64 * 1024;

    private const int Attempts = 4;

    private static readonly string[] Extensions = [".mp3", ".m4a", ".m4b", ".aac", ".ogg", ".oga", ".opus", ".flac", ".wav", ".mp4", ".wma", ".audio"];

    private readonly string _folder;
    private readonly PodcastWeb _web;
    private readonly PodcastFeedClient _client;
    private readonly Func<string, long?> _freeSpace;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly TimeSpan _stall;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (string Path, long Size)> _files = new(StringComparer.Ordinal);
    private readonly LinkedList<Job> _queue = [];
    private readonly Dictionary<string, PodcastFailure> _failed = new(StringComparer.Ordinal);
    private Job? _current;
    private bool _isRunning;
    private bool _isScanned;

    private sealed class Job(string id, Episode episode)
    {
        public string Id { get; } = id;
        public Episode Episode { get; } = episode;
        public CancellationTokenSource Cancel { get; } = new();
        public bool IsDropped { get; set; }
        public double? Fraction { get; set; }
    }

    /// <param name="freeSpace">The free bytes where a folder is, or null when it can't be told; tests pass their own.</param>
    /// <param name="stall">How long a transfer may bring nothing.</param>
    public EpisodeDownloads(
        string dataDirectory, PodcastWeb web, PodcastFeedClient client, Func<string, long?>? freeSpace = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null, TimeSpan? stall = null)
    {
        _folder = Path.Combine(dataDirectory, "podcasts", "audio");
        _web = web;
        _client = client;
        _freeSpace = freeSpace ?? FreeSpace;
        _delay = delay ?? Task.Delay;
        _stall = stall ?? TimeSpan.FromSeconds(30);
    }

    /// <summary>An episode's id whose download changed, or null for several.</summary>
    public event Action<string?>? Changed;

    /// <summary>Reads what is on disk and takes up the downloads that were cut short.</summary>
    /// <param name="find">The episode an id names, or null when it is gone.</param>
    public async Task StartAsync(Func<string, Episode?> find)
    {
        var parts = await Task.Run(Scan);
        lock (_gate)
            _isRunning = true;
        foreach (var id in parts)
        {
            if (find(id) is { } episode)
                Enqueue(id, episode);
        }
        Changed?.Invoke(null);
    }

    /// <summary>Ends the transfer and starts no other; what is partial stays for the next start.</summary>
    public void Stop()
    {
        lock (_gate)
        {
            _isRunning = false;
            _queue.Clear();
            _current?.Cancel.Cancel();
        }
        Changed?.Invoke(null);
    }

    /// <summary>The space used is known without the feature being on: Settings offers to free it.</summary>
    public Task ScanAsync() => Task.Run(() =>
    {
        Scan();
        Changed?.Invoke(null);
    });

    private List<string> Scan()
    {
        var parts = new List<string>();
        lock (_gate)
        {
            if (_isScanned)
                _files.Clear();
            _isScanned = true;
            try
            {
                if (!Directory.Exists(_folder))
                    return parts;
                foreach (var show in new DirectoryInfo(_folder).EnumerateDirectories())
                {
                    if (!IsKey(show.Name))
                        continue;
                    foreach (var file in show.EnumerateFiles().OrderBy(f => f.CreationTimeUtc))
                    {
                        var name = file.Name;
                        var isPart = name.EndsWith(PartSuffix, StringComparison.Ordinal);
                        var key = isPart ? name[..^PartSuffix.Length] : Path.GetFileNameWithoutExtension(name);
                        if (!IsKey(key))
                            continue;
                        var id = SpokenIds.Podcast(show.Name, key);
                        if (isPart)
                            parts.Add(id);
                        else if (Extensions.Contains(file.Extension) && file.Length > 0)
                            _files[id] = (file.FullName, file.Length);
                    }
                }
                parts.RemoveAll(_files.ContainsKey);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Write("podcasts", $"couldn't look through the downloaded episodes: {ex.Message}");
            }
        }
        return parts;
    }

    public EpisodeDownload StateOf(string id)
    {
        lock (_gate)
        {
            if (_files.ContainsKey(id))
                return new(EpisodeDownloadKind.Downloaded);
            if (_current?.Id == id && !_current.IsDropped)
                return new(EpisodeDownloadKind.Downloading, _current.Fraction);
            if (_queue.Any(j => j.Id == id))
                return new(EpisodeDownloadKind.Queued);
            return _failed.TryGetValue(id, out var failure) ? new(EpisodeDownloadKind.Failed, Failure: failure) : default;
        }
    }

    /// <summary>The downloaded file, if it is still there. Any thread.</summary>
    public string? PathOf(string id)
    {
        lock (_gate)
        {
            if (!_files.TryGetValue(id, out var file))
                return null;
            if (File.Exists(file.Path))
                return file.Path;
            _files.Remove(id);
        }
        Changed?.Invoke(id);
        return null;
    }

    public bool IsDownloaded(string id)
    {
        lock (_gate)
            return _files.ContainsKey(id);
    }

    public (int Count, long Bytes) Used
    {
        get
        {
            lock (_gate)
                return (_files.Count, _files.Values.Sum(f => f.Size));
        }
    }

    /// <summary>The shows with a downloaded episode.</summary>
    public IReadOnlyList<string> ShowKeys
    {
        get
        {
            lock (_gate)
                return [.. _files.Keys.Select(id => SpokenIds.Parts(id)?.Source).OfType<string>().Distinct()];
        }
    }

    public int CountOf(string showKey)
    {
        lock (_gate)
            return _files.Keys.Count(id => SpokenIds.Parts(id)?.Source == showKey);
    }

    /// <summary>Queues an episode; one that is downloaded, queued or running stays as it is.</summary>
    public void Enqueue(string id, Episode episode)
    {
        if (SpokenIds.Parts(id) is not { } parts || !IsKey(parts.Source) || !IsKey(parts.Item))
            return;
        lock (_gate)
        {
            if (!_isRunning || _files.ContainsKey(id) || (_current is { Cancel.IsCancellationRequested: false } current && current.Id == id) || _queue.Any(j => j.Id == id))
                return;
            _failed.Remove(id);
            _queue.AddLast(new Job(id, episode));
        }
        try
        {
            // So one still waiting when the app closes is taken up at the next start.
            var part = PartOf(id);
            Directory.CreateDirectory(Path.GetDirectoryName(part)!);
            if (!File.Exists(part))
                File.Create(part).Dispose();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The transfer meets the same and says so.
        }
        Changed?.Invoke(id);
        _ = Task.Run(RunAsync);
    }

    /// <summary>Drops a download that waits, runs or failed, with what it had.</summary>
    public void Cancel(string id)
    {
        var isRunning = false;
        lock (_gate)
        {
            _failed.Remove(id);
            if (_queue.FirstOrDefault(j => j.Id == id) is { } waiting)
                _queue.Remove(waiting);
            if (_current?.Id == id)
            {
                // Its loop deletes the file, once it has let go of it.
                _current.IsDropped = isRunning = true;
                _current.Cancel.Cancel();
            }
        }
        if (!isRunning)
            Delete(PartOf(id));
        Changed?.Invoke(id);
    }

    /// <summary>Deletes a downloaded episode.</summary>
    /// <returns>False when its file can't be deleted; it then stays a download.</returns>
    public bool Remove(string id)
    {
        Cancel(id);
        string? path;
        lock (_gate)
            path = _files.TryGetValue(id, out var file) ? file.Path : null;
        if (path is null)
            return true;
        if (!Delete(path))
            return false;
        Delete(ChaptersOf(id));
        lock (_gate)
            _files.Remove(id);
        try
        {
            var show = Path.GetDirectoryName(path)!;
            if (!Directory.EnumerateFileSystemEntries(show).Any())
                Directory.Delete(show);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        Changed?.Invoke(id);
        return true;
    }

    /// <returns>How many stayed because their files can't be deleted.</returns>
    public int RemoveAll(string? showKey = null)
    {
        List<string> ids;
        lock (_gate)
        {
            ids = [.. _files.Keys.Concat(_queue.Select(j => j.Id)).Concat(_failed.Keys).Append(_current?.Id).OfType<string>()
                .Where(id => showKey is null || SpokenIds.Parts(id)?.Source == showKey).Distinct()];
        }
        return ids.Count(id => !Remove(id));
    }

    /// <summary>The raw chapters file kept with a download, or null.</summary>
    public byte[]? ReadChapters(string id)
    {
        try
        {
            return IsDownloaded(id) && ChaptersOf(id) is var path && File.Exists(path) ? File.ReadAllBytes(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // ---- The transfers ----

    private async Task RunAsync()
    {
        while (true)
        {
            Job job;
            lock (_gate)
            {
                if (_current is not null || !_isRunning || _queue.First is not { } first)
                    return;
                job = _current = first.Value;
                _queue.RemoveFirst();
            }
            Changed?.Invoke(job.Id);

            PodcastFailure? failure = null;
            (string Path, long Size)? file = null;
            try
            {
                file = await FetchAsync(job);
            }
            catch (OperationCanceledException)
            {
            }
            catch (PodcastException ex)
            {
                AppLog.Write("podcasts", $"a download failed: {ex.Message}");
                failure = ex.Failure;
            }
            catch (Exception ex)
            {
                AppLog.Write("podcasts", $"a download failed: {ex.GetType().Name}");
                failure = PodcastFailure.Disk;
            }

            // Refused, not cut off: the next start would only be refused again.
            if (failure is PodcastFailure.NotFound or PodcastFailure.NotAudio or PodcastFailure.TooLarge)
                Delete(PartOf(job.Id));

            bool drop;
            lock (_gate)
            {
                drop = job.IsDropped;
                if (!drop)
                {
                    _current = null;
                    if (file is { } done)
                        _files[job.Id] = done;
                    else if (failure is { } why)
                        _failed[job.Id] = why;
                }
            }
            if (drop)
            {
                // Before another transfer of the same episode may write there.
                Delete(PartOf(job.Id));
                Delete(ChaptersOf(job.Id));
                if (file is { } unwanted)
                    Delete(unwanted.Path);
                lock (_gate)
                    _current = null;
            }
            job.Cancel.Dispose();
            Changed?.Invoke(job.Id);
        }
    }

    private async Task<(string Path, long Size)> FetchAsync(Job job)
    {
        var ct = job.Cancel.Token;
        var part = PartOf(job.Id);
        Directory.CreateDirectory(Path.GetDirectoryName(part)!);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var (extension, size) = await TransferAsync(job, part, ct);
                await KeepChaptersAsync(job, ct);
                var path = part[..^PartSuffix.Length] + extension;
                File.Move(part, path, overwrite: true);
                return (path, size);
            }
            catch (PodcastException ex) when (ex.Failure is PodcastFailure.Interrupted && attempt < Attempts)
            {
                await _delay(TimeSpan.FromSeconds(2 * attempt), ct);
            }
            catch (IOException ex) when (ex is not FileNotFoundException)
            {
                throw new PodcastException(IsDiskFull(ex) ? PodcastFailure.DiskFull : PodcastFailure.Disk, $"couldn't write a download ({ex.HResult:x})");
            }
            catch (UnauthorizedAccessException)
            {
                throw new PodcastException(PodcastFailure.Disk, "couldn't write a download (no permission)");
            }
        }
    }

    private async Task<(string Extension, long Size)> TransferAsync(Job job, string part, CancellationToken ct)
    {
        await using var file = new FileStream(part, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
        var from = file.Length > OverlapBytes * 2 ? file.Length - OverlapBytes : 0;
        using var answer = await _web.GetAsync(job.Episode.AudioUrl, request =>
        {
            if (from > 0)
                request.Headers.Range = new RangeHeaderValue(from, null);
            // Compressed on the way, the lengths and the ranges would be of something else.
            request.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
        }, ct);
        var response = answer.Response;
        if (from > 0 && response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
        {
            file.SetLength(0);
            throw new PodcastException(PodcastFailure.Interrupted, $"{answer.Address.Host} has another file now");
        }
        PodcastWeb.ThrowForStatus(answer);
        if (PodcastFeedClient.IsPage(response))
            throw new PodcastException(PodcastFailure.NotAudio, $"{answer.Address.Host} sent a page");

        var resumes = from > 0 && response.StatusCode == HttpStatusCode.PartialContent &&
            response.Content.Headers.ContentRange?.From == from;
        if (from > 0 && !resumes && response.StatusCode == HttpStatusCode.PartialContent)
        {
            file.SetLength(0);
            throw new PodcastException(PodcastFailure.Interrupted, $"{answer.Address.Host} sent another part");
        }
        var start = resumes ? from : 0;
        var total = resumes
            ? response.Content.Headers.ContentRange?.Length
            : response.Content.Headers.ContentLength;
        if (total > MaxBytes)
            throw new PodcastException(PodcastFailure.TooLarge, $"{answer.Address.Host} offers {total} bytes");
        if (total is { } needed && _freeSpace(_folder) is { } free && needed - file.Length + SpareBytes > free)
            throw new PodcastException(PodcastFailure.DiskFull, "no room for a download");

        // Opening the body may still fail, so nothing partial is given up before it.
        await using var body = await OpenAsync(answer, ct);
        var overlap = resumes ? new byte[file.Length - from] : [];
        if (resumes)
        {
            file.Position = from;
            await file.ReadExactlyAsync(overlap, ct);
        }
        else
        {
            file.SetLength(0);
        }

        var buffer = new byte[81920];
        var at = start;
        var reported = -1.0;
        while (true)
        {
            var read = await ReadAsync(body, buffer, answer, ct);
            if (read == 0)
                break;
            var known = (int)Math.Min(Math.Max(0, start + overlap.Length - at), read);
            if (known > 0 && !buffer.AsSpan(0, known).SequenceEqual(overlap.AsSpan((int)(at - start), known)))
            {
                file.SetLength(0);
                throw new PodcastException(PodcastFailure.Interrupted, $"{answer.Address.Host} serves another file now");
            }
            if (read > known)
                await file.WriteAsync(buffer.AsMemory(known, read - known), ct);
            at += read;
            if (at > MaxBytes)
                throw new PodcastException(PodcastFailure.TooLarge, $"{answer.Address.Host} sent more than {MaxBytes} bytes");
            if (total is > 0 and { } whole && (double)at / whole is var fraction && fraction - reported >= 0.01)
            {
                reported = fraction;
                lock (_gate)
                    job.Fraction = Math.Min(fraction, 1);
                Changed?.Invoke(job.Id);
            }
        }
        await file.FlushAsync(ct);
        if (total is { } expected && at != expected)
            throw new PodcastException(PodcastFailure.Interrupted, $"{answer.Address.Host} stopped at {at} of {expected} bytes");
        if (at == 0)
            throw new PodcastException(PodcastFailure.NotAudio, $"{answer.Address.Host} sent nothing");
        return (ExtensionFor(response.Content.Headers.ContentType?.MediaType, job.Episode), at);
    }

    private static async Task<Stream> OpenAsync(WebAnswer answer, CancellationToken ct)
    {
        try
        {
            return await answer.Response.Content.ReadAsStreamAsync(ct);
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException)
        {
            throw new PodcastException(PodcastFailure.Interrupted, $"{answer.Address.Host} stopped answering");
        }
    }

    // The network's failures end here, so an IOException outside is the disk's.
    private async Task<int> ReadAsync(Stream body, byte[] buffer, WebAnswer answer, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(_stall);
        try
        {
            return await body.ReadAsync(buffer, limit.Token);
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new PodcastException(PodcastFailure.Interrupted, $"{answer.Address.Host} stopped sending");
        }
    }

    /// <summary>Best effort: an episode plays without its chapters.</summary>
    private async Task KeepChaptersAsync(Job job, CancellationToken ct)
    {
        if (job.Episode.ChaptersUrl is not { } url)
            return;
        try
        {
            await File.WriteAllBytesAsync(ChaptersOf(job.Id), await _client.ReadChaptersFileAsync(url, ct), ct);
        }
        catch (Exception ex) when (ex is PodcastException or IOException or UnauthorizedAccessException)
        {
            AppLog.Write("podcasts", $"a download goes without its chapters: {(ex as PodcastException)?.Message ?? ex.GetType().Name}");
        }
    }

    internal static string ExtensionFor(string? served, Episode episode) =>
        ForType(served) ?? ForAddress(episode.AudioUrl) ?? ForType(episode.MediaType) ?? ".audio";

    private static string? ForType(string? type) => type?.ToLowerInvariant() switch
    {
        "audio/mpeg" or "audio/mp3" or "audio/mpeg3" or "audio/x-mp3" or "audio/x-mpeg" => ".mp3",
        "audio/mp4" or "audio/x-m4a" or "audio/m4a" or "audio/mp4a-latm" => ".m4a",
        "audio/x-m4b" => ".m4b",
        "audio/aac" or "audio/aacp" or "audio/x-aac" => ".aac",
        "audio/ogg" or "application/ogg" or "audio/vorbis" => ".ogg",
        "audio/opus" => ".opus",
        "audio/flac" or "audio/x-flac" => ".flac",
        "audio/wav" or "audio/x-wav" or "audio/wave" or "audio/vnd.wave" => ".wav",
        _ => null,
    };

    private static string? ForAddress(string url) =>
        Path.GetExtension(new Uri(url).AbsolutePath).ToLowerInvariant() is { } extension && Extensions.Contains(extension) ? extension : null;

    /// <summary>ENOSPC and EDQUOT on Linux; ERROR_DISK_FULL and ERROR_HANDLE_DISK_FULL on Windows.</summary>
    internal static bool IsDiskFull(IOException ex) =>
        OperatingSystem.IsWindows() ? (ex.HResult & 0xFFFF) is 0x70 or 0x27 : ex.HResult is 28 or 122;

    private static long? FreeSpace(string folder)
    {
        try
        {
            return new DriveInfo(Path.GetFullPath(folder)).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static bool Delete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Write("podcasts", $"couldn't delete a downloaded episode's file: {ex.GetType().Name}");
            return false;
        }
    }

    private string PartOf(string id) => StemOf(id) + PartSuffix;

    private string ChaptersOf(string id) => StemOf(id) + ChaptersSuffix;

    private string StemOf(string id) =>
        SpokenIds.Parts(id) is { } parts && IsKey(parts.Source) && IsKey(parts.Item)
            ? Path.Combine(_folder, parts.Source, parts.Item)
            : throw new ArgumentException("Not an episode's id.", nameof(id));

    // A key is hex; anything else could name a path outside the folder.
    private static bool IsKey(string text) => text.Length > 0 && text.All(char.IsAsciiHexDigitLower);

    public void Dispose() => Stop();
}
