using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;
using Xunit.Abstractions;

namespace RimSdk.Tests;

// Builds share the SDK's obj/ folders, so they must not run in parallel.
[Collection("builds")]
public class ModBuildTests
{
    private readonly ITestOutputHelper _log;

    public ModBuildTests(ITestOutputHelper log) => _log = log;

    [RimWorldFact]
    public void ExampleMod_BuildsWithoutWarnings_AndProducesAPackagedMod()
    {
        var dir = Path.Combine(TestEnvironment.SdkRoot, "examples", "PlasmaArmory");
        var result = TestEnvironment.Build(dir);
        _log.WriteLine(result.Output);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.Diagnostics);

        var mod = Path.Combine(dir, "dist", "PlasmaArmory");
        foreach (var file in new[]
                 {
                     "About/About.xml", "About/Preview.png", "LoadFolders.xml", "1.6/Assemblies/PlasmaArmory.dll",
                     "1.6/Defs/Weapons.xml", "1.6/Defs/Research.xml", "1.6/Patches/Patches.xml",
                     "Common/Languages/English/Keyed/Strings.xml", "Common/Languages/German/Keyed/Strings.xml",
                     "Common/Textures/Things/Weapons/PlasmaRifle.png",
                 })
            Assert.True(File.Exists(Path.Combine(mod, file)), "missing " + file);

        // The definitions code and RimSdk are never shipped.
        Assert.False(File.Exists(Path.Combine(mod, "1.6/Assemblies/RimSdk.dll")));

        var about = XDocument.Load(Path.Combine(mod, "About/About.xml")).Root!;
        Assert.Equal("rimsdk.example.plasmaarmory", about.Element("packageId")!.Value);
        Assert.Contains(about.Element("modDependencies")!.Elements("li"), li => li.Element("packageId")!.Value == "brrainz.harmony");

        var weapons = XDocument.Load(Path.Combine(mod, "1.6/Defs/Weapons.xml")).Root!;
        var rifle = weapons.Elements("ThingDef").Single(e => e.Element("defName")!.Value == "Gun_PlasmaRifle");
        Assert.Equal("BaseHumanMakeableGun", rifle.Attribute("ParentName")!.Value);
        Assert.Equal("False", rifle.Element("recipeMaker")!.Element("recipeUsers")!.Attribute("Inherit")!.Value);
        Assert.Equal("Bullet_PlasmaBolt", rifle.Element("verbs")!.Element("li")!.Element("defaultProjectile")!.Value);
        Assert.Equal("PlasmaArmory.CompProperties_PlasmaHeat", rifle.Element("comps")!.Element("li")!.Attribute("Class")!.Value);

        var battery = XDocument.Load(Path.Combine(mod, "1.6/Defs/BiotechContent.xml")).Root!.Element("ThingDef")!;
        Assert.Equal("Ludeon.RimWorld.Biotech", battery.Attribute("MayRequire")!.Value);

        // Load the packaged folder the way the game does (About.xml, LoadFolders, DLL, patches from disk).
        var tool = Path.Combine(TestEnvironment.SdkRoot, "artifacts", "tool", "rimsdk.dll");
        var (exit, output) = TestEnvironment.Run("dotnet", $"\"{tool}\" check \"{mod}\"", TestEnvironment.SdkRoot);
        _log.WriteLine(output);
        Assert.Contains("check passed", output);
        Assert.Contains("loaded 5 defs, 2 patch operations and 1 assemblies", output);
        Assert.Equal(0, exit);
    }

    [RimWorldFact]
    public void BrokenMod_ReportsEveryMistakeOnTheRightLine() => AssertExpectedDiagnostics("BrokenMod");

    [RimWorldFact]
    public void ModRejectedByTheGame_ReportsTheGamesOwnErrors() => AssertExpectedDiagnostics("RejectedByGameMod");

    private void AssertExpectedDiagnostics(string fixture)
    {
        var dir = TestEnvironment.Fixture(fixture);
        var result = TestEnvironment.Build(dir);
        _log.WriteLine(result.Output);

        Assert.NotEqual(0, result.ExitCode);
        var expected = TestEnvironment.ExpectedDiagnostics(dir);
        Assert.NotEmpty(expected);
        foreach (var (file, line, code) in expected)
        {
            Assert.True(
                result.Diagnostics.Any(d => d.Code == code && d.Line == line && SameFile(d.File, file)),
                $"expected {code} at {Path.GetFileName(file)}:{line}; got:\n  " + string.Join("\n  ", result.Diagnostics.Select(d => $"{Path.GetFileName(d.File)}:{d.Line} {d.Severity} {d.Code} {d.Message}")));
        }
        // No surprise errors: every RimSdk error must have been expected.
        foreach (var d in result.Diagnostics.Where(d => d.Severity == "error"))
            Assert.True(expected.Any(e => e.Code == d.Code && e.Line == d.Line && SameFile(d.File, e.File)), $"unexpected error: {d}");
    }

    private static bool SameFile(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    [RimWorldFact]
    public void NewModTemplate_BuildsCleanly()
    {
        var root = Path.Combine(Path.GetTempPath(), "rimsdk-tests", Guid.NewGuid().ToString("N"));
        var tool = Path.Combine(TestEnvironment.SdkRoot, "artifacts", "tool", "rimsdk.dll");
        var (exit, output) = TestEnvironment.Run("dotnet", $"\"{tool}\" new TemplateMod --output \"{Path.Combine(root, "TemplateMod")}\" --author Tester", TestEnvironment.SdkRoot);
        _log.WriteLine(output);
        Assert.Equal(0, exit);

        var result = TestEnvironment.Build(Path.Combine(root, "TemplateMod"));
        _log.WriteLine(result.Output);
        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.Diagnostics);
        Assert.True(File.Exists(Path.Combine(root, "TemplateMod", "dist", "TemplateMod", "1.6", "Defs", "Things.xml")));
        try { Directory.Delete(root, true); } catch (IOException) { }
    }
}

[CollectionDefinition("builds", DisableParallelization = true)]
public class BuildCollection { }
