using RimSdk;
using RimWorld;
using Verse;

namespace RejectedByGameMod.Definitions
{
    public sealed class GameErrors : DefCollection
    {
        // ThingDef.ConfigErrors(): "has null thingClass."
        public static readonly ThingDef NoThingClass = new ThingDef { label = "no thing class", description = "x" }; // expect: RS3003

        // ThingDef.ConfigErrors(): haulable item without an authored mass.
        public static readonly ThingDef NoMass = Derive(Vanilla.Parents.Thing.ResourceBase, d => // expect: RS3003
        {
            d.label = "no mass";
            d.description = "x";
            d.graphicData = new GraphicData { texPath = "Things/Item/Resource/Silver", graphicClass = typeof(Graphic_StackCount) };
        });
    }

    public sealed class BadPatches : PatchCollection
    {
        protected override void Define(PatchBuilder patches)
        {
            patches.RawXml("<Operation Class=\"PatchOperationReplace\"><xpath>Defs/ThingDef[defName=\"NoSuchDef\"]/label</xpath><value><label>x</label></value></Operation>"); // expect: RS4001
            patches.Def(Vanilla.Thing.Steel).Set(d => d.stackLimit, 200);
            patches.Def(Vanilla.Thing.WoodLog).Set(d => d.minifiedDef, DefRefs.Named<ThingDef>("NoSuchDef")); // expect: RS4001
        }
    }
}
