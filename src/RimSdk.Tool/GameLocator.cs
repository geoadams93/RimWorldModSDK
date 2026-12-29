using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace RimSdk.Tool;

/// <summary>Finds a RimWorld installation (Steam libraries on Windows, Linux, macOS and WSL).</summary>
public static class GameLocator
{
    /// <summary>
    /// The folder that holds the game's Data/ and Mods/ folders: the install folder on Windows and Linux, the
    /// app bundle inside it on macOS. Null when <paramref name="dir"/> isn't a RimWorld 1.7+ installation.
    /// </summary>
    public static string? Resolve(string? dir)
    {
        if (string.IsNullOrEmpty(dir))
            return null;
        foreach (var candidate in new[] { dir, Path.Combine(dir, "RimWorldMac.app") })
            if (Directory.Exists(Path.Combine(candidate, "Data", "Core")) && ManagedDir(candidate) != null)
                return Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
        return null;
    }

    /// <summary>
    /// Where the game's assemblies are: next to the executable since 1.7. Keep in step with sdk/RimSdk.Game.props.
    /// </summary>
    public static string? ManagedDir(string gameDir) =>
        new[] { gameDir, Path.Combine(gameDir, "Contents", "MacOS") }
            .FirstOrDefault(d => File.Exists(Path.Combine(d, "Assembly-CSharp.dll")) && File.Exists(Path.Combine(d, "UnityStubs.dll")));

    /// <summary>Whether this is RimWorld 1.6 or older, which ran on Unity and isn't supported any more.</summary>
    public static bool IsUnityBuild(string dir) =>
        new[] { "RimWorldWin64_Data", "RimWorldLinux_Data", "Contents/Resources/Data", "RimWorldMac.app/Contents/Resources/Data" }
            .Any(d => File.Exists(Path.Combine(dir, d, "Managed", "Assembly-CSharp.dll")));

    /// <summary>The full version, e.g. "1.7.5041 rev1065".</summary>
    public static string Version(string gameDir)
    {
        var file = Path.Combine(gameDir, "Version.txt");
        return File.Exists(file) ? File.ReadAllText(file).Trim() : "unknown";
    }

    public static string? Find()
    {
        var candidates = SteamLibraries().Select(l => Path.Combine(l, "steamapps", "common", "RimWorld"))
            .Prepend(Environment.GetEnvironmentVariable("RIMWORLD_PATH"));
        return candidates.Select(Resolve).FirstOrDefault(d => d != null);
    }

    private static IEnumerable<string> SteamLibraries()
    {
        var steamRoots = new List<string>();
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsWindows())
        {
            foreach (var pf in new[] { Environment.GetEnvironmentVariable("ProgramFiles(x86)"), Environment.GetEnvironmentVariable("ProgramFiles") })
                if (!string.IsNullOrEmpty(pf)) steamRoots.Add(Path.Combine(pf, "Steam"));
            foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed))
            {
                steamRoots.Add(Path.Combine(drive.Name, "SteamLibrary"));
                steamRoots.Add(Path.Combine(drive.Name, "Program Files (x86)", "Steam"));
                steamRoots.Add(Path.Combine(drive.Name, "Program Files (x86)", "SteamLibrary"));
                steamRoots.Add(Path.Combine(drive.Name, "Steam"));
            }
        }
        else
        {
            steamRoots.Add(Path.Combine(home, ".steam", "steam"));
            steamRoots.Add(Path.Combine(home, ".local", "share", "Steam"));
            steamRoots.Add(Path.Combine(home, "Library", "Application Support", "Steam"));
            if (Directory.Exists("/mnt"))
            {
                // WSL: Windows drives
                foreach (var drive in Directory.GetDirectories("/mnt").Where(d => Path.GetFileName(d).Length == 1))
                {
                    steamRoots.Add(Path.Combine(drive, "Program Files (x86)", "Steam"));
                    steamRoots.Add(Path.Combine(drive, "Program Files (x86)", "SteamLibrary"));
                    steamRoots.Add(Path.Combine(drive, "SteamLibrary"));
                    steamRoots.Add(Path.Combine(drive, "Steam"));
                }
            }
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in steamRoots)
        {
            if (!Directory.Exists(root) || !seen.Add(root))
                continue;
            yield return root;
            var vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(vdf))
                continue;
            foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s*\"([^\"]+)\""))
            {
                var path = m.Groups[1].Value.Replace("\\\\", "\\");
                if (!OperatingSystem.IsWindows() && Regex.IsMatch(path, "^[A-Za-z]:\\\\"))
                    path = "/mnt/" + char.ToLowerInvariant(path[0]) + path.Substring(2).Replace('\\', '/');
                if (Directory.Exists(path) && seen.Add(path))
                    yield return path;
            }
        }
    }
}
