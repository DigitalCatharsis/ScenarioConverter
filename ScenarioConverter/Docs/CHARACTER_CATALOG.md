# Character Catalog Contract 1.0

`Data/CharacterCatalog.json` is project data, not a Markdown parser profile and not a resource registry.

```json
{
  "characters": [
    {
      "characterId": "CHAR_MINERVA",
      "canonicalName": "Минерва",
      "displayName": "Минерва",
      "aliases": "ЖЕНЩИНА ЗА СТОЛИКОМ; МИНЕРВА",
      "portraitPrefix": "PORTRAIT",
      "voiceOnly": false,
      "notes": "До раскрытия личности обозначается как женщина за столиком."
    }
  ]
}
```

`characterId` is permanent. `canonicalName` is internal identity. `displayName` is a default presentation label. `aliases` map authored speaker labels to the same identity. The actual authored label remains in the output as `speaker_label`, so the runtime or UI can preserve the reveal state.

A label that is genuinely shared by multiple people cannot uniquely identify a character. Use a scene-specific alias or explicit ID suffix: `ЖЕНЩИНА {CHAR_MINERVA}: ...`.
