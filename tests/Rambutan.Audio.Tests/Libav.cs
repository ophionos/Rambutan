namespace Rambutan.Audio.Tests;

/// <summary>Whether this machine has the ffmpeg libraries the tests with real files need.</summary>
internal static class Libav
{
    public static bool Available { get; } = TryInitialize();

    private static bool TryInitialize()
    {
        var folder = Environment.GetEnvironmentVariable("RAMBUTAN_FFMPEG_LIBS");
        if (folder is null && OperatingSystem.IsWindows())
        {
            folder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Rambutan", "tools", "ffmpeg");
            if (!Directory.Exists(folder))
                return false;
        }
        try
        {
            FfmpegRuntime.Initialize(folder);
            FfmpegRuntime.Version();
            return true;
        }
        catch
        {
            return false;
        }
    }
}
