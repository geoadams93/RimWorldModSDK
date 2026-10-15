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
    /// official content, and reports everything the game logs that a vanilla-only start doesn't.
    /// Works for any mod, not only RimSdk ones.
    /// </summary>
    internal static class PackageCheck
    {
        public static int Run(BuildOptions o, string modDir, string baselineFile, TextWriter output)
        {
            var diag = new Diagnostics();
            var env = new GameEnvironment(diag);

            if (modDir == null)
            {
                // Baseline: what a vanilla start logs in this environment.
                env.Initialize(o.GameRoot, o.WorkDir);
                if (!env.Available)
                {
                    diag.Print(output, true);
                    return 2;
                }
                File.WriteAllLines(baselineFile, env.LoadLog.Where(Relevant).Select(Key).Distinct());
                output.WriteLine($"rimsdk: recorded the vanilla baseline ({File.ReadAllLines(baselineFile).Length} messages) in {baselineFile}");
                return 0;
            }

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
            var baseline = File.Exists(baselineFile) ? new HashSet<string>(File.ReadAllLines(baselineFile)) : new HashSet<string>();
            foreach (var m in env.LoadLog.Where(Relevant))
            {
                if (baseline.Contains(Key(m)))
                    continue;
                var text = GameEnvironment.FirstLine(m.text);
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
                var dlls = mod.foldersToLoadDescendingOrder.Select(f => Path.Combine(f, "Assemblies")).Where(Directory.Exists)
                    .SelectMany(d => Directory.GetFiles(d, "*.dll")).Count();
                if (mod.assemblies.loadedAssemblies.Count < dlls)
                    diag.Error(Codes.Package, $"Only {mod.assemblies.loadedAssemblies.Count} of {dlls} assemblies could be loaded.", modDir);

                // The game's own validation for the mod's defs.
                foreach (var def in mod.AllDefs)
                {
                    List<string> errors = null;
                    env.Capture(() =>
                    {
                        try { def.ResolveReferences(); } catch (Exception) { }
                        try { errors = def.ConfigErrors().ToList(); } catch (Exception) { }
                    });
                    if (def.ignoreConfigErrors || errors == null)
                        continue;
                    foreach (var e in errors.Distinct().Where(e => !Verifier.IsHeadlessArtifact(e)))
                        diag.Error(Codes.ConfigError, $"{def.GetType().Name} '{def.defName}' ({def.fileName}): {e}", modDir);
                }
                output.WriteLine($"rimsdk: check {packageId}: loaded {mod.AllDefs.Count()} defs, {mod.Patches.Count()} patch operations and {mod.assemblies.loadedAssemblies.Count} assemblies from {string.Join(", ", mod.foldersToLoadDescendingOrder.Select(f => MakeRelative(modDir, f)))}");
            }

            diag.Print(output, o.Verbose);
            output.WriteLine(diag.HasErrors ? $"rimsdk: check failed with {diag.ErrorCount} error(s)" : $"rimsdk: check passed ({diag.WarningCount} warnings)");
            return diag.HasErrors ? 1 : 0;
        }

        private static bool Relevant(LogMessage m) =>
            m.type != LogMessageType.Message && !Verifier.IsHeadlessArtifact(m.text)
            && !m.text.StartsWith("Could not find a type named", StringComparison.Ordinal);

        private static string Key(LogMessage m) => m.type + ": " + GameEnvironment.FirstLine(m.text);

        private static string MakeRelative(string root, string path)
        {
            var rel = path.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? path.Substring(root.Length).TrimStart('/', '\\') : path;
            return rel.Length == 0 ? "/" : rel;
        }
    }
}
