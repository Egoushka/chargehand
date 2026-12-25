using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Chargehand.Modules.Landing.Engine;

/// <summary>The proof store and prover over HTTP, matching <c>bin/tcache.py</c>'s contract: the dispatcher's public key is pinned on first
/// use, the signed image statement gives the container contract, and a unit record is read from <c>/ac/&lt;key&gt;</c> and its CAS blob,
/// hash-checked and verified before its verdict is trusted. No credential is needed: these endpoints are read-only.</summary>
internal sealed class HttpProofRecords : IProofRecords
{
    private const string DefaultStore = "http://100.64.0.4:9482";

    private const string DefaultProver = "http://100.64.0.4:9480";

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    private static readonly JsonDocumentOptions JsonOptions = new() { MaxDepth = 32 };

    private readonly HttpClient _http;
    private readonly string _store;
    private readonly string _prover;
    private readonly string _pinFile;
    private readonly object _pinLock = new();

    public HttpProofRecords(string? store, string? prover, string? pinFile)
        : this(NewClient(), store, prover, pinFile)
    {
    }

    internal HttpProofRecords(HttpClient http, string? store, string? prover, string? pinFile)
    {
        _http = http;
        var storeEndpoint = string.IsNullOrWhiteSpace(store) ? Environment.GetEnvironmentVariable("TCACHE_STORE") : store;
        var proverEndpoint = string.IsNullOrWhiteSpace(prover) ? Environment.GetEnvironmentVariable("TCACHE_PROVER") : prover;
        _store = (string.IsNullOrWhiteSpace(storeEndpoint) ? DefaultStore : storeEndpoint).TrimEnd('/');
        _prover = (string.IsNullOrWhiteSpace(proverEndpoint) ? DefaultProver : proverEndpoint).TrimEnd('/');
        _pinFile = string.IsNullOrWhiteSpace(pinFile) ? DefaultPinFile() : pinFile;
    }

    private static string DefaultPinFile()
    {
        var cache = Environment.GetEnvironmentVariable("TCACHE_CACHE");
        if (string.IsNullOrWhiteSpace(cache))
        {
            var home = Environment.GetEnvironmentVariable("HOME");
            if (string.IsNullOrWhiteSpace(home))
                home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            cache = Path.Combine(home, ".cache", "tcache");
        }
        return Path.Combine(cache, "pubkey");
    }

    private static HttpClient NewClient() => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        ConnectTimeout = TimeSpan.FromSeconds(10),
    })
    {
        Timeout = TimeSpan.FromSeconds(10),
    };

    public async Task<ProofImage> ImageAsync(CancellationToken ct)
    {
        var publicKey = await PublicKeyAsync(ct);
        var (status, body) = await GetAsync(_prover + "/attest/image", ct);
        if (status != 200)
            throw new ProofUnavailable($"prover has no check image (HTTP {status})");
        if (!TrySigned(body, out var rawBody, out var signature) || !Ed25519.Verify(publicKey, rawBody, signature))
            throw new ProofUnavailable("the check image statement is not signed by the pinned key");
        try
        {
            using var doc = JsonDocument.Parse(rawBody, JsonOptions);
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("image", out var image) || image.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(image.GetString()) ||
                !doc.RootElement.TryGetProperty("env", out var env) || env.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(env.GetString()))
                throw new ProofUnavailable("the prover's image statement is not a tcache/2 attestation");
            return new ProofImage(image.GetString()!, env.GetString()!, publicKey);
        }
        catch (JsonException e)
        {
            throw new ProofUnavailable("the prover's image statement is not JSON: " + e.Message);
        }
    }

    public async Task<ProofRecord> LookupAsync(string key, string repo, byte[] publicKey, CancellationToken ct)
    {
        var (status, actionResult) = await GetAsync($"{_store}/ac/{key}", ct);
        if (status != 200)
            return ProofRecord.Missing;
        var hash = RecordHash(actionResult);
        if (hash is null || !IsSha256Hex(hash))
            return ProofRecord.Missing;
        var (casStatus, raw) = await GetAsync($"{_store}/cas/{hash}", ct);
        if (casStatus != 200 || !string.Equals(Convert.ToHexStringLower(SHA256.HashData(raw)), hash, StringComparison.Ordinal))
            return ProofRecord.Missing;
        if (!TrySigned(raw, out var body, out var signature) || !Ed25519.Verify(publicKey, body, signature))
            return ProofRecord.Missing;
        return Verdict(body, key, repo);
    }

    private async Task<byte[]> PublicKeyAsync(CancellationToken ct)
    {
        var (status, body) = await GetAsync(_prover + "/attest/pubkey", ct);
        string? live = null;
        if (status == 200)
        {
            try
            {
                using var doc = JsonDocument.Parse(body, JsonOptions);
                if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                    !doc.RootElement.TryGetProperty("ed25519", out var key) || key.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(key.GetString()))
                    throw new ProofUnavailable("the prover's public key response is malformed");
                live = key.GetString();
            }
            catch (JsonException e)
            {
                throw new ProofUnavailable("the prover's public key response is not JSON: " + e.Message);
            }
        }
        lock (_pinLock)
        {
            var pinned = File.Exists(_pinFile) ? File.ReadAllText(_pinFile).Trim() : null;
            if (!string.IsNullOrEmpty(pinned) && !string.IsNullOrEmpty(live) && pinned != live)
                throw new ProofUnavailable("the prover's public key changed since it was pinned");
            if (string.IsNullOrEmpty(pinned) && !string.IsNullOrEmpty(live))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_pinFile))!);
                File.WriteAllText(_pinFile, live);
                pinned = live;
            }
            var selected = !string.IsNullOrEmpty(pinned) ? pinned : live;
            if (string.IsNullOrEmpty(selected))
                throw new ProofUnavailable("no public key from the prover");
            try
            {
                var key = Convert.FromBase64String(selected);
                return key.Length == 32 ? key : throw new ProofUnavailable("the prover's public key is not Ed25519");
            }
            catch (FormatException)
            {
                throw new ProofUnavailable("the prover's public key is not base64");
            }
        }
    }

    private async Task<(int Status, byte[] Body)> GetAsync(string url, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode != HttpStatusCode.OK)
            return ((int)response.StatusCode, []);
        return (200, await response.Content.ReadAsByteArrayAsync(ct));
    }

    private static bool TrySigned(byte[] raw, out byte[] body, out byte[] signature)
    {
        body = [];
        signature = [];
        try
        {
            using var doc = JsonDocument.Parse(raw, JsonOptions);
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("body", out var bodyValue) || bodyValue.ValueKind != JsonValueKind.String ||
                !doc.RootElement.TryGetProperty("sig", out var sigValue) || sigValue.ValueKind != JsonValueKind.String)
                return false;
            return TryBase64(bodyValue.GetString()!, 0, out body) && TryBase64(sigValue.GetString()!, 64, out signature);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryBase64(string text, int expectedLength, out byte[] bytes)
    {
        bytes = [];
        try
        {
            bytes = Convert.FromBase64String(text);
            return expectedLength == 0 || bytes.Length == expectedLength;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static ProofRecord Verdict(byte[] body, string key, string repo)
    {
        try
        {
            using var doc = JsonDocument.Parse(body, JsonOptions);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return ProofRecord.Missing;
            if (!root.TryGetProperty("networked", out var networked) || networked.ValueKind != JsonValueKind.False)
                return ProofRecord.Missing;
            if (!root.TryGetProperty("v", out var v) || v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var version) || version != 2)
                return ProofRecord.Missing;
            // GitHub owner and repository names are case-insensitive: the prover signs "Owner/name", a submission may say "owner/name".
            if (!StringIs(root, "kind", "unit") || !StringIs(root, "claimed_repo", repo, StringComparison.OrdinalIgnoreCase) || !StringIs(root, "key", key))
                return ProofRecord.Missing;
            if (!root.TryGetProperty("verdict", out var verdict) || verdict.ValueKind != JsonValueKind.String)
                return ProofRecord.Missing;
            return verdict.GetString() switch
            {
                "pass" => ProofRecord.Pass,
                "fail" => ProofRecord.Red,
                _ => ProofRecord.Missing,
            };
        }
        catch (JsonException)
        {
            return ProofRecord.Missing;
        }
    }

    private static bool StringIs(JsonElement root, string name, string expected, StringComparison comparison = StringComparison.Ordinal) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && string.Equals(value.GetString(), expected, comparison);

    private static string? RecordHash(byte[] actionResult)
    {
        if (!TryFields(actionResult, out var fields))
            return null;
        foreach (var field in fields)
        {
            if (field.Number != 2 || field.Wire != 2 || !TryRecordInfo(field.Data, out var info))
                continue;
            var (found, hash) = LocatorHash(info);
            if (found)
                return hash;
        }
        return null;
    }

    private static bool TryRecordInfo(byte[] data, out byte[] info)
    {
        info = [];
        if (!TryFields(data, out var inner))
            return false;
        string? name = null;
        byte[]? recordInfo = null;
        foreach (var part in inner)
        {
            if (part.Wire != 2)
                continue;
            if (part.Number == 1)
                name = Encoding.UTF8.GetString(part.Data);
            else if (part.Number == 2)
                recordInfo = part.Data;
        }
        if (name != "record.json" || recordInfo is null)
            return false;
        info = recordInfo;
        return true;
    }

    private static (bool Found, string? Hash) LocatorHash(byte[] info)
    {
        if (!TryFields(info, out var locator))
            return (false, null);
        foreach (var item in locator)
        {
            if (item.Number != 1 || item.Wire != 2)
                continue;
            try
            {
                return (true, StrictUtf8.GetString(item.Data));
            }
            catch (DecoderFallbackException)
            {
                return (true, null);
            }
        }
        return (false, null);
    }

    private static bool TryFields(byte[] buffer, out List<PbField> fields)
    {
        fields = [];
        var i = 0;
        while (i < buffer.Length)
        {
            if (!TryVarint(buffer, ref i, out var tag))
                return false;
            var number = (int)(tag >> 3);
            var wire = (int)(tag & 7);
            if (number == 0)
                return false;
            byte[] data;
            switch (wire)
            {
                case 0:
                    if (!TryVarint(buffer, ref i, out _))
                        return false;
                    data = [];
                    break;
                case 1:
                    if (buffer.Length - i < 8)
                        return false;
                    data = buffer.AsSpan(i, 8).ToArray();
                    i += 8;
                    break;
                case 2:
                    if (!TryVarint(buffer, ref i, out var length) || length > (ulong)(buffer.Length - i))
                        return false;
                    data = buffer.AsSpan(i, (int)length).ToArray();
                    i += (int)length;
                    break;
                case 5:
                    if (buffer.Length - i < 4)
                        return false;
                    data = buffer.AsSpan(i, 4).ToArray();
                    i += 4;
                    break;
                default:
                    return false;
            }
            fields.Add(new PbField(number, wire, data));
        }
        return true;
    }

    private static bool TryVarint(byte[] buffer, ref int i, out ulong value)
    {
        value = 0;
        var shift = 0;
        while (i < buffer.Length && shift < 64)
        {
            var b = buffer[i++];
            value |= (ulong)(b & 0x7f) << shift;
            if ((b & 0x80) == 0)
                return true;
            shift += 7;
        }
        return false;
    }

    private static bool IsSha256Hex(string value) =>
        value.Length == 64 && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private readonly record struct PbField(int Number, int Wire, byte[] Data);
}

internal sealed class ProofUnavailable(string message) : Exception(message);
