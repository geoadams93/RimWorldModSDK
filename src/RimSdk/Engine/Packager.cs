using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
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
    /// Common/Languages, Common/Textures, Common/Sounds, Common/AssetBundles
    /// </code>
    /// </summary>
    internal sealed class Packager
    {
        private static readonly HashSet<string> ExcludedAssemblies = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "0Harmony", "RimSdk", "Assembly-CSharp", "Assembly-CSharp-firstpass", "UnityEngine", "netstandard", "mscorlib",
        };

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
            if (Directory.Exists(outDir))
            {
                // Only clear what we own; keep e.g. a .git folder a modder may have put there.
                foreach (var entry in new DirectoryInfo(outDir).EnumerateFileSystemInfos())
                {
                    if (entry.Name.StartsWith(".", StringComparison.Ordinal))
                        continue;
                    if (entry is DirectoryInfo d) d.Delete(true); else entry.Delete();
                }
            }
            Directory.CreateDirectory(outDir);
            var version = _b.VersionFolder;
            var versionDir = Path.Combine(outDir, version);
            var commonDir = Path.Combine(outDir, "Common");

            WriteAbout(Path.Combine(outDir, "About"));
            WriteLoadFolders(outDir, version);

            // Assemblies
            var asmDir = Path.Combine(versionDir, "Assemblies");
            Directory.CreateDirectory(asmDir);
            if (!string.IsNullOrEmpty(_o.ShipAssemblyPath) && File.Exists(_o.ShipAssemblyPath))
            {
                var shipDir = Path.GetDirectoryName(_o.ShipAssemblyPath);
                foreach (var dll in Directory.GetFiles(shipDir, "*.dll"))
                {
                    var name = Path.GetFileNameWithoutExtension(dll);
                    if (ExcludedAssemblies.Contains(name) || name.StartsWith("UnityEngine.", StringComparison.OrdinalIgnoreCase) || name.StartsWith("System.", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase))
                        continue;
                    File.Copy(dll, Path.Combine(asmDir, Path.GetFileName(dll)), true);
                }
            }

            // Defs and patches
            foreach (var file in _b.DefFiles)
                Save(file.Value, Path.Combine(versionDir, "Defs", file.Key + ".xml"));
            foreach (var file in _b.PatchFiles)
                Save(file.Value, Path.Combine(versionDir, "Patches", file.Key + ".xml"));
            CopyDir(Path.Combine(_o.ProjectDir, "Defs"), Path.Combine(versionDir, "Defs"), "*.xml");
            CopyDir(Path.Combine(_o.ProjectDir, "Patches"), Path.Combine(versionDir, "Patches"), "*.xml");

            // Common content
            foreach (var file in _b.LanguageFiles)
                Save(file.Value, Path.Combine(commonDir, "Languages", file.Key));
            CopyDir(Path.Combine(_o.ProjectDir, "Languages"), Path.Combine(commonDir, "Languages"), "*");
            CopyDir(Path.Combine(_o.ProjectDir, "Textures"), Path.Combine(commonDir, "Textures"), "*");
            CopyDir(Path.Combine(_o.ProjectDir, "Sounds"), Path.Combine(commonDir, "Sounds"), "*");
            CopyDir(Path.Combine(_o.ProjectDir, "AssetBundles"), Path.Combine(commonDir, "AssetBundles"), "*");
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

        private static void WriteLoadFolders(string outDir, string version)
        {
            var doc = new XDocument(new XDeclaration("1.0", "utf-8", null),
                new XElement("loadFolders",
                    new XElement("v" + version,
                        new XElement("li", "Common"),
                        new XElement("li", version))));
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
