using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml;
using System.Xml.Linq;
using Verse;

namespace RimSdk.Engine
{
    /// <summary>
    /// Loads the generated XML with RimWorld's own deserializer, cross-reference resolver, patch
    /// operations and ConfigErrors() — the same code that produces red errors in the game's log — and
    /// reports anything that goes wrong as a build error on the def's declaration.
    /// </summary>
    internal sealed class Verifier
    {
        private readonly ModBuilder _b;
        private readonly BuildOptions _o;
        private readonly GameEnvironment _env;

        public Verifier(ModBuilder builder, BuildOptions options)
        {
            _b = builder;
            _o = options;
            _env = builder.Env;
        }

        public void Run()
        {
            _env.RegisterModAssembly(_o.DevAssembly, _b.Manifest?.PackageId);
            var fakePack = LoadedModManager.RunningMods.Last();
            fakePack.loadOrder = 10000;

            // 1. Our XML as the game will see it.
            var doc = new XmlDocument();
            var root = doc.AppendChild(doc.CreateElement("Defs"));
            var nodes = new List<(XmlElement Node, ModDef Def)>();
            foreach (var md in _b.Defs)
            {
                var node = (XmlElement)doc.ImportNode(ToXmlElement(md.Xml), true);
                root.AppendChild(node);
                nodes.Add((node, md));
            }
            var rawDefs = LoadRawXml("Defs", doc, root);

            // 2. Inheritance (ParentName → vanilla nodes).
            var inheritanceLog = _env.Capture(() =>
            {
                foreach (XmlNode n in root.ChildNodes)
                    if (n is XmlElement)
                        XmlInheritance.TryRegister(n, fakePack);
                XmlInheritance.Resolve();
            });
            ReportLog(inheritanceLog, Codes.GameLoadError, null, "XML inheritance");

            // 3. Deserialize each def.
            var parsed = new List<(Def Parsed, ModDef Mod)>();
            foreach (var (node, md) in nodes)
            {
                Def def = null;
                var log = _env.Capture(() => def = DirectXmlToObjectNew.DefFromNodeNew(node, null));
                ReportLog(log, Codes.GameLoadError, md.Location, md.Subject);
                if (def != null)
                    parsed.Add((def, md));
                else if (!log.Any())
                    _b.Diag.Error(Codes.GameLoadError, $"{md.Subject}: the game did not produce a def from the generated XML.", md.Location);
            }
            foreach (var node in rawDefs)
            {
                Def def = null;
                var log = _env.Capture(() => def = DirectXmlToObjectNew.DefFromNodeNew(node, null));
                ReportLog(log, Codes.GameLoadError, null, "Defs/ XML " + (node.Attributes?["defName"]?.Value ?? node["defName"]?.InnerText));
                if (def != null)
                    parsed.Add((def, null));
            }

            // 4. Add to the databases (replacing same-named vanilla defs, like the game does) and resolve references.
            var dbTypes = typeof(Def).AllSubclasses().ToList();
            foreach (var (def, _) in parsed)
            {
                foreach (var t in dbTypes.Where(t => t.IsInstanceOfType(def)))
                {
                    var existing = GenDefDatabase.GetDefSilentFail(t, def.defName, false);
                    if (existing != null)
                        typeof(DefDatabase<>).MakeGenericType(t).GetMethod("Remove", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { existing });
                    typeof(DefDatabase<>).MakeGenericType(t).GetMethod("Add", new[] { t }).Invoke(null, new object[] { def });
                }
            }
            var refLog = _env.Capture(() =>
            {
                DirectXmlCrossRefLoader.ResolveAllWantedCrossReferences(FailMode.LogErrors);
                DirectXmlCrossRefLoader.Clear();
            });
            foreach (var m in refLog.Where(m => m.type != LogMessageType.Message))
            {
                var md = parsed.Select(p => p.Mod).FirstOrDefault(x => x != null && MentionsDef(m.text, x.Def.defName));
                Report(m, Codes.CrossRefError, md?.Location, md?.Subject ?? "cross references");
            }

            // 5. Round trip: what the game loaded must serialize back to what we wrote.
            foreach (var (def, md) in parsed)
            {
                if (md == null)
                    continue;
                var writer = new DefWriter(new Diagnostics(), _b);
                writer.BeginSubject(md.Subject, md.Location, _b.AvailablePackages(md.Meta));
                var again = writer.WriteDef(def, md.Meta);
                var diff = FirstMissing(md.Xml, again, md.Xml.Name.LocalName);
                if (diff != null)
                    _b.Diag.Warning(Codes.RoundTrip, $"{md.Subject}: after loading the generated XML the game has {diff}. The game may be adjusting the value on load; if not, please report this as an RimSdk bug.", md.Location);
            }

            // 6. The game's own validation.
            foreach (var (def, md) in parsed)
            {
                if (md == null || def.ignoreConfigErrors)
                    continue;
                List<string> errors = null;
                var log = _env.Capture(() =>
                {
                    try { def.ResolveReferences(); }
                    catch (Exception) { /* graphics etc. are unavailable headless; ConfigErrors is still useful */ }
                    try { errors = def.ConfigErrors().ToList(); }
                    catch (Exception ex) { _b.Diag.Info(Codes.ConfigError, $"{md.Subject}: ConfigErrors() could not run headless: {ex.GetBaseException().Message}", md.Location); }
                });
                if (errors == null)
                    continue;
                foreach (var e in errors.Distinct())
                {
                    if (IsHeadlessArtifact(e))
                        continue;
                    _b.Diag.Error(Codes.ConfigError, $"{md.Subject}: {e}", md.Location);
                }
            }

            // 7. Patches: apply to the vanilla XML (plus our defs) like the game does.
            VerifyPatches(doc);
        }

        private void VerifyPatches(XmlDocument modDefs)
        {
            if (_b.PatchFiles.Count == 0 && !Directory.Exists(Path.Combine(_o.ProjectDir, "Patches")))
                return;
            var unified = (XmlDocument)_env.VanillaXml.CloneNode(true);
            foreach (XmlNode n in modDefs.DocumentElement.ChildNodes)
                unified.DocumentElement.AppendChild(unified.ImportNode(n, true));

            var operations = new List<(XmlNode Node, string Location)>();
            foreach (var file in _b.PatchFiles)
            {
                var xml = ToXmlDocument(file.Value);
                var elements = file.Value.Root.Elements().ToList();
                int i = 0;
                foreach (XmlNode op in xml.DocumentElement.ChildNodes)
                {
                    if (!(op is XmlElement))
                        continue;
                    PatchWriter.OperationLocations.TryGetValue(elements[i++], out var loc);
                    operations.Add((op, loc));
                }
            }
            var rawPatchDir = Path.Combine(_o.ProjectDir, "Patches");
            if (Directory.Exists(rawPatchDir))
            {
                foreach (var file in Directory.GetFiles(rawPatchDir, "*.xml", SearchOption.AllDirectories))
                {
                    var xml = new XmlDocument();
                    try { xml.Load(file); }
                    catch (XmlException ex) { _b.Diag.Error(Codes.Patch, "Invalid XML: " + ex.Message, $"{file}({ex.LineNumber},{ex.LinePosition})"); continue; }
                    foreach (XmlNode op in xml.DocumentElement.ChildNodes)
                        if (op is XmlElement)
                            operations.Add((op, file));
                }
            }

            foreach (var (node, location) in operations)
            {
                PatchOperation op = null;
                bool ok = false;
                var log = _env.Capture(() =>
                {
                    op = DirectXmlToObject.ObjectFromXml<PatchOperation>(node, false);
                    if (op == null)
                        return;
                    foreach (var e in op.ConfigErrors())
                        Log.Error("Config error: " + e);
                    ok = op.Apply(unified);
                });
                ReportLog(log, Codes.Patch, location, "patch");
                if (op != null && !ok)
                    _b.Diag.Error(Codes.Patch, $"Patch operation failed against the vanilla XML: {op}", location);
            }

            // Patched vanilla defs must still load.
            foreach (var target in _b.Patches.SelectMany(p => p.Builder.Entries).OfType<DefPatchEntry>().Select(e => e.Target).Distinct(ReferenceComparer<Def>.Instance))
            {
                var element = XmlTypeInfo.XmlTypeName(DefWriter.DatabaseType(target.GetType()));
                var node = unified.DocumentElement.SelectSingleNode($"{element}[defName=\"{target.defName}\"]") as XmlElement;
                if (node == null)
                    continue;
                var copy = (XmlElement)node.CloneNode(true);
                var log = _env.Capture(() =>
                {
                    XmlInheritance.TryRegister(copy, LoadedModManager.RunningMods.Last());
                    XmlInheritance.Resolve();
                    DirectXmlToObjectNew.DefFromNodeNew(copy, null);
                    DirectXmlCrossRefLoader.ResolveAllWantedCrossReferences(FailMode.LogErrors);
                    DirectXmlCrossRefLoader.Clear();
                });
                var loc = PatchWriter.OperationLocations.Values.FirstOrDefault();
                ReportLog(log, Codes.Patch, loc, $"patched {element} '{target.defName}'");
            }
        }

        private List<XmlElement> LoadRawXml(string folder, XmlDocument into, XmlNode root)
        {
            var result = new List<XmlElement>();
            var dir = Path.Combine(_o.ProjectDir, folder);
            if (!Directory.Exists(dir))
                return result;
            foreach (var file in Directory.GetFiles(dir, "*.xml", SearchOption.AllDirectories))
            {
                var xml = new XmlDocument();
                try { xml.Load(file); }
                catch (XmlException ex)
                {
                    _b.Diag.Error(Codes.GameLoadError, "Invalid XML: " + ex.Message, $"{file}({ex.LineNumber},{ex.LinePosition})");
                    continue;
                }
                foreach (XmlNode n in xml.DocumentElement.ChildNodes)
                {
                    if (!(n is XmlElement))
                        continue;
                    var imported = (XmlElement)into.ImportNode(n, true);
                    root.AppendChild(imported);
                    if (!imported.GetAttribute("Abstract").Equals("true", StringComparison.OrdinalIgnoreCase))
                        result.Add(imported);
                }
            }
            return result;
        }

        private static bool MentionsDef(string text, string defName)
        {
            int i = text.IndexOf(defName, StringComparison.Ordinal);
            while (i >= 0)
            {
                bool startOk = i == 0 || !char.IsLetterOrDigit(text[i - 1]) && text[i - 1] != '_';
                int end = i + defName.Length;
                bool endOk = end >= text.Length || !char.IsLetterOrDigit(text[end]) && text[end] != '_';
                if (startOk && endOk)
                    return true;
                i = text.IndexOf(defName, i + 1, StringComparison.Ordinal);
            }
            return false;
        }

        /// <summary>Messages caused by running without Unity (textures, shaders, sounds) rather than by the XML.</summary>
        internal static bool IsHeadlessArtifact(string text)
        {
            string[] markers =
            {
                "Could not load Texture2D", "MatFrom with null", "Could not load shader", "Could not execute post-long-event action",
                "Exception getting Verse.Graphic", "Failed to find any textures at", "UnityEngine.", "AudioClip",
            };
            return markers.Any(text.Contains);
        }

        private void ReportLog(List<LogMessage> log, string code, string location, string subject)
        {
            foreach (var m in log)
                Report(m, code, location, subject);
        }

        private void Report(LogMessage m, string code, string location, string subject)
        {
            if (m.type == LogMessageType.Message || IsHeadlessArtifact(m.text))
                return;
            var text = GameEnvironment.FirstLine(m.text);
            if (m.type == LogMessageType.Error)
                _b.Diag.Error(code, $"{subject}: the game reports: {text}", location);
            else
                _b.Diag.Warning(code, $"{subject}: the game reports: {text}", location);
        }

        /// <summary>First element/value of <paramref name="expected"/> that is missing or different in <paramref name="actual"/>.</summary>
        private static string FirstMissing(XElement expected, XElement actual, string path)
        {
            if (!expected.HasElements)
            {
                // We wrote "nothing" (null/empty) and the game filled in a default on load: not a mismatch.
                if (expected.Value.Length == 0 && !actual.HasElements)
                    return null;
                if (expected.Value != actual.Value)
                    return $"{path} = '{actual.Value}' instead of '{expected.Value}'";
                return null;
            }
            bool listLike = expected.Elements().Any(e => e.Name == "li");
            if (listLike)
            {
                var exp = expected.Elements().ToList();
                var act = actual.Elements().ToList();
                if (exp.Count != act.Count)
                    return $"{path} with {act.Count} entries instead of {exp.Count}";
                for (int i = 0; i < exp.Count; i++)
                {
                    var d = FirstMissing(exp[i], act[i], $"{path}[{i}]");
                    if (d != null) return d;
                }
                return null;
            }
            foreach (var child in expected.Elements())
            {
                var other = actual.Element(child.Name);
                if (other == null)
                    return $"no {path}.{child.Name.LocalName} (expected '{Short(child)}')";
                var d = FirstMissing(child, other, path + "." + child.Name.LocalName);
                if (d != null) return d;
            }
            return null;
        }

        private static string Short(XElement e)
        {
            var s = e.HasElements ? e.ToString(SaveOptions.DisableFormatting) : e.Value;
            return s.Length > 80 ? s.Substring(0, 77) + "..." : s;
        }

        private static XmlElement ToXmlElement(XElement el)
        {
            var doc = new XmlDocument();
            using (var reader = el.CreateReader())
                doc.Load(reader);
            return doc.DocumentElement;
        }

        private static XmlDocument ToXmlDocument(XDocument xdoc)
        {
            var doc = new XmlDocument();
            using (var reader = xdoc.CreateReader())
                doc.Load(reader);
            return doc;
        }
    }
}
