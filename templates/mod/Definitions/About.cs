using RimSdk;

namespace __NAMESPACE__.Definitions
{
    /// <summary>Generates About/About.xml. Put Preview.png / ModIcon.png in the About/ folder.</summary>
    public sealed class About : ModManifest
    {
        public About()
        {
            PackageId = "__PACKAGEID__";
            Name = "__MODNAME__";
            Author = "__AUTHOR__";
            ModVersion = "1.0.0";
            Description = "TODO: describe __MODNAME__.";

            // Expansions you require (otherwise expansion content is guarded with MayRequire or reported):
            // RequiresDlc(Dlc.Biotech);
            // Other mods you require (Harmony is added automatically when your code uses it):
            // DependsOn(new ModDependency("someone.othermod", "Other Mod", steamWorkshopUrl: "steam://url/CommunityFilePage/123"));
        }
    }
}
