using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using Verse;

namespace RimSdk.Engine
{
    /// <summary>
    /// The expansions and mods some content needs, as XML's <c>MayRequire</c> (all of them) and
    /// <c>MayRequireAnyOf</c> (at least one) express it. Core is always there and never listed.
    /// </summary>
    internal sealed class PackageRequirement
    {
        public static readonly PackageRequirement None = new PackageRequirement(null, null);

        /// <summary>Lower-case package ids that must all be active.</summary>
        public readonly IReadOnlyList<string> All;
        /// <summary>Lower-case package ids of which one must be active; empty when there is no such condition.</summary>
        public readonly IReadOnlyList<string> AnyOf;

        public PackageRequirement(IEnumerable<string> all, IEnumerable<string> anyOf)
        {
            var any = Normalize(anyOf).ToList();
            // "Any of" one package is the same as requiring it, and any of several that include Core always holds.
            All = Normalize(all).Concat(any.Count == 1 ? any : Enumerable.Empty<string>())
                .Where(p => p != ModContentPack.CoreModPackageId).Distinct().ToList();
            AnyOf = any.Count == 1 || any.Contains(ModContentPack.CoreModPackageId) ? new List<string>() : any;
        }

        private static IEnumerable<string> Normalize(IEnumerable<string> ids) =>
            (ids ?? Enumerable.Empty<string>()).Where(id => !string.IsNullOrWhiteSpace(id)).SelectMany(id => id.Split(','))
            .Select(id => id.Trim().ToLowerInvariant()).Where(id => id.Length > 0).Distinct();

        /// <summary>The generated catalog's notation: <c>"a,b"</c> needs both, <c>"a|b"</c> needs either.</summary>
        public static PackageRequirement Parse(string spec)
        {
            var terms = (spec ?? "").Split(',');
            return new PackageRequirement(terms.Where(t => !t.Contains('|')), terms.Where(t => t.Contains('|')).SelectMany(t => t.Split('|')));
        }

        /// <summary>What a vanilla XML node needs: the expansion whose files it is in plus its own attributes.</summary>
        public static PackageRequirement OfNode(string ownerPackage, XmlElement node) =>
            new PackageRequirement(new[] { ownerPackage, node.GetAttribute("MayRequire") }, new[] { node.GetAttribute("MayRequireAnyOf") });

        public bool IsEmpty => All.Count == 0 && AnyOf.Count == 0;

        /// <summary>The part of this requirement that isn't guaranteed when <paramref name="active"/> holds.</summary>
        public PackageRequirement Without(PackageRequirement active)
        {
            bool anyOfMet = AnyOf.Any(active.All.Contains) || (active.AnyOf.Count > 0 && active.AnyOf.All(AnyOf.Contains));
            return new PackageRequirement(All.Except(active.All), anyOfMet ? null : AnyOf);
        }

        /// <summary>Both requirements hold. A second "any of" condition can't be expressed and is dropped.</summary>
        public PackageRequirement And(PackageRequirement other) =>
            new PackageRequirement(All.Concat(other.All), AnyOf.Count > 0 ? AnyOf : other.AnyOf);

        /// <summary>Writes the attributes that make the game skip <paramref name="el"/> unless this holds.</summary>
        public void AddGuards(XElement el)
        {
            if (All.Count > 0)
                el.SetAttributeValue("MayRequire", string.Join(",", All));
            if (AnyOf.Count > 0)
                el.SetAttributeValue("MayRequireAnyOf", string.Join(",", AnyOf));
        }

        /// <summary>E.g. "Odyssey and Biotech", "Royalty or Biotech".</summary>
        public override string ToString() => string.Join(" and ",
            All.Select(Dlc.DisplayName).Concat(AnyOf.Count > 0 ? new[] { string.Join(" or ", AnyOf.Select(Dlc.DisplayName)) } : Array.Empty<string>()));

        /// <summary>The C# that makes a ModManifest guarantee this.</summary>
        public string ManifestCode => string.Join(" and ",
            All.Select(ManifestCall).Concat(AnyOf.Count > 0 ? new[] { string.Join(" or ", AnyOf.Select(ManifestCall)) } : Array.Empty<string>()));

        private static string ManifestCall(string id) =>
            id.StartsWith(ModContentPack.LudeonPackageIdAuthor + ".", StringComparison.Ordinal) ? $"RequiresDlc({Dlc.CSharp(id)})" : $"DependsOn(new ModDependency(\"{id}\", ...))";

        /// <summary>The attributes that stop the game from looking for a [DefOf] field's def unless this holds.</summary>
        public string FieldCode => string.Join(" ", All.Select(id => Dlc.DisplayName(id) != id ? $"[MayRequire{Dlc.DisplayName(id)}]" : $"[MayRequire(\"{id}\")]")
            .Concat(AnyOf.Count > 0 ? new[] { $"[MayRequireAnyOf(\"{string.Join(",", AnyOf)}\")]" } : Array.Empty<string>()));

        /// <summary>The C# that limits a def to when this holds.</summary>
        public string DefCode =>
            (All.Count > 0 ? $".MayRequire({string.Join(", ", All.Select(Dlc.CSharp))})" : "")
            + (AnyOf.Count > 0 ? $".MayRequireAnyOf({string.Join(", ", AnyOf.Select(Dlc.CSharp))})" : "");
    }
}
