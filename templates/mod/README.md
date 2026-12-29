# __MODNAME__

A RimWorld mod built with RimSdk.

```
dotnet build                  # build + verify, output in dist/__MODNAME__
dotnet build -p:Deploy=true   # also copy into RimWorld/Mods
```

* `Definitions/` – defs, patches, translations and the mod manifest, written in C#.
* `Source/` – the mod's code.
* `Textures/`, `Sounds/`, `Shaders/`, `Languages/`, `About/` – copied into the mod.
