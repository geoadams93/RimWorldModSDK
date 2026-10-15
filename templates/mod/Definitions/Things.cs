using RimSdk;
using RimWorld;
using Verse;

namespace __NAMESPACE__.Definitions
{
    /// <summary>
    /// Every public static def field becomes a def in Defs/Things.xml. The defName is the field name
    /// unless you set one, so __MODNAME__DefOf.ExampleIngot binds to it automatically.
    /// </summary>
    public sealed class Things : DefCollection
    {
        // Derive() starts from the vanilla parent exactly as the game loads it (graphics, categories,
        // stats, comps...). Only what you change is written to XML.
        public static readonly ThingDef ExampleIngot = Derive(Vanilla.Parents.Thing.ResourceBase, d =>
        {
            d.label = "example ingot";
            d.description = "A shiny ingot made by __MODNAME__.";
            d.graphicData = new GraphicData
            {
                texPath = "Things/Item/ExampleIngot",
                graphicClass = typeof(Graphic_Single),
            };
            d.stackLimit = 75;
            d.SetStat(Vanilla.Stat.MarketValue, 12f);
            d.SetStat(Vanilla.Stat.Mass, 0.5f);
            d.thingCategories = List(Vanilla.ThingCategory.ResourcesRaw);

            // A comp implemented in Source/: its properties are typed C#, not strings.
            d.AddComp(new CompProperties_ExampleInfo { message = "Crafted with care." });
        });
    }
}
