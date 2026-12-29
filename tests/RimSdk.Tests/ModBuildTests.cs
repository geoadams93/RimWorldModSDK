using System;
using System.IO;
using System.Linq;
using System.Text;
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
                     "About/About.xml", "About/Preview.png", "LoadFolders.xml", "1.7/Assemblies/PlasmaArmory.dll",
                     "1.7/Defs/Weapons.xml", "1.7/Defs/Research.xml", "1.7/Patches/Patches.xml",
                     "Common/Languages/English/Keyed/Strings.xml", "Common/Languages/German/Keyed/Strings.xml",
                     "Common/Textures/Things/Weapons/PlasmaRifle.png",
                 })
            Assert.True(File.Exists(Path.Combine(mod, file)), "missing " + file);

        // The definitions code and RimSdk are never shipped.
        Assert.False(File.Exists(Path.Combine(mod, "1.7/Assemblies/RimSdk.dll")));

        var about = XDocument.Load(Path.Combine(mod, "About/About.xml")).Root!;
        Assert.Equal("rimsdk.example.plasmaarmory", about.Element("packageId")!.Value);
        Assert.Contains(about.Element("modDependencies")!.Elements("li"), li => li.Element("packageId")!.Value == "brrainz.harmony");

        var weapons = XDocument.Load(Path.Combine(mod, "1.7/Defs/Weapons.xml")).Root!;
        var rifle = weapons.Elements("ThingDef").Single(e => e.Element("defName")!.Value == "Gun_PlasmaRifle");
        Assert.Equal("BaseHumanMakeableGun", rifle.Attribute("ParentName")!.Value);
        Assert.Equal("False", rifle.Element("recipeMaker")!.Element("recipeUsers")!.Attribute("Inherit")!.Value);
        Assert.Equal("Bullet_PlasmaBolt", rifle.Element("verbs")!.Element("li")!.Element("defaultProjectile")!.Value);
        Assert.Equal("PlasmaArmory.CompProperties_PlasmaHeat", rifle.Element("comps")!.Element("li")!.Attribute("Class")!.Value);

        var battery = XDocument.Load(Path.Combine(mod, "1.7/Defs/BiotechContent.xml")).Root!.Element("ThingDef")!;
        Assert.Equal("Ludeon.RimWorld.Biotech", battery.Attribute("MayRequire")!.Value);

        // Load the packaged folder the way the game does (About.xml, LoadFolders, DLL, patches from disk).
        var (exit, output) = TestEnvironment.RimSdk($"check \"{mod}\"");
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

    private const string FakeCommit = "0123456789abcdef0123456789abcdef01234567";

    /// <summary>Searches names and contents of all packaged files, as UTF-8 and as UTF-16 (version info in DLLs).</summary>
    private static void AssertNoTraces(string dist, params string[] traces)
    {
        foreach (var file in Directory.GetFiles(dist, "*", SearchOption.AllDirectories))
        {
            var bytes = File.ReadAllBytes(file);
            // UTF-16 text can start at an odd offset.
            var texts = new[] { Path.GetRelativePath(dist, file), Encoding.UTF8.GetString(bytes), Encoding.Unicode.GetString(bytes), Encoding.Unicode.GetString(bytes.Skip(1).ToArray()) };
            foreach (var trace in traces)
                Assert.False(texts.Any(t => t.Contains(trace, StringComparison.OrdinalIgnoreCase)), $"{file} contains '{trace}'");
        }
    }

    private static bool SameFile(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    [RimWorldFact]
    public void NewModTemplate_BuildsCleanly_AndPackagesWhatTheProjectHas()
    {
        var root = Path.Combine(Path.GetTempPath(), "rimsdk-tests", Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "Template_Mod");
        try
        {
            var (exit, output) = TestEnvironment.RimSdk($"new Template_Mod --output \"{project}\" --author \"T\\\"es\\ter\"");
            _log.WriteLine(output);
            Assert.Equal(0, exit);

            // Looks like a Git repository to the .NET SDK, which embeds the commit in DLLs by default.
            Write(".git/HEAD", FakeCommit);
            Write(".git/config", "[core]\n\trepositoryformatversion = 0\n");
            Directory.CreateDirectory(Path.Combine(project, ".git", "objects"));
            Directory.CreateDirectory(Path.Combine(project, ".git", "refs"));
            var result = Build();
            Assert.Equal(0, result.ExitCode);
            Assert.Empty(result.Diagnostics);
            var dist = Path.Combine(project, "dist", "Template_Mod");
            Assert.True(File.Exists(Path.Combine(dist, "1.7", "Defs", "Things.xml")));
            Assert.Equal("T\"es\\ter", XDocument.Load(Path.Combine(dist, "About", "About.xml")).Root!.Element("author")!.Value);
            AssertNoTraces(dist, "RimSdk", TestEnvironment.SdkRoot, root, FakeCommit);

            // Content for an older game version, a NuGet package and the content folders all end up in the package.
            Write("1.6/Defs/Old.xml", "<Defs />");
            Write("Definitions/Extra.cs", """
                using RimSdk; using RimWorld; using Verse;
                public sealed class Extra : DefCollection
                {
                    // The darklight brazier is in Royalty and also needs Ideology.
                    public static readonly RecipeDef NeedsTwoExpansions = new RecipeDef
                    {
                        label = "x", description = "x", jobString = "x", workAmount = 1,
                        recipeUsers = List(Vanilla.Thing.CraftingSpot, Vanilla.Thing.DarklightBrazier),
                    };
                }
                """);
            Write("Sounds/a.ogg", "");
            Write("Shaders/a.frag.glsl", "");
            Edit("Definitions/About.cs", "ModVersion = \"1.0.0\";", "SupportedVersions.AddRange(new[] { \"1.6\", \"1.7\" });");
            Edit("Template_Mod.csproj", "</Project>", "<ItemGroup><PackageReference Include=\"Mono.Cecil\" Version=\"0.11.6\" /></ItemGroup></Project>");
            result = Build();
            Assert.Equal(0, result.ExitCode);
            Assert.Empty(result.Diagnostics);
            foreach (var file in new[] { "1.6/Defs/Old.xml", "1.7/Assemblies/Mono.Cecil.dll", "Common/Sounds/a.ogg", "Common/Shaders/a.frag.glsl" })
                Assert.True(File.Exists(Path.Combine(dist, file)), "missing " + file);
            var users = XDocument.Load(Path.Combine(dist, "1.7", "Defs", "Extra.xml")).Descendants("recipeUsers").Single().Elements().ToList();
            Assert.Null(users[0].Attribute("MayRequire"));
            Assert.Equal("ludeon.rimworld.royalty,ludeon.rimworld.ideology", users[1].Attribute("MayRequire")!.Value);
            Assert.DoesNotContain(Directory.GetFiles(Path.Combine(dist, "1.7", "Assemblies")).Select(Path.GetFileName), f => f is "0Harmony.dll" or "RimSdk.dll" or "UnityStubs.dll");
            Assert.Equal(new[] { "v1.7", "v1.6" }, XDocument.Load(Path.Combine(dist, "LoadFolders.xml")).Root!.Elements().Select(e => e.Name.LocalName));

            // A hand-written file must not silently replace a generated one.
            Write("Defs/Things.xml", "<Defs />");
            result = Build();
            Assert.NotEqual(0, result.ExitCode);
            Assert.Contains(result.Diagnostics, d => d.Code == "RS4101" && d.Message.Contains("same name"));
            File.Delete(Path.Combine(project, "Defs", "Things.xml"));

            // The build must not empty a folder that holds something else.
            Write("precious/notes.txt", "keep me");
            result = Build($"\"-p:RimSdkModDir={Path.Combine(project, "precious")}\"");
            Assert.NotEqual(0, result.ExitCode);
            Assert.Contains("notes.txt", result.Output);
            Assert.Equal("keep me", File.ReadAllText(Path.Combine(project, "precious", "notes.txt")));
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }

        BuildResult Build(string arguments = "")
        {
            var result = TestEnvironment.Build(project, arguments);
            _log.WriteLine(result.Output);
            return result;
        }

        void Write(string path, string text)
        {
            path = Path.Combine(project, path);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }

        void Edit(string path, string old, string replacement)
        {
            path = Path.Combine(project, path);
            var text = File.ReadAllText(path);
            Assert.Contains(old, text);
            File.WriteAllText(path, text.Replace(old, replacement));
        }
    }
}

[CollectionDefinition("builds")]
public class BuildCollection { }
