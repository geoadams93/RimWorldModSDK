using HarmonyLib;
using Verse;

namespace PlasmaArmory
{
    /// <summary>Applies the Harmony patches in this assembly when the game loads the mod.</summary>
    public class PlasmaArmoryMod : Mod
    {
        public PlasmaArmoryMod(ModContentPack content) : base(content)
        {
            new Harmony("rimsdk.example.plasmaarmory").PatchAll(typeof(PlasmaArmoryMod).Assembly);
        }
    }

    /// <summary>Every successful shot of a weapon with <see cref="PlasmaWeaponExtension"/> heats it up.</summary>
    [HarmonyPatch(typeof(Verb_Shoot), "TryCastShot")]
    public static class Patch_VerbShoot_TryCastShot
    {
        public static void Postfix(Verb_Shoot __instance, bool __result)
        {
            if (!__result)
                return;
            var weapon = __instance.EquipmentSource;
            var ext = weapon?.def.GetModExtension<PlasmaWeaponExtension>();
            var comp = weapon?.GetComp<CompPlasmaHeat>();
            if (ext != null && comp != null)
                comp.AddHeat(ext.heatPerShot, __instance.CasterPawn);
        }
    }
}
