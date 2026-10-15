using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using Verse;

namespace RimSdk
{
    /// <summary>
    /// Changes to defs you don't own (vanilla or other mods), written to <c>Patches/&lt;ClassName&gt;.xml</c>
    /// as XML patch operations. Paths are expressed with lambdas, so they are checked by the compiler.
    /// </summary>
    /// <example>
    /// <code>
    /// public sealed class Balance : PatchCollection
    /// {
    ///     protected override void Define(PatchBuilder patches)
    ///     {
    ///         patches.Def(Vanilla.Thing.Steel).Set(d => d.stackLimit, 150);
    ///         patches.Def(Vanilla.Thing.Gun_Revolver).SetStat(Vanilla.Stat.MarketValue, 300f);
    ///     }
    /// }
    /// </code>
    /// </example>
    public abstract class PatchCollection
    {
        /// <summary>Declare the patches.</summary>
        protected internal abstract void Define(PatchBuilder patches);
    }

    /// <summary>Collects patch operations for a <see cref="PatchCollection"/>.</summary>
    public sealed class PatchBuilder
    {
        internal readonly List<PatchEntry> Entries = new List<PatchEntry>();

        /// <summary>Start patching a def. Patches to defs that are not loaded (missing expansion or mod) are skipped.</summary>
        public DefPatch<T> Def<T>(T def, [CallerFilePath] string file = null, [CallerLineNumber] int line = 0) where T : Def
        {
            if (def == null)
                throw new ArgumentNullException(nameof(def));
            var entry = new DefPatchEntry { Target = def, Location = SourceLocation.Of(file, line) };
            Entries.Add(entry);
            return new DefPatch<T>(entry);
        }

        /// <summary>
        /// Escape hatch: a raw &lt;Operation&gt; element, e.g.
        /// <c>&lt;Operation Class="PatchOperationRemove"&gt;&lt;xpath&gt;...&lt;/xpath&gt;&lt;/Operation&gt;</c>.
        /// It is still verified against the game's XML.
        /// </summary>
        public PatchBuilder RawXml(string operationXml, [CallerFilePath] string file = null, [CallerLineNumber] int line = 0)
        {
            Entries.Add(new RawPatchEntry { Xml = operationXml, Location = SourceLocation.Of(file, line) });
            return this;
        }
    }

    /// <summary>Operations on one def. Every method returns the same builder for chaining.</summary>
    public sealed class DefPatch<T> where T : Def
    {
        internal readonly DefPatchEntry Entry;

        internal DefPatch(DefPatchEntry entry) { Entry = entry; }

        /// <summary>Set a field (adds the XML node when the def doesn't define it, replaces it otherwise).</summary>
        public DefPatch<T> Set<TValue>(Expression<Func<T, TValue>> field, TValue value, [CallerFilePath] string file = null, [CallerLineNumber] int line = 0)
        {
            Entry.Steps.Add(new PatchStep(PatchStepKind.Set, FieldPath.From(field), value, typeof(TValue), SourceLocation.Of(file, line)));
            return this;
        }

        /// <summary>Remove a field's node, restoring the inherited / default value.</summary>
        public DefPatch<T> Remove<TValue>(Expression<Func<T, TValue>> field, [CallerFilePath] string file = null, [CallerLineNumber] int line = 0)
        {
            Entry.Steps.Add(new PatchStep(PatchStepKind.Remove, FieldPath.From(field), null, typeof(TValue), SourceLocation.Of(file, line)));
            return this;
        }

        /// <summary>Append items to a list field (creating the list node if needed).</summary>
        public DefPatch<T> Add<TItem>(Expression<Func<T, List<TItem>>> list, params TItem[] items)
        {
            Entry.Steps.Add(new PatchStep(PatchStepKind.AddToList, FieldPath.From(list), items, typeof(TItem), null));
            return this;
        }

        /// <summary>Remove a def from a list of defs, e.g. a research prerequisite or a recipe user.</summary>
        public DefPatch<T> RemoveFrom<TItem>(Expression<Func<T, List<TItem>>> list, TItem item, [CallerFilePath] string file = null, [CallerLineNumber] int line = 0) where TItem : Def
        {
            Entry.Steps.Add(new PatchStep(PatchStepKind.RemoveFromList, FieldPath.From(list), item, typeof(TItem), SourceLocation.Of(file, line)));
            return this;
        }

        /// <summary>
        /// Set a keyed entry of a list whose items are written as named elements, e.g. a stat in
        /// <c>statBases</c> (<c>&lt;MarketValue&gt;300&lt;/MarketValue&gt;</c>). Replaces an existing entry with the same key.
        /// </summary>
        public DefPatch<T> SetEntry<TItem>(Expression<Func<T, List<TItem>>> list, TItem item, [CallerFilePath] string file = null, [CallerLineNumber] int line = 0)
        {
            Entry.Steps.Add(new PatchStep(PatchStepKind.SetListEntry, FieldPath.From(list), item, typeof(TItem), SourceLocation.Of(file, line)));
            return this;
        }
    }

    /// <summary>Convenience patch operations for common def types.</summary>
    public static class DefPatchExtensions
    {
        /// <summary>Set a base stat (<c>statBases</c>).</summary>
        public static DefPatch<T> SetStat<T>(this DefPatch<T> patch, RimWorld.StatDef stat, float value, [CallerFilePath] string file = null, [CallerLineNumber] int line = 0) where T : BuildableDef
            => patch.SetEntry(d => d.statBases, new RimWorld.StatModifier { stat = stat, value = value }, file, line);

        /// <summary>Add a comp to a ThingDef.</summary>
        public static DefPatch<T> AddComp<T>(this DefPatch<T> patch, CompProperties comp) where T : ThingDef
            => patch.Add(d => d.comps, comp);

        /// <summary>Add a mod extension to any def.</summary>
        public static DefPatch<T> AddModExtension<T>(this DefPatch<T> patch, DefModExtension extension) where T : Def
            => patch.Add(d => d.modExtensions, extension);
    }

    internal abstract class PatchEntry
    {
        public string Location;
    }

    internal sealed class DefPatchEntry : PatchEntry
    {
        public Def Target;
        public readonly List<PatchStep> Steps = new List<PatchStep>();
    }

    internal sealed class RawPatchEntry : PatchEntry
    {
        public string Xml;
    }

    internal enum PatchStepKind { Set, Remove, AddToList, RemoveFromList, SetListEntry }

    internal sealed class PatchStep
    {
        public PatchStep(PatchStepKind kind, List<FieldInfo> path, object value, Type valueType, string location)
        {
            Kind = kind;
            Path = path;
            Value = value;
            ValueType = valueType;
            Location = location;
        }

        public PatchStepKind Kind { get; }
        public List<FieldInfo> Path { get; }
        public object Value { get; }
        public Type ValueType { get; }
        public string Location { get; }
    }

    internal static class FieldPath
    {
        /// <summary>Turns <c>d =&gt; d.graphicData.texPath</c> into [graphicData, texPath].</summary>
        public static List<FieldInfo> From(LambdaExpression expr)
        {
            var path = new List<FieldInfo>();
            Expression e = expr.Body;
            while (e is UnaryExpression u && (u.NodeType == ExpressionType.Convert || u.NodeType == ExpressionType.ConvertChecked))
                e = u.Operand;
            while (e is MemberExpression m)
            {
                if (!(m.Member is FieldInfo fi))
                    throw new ArgumentException($"Patch paths must only access fields; '{m.Member.Name}' is a {m.Member.MemberType}. Expression: {expr}");
                path.Insert(0, fi);
                e = m.Expression;
                while (e is UnaryExpression u2 && (u2.NodeType == ExpressionType.Convert || u2.NodeType == ExpressionType.TypeAs))
                    e = u2.Operand;
            }
            if (!(e is ParameterExpression) || path.Count == 0)
                throw new ArgumentException($"Patch paths must be a chain of fields starting at the lambda parameter, e.g. d => d.graphicData.texPath. Got: {expr}");
            return path;
        }
    }

    internal static class SourceLocation
    {
        public static string Of(string file, int line) => string.IsNullOrEmpty(file) ? null : $"{file}({line},1)";
    }
}
