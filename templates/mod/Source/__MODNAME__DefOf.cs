using RimWorld;
using Verse;

namespace __NAMESPACE__
{
    /// <summary>
    /// Access your defs from code. Each field must match a def; the build fails if it doesn't.
    /// </summary>
    [DefOf]
    public static class __MODNAME__DefOf
    {
        public static ThingDef ExampleIngot;

        static __MODNAME__DefOf() => DefOfHelper.EnsureInitializedInCtor(typeof(__MODNAME__DefOf));
    }
}
