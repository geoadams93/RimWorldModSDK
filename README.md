# RimSdk: RimWorld mods in C#, with compile-time safety

RimSdk lets you write a whole RimWorld mod in C#: the mod's code, its **defs**, **patches**,
**translations** and **About.xml**. `dotnet build` turns it into a packaged mod folder whose XML
has been checked by RimWorld's own loader.

```csharp
public sealed class Weapons : DefCollection
{
    public static readonly ThingDef Gun_PlasmaRifle = Derive(Vanilla.Parents.Thing.BaseHumanMakeableGun, d =>
    {
        d.label = "plasma rifle";
        d.graphicData.texPath = "Things/Weapons/PlasmaRifle";
        d.SetStat(Vanilla.Stat.RangedWeapon_Cooldown, 2.1f);
        d.SetCosts((Vanilla.Thing.Plasteel, 50), (Vanilla.Thing.ComponentSpacer, 2));
        d.recipeMaker.researchPrerequisite = Research.PlasmaWeaponry;   // your own def, by reference
        d.AddComp(new CompProperties_PlasmaHeat { maxHeat = 100f });     // your own comp, typed
    });
}
```

becomes

```xml
<ThingDef ParentName="BaseHumanMakeableGun">
  <defName>Gun_PlasmaRifle</defName>
  <label>plasma rifle</label>
  <statBases>
    <RangedWeapon_Cooldown>2.1</RangedWeapon_Cooldown>
  </statBases>
  <costList>
    <Plasteel>50</Plasteel>
    <ComponentSpacer>2</ComponentSpacer>
  </costList>
  <comps>
    <li Class="PlasmaArmory.CompProperties_PlasmaHeat" />
  </comps>
  <recipeMaker>
    <researchPrerequisite>PlasmaWeaponry</researchPrerequisite>
  </recipeMaker>
  <graphicData>
    <texPath>Things/Weapons/PlasmaRifle</texPath>
  </graphicData>
</ThingDef>
```

The XML above is abridged: the real generator writes only fields that differ, and `maxHeat = 100` is
the comp's default, so it is left out.

## Why

Hand-written def XML fails at runtime, inside the game, with a red log line. RimSdk moves those
failures to the build, and reports them in your IDE on the line that caused them:

| Mistake | Hand-written XML | RimSdk |
|---|---|---|
| Typo in a field name (`<stackLimt>`) | runtime error | compile error (C# field) |
| Wrong value type (`<stackLimit>lots</stackLimit>`) | runtime error | compile error |
| Typo in a def reference (`<li>Steell</li>`) | runtime error | compile error (`Vanilla.Thing.Steel`) |
| Reference to one of your own defs that doesn't exist | runtime error | build error RS2005 |
| Wrong `Class="..."` for a comp | runtime error | compile error (`new CompProperties_X`) |
| Missing `<li>`, wrong list syntax, custom formats (`<Steel>50</Steel>`) | runtime error | handled by the generator |
| `[DefOf]` field with no matching def | runtime error | build error RS2011 |
| Using Biotech content without depending on Biotech | errors for players without it | warning RS2006, auto `MayRequire` |
| Missing texture | pink square in game | warning RS2010 |
| Patch XPath that matches nothing | runtime error | build error RS4001 (applied to the real vanilla XML) |
| Def that fails the game's `ConfigErrors()` | runtime error | build error RS3003 (the game's own checks run at build time) |
| Missing keyed translation used by `"Key".Translate()` | `Key` shows in game | warning RS5002 |

Nothing about the mod's *code* changes. You write comps, Harmony patches and `Mod` classes exactly as
you would without RimSdk. The difference is that the defs, patches and About.xml around them are C#
too, and `csproj`, `About.xml`, `LoadFolders.xml` and the folder layout are generated for you.

## Requirements

* RimWorld 1.7 or newer, including any expansions you own. RimWorld 1.6 and older ran on Unity and are
  not supported. RimSdk is tested with the Windows version of the game; the folder layouts of the Linux
  and macOS versions are supported but untested.
* The [.NET SDK](https://dotnet.microsoft.com/download) 10 or newer. RimWorld itself doesn't need it.
* A C# editor that knows .NET 10: Visual Studio 2026, Rider 2026 or VS Code with C# Dev Kit.

## Quick start

```powershell
# 1. Once: build the SDK. RimWorld is found automatically (Steam libraries); otherwise pass -Game.
./build.ps1                       # Windows   (./build.sh on Linux/macOS)
./build.ps1 -Game "D:\SteamLibrary\steamapps\common\RimWorld"

# 2. Create a mod (anywhere you like)
./rimsdk new PlasmaArmory --output ..\PlasmaArmory --author "Your Name"

# 3. Build it: writes the finished mod to dist/PlasmaArmory and verifies it with the game's loader
cd ..\PlasmaArmory
dotnet build

# 4. ...and copy it into RimWorld/Mods
dotnet build -p:Deploy=true
```

Open the generated `.csproj` in your IDE. You never need to edit it; all build logic lives in the SDK.

## A mod project

```
PlasmaArmory/
  PlasmaArmory.csproj      generated; imports the SDK
  Definitions/             C# evaluated at build time and never shipped
    About.cs               ModManifest        -> About/About.xml
    Weapons.cs             DefCollection      -> Defs/Weapons.xml
    Patches.cs             PatchCollection    -> Patches/Patches.xml
    Strings.cs             TranslationCollection -> Languages/*/Keyed/Strings.xml
  Source/                  your mod's code (comps, Harmony patches, ...) -> Assemblies/PlasmaArmory.dll
  Textures/  Sounds/  Shaders/  Strings/  Languages/  About/  AssetBundles/        copied as-is
  Defs/  Patches/          optional hand-written XML (also verified)
  1.6/                     optional finished content for an older game version, copied as-is
  dist/PlasmaArmory/       the packaged mod (build output)
```

The packaged mod:

```
dist/PlasmaArmory/
  About/About.xml, Preview.png
  LoadFolders.xml
  1.7/Assemblies/PlasmaArmory.dll     (without the Definitions code)
  1.7/Defs/*.xml   1.7/Patches/*.xml
  Common/Textures/...  Common/Languages/...
```

See [`examples/PlasmaArmory`](examples/PlasmaArmory) for a complete mod: a weapon and projectile
derived from vanilla parents, research, a building, a comp, a DefModExtension, Harmony patches,
typed XML patches, translations and Biotech-only content.

## Writing defs, in short

* **A def is a static field** of a `DefCollection` subclass. Its defName defaults to the field name.
* **`Derive(Vanilla.Parents.Thing.X, d => ...)`** inherits from a vanilla XML parent (`ParentName`).
  `d` starts out as the parent *exactly as the game loads it*, so `d.graphicData`, `d.statBases`,
  `d.recipeMaker`... are already there to adjust. Only differences are written, so mods that patch
  the parent still affect your def.
* **`new ThingDef { ... }`** for defs without a parent.
* **Vanilla content** is in the generated catalog: `Vanilla.Thing.Steel`, `Vanilla.Stat.MarketValue`,
  `Vanilla.Sound.Shot_ChargeRifle`... IntelliSense shows each def's label and the expansion it needs.
* **Your own defs** are plain C# references: `defaultProjectile = Weapons.Bullet_PlasmaBolt`.
* **Other mods' defs**: `DefRefs.Named<ThingDef>("SomeModThing")`.
* **Private game fields** (e.g. `ProjectileProperties.damageAmountBase`, `ThingDef.verbs`) get generated
  typed setters: `.Set_damageAmountBase(14)`, `d.Set_verbs(...)`.
* **Expansion content**: `RequiresDlc(Dlc.Biotech)` in the manifest, or `.MayRequire(Dlc.Biotech)` on a def.

The full guide is in **[docs/Guide.md](docs/Guide.md)**.

## Commands

| | |
|---|---|
| `dotnet build` | build + verify the mod, write `dist/<Mod>/` |
| `dotnet build -p:Deploy=true` | also copy it into `<RimWorld>/Mods` |
| `dotnet build -c Release` | also run `rimsdk check` on the packaged folder |
| `rimsdk new <Name> [--output dir] [--author name] [--package-id id]` | create a mod project |
| `rimsdk check <modFolder>` | load any packaged mod in a headless RimWorld and report what the game would log |
| `rimsdk deploy [--project dir]` | copy a built mod into `<RimWorld>/Mods` |
| `rimsdk setup [--game path]` | (re)locate RimWorld |
| `rimsdk selftest` | write, load and re-write every vanilla def (SDK conformance test) |

Build properties (`-p:Name=value` or in the csproj): `Deploy`, `RimSdkVerify` (default `true`),
`RimSdkCheckPackage` (default on for Release), `RimSdkNoWarn=RS2010;RS5002`, `RimSdkVerbose`,
`RimSdkUseHarmony` (default `true`), `RimSdkModDir`, `RimWorldPath`.

## How it works (one paragraph)

The mod project compiles twice: once with `Definitions/` and a reference to `RimSdk.dll`, and once
without both. The second DLL is the one that ships. The `rimsdk` tool then runs RimWorld's own,
unmodified assemblies **headless**: no window, graphics device or sound. That lets it load the official
content (~15,000 defs in about 2 seconds) with the game's own code. It runs your `Definitions` code against the real types and loaded vanilla
defs, and writes the XML. It then feeds that XML back through the game's deserializer, cross-reference
resolver, patch operations and `ConfigErrors()`. Details: **[docs/HowItWorks.md](docs/HowItWorks.md)**.
Diagnostic codes: **[docs/Diagnostics.md](docs/Diagnostics.md)**.

## Repository layout

```
build.ps1 / build.sh        bootstrap (tool + setup + library)
rimsdk / rimsdk.cmd         run the CLI
sdk/                        MSBuild props/targets imported by mod projects
src/RimSdk/                 RimSdk.dll: authoring API (Authoring/) + build engine (Engine/)
src/RimSdk.Tool/            the rimsdk CLI: catalog generator, scaffolding, engine host
templates/mod/              files for `rimsdk new`
examples/PlasmaArmory/      complete example mod
tests/                      integration tests and fixture mods (`dotnet test tests/RimSdk.Tests`)
```

## Limitations

* RimSdk targets the RimWorld version you build against. A mod that also supports an older version keeps
  that version's finished content (defs, assemblies) in a folder of its own, such as `1.6/`.
* Texture/sound files are copied, not generated; texture paths are checked against your `Textures/`
  folder and the game's own textures.
* A few exotic game types have hand-tuned XML formats. RimSdk infers them from the game's loader code.
  What it can't express is reported as RS2008 and can be written as hand-written XML in `Defs/`.
* The build-time game never starts a map or draws anything. Your comps, Harmony patches, `Mod` classes and
  `[StaticConstructorOnStartup]` code don't run, and shaders aren't compiled.
