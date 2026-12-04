# ACT1_Demo_V3 cast precheck

Static precheck of the V3 Markdown and the updated RESONANCE profile:

- 34 cast blocks found: 27 `установить`, 7 `обновить`.
- Every block has a closing `[/КАСТ]`.
- All six speaker labels used by cast blocks resolve through profile `SpeakerIds`: `Вы`, `ИРЕНА`, `ГЛОРИЯ`, `МАСТЕР`, `БАРМЕН`, `СЕМЁН`.
- No update appears before an initial set.
- No duplicate speaker entries were found inside a block.
- One real final-composition collision was found and should be corrected in V3:
  - line 6101: `БАРМЕН` is assigned `right` while `ГЛОРИЯ` already occupies `right` from the initial set at lines 6082–6086.
  - The update block should atomically reposition the existing three characters and add the two arrivals. Example final layout: `Вы=far_left`, `ИРЕНА=left`, `ГЛОРИЯ=center`, `БАРМЕН=right`, `СЕМЁН=far_right`.

This is a source-level precheck, not a run of the WPF application. The current environment does not contain the .NET SDK, so an actual C# build and ScenarioConverter conversion could not be executed here.
