using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml;
using RimWorld;
using Verse;

namespace RimSdk.Engine
{
    /// <summary>
    /// Runs RimWorld's own content pipeline without a window: discovers the official content, loads and
    /// patches its XML, resolves inheritance, deserializes every vanilla def and cross references them.
    /// Follows the order of the game's PlayDataLoader.DoPlayLoad and LoadedModManager.LoadAllActiveMods.
    /// The result powers <see cref="Vanilla"/> references, <c>Derive()</c> and verification of the mod's
    /// generated XML with the game's real loader.
    /// </summary>
    internal sealed class GameEnvironment : IBuildHost
    {
        private const BindingFlags AnyStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        /// <summary>Troubleshooting aid (docs/Diagnostics.md): print what the headless game activated and logged.</summary>
        private static readonly bool Debug = Environment.GetEnvironmentVariable("RIMSDK_DEBUG") == "1";

        private readonly Dictionary<string, List<XmlNode>> _namedNodes = new Dictionary<string, List<XmlNode>>(StringComparer.Ordinal);
        private readonly Dictionary<XmlNode, PackageRequirement> _nodeRequires = new Dictionary<XmlNode, PackageRequirement>();
        private readonly Dictionary<Def, PackageRequirement> _vanillaDefs = new Dictionary<Def, PackageRequirement>(ReferenceComparer<Def>.Instance);
        private readonly Diagnostics _diag;

        public GameEnvironment(Diagnostics diag)
        {
            _diag = diag;
        }

        public bool Available { get; private set; }

        /// <summary>Folder to use as the game's "Mods" folder (default: an empty one). Used by <c>rimsdk check</c>.</summary>
        public string ModsFolder { get; set; }

        /// <summary>
        /// Run the rest of the game's startup too: ResolveReferences on every def, icons and other graphics.
        /// Off for builds, where vanilla defs should stay as their XML describes them. On for <c>rimsdk check</c>.
        /// </summary>
        public bool FullStartup { get; set; }

        /// <summary>Package ids of non-official mods to activate (after the official content).</summary>
        public List<string> ExtraActiveMods { get; } = new List<string>();
        public string GameVersion { get; private set; }
        /// <summary>Major.minor of the game, e.g. "1.7".</summary>
        public string GameMajorMinor { get; private set; }
        /// <summary>Lower-case package ids of the official content that was loaded.</summary>
        public List<string> LoadedPackages { get; } = new List<string>();
        /// <summary>The unified vanilla XML after vanilla patches, before inheritance/deserialization. Used to test mod patches.</summary>
        public XmlDocument VanillaXml { get; private set; }
        /// <summary>Everything the game logged while starting up and loading content.</summary>
        public List<LogMessage> LoadLog { get; private set; } = new List<LogMessage>();

        public static string ReadGameVersion(string gameRoot)
        {
            var file = Path.Combine(gameRoot, "Version.txt");
            return File.Exists(file) ? File.ReadAllText(file).Trim() : null;
        }

        public static string MajorMinor(string version)
        {
            if (string.IsNullOrEmpty(version))
                return null;
            var parts = version.Split(' ')[0].Split('.');
            return parts.Length >= 2 ? parts[0] + "." + parts[1] : null;
        }

        // ------------------------------------------------------------------ initialization

        public void Initialize(string gameRoot, string workDir)
        {
            GameVersion = ReadGameVersion(gameRoot);
            GameMajorMinor = MajorMinor(GameVersion) ?? VersionControl.CurrentMajor + "." + VersionControl.CurrentMinor;
            try
            {
                Boot(gameRoot, workDir);
                LoadVanilla();
                Available = true;
            }
            catch (Exception ex)
            {
                _diag.Error(Codes.Environment,
                    $"Could not start RimWorld {GameVersion} without a window, which every build needs. This RimSdk may not support that game version yet. " +
                    $"Reason: {ex.GetBaseException().Message} (more with -p:RimSdkVerbose=true)");
                _diag.Info(Codes.Environment, ex.ToString());
                foreach (var m in Log.Messages)
                    _diag.Info(Codes.Environment, $"Logged by the game before that: {m.type}: {m.text}");
            }
        }

        private static void SetStatic(Type type, string field, object value)
        {
            var f = type.GetField(field, AnyStatic) ?? throw new MissingFieldException(type.FullName, field);
            f.SetValue(null, value);
        }

        private void Boot(string gameRoot, string workDir)
        {
            var saveData = Path.Combine(workDir, "SaveData");
            var emptyMods = ModsFolder ?? Path.Combine(workDir, "Mods");
            // The engine's texture cache is only finished on a clean exit of the game, so don't reuse one.
            var textureCache = Path.Combine(saveData, "TextureCache");
            if (Directory.Exists(textureCache))
                Directory.Delete(textureCache, true);
            Directory.CreateDirectory(Path.Combine(saveData, "Config"));
            Directory.CreateDirectory(emptyMods);

            // Set before any game code runs: the game creates these folders when it can't find them, and it must
            // never write to the real installation or the player's own save folder.
            SetStatic(typeof(GenFilePaths), "saveDataPath", saveData);
            SetStatic(typeof(GenFilePaths), "modsFolderPath", emptyMods);
            SetStatic(typeof(GenFilePaths), "officialModsFolderPath", Path.Combine(gameRoot, "Data"));
            HeadlessRuntime.Start(gameRoot, saveData, workDir);
            SetStatic(typeof(Prefs), "data", new PrefsData { langFolderName = LanguageDatabase.DefaultLangFolderName });
            ResetLog();

            // Activate Core + every installed expansion.
            var official = new List<string>();
            foreach (var dir in Directory.GetDirectories(Path.Combine(gameRoot, "Data")))
            {
                var about = Path.Combine(dir, "About", "About.xml");
                if (!File.Exists(about))
                    continue;
                var doc = new XmlDocument();
                doc.Load(about);
                var id = doc.DocumentElement?["packageId"]?.InnerText?.Trim().ToLowerInvariant();
                if (!string.IsNullOrEmpty(id))
                    official.Add(id);
            }
            official = official.OrderBy(p => { int i = Array.IndexOf(ModContentPack.ProductPackageIDs, p); return i < 0 ? int.MaxValue : i; }).ToList();
            var config = new XmlDocument();
            var root = config.AppendChild(config.CreateElement("ModsConfigData"));
            root.AppendChild(config.CreateElement("version")).InnerText = GameVersion ?? "";
            var active = root.AppendChild(config.CreateElement("activeMods"));
            var known = root.AppendChild(config.CreateElement("knownExpansions"));
            foreach (var id in official)
            {
                active.AppendChild(config.CreateElement("li")).InnerText = id;
                if (id != "ludeon.rimworld")
                    known.AppendChild(config.CreateElement("li")).InnerText = id;
            }
            foreach (var id in ExtraActiveMods)
                active.AppendChild(config.CreateElement("li")).InnerText = id.ToLowerInvariant();
            config.Save(Path.Combine(saveData, "Config", "ModsConfig.xml"));

            ModLister.EnsureInit();
            LoadedModManager.InitializeMods();
            if (Debug)
            {
                Console.WriteLine($"[rimsdk debug] installed: {string.Join(", ", ModLister.AllInstalledMods.Select(m => m.PackageId + (m.Active ? " (active)" : "")))}");
                Console.WriteLine($"[rimsdk debug] running: {string.Join(", ", LoadedModManager.RunningMods.Select(m => m.PackageId))}");
            }
            foreach (var mod in LoadedModManager.RunningMods)
                LoadedPackages.Add(mod.PackageId.ToLowerInvariant());
        }

        private void LoadVanilla()
        {
            // While the game loads, work queued with ExecuteWhenFinished (graphics lookups mostly) waits until every
            // def exists. Without its loading screen it would run at once, so hold it back the same way. It relies on
            // ResolveReferences, so without FullStartup it stays queued and never runs.
            SetStatic(typeof(LongEventHandler), "executingToExecuteWhenFinished", true);

            ShaderDefRegistry.RegisterShaderDirectories();
            Waylith.Rendering.Texture2D.BeginDeferredLoading();
            foreach (var mod in LoadedModManager.RunningMods)
            {
                if (FullStartup)
                    typeof(ModContentPack).GetMethod("ReloadContentInt", AnyInstance).Invoke(mod, new object[] { false });
                else
                    mod.GetContentHolder<UnityEngine.Texture2D>().ReloadAll();
                // Non-official mods (rimsdk check): Class="..." attributes and custom patch operations need their code.
                if (!mod.IsOfficialMod)
                    mod.assemblies.ReloadAll();
            }
            GenTypes.ClearCache();

            var xmls = LoadedModManager.LoadModXML();
            var assetLookup = new Dictionary<XmlNode, LoadableXmlAsset>();
            var doc = LoadedModManager.CombineIntoUnifiedXML(xmls, assetLookup);
            LoadedModManager.ApplyPatches(doc, assetLookup);
            VanillaXml = (XmlDocument)doc.CloneNode(true);

            var requiresByName = new Dictionary<(string Element, string DefName), PackageRequirement>();
            foreach (XmlNode node in doc.DocumentElement.ChildNodes)
            {
                if (!(node is XmlElement el))
                    continue;
                var requires = PackageRequirement.OfNode(assetLookup.TryGetValue(node, out var asset) ? asset?.mod?.PackageId : null, el);
                _nodeRequires[node] = requires;
                if (el["defName"] is { } defName)
                    requiresByName[(el.Name, defName.InnerText.Trim())] = requires;
                var name = el.GetAttribute("Name");
                if (!string.IsNullOrEmpty(name))
                {
                    if (!_namedNodes.TryGetValue(name, out var list))
                        _namedNodes[name] = list = new List<XmlNode>();
                    list.Add(node);
                }
            }

            LoadedModManager.ParseAndProcessXML(doc, assetLookup);
            LanguageDatabase.InitAllMetadata();
            foreach (var defType in typeof(Def).AllSubclasses())
                GenGeneric.InvokeStaticMethodOnGenericType(typeof(DefDatabase<>), defType, "AddAllInMods");
            DirectXmlCrossRefLoader.ResolveAllWantedCrossReferences(FailMode.Silent);
            DefOfHelper.RebindAllDefOfs(earlyTryMode: true);
            ColoredText.ResetStaticData();
            // Meat, corpses, blueprints, techprints, ...: defs that exist in the game but in no XML file.
            DefGenerator.GenerateImpliedDefs_PreResolve();
            DirectXmlCrossRefLoader.ResolveAllWantedCrossReferences(FailMode.LogErrors);
            DirectXmlCrossRefLoader.Clear();
            DefOfHelper.RebindAllDefOfs(earlyTryMode: false);
            if (FullStartup)
                FinishStartup();
            else
                ShaderDefRegistry.RegisterAll();

            foreach (var defType in typeof(Def).AllSubclasses())
            {
                foreach (var def in GenDefDatabase.GetAllDefsInDatabaseForDef(defType))
                {
                    // Implied defs can lack a content pack; those are made from Core's rules.
                    if (def.modContentPack == null || def.modContentPack.IsOfficialMod)
                        _vanillaDefs[def] = requiresByName.TryGetValue((XmlTypeInfo.XmlTypeName(def.GetType()), def.defName), out var requires)
                            ? requires : new PackageRequirement(new[] { def.modContentPack?.PackageId }, null);
                }
            }
            LoadLog = Log.Messages.ToList();
            ResetLog();
            if (Debug)
                foreach (var m in LoadLog)
                    Console.WriteLine($"[rimsdk debug] {m.type}: {m.text}");
        }

        private static void FinishStartup()
        {
            void PlayDataLoaderStep(string name) =>
                (typeof(PlayDataLoader).GetMethod(name, AnyStatic) ?? throw new MissingMethodException(nameof(PlayDataLoader), name)).Invoke(null, null);
            void ResolveAll(Type defType) =>
                GenGeneric.InvokeStaticMethodOnGenericType(typeof(DefDatabase<>), defType, "ResolveAllReferences", true, false);

            PlayDataLoaderStep("ResetStaticDataPre");
            var first = new[] { typeof(ThingCategoryDef), typeof(RecipeDef) };
            foreach (var defType in first.Concat(typeof(Def).AllSubclasses().Except(first).Where(t => t != typeof(ThingDef))).Append(typeof(ThingDef)))
                ResolveAll(defType);
            ShaderDefRegistry.RegisterAll();
            DefGenerator.GenerateImpliedDefs_PostResolve();
            PlayDataLoaderStep("ResetStaticDataPost");

            SetStatic(typeof(LongEventHandler), "executingToExecuteWhenFinished", false);
            LongEventHandler.ForceExecuteToExecuteWhenFinished();
        }

        // ------------------------------------------------------------------ queries

        /// <summary>Whether this object is a def loaded from official content, and what it needs to exist.</summary>
        public bool TryGetVanilla(Def def, out PackageRequirement requires) => _vanillaDefs.TryGetValue(def, out requires);

        public bool HasNamedNode(string name) => _namedNodes.ContainsKey(name);

        /// <summary>Whether the game or the mod being built has a texture at this path, or a folder of textures.</summary>
        public bool HasTexture(string path) =>
            ContentFinder<UnityEngine.Texture2D>.Get(path, reportFailure: false) != null || ContentFinder<UnityEngine.Texture2D>.GetAllInFolder(path).Any();

        public Def ResolveVanilla(Type defType, string defName, string requiredPackageId)
        {
            var def = GenDefDatabase.GetDefSilentFail(defType, defName, false);
            if (def != null && defType.IsInstanceOfType(def))
                return def;
            var stub = (Def)typeof(DefRefs).GetMethod(nameof(DefRefs.Stub), AnyStatic).MakeGenericMethod(defType)
                .Invoke(null, new object[] { defName, DefOrigin.Vanilla, requiredPackageId });
            return stub;
        }

        public Def Derive(Type defType, string parentName, string parentPackageId)
        {
            if (!_namedNodes.TryGetValue(parentName, out var nodes))
            {
                // Unknown parent (another mod's): start from defaults.
                var def = (Def)Activator.CreateInstance(defType, true);
                var m = DefMeta.Of(def);
                m.ParentName = parentName;
                m.ParentRequires = PackageRequirement.Parse(parentPackageId);
                return def;
            }

            // The last registered node with that name wins (expansions load after Core).
            var original = nodes[nodes.Count - 1];
            var resolved = XmlInheritance.GetResolvedNodeFor(original);
            var nodeType = GenTypes.GetTypeInAnyAssembly(resolved.Name);
            if (nodeType == null || !defType.IsAssignableFrom(nodeType))
                throw new InvalidOperationException($"Parent '{parentName}' is a <{resolved.Name}> node and cannot be used for a {defType.Name}.");

            var u = ParseDetached(resolved, parentName);
            var p = ParseDetached(resolved, parentName);
            u.defName = Def.DefaultDefName;
            var meta = DefMeta.Of(u);
            meta.ParentName = parentName;
            meta.ParentRequires = _nodeRequires[original];
            meta.ParentBaseline = p;
            meta.ParentNode = resolved;
            return u;
        }

        private Def ParseDetached(XmlNode resolved, string parentName)
        {
            var doc = new XmlDocument();
            var node = (XmlElement)doc.ImportNode(resolved, true);
            doc.AppendChild(doc.CreateElement("Defs")).AppendChild(node);
            node.RemoveAttribute("Name");
            node.RemoveAttribute("ParentName");
            node.RemoveAttribute("Abstract");
            Def def = null;
            var log = Capture(() =>
            {
                // Without the def's own PostLoad: that only fills in runtime defaults (e.g. a default shader),
                // which would otherwise look like parent values to the diff.
                var type = GenTypes.GetTypeInAnyAssembly(node.Name);
                def = (Def)DirectXmlToObject.GetObjectFromXmlMethod(type)(node, false);
                DirectXmlCrossRefLoader.ResolveAllWantedCrossReferences(FailMode.LogErrors);
                DirectXmlCrossRefLoader.Clear();
            });
            foreach (var m in log.Where(m => m.type == LogMessageType.Error))
                _diag.Info(Codes.Environment, $"While loading parent '{parentName}': {FirstLine(m.text)}");
            if (def == null)
                throw new InvalidOperationException($"The game could not load parent '{parentName}'.");
            return def;
        }

        // ------------------------------------------------------------------ mod verification support

        /// <summary>The mod being built, as the game sees it. Set by <see cref="RegisterMod"/>.</summary>
        public ModContentPack ModPack { get; private set; }

        /// <summary>
        /// Adds the mod being built to the running mods: its types become resolvable by name
        /// (Class="MyMod.CompFoo") and its textures and shaders can be found. Returns what the game logged.
        /// </summary>
        public List<LogMessage> RegisterMod(Assembly assembly, string packageId, string projectDir) => Capture(() =>
        {
            packageId ??= "rimsdk.mod";
            ModPack = new ModContentPack(new DirectoryInfo(projectDir), packageId, packageId, LoadedPackages.Count, packageId, official: false)
            {
                // The project's content folders are at its root, whatever version folders it also has.
                foldersToLoadDescendingOrder = new List<string> { projectDir },
            };
            ModPack.assemblies.loadedAssemblies.Add(assembly);
            ((IList)typeof(LoadedModManager).GetField("runningMods", AnyStatic).GetValue(null)).Add(ModPack);
            GenTypes.ClearCache();
            ModPack.GetContentHolder<UnityEngine.Texture2D>().ReloadAll();
            ShaderDefRegistry.RegisterShaderDirectories();
        });

        /// <summary>Runs <paramref name="action"/> and returns everything the game logged meanwhile.</summary>
        public List<LogMessage> Capture(Action action)
        {
            ResetLog();
            action();
            var messages = Log.Messages.ToList();
            ResetLog();
            return messages;
        }

        private static void ResetLog()
        {
            var queueField = typeof(Log).GetField("messageQueue", AnyStatic);
            var queue = (LogMessageQueue)queueField.GetValue(null);
            queue.maxMessages = int.MaxValue;
            var messages = typeof(LogMessageQueue).GetField("messages", AnyInstance).GetValue(queue);
            messages.GetType().GetMethod("Clear").Invoke(messages, null);
            typeof(LogMessageQueue).GetField("lastMessage", AnyInstance).SetValue(queue, null);
            SetStatic(typeof(Log), "messageCount", 0);
            SetStatic(typeof(Log), "reachedMaxMessagesLimit", false);
        }

        /// <summary>A logged exception's messages, including those of inner exceptions, on one line.</summary>
        public static string WithoutStackTrace(string text) => string.Join(" | ", (text ?? "").Split('\n').Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith("at ", StringComparison.Ordinal) && !l.StartsWith("---", StringComparison.Ordinal)).Distinct().Take(6));

        public static string FirstLine(string text)
        {
            if (text == null)
                return "";
            int i = text.IndexOf('\n');
            return (i < 0 ? text : text.Substring(0, i)).Trim();
        }
    }
}
