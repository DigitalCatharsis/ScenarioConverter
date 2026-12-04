# Cast validator behavior matrix

| Case | Expected result |
|---|---|
| Two visible members use `left` in one initial set | `CAST_POSITION_COLLISION` error |
| A member is hidden, then another member takes its slot | Valid |
| Two visible members swap positions in one update block | Valid; update is atomic |
| A hidden member returns without `position`, with a saved prior position | Valid |
| A new member is shown without `position` | `CAST_POSITION_REQUIRED` error |
| An update hides a speaker that has never been added | `CAST_UPDATE_UNKNOWN_MEMBER` error |
| A dialogue line belongs to a speaker outside the visible cast | Valid; dialogue does not alter cast |
| A speaker label is unknown to catalog and profile | `CAST_UNKNOWN_SPEAKER` error |
| A voice-only speaker is added to portrait cast | `CAST_VOICE_ONLY` error |
| An update occurs before the first initial set | `CAST_UPDATE_BEFORE_SET` error |
| A hidden member is assigned a new position without showing | `CAST_MOVE_HIDDEN` warning |
| A conditional branch changes cast differently from its alternative | `CAST_BRANCH_STATE_DIVERGENCE` warning; later operation must resolve state explicitly |
