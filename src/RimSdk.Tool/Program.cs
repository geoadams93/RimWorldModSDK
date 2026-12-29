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
          rimsdk check <modFolder> [--verbose]       Load a packaged mod (any mod) in a headless game and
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
        try
        {
            var opts = ParseOptions(args[0], args.Skip(1).ToArray(), out var positional);
            return args[0] switch
            {
                "setup" => Setup(opts),
                "new" => NewMod.Run(positional.FirstOrDefault(), opts, SdkRoot()),
                "catalog" => Catalog(opts),
                "compile" => Compile(opts),
                "deploy" => Deploy(opts),
                "check" => Check(positional.FirstOrDefault(), opts),
                "selftest" => SelfTest(opts),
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

    /// <summary>The options of each command. Those ending in '!' are switches; the others take a value.</summary>
    private static readonly Dictionary<string, string> Options = new()
    {
        ["setup"] = "game",
        ["new"] = "output package-id author",
        ["catalog"] = "game out",
        ["compile"] = "project dev ship out game work nowarn no-verify! check! deploy! verbose!",
        ["deploy"] = "project game",
        ["check"] = "game verbose!",
        ["selftest"] = "game filter limit verbose!",
    };

    private static Dictionary<string, string> ParseOptions(string command, string[] args, out List<string> positional)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        positional = new List<string>();
        if (!Options.TryGetValue(command, out var known))
            return result; // Main reports the unknown command
        var names = known.Split(' ');
        for (int i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal))
            {
                positional.Add(args[i]);
                continue;
            }
            var key = args[i][2..];
            if (names.Contains(key + "!", StringComparer.OrdinalIgnoreCase))
                result[key] = "true";
            else if (!names.Contains(key, StringComparer.OrdinalIgnoreCase))
                throw new ToolException($"'{command}' has no option {args[i]}.\n\n{Usage}");
            else if (++i < args.Length)
                result[key] = args[i];
            else
                throw new ToolException($"option --{key} needs a value.");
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
            return GameLocator.Resolve(game) ?? throw new ToolException(NotAGame(game));
        var userProps = Path.Combine(SdkRoot(), "RimSdk.user.props");
        if (File.Exists(userProps) && GameLocator.Resolve(XDocument.Load(userProps).Descendants("RimWorldPath").FirstOrDefault()?.Value) is { } configured)
            return configured;
        return GameLocator.Find() ?? throw new ToolException("RimWorld was not found. Run `rimsdk setup --game <path to RimWorld>`.");
    }

    private static string NotAGame(string dir) => GameLocator.IsUnityBuild(dir)
        ? $"'{dir}' is RimWorld 1.6 or older. This version of RimSdk needs RimWorld 1.7 or newer."
        : $"'{dir}' does not look like a RimWorld installation (expected Data/Core, Assembly-CSharp.dll and UnityStubs.dll).";

    private static int Setup(Dictionary<string, string> opts)
    {
        var game = opts.TryGetValue("game", out var g)
            ? GameLocator.Resolve(g) ?? throw new ToolException(NotAGame(g))
            : GameLocator.Find() ?? throw new ToolException("RimWorld was not found automatically. Run `rimsdk setup --game \"<path to RimWorld>\"`.");
        var root = SdkRoot();
        var props = new XDocument(
            new XComment(" Machine specific settings written by `rimsdk setup`. Not checked in. "),
            new XElement("Project",
                new XElement("PropertyGroup",
                    new XElement("RimWorldPath", game))));
        props.Save(Path.Combine(root, "RimSdk.user.props"));
        Console.WriteLine($"rimsdk: using RimWorld {GameLocator.Version(game)} at {game}");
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

    private static int Compile(Dictionary<string, string> opts)
    {
        string Need(string key) => opts.TryGetValue(key, out var v) ? v : throw new ToolException($"compile needs --{key}");
        var dev = Path.GetFullPath(Need("dev"));
        var outDir = Path.GetFullPath(Need("out"));
        var game = ResolveGame(opts);
        if (UsesHarmony(dev))
            opts["uses-harmony"] = "true";

        int code = RunEngine("build", game, Path.GetDirectoryName(dev)!, dev, opts);
        if (code == 0 && opts.ContainsKey("check"))
            code = RunInNewProcess("check", outDir, "--game", game);
        if (code == 0 && opts.ContainsKey("deploy"))
            code = DeployDir(outDir, game);
        return code;
    }

    /// <summary>The headless game can only be started once per process.</summary>
    private static int RunInNewProcess(params string[] args)
    {
        // Either dotnet (`dotnet rimsdk.dll`) or the tool's own executable.
        var self = Environment.ProcessPath!;
        var psi = new System.Diagnostics.ProcessStartInfo(self) { UseShellExecute = false };
        if (Path.GetFileNameWithoutExtension(self).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            psi.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "rimsdk.dll"));
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = System.Diagnostics.Process.Start(psi)!;
        p.WaitForExit();
        return p.ExitCode;
    }

    private static string LibDir()
    {
        var lib = Path.Combine(SdkRoot(), "artifacts", "lib");
        return File.Exists(Path.Combine(lib, "RimSdk.dll")) ? lib
            : throw new ToolException("artifacts/lib/RimSdk.dll not found; build the SDK first (./build.sh or ./build.ps1).");
    }

    private static int Check(string? modDir, Dictionary<string, string> opts)
    {
        if (modDir == null)
            return Fail("usage: rimsdk check <path to a mod folder (the one containing About/)>");
        modDir = Path.GetFullPath(modDir);
        if (!File.Exists(Path.Combine(modDir, "About", "About.xml")))
            return Fail($"{modDir} is not a mod folder (no About/About.xml).");
        var game = ResolveGame(opts);
        opts["mod"] = modDir;
        opts["work"] = Path.Combine(Path.GetTempPath(), "rimsdk-check-" + Environment.ProcessId);
        try
        {
            return RunEngine("check", game, LibDir(), null, opts);
        }
        finally
        {
            try { Directory.Delete(opts["work"], true); } catch (IOException) { }
        }
    }

    private static int SelfTest(Dictionary<string, string> opts)
    {
        var game = ResolveGame(opts);
        opts["work"] = Path.Combine(Path.GetTempPath(), "rimsdk-selftest");
        return RunEngine("selftest", game, LibDir(), null, opts);
    }

    /// <summary>Loads the headless game + RimSdk engine (+ the mod) in an isolated context and runs the engine.</summary>
    private static int RunEngine(string mode, string game, string libDir, string? devAssembly, Dictionary<string, string> opts)
    {
        opts["mode"] = mode;
        opts["game"] = game;
        var context = new GameLoadContext(GameLocator.ManagedDir(game)!, libDir, AppContext.BaseDirectory);
        // Mod DLLs loaded by the game itself (Assembly.LoadFrom) land in the default context; bind their
        // references (Assembly-CSharp, UnityStubs, 0Harmony...) to the headless game's copies.
        AppDomain.CurrentDomain.AssemblyResolve += (_, e) => context.Find(new AssemblyName(e.Name));
        var sdk = context.LoadFromAssemblyPath(Path.Combine(libDir, "RimSdk.dll"));
        Assembly? mod = devAssembly == null ? null : context.LoadFromAssemblyPath(devAssembly);
        var sourceMap = devAssembly == null ? new Dictionary<string, string>() : SourceMap.Build(devAssembly);
        var entry = sdk.GetType("RimSdk.Engine.EngineEntry", throwOnError: true)!.GetMethod("Run")!;
        using (context.EnterContextualReflection())
        {
            try
            {
                return (int)entry.Invoke(null, new object?[] { opts, mod, sourceMap, Console.Out })!;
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
        var workshopId = Path.Combine(target, "About", "PublishedFileId.txt");
        byte[]? publishedFileId = null;
        if (Path.GetFullPath(target) == Path.GetFullPath(modDir))
            return Fail($"{modDir} is already in the game's Mods folder.");
        if (Directory.Exists(target))
        {
            var existingAbout = Path.Combine(target, "About", "About.xml");
            var existingId = File.Exists(existingAbout) ? XDocument.Load(existingAbout).Root?.Element("packageId")?.Value : null;
            if (!string.Equals(existingId, packageId, StringComparison.OrdinalIgnoreCase))
                return Fail($"{target} exists and contains a different mod ({existingId ?? "unknown"}); not overwriting it.");
            // The game writes this file here when it uploads the mod; without it, the next upload makes a new Workshop item.
            if (File.Exists(workshopId))
                publishedFileId = File.ReadAllBytes(workshopId);
            Directory.Delete(target, true);
        }
        CopyDirectory(modDir, target);
        if (publishedFileId != null && !File.Exists(workshopId))
        {
            File.WriteAllBytes(workshopId, publishedFileId);
            Console.WriteLine("rimsdk: kept About/PublishedFileId.txt; copy it to the project's About/ folder so it isn't lost.");
        }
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
