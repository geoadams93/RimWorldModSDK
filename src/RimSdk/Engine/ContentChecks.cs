using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml;
using Verse;

namespace RimSdk.Engine
{
    /// <summary>Checks that textures and translation keys used by the mod actually exist.</summary>
    internal sealed class ContentChecks
    {
        private static readonly string[] TextureExtensions = { ".png", ".jpg", ".jpeg", ".psd", ".dds" };

        private readonly ModBuilder _b;
        private readonly BuildOptions _o;
        private HashSet<string> _modTextures;
        private HashSet<string> _modTextureDirs;

        public ContentChecks(ModBuilder builder, BuildOptions options)
        {
            _b = builder;
            _o = options;
        }

        public void Run()
        {
            IndexTextures();
            foreach (var md in _b.Defs)
                CheckTextures(md);
            CheckTranslationKeys();
        }

        // ------------------------------------------------------------------ textures

        private void IndexTextures()
        {
            _modTextures = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _modTextureDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var root = Path.Combine(_o.ProjectDir, "Textures");
            if (!Directory.Exists(root))
                return;
            foreach (var file in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
            {
                if (!TextureExtensions.Contains(Path.GetExtension(file).ToLowerInvariant()))
                    continue;
                var rel = file.Substring(root.Length + 1).Replace('\\', '/');
                rel = rel.Substring(0, rel.Length - Path.GetExtension(rel).Length);
                _modTextures.Add(rel);
                for (var dir = Path.GetDirectoryName(rel)?.Replace('\\', '/'); !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir)?.Replace('\\', '/'))
                    _modTextureDirs.Add(dir);
            }
        }

        private void CheckTextures(ModDef md)
        {
            var visited = new HashSet<object>(ReferenceComparer<object>.Instance);
            Walk(md.Def, md, visited, md.Def.GetType().Name, depth: 0);
        }

        private void Walk(object obj, ModDef md, HashSet<object> visited, string path, int depth)
        {
            if (obj == null || depth > 12 || !visited.Add(obj))
                return;
            if (obj is GraphicData gd && !string.IsNullOrEmpty(gd.texPath))
                CheckTexture(gd.texPath, gd.graphicClass, md, path + ".texPath");
            foreach (var f in XmlTypeInfo.LoadableFields(obj.GetType()))
            {
                var v = f.GetValue(obj);
                if (v == null || (v is Def && depth > 0))
                    continue;
                if (v is string s)
                {
                    if (s.Length > 0 && IsTexturePathField(f) && !(obj is GraphicData && f.Name == "texPath"))
                        CheckTexture(s, null, md, path + "." + f.Name);
                    continue;
                }
                if (v is IList list)
                {
                    for (int i = 0; i < list.Count; i++)
                        if (list[i] != null && !(list[i] is Def) && !list[i].GetType().IsPrimitive && !(list[i] is string))
                            Walk(list[i], md, visited, $"{path}.{f.Name}[{i}]", depth + 1);
                    continue;
                }
                if (!f.FieldType.IsPrimitive && !f.FieldType.IsEnum && f.FieldType.IsClass && !(v is Type) && !(v is Def))
                    Walk(v, md, visited, path + "." + f.Name, depth + 1);
            }
        }

        private static bool IsTexturePathField(FieldInfo f)
        {
            var n = f.Name;
            return n.EndsWith("TexPath", StringComparison.Ordinal) || n.EndsWith("IconPath", StringComparison.Ordinal)
                   || n == "texPath" || n == "iconPath" || n == "uiIconPath";
        }

        private void CheckTexture(string texPath, Type graphicClass, ModDef md, string where)
        {
            var p = texPath.Replace('\\', '/').Trim('/');
            if (_modTextures.Contains(p) || _modTextureDirs.Contains(p))
                return;
            if (_modTextures.Contains(p + "_north") || _modTextures.Contains(p + "_south") || _modTextures.Contains(p + "_east"))
                return;
            if (_b.Env.Available && _b.Env.VanillaTexturePaths.Contains(p))
                return;
            bool multi = graphicClass != null && graphicClass.Name.StartsWith("Graphic_Multi", StringComparison.Ordinal);
            bool folder = graphicClass != null && (graphicClass.Name.Contains("Random") || graphicClass.Name.Contains("Appearances") || graphicClass.Name.Contains("StackCount") || graphicClass.Name.Contains("Flicker") || graphicClass.Name.Contains("Cluster") || graphicClass.Name.Contains("Indexed"));
            var expected = multi ? $"Textures/{p}_north.png (+ _south, _east)" : folder ? $"a folder Textures/{p}/ with images" : $"Textures/{p}.png";
            _b.Diag.Warning(Codes.TextureMissing,
                $"{md.Subject}: {where} = \"{texPath}\" was not found. Expected {expected} in the mod project (it is also not a texture path used by vanilla defs).",
                md.Location);
        }

        // ------------------------------------------------------------------ translation keys

        private void CheckTranslationKeys()
        {
            var defined = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (_, _, strings) in _b.Translations)
                if (strings.Languages.TryGetValue(Translations.DefaultLanguage, out var english))
                    foreach (var e in english.Entries)
                        defined.Add(e.Key);
            LoadKeyedFolder(Path.Combine(_o.ProjectDir, "Languages", "English", "Keyed"), defined);
            if (_b.Env.Available)
                foreach (var dir in Directory.GetDirectories(Path.Combine(_o.GameRoot, "Data")))
                    LoadKeyedFolder(Path.Combine(dir, "Languages", "English", "Keyed"), defined);
            else
                return; // without the vanilla keys we'd report false positives

            var translateMethods = typeof(Translator).GetMethods(BindingFlags.Static | BindingFlags.Public)
                .Where(m => m.Name == nameof(Translator.Translate) || m.Name == nameof(Translator.TranslateSimple))
                .Concat(typeof(TranslatorFormattedStringExtensions).GetMethods(BindingFlags.Static | BindingFlags.Public).Where(m => m.Name == "Translate"))
                .ToList();

            Type[] types;
            try { types = _o.DevAssembly.GetTypes(); }
            catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t != null).ToArray(); }
            foreach (var type in types)
            {
                if (typeof(DefCollection).IsAssignableFrom(type) || typeof(PatchCollection).IsAssignableFrom(type) || typeof(TranslationCollection).IsAssignableFrom(type) || typeof(ModManifest).IsAssignableFrom(type))
                    continue;
                foreach (var method in type.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).Cast<MethodBase>()
                             .Concat(type.GetConstructors(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)))
                {
                    List<IlScanner.Instruction> il;
                    try { il = IlScanner.Decode(method); }
                    catch (Exception) { continue; }
                    for (int i = 0; i < il.Count; i++)
                    {
                        if (!(il[i].Operand is MethodInfo mi) || !translateMethods.Contains(mi.IsGenericMethod ? mi.GetGenericMethodDefinition() : mi))
                            continue;
                        // The key is the first argument: find the instruction that pushed it.
                        int keyIndex = IlScanner.FindArgumentSource(il, i, 0);
                        if (keyIndex < 0 || !(il[keyIndex].Operand is string key) || il[keyIndex].OpCode.Value != System.Reflection.Emit.OpCodes.Ldstr.Value)
                            continue;
                        if (!defined.Contains(key) && LooksLikeKey(key))
                            _b.Diag.Warning(Codes.MissingTranslation,
                                $"\"{key}\".Translate() in {type.Name}.{method.Name}: no English keyed string '{key}' is defined (add it to a TranslationCollection).",
                                _b.TypeLocation(type));
                    }
                }
            }
        }

        private static bool LooksLikeKey(string s) => s.Length > 0 && s.All(c => char.IsLetterOrDigit(c) || c == '_' || c == '.' || c == '-');

        private static void LoadKeyedFolder(string dir, HashSet<string> into)
        {
            if (!Directory.Exists(dir))
                return;
            foreach (var file in Directory.GetFiles(dir, "*.xml", SearchOption.AllDirectories))
            {
                try
                {
                    var doc = new XmlDocument();
                    doc.Load(file);
                    foreach (XmlNode n in doc.DocumentElement.ChildNodes)
                        if (n is XmlElement)
                            into.Add(n.Name);
                }
                catch (XmlException) { }
            }
        }
    }
}
