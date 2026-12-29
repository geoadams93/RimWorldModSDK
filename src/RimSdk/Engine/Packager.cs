using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace RimSdk.Engine
{
    /// <summary>
    /// Writes the finished mod folder:
    /// <code>
    /// About/About.xml (+ Preview.png, ModIcon.png, PublishedFileId.txt)
    /// LoadFolders.xml
    /// &lt;version&gt;/Assemblies/  the mod's DLL (without the Definitions code)
    /// &lt;version&gt;/Defs/        generated + hand written def XML
    /// &lt;version&gt;/Patches/     generated + hand written patches
    /// Common/               Languages, Textures, Sounds and the other content folders
    /// &lt;older version&gt;/     the project's own folder of that name, if any
    /// </code>
    /// </summary>
    internal sealed class Packager
    {
        /// <summary>Project folders copied as they are, for every game version.</summary>
        private static readonly string[] CommonFolders = { "Languages", "Textures", "Sounds", "Strings", "AssetBundles", "Shaders" };

        private static readonly Regex VersionFolder = new Regex(@"^\d+\.\d+$");

        private readonly ModBuilder _b;
        private readonly BuildOptions _o;

        public Packager(ModBuilder builder, BuildOptions options)
        {
            _b = builder;
            _o = options;
        }

        public void Write()
        {
            var outDir = _o.OutDir;
            var version = _b.VersionFolder;
            // Content for other game versions, maintained by hand: 1.6/, 1.5/, ...
            var otherVersions = Directory.GetDirectories(_o.ProjectDir).Select(Path.GetFileName)
                .Where(d => VersionFolder.IsMatch(d) && d != version).OrderByDescending(Version.Parse).ToList();
            CheckProject(version, otherVersions);
            if (_b.Diag.HasErrors || !ClearOutput(outDir))
                return;

            var versionDir = Path.Combine(outDir, version);
            var commonDir = Path.Combine(outDir, "Common");
            WriteAbout(Path.Combine(outDir, "About"));
            WriteLoadFolders(outDir, otherVersions.Prepend(version));

            var asmDir = Path.Combine(versionDir, "Assemblies");
            Directory.CreateDirectory(asmDir);
            if (!string.IsNullOrEmpty(_o.ShipAssemblyPath) && File.Exists(_o.ShipAssemblyPath))
                foreach (var dll in Directory.GetFiles(Path.GetDirectoryName(_o.ShipAssemblyPath), "*.dll").Where(dll => !IsProvidedAtRuntime(dll)))
                    File.Copy(dll, Path.Combine(asmDir, Path.GetFileName(dll)), true);

            foreach (var file in _b.DefFiles)
                Save(file.Value, Path.Combine(versionDir, "Defs", file.Key + ".xml"));
            foreach (var file in _b.PatchFiles)
                Save(file.Value, Path.Combine(versionDir, "Patches", file.Key + ".xml"));
            foreach (var file in _b.LanguageFiles)
                Save(file.Value, Path.Combine(commonDir, "Languages", file.Key));

            CopyDir(Path.Combine(_o.ProjectDir, "Defs"), Path.Combine(versionDir, "Defs"), "*.xml");
            CopyDir(Path.Combine(_o.ProjectDir, "Patches"), Path.Combine(versionDir, "Patches"), "*.xml");
            foreach (var folder in CommonFolders)
                CopyDir(Path.Combine(_o.ProjectDir, folder), Path.Combine(commonDir, folder), "*");
            foreach (var other in otherVersions)
                CopyDir(Path.Combine(_o.ProjectDir, other), Path.Combine(outDir, other), "*");
        }

        /// <summary>Libraries the player's game already has: its own, and Harmony (a mod dependency).</summary>
        private bool IsProvidedAtRuntime(string dll) =>
            Path.GetFileNameWithoutExtension(dll) is "0Harmony" or "RimSdk"
            || File.Exists(Path.Combine(Path.GetDirectoryName(typeof(Verse.Def).Assembly.Location), Path.GetFileName(dll)));

        /// <summary>Reports files and folders in the project that would be lost or overwritten in the package.</summary>
        private void CheckProject(string version, List<string> otherVersions)
        {
            void Collisions(string folder, IEnumerable<string> generated)
            {
                foreach (var file in generated.Select(f => Path.Combine(_o.ProjectDir, folder, f)).Where(File.Exists))
                    _b.Diag.Error(Codes.Package, $"{Path.GetRelativePath(_o.ProjectDir, file)} has the same name as a file generated from Definitions/. Rename one of them.", file);
            }
            Collisions("Defs", _b.DefFiles.Keys.Select(f => f + ".xml"));
            Collisions("Patches", _b.PatchFiles.Keys.Select(f => f + ".xml"));
            Collisions("Languages", _b.LanguageFiles.Keys);
            Collisions("About", new[] { "About.xml" });

            var ignored = Path.Combine(_o.ProjectDir, version);
            if (Directory.Exists(ignored))
                _b.Diag.Error(Codes.Package, $"The project has a {version}/ folder, but {version} is the version being built and its folder is generated. Move the files to Defs/, Patches/, Textures/, ... in the project folder.", ignored);
            foreach (var missing in _b.Manifest.SupportedVersions.Where(v => v != version && !otherVersions.Contains(v)))
                _b.Diag.Warning(Codes.ManifestValue, $"SupportedVersions includes {missing}, but the project has no {missing}/ folder with the defs and assemblies for it. This build only makes the content for {version}.", _b.TypeLocation(_b.Manifest.GetType()));
        }

        /// <summary>Removes the previous package. Refuses to touch a folder that holds anything a package doesn't.</summary>
        private bool ClearOutput(string outDir)
        {
            if (Directory.Exists(outDir))
            {
                // Dot files (such as a .git folder) are the modder's own and stay.
                var entries = new DirectoryInfo(outDir).GetFileSystemInfos().Where(e => !e.Name.StartsWith(".", StringComparison.Ordinal)).ToList();
                var foreign = entries.FirstOrDefault(e => e is DirectoryInfo ? e.Name != "About" && e.Name != "Common" && !VersionFolder.IsMatch(e.Name) : e.Name != "LoadFolders.xml");
                if (foreign != null)
                {
                    _b.Diag.Error(Codes.Package, $"The output folder {outDir} contains '{foreign.Name}', which RimSdk didn't put there. The folder is replaced on every build, so point RimSdkModDir to an empty one.");
                    return false;
                }
                foreach (var entry in entries)
                {
                    if (entry is DirectoryInfo d) d.Delete(true); else entry.Delete();
                }
            }
            Directory.CreateDirectory(outDir);
            return true;
        }

        private void WriteAbout(string aboutDir)
        {
            var m = _b.Manifest;
            Directory.CreateDirectory(aboutDir);
            CopyDir(Path.Combine(_o.ProjectDir, "About"), aboutDir, "*");

            var root = new XElement("ModMetaData");
            void Add(string name, string value)
            {
                if (!string.IsNullOrWhiteSpace(value))
                    root.Add(new XElement(name, value.Trim()));
            }
            void AddList(string name, IEnumerable<string> values)
            {
                var list = values.Where(v => !string.IsNullOrWhiteSpace(v)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (list.Count > 0)
                    root.Add(new XElement(name, list.Select(v => new XElement("li", v))));
            }

            Add("packageId", m.PackageId);
            Add("name", m.Name);
            Add("shortName", m.ShortName);
            if (m.Authors.Count > 0)
                AddList("authors", m.Authors);
            else
                Add("author", m.Author);
            Add("url", m.Url);
            Add("modVersion", m.ModVersion);
            Add("modIconPath", m.ModIconPath);
            AddList("supportedVersions", m.SupportedVersions);
            Add("description", m.Description);

            var deps = m.Dependencies.Select(d => (d.PackageId, d.DisplayName, d.SteamWorkshopUrl, d.DownloadUrl))
                .Concat(m.RequiredDlcs.Select(p => (p, Dlc.DisplayName(p), (string)null, (string)null)))
                .GroupBy(d => d.Item1.ToLowerInvariant()).Select(g => g.First()).ToList();
            if (deps.Count > 0)
            {
                root.Add(new XElement("modDependencies", deps.Select(d =>
                {
                    var li = new XElement("li", new XElement("packageId", d.Item1), new XElement("displayName", d.Item2 ?? d.Item1));
                    if (!string.IsNullOrEmpty(d.Item3)) li.Add(new XElement("steamWorkshopUrl", d.Item3));
                    if (!string.IsNullOrEmpty(d.Item4)) li.Add(new XElement("downloadUrl", d.Item4));
                    return li;
                })));
            }
            AddList("loadBefore", m.LoadBefore);
            AddList("loadAfter", m.LoadAfter);
            AddList("forceLoadBefore", m.ForceLoadBefore);
            AddList("forceLoadAfter", m.ForceLoadAfter);
            AddList("incompatibleWith", m.IncompatibleWith);

            Save(new XDocument(new XDeclaration("1.0", "utf-8", null), root), Path.Combine(aboutDir, "About.xml"));
            if (m.PublishedFileId.HasValue)
                File.WriteAllText(Path.Combine(aboutDir, "PublishedFileId.txt"), m.PublishedFileId.Value.ToString());
        }

        private static void WriteLoadFolders(string outDir, IEnumerable<string> versions)
        {
            var doc = new XDocument(new XDeclaration("1.0", "utf-8", null),
                new XElement("loadFolders", versions.Select(version =>
                    new XElement("v" + version,
                        new XElement("li", "Common"),
                        new XElement("li", version)))));
            Save(doc, Path.Combine(outDir, "LoadFolders.xml"));
        }

        private static void Save(XDocument doc, string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var settings = new XmlWriterSettings { Indent = true, IndentChars = "  ", Encoding = new UTF8Encoding(false), NewLineChars = "\n" };
            using (var writer = XmlWriter.Create(path, settings))
                doc.Save(writer);
        }

        private static void CopyDir(string from, string to, string pattern)
        {
            if (!Directory.Exists(from))
                return;
            foreach (var file in Directory.GetFiles(from, pattern, SearchOption.AllDirectories))
            {
                var rel = file.Substring(from.Length).TrimStart('/', '\\');
                var dest = Path.Combine(to, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                File.Copy(file, dest, true);
            }
        }
    }
}
