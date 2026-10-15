using RimWorld;
using UnityEngine;
using Verse;

namespace PlasmaArmory
{
    public class CompProperties_PlasmaHeat : CompProperties
    {
        public float maxHeat = 100f;
        public float coolingPerSecond = 5f;

        public CompProperties_PlasmaHeat()
        {
            compClass = typeof(CompPlasmaHeat);
        }
    }

    /// <summary>Weapon heat. Cooling is computed lazily from game ticks, so the comp never needs to tick.</summary>
    public class CompPlasmaHeat : ThingComp
    {
        private float heat;
        private int lastUpdateTick;

        public CompProperties_PlasmaHeat Props => (CompProperties_PlasmaHeat)props;

        public float Heat
        {
            get
            {
                int now = Find.TickManager.TicksGame;
                float cooled = (now - lastUpdateTick) / 60f * Props.coolingPerSecond;
                return Mathf.Max(0f, heat - cooled);
            }
        }

        public void AddHeat(float amount, Pawn shooter)
        {
            heat = Mathf.Min(Props.maxHeat, Heat + amount);
            lastUpdateTick = Find.TickManager.TicksGame;
            if (heat >= Props.maxHeat && shooter != null && shooter.Faction == Faction.OfPlayer)
                Messages.Message("PlasmaArmory_Overheated".Translate(shooter.LabelShort, parent.LabelNoCount), shooter, MessageTypeDefOf.NegativeEvent);
        }

        public override string CompInspectStringExtra() =>
            "PlasmaArmory_Heat".Translate(Heat.ToString("F0"), Props.maxHeat.ToString("F0"));

        public override void PostExposeData()
        {
            Scribe_Values.Look(ref heat, "plasmaHeat");
            Scribe_Values.Look(ref lastUpdateTick, "plasmaHeatTick");
        }
    }
}
