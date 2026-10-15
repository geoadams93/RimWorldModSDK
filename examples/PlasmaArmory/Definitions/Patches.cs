using RimSdk;
using RimWorld;
using Verse;

namespace PlasmaArmory.Definitions
{
    /// <summary>Changes to vanilla defs. Paths are lambdas, values are typed; the result is checked against the game's XML.</summary>
    public sealed class Patches : PatchCollection
    {
        protected override void Define(PatchBuilder patches)
        {
            patches.Def(Vanilla.Thing.Gun_ChargeRifle)
                .SetStat(Vanilla.Stat.RangedWeapon_Cooldown, 1.6f)
                .AddComp(new CompProperties_PlasmaHeat { maxHeat = 150f, coolingPerSecond = 10f })
                .AddModExtension(new PlasmaWeaponExtension { heatPerShot = 5f });

            // The charge rifle can also be made at the machining table once plasma weaponry is researched.
            patches.Def(Vanilla.Thing.Gun_ChargeRifle)
                .Add(d => d.recipeMaker.recipeUsers, Vanilla.Thing.TableMachining);
        }
    }
}
