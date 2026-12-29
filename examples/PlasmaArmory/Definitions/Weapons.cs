using RimSdk;
using RimWorld;
using UnityEngine;
using Verse;

namespace PlasmaArmory.Definitions
{
    /// <summary>
    /// Defs derived from vanilla abstract parents. The lambda receives the def pre-filled with the
    /// parent's values (as the game loads them); only differences end up in the XML.
    /// </summary>
    public sealed class Weapons : DefCollection
    {
        public static readonly ThingDef Bullet_PlasmaBolt = Derive(Vanilla.Parents.Thing.BaseBullet, d =>
        {
            d.label = "plasma bolt";
            d.graphicData = new GraphicData
            {
                texPath = "Things/Projectiles/PlasmaBolt",
                graphicClass = typeof(Graphic_Single),
                shaderType = Vanilla.ShaderType.MoteGlow,
            };
            // damageAmountBase / armorPenetrationBase are private in the game; RimSdk generates typed setters.
            d.projectile = new ProjectileProperties
            {
                damageDef = Vanilla.Damage.Burn,
                speed = 80f,
            }.Set_damageAmountBase(14).Set_armorPenetrationBase(0.4f);
        });

        public static readonly ThingDef Gun_PlasmaRifle = Derive(Vanilla.Parents.Thing.BaseHumanMakeableGun, d =>
        {
            d.label = "plasma rifle";
            d.description = "A rifle that fires bolts of magnetically contained plasma. Sustained fire overheats its coils.";
            d.techLevel = TechLevel.Spacer;
            // Modify the inherited graphicData rather than replacing it, so the parent's other settings
            // (e.g. onGroundRandomRotateAngle) are kept - exactly like a partial <graphicData> in XML.
            d.graphicData.texPath = "Things/Weapons/PlasmaRifle";
            d.graphicData.graphicClass = typeof(Graphic_Single);
            d.soundInteract = Vanilla.Sound.Interact_ChargeRifle;

            d.SetStat(Vanilla.Stat.WorkToMake, 42000f)
             .SetStat(Vanilla.Stat.Mass, 4.2f)
             .SetStat(Vanilla.Stat.AccuracyTouch, 0.6f)
             .SetStat(Vanilla.Stat.AccuracyShort, 0.75f)
             .SetStat(Vanilla.Stat.AccuracyMedium, 0.7f)
             .SetStat(Vanilla.Stat.AccuracyLong, 0.55f)
             .SetStat(Vanilla.Stat.RangedWeapon_Cooldown, 2.1f);
            d.SetCosts((Vanilla.Thing.Plasteel, 50), (Vanilla.Thing.ComponentSpacer, 2));

            // The parent already has a recipeMaker: adjust it. Replacing recipeUsers is written as
            // Inherit="False", exactly like hand-written vanilla XML.
            d.recipeMaker.researchPrerequisite = Research.PlasmaWeaponry;
            d.recipeMaker.recipeUsers = List(Vanilla.Thing.FabricationBench);
            d.recipeMaker.skillRequirements = List(Skill(Vanilla.Skill.Crafting, 8));

            d.weaponTags = List("SpacerGun");
            d.weaponClasses = List(Vanilla.WeaponClass.RangedHeavy);
            // ThingDef.verbs is private in the game: Set_verbs is a generated, typed setter.
            d.Set_verbs(List(new VerbProperties
            {
                verbClass = typeof(Verb_Shoot),
                hasStandardCommand = true,
                defaultProjectile = Bullet_PlasmaBolt,
                warmupTime = 1.2f,
                range = 30.9f,
                burstShotCount = 3,
                ticksBetweenBurstShots = 8,
                soundCast = Vanilla.Sound.Shot_ChargeRifle,
                soundCastTail = Vanilla.Sound.GunTail_Medium,
                muzzleFlashScale = 9f,
            }));
            d.tools = List(new Tool
            {
                label = "stock",
                capacities = List(Vanilla.ToolCapacity.Blunt),
                power = 9f,
                cooldownTime = 2f,
            });

            // Comps and mod extensions implemented in Source/ are ordinary typed objects.
            d.AddComp(new CompProperties_PlasmaHeat { maxHeat = 100f, coolingPerSecond = 6f });
            d.AddModExtension(new PlasmaWeaponExtension { heatPerShot = 12f });
        });
    }
}
