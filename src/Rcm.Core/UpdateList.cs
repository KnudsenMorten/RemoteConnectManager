using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Rcm.Core;

/// <summary>A newer version on the website.</summary>
public sealed record WebUpdate(string Version, Uri Address, string Sha256, long Size, IReadOnlyList<string> Changes);

/// <summary>
/// Reads the list of versions on the website, in the format of Invardia's other products: a manifest, signed by Invardia. Whoever
/// controls the website can't sign, so can't change RCM. Only the signed bytes are read, and they hold the hash of the setup file.
/// </summary>
public static class UpdateList
{
    private sealed record Change(string Version, string Text);
    private sealed record Content(string Product, string Kind, string Version, string Sha256, long Size, long Sequence, bool Rollback, Change[]? Changes);
    private sealed record Envelope(string? ManifestB64, string? Signature);

    /// <summary>CN=Invardia-Updates. Install-RCM.ps1 has the same key.</summary>
    public const string Modulus = "tLDrlMq1et3H3vIomcjokhFXfkkyaYVT2F-BByLGk8Pa7lrN7xd-53AbJ3keqv0ZZSQG_V0rKFxbt5b0m7YTNKbBUXvsgLLFQQbouDu-Am-8blzNBjIyDKoQKYKYaYfCbL3Tjdil7RD5pFNV6Qt3wW54jzhPEmyArr2xRjVUOg2WYQe9CpD_pd6-ww9dFlGQwtT_VJvLs0xcXsJkitfxe5tJ7PV8BUKoDpXJQNl6j2M6iqILxAujBxFB3_fGHEfooDJGWu1jkqp2mW2yXots_3ZtKUlnAmwANQNAsVWAxLq-8bLy6b3VTIvMMWw9JyZubBhU8OriW3OBKK6O2k5CV_-O5b0zf_TaQSr64Mq2VPtKkzY1weiFRlwDzEfq-aiLzr-HWx1tB43QEISNoBkrdhC-G9wjCQRgWSoINWbnL--2HOnwdivT9GRaJ38Mng9gqPdrPFfrv6t2ZIn6g5X9GOz_ua1Fi0WyfRJ1ICzzQgiivB0bBdlUtxfV89b0TXwIT9JynV7VYS9uv5H56IXpcuDaWzIueq6bVlWqk6p-cEMviDKMdaME3JW_Q-qNBCF1Q-cCAGl269KtFWQt2aLU2f50JkwW8h5slY1I05PXbJaX26n-Zu9pdrq-us3la8D1v_V9ehsR2s6Xj4cKZRZAURd5ut42R8h7EIe7K17KeZE";

    public static RSA TrustedKey() => RSA.Create(new RSAParameters { Modulus = Convert.FromBase64String(Modulus.Replace('-', '+').Replace('_', '/') + new string('=', (4 - Modulus.Length % 4) % 4)), Exponent = [1, 0, 1] });

    /// <summary>Returns null when the version in use is the newest.</summary>
    /// <param name="seen">The highest sequence this PC has accepted. A lower one is an old list that somebody shows again.</param>
    public static WebUpdate? Read(string json, Uri list, Version current, RSA key, ref long seen)
    {
        var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        Content? content;
        try
        {
            var envelope = JsonSerializer.Deserialize<Envelope>(json, web);
            var manifest = Convert.FromBase64String(envelope?.ManifestB64 ?? "");
            if (manifest.Length == 0 || !key.VerifyData(manifest, Convert.FromBase64String(envelope?.Signature ?? ""), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                throw new RuleException("The list of updates isn't signed by Invardia, so RCM doesn't use it.");
            using var root = JsonDocument.Parse(manifest);
            // Invardia signs other lists with the same key. They have a schema, and are never a version of RCM.
            content = root.RootElement.ValueKind != JsonValueKind.Object || root.RootElement.TryGetProperty("schema", out _) ? null : JsonSerializer.Deserialize<Content>(Encoding.UTF8.GetString(manifest), web);
        }
        catch (Exception e) when (e is JsonException or FormatException) { content = null; }
        if (content is not { Product: "RemoteConnectManager", Kind: "code", Size: > 0, Sequence: > 0 } || !TryVersion(content.Version, out var version) || content.Sha256 is not { Length: 64 } || !content.Sha256.All(char.IsAsciiHexDigit))
            throw new RuleException("The list of updates on the website can't be read.");
        if (content.Sequence < seen) throw new RuleException("The list of updates is older than one RCM has already seen, so RCM doesn't use it.");
        seen = content.Sequence;
        // After a withdrawal the list shows an older version. RCM never goes back by itself.
        if (content.Rollback || version <= current) return null;

        if (list.Scheme != Uri.UriSchemeHttps) throw new RuleException("The list of updates on the website isn't valid.");
        var changes = (content.Changes ?? []).Where(c => c.Text is not null && TryVersion(c.Version, out var v) && v > current && v <= version).Select(c => c.Text).ToArray();
        return new WebUpdate(version.ToString(), new Uri(list, $"RCM-Setup-{version}.exe"), content.Sha256, content.Size, changes.Length > 0 ? changes : ["Version " + version]);
    }

    private static bool TryVersion(string? text, out Version version) => System.Version.TryParse(text, out version!) && version is { Build: >= 0, Revision: -1 };
}
