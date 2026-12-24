using Rambutan.App.Services;
using Rambutan.Core.Queue;

namespace Rambutan.App.Tests;

public sealed class AtomicFileTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rambutan-atomic-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Writing_MakesTheFolder_ReplacesTheFile_AndLeavesNothingElse()
    {
        var path = Path.Combine(_dir, "sub", "file.json");

        AtomicFile.WriteText(path, "a longer first text");
        AtomicFile.WriteText(path, "é");

        // UTF-8 without a byte order mark, as every file of the app's is.
        Assert.Equal([0xC3, 0xA9], File.ReadAllBytes(path));
        Assert.Equal([path], Directory.GetFiles(Path.GetDirectoryName(path)!));
    }

    [Fact]
    public void AWriteThatFails_LeavesTheOldFile()
    {
        var store = new QueueStore(_dir);
        store.Save(new QueueSnapshot([], -1, RepeatMode.All));
        var before = File.ReadAllBytes(store.Path);
        // The temporary file can't be created where a folder has its name.
        Directory.CreateDirectory(store.Path + ".tmp");

        Assert.ThrowsAny<Exception>(() => store.Save(new QueueSnapshot([], -1, RepeatMode.One)));

        Assert.Equal(before, File.ReadAllBytes(store.Path));
    }
}
