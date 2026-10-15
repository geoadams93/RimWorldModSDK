using RimSdk;
using RimWorld;
using Verse;

namespace __NAMESPACE__.Definitions
{
    public sealed class Recipes : DefCollection
    {
        // Cross references are plain C# references: Things.ExampleIngot, Vanilla.Thing.Steel, ...
        public static readonly RecipeDef Make_ExampleIngot = new RecipeDef
        {
            label = "make example ingot",
            description = "Smelt steel into an example ingot.",
            jobString = "Making example ingot.",
            workAmount = 600,
            workSkill = Vanilla.Skill.Crafting,
            workSpeedStat = Vanilla.Stat.GeneralLaborSpeed,
            effectWorking = Vanilla.Effecter.Smith,
            soundWorking = Vanilla.Sound.Recipe_Smith,
            ingredients = List(Ingredients.Of(Vanilla.Thing.Steel, 10)),
            fixedIngredientFilter = Filters.Things(Vanilla.Thing.Steel),
            products = List(Cost(Things.ExampleIngot, 1)),
            recipeUsers = List(Vanilla.Thing.CraftingSpot, Vanilla.Thing.TableMachining),
        };
    }
}
