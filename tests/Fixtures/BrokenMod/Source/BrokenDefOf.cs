using RimWorld;
using Verse;

namespace BrokenMod
{
    [DefOf]
    public static class BrokenDefOf
    {
        public static ThingDef DoesNotExist; // expect: RS2011
        public static RecipeDef UsesBiotech; // expect: RS2011
        public static ThingDef Genepack; // expect: RS2011

        static BrokenDefOf() => DefOfHelper.EnsureInitializedInCtor(typeof(BrokenDefOf));
    }

    public static class UsesKeys
    {
        public static string Text() => "BrokenMod_MissingKey".Translate(); // expect: RS5002
        public static string Formatted(float f) => "BrokenMod_Key".Translate(f.ToString("F0"));
    }
}
