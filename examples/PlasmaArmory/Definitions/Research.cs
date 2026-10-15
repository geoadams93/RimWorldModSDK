using RimSdk;
using RimWorld;
using Verse;

namespace PlasmaArmory.Definitions
{
    public sealed class Research : DefCollection
    {
        public static readonly ResearchProjectDef PlasmaWeaponry = new ResearchProjectDef
        {
            label = "plasma weaponry",
            description = "Contain superheated plasma in magnetic bottles and fire it at your enemies.",
            baseCost = 2400,
            techLevel = TechLevel.Spacer,
            tab = Vanilla.ResearchTab.Main,
            prerequisites = List(Vanilla.ResearchProject.ChargedShot),
            requiredResearchBuilding = Vanilla.Thing.HiTechResearchBench,
            researchViewX = 19f,
            researchViewY = 4.5f,
        };
    }
}
