using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using Verse;

namespace RimSdk.Engine
{
    /// <summary>
    /// Serializer conformance test over the whole vanilla corpus: every def the game loaded is written with
    /// <see cref="DefWriter"/>, loaded again with the game's deserializer and written once more; both XML
    /// trees must agree. Run with <c>rimsdk selftest</c>.
    /// </summary>
    internal static class SelfTest
    {
        private sealed class AllKnown : IDefClassifier
        {
            public GameEnvironment Env;
            public RefInfo Classify(Def def) => Env.TryGetVanilla(def, out var requires) ? new RefInfo { Kind = RefKind.Vanilla, Requires = requires } : new RefInfo { Kind = RefKind.Unknown };
        }

        public static int Run(BuildOptions options, TextWriter output, int limit, string filter)
        {
            var sw = Stopwatch.StartNew();
            var diag = new Diagnostics();
            var env = new GameEnvironment(diag);
            env.Initialize(options.GameRoot, options.WorkDir);
            if (!env.Available)
            {
                diag.Print(output, true);
                return 1;
            }
            output.WriteLine($"selftest: game {env.GameVersion} loaded in {sw.ElapsedMilliseconds} ms; content: {string.Join(", ", env.LoadedPackages)}");
            diag.Print(output, true);

            // A def that fails to load is missing from everything below, so it has to count as a failure here.
            var loadProblems = env.LoadLog.Where(m => m.type != LogMessageType.Message).ToList();
            var notLoaded = loadProblems.Count(m => m.text.StartsWith("Exception loading", StringComparison.Ordinal));
            var startup = new Dictionary<string, int>();
            foreach (var m in loadProblems)
                Count(startup, Normalize(GameEnvironment.FirstLine(m.text)));
            Print(output, "messages logged while loading the vanilla content", startup, null);

            var classifier = new AllKnown { Env = env };
            var active = new PackageRequirement(env.LoadedPackages, null);
            var writerDiag = new Diagnostics();
            var writer = new DefWriter(writerDiag, classifier);
            var all = LoadedModManager.RunningMods.SelectMany(m => m.AllDefs)
                .Where(d => filter == null || d.GetType().Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0 || d.defName == filter)
                .Take(limit).ToList();

            var written = new List<(Def Def, XElement Xml)>();
            var writeFailures = new Dictionary<string, int>();
            foreach (var def in all)
            {
                int before = writerDiag.Items.Count;
                writer.BeginSubject($"{def.GetType().Name} '{def.defName}'", null, active);
                XElement xml;
                try { xml = writer.WriteDef(def, null); }
                catch (Exception ex)
                {
                    Count(writeFailures, Normalize("exception: " + System.Text.RegularExpressions.Regex.Replace(ex.GetBaseException().Message, "\\[\\d+\\]", "[]")));
                    continue;
                }
                foreach (var d in writerDiag.Items.Skip(before))
                    Count(writeFailures, Normalize(d.Message));
                written.Add((def, xml));
            }

            // Load everything back through the game's deserializer.
            var doc = new XmlDocument();
            var root = doc.AppendChild(doc.CreateElement("Defs"));
            var loadErrors = new Dictionary<string, int>();
            var reloaded = new List<(Def Original, XElement Xml, Def Loaded)>();
            foreach (var (def, xml) in written)
            {
                XmlElement node;
                using (var reader = xml.CreateReader())
                {
                    var tmp = new XmlDocument();
                    tmp.Load(reader);
                    node = (XmlElement)doc.ImportNode(tmp.DocumentElement, true);
                }
                root.AppendChild(node);
                Def loaded = null;
                var log = env.Capture(() => loaded = DirectXmlToObjectNew.DefFromNodeNew(node, null));
                foreach (var m in log.Where(m => m.type == LogMessageType.Error))
                    Count(loadErrors, Normalize(GameEnvironment.FirstLine(m.text)) + (m.text.Contains("NullReferenceException") ? " @ " + StackHint(m.text) : ""));
                if (loaded != null)
                    reloaded.Add((def, xml, loaded));
            }
            var refLog = env.Capture(() =>
            {
                DirectXmlCrossRefLoader.ResolveAllWantedCrossReferences(FailMode.LogErrors);
                DirectXmlCrossRefLoader.Clear();
            });
            foreach (var m in refLog.Where(m => m.type == LogMessageType.Error))
                Count(loadErrors, Normalize(GameEnvironment.FirstLine(m.text)));

            var mismatches = new Dictionary<string, int>();
            var examples = new Dictionary<string, string>();
            int clean = 0;
            foreach (var (original, xml, loaded) in reloaded)
            {
                writer.BeginSubject("", null, active);
                var again = writer.WriteDef(loaded, null);
                var diff = Diff(xml, again, xml.Name.LocalName);
                if (diff == null)
                {
                    clean++;
                    continue;
                }
                var key = Normalize(diff.Value.Key);
                Count(mismatches, key);
                if (!examples.ContainsKey(key))
                    examples[key] = $"{original.defName}: {diff.Value.Detail}";
            }

            output.WriteLine($"selftest: {all.Count} defs, {written.Count} written, {reloaded.Count} reloaded, {clean} identical after a round trip ({100.0 * clean / Math.Max(1, all.Count):F1}%) in {sw.ElapsedMilliseconds} ms");
            Print(output, "writer problems", writeFailures, null);
            Print(output, "game errors while loading the written XML", loadErrors, null);
            Print(output, "round-trip differences", mismatches, examples);
            // Vanilla data has a few dangling references and texture-only shader parameters, and PostLoad adds
            // defaults ("extra" elements), so a perfect score isn't expected. Crashes and wholesale regressions are failures.
            double ratio = (double)clean / Math.Max(1, all.Count);
            bool crashed = writeFailures.Keys.Any(k => k.StartsWith("exception:", StringComparison.Ordinal));
            int minimum = int.TryParse(Environment.GetEnvironmentVariable("RIMSDK_SELFTEST_MIN_PERCENT"), out var minPercent) ? minPercent : 95;
            bool ok = !crashed && notLoaded == 0 && ratio * 100 >= minimum;
            output.WriteLine(ok
                ? $"selftest: PASS (>= {minimum}% identical, no writer exceptions, every vanilla def loaded)"
                : $"selftest: FAIL (need >= {minimum}% identical, no writer exceptions and every vanilla def loaded; {notLoaded} vanilla defs could not be loaded)");
            return ok ? 0 : 1;
        }

        private static string StackHint(string text)
        {
            var line = text.Split('\n').FirstOrDefault(l => l.Trim().StartsWith("at ") && !l.Contains("System."));
            return line?.Trim() ?? "";
        }

        private static void Count(Dictionary<string, int> d, string key) => d[key] = d.TryGetValue(key, out var n) ? n + 1 : 1;

        private static string Normalize(string s) =>
            System.Text.RegularExpressions.Regex.Replace(s, "'[^']*'", "'*'").Replace("\n", " ");

        private static void Print(TextWriter output, string title, Dictionary<string, int> d, Dictionary<string, string> examples)
        {
            if (d.Count == 0)
                return;
            output.WriteLine($"  {title}: {d.Values.Sum()} ({d.Count} kinds)");
            foreach (var kv in d.OrderByDescending(k => k.Value).Take(40))
            {
                var line = kv.Key.Length > 220 ? kv.Key.Substring(0, 217) + "..." : kv.Key;
                output.WriteLine($"    {kv.Value,5}x {line}");
                if (examples != null && examples.TryGetValue(kv.Key, out var ex))
                    output.WriteLine($"           e.g. {(ex.Length > 300 ? ex.Substring(0, 297) + "..." : ex)}");
            }
        }

        private static (string Key, string Detail)? Diff(XElement expected, XElement actual, string path)
        {
            if (expected.Name != actual.Name)
                return ($"{path}: element name", $"{actual.Name} instead of {expected.Name}");
            foreach (var a in expected.Attributes())
                if (actual.Attribute(a.Name)?.Value != a.Value)
                    return ($"{path}@{a.Name}", $"'{actual.Attribute(a.Name)?.Value}' instead of '{a.Value}'");
            if (!expected.HasElements || !actual.HasElements)
            {
                if (expected.Value != actual.Value || expected.HasElements != actual.HasElements)
                    return (path, $"'{Trim(actual)}' instead of '{Trim(expected)}'");
                return null;
            }
            var exp = expected.Elements().ToList();
            var act = actual.Elements().ToList();
            if (exp.Any(e => e.Name == "li") || exp.Select(e => e.Name).Distinct().Count() != exp.Count)
            {
                if (exp.Count != act.Count)
                    return ($"{path}: count", $"{act.Count} entries instead of {exp.Count}");
                for (int i = 0; i < exp.Count; i++)
                {
                    var d = Diff(exp[i], act[i], path + "[]");
                    if (d != null) return d;
                }
                return null;
            }
            foreach (var e in exp)
            {
                var other = actual.Element(e.Name);
                if (other == null)
                    return ($"{path}.{e.Name}: missing", $"missing (expected '{Trim(e)}')");
                var d = Diff(e, other, path + "." + e.Name);
                if (d != null) return d;
            }
            foreach (var a in act)
                if (expected.Element(a.Name) == null)
                    return ($"{path}.{a.Name}: extra", $"extra '{Trim(a)}'");
            return null;
        }

        private static string Trim(XElement e)
        {
            var s = e.HasElements ? e.ToString(SaveOptions.DisableFormatting) : e.Value;
            return s.Length > 100 ? s.Substring(0, 97) + "..." : s;
        }
    }
}
