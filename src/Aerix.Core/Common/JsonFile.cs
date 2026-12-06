using System.Text.Json;
using System.Text.Json.Serialization;
using Aerix.Core.Logging;

namespace Aerix.Core.Common;

/// <summary>
/// Small helper for reading and atomically writing JSON documents.
/// Writes go to a temporary file first and are then moved into place, so a crash
/// mid-write can never leave a half-written backup or settings file behind.
/// </summary>
public static class JsonFile
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>Reads <paramref name="path"/>, returning a new <typeparamref name="T"/> if it is missing or unreadable.</summary>
    public static T ReadOrDefault<T>(string path) where T : new()
    {
        try
        {
            if (!File.Exists(path)) return new T();
            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<T>(json, Options) ?? new T();
        }
        catch (Exception ex)
        {
            // Keep the unreadable file for inspection rather than silently overwriting it.
            Log.Error($"Could not read '{path}'. A copy is kept as .corrupt and defaults are used.", ex);
            TryPreserveCorrupt(path);
            return new T();
        }
    }

    /// <summary>Serialises <paramref name="value"/> to <paramref name="path"/> atomically.</summary>
    public static void Write<T>(string path, T value)
    {
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(value, Options));
        File.Move(temp, path, overwrite: true);
    }

    private static void TryPreserveCorrupt(string path)
    {
        try
        {
            if (File.Exists(path)) File.Copy(path, path + ".corrupt", overwrite: true);
        }
        catch
        {
            // Best effort only.
        }
    }
}
