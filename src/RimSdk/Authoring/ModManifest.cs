using System.Collections.Generic;

namespace RimSdk
{
    /// <summary>
    /// Describes the mod. Exactly one non-abstract subclass must exist in the mod's Definitions/ folder;
    /// <c>About/About.xml</c> and <c>LoadFolders.xml</c> are generated from it.
    /// </summary>
    /// <example>
    /// <code>
    /// public sealed class About : ModManifest
    /// {
    ///     public About()
    ///     {
    ///         PackageId = "yourname.plasmaweapons";
    ///         Name = "Plasma Weapons";
    ///         Author = "Your Name";
    ///         Description = "Adds plasma weapons.";
    ///     }
    /// }
    /// </code>
    /// </example>
    public abstract class ModManifest
    {
        /// <summary>Unique id, e.g. <c>"author.modname"</c>. Letters, digits and dots; must contain a dot.</summary>
        public string PackageId { get; set; }

        /// <summary>Display name in the mod list.</summary>
        public string Name { get; set; }

        /// <summary>Optional short name shown where space is limited.</summary>
        public string ShortName { get; set; }

        /// <summary>Single author. Use <see cref="Authors"/> for several.</summary>
        public string Author { get; set; }

        /// <summary>Several authors (written as &lt;authors&gt;).</summary>
        public List<string> Authors { get; } = new List<string>();

        /// <summary>Description shown in the mod list. Newlines are preserved.</summary>
        public string Description { get; set; }

        /// <summary>Homepage / repository URL.</summary>
        public string Url { get; set; }

        /// <summary>Your mod's own version string, e.g. "1.0.0".</summary>
        public string ModVersion { get; set; }

        /// <summary>
        /// Game versions the mod supports, e.g. "1.7". Defaults to the version of the RimWorld install
        /// the mod is built against, which is the only one the build makes content for. To support an older
        /// version too, list it here and keep its finished content in a folder of that name (e.g. 1.6/)
        /// in the project.
        /// </summary>
        public List<string> SupportedVersions { get; } = new List<string>();

        /// <summary>Mods that must be active. Harmony is added automatically when your code uses it.</summary>
        public List<ModDependency> Dependencies { get; } = new List<ModDependency>();

        /// <summary>
        /// Expansions the mod requires (see <see cref="Dlc"/>). Referencing defs from these expansions is then
        /// allowed everywhere; otherwise references to expansion content get MayRequire guards or errors.
        /// </summary>
        public List<string> RequiredDlcs { get; } = new List<string>();

        /// <summary>Package ids this mod should load before.</summary>
        public List<string> LoadBefore { get; } = new List<string>();

        /// <summary>Package ids this mod should load after.</summary>
        public List<string> LoadAfter { get; } = new List<string>();

        /// <summary>Package ids this mod must load before (enforced by the game).</summary>
        public List<string> ForceLoadBefore { get; } = new List<string>();

        /// <summary>Package ids this mod must load after (enforced by the game).</summary>
        public List<string> ForceLoadAfter { get; } = new List<string>();

        /// <summary>Package ids that cannot be active together with this mod.</summary>
        public List<string> IncompatibleWith { get; } = new List<string>();

        /// <summary>Path of the mod icon, relative to the mod folder (e.g. "About/ModIcon.png"). Optional.</summary>
        public string ModIconPath { get; set; }

        /// <summary>Steam Workshop file id; written to About/PublishedFileId.txt when set.</summary>
        public ulong? PublishedFileId { get; set; }

        /// <summary>Convenience for <c>Dependencies.Add(dependency)</c>.</summary>
        protected void DependsOn(ModDependency dependency) => Dependencies.Add(dependency);

        /// <summary>Convenience for <c>RequiredDlcs.Add(packageId)</c>.</summary>
        protected void RequiresDlc(string packageId) => RequiredDlcs.Add(packageId);
    }

    /// <summary>An entry in About.xml's &lt;modDependencies&gt;.</summary>
    public sealed class ModDependency
    {
        public ModDependency(string packageId, string displayName, string steamWorkshopUrl = null, string downloadUrl = null)
        {
            PackageId = packageId;
            DisplayName = displayName;
            SteamWorkshopUrl = steamWorkshopUrl;
            DownloadUrl = downloadUrl;
        }

        public string PackageId { get; }
        public string DisplayName { get; }
        public string SteamWorkshopUrl { get; }
        public string DownloadUrl { get; }
    }

    /// <summary>Well known mods.</summary>
    public static class KnownMods
    {
        /// <summary>Harmony (brrainz.harmony). Added automatically when the mod's code references 0Harmony.</summary>
        public static readonly ModDependency Harmony = new ModDependency(
            "brrainz.harmony", "Harmony",
            "steam://url/CommunityFilePage/2009463077",
            "https://github.com/pardeike/HarmonyRimWorld/releases/latest");
    }

    /// <summary>Package ids of the official content.</summary>
    public static class Dlc
    {
        public const string Core = "Ludeon.RimWorld";
        public const string Royalty = "Ludeon.RimWorld.Royalty";
        public const string Ideology = "Ludeon.RimWorld.Ideology";
        public const string Biotech = "Ludeon.RimWorld.Biotech";
        public const string Anomaly = "Ludeon.RimWorld.Anomaly";
        public const string Odyssey = "Ludeon.RimWorld.Odyssey";

        /// <summary>How to refer to an expansion in C# ("Dlc.Biotech", or the quoted id for other packages).</summary>
        internal static string CSharp(string packageId)
        {
            var name = DisplayName(packageId);
            return name != packageId ? "Dlc." + name : "\"" + packageId + "\"";
        }

        internal static string DisplayName(string packageId)
        {
            switch (packageId?.ToLowerInvariant())
            {
                case "ludeon.rimworld": return "Core";
                case "ludeon.rimworld.royalty": return "Royalty";
                case "ludeon.rimworld.ideology": return "Ideology";
                case "ludeon.rimworld.biotech": return "Biotech";
                case "ludeon.rimworld.anomaly": return "Anomaly";
                case "ludeon.rimworld.odyssey": return "Odyssey";
                default: return packageId;
            }
        }
    }
}
