using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Rambutan.Core.Diagnostics;
using Rambutan.Core.Spoken;

namespace Rambutan.Spoken.Audiobooks;

/// <summary>
/// The books' covers as files, in <c>audiobooks/covers/&lt;server&gt;</c>, found by the
/// book's spoken id. Their addresses never leave this class: they name the user's server.
/// </summary>
public sealed class AudiobookCovers(AudiobookServers servers, Func<bool> isOn)
{
    private readonly string _root = Path.Combine(servers.Directory, "covers");
    private readonly ConcurrentDictionary<string, string> _files = new();
    private readonly ConcurrentDictionary<string, bool> _asked = new();
    /// <summary>Until when a server that didn't answer isn't asked for covers: a page of
    /// cards would only wait for it one by one.</summary>
    private readonly ConcurrentDictionary<string, long> _quietUntil = new();
    private readonly SemaphoreSlim _downloads = new(4, 4);

    /// <summary>The id whose cover came or went. On any thread.</summary>
    public event Action<string>? Changed;

    /// <summary>Finds the covers kept by earlier runs. Reads the disk.</summary>
    public void Load()
    {
        try
        {
            if (!Directory.Exists(_root))
                return;
            foreach (var folder in Directory.EnumerateDirectories(_root))
            {
                foreach (var file in Directory.EnumerateFiles(folder))
                {
                    if (Path.GetFileNameWithoutExtension(file).Split('-') is [var book, _] && Path.GetExtension(file) != ".tmp")
                        _files.TryAdd($"{Path.GetFileName(folder)}/{book}", file);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Write("audiobooks", $"couldn't list the kept covers: {ex.Message}");
        }
    }

    /// <summary>Says that a cover is there, to whoever asked before <see cref="Load"/> was done.</summary>
    public void Announce(string id)
    {
        if (PathFor(id) is not null)
            Changed?.Invoke(id);
    }

    /// <summary>The file, or null when there is none yet. From memory, on any thread.</summary>
    public string? PathFor(string? id) =>
        SpokenIds.IsAudiobook(id) && SpokenIds.Parts(id) is var (server, book) ? _files.GetValueOrDefault($"{server}/{Hash(book)}") : null;

    /// <summary>Fetches the cover unless the one kept is the current one. It is asked for
    /// once a run, unless the server didn't answer; <see cref="Changed"/> says when it is there.</summary>
    public void Request(string id)
    {
        if (!isOn() || servers.Of(id) is not var (server, bookId) || server.NeedsSignIn || server.Find(bookId) is not { CoverTag: { } tag })
            return;
        var name = $"{Hash(bookId)}-{Hash(tag)[..8]}";
        if (PathFor(id) is { } kept && Path.GetFileNameWithoutExtension(kept) == name)
            return;
        if (Environment.TickCount64 < _quietUntil.GetValueOrDefault(server.Key))
            return;
        if (_asked.TryAdd($"{server.Key}/{name}", true))
            _ = Task.Run(() => FetchAsync(server, id, bookId, tag, name));
    }

    private async Task FetchAsync(ConnectedServer server, string id, string bookId, string tag, string name)
    {
        await _downloads.WaitAsync().ConfigureAwait(false);
        try
        {
            if (Environment.TickCount64 < _quietUntil.GetValueOrDefault(server.Key))
            {
                _asked.TryRemove($"{server.Key}/{name}", out _);
                return;
            }
            var bytes = await server.Client.CoverAsync(bookId, tag, CancellationToken.None).ConfigureAwait(false);
            if (bytes is null || Extension(bytes) is not { } extension || servers.Find(server.Key) is null)
                return;
            var folder = Path.Combine(_root, server.Key);
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, name + extension);
            await File.WriteAllBytesAsync(path + ".tmp", bytes).ConfigureAwait(false);
            File.Move(path + ".tmp", path, overwrite: true);
            var key = $"{server.Key}/{Hash(bookId)}";
            _files.TryGetValue(key, out var old);
            _files[key] = path;
            if (old is not null && old != path)
                File.Delete(old);
        }
        catch (Exception ex) when (ex is AudiobookException or IOException or UnauthorizedAccessException)
        {
            AppLog.Write("audiobooks", $"a cover didn't come from {server.Session.Server}: {ex.Message}");
            _asked.TryRemove($"{server.Key}/{name}", out _);
            _quietUntil[server.Key] = Environment.TickCount64 + 60_000;
            return;
        }
        finally
        {
            _downloads.Release();
        }
        Changed?.Invoke(id);
    }

    /// <summary>Removes a disconnected server's covers.</summary>
    public void Forget(string serverKey)
    {
        foreach (var key in _files.Keys.Where(k => k.StartsWith(serverKey + "/", StringComparison.Ordinal)))
            _files.TryRemove(key, out _);
        foreach (var key in _asked.Keys.Where(k => k.StartsWith(serverKey + "/", StringComparison.Ordinal)))
            _asked.TryRemove(key, out _);
        try
        {
            var folder = Path.Combine(_root, serverKey);
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Write("audiobooks", $"couldn't delete the kept covers: {ex.Message}");
        }
    }

    /// <summary>Null when it is no picture: a proxy's page of text, say.</summary>
    internal static string? Extension(ReadOnlySpan<byte> bytes) =>
        bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) ? ".jpg"
        : bytes.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47]) ? ".png"
        : bytes.StartsWith("GIF8"u8) ? ".gif"
        : bytes.Length > 12 && bytes.StartsWith("RIFF"u8) && bytes[8..12].SequenceEqual("WEBP"u8) ? ".webp"
        : null;

    /// <summary>A book's id may hold anything, and must not choose a file's name.</summary>
    private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)).AsSpan(0, 8));
}
