using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace RimSdk.Tool;

/// <summary>Finds a RimWorld installation (Steam libraries on Windows, Linux, macOS and WSL).</summary>
public static class GameLocator
{
    public static bool IsGameDir(string? dir) =>
        !string.IsNullOrEmpty(dir) && Directory.Exists(Path.Combine(dir, "Data", "Core")) && ManagedDir(dir) != null;

    public static string? ManagedDir(string gameDir)
    {
        foreach (var rel in new[] { "RimWorldWin64_Data/Managed", "RimWorldLinux_Data/Managed", "RimWorldMac.app/Contents/Resources/Data/Managed" })
        {
            var p = Path.Combine(gameDir, rel);
            if (File.Exists(Path.Combine(p, "Assembly-CSharp.dll")))
                return p;
        }
        return null;
    }

    public static string? Find()
    {
        var env = Environment.GetEnvironmentVariable("RIMWORLD_PATH");
        if (IsGameDir(env))
            return env;
        foreach (var library in SteamLibraries())
        {
            var candidate = Path.Combine(library, "steamapps", "common", "RimWorld");
            if (IsGameDir(candidate))
                return candidate;
        }
        return null;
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
