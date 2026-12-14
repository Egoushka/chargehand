using System.Security.Cryptography;
using Chargehand.Contracts;
using Chargehand.Kernel;
using Chargehand.Modules.Research.Api;

namespace Chargehand.Modules.Research.Tests;

/// <summary>ADR 0036: the key a run signs its result with is loaded from the profile or the environment, or refused with an action.</summary>
public class ResultSignerTests
{
    private static string WriteKey(TempDir dir, ECDsa key, string name)
    {
        var path = Path.Combine(dir.Path, name);
        File.WriteAllText(path, key.ExportPkcs8PrivateKeyPem());
        return path;
    }

    [Fact]
    public void No_key_configured_loads_nothing()
    {
        Assert.Null(ResultSigner.Load(null, _ => null));
        Assert.Null(ResultSigner.Load(new SigningSettings(), _ => null));
    }

    [Fact]
    public void The_environment_variable_wins_over_the_profile()
    {
        using var dir = new TempDir();
        using var fromProfile = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var fromEnv = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var profilePath = WriteKey(dir, fromProfile, "profile.pem");
        var envPath = WriteKey(dir, fromEnv, "env.pem");
        using var loaded = ResultSigner.Load(new SigningSettings(profilePath), n => n == ResultSigner.KeyFileVariable ? envPath : null)!;
        Assert.Equal(ResultSignature.KeyId(fromEnv), ResultSignature.KeyId(loaded));
    }

    [Fact]
    public void A_missing_file_and_a_wrong_curve_are_refused_with_an_action()
    {
        using var dir = new TempDir();
        using var p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        var missing = Assert.Throws<ChargehandException>(() => ResultSigner.Load(new SigningSettings(Path.Combine(dir.Path, "nope.pem")), _ => null));
        Assert.Equal(ErrorCode.InvalidRequest, missing.Code);
        var wrong = Assert.Throws<ChargehandException>(() => ResultSigner.Load(new SigningSettings(WriteKey(dir, p384, "p384.pem")), _ => null));
        Assert.Contains("P-256", wrong.Message, StringComparison.Ordinal);
        Assert.Contains(ResultSigner.KeyFileVariable, wrong.Action, StringComparison.Ordinal);
    }
}
