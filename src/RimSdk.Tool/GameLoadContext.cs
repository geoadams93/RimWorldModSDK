using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;

namespace RimSdk.Tool;

/// <summary>
/// Isolated load context that hosts the headless game (shimmed assemblies), the RimSdk engine and
/// the mod's development assembly. Framework assemblies (mscorlib, System.*) are shared with the host
/// so the .NET Framework-targeted game code runs on the modern runtime via the compatibility facades.
/// </summary>
public sealed class GameLoadContext : AssemblyLoadContext
{
    private readonly List<string> _probeDirs;

    public GameLoadContext(IEnumerable<string> probeDirs) : base("RimSdkGame", isCollectible: false)
    {
        _probeDirs = new List<string>(probeDirs);
    }

    protected override Assembly? Load(AssemblyName name)
    {
        var simple = name.Name ?? "";
        if (simple == "mscorlib" || simple == "netstandard" || simple.StartsWith("System", StringComparison.Ordinal) || simple == "Microsoft.CSharp")
            return null;
        foreach (var dir in _probeDirs)
        {
            var candidate = Path.Combine(dir, simple + ".dll");
            if (File.Exists(candidate))
                return LoadFromAssemblyPath(Path.GetFullPath(candidate));
        }
        return null;
    }
}
