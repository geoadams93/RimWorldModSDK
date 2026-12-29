using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Verse;

namespace RimSdk
{
    internal enum DefOrigin
    {
        /// <summary>Declared by this mod.</summary>
        Mod,
        /// <summary>Shipped with the game (catalog reference).</summary>
        Vanilla,
        /// <summary>Owned by another mod (<see cref="DefRefs.Named{T}"/>).</summary>
        External,
    }

    /// <summary>SDK bookkeeping attached to def instances without touching the game types.</summary>
    internal sealed class DefMeta
    {
        private static readonly ConditionalWeakTable<Def, DefMeta> Table = new ConditionalWeakTable<Def, DefMeta>();

        public static DefMeta Of(Def def) => Table.GetValue(def, _ => new DefMeta());

        public static DefMeta TryGet(Def def) => def != null && Table.TryGetValue(def, out var m) ? m : null;

        public DefOrigin Origin = DefOrigin.Mod;
        /// <summary>For references: what the def needs, in the catalog's notation (see PackageRequirement.Parse).</summary>
        public string RequiredPackageId;

        /// <summary>XML ParentName this def derives from.</summary>
        public string ParentName;
        /// <summary>The expansions the parent needs.</summary>
        public Engine.PackageRequirement ParentRequires = Engine.PackageRequirement.None;
        /// <summary>The parent's values as loaded by the game (diff baseline). Null when unknown.</summary>
        public Def ParentBaseline;
        /// <summary>The parent's resolved XML node (engine-owned, typed as object to keep System.Xml out of the API).</summary>
        public object ParentNode;

        public readonly List<string> MayRequire = new List<string>();
        public readonly List<string> MayRequireAnyOf = new List<string>();

        /// <summary>Output file name (without extension) overriding the collection name.</summary>
        public string FileName;

    }

    /// <summary>Fluent options for defs declared in a <see cref="DefCollection"/>.</summary>
    public static class DefOptions
    {
        /// <summary>
        /// Only load this def when all the given mods/expansions are active (XML <c>MayRequire</c>).
        /// References to those expansions' content inside this def are then allowed.
        /// </summary>
        public static T MayRequire<T>(this T def, params string[] packageIds) where T : Def
        {
            DefMeta.Of(def).MayRequire.AddRange(packageIds);
            return def;
        }

        /// <summary>Only load this def when at least one of the given mods is active (XML <c>MayRequireAnyOf</c>).</summary>
        public static T MayRequireAnyOf<T>(this T def, params string[] packageIds) where T : Def
        {
            DefMeta.Of(def).MayRequireAnyOf.AddRange(packageIds);
            return def;
        }

        /// <summary>Write this def to <c>Defs/&lt;fileName&gt;.xml</c> instead of the collection's file.</summary>
        public static T InFile<T>(this T def, string fileName) where T : Def
        {
            DefMeta.Of(def).FileName = fileName;
            return def;
        }
    }
}
