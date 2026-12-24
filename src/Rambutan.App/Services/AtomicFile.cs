using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Rambutan.App.Services;

/// <summary>
/// Writes a file of the app's own whole or not at all: into <c>.tmp</c> beside it,
/// then renamed into place, so an interrupted write leaves the old file. One
/// writer per path at a time, since they share the temporary file.
/// </summary>
internal static class AtomicFile
{
    public static void WriteText(string path, string contents)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, contents);
        File.Move(temp, path, overwrite: true);
    }

    public static void WriteJson<T>(string path, T value, JsonTypeInfo<T> type) =>
        WriteText(path, JsonSerializer.Serialize(value, type));
}
