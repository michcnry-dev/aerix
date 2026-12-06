using System.Net.Http;
using System.Text.Json;
using Aerix.Core.Common;
using Aerix.Core.Logging;

namespace Aerix.Core.Licensing;

/// <summary>Where AERIX Pro is sold. Empty until the Gumroad product exists.</summary>
public static class ProStore
{
    /// <summary>
    /// Gumroad product id (seller dashboard › product › Content tab › license key block).
    /// Not a secret: Gumroad's verify endpoint only needs this and the buyer's key.
    /// </summary>
    public const string GumroadProductId = "8IUqyFX1MzZ1ATSqfoUj3g==";

    /// <summary>
    /// Public product page, e.g. https://name.gumroad.com/l/aerix-pro. Left empty until the product is
    /// published: while it's empty AERIX says "coming soon" and shows no Buy button or key box.
    /// </summary>
    public const string BuyUrl = "https://michcraft7.gumroad.com/l/aerix-pro";

    public static bool IsOnSale => GumroadProductId.Length > 0 && BuyUrl.Length > 0;
}

public enum LicenseCheckOutcome
{
    /// <summary>The store confirmed the key is valid for AERIX Pro.</summary>
    Valid,
    /// <summary>The store says the key is wrong, refunded, charged back or disabled.</summary>
    Invalid,
    /// <summary>Could not reach the store (offline, timeout, server error). Says nothing about the key.</summary>
    Unreachable
}

public sealed record LicenseCheck(LicenseCheckOutcome Outcome, string Message, int Uses = 0, string? Email = null);

/// <summary>Asks the store whether a license key is valid.</summary>
public interface ILicenseVerifier
{
    /// <param name="countActivation">True on first activation on this PC (counts towards the device limit).</param>
    Task<LicenseCheck> VerifyAsync(string licenseKey, bool countActivation, CancellationToken cancellationToken = default);
}

/// <summary>
/// Gumroad's documented license check: POST https://api.gumroad.com/v2/licenses/verify with
/// product_id, license_key and increment_uses_count. No account token is needed or stored.
/// https://gumroad.com/api#licenses
/// </summary>
public sealed class GumroadLicenseVerifier : ILicenseVerifier
{
    public const string Endpoint = "https://api.gumroad.com/v2/licenses/verify";

    private static readonly HttpClient SharedClient = new() { Timeout = TimeSpan.FromSeconds(15) };

    private readonly string _productId;
    private readonly HttpClient _http;

    public GumroadLicenseVerifier(string productId, HttpClient? http = null)
    {
        _productId = productId;
        _http = http ?? SharedClient;
    }

    public async Task<LicenseCheck> VerifyAsync(string licenseKey, bool countActivation, CancellationToken cancellationToken = default)
    {
        if (_productId.Length == 0)
            return new LicenseCheck(LicenseCheckOutcome.Unreachable, "AERIX Pro isn't on sale yet.");

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["product_id"] = _productId,
            ["license_key"] = licenseKey,
            ["increment_uses_count"] = countActivation ? "true" : "false",
        });

        try
        {
            using var response = await _http.PostAsync(Endpoint, form, cancellationToken).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return Parse((int)response.StatusCode, body, _productId);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            Log.Warning("Could not reach Gumroad to check the AERIX Pro license.", ex);
            return new LicenseCheck(LicenseCheckOutcome.Unreachable, "Couldn't reach the store. Check your internet connection and try again.");
        }
    }

    /// <summary>Interprets Gumroad's reply. Public for tests.</summary>
    public static LicenseCheck Parse(int statusCode, string body, string expectedProductId)
    {
        JsonElement root;
        try
        {
            root = JsonDocument.Parse(body).RootElement;
        }
        catch (JsonException)
        {
            // Not JSON: a 5xx page or a proxy error. Don't treat that as a bad key.
            return statusCode is >= 400 and < 500
                ? new LicenseCheck(LicenseCheckOutcome.Invalid, "The store rejected this license key.")
                : new LicenseCheck(LicenseCheckOutcome.Unreachable, "The store didn't answer properly. Try again later.");
        }

        if (!Bool(root, "success"))
        {
            if (statusCode >= 500)
                return new LicenseCheck(LicenseCheckOutcome.Unreachable, "The store is having problems. Try again later.");
            var message = Str(root, "message");
            return new LicenseCheck(LicenseCheckOutcome.Invalid,
                string.IsNullOrWhiteSpace(message) ? "This license key isn't valid for AERIX Pro." : message!);
        }

        if (!root.TryGetProperty("purchase", out var purchase) || purchase.ValueKind != JsonValueKind.Object)
            return new LicenseCheck(LicenseCheckOutcome.Invalid, "The store didn't return a purchase for this key.");

        var productId = Str(purchase, "product_id");
        if (productId != null && productId != expectedProductId)
            return new LicenseCheck(LicenseCheckOutcome.Invalid, "This key is for a different product.");
        if (Bool(purchase, "refunded"))
            return new LicenseCheck(LicenseCheckOutcome.Invalid, "This purchase was refunded.");
        if (Bool(purchase, "chargebacked"))
            return new LicenseCheck(LicenseCheckOutcome.Invalid, "This purchase was charged back.");
        if (Bool(purchase, "disputed") && !Bool(purchase, "dispute_won"))
            return new LicenseCheck(LicenseCheckOutcome.Invalid, "This purchase is disputed.");

        var uses = root.TryGetProperty("uses", out var u) && u.TryGetInt32(out var n) ? n : 0;
        return new LicenseCheck(LicenseCheckOutcome.Valid, "License confirmed.", uses, Str(purchase, "email"));
    }

    private static bool Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}

/// <summary>What is saved in <see cref="AppPaths.LicenseFile"/>.</summary>
public sealed class LicenseState
{
    public string? Key { get; set; }
    public bool Valid { get; set; }
    public DateTime? ActivatedAt { get; set; }
    public DateTime? LastVerifiedAt { get; set; }
    /// <summary>Why the key stopped being valid (shown in Settings).</summary>
    public string? Problem { get; set; }
}

/// <summary>
/// Holds the AERIX Pro license on this PC. The key is checked with the store when it is
/// entered and then about once a week; if the PC is offline, Pro keeps working for
/// <see cref="OfflineGrace"/> after the last successful check.
/// </summary>
public sealed class LicenseService
{
    /// <summary>How many PCs one key may be activated on.</summary>
    public const int MaxActivations = 5;
    public static readonly TimeSpan RecheckInterval = TimeSpan.FromDays(7);
    public static readonly TimeSpan OfflineGrace = TimeSpan.FromDays(30);

    private readonly ILicenseVerifier _verifier;
    private readonly string _file;
    private readonly Func<DateTime> _now;

    public LicenseService()
        : this(new GumroadLicenseVerifier(ProStore.GumroadProductId), AppPaths.LicenseFile, () => DateTime.UtcNow) { }

    public LicenseService(ILicenseVerifier verifier, string file, Func<DateTime> now)
    {
        _verifier = verifier;
        _file = file;
        _now = now;
        State = JsonFile.ReadOrDefault<LicenseState>(file);
    }

    public LicenseState State { get; private set; }

    /// <summary>Raised after the license changes (activated, removed, or found invalid).</summary>
    public event Action? Changed;

    public bool HasKey => !string.IsNullOrEmpty(State.Key);

    /// <summary>True while Pro features may be used.</summary>
    public bool IsActive
    {
        get
        {
#if DEBUG
            // Developer builds only: lets the Pro add-on be tested before the store exists.
            if (Environment.GetEnvironmentVariable("AERIX_PRO_DEV") == "1") return true;
#endif
            return HasKey && State.Valid && State.LastVerifiedAt is { } last && _now() - last <= OfflineGrace;
        }
    }

    /// <summary>True when Pro is valid but hasn't been confirmed with the store for over a week.</summary>
    public bool NeedsRecheck => HasKey && State.Valid && State.LastVerifiedAt is { } last && _now() - last >= RecheckInterval;

    /// <summary>Checks a newly entered key and saves it if the store confirms it.</summary>
    public async Task<LicenseCheck> ActivateAsync(string key, CancellationToken cancellationToken = default)
    {
        key = Normalize(key);
        if (key.Length == 0) return new LicenseCheck(LicenseCheckOutcome.Invalid, "Enter your license key.");

        var check = await _verifier.VerifyAsync(key, countActivation: true, cancellationToken).ConfigureAwait(false);
        if (check.Outcome != LicenseCheckOutcome.Valid) return check;

        if (check.Uses > MaxActivations)
            return new LicenseCheck(LicenseCheckOutcome.Invalid,
                $"This key has been activated on more than {MaxActivations} PCs. Contact support if this is a mistake.");

        var now = _now();
        State = new LicenseState { Key = key, Valid = true, ActivatedAt = now, LastVerifiedAt = now };
        Save();
        Log.Info("AERIX Pro activated.");
        Changed?.Invoke();
        return check;
    }

    /// <summary>Re-checks the saved key if it's due. Offline is fine; only a clear "invalid" turns Pro off.</summary>
    public async Task RefreshIfDueAsync(CancellationToken cancellationToken = default)
    {
        if (!NeedsRecheck) return;

        var check = await _verifier.VerifyAsync(State.Key!, countActivation: false, cancellationToken).ConfigureAwait(false);
        switch (check.Outcome)
        {
            case LicenseCheckOutcome.Valid:
                State.LastVerifiedAt = _now();
                State.Problem = null;
                Save();
                break;
            case LicenseCheckOutcome.Invalid:
                State.Valid = false;
                State.Problem = check.Message;
                Save();
                Log.Warning($"AERIX Pro license is no longer valid: {check.Message}");
                Changed?.Invoke();
                break;
            case LicenseCheckOutcome.Unreachable:
                break; // try again next start
        }
    }

    /// <summary>Forgets the key on this PC.</summary>
    public void Remove()
    {
        State = new LicenseState();
        try { if (File.Exists(_file)) File.Delete(_file); }
        catch (Exception ex) { Log.Warning("Could not delete the license file.", ex); }
        Changed?.Invoke();
    }

    /// <summary>Removes spaces and line breaks picked up when copying the key from an email.</summary>
    public static string Normalize(string? key) => string.Concat((key ?? "").Where(c => !char.IsWhiteSpace(c)));

    private void Save()
    {
        try { JsonFile.Write(_file, State); }
        catch (Exception ex) { Log.Error("Could not save the license.", ex); }
    }
}
