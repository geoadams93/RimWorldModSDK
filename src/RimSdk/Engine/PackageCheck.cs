using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using Verse;

namespace RimSdk.Engine
{
    /// <summary>
    /// <c>rimsdk check</c>: loads a packaged mod folder exactly like the game does (About.xml, LoadFolders,
    /// assemblies, Defs and Patches from disk, inheritance, cross references, ConfigErrors) on top of the
    /// official content, and reports everything the game logs (a start with only the official content logs
    /// no warnings or errors).
    /// Works for any mod, not only RimSdk ones.
    /// </summary>
    internal static class PackageCheck
    {
        public static int Run(BuildOptions o, string modDir, TextWriter output)
        {
            var diag = new Diagnostics();
            var env = new GameEnvironment(diag) { FullStartup = true };

            modDir = Path.GetFullPath(modDir.TrimEnd('/', '\\'));
            var aboutFile = Path.Combine(modDir, "About", "About.xml");
            string packageId = null;
            try
            {
                var about = new XmlDocument();
                about.Load(aboutFile);
                packageId = about.DocumentElement?["packageId"]?.InnerText?.Trim();
            }
            catch (Exception ex)
            {
                diag.Error(Codes.Package, "About/About.xml could not be read: " + ex.Message, aboutFile);
            }
            if (string.IsNullOrEmpty(packageId))
            {
                diag.Error(Codes.Package, "About/About.xml has no packageId.", aboutFile);
                diag.Print(output, o.Verbose);
                return 1;
            }

            env.ModsFolder = Path.GetDirectoryName(modDir);
            env.ExtraActiveMods.Add(packageId);
            env.Initialize(o.GameRoot, o.WorkDir);
            if (!env.Available)
            {
                diag.Print(output, true);
                return 2;
            }

            var mod = LoadedModManager.RunningMods.FirstOrDefault(m => m.PackageId.Equals(packageId, StringComparison.OrdinalIgnoreCase));
            foreach (var m in env.LoadLog.Where(m => m.type != LogMessageType.Message))
            {
                var text = GameEnvironment.WithoutStackTrace(m.text);
                if (m.type == LogMessageType.Error)
                    diag.Error(Codes.Package, "the game reports: " + text, modDir);
                else
                    diag.Warning(Codes.Package, "the game reports: " + text, modDir);
            }

            if (mod == null)
            {
                diag.Error(Codes.Package, $"The game did not activate '{packageId}' (check the warnings above, About.xml and the supported versions).", aboutFile);
            }
            else
            {
                if (!mod.ModMetaData.VersionCompatible)
                    diag.Warning(Codes.Package, $"supportedVersions in About.xml doesn't include {env.GameMajorMinor}, so players are told that the mod is incompatible.", aboutFile);
                var dlls = mod.foldersToLoadDescendingOrder.Select(f => Path.Combine(f, "Assemblies")).Where(Directory.Exists)
                    .SelectMany(d => Directory.GetFiles(d, "*.dll")).Count();
                if (mod.assemblies.loadedAssemblies.Count < dlls)
                    diag.Error(Codes.Package, $"Only {mod.assemblies.loadedAssemblies.Count} of {dlls} assemblies could be loaded.", modDir);

                // The game's own validation for the mod's defs.
                foreach (var def in mod.AllDefs)
                {
                    if (def.ignoreConfigErrors)
                        continue;
                    List<string> errors = null;
                    foreach (var m in env.Capture(() =>
                    {
                        try { errors = def.ConfigErrors().ToList(); }
                        catch (Exception ex) { Log.Error($"exception in ConfigErrors(): {ex.GetBaseException()}"); }
                    }).Where(m => m.type == LogMessageType.Error))
                        (errors ??= new List<string>()).Add(GameEnvironment.FirstLine(m.text));
                    foreach (var e in (errors ?? new List<string>()).Distinct())
                        diag.Error(Codes.ConfigError, $"{def.GetType().Name} '{def.defName}' ({def.fileName}): {e}", modDir);
                }
                output.WriteLine($"rimsdk: check {packageId}: loaded {mod.AllDefs.Count(d => !d.generated)} defs, {mod.Patches.Count()} patch operations and {mod.assemblies.loadedAssemblies.Count} assemblies from {string.Join(", ", mod.foldersToLoadDescendingOrder.Select(f => MakeRelative(modDir, f)))}");
            }

            diag.Print(output, o.Verbose);
            output.WriteLine(diag.HasErrors ? $"rimsdk: check failed with {diag.ErrorCount} error(s)" : $"rimsdk: check passed ({diag.WarningCount} warnings)");
            return diag.HasErrors ? 1 : 0;
        }

        private static string MakeRelative(string root, string path)
        {
            var rel = path.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? path.Substring(root.Length).TrimStart('/', '\\') : path;
            return rel.Length == 0 ? "/" : rel;
        }
    }
}
