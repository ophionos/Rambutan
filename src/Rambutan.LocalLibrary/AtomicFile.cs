using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Rambutan.LocalLibrary;

/// <summary>
/// Writes a file of the app's own whole or not at all: into <c>.tmp</c> beside it,
/// then renamed into place, so an interrupted write leaves the old file. One
/// writer per path at a time, since they share the temporary file.
/// </summary>
internal static class AtomicFile
{
    public static void WriteJson<T>(string path, T value, JsonTypeInfo<T> type)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        // Straight to the file: a scan saves an index of megabytes every few seconds.
        using (var stream = File.Create(temp))
            JsonSerializer.Serialize(stream, value, type);
        File.Move(temp, path, overwrite: true);
    }
}
