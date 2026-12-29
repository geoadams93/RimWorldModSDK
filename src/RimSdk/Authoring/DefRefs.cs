using System;
using System.Collections.Generic;
using Verse;

namespace RimSdk
{
    /// <summary>
    /// References to defs that are not declared by this mod. Prefer the generated <see cref="Vanilla"/>
    /// catalog for vanilla content; use <see cref="Named{T}"/> for defs owned by other mods.
    /// </summary>
    public static class DefRefs
    {
        /// <summary>
        /// A vanilla def by name. Called by the generated <see cref="Vanilla"/> catalog. During a build this
        /// returns the def as loaded by the (headless) game, so its fields can be read.
        /// </summary>
        /// <param name="defName">The defName.</param>
        /// <param name="requiredPackageId">Expansion that provides it, or null for Core. "a,b" needs both, "a|b" either.</param>
        public static T Vanilla<T>(string defName, string requiredPackageId) where T : Def
        {
            var host = BuildHost.Current;
            if (host != null)
                return (T)host.ResolveVanilla(typeof(T), defName, requiredPackageId);
            return Stub<T>(defName, DefOrigin.Vanilla, requiredPackageId);
        }

        /// <summary>
        /// A def owned by another mod (or one you ship as hand written XML). It is written by name only; the
        /// build cannot check that it exists, so declare the owning mod as a dependency in your
        /// <see cref="ModManifest"/>.
        /// </summary>
        public static T Named<T>(string defName) where T : Def
        {
            if (string.IsNullOrEmpty(defName))
                throw new ArgumentException("defName must not be empty", nameof(defName));
            return Stub<T>(defName, DefOrigin.External, null);
        }

        private static readonly Dictionary<(Type, string), Def> Stubs = new Dictionary<(Type, string), Def>();

        internal static T Stub<T>(string defName, DefOrigin origin, string requiredPackageId) where T : Def
        {
            lock (Stubs)
            {
                if (Stubs.TryGetValue((typeof(T), defName), out var existing))
                    return (T)existing;
                var def = (T)Activator.CreateInstance(typeof(T), true);
                def.defName = defName;
                var meta = DefMeta.Of(def);
                meta.Origin = origin;
                meta.RequiredPackageId = requiredPackageId;
                Stubs[(typeof(T), defName)] = def;
                return def;
            }
        }
    }

    /// <summary>A named XML node a def can inherit from (XML <c>ParentName</c>).</summary>
    public sealed class ParentRef<T> where T : Def
    {
        public ParentRef(string name, string requiredPackageId)
        {
            Name = name;
            RequiredPackageId = requiredPackageId;
        }

        /// <summary>The node's Name attribute.</summary>
        public string Name { get; }

        /// <summary>Expansion that defines the node, or null for Core / unknown. "a,b" needs both, "a|b" either.</summary>
        public string RequiredPackageId { get; }

        public override string ToString() => Name;
    }

    /// <summary>Factory for parents that are not in the vanilla catalog (e.g. another mod's abstract defs).</summary>
    public static class ParentRef
    {
        /// <summary>
        /// A parent defined by another mod. The build cannot load it, so the derived def starts from a
        /// default instance and only fields you set are written (values equal to the type's default are not).
        /// </summary>
        public static ParentRef<T> Named<T>(string name) where T : Def => new ParentRef<T>(name, null);
    }
}
