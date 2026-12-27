using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Rambutan.Core.Diagnostics;

namespace Rambutan.Spoken;

/// <summary>What the stores here share: each file says its version.</summary>
internal interface IVersioned
{
    int Version { get; }
}

/// <summary>
/// One versioned JSON file in the profile's folder. An unreadable file is set aside
/// (<c>.unreadable</c>) and read as nothing; a newer build's, or an unreadable one that
/// couldn't be moved, is read as nothing and never written over.
/// </summary>
internal sealed class VersionedFile<T>(string path, int currentVersion, JsonTypeInfo<T> type, string area)
    where T : class, IVersioned
{
    /// <summary>False once a file that must be kept was found; saves then do nothing.</summary>
    public bool CanSave { get; private set; } = true;

    public T? Load()
    {
        var name = Path.GetFileName(path);
        try
        {
            if (!File.Exists(path))
                return null;
            var saved = JsonSerializer.Deserialize(File.ReadAllText(path), type);
            if (saved is not null && saved.Version > currentVersion)
            {
                AppLog.Write(area, $"{name} is version {saved.Version}, newer than this build's; left as it is");
                CanSave = false;
                return null;
            }
            if (saved is null || saved.Version < 1)
                throw new InvalidDataException($"version {saved?.Version} isn't one this build reads");
            return saved;
        }
        catch (Exception ex)
        {
            AppLog.Write(area, $"couldn't read {name}: {ex.Message}");
            try
            {
                File.Move(path, path + ".unreadable", overwrite: true);
            }
            catch (Exception moveEx)
            {
                AppLog.Write(area, $"couldn't set {name} aside, left as it is: {moveEx.Message}");
                CanSave = false;
            }
            return null;
        }
    }

    public void Save(T value)
    {
        if (CanSave)
            AtomicFile.WriteJson(path, value, type);
    }
}
