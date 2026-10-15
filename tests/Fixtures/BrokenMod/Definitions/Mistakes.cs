using RimSdk;
using RimWorld;
using Verse;

namespace BrokenMod.Definitions
{
    public sealed class Mistakes : DefCollection
    {
        public static readonly ThingDef NullDef = null; // expect: RS2002

        public static readonly RecipeDef UsesUndeclaredDef = new RecipeDef // expect: RS2005
        {
            label = "uses an undeclared def",
            products = List(Cost(new ThingDef { defName = "Ghost" }, 1)),
        };

        public static readonly ThingDef Duplicate1 = new ThingDef { defName = "SameName", label = "a" }; // expect: RS2003
        public static readonly ThingDef Duplicate2 = new ThingDef { defName = "SameName", label = "b" }; // expect: RS2003

        public static readonly ThingDef BadName = new ThingDef { defName = "has spaces", label = "c" }; // expect: RS2004

        public static readonly ThingDef UsesBiotech = Derive(Vanilla.Parents.Thing.ResourceBase, d => // expect: RS2006, RS2010
        {
            d.label = "uses biotech";
            d.graphicData = new GraphicData { texPath = "Things/Missing/Texture", graphicClass = typeof(Graphic_Single) };
            d.minifiedDef = Vanilla.Thing.Genepack;
        });

        public static readonly ThingDef DerivesFromBiotech = Derive(Vanilla.Parents.Thing.MechResourceBase, d => d.label = "needs biotech"); // expect: RS2006

        public static readonly ThingDef IsVanilla = Vanilla.Thing.Steel; // expect: RS2005
    }

    public sealed class Throwing : DefCollection
    {
        public static readonly ThingDef Throws = Define<ThingDef>(d =>
        {
            d.label = "throws";
            d.graphicData.texPath = "x"; // expect: RS2001
        });
    }

    public sealed class Strings : TranslationCollection
    {
        protected override void Define(Translations t)
        {
            t.Keyed("BrokenMod_Key", "first");
            t.Keyed("BrokenMod_Key", "second"); // expect: RS5001
            t.Keyed("not a key", "x"); // expect: RS5001
        }
    }
}
