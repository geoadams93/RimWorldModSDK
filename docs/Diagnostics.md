# Diagnostics

Every message is printed as `file(line,col): error|warning RSxxxx: message`, linked to the line that
declared the def (or the patch/translation) involved. Silence warnings with
`-p:RimSdkNoWarn=RS2010;RS5002` (errors can't be silenced).

| Code | Severity | Meaning | Typical fix |
|---|---|---|---|
| RS1001 | error | No `ModManifest`, more than one, or its constructor threw | add exactly one `ModManifest` subclass in `Definitions/` |
| RS1002 | error/warning | Invalid manifest value: packageId format, "ludeon" in the packageId, missing name, a supported version without content, missing author/description | fix the value |
| RS2001 | error | Evaluating a `DefCollection` threw (points at the throwing line) | e.g. `d.graphicData` is null for this parent; create it |
| RS2002 | error | A def field is null | assign the field |
| RS2003 | error | Two defs of the same type share a defName | rename one |
| RS2004 | error/warning | Invalid defName characters (letters, digits, `-`, `_` only) / starts with a digit | rename |
| RS2005 | error | A def is referenced that isn't declared anywhere, or a vanilla def is declared as if it were new | declare it in a `DefCollection`, use `DefRefs.Named<T>()`, or patch vanilla defs instead |
| RS2006 | error/warning | Expansion content used without depending on the expansion | `RequiresDlc(Dlc.X)` or `.MayRequire(Dlc.X)` |
| RS2007 | warning | A def has the same defName as a vanilla def and replaces it | rename, or use a `PatchCollection` |
| RS2008 | error | A value can't be expressed in XML (custom format, HDR color, no parameterless constructor, ...) | change the value or use hand-written XML in `Defs/` |
| RS2009 | warning | Parent isn't official content, so its values are unknown at build time | fine for other mods' parents; values equal to defaults won't override the parent |
| RS2010 | warning | Texture not found in `Textures/` or in the game, or the game reported a problem loading the project's textures | add the file or fix the path (upper and lower case matter) |
| RS2011 | error/warning | `[DefOf]` field doesn't match a def of that exact type, or is expansion content without `[MayRequireX]` | rename the field, fix its type, or add the attribute |
| RS2012 | error | `GenerateDefs()` threw | |
| RS3001 | error/warning | The game's deserializer logged an error for the generated XML | usually a value the game rejects; read the message |
| RS3002 | error | The game couldn't resolve a cross reference | |
| RS3003 | error/warning | The game's own `ConfigErrors()` for the def | what the game would print in red at startup |
| RS3004 | warning | After loading, a written value came back different | usually the game adjusting a value on load; otherwise a RimSdk bug |
| RS4001 | error | A patch operation failed against the vanilla XML, has config errors, or broke the def it patched | fix the target or the XPath |
| RS4101 | error/warning | The mod can't be packaged (a file would overwrite a generated one, the output folder holds other files), or `rimsdk check`: the game logged a problem loading the packaged mod | |
| RS5001 | error | Duplicate or invalid translation key | |
| RS5002 | warning | `"Key".Translate()` in your code with no English text | add it to a `TranslationCollection` |
| RS9001 | error | The headless game couldn't start | check the game path (`rimsdk setup`); after a game update, RimSdk may need one too |
| RS9002 | error | Internal RimSdk error | please report it, with the message |
| RS9000 | error | Tool error (bad arguments, game not found, ...) | |

Set the environment variable `RIMSDK_DEBUG=1` to print which content the headless game activated and
everything it logged while loading it, with stack traces.
