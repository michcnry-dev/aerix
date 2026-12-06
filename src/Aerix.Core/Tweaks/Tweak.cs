namespace Aerix.Core.Tweaks;

/// <summary>How much could go wrong if the change has unexpected side effects.</summary>
public enum RiskLevel
{
    /// <summary>Per-user preference, instantly reversible, no effect on security or stability.</summary>
    Low,
    /// <summary>Affects a Windows feature for all users or disables functionality someone may rely on.</summary>
    Medium,
    /// <summary>
    /// Could cause heat, instability or slower performance if misused. The free app ships none; AERIX Pro's Advanced tab
    /// has a few, each explained and confirmed with a warning. Nothing that weakens security is ever offered.
    /// </summary>
    High
}

/// <summary>One selectable target state of a tweak.</summary>
public sealed record TweakOption(string Id, string Label)
{
    /// <summary>The label, so UI automation and screen readers announce the option by name.</summary>
    public override string ToString() => Label;
}

/// <summary>
/// A single, documented Windows setting the application can read, change and restore.
///
/// Rules every implementation must follow:
/// <list type="bullet">
/// <item>Use only documented mechanisms (Win32 APIs, documented policies, documented command-line tools)
///       and cite the documentation in <see cref="DocumentationUrl"/>.</item>
/// <item><see cref="CaptureState"/> must return enough information for <see cref="RestoreState"/> to put the
///       setting back exactly as it was.</item>
/// <item>Never claim a performance gain in <see cref="Effect"/> without measurement; describe what changes instead.</item>
/// </list>
/// </summary>
public abstract class Tweak
{
    /// <summary>Stable identifier used as the backup key. Never change it once released.</summary>
    public abstract string Id { get; }
    public abstract string Name { get; }
    /// <summary>One short line for the minimal list view.</summary>
    public abstract string Summary { get; }
    /// <summary>Page the tweak appears on: "Gaming" or "Windows".</summary>
    public abstract string Category { get; }
    /// <summary>
    /// True for changes AERIX recommends to everyone (and includes in "Optimize My PC" by default).
    /// False for optional changes that depend on personal preference or hardware.
    /// </summary>
    public virtual bool IsRecommended => false;
    /// <summary>Group heading within the page (e.g. "Input").</summary>
    public abstract string Group { get; }
    /// <summary>What the setting is and what changing it does.</summary>
    public abstract string Description { get; }
    /// <summary>Honest summary of the expected effect (and what it does NOT do).</summary>
    public abstract string Effect { get; }
    public abstract RiskLevel Risk { get; }
    /// <summary>Why the risk level was chosen.</summary>
    public abstract string RiskReason { get; }
    /// <summary>Documented mechanism used, shown to the user (e.g. "SystemParametersInfo · SPI_SETMOUSE").</summary>
    public abstract string Mechanism { get; }
    /// <summary>Microsoft documentation for the mechanism.</summary>
    public abstract string DocumentationUrl { get; }

    public virtual bool RequiresAdmin => false;
    /// <summary>Who the change applies to.</summary>
    public virtual string Scope => RequiresAdmin ? "All users on this PC" : "Current user only";
    /// <summary>Optional note such as "Takes effect after the game is restarted".</summary>
    public virtual string? ApplyNote => null;

    /// <summary>
    /// The "optimised for gaming" option. Toggle-style tweaks show ON when this option is active.
    /// Null for multi-choice tweaks such as the power plan.
    /// </summary>
    public virtual string? RecommendedOptionId => null;
    public virtual string? RecommendationReason => null;

    /// <summary>Options the user can choose between. May be computed at runtime (e.g. power plans).</summary>
    public abstract IReadOnlyList<TweakOption> GetOptions();

    /// <summary>Reads the current raw state in a form that <see cref="RestoreState"/> accepts.</summary>
    public abstract string CaptureState();

    /// <summary>Maps a raw state to an option id, or null if it matches none (custom value).</summary>
    public abstract string? MatchOption(string rawState);

    /// <summary>Human-readable description of a raw state.</summary>
    public virtual string DescribeState(string rawState)
    {
        var id = MatchOption(rawState);
        return GetOptions().FirstOrDefault(o => o.Id == id)?.Label ?? $"Custom ({rawState})";
    }

    /// <summary>Changes the setting to the given option.</summary>
    public abstract void ApplyOption(string optionId);

    /// <summary>Puts the setting back to a previously captured raw state.</summary>
    public abstract void RestoreState(string rawState);

    /// <summary>
    /// False when the change would do nothing useful on this PC right now (for example the monitor
    /// already runs at its highest refresh rate). Such tweaks are hidden unless AERIX changed them.
    /// </summary>
    public virtual bool IsApplicable() => true;

    /// <summary>Returns false with a reason when the tweak cannot be used on this PC.</summary>
    public virtual bool IsAvailable(out string reason)
    {
        reason = "";
        return true;
    }
}

/// <summary>Thrown by a tweak when the underlying API reports failure.</summary>
public sealed class TweakException : Exception
{
    public TweakException(string message, Exception? inner = null) : base(message, inner) { }
}
