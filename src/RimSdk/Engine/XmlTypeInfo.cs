using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Verse;

namespace RimSdk.Engine
{
    /// <summary>XML shape of a type that has a custom <c>LoadDataFromXmlCustom</c> loader.</summary>
    internal sealed class CustomFormat
    {
        public enum Kinds
        {
            /// <summary><c>&lt;KeyDefName&gt;value&lt;/KeyDefName&gt;</c> (StatModifier, SkillRequirement, ...).</summary>
            KeyValue,
            /// <summary>XmlHelper.ParseElements: <c>&lt;Root&gt;default&lt;/Root&gt;</c> or <c>&lt;Root&gt;&lt;field&gt;..&lt;/field&gt;&lt;/Root&gt;</c> (ThingDefCountClass, ...).</summary>
            ParseElements,
            /// <summary><c>&lt;DefType&gt;defName&lt;/DefType&gt;</c> (DefHyperlink).</summary>
            DefHyperlink,
            /// <summary><c>&lt;_Color&gt;(1, 0, 0, 1)&lt;/_Color&gt;</c> (ShaderParameter).</summary>
            ShaderParameter,
            /// <summary><c>&lt;name&gt;slate ref text or XML&lt;/name&gt;</c> (QuestGen PrefixCapturedVar).</summary>
            NamedSlateRef,
            Unsupported,
        }

        public Kinds Kind;
        public FieldInfo KeyField;
        public FieldInfo ValueField;
        public string Reason;
    }

    /// <summary>Reflection helpers that mirror how RimWorld's XML loader sees types.</summary>
    internal static class XmlTypeInfo
    {
        /// <summary>Namespaces whose types may be referenced by short name in XML.</summary>
        public static readonly HashSet<string> IgnoredNamespaces = new HashSet<string>(GenTypes.IgnoredNamespaceNames);

        private static readonly Dictionary<Type, List<FieldInfo>> FieldCache = new Dictionary<Type, List<FieldInfo>>();
        private static readonly Dictionary<Type, bool> LoadableCache = new Dictionary<Type, bool>();
        private static readonly Dictionary<Type, CustomFormat> CustomCache = new Dictionary<Type, CustomFormat>();

        public static bool IsDef(Type t) => typeof(Def).IsAssignableFrom(t);

        public static bool IsList(Type t) => t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>);

        public static bool IsDictionary(Type t) => t.IsGenericType && t.GetGenericTypeDefinition() == typeof(Dictionary<,>);

        public static bool IsFlagsEnum(Type t) => t.IsEnum && t.IsDefined(typeof(FlagsAttribute), false);

        /// <summary>The instance fields the loader can set, base class fields first.</summary>
        public static List<FieldInfo> LoadableFields(Type type)
        {
            lock (FieldCache)
            {
                if (FieldCache.TryGetValue(type, out var cached))
                    return cached;
                var seen = new HashSet<string>();
                var perType = new List<List<FieldInfo>>();
                for (var t = type; t != null && t != typeof(object); t = t.BaseType)
                {
                    var list = new List<FieldInfo>();
                    foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    {
                        if (!seen.Add(f.Name))
                            continue; // hidden by a derived field; the loader resolves the derived one
                        if (IsWritableField(f))
                            list.Add(f);
                    }
                    perType.Add(list);
                }
                perType.Reverse();
                var result = perType.SelectMany(l => l).ToList();
                FieldCache[type] = result;
                return result;
            }
        }

        private static bool IsWritableField(FieldInfo f)
        {
            if (f.IsStatic || f.IsLiteral || f.Name.IndexOf('<') >= 0)
                return false;
            var unsaved = f.GetCustomAttribute<UnsavedAttribute>(true);
            if (unsaved != null && !unsaved.allowLoading)
                return false;
            return IsLoadableType(f.FieldType);
        }

        /// <summary>Whether values of this type can be expressed in def XML.</summary>
        public static bool IsLoadableType(Type t)
        {
            lock (LoadableCache)
            {
                if (LoadableCache.TryGetValue(t, out var cached))
                    return cached;
                LoadableCache[t] = false; // guards recursion
                bool result = ComputeLoadable(t);
                LoadableCache[t] = result;
                return result;
            }
        }

        private static bool ComputeLoadable(Type t)
        {
            if (t.IsPointer || t.IsByRef || t.IsArray || t == typeof(object) || t.IsInterface)
                return false;
            if (typeof(Delegate).IsAssignableFrom(t))
                return false;
            if (typeof(UnityEngine.Object).IsAssignableFrom(t) || typeof(Graphic).IsAssignableFrom(t))
                return false;
            if (IsDef(t))
                return true;
            if (t.IsGenericType)
            {
                var def = t.GetGenericTypeDefinition();
                if (def == typeof(List<>))
                    return IsLoadableType(t.GetGenericArguments()[0]);
                if (def == typeof(Dictionary<,>))
                    return t.GetGenericArguments().All(IsLoadableType);
                if (def == typeof(Nullable<>))
                    return IsLoadableType(t.GetGenericArguments()[0]);
                if (GenTypes.IsSlateRef(t))
                    return true;
                return false;
            }
            if (t.IsPrimitive || t.IsEnum || t == typeof(string) || t == typeof(Type))
                return true;
            if (ParseHelper.HandlesType(t))
                return true;
            if (t.IsAbstract || t.IsValueType)
                return true;
            return t.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null) != null;
        }

        /// <summary>Name to use for a type in XML (element names and Class attributes), as GenTypes resolves it.</summary>
        public static string XmlTypeName(Type t)
        {
            if (!t.IsNested && !t.IsGenericType && t.Namespace != null && IgnoredNamespaces.Contains(t.Namespace))
                return t.Name;
            return t.FullName;
        }

        /// <summary>Null when the type uses the regular reflection based loader.</summary>
        public static CustomFormat CustomFormatOf(Type t)
        {
            lock (CustomCache)
            {
                if (CustomCache.TryGetValue(t, out var cached))
                    return cached;
                var method = XmlToObjectUtils.CustomDataLoadMethodOf(t);
                var result = method == null ? null : InferCustomFormat(t, method);
                CustomCache[t] = result;
                return result;
            }
        }

        private static CustomFormat InferCustomFormat(Type t, MethodInfo loader)
        {
            if (t == typeof(DefHyperlink))
                return new CustomFormat { Kind = CustomFormat.Kinds.DefHyperlink, KeyField = t.GetField(nameof(DefHyperlink.def)) };
            if (t == typeof(ShaderParameter))
                return new CustomFormat { Kind = CustomFormat.Kinds.ShaderParameter, KeyField = Field(t, "name"), ValueField = Field(t, "value") };
            if (t.FullName == "RimWorld.QuestGen.PrefixCapturedVar")
                return new CustomFormat { Kind = CustomFormat.Kinds.NamedSlateRef, KeyField = Field(t, "name"), ValueField = Field(t, "value") };

            List<IlScanner.Instruction> il;
            try { il = IlScanner.Decode(loader); }
            catch (Exception ex) { return Unsupported(t, "could not read its loader: " + ex.Message); }

            var strings = new List<(int Index, string Value)>();
            for (int i = 0; i < il.Count; i++)
            {
                if (il[i].OpCode.Value == System.Reflection.Emit.OpCodes.Ldstr.Value && il[i].Operand is string s)
                    strings.Add((i, s));
            }

            int CallIndex(Func<MethodBase, bool> predicate)
            {
                for (int i = 0; i < il.Count; i++)
                    if (il[i].Operand is MethodBase m && predicate(m))
                        return i;
                return -1;
            }

            int parseElements = CallIndex(m => m.DeclaringType == typeof(XmlHelper) && m.Name == nameof(XmlHelper.ParseElements));
            if (parseElements >= 0)
            {
                var args = strings.Where(s => s.Index < parseElements).Select(s => s.Value).ToList();
                // ParseElements(this, xmlRoot, rootField, defaultField = null)
                var root = args.Count > 0 ? Field(t, args[args.Count >= 2 ? args.Count - 2 : 0]) : null;
                FieldInfo dflt = null;
                if (args.Count >= 2)
                {
                    dflt = Field(t, args[args.Count - 1]);
                    if (dflt == root) dflt = null;
                }
                if (args.Count == 1)
                    root = Field(t, args[0]);
                if (root == null)
                    return Unsupported(t, "could not determine its root field");
                return new CustomFormat { Kind = CustomFormat.Kinds.ParseElements, KeyField = root, ValueField = dflt };
            }

            int register = CallIndex(m => m.DeclaringType == typeof(DirectXmlCrossRefLoader) && m.Name == nameof(DirectXmlCrossRefLoader.RegisterObjectWantsCrossRef));
            if (register >= 0)
            {
                var keyName = strings.Where(s => s.Index < register).Select(s => s.Value).LastOrDefault();
                var key = keyName == null ? null : Field(t, keyName);
                if (key == null)
                    return Unsupported(t, "could not determine its key field");
                FieldInfo value = null;
                for (int i = 1; i < il.Count; i++)
                {
                    if (il[i].OpCode.Value == System.Reflection.Emit.OpCodes.Stfld.Value && il[i].Operand is FieldInfo f && f != key
                        && il[i - 1].Operand is MethodBase prev && prev.Name.StartsWith("FromString", StringComparison.Ordinal))
                    {
                        value = f;
                        break;
                    }
                }
                if (value == null)
                {
                    // e.g. loaders that only set the key (BookOutcome... research projects)
                    var others = LoadableFields(t).Where(f => f != key).ToList();
                    if (others.Count != 0 && il.Any(x => x.OpCode.Value == System.Reflection.Emit.OpCodes.Stfld.Value && x.Operand is FieldInfo ff && ff != key))
                        return Unsupported(t, "could not determine its value field");
                }
                return new CustomFormat { Kind = CustomFormat.Kinds.KeyValue, KeyField = key, ValueField = value };
            }
            return Unsupported(t, "its custom XML format is not understood by RimSdk");
        }

        private static FieldInfo Field(Type t, string name) =>
            t.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        private static CustomFormat Unsupported(Type t, string reason) =>
            new CustomFormat { Kind = CustomFormat.Kinds.Unsupported, Reason = $"{t.FullName} uses a custom XML loader and {reason}" };
    }
}
