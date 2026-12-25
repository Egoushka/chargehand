using Chargehand.Modules.Landing.Api;

namespace Chargehand.Modules.Landing.Engine;

/// <summary>The signed check image statement and the dispatcher's pinned Ed25519 public key, as read by one proof lookup.</summary>
internal sealed record ProofImage(string Image, string Env, byte[] PublicKey);

internal enum ProofRecord { Missing, Pass, Red, Quarantined }

/// <summary>Where a landing's proof lookup reads the prover's attestation and the store's signed unit records. A source that cannot answer
/// throws; the lookup treats that like any other indecisive case and falls back to the landing's checks.</summary>
internal interface IProofRecords
{
    Task<ProofImage> ImageAsync(CancellationToken ct);

    Task<ProofRecord> LookupAsync(string key, string repo, byte[] publicKey, CancellationToken ct);
}

internal enum ProofGateState { NotApplicable, Skip, Fallback }

/// <summary>What the proof lookup decided: <see cref="SkipChecks"/> only when every affected pure unit has a valid signed passing record;
/// <see cref="Detail"/> says why in one line for the ledger; <see cref="NotApplicable"/> means main has no enabled proof gate and the
/// landing must behave exactly as it did before proof existed (no network, no ledger stage).</summary>
internal sealed record ProofLookupDecision(ProofGateState State, string Detail)
{
    public bool SkipChecks => State == ProofGateState.Skip;

    public bool Stage => State != ProofGateState.NotApplicable;

    public static ProofLookupDecision NotApplicable(string detail) => new(ProofGateState.NotApplicable, detail);

    public static ProofLookupDecision Skip(string detail) => new(ProofGateState.Skip, detail);

    public static ProofLookupDecision Fallback(string reason) => new(ProofGateState.Fallback, "fallback: " + reason);
}

/// <summary>S3 merge by lookup: after derive and scan, select the units main and the merged tree need for the changed paths, using the rules in
/// main's committed <c>tests/units.toml</c> (never the submitted tree's rules), and decide whether every affected pure unit has a valid
/// signed passing record. A changed path no unit covers is a fallback too, unless main's rules list it in <c>[proof] unchecked = ["glob", ...]</c>.
/// Anything the lookup cannot establish returns a fallback, never a skip.</summary>
internal sealed class ProofLookup(IProofRecords records)
{
    // Kept between landings: a parse depends on the blob and its language alone. Two generations of this, so some 200 MB at most.
    private static readonly ProofUnits.ScanCache Scans = new(100L << 20);

    private sealed class LookupState
    {
        public bool HasRules { get; set; }
    }

    public async Task<ProofLookupDecision> LookupAsync(ServiceRepo repo, LandSubmission sub, string main, string commit, IReadOnlyList<string> changed, CancellationToken ct)
    {
        var state = new LookupState();
        try
        {
            return await DecideAsync(repo, sub, main, commit, changed, state, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return state.HasRules ? ProofLookupDecision.Fallback(OneLine(e.Message)) : ProofLookupDecision.NotApplicable("main has no tests/units.toml");
        }
    }

    private async Task<ProofLookupDecision> DecideAsync(ServiceRepo repo, LandSubmission sub, string main, string commit, IReadOnlyList<string> changed,
        LookupState state, CancellationToken ct)
    {
        var baseFiles = await ProofUnits.ReadTreeAsync(repo, main, ct);
        if (!baseFiles.TryGetValue(ProofUnits.UnitsPath, out var unitFile))
            return ProofLookupDecision.NotApplicable("main has no tests/units.toml");
        state.HasRules = true;
        using var blobs = new ProofUnits.BlobReader(repo);
        var doc = ProofToml.Parse(blobs.TextStrict(unitFile.Sha));
        if (!ProofUnits.GateEnabled(doc))
            return ProofLookupDecision.NotApplicable("the proof gate is off in main's tests/units.toml");
        var changedSet = changed.ToHashSet(StringComparer.Ordinal);
        if (changedSet.Contains(ProofUnits.UnitsPath))
            return ProofLookupDecision.Fallback("the change edits tests/units.toml");
        var files = await ProofUnits.ReadTreeAsync(repo, commit, ct);
        var units = ProofUnits.LoadUnits(files, path => blobs.Text(BlobOf(files, path).Sha), doc, Scans);
        if (!units.Any(u => u.Pure))
            return ProofLookupDecision.Fallback("the merged tree has no pure units to prove");
        var before = ProofUnits.LoadUnits(baseFiles, path => blobs.Text(BlobOf(baseFiles, path).Sha), doc, Scans);
        var (affected, unresolved) = ProofUnits.SelectUnits(before, units, baseFiles, files, changedSet,
            ProofUnits.Unchecked(doc, baseFiles, files));
        if (unresolved is not null)
            return ProofLookupDecision.Fallback(unresolved);
        if (affected.Count == 0)
            return ProofLookupDecision.Skip($"0 affected units in {commit}");
        var image = await records.ImageAsync(ct);
        var keys = new List<(ProofUnit Unit, string Key)>(affected.Count);
        foreach (var unit in affected)
        {
            ct.ThrowIfCancellationRequested();
            keys.Add((unit, ProofUnits.UnitKey(unit, files, image.Image, image.Env)));
        }
        foreach (var (unit, key) in keys)
        {
            ct.ThrowIfCancellationRequested();
            var record = await records.LookupAsync(key, sub.Repo, image.PublicKey, ct);
            switch (record)
            {
                case ProofRecord.Pass:
                    break;
                case ProofRecord.Red:
                    return ProofLookupDecision.Fallback($"red proof record for unit {unit.Id}");
                case ProofRecord.Quarantined:
                    return ProofLookupDecision.Fallback($"unit {unit.Id} is quarantined");
                default:
                    return ProofLookupDecision.Fallback($"no valid signed passing proof record for unit {unit.Id}");
            }
        }
        return ProofLookupDecision.Skip($"{keys.Count} affected unit(s) have signed passing records for {commit}: {string.Join(", ", keys.Select(k => k.Unit.Id))}");
    }

    private static ProofFile BlobOf(Dictionary<string, ProofFile> files, string path) =>
        files.TryGetValue(path, out var file) ? file : throw new FormatException($"path {path} is not in the tree");

    private static string OneLine(string message) => message.ReplaceLineEndings(" ").Trim();
}
