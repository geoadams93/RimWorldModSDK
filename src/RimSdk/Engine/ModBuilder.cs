using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using RimWorld;
using Verse;

namespace RimSdk.Engine
{
    /// <summary>A def declared by the mod.</summary>
    internal sealed class ModDef
    {
        public Def Def;
        public DefMeta Meta;
        public string Location;
        public string FileName;
        public string Subject;
        public XElement Xml;
    }

    internal sealed class BuildOptions
    {
        public string GameRoot;
        public string ProjectDir;
        public string ShipAssemblyPath;
        public string OutDir;
        public string WorkDir;
        public Assembly DevAssembly;
        public IDictionary<string, string> SourceMap = new Dictionary<string, string>();
        public bool Verify = true;
        public bool Verbose;
        public bool LoadGame = true;
        public bool UsesHarmony;
    }

    /// <summary>Evaluates a mod's Definitions, checks them and writes the packaged mod.</summary>
    internal sealed class ModBuilder : IDefClassifier
    {
        private static readonly Regex DefNameRegex = new Regex("^[a-zA-Z0-9\\-_]+$");
        private static readonly Regex PackageIdRegex = new Regex("(?=.{1,60}$)^(?!\\.)(?=.*?[.])(?!.*([.])\\1+)[a-zA-Z0-9.]{1,}[a-zA-Z0-9]{1}$");

        private readonly BuildOptions _o;
        public readonly Diagnostics Diag = new Diagnostics();
        public GameEnvironment Env;
        public ModManifest Manifest;
        public readonly List<ModDef> Defs = new List<ModDef>();
        private readonly Dictionary<Def, ModDef> _byRef = new Dictionary<Def, ModDef>(ReferenceComparer<Def>.Instance);
        public readonly List<(string Name, string Location, PatchBuilder Builder)> Patches = new List<(string, string, PatchBuilder)>();
        public readonly List<(string Name, string Location, Translations Strings)> Translations = new List<(string, string, Translations)>();
        public readonly Dictionary<string, XDocument> DefFiles = new Dictionary<string, XDocument>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, XDocument> PatchFiles = new Dictionary<string, XDocument>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, XDocument> LanguageFiles = new Dictionary<string, XDocument>(StringComparer.OrdinalIgnoreCase);
        public DefWriter Writer;

        public ModBuilder(BuildOptions options)
        {
            _o = options;
        }

        public string VersionFolder => Env?.GameMajorMinor ?? "1.6";

        public int Run(TextWriter output)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                Env = new GameEnvironment(Diag);
                if (_o.LoadGame)
                    Env.Initialize(_o.GameRoot, _o.WorkDir);
                else
                    Diag.Warning(Codes.Environment, "Game loading disabled (--no-game): Derive() starts from defaults and XML is not verified.");
                if (_o.Verbose)
                    output.WriteLine($"rimsdk: game environment ready in {sw.ElapsedMilliseconds} ms (available: {Env.Available})");

                BuildHost.Current = Env;
                Writer = new DefWriter(Diag, this);

                LoadManifest();
                CollectDefs();
                if (_o.Verbose)
                    output.WriteLine($"rimsdk: declared defs: {string.Join(", ", Defs.Select(d => d.Subject))}");
                CollectPatchesAndTranslations();
                ValidateDefs();
                WriteDefs();
                new PatchWriter(this).WriteAll();
                WriteTranslations();
                CheckDefOfs();
                new ContentChecks(this, _o).Run();
                if (_o.Verify && Env.Available && !Diag.HasErrors)
                    new Verifier(this, _o).Run();
                if (!Diag.HasErrors)
                    new Packager(this, _o).Write();
            }
            catch (Exception ex)
            {
                Diag.Error(Codes.Internal, "RimSdk internal error: " + ex);
            }
            finally
            {
                BuildHost.Current = null;
            }

            Diag.Print(output, _o.Verbose);
            if (!Diag.HasErrors)
                output.WriteLine($"rimsdk: {Manifest?.Name ?? "mod"} -> {_o.OutDir} ({Defs.Count} defs, {Patches.Sum(p => p.Builder.Entries.Count)} patches, {Diag.WarningCount} warnings) in {sw.ElapsedMilliseconds} ms");
            else
                output.WriteLine($"rimsdk: build failed with {Diag.ErrorCount} error(s)");
            return Diag.HasErrors ? 1 : 0;
        }

        // ------------------------------------------------------------------ discovery

        private IEnumerable<Type> ModTypes()
        {
            Type[] types;
            try { types = _o.DevAssembly.GetTypes(); }
            catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t != null).ToArray(); }
            return types.OrderBy(t => t.MetadataToken);
        }

        public string TypeLocation(Type t) => _o.SourceMap.TryGetValue("T:" + t.FullName, out var l) ? l : null;
        public string FieldLocation(FieldInfo f) => _o.SourceMap.TryGetValue("F:" + f.DeclaringType.FullName + "." + f.Name, out var l) ? l : TypeLocation(f.DeclaringType);

        private void LoadManifest()
        {
            var manifests = ModTypes().Where(t => typeof(ModManifest).IsAssignableFrom(t) && !t.IsAbstract).ToList();
            if (manifests.Count == 0)
            {
                Diag.Error(Codes.Manifest, "No ModManifest found. Add a class deriving from RimSdk.ModManifest (e.g. Definitions/About.cs) that sets PackageId, Name and Author.");
                return;
            }
            if (manifests.Count > 1)
                Diag.Error(Codes.Manifest, "Only one ModManifest is allowed; found " + string.Join(", ", manifests.Select(m => m.FullName)), TypeLocation(manifests[1]));
            var type = manifests[0];
            var loc = TypeLocation(type);
            try
            {
                Manifest = (ModManifest)Activator.CreateInstance(type, true);
            }
            catch (Exception ex)
            {
                ReportUserException(ex, $"{type.Name} threw while being constructed", loc, Codes.Manifest);
                return;
            }

            if (string.IsNullOrWhiteSpace(Manifest.PackageId))
                Diag.Error(Codes.ManifestValue, "ModManifest.PackageId is required, e.g. \"yourname.modname\".", loc);
            else if (!PackageIdRegex.IsMatch(Manifest.PackageId))
                Diag.Error(Codes.ManifestValue, $"PackageId '{Manifest.PackageId}' is invalid: use letters, digits and single dots, include at least one dot, max 60 characters (e.g. \"yourname.modname\").", loc);
            else if (Manifest.PackageId.StartsWith("ludeon.", StringComparison.OrdinalIgnoreCase))
                Diag.Error(Codes.ManifestValue, "PackageId must not start with 'ludeon.' (reserved for official content).", loc);
            if (string.IsNullOrWhiteSpace(Manifest.Name))
                Diag.Error(Codes.ManifestValue, "ModManifest.Name is required.", loc);
            if (string.IsNullOrWhiteSpace(Manifest.Author) && Manifest.Authors.Count == 0)
                Diag.Warning(Codes.ManifestValue, "ModManifest.Author is not set.", loc);
            if (string.IsNullOrWhiteSpace(Manifest.Description))
                Diag.Warning(Codes.ManifestValue, "ModManifest.Description is not set.", loc);
            if (Manifest.SupportedVersions.Count == 0)
                Manifest.SupportedVersions.Add(VersionFolder);
            else if (!Manifest.SupportedVersions.Contains(VersionFolder))
                Diag.Warning(Codes.ManifestValue, $"SupportedVersions does not include {VersionFolder}, the version this build targets.", loc);
            foreach (var dlc in Manifest.RequiredDlcs)
            {
                if (Env.Available && !Env.LoadedPackages.Contains(dlc.ToLowerInvariant()))
                    Diag.Warning(Codes.ManifestValue, $"Required expansion {dlc} is not installed; its content cannot be checked.", loc);
            }
            if (_o.UsesHarmony && !Manifest.Dependencies.Any(d => d.PackageId.Equals(KnownMods.Harmony.PackageId, StringComparison.OrdinalIgnoreCase)))
            {
                Manifest.Dependencies.Add(KnownMods.Harmony);
                Diag.Info(Codes.Manifest, "The mod's code uses Harmony; added brrainz.harmony as a dependency.");
            }
            foreach (var dep in Manifest.Dependencies)
            {
                if (!Manifest.LoadAfter.Contains(dep.PackageId, StringComparer.OrdinalIgnoreCase) && !dep.PackageId.StartsWith("ludeon.", StringComparison.OrdinalIgnoreCase))
                    Manifest.LoadAfter.Add(dep.PackageId);
            }
        }

        /// <summary>Package ids (lower case) that are always active when a def with this meta loads.</summary>
        public IEnumerable<string> AvailablePackages(DefMeta meta)
        {
            yield return "ludeon.rimworld";
            if (Manifest != null)
            {
                foreach (var d in Manifest.RequiredDlcs) yield return d.ToLowerInvariant();
                foreach (var d in Manifest.Dependencies) yield return d.PackageId.ToLowerInvariant();
            }
            if (meta != null)
                foreach (var p in meta.MayRequire) yield return p.ToLowerInvariant();
        }

        private void CollectDefs()
        {
            foreach (var type in ModTypes().Where(t => typeof(DefCollection).IsAssignableFrom(t) && !t.IsAbstract))
            {
                var classLoc = TypeLocation(type);
                bool failed = false;
                foreach (var field in type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).OrderBy(f => f.MetadataToken))
                {
                    bool single = typeof(Def).IsAssignableFrom(field.FieldType);
                    bool many = !single && typeof(IEnumerable).IsAssignableFrom(field.FieldType) && field.FieldType != typeof(string)
                                && field.FieldType.GetInterfaces().Concat(new[] { field.FieldType })
                                    .Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>) && typeof(Def).IsAssignableFrom(i.GetGenericArguments()[0]));
                    if (!single && !many)
                        continue;
                    var loc = FieldLocation(field);
                    object value;
                    try
                    {
                        value = field.GetValue(null);
                    }
                    catch (Exception ex)
                    {
                        ReportUserException(ex, $"evaluating the defs in {type.Name} failed", loc, Codes.DefInitFailed);
                        failed = true;
                        break;
                    }
                    if (value == null)
                    {
                        Diag.Error(Codes.NullDef, $"{type.Name}.{field.Name} is null.", loc);
                        continue;
                    }
                    if (single)
                    {
                        var def = (Def)value;
                        if (string.IsNullOrEmpty(def.defName) || def.defName == Def.DefaultDefName)
                            def.defName = field.Name;
                        Register(def, loc, type.Name, $"{type.Name}.{field.Name}");
                    }
                    else
                    {
                        int i = 0;
                        foreach (Def def in (IEnumerable)value)
                        {
                            Register(def, loc, type.Name, $"{type.Name}.{field.Name}[{i}]");
                            i++;
                        }
                    }
                }
                if (failed)
                    continue;

                try
                {
                    var instance = (DefCollection)Activator.CreateInstance(type, true);
                    int i = 0;
                    foreach (var def in instance.GenerateDefs() ?? Enumerable.Empty<Def>())
                        Register(def, classLoc, type.Name, $"{type.Name}.GenerateDefs()[{i++}]");
                }
                catch (Exception ex)
                {
                    ReportUserException(ex, $"{type.Name}.GenerateDefs() failed", classLoc, Codes.GenerateFailed);
                }
            }
        }

        private void Register(Def def, string location, string collection, string subject)
        {
            if (def == null)
            {
                Diag.Error(Codes.NullDef, $"{subject} is null.", location);
                return;
            }
            if (_byRef.ContainsKey(def))
                return;
            var meta = DefMeta.Of(def);
            if (meta.Origin != DefOrigin.Mod)
            {
                Diag.Error(Codes.UnregisteredDef, $"{subject} is a reference to the {meta.Origin.ToString().ToLowerInvariant()} def '{def.defName}', not a new def. Use Derive(...) or new {def.GetType().Name} {{ ... }} to declare a def.", location);
                return;
            }
            if (Env.TryGetVanillaPackage(def, out _))
            {
                Diag.Error(Codes.UnregisteredDef, $"{subject} is the vanilla def '{def.defName}' itself. Modify vanilla defs with a PatchCollection instead.", location);
                return;
            }
            var md = new ModDef
            {
                Def = def,
                Meta = meta,
                Location = location,
                FileName = meta.FileName ?? collection,
                Subject = $"{def.GetType().Name} '{def.defName}'",
            };
            Defs.Add(md);
            _byRef[def] = md;
        }

        private void CollectPatchesAndTranslations()
        {
            foreach (var type in ModTypes().Where(t => !t.IsAbstract))
            {
                if (typeof(PatchCollection).IsAssignableFrom(type))
                {
                    var builder = new PatchBuilder();
                    try { ((PatchCollection)Activator.CreateInstance(type, true)).Define(builder); }
                    catch (Exception ex) { ReportUserException(ex, $"{type.Name}.Define failed", TypeLocation(type), Codes.Patch); }
                    Patches.Add((type.Name, TypeLocation(type), builder));
                }
                else if (typeof(TranslationCollection).IsAssignableFrom(type))
                {
                    var t = new Translations();
                    try { ((TranslationCollection)Activator.CreateInstance(type, true)).Define(t); }
                    catch (Exception ex) { ReportUserException(ex, $"{type.Name}.Define failed", TypeLocation(type), Codes.Translation); }
                    Translations.Add((type.Name, TypeLocation(type), t));
                }
            }
        }

        // ------------------------------------------------------------------ validation

        private void ValidateDefs()
        {
            foreach (var group in Defs.GroupBy(d => (DefWriter.DatabaseType(d.Def.GetType()), d.Def.defName)))
            {
                if (group.Count() > 1)
                    foreach (var d in group)
                        Diag.Error(Codes.DuplicateDef, $"Duplicate {group.Key.Item1.Name} defName '{group.Key.defName}' (declared {group.Count()} times).", d.Location);
            }
            foreach (var d in Defs)
            {
                if (!DefNameRegex.IsMatch(d.Def.defName ?? ""))
                    Diag.Error(Codes.InvalidDefName, $"{d.Subject}: defName may only contain letters, digits, '-' and '_'.", d.Location);
                else if (char.IsDigit(d.Def.defName[0]))
                    Diag.Warning(Codes.InvalidDefName, $"{d.Subject}: defNames starting with a digit cannot be used as XML element names (stats, costs, ...).", d.Location);

                if (Env.Available)
                {
                    var dbType = DefWriter.DatabaseType(d.Def.GetType());
                    var vanilla = GenDefDatabase.GetDefSilentFail(dbType, d.Def.defName, false);
                    if (vanilla != null && Env.TryGetVanillaPackage(vanilla, out _))
                        Diag.Warning(Codes.OverridesVanilla, $"{d.Subject} has the same defName as a vanilla {dbType.Name} and will replace it. Use a unique defName (or a PatchCollection to modify the vanilla def).", d.Location);
                }

                var meta = d.Meta;
                if (meta.ParentName != null)
                {
                    if (meta.ParentPackageId != null && !AvailablePackages(meta).Contains(meta.ParentPackageId))
                        Diag.Error(Codes.ExpansionContent,
                            $"{d.Subject} derives from '{meta.ParentName}', which requires {Dlc.DisplayName(meta.ParentPackageId)}. Add RequiresDlc({Dlc.CSharp(meta.ParentPackageId)}) to the ModManifest or call .MayRequire({Dlc.CSharp(meta.ParentPackageId)}) on the def.",
                            d.Location);
                    if (meta.ParentBaseline == null && Env.Available && !Env.HasNamedNode(meta.ParentName))
                        Diag.Warning(Codes.ParentNotFound,
                            $"{d.Subject}: parent '{meta.ParentName}' is not part of the official content, so its values are unknown at build time; fields equal to the type's defaults will not override it.",
                            d.Location);
                }
                if (string.IsNullOrEmpty(d.Def.label) && NeedsLabel(d.Def))
                    Diag.Warning(Codes.ConfigError, $"{d.Subject} has no label.", d.Location);
            }
        }

        private static bool NeedsLabel(Def def) => def is BuildableDef || def is HediffDef || def is ResearchProjectDef || def is RecipeDef || def is TraitDef;

        // ------------------------------------------------------------------ writing

        private void WriteDefs()
        {
            foreach (var d in Defs)
            {
                Writer.BeginSubject(d.Subject, d.Location, AvailablePackages(d.Meta));
                d.Xml = Writer.WriteDef(d.Def, d.Meta);
                if (!DefFiles.TryGetValue(d.FileName, out var doc))
                    DefFiles[d.FileName] = doc = new XDocument(new XDeclaration("1.0", "utf-8", null), new XElement("Defs"));
                doc.Root.Add(d.Xml);
            }
        }

        private void WriteTranslations()
        {
            var seen = new Dictionary<(string, string), string>();
            foreach (var (name, location, strings) in Translations)
            {
                foreach (var lang in strings.Languages.Values)
                {
                    var root = new XElement("LanguageData");
                    foreach (var (key, text, loc) in lang.Entries)
                    {
                        var where = loc ?? location;
                        if (string.IsNullOrWhiteSpace(key))
                        {
                            Diag.Error(Codes.Translation, "Translation key must not be empty.", where);
                            continue;
                        }
                        try { System.Xml.XmlConvert.VerifyName(key); }
                        catch (System.Xml.XmlException)
                        {
                            Diag.Error(Codes.Translation, $"Translation key '{key}' is not a valid XML element name (use letters, digits, '_' and '.').", where);
                            continue;
                        }
                        if (seen.TryGetValue((lang.FolderName, key), out var first))
                        {
                            Diag.Error(Codes.Translation, $"Duplicate {lang.FolderName} translation key '{key}' (first defined at {first}).", where);
                            continue;
                        }
                        seen[(lang.FolderName, key)] = where ?? name;
                        root.Add(new XElement(key, ValueText.EscapeString(text ?? "")));
                    }
                    LanguageFiles[$"{lang.FolderName}/Keyed/{name}.xml"] = new XDocument(new XDeclaration("1.0", "utf-8", null), root);
                }
            }
        }

        // ------------------------------------------------------------------ [DefOf] checks

        /// <summary>(element name, defName) of defs in hand written XML under the project's Defs/ folder.</summary>
        private HashSet<(string, string)> RawXmlDefs()
        {
            var result = new HashSet<(string, string)>();
            var dir = Path.Combine(_o.ProjectDir, "Defs");
            if (!Directory.Exists(dir))
                return result;
            foreach (var file in Directory.GetFiles(dir, "*.xml", SearchOption.AllDirectories))
            {
                try
                {
                    foreach (var el in XDocument.Load(file).Root?.Elements() ?? Enumerable.Empty<XElement>())
                    {
                        var defName = el.Element("defName")?.Value;
                        if (defName != null)
                            result.Add((el.Name.LocalName, defName.Trim()));
                    }
                }
                catch (System.Xml.XmlException) { /* reported by the verifier */ }
            }
            return result;
        }

        private void CheckDefOfs()
        {
            var raw = RawXmlDefs();
            foreach (var type in ModTypes().Where(t => t.IsDefined(typeof(DefOf), false)))
            {
                foreach (var field in type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (!typeof(Def).IsAssignableFrom(field.FieldType))
                        continue;
                    var loc = FieldLocation(field);
                    var mayRequire = field.GetCustomAttributes().OfType<MayRequireAttribute>().Select(a => a.modId).FirstOrDefault()
                                     ?? field.GetCustomAttributes().OfType<MayRequireAnyOfAttribute>().Select(_ => "*").FirstOrDefault();
                    if (Defs.Any(d => d.Def.defName == field.Name && field.FieldType.IsInstanceOfType(d.Def)))
                        continue;
                    if (raw.Contains((XmlTypeInfo.XmlTypeName(field.FieldType), field.Name)) || raw.Contains((field.FieldType.FullName, field.Name)))
                        continue;
                    var sameName = Defs.FirstOrDefault(d => d.Def.defName == field.Name);
                    if (sameName != null)
                    {
                        Diag.Error(Codes.DefOfMismatch, $"[DefOf] {type.Name}.{field.Name} is a {field.FieldType.Name}, but the mod's '{field.Name}' is a {sameName.Def.GetType().Name}. Change the field type.", loc);
                        continue;
                    }
                    if (!Env.Available)
                        continue;
                    var vanilla = GenDefDatabase.GetDefSilentFail(field.FieldType, field.Name, false);
                    if (vanilla == null)
                    {
                        Diag.Error(Codes.DefOfMismatch, $"[DefOf] {type.Name}.{field.Name}: no {field.FieldType.Name} named '{field.Name}' is declared by this mod or by the game. The game will log an error and leave the field null.", loc);
                        continue;
                    }
                    if (Env.TryGetVanillaPackage(vanilla, out var pkg) && pkg != null && mayRequire == null && !AvailablePackages(null).Contains(pkg))
                        Diag.Warning(Codes.DefOfMismatch, $"[DefOf] {type.Name}.{field.Name} is {Dlc.DisplayName(pkg)} content; add {(Dlc.CSharp(pkg).StartsWith("Dlc.") ? "[MayRequire" + Dlc.DisplayName(pkg) + "]" : "[MayRequire(\"" + pkg + "\")]")} to the field or RequiresDlc({Dlc.CSharp(pkg)}) to the ModManifest.", loc);
                }
            }
        }

        // ------------------------------------------------------------------ classification

        public RefInfo Classify(Def def)
        {
            if (_byRef.TryGetValue(def, out var md))
                return new RefInfo { Kind = RefKind.Mod, PackageId = md.Meta.MayRequire.Count == 1 ? md.Meta.MayRequire[0].ToLowerInvariant() : null };
            if (Env.TryGetVanillaPackage(def, out var pkg))
                return new RefInfo { Kind = RefKind.Vanilla, PackageId = pkg };
            var meta = DefMeta.TryGet(def);
            if (meta != null && meta.Origin == DefOrigin.Vanilla)
                return new RefInfo { Kind = RefKind.Vanilla, PackageId = meta.RequiredPackageId?.ToLowerInvariant() };
            if (meta != null && meta.Origin == DefOrigin.External)
                return new RefInfo { Kind = RefKind.External };
            return new RefInfo { Kind = RefKind.Unknown };
        }

        public ModDef FindModDef(Def def) => def != null && _byRef.TryGetValue(def, out var md) ? md : null;

        // ------------------------------------------------------------------ helpers

        public void ReportUserException(Exception ex, string what, string fallbackLocation, string code)
        {
            while ((ex is TargetInvocationException || ex is TypeInitializationException) && ex.InnerException != null)
                ex = ex.InnerException;
            var location = UserFrameLocation(ex) ?? fallbackLocation;
            Diag.Error(code, $"{what}: {ex.GetType().Name}: {ex.Message}", location);
            Diag.Info(code, ex.ToString(), location);
        }

        private string UserFrameLocation(Exception ex)
        {
            try
            {
                var trace = new StackTrace(ex, true);
                foreach (var frame in trace.GetFrames() ?? Array.Empty<StackFrame>())
                {
                    var file = frame.GetFileName();
                    if (file == null || frame.GetMethod()?.Module.Assembly != _o.DevAssembly)
                        continue;
                    return $"{file}({frame.GetFileLineNumber()},{Math.Max(1, frame.GetFileColumnNumber())})";
                }
            }
            catch (Exception) { }
            return null;
        }
    }
}
