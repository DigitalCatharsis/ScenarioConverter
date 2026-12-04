# RESONANCE — Cast markup contract (V3)

## Initial composition

```md
[КАСТ: установить]
- speaker="Вы"; position="left"; visible=true
- speaker="ИРЕНА"; position="center"; visible=true
- speaker="ГЛОРИЯ"; position="right"; visible=true
[/КАСТ]
```

The `установить` block replaces the current visual cast. It is the scene's initial portrait composition. An empty block is allowed. A visible member must have a position. If `visible` is omitted, it defaults to `true`.

## Changes during a scene

```md
[КАСТ: обновить]
- speaker="ИРЕНА"; visible=false; transition="fade"
[/КАСТ]

[КАСТ: обновить]
- speaker="ИРЕНА"; visible=true; position="center"; transition="slide"
[/КАСТ]
```

An update is atomic: all member changes are evaluated against the final composition. This supports slot swaps without transient collisions. `visible=false` preserves the member's last position and releases the slot. A returning member can omit `position` only if a position was previously recorded. A new visible member must specify `position`.

## Member attributes

- `speaker` — required display/canonical speaker label. It must resolve through Character Catalog or profile `SpeakerIds`.
- `position` — optional on updates; required for a visible new member. It is an extensible key, not a closed enum. Current demo keys: `far_left`, `left`, `center`, `right`, `far_right`. Syntax: Latin letter followed by Latin letters, digits, `_` or `-`.
- `visible` — optional Boolean. On initial set it defaults to `true`; on update omission preserves current visibility.
- `transition` — optional visual transition key. It is passed through without hardcoding the engine's supported effect list.
- `emotion` — optional canonical emotion key. Initial set defaults to `neutral`; update omission means retain the runtime's current emotion.
- `portrait_resource_id` — optional explicit resource override. Otherwise the converter derives the resource ID from the character's portrait prefix, speaker ID and emotion where applicable.

## Runtime contract

The JSON node types are:

- `cast` with `action: "set"` for the initial composition.
- `cast_update` with `action: "update"` for subsequent changes.

Each member contains `speaker`, `speaker_id`, and only the applicable visual fields (`position`, `visible`, `transition`, `emotion`, `portrait_prefix`, `portrait_resource_id`). Source line metadata is retained.

The engine does not receive plot semantics such as `dead`, `absent` or `revived`. It executes visibility and composition instructions only. A dialogue line from a speaker outside the visible cast is valid and must not automatically add that speaker to the screen.

## Validation

Errors:

- malformed/unclosed/nested cast block;
- missing or unknown speaker;
- voice-only speaker used as a portrait;
- malformed position key or non-Boolean visibility;
- visible initial/new member without a position;
- update before initial set;
- unknown member hidden/moved without first being shown;
- duplicate member in one block;
- two visible members occupying the same position after an atomic update.

Warnings:

- repeated show/hide;
- moving a hidden member without showing it;
- visual state diverges between conditional branches. Subsequent operations must resolve that state explicitly.

Positions are not auto-assigned or auto-corrected. A collision is a validation error.
