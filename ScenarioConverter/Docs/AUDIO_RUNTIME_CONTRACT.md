# RESONANCE — Audio Runtime Contract 1.0

## Responsibilities

ScenarioConverter parses authored commands and exports them. The game runtime owns playback, audio buses, voice management, decoding, fades, scheduling and interruption.

## Command node

Each `[АУДИО: ...]` tag becomes a node:

```json
{
  "type": "audio_command",
  "action": "play",
  "resource_id": "MUSIC_BAR",
  "channel": "music",
  "loop": true,
  "volume": 0.7,
  "fade_in_ms": 1200,
  "fade_out_ms": null,
  "priority": null,
  "overlap": "replace",
  "wait_until_complete": false,
  "interrupt": false,
  "duck_volume": null,
  "duration_ms": null,
  "source_line": 10
}
```

The command is also indexed in the document-level `audio_events` array. The resource itself is listed in `resources` in `*_RESOURCE_REGISTRY.json`.

## Channels

- `music`: normally one active track per music bus; `replace` or `crossfade` are typical.
- `ambience`: persistent looping environmental layers; several layers may coexist if the runtime supports them.
- `sfx`: short one-shot effects; `stack` is the default.
- `voice`: dialogue/voice assets; runtime may apply ducking to music.

## Actions

- `play`: start a resource.
- `stop`: stop a resource or the addressed channel when resource_id is omitted.
- `fade_in`: start with a fade.
- `fade_out`: fade then stop.
- `crossfade`: transition the addressed channel to the new resource.
- `set_volume`: set target volume.
- `duck`: temporarily reduce a background bus; use `приглушение` and `длительность_ms`.
- `wait`: suspend the current script flow until the selected playback condition completes.
- `interrupt`: stop/interrupt according to runtime policy.

## Overlap policy

- `stack`: start another voice without stopping the current one.
- `replace`: stop the previous instance in the same channel/resource scope and start the new one.
- `ignore`: ignore the new command if an equivalent instance is active.
- `queue`: enqueue until the channel/resource becomes available.

## Runtime requirements

The runtime should implement:
1. Separate buses for Music, Ambience, SFX and Voice.
2. Per-instance volume, priority, loop and playback state.
3. Fade curves and crossfade with independent source/destination gain.
4. Ducking as a temporary gain envelope that restores the prior bus gain.
5. Explicit queue/replace/stack/ignore semantics.
6. Wait completion callbacks; no busy polling from scenario scripts.
7. Interruption and scene-exit cleanup, including cancellation of queued commands.
8. Deterministic handling of unknown resource IDs: log a runtime warning and continue without crashing.

The converter validates syntax and parameter ranges; it cannot prove that the target runtime supports every command or that a referenced audio file is decodable.
