using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;

namespace RimSdk.Tool;

/// <summary>
/// Isolated load context that hosts the headless game, the RimSdk engine and the mod's development assembly.
/// The game ships its own copy of .NET next to its assemblies; everything the host's framework already has is
/// shared with the host instead, and only the game's other libraries are loaded from its folder.
/// </summary>
public sealed class GameLoadContext : AssemblyLoadContext
{
    private static readonly string FrameworkDir = Path.GetDirectoryName(typeof(object).Assembly.Location)!;

    private readonly string _gameDir;
    private readonly string[] _probeDirs;

    /// <param name="gameDir">The folder with the game's assemblies.</param>
    /// <param name="otherDirs">Where to look for assemblies the game doesn't have (RimSdk.dll, 0Harmony.dll).</param>
    public GameLoadContext(string gameDir, params string[] otherDirs) : base("RimSdkGame", isCollectible: false)
    {
        _gameDir = gameDir;
        _probeDirs = otherDirs.Prepend(gameDir).ToArray();
    }

    protected override Assembly? Load(AssemblyName name)
    {
        var file = name.Name + ".dll";
        return File.Exists(Path.Combine(FrameworkDir, file)) ? null : FromProbeDirs(file);
    }

    private Assembly? FromProbeDirs(string file)
    {
        var path = _probeDirs.Select(d => Path.Combine(d, file)).FirstOrDefault(File.Exists);
        return path == null ? null : LoadFromAssemblyPath(Path.GetFullPath(path));
    }

    /// <summary>
    /// Finds an assembly for code outside this context, or null. Like the game's own runtime, it gives mods
    /// built for RimWorld 1.6 and older UnityStubs.dll in place of Unity's assemblies.
    /// </summary>
    public Assembly? Find(AssemblyName name)
    {
        bool unity = name.Name is "Assembly-CSharp-firstpass" or "UnityEngine"
                     || name.Name!.StartsWith("UnityEngine.", StringComparison.Ordinal) || name.Name.StartsWith("Unity.", StringComparison.Ordinal);
        return FromProbeDirs((unity ? "UnityStubs" : name.Name) + ".dll");
    }

    /// <summary>
    /// Keeps the game's native libraries (audio, Vulkan, Steam, ...) out of the build. Nothing headless needs them,
    /// and a build must behave the same whether or not this machine could load them.
    /// </summary>
    protected override IntPtr LoadUnmanagedDll(string name)
    {
        var names = new[] { name, name + ".dll", name + ".so", name + ".dylib", "lib" + name + ".so", "lib" + name + ".dylib" };
        if (names.Any(n => File.Exists(Path.Combine(_gameDir, n))))
            throw new DllNotFoundException($"'{name}' is not available in the headless game.");
        return IntPtr.Zero;
    }
}
