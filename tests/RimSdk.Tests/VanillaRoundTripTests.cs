using System.IO;
using Xunit;
using Xunit.Abstractions;

namespace RimSdk.Tests;

[Collection("builds")]
public class VanillaRoundTripTests
{
    private readonly ITestOutputHelper _log;

    public VanillaRoundTripTests(ITestOutputHelper log) => _log = log;

    /// <summary>
    /// Every vanilla def is written by RimSdk's XML writer, loaded back with the game's own loader and
    /// written again; the vast majority must be identical (see `rimsdk selftest`).
    /// </summary>
    [RimWorldFact]
    public void EveryVanillaDef_SurvivesWriteLoadWrite()
    {
        var tool = Path.Combine(TestEnvironment.SdkRoot, "artifacts", "tool", "rimsdk.dll");
        var (exit, output) = TestEnvironment.Run("dotnet", $"\"{tool}\" selftest", TestEnvironment.SdkRoot);
        _log.WriteLine(output);
        Assert.Contains("selftest: PASS", output);
        Assert.Equal(0, exit);
    }
}
