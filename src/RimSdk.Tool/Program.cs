using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;

namespace RimSdk.Tool;

public static class Program
{
    private const string Usage = """
        rimsdk - build RimWorld mods from C#

        Usage:
          rimsdk setup [--game <path>]               Locate RimWorld and remember it for all builds
          rimsdk new <ModName> [--output <dir>] [--package-id <id>] [--author <name>]
                                                     Create a new mod project
          rimsdk deploy [--project <dir>]            Copy a built mod (dist/) into RimWorld's Mods folder
          rimsdk check <modFolder>                   Load a packaged mod (any mod) in a headless game and
                                                     report what the game would log about it
          rimsdk selftest [--game <path>] [--filter <DefType>] [--limit <n>]
                                                     Round-trip every vanilla def through the XML writer
          rimsdk catalog --game <path> --out <file>  (internal) generate the typed vanilla catalog
          rimsdk compile ...                         (internal) invoked by `dotnet build` of a mod

        Building a mod: run `dotnet build` in the mod's folder. The packaged mod is written to dist/.
        Add -p:Deploy=true to also copy it into the game's Mods folder.
        """;

    public static int Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            Console.WriteLine(Usage);
            return args.Length == 0 ? 1 : 0;
        }
        var opts = ParseOptions(args.Skip(1).ToArray(), out var positional);
        try
        {
            return args[0] switch
            {
                "setup" => Setup(opts),
                "new" => NewMod.Run(positional.FirstOrDefault(), opts, SdkRoot()),
                "catalog" => Catalog(opts),
                "compile" => Compile(args.Skip(1).ToArray(), opts),
                "deploy" => Deploy(opts),
                "check" => Check(positional.FirstOrDefault() ?? (opts.TryGetValue("mod", out var m) ? m : null), opts),
                "check-baseline" => CheckBaseline(opts),
                "selftest" => SelfTest(args.Skip(1).ToArray(), opts),
                _ => Fail($"unknown command '{args[0]}'.\n\n{Usage}"),
            };
        }
        catch (ToolException ex)
        {
            return Fail(ex.Message);
        }
    }

    /// <summary>Exit code 2: a tool failure (as opposed to 1: errors in the mod, already reported).</summary>
    internal static int Fail(string message)
    {
        Console.Error.WriteLine($"rimsdk: error RS9000: {message}");
        return 2;
    }

    internal static Dictionary<string, string> ParseOptions(string[] args, out List<string> positional)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        positional = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith("--", StringComparison.Ordinal))
            {
                var key = args[i][2..];
                if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    result[key] = args[++i];
                else
                    result[key] = "true";
            }
            else
            {
                positional.Add(args[i]);
            }
        }
        return result;
    }

    /// <summary>The SDK checkout this tool belongs to (artifacts/tool/ → root).</summary>
    internal static string SdkRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var d = dir; d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "sdk", "RimSdk.Mod.props")))
                return d.FullName;
        throw new ToolException("could not find the SDK root (sdk/RimSdk.Mod.props) above " + dir.FullName);
    }

    internal static string ResolveGame(Dictionary<string, string> opts)
    {
        if (opts.TryGetValue("game", out var game))
        {
            if (!GameLocator.IsGameDir(game))
                throw new ToolException($"'{game}' does not look like a RimWorld installation (expected Data/Core and *_Data/Managed/Assembly-CSharp.dll).");
            return Path.GetFullPath(game);
        }
        var userProps = Path.Combine(SdkRoot(), "RimSdk.user.props");
        if (File.Exists(userProps))
        {
            var path = XDocument.Load(userProps).Descendants("RimWorldPath").FirstOrDefault()?.Value;
            if (GameLocator.IsGameDir(path))
                return path!;
        }
        return GameLocator.Find() ?? throw new ToolException("RimWorld was not found. Run `rimsdk setup --game <path to RimWorld>`.");
    }

    private static int Setup(Dictionary<string, string> opts)
    {
        string? game = opts.TryGetValue("game", out var g) ? g : GameLocator.Find();
        if (!GameLocator.IsGameDir(game))
            return Fail(game == null
                ? "RimWorld was not found automatically. Run `rimsdk setup --game \"<path to RimWorld>\"`."
                : $"'{game}' does not look like a RimWorld installation.");
        game = Path.GetFullPath(game!);
        var root = SdkRoot();
        var props = new XDocument(
            new XComment(" Machine specific settings written by `rimsdk setup`. Not checked in. "),
            new XElement("Project",
                new XElement("PropertyGroup",
                    new XElement("RimWorldPath", game))));
        props.Save(Path.Combine(root, "RimSdk.user.props"));
        var version = File.Exists(Path.Combine(game, "Version.txt")) ? File.ReadAllText(Path.Combine(game, "Version.txt")).Trim() : "unknown version";
        Console.WriteLine($"rimsdk: using RimWorld {version} at {game}");
        Console.WriteLine($"rimsdk: wrote {Path.Combine(root, "RimSdk.user.props")}");
        return 0;
    }

    private static int Catalog(Dictionary<string, string> opts)
    {
        var game = ResolveGame(opts);
        if (!opts.TryGetValue("out", out var outFile))
            return Fail("catalog needs --out <file>");
        CatalogGenerator.Generate(game, GameLocator.ManagedDir(game)!, outFile);
        Console.WriteLine($"rimsdk: generated {outFile}");
        return 0;
    }

    private static int Compile(string[] rawArgs, Dictionary<string, string> opts)
    {
        string Need(string key) => opts.TryGetValue(key, out var v) ? v : throw new ToolException($"compile needs --{key}");
        var dev = Path.GetFullPath(Need("dev"));
        var game = ResolveGame(opts);
        var managed = GameLocator.ManagedDir(game)!;
        var shim = ShimBuilder.GetOrCreate(managed, m => Console.WriteLine("rimsdk: " + m));

        var engineArgs = new List<string>(rawArgs) { "--mode", "build" };
        if (!opts.ContainsKey("game")) { engineArgs.Add("--game"); engineArgs.Add(game); }
        if (UsesHarmony(dev)) engineArgs.Add("--uses-harmony");

        int code = RunEngine(game, shim, Path.GetDirectoryName(dev)!, dev, engineArgs.ToArray());
        if (code == 0 && opts.ContainsKey("check"))
            code = RunChild("check", "--mod", Path.GetFullPath(Need("out")), "--game", game);
        if (code == 0 && opts.TryGetValue("deploy", out var deploy) && deploy.Equals("true", StringComparison.OrdinalIgnoreCase))
            code = DeployDir(Path.GetFullPath(Need("out")), game);
        return code;
    }

    /// <summary>The headless game can only be started once per process, so each check runs in its own process.</summary>
    private static int RunChild(params string[] args)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("dotnet") { UseShellExecute = false };
        psi.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "rimsdk.dll"));
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = System.Diagnostics.Process.Start(psi)!;
        p.WaitForExit();
        return p.ExitCode;
    }

    private static string LibDir() => Path.Combine(SdkRoot(), "artifacts", "lib");

    private static int Check(string? modDir, Dictionary<string, string> opts)
    {
        if (modDir == null)
            return Fail("usage: rimsdk check <path to a mod folder (the one containing About/)>");
        modDir = Path.GetFullPath(modDir);
        if (!File.Exists(Path.Combine(modDir, "About", "About.xml")))
            return Fail($"{modDir} is not a mod folder (no About/About.xml).");
        var game = ResolveGame(opts);
        var version = (File.Exists(Path.Combine(game, "Version.txt")) ? File.ReadAllText(Path.Combine(game, "Version.txt")).Trim() : "unknown").Replace(' ', '_');
        var baseline = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "RimSdk", "baseline", $"{version}-v{ShimBuilder.Version}.txt");
        if (!File.Exists(baseline))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(baseline)!);
            int b = RunChild("check-baseline", "--out", baseline, "--game", game);
            if (b != 0)
                return b;
        }
        var shim = ShimBuilder.GetOrCreate(GameLocator.ManagedDir(game)!, m => Console.WriteLine("rimsdk: " + m));
        var work = Path.Combine(Path.GetTempPath(), "rimsdk-check-" + Environment.ProcessId);
        try
        {
            return RunEngine(game, shim, LibDir(), null, new[] { "--mode", "check", "--mod", modDir, "--baseline", baseline, "--game", game, "--work", work });
        }
        finally
        {
            try { Directory.Delete(work, true); } catch (IOException) { }
        }
    }

    private static int CheckBaseline(Dictionary<string, string> opts)
    {
        var game = ResolveGame(opts);
        var shim = ShimBuilder.GetOrCreate(GameLocator.ManagedDir(game)!, m => Console.WriteLine("rimsdk: " + m));
        var work = Path.Combine(Path.GetTempPath(), "rimsdk-baseline-" + Environment.ProcessId);
        return RunEngine(game, shim, LibDir(), null, new[] { "--mode", "check", "--baseline", opts["out"], "--game", game, "--work", work });
    }

    private static int SelfTest(string[] rawArgs, Dictionary<string, string> opts)
    {
        var game = ResolveGame(opts);
        var shim = ShimBuilder.GetOrCreate(GameLocator.ManagedDir(game)!, m => Console.WriteLine("rimsdk: " + m));
        var lib = LibDir();
        if (!File.Exists(Path.Combine(lib, "RimSdk.dll")))
            return Fail("artifacts/lib/RimSdk.dll not found; build the SDK first (./build.sh or ./build.ps1).");
        var args = new List<string>(rawArgs) { "--mode", "selftest", "--work", Path.Combine(Path.GetTempPath(), "rimsdk-selftest") };
        if (!opts.ContainsKey("game")) { args.Add("--game"); args.Add(game); }
        return RunEngine(game, shim, lib, null, args.ToArray());
    }

    /// <summary>Loads the headless game + RimSdk engine (+ the mod) in an isolated context and runs the engine.</summary>
    private static int RunEngine(string game, string shimDir, string libDir, string? devAssembly, string[] args)
    {
        var managed = GameLocator.ManagedDir(game)!;
        var context = new GameLoadContext(new[] { shimDir, libDir, AppContext.BaseDirectory, managed });
        // Mod DLLs loaded by the game itself (Assembly.LoadFrom) land in the default context; bind their
        // references (Assembly-CSharp, UnityEngine, 0Harmony...) to the headless game's copies.
        System.Runtime.Loader.AssemblyLoadContext.Default.Resolving += (_, name) =>
        {
            try { return context.LoadFromAssemblyName(name); }
            catch (Exception) { return null; }
        };
        var sdk = context.LoadFromAssemblyPath(Path.Combine(libDir, "RimSdk.dll"));
        Assembly? mod = devAssembly == null ? null : context.LoadFromAssemblyPath(devAssembly);
        var sourceMap = devAssembly == null ? new Dictionary<string, string>() : SourceMap.Build(devAssembly);
        var entry = sdk.GetType("RimSdk.Engine.EngineEntry", throwOnError: true)!.GetMethod("Run")!;
        using (context.EnterContextualReflection())
        {
            try
            {
                return (int)entry.Invoke(null, new object?[] { args, mod, sourceMap, Console.Out })!;
            }
            catch (TargetInvocationException ex)
            {
                return Fail("engine crashed: " + ex.InnerException);
            }
        }
    }

    private static bool UsesHarmony(string assemblyPath)
    {
        using var stream = File.OpenRead(assemblyPath);
        using var pe = new System.Reflection.PortableExecutable.PEReader(stream);
        var md = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(pe);
        return md.AssemblyReferences.Select(h => md.GetString(md.GetAssemblyReference(h).Name)).Contains("0Harmony");
    }

    private static int Deploy(Dictionary<string, string> opts)
    {
        var project = Path.GetFullPath(opts.TryGetValue("project", out var p) ? p : Directory.GetCurrentDirectory());
        var dist = Path.Combine(project, "dist");
        var mods = Directory.Exists(dist) ? Directory.GetDirectories(dist) : Array.Empty<string>();
        if (mods.Length != 1)
            return Fail($"expected one built mod in {dist}; run `dotnet build` first.");
        return DeployDir(mods[0], ResolveGame(opts));
    }

    private static int DeployDir(string modDir, string game)
    {
        var about = Path.Combine(modDir, "About", "About.xml");
        if (!File.Exists(about))
            return Fail($"{modDir} is not a built mod (no About/About.xml).");
        var packageId = XDocument.Load(about).Root?.Element("packageId")?.Value;
        var target = Path.Combine(game, "Mods", Path.GetFileName(modDir));
        if (Directory.Exists(target))
        {
            var existingAbout = Path.Combine(target, "About", "About.xml");
            var existingId = File.Exists(existingAbout) ? XDocument.Load(existingAbout).Root?.Element("packageId")?.Value : null;
            if (!string.Equals(existingId, packageId, StringComparison.OrdinalIgnoreCase))
                return Fail($"{target} exists and contains a different mod ({existingId ?? "unknown"}); not overwriting it.");
            Directory.Delete(target, true);
        }
        CopyDirectory(modDir, target);
        Console.WriteLine($"rimsdk: deployed {packageId} to {target}");
        return 0;
    }

    internal static void CopyDirectory(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            var dest = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest, true);
        }
    }
}

public sealed class ToolException : Exception
{
    public ToolException(string message) : base(message) { }
}
