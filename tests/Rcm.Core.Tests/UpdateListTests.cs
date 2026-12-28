using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Rcm.Core;
using Xunit;

namespace Rcm.Core.Tests;

public sealed class UpdateListTests : IDisposable
{
    private static readonly Uri List = new("https://example.com/rcm/latest.json");
    private static readonly string Hash = new('a', 64);
    private static readonly Version Old = new(1, 0, 3);
    private readonly RSA _key = RSA.Create(2048);
    public void Dispose() => _key.Dispose();

    private static string Manifest(string version = "1.0.5", string? hash = null, string product = "RemoteConnectManager", string kind = "code", long size = 5, string more = "", long sequence = 7) =>
        $$"""{"product":"{{product}}","kind":"{{kind}}","version":"{{version}}","sha256":"{{hash ?? Hash}}","size":{{size}},"sequence":{{sequence}},{{more}}"changes":[{"version":"1.0.5","text":"New"},{"version":"1.0.4","text":"Also new"},{"version":"1.0.3","text":"Known"}]}""";

    private string Sign(string manifest, RSA? key = null)
    {
        var bytes = Encoding.UTF8.GetBytes(manifest);
        return JsonSerializer.Serialize(new { manifestB64 = Convert.ToBase64String(bytes), signature = Convert.ToBase64String((key ?? _key).SignData(bytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)), keyId = "x" });
    }

    private WebUpdate? Read(string manifest, Version? current = null) => Use(Sign(manifest), List, current ?? Old, _key);
    private static WebUpdate? Use(string text, Uri list, Version current, RSA key) { long seen = 0; return UpdateList.Read(text, list, current, key, ref seen); }

    [Fact]
    public void Newer_version_is_offered_with_only_the_new_changes()
    {
        var update = Read(Manifest())!;
        Assert.Equal(("1.0.5", "https://example.com/rcm/RCM-Setup-1.0.5.exe", Hash, 5L), (update.Version, update.Address.AbsoluteUri, update.Sha256, update.Size));
        Assert.Equal(["New", "Also new"], update.Changes);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(10)]
    public void Same_or_older_version_is_not_offered(int current) => Assert.Null(Read(Manifest(), new Version(1, 0, current)));

    [Fact]
    public void Only_a_list_signed_by_Invardia_is_used()
    {
        using var other = RSA.Create(2048);
        Assert.Contains("isn't signed by Invardia", Assert.Throws<RuleException>(() => Use(Sign(Manifest(), other), List, Old, _key)).Message);
        // The signature of one list on another one.
        var good = JsonDocument.Parse(Sign(Manifest())).RootElement.GetProperty("signature").GetString();
        var changed = JsonSerializer.Serialize(new { manifestB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(Manifest(hash: new('b', 64)))), signature = good });
        Assert.Contains("isn't signed by Invardia", Assert.Throws<RuleException>(() => Use(changed, List, Old, _key)).Message);
        using var trusted = UpdateList.TrustedKey();
        Assert.Equal(4096, trusted.KeySize);
        Assert.Throws<RuleException>(() => Use(Sign(Manifest()), List, Old, trusted));
    }

    [Fact]
    public void An_old_list_is_refused_and_a_withdrawal_offers_nothing()
    {
        long seen = 7;
        Assert.Throws<RuleException>(() => UpdateList.Read(Sign(Manifest("1.0.9", sequence: 6)), List, Old, _key, ref seen));
        Assert.Equal(7, seen);
        Assert.NotNull(UpdateList.Read(Sign(Manifest(sequence: 7)), List, Old, _key, ref seen));
        Assert.Null(UpdateList.Read(Sign(Manifest("1.0.2", sequence: 9)), List, Old, _key, ref seen));
        Assert.Null(UpdateList.Read(Sign(Manifest(sequence: 10, more: "\"rollback\":true,")), List, Old, _key, ref seen));
        Assert.Equal(10, seen);
    }

    [Fact]
    public void A_list_without_https_is_refused() => Assert.Throws<RuleException>(() => Use(Sign(Manifest()), new Uri("http://example.com/latest.json"), Old, _key));

    [Theory]
    [InlineData("<html>Not found</html>")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"manifestB64\":\"%\",\"signature\":\"\"}")]
    public void Something_else_than_a_list_is_refused(string text) => Assert.Throws<RuleException>(() => Use(text, List, Old, _key));

    [Fact]
    public void A_signed_list_for_something_else_is_refused()
    {
        foreach (var manifest in new[] { Manifest("1.0.5.1"), Manifest(hash: "abc"), Manifest(product: "ScheduleIT"), Manifest(kind: "community"), Manifest(size: 0), Manifest(sequence: 0), Manifest(sequence: -1), Manifest(more: "\"schema\":\"x\","), "[]", "1", "null" })
            Assert.Throws<RuleException>(() => Read(manifest));
    }
}
