# Architecture

- `ConversionProfile` — syntax and parser rules for one Markdown dialect.
- `CharacterCatalog` — stable character identities, aliases, presentation names and portrait prefix.
- `ResourceRegistry` — asset paths, production status, provenance, placeholder metadata and orphan archive.
- `audio_command` / `audio_events` — playback instructions in the scenario JSON; runtime owns playback.
- `PlaceholderGenerator` — valid temporary images and audio files; never overwrites an existing file.
- `SettingsService` — application-local settings in `AppContext.BaseDirectory/settings.json`.

The converter does not make project-specific assumptions beyond the selected profile and project root. Registry resource labels are regenerated from source content, while paths/status/notes/provenance/placeholder metadata are preserved.
