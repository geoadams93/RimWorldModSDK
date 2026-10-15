using RimWorld;
using Verse;

namespace PlasmaArmory
{
    /// <summary>Checked at build time: every field must name a def of that type (this mod's or vanilla).</summary>
    [DefOf]
    public static class PlasmaArmoryDefOf
    {
        public static ThingDef Gun_PlasmaRifle;
        public static ThingDef Bullet_PlasmaBolt;
        public static ResearchProjectDef PlasmaWeaponry;

        [MayRequireBiotech]
        public static ThingDef PlasmaBattery;

        static PlasmaArmoryDefOf() => DefOfHelper.EnsureInitializedInCtor(typeof(PlasmaArmoryDefOf));
    }
}
