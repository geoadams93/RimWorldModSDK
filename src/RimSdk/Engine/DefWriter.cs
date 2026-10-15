using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Xml;
using System.Xml.Linq;
using Verse;

namespace RimSdk.Engine
{
    internal enum RefKind { Mod, Vanilla, External, Unknown }

    internal struct RefInfo
    {
        public RefKind Kind;
        /// <summary>Expansion/mod the referenced def requires (lower case), or null.</summary>
        public string PackageId;
    }

    internal interface IDefClassifier
    {
        RefInfo Classify(Def def);
    }

    /// <summary>
    /// Serializes game objects to def XML exactly as RimWorld's loader reads it back.
    /// Every value is written relative to a fresh instance of its type (what the loader starts from);
    /// defs derived from an XML parent are written as a merge-aware diff against the parent.
    /// </summary>
    internal sealed class DefWriter
    {
        private readonly Diagnostics _diag;
        private readonly IDefClassifier _classifier;
        private readonly Dictionary<Type, object> _fresh = new Dictionary<Type, object>();
        private readonly List<string> _path = new List<string>();
        private readonly HashSet<object> _writing = new HashSet<object>(ReferenceComparer<object>.Instance);
        private HashSet<string> _available = new HashSet<string>();
        private string _location;
        private string _subject;
        private int _silent;

        public DefWriter(Diagnostics diag, IDefClassifier classifier)
        {
            _diag = diag;
            _classifier = classifier;
        }

        /// <summary>
        /// Package ids (lower case) guaranteed to be active whenever the def being written is loaded.
        /// References to other expansions get MayRequire guards.
        /// </summary>
        public void BeginSubject(string subject, string location, IEnumerable<string> availablePackages)
        {
            _subject = subject;
            _location = location;
            _available = new HashSet<string>(availablePackages.Select(p => p.ToLowerInvariant()));
            _path.Clear();
        }

        // ------------------------------------------------------------------ defs

        /// <summary>The DefDatabase a def of this runtime type ends up in (and its XML element name).</summary>
        public static Type DatabaseType(Type t)
        {
            var gameAssembly = typeof(Def).Assembly;
            for (var x = t; x != null && x != typeof(Def); x = x.BaseType)
            {
                if (x.Assembly == gameAssembly)
                    return x;
            }
            return t; // a brand new def type declared by the mod
        }

        public XElement WriteDef(Def def, DefMeta meta)
        {
            var type = def.GetType();
            var dbType = DatabaseType(type);
            var el = new XElement(XmlTypeInfo.XmlTypeName(dbType));
            if (dbType != type)
                el.Add(new XAttribute("Class", XmlTypeInfo.XmlTypeName(type)));
            if (meta?.ParentName != null)
                el.Add(new XAttribute("ParentName", meta.ParentName));
            if (meta != null && meta.MayRequire.Count > 0)
                el.Add(new XAttribute("MayRequire", string.Join(",", meta.MayRequire)));
            if (meta != null && meta.MayRequireAnyOf.Count > 0)
                el.Add(new XAttribute("MayRequireAnyOf", string.Join(",", meta.MayRequireAnyOf)));

            if (meta?.ParentBaseline != null)
                MergeFields(el, def, meta.ParentBaseline, meta.ParentNode as XmlNode);
            else
                WriteFields(el, def, Fresh(type));
            return el;
        }

        // ------------------------------------------------------------------ plain (fresh-relative) writing

        private void WriteFields(XElement el, object obj, object fresh)
        {
            if (!obj.GetType().IsValueType && !_writing.Add(obj))
                return;
            try { WriteFieldsCore(el, obj, fresh); }
            finally { if (!obj.GetType().IsValueType) _writing.Remove(obj); }
        }

        private void WriteFieldsCore(XElement el, object obj, object fresh)
        {
            if (_path.Count > 40)
                throw new InvalidOperationException("object graph too deep at " + Path() + " (" + obj.GetType().FullName + ")");
            foreach (var f in XmlTypeInfo.LoadableFields(obj.GetType()))
            {
                var v = f.GetValue(obj);
                if (v != null && !(v is Def) && !v.GetType().IsValueType && _writing.Contains(v))
                    continue; // back reference to an enclosing object (runtime link such as BodyPartRecord.parent)
                var d = fresh == null ? null : f.GetValue(fresh);
                if (ValuesEqual(f.FieldType, v, d))
                    continue;
                _path.Add(f.Name);
                try { el.Add(WriteValue(f.Name, f.FieldType, v)); }
                finally { _path.RemoveAt(_path.Count - 1); }
            }
        }

        /// <summary>Writes a single field value as an element named <paramref name="name"/>.</summary>
        public XElement WriteValue(string name, Type declared, object value)
        {
            if (value == null)
                return XmlTypeInfo.IsDef(declared) ? new XElement(name) : new XElement(name, new XAttribute("IsNull", "True"));
            if (value is Def def)
                return DefRef(name, def, inList: false);

            var t = Nullable.GetUnderlyingType(declared) ?? declared;
            if (ValueText.IsScalar(t) && ValueText.IsScalar(value.GetType()))
            {
                var text = ValueText.TryFormat(value, declared, out var error);
                if (text == null)
                {
                    Error(Codes.Unserializable, $"cannot write {Path()}: {error}");
                    return new XElement(name);
                }
                return new XElement(name, text);
            }
            if (XmlTypeInfo.IsList(t))
                return ListElement(name, t.GetGenericArguments()[0], (IList)value);
            if (XmlTypeInfo.IsDictionary(t))
                return DictionaryElement(name, t, (IDictionary)value);

            var custom = XmlTypeInfo.CustomFormatOf(t);
            if (custom != null)
            {
                Error(Codes.Unserializable, $"cannot write {Path()}: {t.Name} has a custom XML format that can only be used as a list item");
                return new XElement(name);
            }
            if (!XmlTypeInfo.IsLoadableType(value.GetType()))
            {
                Error(Codes.Unserializable, $"cannot write {Path()}: values of type {value.GetType().FullName} cannot be expressed in XML");
                return new XElement(name);
            }
            return ObjectElement(name, t, value);
        }

        private XElement ObjectElement(string name, Type declared, object value)
        {
            var rt = value.GetType();
            var el = new XElement(name);
            if (rt != declared)
                el.Add(new XAttribute("Class", XmlTypeInfo.XmlTypeName(rt)));
            var fresh = Fresh(rt);
            if (fresh == null && !rt.IsValueType)
                Error(Codes.Unserializable, $"cannot write {Path()}: {rt.FullName} has no parameterless constructor, so the game cannot create it from XML");
            WriteFields(el, value, fresh);
            return el;
        }

        private XElement ListElement(string name, Type itemType, IList list)
        {
            var el = new XElement(name);
            var custom = XmlTypeInfo.CustomFormatOf(itemType);
            for (int i = 0; i < list.Count; i++)
            {
                _path.Add($"[{i}]");
                try { el.Add(ListItem(itemType, custom, list[i])); }
                finally { _path.RemoveAt(_path.Count - 1); }
            }
            return el;
        }

        private XElement ListItem(Type itemType, CustomFormat custom, object item)
        {
            if (item == null)
                return new XElement("li", new XAttribute("IsNull", "True"));
            if (item is Def d)
                return DefRef("li", d, inList: true);
            if (custom != null)
                return CustomItem(custom, item);
            return WriteValue("li", itemType, item);
        }

        private XElement DictionaryElement(string name, Type dictType, IDictionary dict)
        {
            var args = dictType.GetGenericArguments();
            var el = new XElement(name);
            int i = 0;
            foreach (DictionaryEntry entry in dict)
            {
                _path.Add($"[{i++}]");
                try { el.Add(new XElement("li", WriteValue("key", args[0], entry.Key), WriteValue("value", args[1], entry.Value))); }
                finally { _path.RemoveAt(_path.Count - 1); }
            }
            return el;
        }

        private XElement CustomItem(CustomFormat fmt, object item)
        {
            var rt = item.GetType();
            switch (fmt.Kind)
            {
                case CustomFormat.Kinds.DefHyperlink:
                {
                    var def = fmt.KeyField.GetValue(item) as Def;
                    if (def == null)
                    {
                        Error(Codes.Unserializable, $"cannot write {Path()}: hyperlink without a def");
                        return new XElement("li");
                    }
                    var el = DefRef(XmlTypeInfo.XmlTypeName(DatabaseType(def.GetType())), def, inList: true);
                    return el;
                }
                case CustomFormat.Kinds.ShaderParameter:
                {
                    var name = (string)fmt.KeyField.GetValue(item);
                    var v = (UnityEngine.Vector4)fmt.ValueField.GetValue(item);
                    var kind = rt.GetField("type", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(item)?.ToString();
                    var inv = System.Globalization.CultureInfo.InvariantCulture;
                    if (kind == "Texture")
                    {
                        Error(Codes.Unserializable, $"cannot write {Path()}: texture shader parameters can't be recreated from a loaded texture; write them as raw XML");
                        return new XElement("li");
                    }
                    var text = kind == "Float"
                        ? v.x.ToString("R", inv)
                        : $"({v.x.ToString("R", inv)}, {v.y.ToString("R", inv)}, {v.z.ToString("R", inv)}, {v.w.ToString("R", inv)})";
                    var sp = NamedElement(name, rt);
                    sp.Add(text);
                    return sp;
                }
                case CustomFormat.Kinds.NamedSlateRef:
                {
                    var name = (string)fmt.KeyField.GetValue(item);
                    var text = (fmt.ValueField.GetValue(item) as RimWorld.QuestGen.ISlateRef)?.SlateRef ?? "";
                    var el = NamedElement(name, rt);
                    if (text.TrimStart().StartsWith("<", StringComparison.Ordinal))
                    {
                        try { el.Add(XElement.Parse("<x>" + text + "</x>").Nodes()); return el; }
                        catch (XmlException) { }
                    }
                    el.Add(ValueText.EscapeString(text));
                    return el;
                }
                case CustomFormat.Kinds.KeyValue:
                case CustomFormat.Kinds.ParseElements:
                {
                    var key = fmt.KeyField.GetValue(item);
                    if (key == null)
                    {
                        Error(Codes.Unserializable, $"cannot write {Path()}: {rt.Name}.{fmt.KeyField.Name} must be set");
                        return new XElement("li");
                    }
                    string keyText = key is Def kd ? kd.defName : ValueText.TryFormat(key, fmt.KeyField.FieldType, out _);
                    var el = NamedElement(keyText, rt);
                    if (key is Def keyDef)
                        AddRefGuards(el, keyDef, inList: true);

                    var fresh = Fresh(rt);
                    var changed = XmlTypeInfo.LoadableFields(rt)
                        .Where(f => f != fmt.KeyField && !ValuesEqual(f.FieldType, f.GetValue(item), fresh == null ? null : f.GetValue(fresh)))
                        .ToList();

                    if (fmt.Kind == CustomFormat.Kinds.KeyValue)
                    {
                        if (fmt.ValueField != null)
                            el.Add(ScalarText(fmt.ValueField, fmt.ValueField.GetValue(item)));
                        foreach (var f in changed.Where(f => f != fmt.ValueField))
                        {
                            if (f.Name == "required" && f.FieldType == typeof(bool))
                                el.Add(new XAttribute("Required", (bool)f.GetValue(item) ? "true" : "false"));
                            else
                                Error(Codes.Unserializable, $"cannot write {Path()}: {rt.Name} is written as <{keyText}>value</{keyText}>, so only {fmt.KeyField.Name} and {fmt.ValueField?.Name ?? "nothing else"} can be set; {f.Name} was changed");
                        }
                        return el;
                    }

                    // ParseElements
                    if (changed.Count == 0 && fmt.ValueField != null)
                    {
                        el.Add(ScalarText(fmt.ValueField, fmt.ValueField.GetValue(item))); // explicit, like vanilla: <Steel>1</Steel>
                        return el;
                    }
                    if (changed.Count == 0)
                        return el;
                    if (changed.Count == 1 && changed[0] == fmt.ValueField)
                    {
                        el.Add(ScalarText(fmt.ValueField, fmt.ValueField.GetValue(item)));
                        return el;
                    }
                    foreach (var f in changed)
                    {
                        var v = f.GetValue(item);
                        _path.Add(f.Name);
                        try
                        {
                            if (v is Def vd)
                                el.Add(DefRef(f.Name, vd, inList: false));
                            else if (v is IList l && !XmlTypeInfo.IsDef(f.FieldType.GetGenericArguments().FirstOrDefault() ?? typeof(object)))
                                el.Add(new XElement(f.Name, l.Cast<object>().Select(x => new XElement("li", ValueText.TryFormat(x, x.GetType(), out _)))));
                            else if (v != null && ValueText.IsScalar(f.FieldType))
                                el.Add(new XElement(f.Name, ScalarText(f, v)));
                            else
                                Error(Codes.Unserializable, $"cannot write {Path()}: {rt.Name}'s XML format cannot express this field");
                        }
                        finally { _path.RemoveAt(_path.Count - 1); }
                    }
                    return el;
                }
                default:
                    Error(Codes.Unserializable, $"cannot write {Path()}: {fmt.Reason}");
                    return new XElement("li");
            }
        }

        /// <summary>An element named after data (a defName, a shader property...); reports names XML can't hold.</summary>
        private XElement NamedElement(string name, Type owner)
        {
            if (string.IsNullOrEmpty(name))
            {
                Error(Codes.Unserializable, $"cannot write {Path()}: {owner.Name} needs a name/key, which is not set");
                return new XElement("li");
            }
            try { return new XElement(name); }
            catch (XmlException)
            {
                Error(Codes.Unserializable, $"cannot write {Path()}: '{name}' is not a valid XML element name, which {owner.Name} requires");
                return new XElement("li");
            }
        }

        private string ScalarText(FieldInfo f, object value)
        {
            if (value is Def d)
                return d.defName;
            var text = ValueText.TryFormat(value, f.FieldType, out var error);
            if (text == null)
            {
                Error(Codes.Unserializable, $"cannot write {Path()}.{f.Name}: {error}");
                return "";
            }
            return text;
        }

        // ------------------------------------------------------------------ def references

        private XElement DefRef(string name, Def def, bool inList)
        {
            if (string.IsNullOrEmpty(def.defName) || def.defName == Def.DefaultDefName)
                Error(Codes.UnregisteredDef, $"{Path()} references a {def.GetType().Name} without a defName");
            var el = new XElement(name, def.defName);
            AddRefGuards(el, def, inList);
            return el;
        }

        private void AddRefGuards(XElement el, Def def, bool inList)
        {
            var info = _classifier.Classify(def);
            switch (info.Kind)
            {
                case RefKind.Unknown:
                    Error(Codes.UnregisteredDef,
                        $"{Path()} references {def.GetType().Name} '{def.defName}', which is neither declared in a DefCollection nor a vanilla def. " +
                        "Declare it as a static field of a DefCollection (or return it from GenerateDefs), or use DefRefs.Named<T>(\"...\") for defs owned by other mods.");
                    break;
                case RefKind.Vanilla:
                case RefKind.Mod:
                    if (info.PackageId != null && !_available.Contains(info.PackageId))
                    {
                        el.SetAttributeValue("MayRequire", info.PackageId);
                        if (!inList)
                            Warning(Codes.ExpansionContent,
                                $"{Path()} references '{def.defName}' which requires {Dlc.DisplayName(info.PackageId)}; it will be null when {Dlc.DisplayName(info.PackageId)} is not active. " +
                                $"Add RequiresDlc({Dlc.CSharp(info.PackageId)}) to your ModManifest, or call .MayRequire({Dlc.CSharp(info.PackageId)}) on this def, to make the dependency explicit.");
                    }
                    break;
            }
        }

        // ------------------------------------------------------------------ derived (parent-relative) writing

        private void MergeFields(XElement el, object obj, object parent, XmlNode parentNode)
        {
            foreach (var f in XmlTypeInfo.LoadableFields(obj.GetType()))
            {
                var u = f.GetValue(obj);
                var p = f.GetValue(parent);
                if (ValuesEqual(f.FieldType, u, p))
                    continue;
                var pChild = parentNode?[f.Name];
                _path.Add(f.Name);
                try { el.Add(MergeValue(f.Name, f.FieldType, u, p, pChild)); }
                finally { _path.RemoveAt(_path.Count - 1); }
            }
        }

        private XElement MergeValue(string name, Type declared, object u, object p, XmlNode pChild)
        {
            if (pChild == null)
                return WriteValue(name, declared, u); // the parent's node doesn't set it: no merging happens
            if (u == null)
            {
                var nul = WriteValue(name, declared, null);
                nul.SetAttributeValue("Inherit", "False");
                return nul;
            }
            var t = Nullable.GetUnderlyingType(declared) ?? declared;
            if (u is Def || ValueText.IsScalar(t))
                return WriteValue(name, declared, u); // text replaces the parent's text
            if (XmlTypeInfo.IsDictionary(t) || p == null)
                return NoInherit(WriteValue(name, declared, u));

            if (XmlTypeInfo.IsList(t))
            {
                var itemType = t.GetGenericArguments()[0];
                var ul = (IList)u;
                var pl = (IList)p;
                var custom = XmlTypeInfo.CustomFormatOf(itemType);
                bool named = custom != null;
                if (!named)
                {
                    // <li> children are appended to the parent's list.
                    bool prefix = pl.Count <= ul.Count;
                    for (int i = 0; prefix && i < pl.Count; i++)
                        prefix = ValuesEqual(itemType, ul[i], pl[i]);
                    if (!prefix)
                        return NoInherit(ListElement(name, itemType, ul));
                    var el = new XElement(name);
                    for (int i = pl.Count; i < ul.Count; i++)
                    {
                        _path.Add($"[{i}]");
                        try { el.Add(ListItem(itemType, null, ul[i])); }
                        finally { _path.RemoveAt(_path.Count - 1); }
                    }
                    return el;
                }

                // Named entries (statBases, costList, ...) are merged by element name.
                var uEls = Silently(() => ul.Cast<object>().Select(x => ListItem(itemType, custom, x)).ToList());
                var pEls = Silently(() => pl.Cast<object>().Select(x => ListItem(itemType, custom, x)).ToList());
                var uNames = uEls.Select(e => e.Name.LocalName).ToList();
                var pNames = pEls.Select(e => e.Name.LocalName).ToList();
                bool mergeable = uNames.Distinct().Count() == uNames.Count && pNames.Distinct().Count() == pNames.Count
                                 && pNames.All(uNames.Contains) && custom.Kind != CustomFormat.Kinds.DefHyperlink;
                if (!mergeable)
                    return NoInherit(ListElement(name, itemType, ul));
                var result = new XElement(name);
                for (int i = 0; i < ul.Count; i++)
                {
                    var existing = pEls.FirstOrDefault(e => e.Name == uEls[i].Name);
                    if (existing != null && XNode.DeepEquals(existing, uEls[i]))
                        continue;
                    _path.Add($"[{i}]");
                    try
                    {
                        var item = ListItem(itemType, custom, ul[i]); // non-silent: report problems
                        // Text replaces text when merged; only structured entries need to drop the parent's children.
                        if (existing != null && (item.HasElements || existing.HasElements))
                            item.SetAttributeValue("Inherit", "False");
                        result.Add(item);
                    }
                    finally { _path.RemoveAt(_path.Count - 1); }
                }
                return result;
            }

            if (u.GetType() == p.GetType())
            {
                var el = new XElement(name);
                if (u.GetType() != t)
                    el.Add(new XAttribute("Class", XmlTypeInfo.XmlTypeName(u.GetType())));
                MergeFields(el, u, p, pChild);
                return el;
            }
            return NoInherit(WriteValue(name, declared, u));
        }

        private static XElement NoInherit(XElement el)
        {
            el.SetAttributeValue("Inherit", "False");
            return el;
        }

        // ------------------------------------------------------------------ equality

        /// <summary>Whether two values produce the same XML.</summary>
        public bool ValuesEqual(Type declared, object a, object b)
        {
            if (ReferenceEquals(a, b))
                return true;
            if (a == null || b == null)
            {
                // An empty list written as <x/> loads as an empty list, never null; treat as different.
                return false;
            }
            if (a is Def da && b is Def db)
                return da.defName == db.defName && DatabaseType(da.GetType()) == DatabaseType(db.GetType());
            if (a is string sa && b is string sb)
                return sa == sb;
            if (a is Type ta && b is Type tb)
                return ta == tb;
            if (a is Type || b is Type)
                return false;
            var t = a.GetType();
            if (t != b.GetType())
                return false;
            if (t.IsPrimitive || t.IsEnum)
                return a.Equals(b);
            return Silently(() => XNode.DeepEquals(WriteValue("x", declared, a), WriteValue("x", declared, b)));
        }

        private T Silently<T>(Func<T> f)
        {
            _silent++;
            try { return f(); }
            finally { _silent--; }
        }

        // ------------------------------------------------------------------ helpers

        public object Fresh(Type t)
        {
            if (_fresh.TryGetValue(t, out var existing))
                return existing;
            object o = null;
            try { o = Activator.CreateInstance(t, true); }
            catch (Exception) { }
            _fresh[t] = o;
            return o;
        }

        private string Path() => _subject + (_path.Count == 0 ? "" : "." + string.Join(".", _path).Replace(".[", "["));

        private void Error(string code, string message)
        {
            if (_silent == 0)
                _diag.Error(code, message, _location);
        }

        private void Warning(string code, string message)
        {
            if (_silent == 0)
                _diag.Warning(code, message, _location);
        }
    }
}
