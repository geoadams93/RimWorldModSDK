using RimSdk;
using RimWorld;
using Verse;

namespace PlasmaArmory.Definitions
{
    public sealed class Buildings : DefCollection
    {
        public static readonly ThingDef PlasmaCellRack = Derive(Vanilla.Parents.Thing.FurnitureBase, d =>
        {
            d.label = "plasma cell rack";
            d.description = "A decorative rack of glowing plasma cells. Lights up the room with a cold blue glow.";
            d.graphicData = new GraphicData { texPath = "Things/Buildings/PlasmaCellRack", graphicClass = typeof(Graphic_Single) };
            d.SetCosts((Vanilla.Thing.Steel, 40), (Vanilla.Thing.ComponentIndustrial, 1));
            d.SetStat(Vanilla.Stat.MaxHitPoints, 120f)
             .SetStat(Vanilla.Stat.WorkToBuild, 1800f)
             .SetStat(Vanilla.Stat.Beauty, 4f)
             .SetStat(Vanilla.Stat.Mass, 15f);
            d.researchPrerequisites = List(Research.PlasmaWeaponry);
            d.designationCategory = Vanilla.DesignationCategory.Furniture;
            d.AddComp(new CompProperties_Glower { glowRadius = 4f, glowColor = new ColorInt(40, 180, 255, 0) });
        });
    }
}
