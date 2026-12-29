# RimSdk guide

This guide covers everything you write in a RimSdk mod. It assumes you know what defs, comps and
patches are in RimWorld; you don't need to know their XML.

- [Project layout](#project-layout)
- [The manifest (About.xml)](#the-manifest-aboutxml)
- [Defs](#defs)
  - [Declaring defs](#declaring-defs)
  - [Deriving from vanilla parents](#deriving-from-vanilla-parents)
  - [References](#references)
  - [Helpers](#helpers)
  - [Private fields](#private-fields)
  - [Expansion (DLC) content](#expansion-dlc-content)
  - [Generated and shared defs](#generated-and-shared-defs)
- [Patching vanilla and other mods](#patching-vanilla-and-other-mods)
- [Translations](#translations)
- [Code: comps, DefOf, Harmony](#code-comps-defof-harmony)
- [Textures, sounds and other files](#textures-sounds-and-other-files)
- [Hand-written XML](#hand-written-xml)
- [Building, verifying and deploying](#building-verifying-and-deploying)

## Project layout

`rimsdk new MyMod` creates:

```
MyMod/
  MyMod.csproj              imports the SDK. You normally never edit it.
  Definitions/              build-time C#: manifest, defs, patches, translations
  Source/                   the mod's code
  Textures/Things/Item/ExampleIngot.png
```

Everything under **`Definitions/`** runs at build time to produce XML and is **not** part of the DLL
that ships. Code in `Definitions/` may use everything in `Source/` (your comp classes, extensions,
...), but `Source/` must not use `Definitions/` or the `RimSdk` namespace. That would fail to compile
in the shipped build, and the build tells you so.

All other C# files (by convention `Source/`) form the mod's assembly.

## The manifest (About.xml)

Exactly one class deriving from `ModManifest`:

```csharp
public sealed class About : ModManifest
{
    public About()
    {
        PackageId = "yourname.plasmaarmory";     // required: letters, digits, dots; must contain a dot
        Name = "Plasma Armory";                   // required
        Author = "Your Name";                     // or Authors.Add(...)
        Description = "Adds plasma weapons.\n\nSecond paragraph.";
        ModVersion = "1.0.0";
        Url = "https://github.com/you/plasma-armory";

        RequiresDlc(Dlc.Biotech);                 // listed as a dependency; Biotech content usable everywhere
        DependsOn(new ModDependency("someone.lib", "Some Library", steamWorkshopUrl: "steam://url/CommunityFilePage/123"));
        LoadAfter.Add("someone.othermod");
        IncompatibleWith.Add("someone.conflictingmod");
        PublishedFileId = 1234567890;             // writes About/PublishedFileId.txt
    }
}
```

* `SupportedVersions` defaults to the version of the RimWorld you build against. To support an older
  version too, add both versions and put the older one's finished content (`Defs/`, `Assemblies/`, ...) in a
  folder named after it, e.g. `1.6/`. It is copied as it is, together with the shared `Common/` content.
* **Harmony** is added as a dependency (and `loadAfter`) automatically when your code references it.
* Put `Preview.png` and `ModIcon.png` in the project's `About/` folder. They are copied to the mod.

## Defs

### Declaring defs

Every static field of a def type in a class deriving from `DefCollection` is a def. The file name is
the class name (`Defs/Weapons.xml`), and the defName is the field name unless you set one:

```csharp
public sealed class Research : DefCollection
{
    public static readonly ResearchProjectDef PlasmaWeaponry = new ResearchProjectDef
    {
        label = "plasma weaponry",
        description = "Contain superheated plasma in magnetic bottles.",
        baseCost = 2400,
        techLevel = TechLevel.Spacer,
        tab = Vanilla.ResearchTab.Main,
        prerequisites = List(Vanilla.ResearchProject.ChargedShot),
        researchViewX = 19f,
        researchViewY = 4.5f,
    };
}
```

These are the real game classes (`Verse.ThingDef`, `RimWorld.ResearchProjectDef`, ...) with their real
field names, so anything you know about def XML maps 1:1: `<techLevel>Spacer</techLevel>` is
`techLevel = TechLevel.Spacer`.

Only values that differ from a fresh instance of the type are written, so the XML stays as short as
hand-written XML. Values the game can't represent (e.g. an HDR color) are build errors (RS2008).

Use `Define<T>(d => { ... })` when you prefer statements over an object initializer.

### Deriving from vanilla parents

Most vanilla items inherit from abstract XML parents (`BaseHumanMakeableGun`, `ResourceBase`,
`ApparelMakeableBase`, `BuildingBase`, ...). `Derive` does the same with `ParentName`:

```csharp
public static readonly ThingDef Gun_PlasmaRifle = Derive(Vanilla.Parents.Thing.BaseHumanMakeableGun, d =>
{
    d.label = "plasma rifle";
    d.graphicData.texPath = "Things/Weapons/PlasmaRifle";          // graphicData comes from the parent
    d.recipeMaker.recipeUsers = List(Vanilla.Thing.FabricationBench);
});
```

`d` is pre-filled with the parent's values, loaded by the game from the parent's XML (its own
inheritance chain included). You can read them (`d.statBases`, `d.comps`) and change them. RimSdk then
writes only the differences, and writes them the way XML inheritance merges:

* scalar values (`label`, `stackLimit`) replace the parent's;
* lists you extended (`d.comps.Add(...)`) are written as the added `<li>` items only;
* lists you changed in another way are written in full with `Inherit="False"`;
* keyed lists (`statBases`, `costList`) are merged by key; only changed entries are written;
* nested objects you modified (`d.graphicData.texPath = ...`) are written as partial nodes.

Modify inherited objects instead of replacing them when you want to keep the parent's other settings:
`d.graphicData = new GraphicData { texPath = ... }` *replaces* the parent's graphicData, including
fields like `onGroundRandomRotateAngle`. This matches what you asked for, but probably isn't what you
meant.

Parents from expansions (e.g. `Vanilla.Parents.Thing.MechResourceBase`) need that expansion; see below.
Parents from other mods: `ParentRef.Named<ThingDef>("SomeModBase")`. RimSdk can't load those, so only
the fields you set are written.

### References

| You want | Write |
|---|---|
| A vanilla def | `Vanilla.Thing.Steel`, `Vanilla.Stat.MarketValue`, `Vanilla.Damage.Burn`, ... |
| One of your defs | the field: `Weapons.Bullet_PlasmaBolt` |
| A def of another mod | `DefRefs.Named<ThingDef>("OtherMod_Thing")` (declare the mod as a dependency) |
| A type (thingClass, compClass, workerClass, ...) | `typeof(Building)`, `typeof(MyComp)` |

The `Vanilla` catalog is generated from your RimWorld install (Core and every expansion you have),
grouped by def type: `Vanilla.Thing`, `Vanilla.Recipe`, `Vanilla.Hediff`, `Vanilla.Sound`... Hovering
over an entry shows its label and which expansion it needs. During a build, `Vanilla.X.Y` is the def as
the game loaded it, so you can read vanilla values, e.g. `Vanilla.Thing.Steel.stackLimit * 2`.

A def object that is used but not declared anywhere is an error (RS2005). That catches
`new ThingDef { defName = "Typo" }` used as a reference.

Static fields of one class may reference each other in declaration order. Across classes, references
simply work, unless two classes reference each other in a cycle. In that case, give one side a
`DefRefs.Named<T>("Name")`.

### Helpers

`DefCollection` provides:

| Helper | Produces |
|---|---|
| `List(a, b, c)` | `new List<T> { a, b, c }` |
| `Stat(Vanilla.Stat.Mass, 2f)` | a `StatModifier` (for `statBases`, `equippedStatOffsets`, ...) |
| `Cost(Vanilla.Thing.Steel, 50)` | a `ThingDefCountClass` (for `costList`, `products`, `butcherProducts`, ...) |
| `Skill(Vanilla.Skill.Crafting, 8)` | a `SkillRequirement` |

Extension methods in the `RimSdk` namespace:

| | |
|---|---|
| `d.SetStat(stat, value)` | sets/replaces a `statBases` entry (works on inherited lists) |
| `d.SetEquippedStatOffset(stat, value)` | same for `equippedStatOffsets` |
| `d.SetCosts((thing, count), ...)` | replaces `costList` |
| `d.AddComp(props)` / `d.GetComp<TProps>()` / `d.RemoveComp<ThingDef, TProps>()` | edit comps, including inherited ones |
| `d.AddModExtension(ext)` | adds a `DefModExtension` |
| `Filters.Things(...)`, `Filters.Categories(...)`, `.AllowThings(...)`, `.DisallowCategories(...)`, `.AllowSpecial(...)` | `ThingFilter`s |
| `Ingredients.Of(thing, count)`, `Ingredients.FromCategories(count, ...)` | recipe ingredients |

### Private fields

Some XML fields are private in the game's code, for example `ProjectileProperties.damageAmountBase`,
`ThingDef.verbs` and `ThingFilter.thingDefs`. For every such field on def-related types, RimSdk
generates a typed extension method named after the field:

```csharp
d.projectile = new ProjectileProperties { damageDef = Vanilla.Damage.Burn, speed = 80f }
    .Set_damageAmountBase(14)
    .Set_armorPenetrationBase(0.4f);
d.Set_verbs(List(new VerbProperties { ... }));
```

As a last resort, `XmlFields.Set(obj, "fieldName", value)` sets any field by name. A misspelled name
fails the build.

### Expansion (DLC) content

Referencing expansion content is fine, but the mod must still work for players without that expansion.
You have three options:

1. **The whole mod requires it:** `RequiresDlc(Dlc.Biotech)` in the manifest.
2. **Only some defs need it:** `.MayRequire(Dlc.Biotech)` on the def. The game skips the def without
   Biotech, and the def may use Biotech parents and content freely.

   ```csharp
   public static readonly ThingDef PlasmaBattery = Derive(Vanilla.Parents.Thing.MechResourceBase, d => { ... })
       .MayRequire(Dlc.Biotech);
   ```
3. **Do nothing:** references inside lists automatically get `MayRequire="ludeon.rimworld.biotech"`, so
   they disappear without Biotech. Single-value fields get the same guard plus a warning (RS2006),
   because they'd be null without the expansion.

`[DefOf]` fields pointing at expansion defs need `[MayRequireBiotech]` (or friends), or a required DLC.

### Generated and shared defs

Fields can also hold collections of defs, and `GenerateDefs()` can yield any number of defs. Generated
defs need explicit defNames:

```csharp
public sealed class Ingots : DefCollection
{
    static readonly (string Name, Color Color)[] Metals = { ("Copper", new Color(0.8f, 0.5f, 0.2f)), ("Tin", Color.gray) };

    public override IEnumerable<Def> GenerateDefs()
    {
        foreach (var (name, color) in Metals)
            yield return Derive(Vanilla.Parents.Thing.ResourceBase, d =>
            {
                d.defName = name + "Ingot";
                d.label = name.ToLower() + " ingot";
                d.graphicData = new GraphicData { texPath = "Things/Item/Ingot", graphicClass = typeof(Graphic_Single), color = color };
                d.SetStat(Vanilla.Stat.Mass, 0.5f);
            });
    }
}
```

To share settings between your own defs, use plain C# instead of XML abstract parents:

```csharp
static ThingDef PlasmaGun(string label, float range, Action<ThingDef> configure) =>
    Derive(Vanilla.Parents.Thing.BaseHumanMakeableGun, d =>
    {
        d.label = label;
        d.techLevel = TechLevel.Spacer;
        // ...shared settings...
        configure(d);
    });

public static readonly ThingDef Gun_PlasmaPistol = PlasmaGun("plasma pistol", 20f, d => { ... });
```

Options per def: `.MayRequire(...)`, `.MayRequireAnyOf(...)` and `.InFile("OtherFileName")`.

## Patching vanilla and other mods

```csharp
public sealed class Balance : PatchCollection
{
    protected override void Define(PatchBuilder patches)
    {
        patches.Def(Vanilla.Thing.Steel)
            .Set(d => d.stackLimit, 150)                                    // replace or add
            .Set(d => d.graphicData.drawSize, new Vector2(1.2f, 1.2f));     // nested paths work

        patches.Def(Vanilla.Thing.Gun_ChargeRifle)
            .SetStat(Vanilla.Stat.RangedWeapon_Cooldown, 1.6f)               // keyed entry (statBases)
            .AddComp(new CompProperties_PlasmaHeat { maxHeat = 150f })       // list item
            .AddModExtension(new PlasmaWeaponExtension { heatPerShot = 5f })
            .Add(d => d.recipeMaker.recipeUsers, Vanilla.Thing.TableMachining);

        patches.Def(Vanilla.Recipe.Make_ComponentIndustrial)
            .RemoveFrom(d => d.recipeUsers, Vanilla.Thing.FabricationBench)
            .Remove(d => d.workAmount);                                       // back to the inherited/default value

        patches.RawXml("<Operation Class=\"PatchOperationRemove\"><xpath>...</xpath></Operation>");
    }
}
```

What gets generated:

* Each def's operations are wrapped in a `PatchOperationConditional` on the def's existence. Patches
  to expansion or other-mod defs are simply skipped when those aren't loaded.
* `Set` works whether the value is defined on the def itself or inherited from its parent. It replaces
  the node if it's there and adds it, creating missing parent nodes, if not. Added nodes merge with the
  parent's through XML inheritance, the same as hand-written patches.
* Values are serialized with the same writer as defs (types, `Class=` attributes, custom formats).

Every operation is applied at build time to the real vanilla XML. One that fails is an error (RS4001).
So is a patched def that the game can no longer load.

## Translations

```csharp
public sealed class Strings : TranslationCollection
{
    protected override void Define(Translations t)
    {
        t.Keyed("PlasmaArmory_Heat", "Coil heat: {0} / {1}");               // English
        t.Language("German").Keyed("PlasmaArmory_Heat", "Spulentemperatur: {0} / {1}");
    }
}
```

These are written to `Common/Languages/<Language>/Keyed/<ClassName>.xml`. The build scans your code for
`"Key".Translate(...)` calls and warns about keys with no English text (RS5002). Vanilla keys count as
defined.

## Code: comps, DefOf, Harmony

Write your code as in any RimWorld mod; the shipped assembly is compiled from everything outside
`Definitions/`:

```csharp
public class CompProperties_PlasmaHeat : CompProperties
{
    public float maxHeat = 100f;
    public CompProperties_PlasmaHeat() => compClass = typeof(CompPlasmaHeat);
}
```

Because your Definitions use these classes directly (`new CompProperties_PlasmaHeat { maxHeat = 150f }`),
renaming a field or class is a compile error instead of a silently ignored XML node.

**`[DefOf]`** classes are checked at build time. Every field must name a def of exactly that type,
either one of yours or a vanilla one (RS2011). Fields default to the def's field name, so
`public static ThingDef Gun_PlasmaRifle;` binds to `Weapons.Gun_PlasmaRifle`.

**Harmony** is referenced (compile-only) by default. The Harmony mod provides it at runtime, and the
dependency is added to About.xml automatically when you use it. Opt out with
`<RimSdkUseHarmony>false</RimSdkUseHarmony>`.

Other NuGet packages your code references are copied into `Assemblies/`.

## Textures, sounds and other files

Folders in the project are copied into `Common/`: `Textures/`, `Sounds/`, `Strings/`, `Languages/` (merged
with generated translations), `Shaders/` and `AssetBundles/`. `About/` is copied to `About/`.

Since RimWorld 1.7, shaders are GLSL source files in `Shaders/`, a pair of `X.vert.glsl` and `X.frag.glsl`,
declared with a `ShaderDef`. RimSdk copies them but doesn't compile them, so test those in the game.

Texture paths in your defs (`texPath`, `uiIconPath`, `*TexPath`, ...) are checked. A path must exist in
`Textures/` (with `_north/_south/_east` variants for `Graphic_Multi`, or as a folder for
`Graphic_Random`) or among the game's own textures. Upper and lower case matter, as in the game. Otherwise
you get warning RS2010.

## Hand-written XML

For anything RimSdk can't express, drop XML files into the project:

* `Defs/**/*.xml` is copied to `<version>/Defs/` and loaded by the build-time verification.
* `Patches/**/*.xml` is copied to `<version>/Patches/` and applied to vanilla at build time.

`DefRefs.Named<T>()` can reference defs declared there. `[DefOf]` fields find them too. A file can't have the
same name as a generated one (`Defs/Weapons.xml` next to a `Weapons` collection); the build reports that.

## Building, verifying and deploying

`dotnet build` (or Build in your IDE) runs these steps:

1. Compiles the mod (development build, with `Definitions/`).
2. Compiles the shipped DLL (without `Definitions/`).
3. Starts the headless game, loads the official content, and evaluates your definitions.
4. Checks them: defNames, references, expansion use, `[DefOf]`, textures, translations.
5. Writes the XML, then loads it with RimWorld's own deserializer and cross-reference resolver, runs
   `ConfigErrors()`, and applies your patches to the vanilla XML.
6. Writes `dist/<Mod>/`.
7. With `-c Release` or `-p:RimSdkCheckPackage=true`, also runs `rimsdk check` on the packaged folder:
   a fresh headless game loads it as an active mod, from disk, like the real game.
8. With `-p:Deploy=true`, copies it into `<RimWorld>/Mods/<Mod>`. An existing folder there that holds a
   different mod is never overwritten, and its `About/PublishedFileId.txt` (written by the game when you
   upload the mod to the Workshop) is kept.

Problems are reported in MSBuild's format, so they appear in the IDE's error list, linked to the
line that declared the def. See [Diagnostics.md](Diagnostics.md).

Useful properties:

| Property | Default | |
|---|---|---|
| `Deploy` | `false` | copy into `<RimWorld>/Mods` after building |
| `RimSdkVerify` | `true` | verify with the game's loader (step 5) |
| `RimSdkCheckPackage` | `true` for Release | `rimsdk check` the packaged folder (step 7) |
| `RimSdkNoWarn` | | e.g. `RS2010;RS5002` |
| `RimSdkVerbose` | `false` | print informational messages |
| `RimSdkUseHarmony` | `true` | reference Lib.Harmony (compile-only) |
| `RimSdkModDir` | `dist/<Project>/` | where the packaged mod is written |
| `RimSdkDefinitionsFolder` | `Definitions` | build-time-only source folder |
| `RimWorldPath` | from `rimsdk setup` | the game to build against |

