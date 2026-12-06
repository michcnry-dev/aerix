using Aerix.Core.Backup;
using Aerix.Core.Logging;
using Aerix.Core.Security;

namespace Aerix.Core.Tweaks;

/// <summary>Current state of a tweak as read from the system.</summary>
public sealed record TweakStatus(
    string? RawState,
    string? CurrentOptionId,
    string CurrentDescription,
    BackupEntry? Backup,
    string? Error)
{
    public bool IsModifiedByApp => Backup != null;
    /// <summary>True when the setting still differs from the backed-up original.</summary>
    public bool DiffersFromOriginal => Backup != null && RawState != Backup.OriginalRaw;
}

/// <summary>Outcome of an apply or restore.</summary>
public sealed record TweakResult(bool Success, string Message, bool Verified);

/// <summary>
/// Orchestrates every change: elevation check → back up the original → apply →
/// verify by reading back → log and record history. If applying throws, the previous
/// state is put back automatically.
/// </summary>
public sealed class TweakEngine
{
    private readonly BackupStore _store;
    private readonly Func<bool> _isElevated;

    public TweakEngine(IEnumerable<Tweak> tweaks, BackupStore store, Func<bool>? isElevated = null)
    {
        Tweaks = tweaks.ToList();
        _store = store;
        _isElevated = isElevated ?? (() => AdminHelper.IsElevated);

        var duplicate = Tweaks.GroupBy(t => t.Id).FirstOrDefault(g => g.Count() > 1);
        if (duplicate != null) throw new InvalidOperationException($"Duplicate tweak id '{duplicate.Key}'.");
    }

    public IReadOnlyList<Tweak> Tweaks { get; }
    public BackupStore Store => _store;

    /// <summary>Raised after any successful or failed change.</summary>
    public event Action? StateChanged;

    public Tweak? Find(string id) => Tweaks.FirstOrDefault(t => t.Id == id);

    public bool CanModify(Tweak tweak, out string reason)
    {
        if (!tweak.IsAvailable(out reason)) return false;
        if (tweak.RequiresAdmin && !_isElevated())
        {
            reason = "Requires administrator rights.";
            return false;
        }
        reason = "";
        return true;
    }

    public TweakStatus GetStatus(Tweak tweak)
    {
        var backup = _store.GetOriginal(tweak.Id);
        try
        {
            var raw = tweak.CaptureState();
            return new TweakStatus(raw, tweak.MatchOption(raw), tweak.DescribeState(raw), backup, null);
        }
        catch (Exception ex)
        {
            Log.Warning($"Could not read state of '{tweak.Id}'.", ex);
            return new TweakStatus(null, null, "Unknown", backup, ex.Message);
        }
    }

    /// <summary>Applies <paramref name="optionId"/>, backing up the original first.</summary>
    public TweakResult Apply(Tweak tweak, string optionId)
    {
        var option = tweak.GetOptions().FirstOrDefault(o => o.Id == optionId)
                     ?? throw new ArgumentException($"Unknown option '{optionId}' for '{tweak.Id}'.");

        if (!CanModify(tweak, out var reason))
            return Fail(tweak, "", option.Label, reason);

        string before;
        try
        {
            before = tweak.CaptureState();
        }
        catch (Exception ex)
        {
            Log.Error($"Cannot read '{tweak.Id}' before applying – aborting so nothing is changed without a backup.", ex);
            return Fail(tweak, "Unknown", option.Label, $"Could not read the current value, so nothing was changed. {ex.Message}");
        }

        var beforeText = tweak.DescribeState(before);
        if (tweak.MatchOption(before) == optionId)
            return new TweakResult(true, $"{tweak.Name} is already set to {option.Label}.", true);

        // 1. Back up (persisted to disk before the system is touched).
        try
        {
            _store.EnsureOriginal(tweak.Id, tweak.Name, before, beforeText);
        }
        catch (Exception ex)
        {
            Log.Error($"Backup of '{tweak.Id}' failed – change aborted.", ex);
            return Fail(tweak, beforeText, option.Label, $"The backup could not be saved, so nothing was changed. {ex.Message}");
        }

        // 2. Apply, rolling back on failure.
        try
        {
            Log.Info($"Applying '{tweak.Id}': {before} → {optionId}");
            tweak.ApplyOption(optionId);
        }
        catch (Exception ex)
        {
            Log.Error($"Applying '{tweak.Id}' failed; rolling back.", ex);
            TryRollback(tweak, before);
            return Fail(tweak, beforeText, option.Label, ex.Message);
        }

        // 3. Verify by reading the value back.
        var verified = false;
        try
        {
            var after = tweak.CaptureState();
            verified = tweak.MatchOption(after) == optionId;

            // Back exactly where it started (the user picked the original option again): nothing is
            // changed any more, so the backup is dropped and Restore doesn't list it.
            if (verified && _store.GetOriginal(tweak.Id) is { } original && original.OriginalRaw == after)
            {
                _store.RemoveOriginal(tweak.Id);
                Log.Info($"'{tweak.Id}' is back to its original value; backup cleared.");
            }
        }
        catch (Exception ex)
        {
            Log.Warning($"Could not verify '{tweak.Id}' after applying.", ex);
        }

        var message = verified
            ? $"{tweak.Name} set to {option.Label}."
            : $"{tweak.Name} was changed, but reading it back did not confirm the new value.";
        _store.AddHistory(new HistoryEntry
        {
            Timestamp = DateTime.Now, TweakId = tweak.Id, TweakName = tweak.Name,
            Action = HistoryAction.Applied, From = beforeText, To = option.Label,
            Message = verified ? "Verified" : "Not verified"
        });
        Log.Info(message);
        StateChanged?.Invoke();
        return new TweakResult(true, message, verified);
    }

    /// <summary>
    /// Drops backups of settings that are already exactly back at their original value (for example set back by hand),
    /// so Restore only lists real changes. Returns how many were cleared.
    /// </summary>
    public int PruneUnchanged()
    {
        var cleared = 0;
        foreach (var backup in _store.Originals)
        {
            var tweak = Find(backup.TweakId);
            if (tweak == null) continue;
            try
            {
                if (tweak.CaptureState() != backup.OriginalRaw) continue;
                _store.RemoveOriginal(backup.TweakId);
                cleared++;
                Log.Info($"'{backup.TweakId}' is already at its original value; backup cleared.");
            }
            catch (Exception ex)
            {
                Log.Debug($"Could not check '{backup.TweakId}' for pruning: {ex.Message}");
            }
        }
        if (cleared > 0) StateChanged?.Invoke();
        return cleared;
    }

    /// <summary>Restores the backed-up original value of <paramref name="tweak"/>.</summary>
    public TweakResult Restore(Tweak tweak)
    {
        var backup = _store.GetOriginal(tweak.Id);
        if (backup == null)
            return new TweakResult(false, $"No backup exists for {tweak.Name}.", false);

        if (tweak.RequiresAdmin && !_isElevated())
            return Fail(tweak, "", backup.OriginalDescription, "Restoring this setting requires administrator rights.");

        string currentText;
        try { currentText = tweak.DescribeState(tweak.CaptureState()); }
        catch { currentText = "Unknown"; }

        try
        {
            Log.Info($"Restoring '{tweak.Id}' to {backup.OriginalRaw}");
            tweak.RestoreState(backup.OriginalRaw);
        }
        catch (Exception ex)
        {
            Log.Error($"Restoring '{tweak.Id}' failed.", ex);
            return Fail(tweak, currentText, backup.OriginalDescription, ex.Message);
        }

        var verified = false;
        try { verified = tweak.CaptureState() == backup.OriginalRaw; }
        catch (Exception ex) { Log.Warning($"Could not verify restore of '{tweak.Id}'.", ex); }

        if (verified) _store.RemoveOriginal(tweak.Id);

        var message = verified
            ? $"{tweak.Name} restored to {backup.OriginalDescription}."
            : $"{tweak.Name} was restored, but reading it back did not match the backup. The backup has been kept.";
        _store.AddHistory(new HistoryEntry
        {
            Timestamp = DateTime.Now, TweakId = tweak.Id, TweakName = tweak.Name,
            Action = HistoryAction.Restored, From = currentText, To = backup.OriginalDescription,
            Message = verified ? "Verified" : "Not verified – backup kept"
        });
        Log.Info(message);
        StateChanged?.Invoke();
        return new TweakResult(verified, message, verified);
    }

    /// <summary>Restores every setting that has a backup. Skips admin-only ones when not elevated.</summary>
    public IReadOnlyList<(Tweak Tweak, TweakResult Result)> RestoreAll()
    {
        var results = new List<(Tweak, TweakResult)>();
        foreach (var backup in _store.Originals)
        {
            var tweak = Find(backup.TweakId);
            if (tweak == null)
            {
                Log.Warning($"Backup for unknown tweak '{backup.TweakId}' skipped.");
                continue;
            }
            results.Add((tweak, Restore(tweak)));
        }
        return results;
    }

    private void TryRollback(Tweak tweak, string before)
    {
        try
        {
            tweak.RestoreState(before);
            Log.Info($"Rolled back '{tweak.Id}' to {before}.");
        }
        catch (Exception ex)
        {
            Log.Error($"Rollback of '{tweak.Id}' failed. The original value is still in the Restore Centre.", ex);
        }
    }

    private TweakResult Fail(Tweak tweak, string from, string to, string reason)
    {
        try
        {
            _store.AddHistory(new HistoryEntry
            {
                Timestamp = DateTime.Now, TweakId = tweak.Id, TweakName = tweak.Name,
                Action = HistoryAction.Failed, From = from, To = to, Message = reason
            });
        }
        catch (Exception ex)
        {
            Log.Error("Could not record failure in history.", ex);
        }
        StateChanged?.Invoke();
        return new TweakResult(false, reason, false);
    }
}
