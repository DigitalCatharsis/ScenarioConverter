# Resource Registry Contract 1.1

The registry describes concrete asset files and production metadata. It is not the character database, parser profile or audio mixer.

Each active resource may contain:

- `resource_id`, `type`, `label` — regenerated from the scenario when the resource is scenario-derived.
- `path` — project-relative asset path.
- `status` — `unassigned`, `planned`, `in_progress`, `ready`, `missing` or `orphaned`.
- `notes` — user-maintained notes.
- `origin` — `markdown` or `manual`.
- `category` — optional classification such as `music`, `ambience`, `sfx` or `voice`.
- `speaker_id`, `emotion` — present on portrait resources.
- `is_placeholder`, `placeholder_sha256` — generated-placeholder tracking.

The converter refreshes generated labels from Markdown, but preserves paths, statuses, notes, provenance and placeholder metadata. Manual resources remain active even when not referenced in the current Markdown. Removed scenario-derived resources are moved to `orphaned_resources`; if they reappear, their previous production status is restored.

Absolute paths are converted to project-relative paths on save only if they remain inside the selected project root. Traversal outside the project root is rejected.
