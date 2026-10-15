using System;
using System.Collections.Generic;
using RimWorld;
using Verse;

namespace RimSdk
{
    /// <summary>
    /// A group of defs. Every <c>public static readonly</c> field of a def type declared in a subclass is
    /// written to <c>Defs/&lt;ClassName&gt;.xml</c>. A def without an explicit defName gets the field's name,
    /// so a matching <c>[DefOf]</c> field in your code binds to it.
    /// </summary>
    /// <example>
    /// <code>
    /// public sealed class Weapons : DefCollection
    /// {
    ///     public static readonly ThingDef PlasmaRifle = Derive(Vanilla.Parents.Thing.BaseHumanMakeableGun, d =>
    ///     {
    ///         d.label = "plasma rifle";
    ///         d.graphicData.texPath = "Things/Weapons/PlasmaRifle";
    ///     });
    /// }
    /// </code>
    /// </example>
    public abstract class DefCollection
    {
        /// <summary>
        /// Override to add defs programmatically (loops, generated variants). These need explicit defNames.
        /// </summary>
        public virtual IEnumerable<Def> GenerateDefs()
        {
            yield break;
        }

        /// <summary>
        /// Creates a def that inherits from an XML parent (<c>ParentName</c>). The returned def is pre-filled
        /// with the parent's values exactly as the game loads them, so you can read and adjust them; only
        /// the differences are written to XML, keeping compatibility with mods that patch the parent.
        /// </summary>
        protected static T Derive<T>(ParentRef<T> parent, Action<T> configure = null) where T : Def
        {
            if (parent == null)
                throw new ArgumentNullException(nameof(parent));
            var host = BuildHost.Current;
            if (host == null)
                throw new InvalidOperationException("Derive() can only be evaluated by the RimSdk build (dotnet build).");
            var def = (T)host.Derive(typeof(T), parent.Name, parent.RequiredPackageId);
            configure?.Invoke(def);
            return def;
        }

        /// <summary>Creates a def and configures it; handy when you need statements rather than an object initializer.</summary>
        protected static T Define<T>(Action<T> configure) where T : Def, new()
        {
            var def = new T();
            configure?.Invoke(def);
            return def;
        }

        /// <summary>A stat entry for <c>statBases</c>, <c>equippedStatOffsets</c>, etc.</summary>
        protected static StatModifier Stat(StatDef stat, float value) => new StatModifier { stat = stat, value = value };

        /// <summary>A cost entry for <c>costList</c>, <c>butcherProducts</c>, etc.</summary>
        protected static ThingDefCountClass Cost(ThingDef thing, int count) => new ThingDefCountClass(thing, count);

        /// <summary>A skill requirement for <c>constructionSkillPrerequisite</c>-style lists.</summary>
        protected static SkillRequirement Skill(SkillDef skill, int minLevel) => new SkillRequirement { skill = skill, minLevel = minLevel };

        /// <summary>Shorthand for <c>new List&lt;T&gt; { ... }</c>.</summary>
        protected static List<T> List<T>(params T[] items) => new List<T>(items);
    }
}
