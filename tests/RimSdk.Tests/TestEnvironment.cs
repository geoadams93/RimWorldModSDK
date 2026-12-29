using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace RimSdk.Tests;

/// <summary>A diagnostic printed by the build in MSBuild's canonical format. Line is 0 when it has none.</summary>
public sealed record BuildDiagnostic(string File, int Line, string Severity, string Code, string Message);

public sealed record BuildResult(int ExitCode, string Output, IReadOnlyList<BuildDiagnostic> Diagnostics);

/// <summary>Locates the SDK checkout and the RimWorld install, and runs builds.</summary>
public static class TestEnvironment
{
    public static string SdkRoot { get; } = FindSdkRoot();

    private static string FindSdkRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "sdk", "RimSdk.Mod.props")))
                return d.FullName;
        throw new InvalidOperationException("SDK root not found above " + AppContext.BaseDirectory);
    }

    /// <summary>RimWorld path from RIMWORLD_PATH or RimSdk.user.props (written by `rimsdk setup`), else null.</summary>
    public static string? GamePath { get; } = FindGame();

    /// <summary>The rimsdk tool (built by `dotnet build` of any mod, or by build.sh / build.ps1).</summary>
    public static (int ExitCode, string Output) RimSdk(string arguments) =>
        Run("dotnet", $"\"{Path.Combine(SdkRoot, "artifacts", "tool", "rimsdk.dll")}\" {arguments}", SdkRoot);

    private static string? FindGame()
    {
        static bool IsGame(string? dir) => !string.IsNullOrEmpty(dir) && Directory.Exists(Path.Combine(dir, "Data", "Core"));
        var env = Environment.GetEnvironmentVariable("RIMWORLD_PATH");
        if (IsGame(env))
            return env;
        var props = Path.Combine(SdkRoot, "RimSdk.user.props");
        if (!File.Exists(props))
            return null;
        var path = XDocument.Load(props).Descendants("RimWorldPath").FirstOrDefault()?.Value;
        return IsGame(path) ? path : null;
    }

    public static string Fixture(string name) => Path.Combine(SdkRoot, "tests", "Fixtures", name);

    public static (int ExitCode, string Output) Run(string fileName, string arguments, string workingDirectory)
    {
        var psi = new ProcessStartInfo(fileName, arguments)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        psi.Environment["DOTNET_NOLOGO"] = "1";
        // Child builds must not inherit the test host's MSBuild node settings.
        psi.Environment.Remove("MSBuildExtensionsPath");
        psi.Environment.Remove("MSBUILD_EXE_PATH");
        using var process = Process.Start(psi)!;
        var output = new StringBuilder();
        process.OutputDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        process.WaitForExit();
        return (process.ExitCode, output.ToString());
    }

    private static readonly Regex DiagnosticLine = new(@"^\s*(?:(?<file>.+?)(?:\((?<line>\d+),\d+\))?)?: (?<sev>error|warning) (?<code>RS\d+): (?<msg>.*?)(?: \[[^\]]+\.csproj\])?$", RegexOptions.Multiline);

    public static BuildResult Build(string projectDir, string arguments = "")
    {
        var (exit, output) = Run("dotnet", "build -nologo -v:minimal -p:RimSdkNoWarn= " + arguments, projectDir);
        var diagnostics = DiagnosticLine.Matches(output)
            .Select(m => new BuildDiagnostic(m.Groups["file"].Value.Trim(), m.Groups["line"].Success ? int.Parse(m.Groups["line"].Value) : 0, m.Groups["sev"].Value, m.Groups["code"].Value, m.Groups["msg"].Value))
            .Distinct()
            .ToList();
        return new BuildResult(exit, output, diagnostics);
    }

    /// <summary>"// expect: RS2005, RS2010" markers in a fixture's C# files.</summary>
    public static List<(string File, int Line, string Code)> ExpectedDiagnostics(string projectDir)
    {
        var result = new List<(string, int, string)>();
        foreach (var file in Directory.GetFiles(projectDir, "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")))
        {
            var lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                var m = Regex.Match(lines[i], @"//\s*expect:\s*(?<codes>RS\d+(?:\s*,\s*RS\d+)*)");
                if (!m.Success)
                    continue;
                foreach (var code in m.Groups["codes"].Value.Split(',', StringSplitOptions.TrimEntries))
                    result.Add((Path.GetFullPath(file), i + 1, code));
            }
        }
        return result;
    }
}

/// <summary>A test that needs a local RimWorld install; skipped otherwise.</summary>
public sealed class RimWorldFactAttribute : FactAttribute
{
    public RimWorldFactAttribute()
    {
        if (TestEnvironment.GamePath == null)
            Skip = "RimWorld not found: run `rimsdk setup` or set RIMWORLD_PATH.";
    }
}
