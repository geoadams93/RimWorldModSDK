using RimSdk;

namespace PlasmaArmory.Definitions
{
    public sealed class About : ModManifest
    {
        public About()
        {
            PackageId = "rimsdk.example.plasmaarmory";
            Name = "Plasma Armory (RimSdk example)";
            Author = "RimSdk";
            ModVersion = "1.0.0";
            Url = "https://example.invalid/plasma-armory";
            Description =
                "Example mod for RimSdk.\n\n" +
                "Adds a plasma rifle that heats up while firing, a plasma bolt projectile, a research project, " +
                "a decorative glowing rack and (with Biotech) a plasma battery. Also tweaks the vanilla charge rifle.";
            // Harmony is used by Source/HarmonyPatches.cs, so the dependency is added automatically.
        }
    }
}
