using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using RimWorld;
using Verse;

namespace RimSdk
{
    /// <summary>Extension methods that make common def edits one-liners (and safe on derived defs).</summary>
    public static class DefExtensions
    {
        /// <summary>Sets a base stat, replacing an existing (e.g. inherited) entry for the same stat.</summary>
        public static T SetStat<T>(this T def, StatDef stat, float value) where T : BuildableDef
        {
            def.statBases = SetIn(def.statBases, stat, value);
            return def;
        }

        /// <summary>Sets a stat offset applied while the thing is equipped/worn.</summary>
        public static ThingDef SetEquippedStatOffset(this ThingDef def, StatDef stat, float value)
        {
            def.equippedStatOffsets = SetIn(def.equippedStatOffsets, stat, value);
            return def;
        }

        /// <summary>Sets a stat offset in a list of modifiers, replacing an existing entry for the same stat.</summary>
        public static List<StatModifier> SetIn(List<StatModifier> list, StatDef stat, float value)
        {
            list = list ?? new List<StatModifier>();
            var existing = list.FirstOrDefault(m => m.stat == stat || (m.stat != null && stat != null && m.stat.defName == stat.defName));
            if (existing != null)
                existing.value = value;
            else
                list.Add(new StatModifier { stat = stat, value = value });
            return list;
        }

        /// <summary>Adds a comp (creating the list if needed).</summary>
        public static T AddComp<T>(this T def, CompProperties comp) where T : ThingDef
        {
            (def.comps ?? (def.comps = new List<CompProperties>())).Add(comp);
            return def;
        }

        /// <summary>Removes comps of the given properties type (e.g. one inherited from the parent).</summary>
        public static T RemoveComp<T, TComp>(this T def) where T : ThingDef where TComp : CompProperties
        {
            def.comps?.RemoveAll(c => c is TComp);
            return def;
        }

        /// <summary>Gets an existing comp's properties (e.g. one inherited from the parent) to tweak it.</summary>
        public static TComp GetComp<TComp>(this ThingDef def) where TComp : CompProperties
            => def.comps?.OfType<TComp>().FirstOrDefault();

        /// <summary>Adds a DefModExtension (creating the list if needed).</summary>
        public static T AddModExtension<T>(this T def, DefModExtension extension) where T : Def
        {
            (def.modExtensions ?? (def.modExtensions = new List<DefModExtension>())).Add(extension);
            return def;
        }

        /// <summary>Sets the cost list, e.g. <c>d.SetCosts((Vanilla.Thing.Steel, 50), (Vanilla.Thing.ComponentIndustrial, 2))</c>.</summary>
        public static T SetCosts<T>(this T def, params (ThingDef Thing, int Count)[] costs) where T : BuildableDef
        {
            def.costList = costs.Select(c => new ThingDefCountClass(c.Thing, c.Count)).ToList();
            return def;
        }
    }

    /// <summary>Builds <see cref="ThingFilter"/>s, whose XML fields are private in the game's code.</summary>
    public static class Filters
    {
        /// <summary>A filter allowing exactly these things.</summary>
        public static ThingFilter Things(params ThingDef[] things) => new ThingFilter().AllowThings(things);

        /// <summary>A filter allowing these thing categories.</summary>
        public static ThingFilter Categories(params ThingCategoryDef[] categories) => new ThingFilter().AllowCategories(categories);

        /// <summary>Adds things to the filter's &lt;thingDefs&gt;.</summary>
        public static ThingFilter AllowThings(this ThingFilter filter, params ThingDef[] things)
        {
            AddTo(filter, "thingDefs", things);
            return filter;
        }

        /// <summary>Adds categories to the filter's &lt;categories&gt;.</summary>
        public static ThingFilter AllowCategories(this ThingFilter filter, params ThingCategoryDef[] categories)
        {
            AddTo(filter, "categories", categories.Select(c => c.defName));
            return filter;
        }

        /// <summary>Adds categories to the filter's &lt;disallowedCategories&gt;.</summary>
        public static ThingFilter DisallowCategories(this ThingFilter filter, params ThingCategoryDef[] categories)
        {
            AddTo(filter, "disallowedCategories", categories.Select(c => c.defName));
            return filter;
        }

        /// <summary>Adds special filters to &lt;specialFiltersToAllow&gt;.</summary>
        public static ThingFilter AllowSpecial(this ThingFilter filter, params SpecialThingFilterDef[] specials)
        {
            AddTo(filter, "specialFiltersToAllow", specials.Select(s => s.defName));
            return filter;
        }

        /// <summary>Adds special filters to &lt;specialFiltersToDisallow&gt;.</summary>
        public static ThingFilter DisallowSpecial(this ThingFilter filter, params SpecialThingFilterDef[] specials)
        {
            AddTo(filter, "specialFiltersToDisallow", specials.Select(s => s.defName));
            return filter;
        }

        private static void AddTo<T>(ThingFilter filter, string field, IEnumerable<T> items)
        {
            var list = XmlFields.Get<List<T>>(filter, field);
            if (list == null)
                XmlFields.Set(filter, field, list = new List<T>());
            list.AddRange(items);
        }
    }

    /// <summary>Recipe ingredients.</summary>
    public static class Ingredients
    {
        /// <summary>A fixed ingredient: <paramref name="count"/> of one thing.</summary>
        public static IngredientCount Of(ThingDef thing, float count)
        {
            var ingredient = new IngredientCount { filter = Filters.Things(thing) };
            ingredient.SetBaseCount(count);
            return ingredient;
        }

        /// <summary>Any thing from the categories.</summary>
        public static IngredientCount FromCategories(float count, params ThingCategoryDef[] categories)
        {
            var ingredient = new IngredientCount { filter = Filters.Categories(categories) };
            ingredient.SetBaseCount(count);
            return ingredient;
        }
    }

    /// <summary>
    /// Escape hatch for XML fields the game declares private (no C# access). Prefer typed helpers; these
    /// throw at build time when the field doesn't exist, so typos still fail the build.
    /// </summary>
    public static class XmlFields
    {
        private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        public static T Set<T>(T target, string field, object value)
        {
            Find(target.GetType(), field).SetValue(target, value);
            return target;
        }

        public static TValue Get<TValue>(object target, string field) => (TValue)Find(target.GetType(), field).GetValue(target);

        private static FieldInfo Find(Type type, string field)
        {
            for (var t = type; t != null; t = t.BaseType)
            {
                var f = t.GetField(field, Flags | BindingFlags.DeclaredOnly);
                if (f != null)
                    return f;
            }
            throw new MissingFieldException(type.FullName, field);
        }
    }
}
