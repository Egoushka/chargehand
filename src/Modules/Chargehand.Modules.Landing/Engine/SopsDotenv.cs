using System.Text;
using System.Text.RegularExpressions;

namespace Chargehand.Modules.Landing.Engine;

/// <summary>Whether a dotenv file has the shape of one sops sealed whole for age recipients: every line is a shape sops writes, every value is an
/// <c>ENC[...]</c> with a nonce and a tag of the lengths sops uses, and the metadata carries the MAC and a data key wrapped in an age file for an X25519
/// or an age-plugin-se (Secure Enclave, <c>piv-p256</c>) recipient. A line it does not know fails the file, so a value left plain by a suffix or regex rule, a plain comment and another format all do.
/// <para>It reads the shape only: it cannot open the file or check the MAC, so it stops mistakes and not a forger. Plain text written as whole base64 in a
/// <c>data:</c> field reads as ciphertext, as do bytes of the right length inside the age header. sops leaves an empty value empty, so a line ending in
/// <c>=</c> passes under an upper-case name with an underscore, and an upper-case secret holding an underscore would too. Names are never sealed.</para></summary>
internal static partial class SopsDotenv
{
    private const int NonceBytes = 32;    // sops's own GCM nonce size
    private const int TagBytes = 16;
    private const int SealedKeyBytes = 64;    // age: a 16-byte payload nonce, the 32-byte data key and its 16-byte tag

    private const string Base64 = "[A-Za-z0-9+/]+={0,2}";

    private const string Sealed = @"ENC\[AES256_GCM,data:(?<data>" + Base64 + "),iv:(?<iv>" + Base64 + "),tag:(?<tag>" + Base64 + "),type:";

    private const string Value = Sealed + @"(?:str|int|float|bool|bytes)\]";

    // The stanzas that may hold the wrapped key, each argument and body at the one length its bytes encode to (unpadded base64). X25519: a 32-byte share and
    // the 32-byte wrapped file key. piv-p256, as age-plugin-se writes it for an age1se recipient: a 4-byte key tag, a 33-byte compressed share, the same body.
    private const string Stanza = @"-> (?:X25519 [A-Za-z0-9+/]{43}|piv-p256 [A-Za-z0-9+/]{6} [A-Za-z0-9+/]{44})\n[A-Za-z0-9+/]{43}\n";

    public static bool IsSealed(string content)
    {
        var (mac, key) = (false, false);
        foreach (var line in content.Split('\n').Where(l => l.Length > 0))
        {
            var shape = Line().Match(line);
            if (!shape.Success || !Measures(shape))
                return false;
            mac |= line.StartsWith("sops_mac=", StringComparison.Ordinal);
            key |= shape.Groups["armor"].Success;
        }
        return mac && key;
    }

    private static bool Measures(Match shape)
    {
        if (shape.Groups["armor"] is { Success: true } armor)
            return IsSealedKey(armor.Value.Replace(@"\n", "", StringComparison.Ordinal));
        if (shape.Groups["data"] is not { Success: true } data)
            return true;
        return Length(data.Value) > 0 && Length(shape.Groups["iv"].Value) == NonceBytes && Length(shape.Groups["tag"].Value) == TagBytes;
    }

    /// <summary>How many bytes a padded base64 text holds, or -1 when it is not whole base64.</summary>
    private static int Length(string base64) => Convert.TryFromBase64String(base64, new byte[base64.Length], out var n) ? n : -1;

    private static bool IsSealedKey(string base64)
    {
        var bytes = new byte[base64.Length];
        if (!Convert.TryFromBase64String(base64, bytes, out var n))
            return false;
        var file = Encoding.Latin1.GetString(bytes, 0, n);    // one character a byte: the payload after the header is binary
        var header = AgeHeader().Match(file);
        return header.Success && file.Length - header.Length == SealedKeyBytes;
    }

    [GeneratedRegex(@"\Aage-encryption\.org/v1\n(?:" + Stanza + @")+--- [A-Za-z0-9+/]{43}\n")]
    private static partial Regex AgeHeader();

    [GeneratedRegex(@"^(?:"
        + @"#" + Sealed + @"comment\]"
        + @"|sops_mac=" + Value
        + @"|sops_age__list_[0-9]+__map_enc=-----BEGIN AGE ENCRYPTED FILE-----\\n(?<armor>(?:[A-Za-z0-9+/=]+\\n)+)-----END AGE ENCRYPTED FILE-----\\n"
        // bech32 after the prefix: a 32-byte X25519 key is 58 characters with its checksum, a 33-byte compressed P-256 key is 59.
        + @"|sops_age__list_[0-9]+__map_recipient=age1(?:[02-9ac-hj-np-z]{58}|se1[02-9ac-hj-np-z]{59})"
        + @"|sops_lastmodified=[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z"
        + @"|sops_unencrypted_suffix=_unencrypted"
        + @"|sops_version=[0-9]+\.[0-9]+\.[0-9]+"
        + @"|(?!sops_)[A-Za-z_][A-Za-z0-9_.-]*=" + Value
        + @"|(?!sops_)(?=[A-Z0-9]*_)[A-Z_][A-Z0-9_]*="
        + @")\z")]
    private static partial Regex Line();
}
