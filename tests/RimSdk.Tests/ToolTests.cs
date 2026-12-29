using System;
using System.IO;
using System.Linq;
using Xunit;
using Xunit.Abstractions;

namespace RimSdk.Tests;

/// <summary>The rimsdk command line tool, without building any mods.</summary>
public sealed class ToolTests : IDisposable
{
    private readonly ITestOutputHelper _log;
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "rimsdk-tests", Guid.NewGuid().ToString("N"));

    public ToolTests(ITestOutputHelper log) => _log = log;

    public void Dispose()
    {
        if (Directory.Exists(_temp))
            Directory.Delete(_temp, true);
    }

    private void Write(string path, string text = "")
    {
        path = Path.Combine(_temp, path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private (int ExitCode, string Output) RimSdk(string arguments)
    {
        var result = TestEnvironment.RimSdk(arguments);
        _log.WriteLine(result.Output);
        return result;
    }

    private static string About(string packageId, string version = "1.7") =>
        $"<ModMetaData><packageId>{packageId}</packageId><name>Test</name><author>Tester</author><description>x</description><supportedVersions><li>{version}</li></supportedVersions></ModMetaData>";

    [RimWorldFact]
    public void EveryVanillaDef_SurvivesWriteLoadWrite()
    {
        // Written by RimSdk's XML writer, loaded back with the game's own loader and written again.
        var (exit, output) = RimSdk("selftest");
        Assert.Contains("selftest: PASS", output);
        Assert.DoesNotContain("messages logged while loading", output);
        Assert.Equal(0, exit);
    }

    [RimWorldFact]
    public void Check_ReportsWhatTheGameLogs()
    {
        Write("BadMod/About/About.xml", About("tester.badmod", "1.6"));
        Write("BadMod/Defs/Things.xml", """
            <Defs>
              <ThingDef ParentName="ResourceBase">
                <defName>BadThing</defName><label>bad</label><description>x</description>
                <graphicData><texPath>Things/NoSuchTexture</texPath><graphicClass>Graphic_Single</graphicClass></graphicData>
                <soundInteract>NoSuchSound</soundInteract>
                <statBases><Mass>1</Mass></statBases>
              </ThingDef>
              <ThingDef ParentName="ResourceBase">
                <defName>NoClass</defName><label>x</label><description>x</description>
                <comps><li Class="BadMod.NoSuchComp" /></comps>
              </ThingDef>
              <SoundDef>
                <defName>BadSound</defName>
                <subSounds><li><grains><li Class="AudioGrain_Clip"><clipPath>NoSuchClip</clipPath></li></grains></li></subSounds>
              </SoundDef>
            </Defs>
            """);
        var (exit, output) = RimSdk($"check --verbose \"{Path.Combine(_temp, "BadMod")}\"");
        Assert.Equal(1, exit);
        foreach (var problem in new[] { "NoSuchTexture", "NoSuchSound", "BadMod.NoSuchComp", "NoSuchClip", "doesn't include 1.7" })
            Assert.Contains(problem, output);
    }

    [RimWorldFact]
    public void Check_AcceptsAValidMod()
    {
        Write("GoodMod/About/About.xml", About("tester.goodmod"));
        Write("GoodMod/Defs/Things.xml", """
            <Defs>
              <ThingDef ParentName="ResourceBase">
                <defName>GoodThing</defName><label>good</label><description>x</description>
                <graphicData><texPath>Things/Item/Resource/Silver</texPath><graphicClass>Graphic_StackCount</graphicClass></graphicData>
                <statBases><Mass>1</Mass></statBases>
              </ThingDef>
            </Defs>
            """);
        var (exit, output) = RimSdk($"check \"{Path.Combine(_temp, "GoodMod")}\"");
        Assert.Contains("loaded 1 defs", output);
        Assert.Contains("check passed (0 warnings)", output);
        Assert.Equal(0, exit);
    }

    [Fact]
    public void Deploy_KeepsTheWorkshopIdAndOtherMods()
    {
        foreach (var file in new[] { "Data/Core/About/About.xml", "Assembly-CSharp.dll", "UnityStubs.dll", "Waylith.dll" })
            Write("Game/" + file);
        Write("Project/dist/MyMod/About/About.xml", About("tester.mymod"));
        Write("Project/dist/MyMod/1.7/Defs/New.xml");
        Write("Game/Mods/MyMod/About/About.xml", About("Tester.MyMod"));
        Write("Game/Mods/MyMod/About/PublishedFileId.txt", "12345");
        Write("Game/Mods/MyMod/1.7/Defs/Old.xml");
        var deploy = $"deploy --project \"{Path.Combine(_temp, "Project")}\" --game \"{Path.Combine(_temp, "Game")}\"";
        var mod = Path.Combine(_temp, "Game", "Mods", "MyMod");

        Assert.Equal(0, RimSdk(deploy).ExitCode);
        Assert.Equal("12345", File.ReadAllText(Path.Combine(mod, "About", "PublishedFileId.txt")));
        Assert.True(File.Exists(Path.Combine(mod, "1.7", "Defs", "New.xml")));
        Assert.False(File.Exists(Path.Combine(mod, "1.7", "Defs", "Old.xml")));

        Write("Game/Mods/MyMod/About/About.xml", About("someone.else"));
        Assert.Equal(2, RimSdk(deploy).ExitCode);
        Assert.Contains("someone.else", File.ReadAllText(Path.Combine(mod, "About", "About.xml")));
    }

    [Fact]
    public void Setup_ExplainsThatAnOldGameIsNotSupported()
    {
        Write("Old/Data/Core/About/About.xml");
        Write("Old/RimWorldWin64_Data/Managed/Assembly-CSharp.dll");
        var (exit, output) = RimSdk($"deploy --game \"{Path.Combine(_temp, "Old")}\" --project \"{_temp}\"");
        Assert.Equal(2, exit);
        (exit, output) = RimSdk($"catalog --out x --game \"{Path.Combine(_temp, "Old")}\"");
        Assert.Equal(2, exit);
        Assert.Contains("RimWorld 1.6 or older", output);
    }

    [Theory]
    [InlineData("new MyMod --ouput x", "has no option --ouput")]
    [InlineData("new MyMod --author", "--author needs a value")]
    [InlineData("new MyMod --package-id nodots", "can't be used as a package id")]
    [InlineData("new MyMod --package-id my.ludeonmod", "can't be used as a package id")]
    [InlineData("frobnicate", "unknown command")]
    public void BadArguments_AreExplained(string arguments, string message)
    {
        // An output folder of its own, in case the arguments are accepted after all.
        var (exit, output) = RimSdk(arguments + (arguments.EndsWith("--author") || !arguments.StartsWith("new") ? "" : $" --output \"{Path.Combine(_temp, "x")}\""));
        Assert.Equal(2, exit);
        Assert.Contains(message, output);
        Assert.False(Directory.Exists(_temp));
    }
}
