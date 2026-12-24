using Avalonia.Threading;
using Rambutan.App.Services;
using Rambutan.Core.Models;
using Rambutan.Core.Queue;

namespace Rambutan.App.Tests;

public sealed class QueuePersistenceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rambutan-queue-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    private static TrackInfo Track(string id) => new() { VideoId = id, Title = "Title " + id, Artists = [new("Artist")] };

    private string[] Saved() => new QueueStore(_dir).Load()!.Tracks.Select(t => t.VideoId).ToArray();

    [Fact]
    public void ABackgroundSave_WritesTheQueueAsItIsThen() => Headless.Run(() =>
    {
        var queue = new QueueModel();
        var persistence = QueuePersistence.Attach(queue, new QueueStore(_dir));
        queue.SetQueue([Track("a")]);
        Dispatcher.UIThread.RunJobs();
        queue.Enqueue(Track("b"));

        persistence.SaveInBackgroundAsync().GetAwaiter().GetResult();

        Assert.Equal(["a", "b"], Saved());
    });

    [Fact]
    public void Flush_WritesWhatABackgroundSaveHasNot_AndLeavesTheNewestQueue() => Headless.Run(() =>
    {
        var queue = new QueueModel();
        var persistence = QueuePersistence.Attach(queue, new QueueStore(_dir));
        queue.SetQueue(Enumerable.Range(0, 2000).Select(i => Track("old" + i)));
        Dispatcher.UIThread.RunJobs();
        var running = persistence.SaveInBackgroundAsync();
        queue.SetQueue([Track("new")]);
        Dispatcher.UIThread.RunJobs();

        persistence.Flush();

        Assert.Equal(["new"], Saved());
        running.GetAwaiter().GetResult();
        Assert.Equal(["new"], Saved());
    });

    [Fact]
    public void Unchanged_NothingIsWritten() => Headless.Run(() =>
    {
        var persistence = QueuePersistence.Attach(new QueueModel(), new QueueStore(_dir));

        persistence.Flush();
        persistence.SaveInBackgroundAsync().GetAwaiter().GetResult();

        Assert.False(File.Exists(new QueueStore(_dir).Path));
    });
}
