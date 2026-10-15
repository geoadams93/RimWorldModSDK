using RimSdk;
using RimWorld;
using Verse;

namespace __NAMESPACE__.Definitions
{
    /// <summary>Typed patches for defs you don't own (Patches/Patches.xml).</summary>
    public sealed class Patches : PatchCollection
    {
        protected override void Define(PatchBuilder patches)
        {
            // Uncomment to try it:
            // patches.Def(Vanilla.Thing.Steel).Set(d => d.stackLimit, 150);
            // patches.Def(Vanilla.Thing.Gun_Revolver).SetStat(Vanilla.Stat.MarketValue, 300f);
        }
    }
}
