using Aerix.Core.Licensing;
using Aerix.Core.Pro;
using Xunit;

namespace Aerix.Tests;

public class LicenseTests : IDisposable
{
    private const string Product = "prod123";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "aerix-license-" + Guid.NewGuid().ToString("N"));
    private string File_ => Path.Combine(_dir, "license.json");
    private DateTime _now = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private sealed class FakeVerifier : ILicenseVerifier
    {
        public LicenseCheck Next = new(LicenseCheckOutcome.Valid, "ok", 1);
        public List<(string Key, bool Count)> Calls = new();
        public Task<LicenseCheck> VerifyAsync(string key, bool countActivation, CancellationToken ct = default)
        {
            Calls.Add((key, countActivation));
            return Task.FromResult(Next);
        }
    }

    private LicenseService Create(FakeVerifier v) => new(v, File_, () => _now);

    // ------------------------------------------------------------------ Gumroad reply parsing

    private static string Purchase(string extra = "", string product = Product) =>
        "{\"success\":true,\"uses\":2,\"purchase\":{\"product_id\":\"" + product +
        "\",\"email\":\"a@b.c\",\"refunded\":false,\"disputed\":false,\"dispute_won\":false,\"chargebacked\":false" + extra + "}}";

    [Fact]
    public void Parse_ValidPurchase()
    {
        var r = GumroadLicenseVerifier.Parse(200, Purchase(), Product);
        Assert.Equal(LicenseCheckOutcome.Valid, r.Outcome);
        Assert.Equal(2, r.Uses);
    }

    [Theory]
    [InlineData("refunded")]
    [InlineData("chargebacked")]
    [InlineData("disputed")]
    public void Parse_RefundsAndDisputes_AreInvalid(string flag)
    {
        var json = Purchase().Replace($"\"{flag}\":false", $"\"{flag}\":true");
        Assert.Equal(LicenseCheckOutcome.Invalid, GumroadLicenseVerifier.Parse(200, json, Product).Outcome);
    }

    [Fact]
    public void Parse_DisputeWon_IsValid()
    {
        var json = Purchase().Replace("\"disputed\":false", "\"disputed\":true").Replace("\"dispute_won\":false", "\"dispute_won\":true");
        Assert.Equal(LicenseCheckOutcome.Valid, GumroadLicenseVerifier.Parse(200, json, Product).Outcome);
    }

    [Fact]
    public void Parse_OtherProduct_IsInvalid() =>
        Assert.Equal(LicenseCheckOutcome.Invalid, GumroadLicenseVerifier.Parse(200, Purchase(product: "other"), Product).Outcome);

    [Fact]
    public void Parse_UnknownKey_IsInvalidWithStoreMessage()
    {
        var r = GumroadLicenseVerifier.Parse(404, """{"success":false,"message":"That license does not exist for the provided product."}""", Product);
        Assert.Equal(LicenseCheckOutcome.Invalid, r.Outcome);
        Assert.Contains("does not exist", r.Message);
    }

    [Theory]
    [InlineData(500, "<html>error</html>")]
    [InlineData(502, "")]
    [InlineData(503, """{"success":false}""")]
    public void Parse_ServerProblems_AreUnreachable_NotInvalid(int status, string body) =>
        Assert.Equal(LicenseCheckOutcome.Unreachable, GumroadLicenseVerifier.Parse(status, body, Product).Outcome);

    // ------------------------------------------------------------------ license service

    [Fact]
    public async Task Activate_Valid_SavesAndIsActive()
    {
        var v = new FakeVerifier();
        var s = Create(v);
        var r = await s.ActivateAsync("  ABCD-1234 \n");
        Assert.Equal(LicenseCheckOutcome.Valid, r.Outcome);
        Assert.True(s.IsActive);
        Assert.Equal(("ABCD-1234", true), v.Calls.Single());
        Assert.True(Create(new FakeVerifier()).IsActive); // reloaded from disk
    }

    [Fact]
    public async Task Activate_Invalid_SavesNothing()
    {
        var v = new FakeVerifier { Next = new(LicenseCheckOutcome.Invalid, "nope") };
        var s = Create(v);
        await s.ActivateAsync("KEY");
        Assert.False(s.IsActive);
        Assert.False(File.Exists(File_));
    }

    [Fact]
    public async Task Activate_TooManyPcs_IsRefused()
    {
        var v = new FakeVerifier { Next = new(LicenseCheckOutcome.Valid, "ok", LicenseService.MaxActivations + 1) };
        var s = Create(v);
        var r = await s.ActivateAsync("KEY");
        Assert.Equal(LicenseCheckOutcome.Invalid, r.Outcome);
        Assert.False(s.IsActive);
    }

    [Fact]
    public async Task Refresh_OnlyWhenDue_AndDoesNotCountAnActivation()
    {
        var v = new FakeVerifier();
        var s = Create(v);
        await s.ActivateAsync("KEY");

        _now = _now.AddDays(3);
        await s.RefreshIfDueAsync();
        Assert.Single(v.Calls);

        _now = _now.AddDays(5);
        await s.RefreshIfDueAsync();
        Assert.Equal(("KEY", false), v.Calls[1]);
    }

    [Fact]
    public async Task Offline_KeepsProForGracePeriod_ThenStops()
    {
        var v = new FakeVerifier();
        var s = Create(v);
        await s.ActivateAsync("KEY");

        v.Next = new(LicenseCheckOutcome.Unreachable, "offline");
        _now = _now.AddDays(20);
        await s.RefreshIfDueAsync();
        Assert.True(s.IsActive);

        _now = _now.AddDays(11); // 31 days since the last successful check
        Assert.False(s.IsActive);
    }

    [Fact]
    public async Task Refunded_TurnsProOffWithReason()
    {
        var v = new FakeVerifier();
        var s = Create(v);
        await s.ActivateAsync("KEY");

        v.Next = new(LicenseCheckOutcome.Invalid, "This purchase was refunded.");
        _now = _now.AddDays(8);
        await s.RefreshIfDueAsync();
        Assert.False(s.IsActive);
        Assert.Equal("This purchase was refunded.", s.State.Problem);
    }

    [Fact]
    public async Task Remove_ForgetsKey()
    {
        var s = Create(new FakeVerifier());
        await s.ActivateAsync("KEY");
        s.Remove();
        Assert.False(s.IsActive);
        Assert.False(File.Exists(File_));
    }

    [Fact]
    public void Store_IsOnSale_WithAnHttpsGumroadLink_AndAnEmptyProductIdIsNeverValid()
    {
        Assert.True(ProStore.IsOnSale);
        Assert.StartsWith("https://", ProStore.BuyUrl);
        Assert.Contains("gumroad.com/l/", ProStore.BuyUrl);
        var r = new GumroadLicenseVerifier("").VerifyAsync("KEY", true).Result;
        Assert.NotEqual(LicenseCheckOutcome.Valid, r.Outcome);
    }
}
