using Aerix.Core.Common;
using Aerix.Core.Logging;

namespace Aerix.Core.Backup;

/// <summary>The value a setting had before AERIX first changed it.</summary>
public sealed class BackupEntry
{
    public string TweakId { get; set; } = "";
    public string TweakName { get; set; } = "";
    /// <summary>Raw state accepted by Tweak.RestoreState.</summary>
    public string OriginalRaw { get; set; } = "";
    public string OriginalDescription { get; set; } = "";
    public DateTime CapturedAt { get; set; }
}

/// <summary>What kind of event a history entry records.</summary>
public enum HistoryAction
{
    Applied,
    Restored,
    Failed,
    Info
}

/// <summary>One line in the change history shown in the Restore Centre.</summary>
public sealed class HistoryEntry
{
    public DateTime Timestamp { get; set; }
    public string TweakId { get; set; } = "";
    public string TweakName { get; set; } = "";
    public HistoryAction Action { get; set; }
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public string Message { get; set; } = "";
}

/// <summary>Serialised form of backups.json.</summary>
public sealed class BackupDocument
{
    public int SchemaVersion { get; set; } = 1;
    public Dictionary<string, BackupEntry> Originals { get; set; } = new();
    public List<HistoryEntry> History { get; set; } = new();
}

/// <summary>
/// Persists original values and change history to <see cref="AppPaths.BackupFile"/>.
///
/// Semantics: the original value of a setting is captured the first time the app changes
/// it and is never overwritten by later changes. It is removed once the setting has been
/// restored, so a later change captures a fresh original.
/// </summary>
public sealed class BackupStore
{
    private const int MaxHistory = 500;
    private readonly object _gate = new();
    private readonly string _path;
    private readonly BackupDocument _doc;

    /// <summary>Raised after any change is saved.</summary>
    public event Action? Changed;

    public BackupStore(string? path = null)
    {
        _path = path ?? AppPaths.BackupFile;
        _doc = JsonFile.ReadOrDefault<BackupDocument>(_path);
    }

    public string FilePath => _path;

    public IReadOnlyList<BackupEntry> Originals
    {
        get { lock (_gate) return _doc.Originals.Values.OrderBy(e => e.CapturedAt).ToList(); }
    }

    public IReadOnlyList<HistoryEntry> History
    {
        get { lock (_gate) return _doc.History.OrderByDescending(h => h.Timestamp).ToList(); }
    }

    public BackupEntry? GetOriginal(string tweakId)
    {
        lock (_gate) return _doc.Originals.TryGetValue(tweakId, out var e) ? e : null;
    }

    /// <summary>
    /// Records the original value unless one is already stored, and saves to disk
    /// immediately. Returns true if a new backup was written.
    /// </summary>
    public bool EnsureOriginal(string tweakId, string tweakName, string raw, string description)
    {
        lock (_gate)
        {
            if (_doc.Originals.ContainsKey(tweakId)) return false;
            _doc.Originals[tweakId] = new BackupEntry
            {
                TweakId = tweakId,
                TweakName = tweakName,
                OriginalRaw = raw,
                OriginalDescription = description,
                CapturedAt = DateTime.Now
            };
            SaveLocked();
        }
        Log.Info($"Backed up original value of '{tweakId}': {raw}");
        Changed?.Invoke();
        return true;
    }

    public void RemoveOriginal(string tweakId)
    {
        lock (_gate)
        {
            if (!_doc.Originals.Remove(tweakId)) return;
            SaveLocked();
        }
        Changed?.Invoke();
    }

    public void AddHistory(HistoryEntry entry)
    {
        lock (_gate)
        {
            _doc.History.Add(entry);
            if (_doc.History.Count > MaxHistory)
                _doc.History.RemoveRange(0, _doc.History.Count - MaxHistory);
            SaveLocked();
        }
        Changed?.Invoke();
    }

    public void ClearHistory()
    {
        lock (_gate)
        {
            _doc.History.Clear();
            SaveLocked();
        }
        Changed?.Invoke();
    }

    private void SaveLocked()
    {
        // Failure to save a backup must stop the change, so let the exception propagate.
        JsonFile.Write(_path, _doc);
    }
}
