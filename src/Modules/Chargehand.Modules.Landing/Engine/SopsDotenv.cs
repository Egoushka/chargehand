using System.Text.RegularExpressions;

namespace Chargehand.Modules.Landing.Engine;

/// <summary>Whether a dotenv file is sealed whole by sops for age recipients, so that publishing it publishes no value: every line is a shape sops writes, every
/// value is ciphertext (an empty one, which sops leaves empty, only under a variable name), and the metadata carries the MAC and a wrapped data key. It reads
/// the shape only: it cannot open the file or check the MAC. A line it does not know fails the file, so a value left plain by a suffix or regex rule, a plain
/// comment and another format all do.</summary>
internal static partial class SopsDotenv
{
    private const string Base64 = "[A-Za-z0-9+/]+={0,2}";

    private const string Sealed = @"ENC\[AES256_GCM,data:" + Base64 + ",iv:" + Base64 + ",tag:" + Base64 + ",type:";

    private const string Value = Sealed + @"(?:str|int|float|bool|bytes)\]";

    public static bool IsSealed(string content)
    {
        var (mac, key) = (false, false);
        foreach (var line in content.Split('\n').Where(l => l.Length > 0))
        {
            if (!Line().IsMatch(line))
                return false;
            mac |= line.StartsWith("sops_mac=", StringComparison.Ordinal);
            key |= WrappedKey().IsMatch(line);
        }
        return mac && key;
    }

    [GeneratedRegex(@"^sops_age__list_[0-9]+__map_enc=-----BEGIN AGE ENCRYPTED FILE-----\\n(?:[A-Za-z0-9+/=]+\\n)+-----END AGE ENCRYPTED FILE-----\\n\z")]
    private static partial Regex WrappedKey();

    [GeneratedRegex(@"^(?:"
        + @"#" + Sealed + @"comment\]"
        + @"|sops_mac=" + Value
        + @"|sops_age__list_[0-9]+__map_enc=-----BEGIN AGE ENCRYPTED FILE-----\\n(?:[A-Za-z0-9+/=]+\\n)+-----END AGE ENCRYPTED FILE-----\\n"
        + @"|sops_age__list_[0-9]+__map_recipient=age1[0-9a-z]+"
        + @"|sops_lastmodified=[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z"
        + @"|sops_unencrypted_suffix=_[A-Za-z]+"
        + @"|sops_version=[0-9]+\.[0-9]+\.[0-9]+"
        + @"|(?!sops_)[A-Za-z_][A-Za-z0-9_.-]*=" + Value
        + @"|(?!sops_)[A-Z_][A-Z0-9_]*="
        + @")\z")]
    private static partial Regex Line();
}
