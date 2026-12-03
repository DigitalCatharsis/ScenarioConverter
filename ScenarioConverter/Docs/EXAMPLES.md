# Scenario authoring examples

## Stable identity with a temporary display label

The character catalog maps `ЖЕНЩИНА ЗА СТОЛИКОМ` and `МИНЕРВА` to the same `CHAR_MINERVA` record. The authored speaker label remains the presentation label at that point in the story:

```text
ЖЕНЩИНА ЗА СТОЛИКОМ: Вы ищете кого-то?
МИНЕРВА: Теперь можете называть меня по имени.
```

If a generic label is shared by two people in the same project, add a unique alias or explicit ID:

```text
ЖЕНЩИНА {CHAR_MINERVA}: Вы ищете кого-то?
ЖЕНЩИНА {CHAR_UNKNOWN_02}: Я тоже здесь.
```

## Background music and one-shot effect

```text
[АУДИО: id="MUSIC_BAR"; действие="play"; канал="music"; повтор="true"; громкость="0.7"; fade_in_ms="1000"; поведение="replace"]
Бармен ставит стакан на стойку.
[АУДИО: id="SFX_GLASS_BREAK"; действие="play"; канал="sfx"; поведение="stack"]
```

The SFX is independent from the Music bus. The runtime should not stop the music unless another command asks it to.
