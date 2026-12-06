# Preferences and live localization

Open **File → Preferences…**. The File button replaces the old ••• menu.

Colors and language changes appear immediately in existing windows. **Save & close**
stores choices in `%LOCALAPPDATA%/Cuttr/preferences.json`. Closing the window also
saves. **Cancel** restores the palette and language from when preferences opened.
Malformed settings fall back to defaults and are reported in preferences and the
application log. Saves replace files atomically.

## Palette

The compact palette has eleven independent colors: the ten interface roles plus
the cut-boundary role used by the region editor. Both Dark and Light presets are
provided. Each field accepts `#RRGGBB`; invalid input leaves the last valid palette
in use. Load colors / Save colors exchange JSON schemes without changing language.

| Role | Used by |
| --- | --- |
| App background / fields | Window backgrounds, editors, canvas, inverse accent text |
| Panels / nodes | Panels, menus, node cards, one transparency tile |
| Buttons / scrollbars | Buttons, scroll thumbs, node headers, second transparency tile |
| Highlight / hover | Selection backgrounds and hover states |
| Text | Main labels, text, selection-outline light tone |
| Secondary text | Secondary labels, hints, handles |
| Borders / dividers | Borders, separators, splitters |
| Accent / selection / inputs | Selected nodes, source inputs, focus, progress, alpha boundaries |
| Prompt tags / outlines | Region tags, prompt buttons, connections, output sockets, prompt accents |
| Warnings / errors | Invalid fields, errors, close-button hover |
| Cut boundaries | Region edges produced by cuts |

Transparency, disabled states, translucent overlays, and the darker color for
prompt regions without a valid closed loop derive from these colors.
Selection outlines keep the existing texture pattern and animation but derive
their two tones from Text and App background. Source artwork, masks, license text,
and Windows-owned dialog chrome are not recolored or translated as interface data.

`Appearance` installs shared brushes whose Color properties bind to mutable palette
sources. The binding prevents WPF ResourceDictionary from freezing the brushes.
Code-created controls and retained canvas drawings keep the same brush instances.
XAML uses DynamicResource. ImageCanvas invalidates its tinted outline cache when
the palette changes, with Loaded/Unloaded subscriptions to avoid retaining closed
windows. Do not add literal interface colors outside the preset definitions.

## Localization contract

`Localization/strings.csv` follows WingedWolf's nine-column CSV schema:
`ID,Context,English,Polish,ChineseSimplified,ChineseTraditional,Japanese,Korean,French`.
English and Polish are complete for the migrated interface. Other columns contain
matching WingedWolf translations and fall back to English for unavailable text.
The language picker makes that fallback explicit.

IDs are opaque, case-sensitive, six-character base-62 encodings of random uint32
values. Generate them with:

```powershell
python tools/generate_localization_signature.py --count 5
```

Keep IDs stable when wording changes. Add translator context; quote CSV fields
containing commas, quotes, or newlines; preserve the header and all nine columns.
Keep .NET placeholders and file-dialog wildcard patterns unchanged in translations.

For code-created controls:

```csharp
L.Set(existingLabel, "Text", L.Format("Ej8ELE", promptCount));
var label = L.With(new TextBlock(), "Text", L.Get("CSf1g6"));
```

For XAML use `{local:Loc CSf1g6}`. The markup extension returns a live Binding.
`L.Concat` preserves the translation identity of combined messages. Avoid normal
string concatenation/interpolation around translated values. Use ordinary strings
for user names, prompts, file paths, and serialization or protocol identifiers.
`L.Mode`, `L.Status`, and `L.Kind` map protocol values only at display boundaries.

Translation identity is attached to a unique string reference, not matched by its
English content. A user name such as `Source` remains user data. WPF bindings keep
translation sources alive; global refresh lists contain weak references. Formatted
arguments are captured when a message is produced, so language refresh does not
rerun document operations. Editable TextBox.Text receives a plain snapshot, even
for translated defaults. Switching language never overwrites typing, reconstructs
the UI tree, moves the caret, mutates graph state, or creates undo entries.
UI language changes leave numeric input culture and serialization unchanged.
Automation IDs use invariant English text; accessible names update live.

Known worker progress messages are translated at the WorkerClient boundary.
External exception details and arbitrary worker diagnostics retain their original
text. Do not translate model prompts or change backend command names.

## Validation

```powershell
python tools/audit-localization.py
dotnet build Cuttr.sln -v minimal
Start-Process .\build\dotnet\bin\Cuttr.App\Debug\net8.0-windows\Cuttr.App.exe -ArgumentList --preferences-test -Wait
```

The audit checks IDs, uint bounds, references, CSV shape, Unicode, placeholders,
file filters, translation coverage, and XAML palette references. The UI suite
checks live preferences, repeated language/theme switches, existing popups and
template headings, editor and graph preservation, visible color-field rendering,
settings persistence, and invalid input. Reports and rendered dark/light views are
saved under `build/artifacts/preferences-test`. Test runs do not load or save the user's
personal preferences.
