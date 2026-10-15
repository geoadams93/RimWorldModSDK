using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Threading;
using System.Xml;
using RimWorld;
using Verse;

namespace RimSdk.Engine
{
    /// <summary>
    /// Runs RimWorld's own content pipeline without Unity: discovers the official content, loads and
    /// patches its XML, resolves inheritance, deserializes every vanilla def and cross references them.
    /// The result powers <see cref="Vanilla"/> references, <c>Derive()</c> and verification of the mod's
    /// generated XML with the game's real loader.
    /// </summary>
    internal sealed class GameEnvironment : IBuildHost
    {
        private const BindingFlags AnyStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private readonly Dictionary<string, List<XmlNode>> _namedNodes = new Dictionary<string, List<XmlNode>>(StringComparer.Ordinal);
        private readonly Dictionary<XmlNode, string> _nodePackage = new Dictionary<XmlNode, string>();
        private readonly Dictionary<Def, string> _vanillaDefs = new Dictionary<Def, string>(ReferenceComparer<Def>.Instance);
        private readonly Diagnostics _diag;

        public GameEnvironment(Diagnostics diag)
        {
            _diag = diag;
        }

        public bool Available { get; private set; }

        /// <summary>Folder to use as the game's "Mods" folder (default: an empty one). Used by <c>rimsdk check</c>.</summary>
        public string ModsFolder { get; set; }

        /// <summary>Package ids of non-official mods to activate (after the official content).</summary>
        public List<string> ExtraActiveMods { get; } = new List<string>();
        public string GameVersion { get; private set; }
        /// <summary>Major.minor of the game, e.g. "1.6".</summary>
        public string GameMajorMinor { get; private set; }
        /// <summary>Lower-case package ids of the official content that was loaded.</summary>
        public List<string> LoadedPackages { get; } = new List<string>();
        /// <summary>The unified vanilla XML after vanilla patches, before inheritance/deserialization. Used to test mod patches.</summary>
        public XmlDocument VanillaXml { get; private set; }
        /// <summary>Every texture path referenced by vanilla defs (used to tell vanilla textures from typos).</summary>
        public HashSet<string> VanillaTexturePaths { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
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
                _diag.Warning(Codes.Environment,
                    "Could not start the headless game environment; vanilla parents cannot be loaded and the generated XML is not verified with the game's loader. " +
                    "Reason: " + ex.GetBaseException().Message);
                _diag.Info(Codes.Environment, ex.ToString());
            }
        }

        private static void SetStatic(Type type, string field, object value)
        {
            var f = type.GetField(field, AnyStatic) ?? throw new MissingFieldException(type.FullName, field);
            f.SetValue(null, value);
        }

        private void Boot(string gameRoot, string workDir)
        {
            var dataPath = new[] { "RimWorldWin64_Data", "RimWorldLinux_Data", "RimWorldMac.app/Contents/Resources/Data" }
                .Select(d => Path.Combine(gameRoot, d)).FirstOrDefault(Directory.Exists) ?? Path.Combine(gameRoot, "RimWorldWin64_Data");
            var saveData = Path.Combine(workDir, "SaveData");
            var emptyMods = ModsFolder ?? Path.Combine(workDir, "Mods");
            Directory.CreateDirectory(Path.Combine(saveData, "Config"));
            Directory.CreateDirectory(emptyMods);

            SetStatic(typeof(UnityData), "dataPath", dataPath);
            SetStatic(typeof(UnityData), "persistentDataPath", saveData);
            SetStatic(typeof(UnityData), "isEditor", false);
            SetStatic(typeof(UnityData), "platform", UnityEngine.RuntimePlatform.WindowsPlayer);
            SetStatic(typeof(UnityData), "mainThreadId", Thread.CurrentThread.ManagedThreadId);
            SetStatic(typeof(UnityData), "initialized", true);
            SetStatic(typeof(GenFilePaths), "saveDataPath", saveData);
            // Point the "Mods" folder at an empty directory: only official content is loaded.
            SetStatic(typeof(GenFilePaths), "modsFolderPath", emptyMods);
            SetStatic(typeof(GenFilePaths), "officialModsFolderPath", Path.Combine(gameRoot, "Data"));
            SetStatic(typeof(Prefs), "data", new PrefsData());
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
            string[] order = { "ludeon.rimworld", "ludeon.rimworld.royalty", "ludeon.rimworld.ideology", "ludeon.rimworld.biotech", "ludeon.rimworld.anomaly", "ludeon.rimworld.odyssey" };
            official = official.OrderBy(p => { int i = Array.IndexOf(order, p); return i < 0 ? 100 : i; }).ToList();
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
            if (Environment.GetEnvironmentVariable("RIMSDK_DEBUG") == "1")
            {
                // Troubleshooting aid (docs/Diagnostics.md): what the headless game found and activated.
                Console.WriteLine($"[rimsdk debug] installed: {string.Join(", ", ModLister.AllInstalledMods.Select(m => m.PackageId + (m.Active ? " (active)" : "")))}");
                Console.WriteLine($"[rimsdk debug] running: {string.Join(", ", LoadedModManager.RunningMods.Select(m => m.PackageId))}");
                foreach (var m in Log.Messages)
                    Console.WriteLine($"[rimsdk debug] {m.type}: {FirstLine(m.text)}");
            }
            foreach (var mod in LoadedModManager.RunningMods)
                LoadedPackages.Add(mod.PackageId.ToLowerInvariant());
        }

        private void LoadVanilla()
        {
            // Non-official mods (rimsdk check): load their assemblies like the game does, so Class="..."
            // attributes and custom patch operations resolve.
            foreach (var mod in LoadedModManager.RunningMods.Where(m => !m.IsOfficialMod))
                mod.assemblies.ReloadAll();
            GenTypes.ClearCache();
            var xmls = LoadedModManager.LoadModXML();
            var assetLookup = new Dictionary<XmlNode, LoadableXmlAsset>();
            var doc = LoadedModManager.CombineIntoUnifiedXML(xmls, assetLookup);
            LoadedModManager.ApplyPatches(doc, assetLookup);
            VanillaXml = (XmlDocument)doc.CloneNode(true);

            foreach (XmlNode node in doc.DocumentElement.ChildNodes)
            {
                if (!(node is XmlElement el))
                    continue;
                var package = assetLookup.TryGetValue(node, out var asset) ? asset?.mod?.PackageId?.ToLowerInvariant() : null;
                _nodePackage[node] = package;
                var name = el.GetAttribute("Name");
                if (!string.IsNullOrEmpty(name))
                {
                    if (!_namedNodes.TryGetValue(name, out var list))
                        _namedNodes[name] = list = new List<XmlNode>();
                    list.Add(node);
                }
                CollectTexturePaths(el);
            }

            LoadedModManager.ParseAndProcessXML(doc, assetLookup);
            foreach (var defType in typeof(Def).AllSubclasses())
                GenGeneric.InvokeStaticMethodOnGenericType(typeof(DefDatabase<>), defType, "AddAllInMods");
            DirectXmlCrossRefLoader.ResolveAllWantedCrossReferences(FailMode.Silent);
            DirectXmlCrossRefLoader.Clear();
            try { DefOfHelper.RebindAllDefOfs(earlyTryMode: true); }
            catch (Exception) { /* best effort; only used by game code invoked during verification */ }

            foreach (var mod in LoadedModManager.RunningMods.Where(m => m.IsOfficialMod))
            {
                var package = mod.PackageId.ToLowerInvariant();
                foreach (var def in mod.AllDefs)
                    _vanillaDefs[def] = package == "ludeon.rimworld" ? null : package;
            }
            LoadLog = Log.Messages.ToList();
            ResetLog();
        }

        private void CollectTexturePaths(XmlElement el)
        {
            foreach (XmlNode child in el.ChildNodes)
            {
                if (!(child is XmlElement c))
                    continue;
                if (c.Name.EndsWith("texPath", StringComparison.OrdinalIgnoreCase) || c.Name.EndsWith("IconPath", StringComparison.OrdinalIgnoreCase) || c.Name == "texture")
                {
                    if (c.ChildNodes.Count == 1 && c.FirstChild is XmlText)
                        VanillaTexturePaths.Add(c.InnerText.Trim());
                }
                CollectTexturePaths(c);
            }
        }

        // ------------------------------------------------------------------ queries

        /// <summary>Whether this object is a def loaded from official content; package is null for Core.</summary>
        public bool TryGetVanillaPackage(Def def, out string package) => _vanillaDefs.TryGetValue(def, out package);

        public bool HasNamedNode(string name) => _namedNodes.ContainsKey(name);

        public Def ResolveVanilla(Type defType, string defName, string requiredPackageId)
        {
            if (Available)
            {
                var def = GenDefDatabase.GetDefSilentFail(defType, defName, false);
                if (def != null && defType.IsInstanceOfType(def))
                    return def;
            }
            var stub = (Def)typeof(DefRefs).GetMethod(nameof(DefRefs.Stub), AnyStatic).MakeGenericMethod(defType)
                .Invoke(null, new object[] { defName, DefOrigin.Vanilla, requiredPackageId?.ToLowerInvariant() });
            return stub;
        }

        public Def Derive(Type defType, string parentName, string parentPackageId)
        {
            if (!Available || !_namedNodes.TryGetValue(parentName, out var nodes))
            {
                // Unknown parent (another mod's) or no game: start from defaults.
                var def = (Def)Activator.CreateInstance(defType, true);
                var m = DefMeta.Of(def);
                m.ParentName = parentName;
                m.ParentPackageId = parentPackageId?.ToLowerInvariant();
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
            meta.ParentPackageId = parentPackageId?.ToLowerInvariant() ?? (_nodePackage.TryGetValue(original, out var pkg) && pkg != "ludeon.rimworld" ? pkg : null);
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

        /// <summary>Makes the mod's types resolvable by name (Class="MyMod.CompFoo") through GenTypes.</summary>
        public void RegisterModAssembly(Assembly assembly, string packageId)
        {
            var pack = (ModContentPack)FormatterServices.GetUninitializedObject(typeof(ModContentPack));
            typeof(ModContentPack).GetField("packageIdInt", AnyInstance)?.SetValue(pack, packageId?.ToLowerInvariant() ?? "rimsdk.mod");
            typeof(ModContentPack).GetField("nameInt", AnyInstance)?.SetValue(pack, packageId ?? "mod");
            typeof(ModContentPack).GetField("defs", AnyInstance)?.SetValue(pack, new List<Def>());
            pack.assemblies = new ModAssemblyHandler(pack);
            pack.assemblies.loadedAssemblies.Add(assembly);
            var running = (IList)typeof(LoadedModManager).GetField("runningMods", AnyStatic).GetValue(null);
            running.Add(pack);
            GenTypes.ClearCache();
        }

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

        public static string FirstLine(string text)
        {
            if (text == null)
                return "";
            int i = text.IndexOf('\n');
            return (i < 0 ? text : text.Substring(0, i)).Trim();
        }
    }
}
