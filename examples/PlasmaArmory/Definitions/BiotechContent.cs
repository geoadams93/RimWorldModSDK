using RimSdk;
using RimWorld;
using Verse;

namespace PlasmaArmory.Definitions
{
    /// <summary>
    /// Expansion content without making the whole mod require the expansion: MayRequire(Dlc.Biotech)
    /// makes the game skip the def when Biotech is not active, and lets it use Biotech parents and defs.
    /// </summary>
    public sealed class BiotechContent : DefCollection
    {
        public static readonly ThingDef PlasmaBattery = Derive(Vanilla.Parents.Thing.MechResourceBase, d =>
        {
            d.label = "plasma battery";
            d.description = "A compact plasma storage cell salvaged from mechanoid power cores.";
            d.graphicData = new GraphicData { texPath = "Things/Items/PlasmaBattery", graphicClass = typeof(Graphic_Single) };
            d.SetStat(Vanilla.Stat.MarketValue, 85f);
        }).MayRequire(Dlc.Biotech);
    }
}
