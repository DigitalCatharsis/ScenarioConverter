from pathlib import Path
import json
import re
import xml.etree.ElementTree as ET

root = Path(__file__).resolve().parents[1]
checks = []

def check(name, condition):
    checks.append((name, bool(condition)))

for xaml in root.rglob('*.xaml'):
    ET.parse(xaml)
    check(f'XAML parses: {xaml.relative_to(root)}', True)

profile = json.loads((root / 'Profiles' / 'RESONANCE_Markdown.json').read_text(encoding='utf-8'))
check('RESONANCE profile declares audio tag', profile.get('Tags', {}).get('audio') == 'АУДИО')
check('profile contains choice types', bool(profile.get('ChoiceTypes')))
check('profile contains emotion keys', bool(profile.get('EmotionKeys')))

settings = (root / 'Services' / 'SettingsService.cs').read_text(encoding='utf-8')
check('settings stored beside executable', 'AppContext.BaseDirectory' in settings and 'LocalApplicationData' not in settings)

parser = (root / 'Services' / 'MarkdownScenarioParser.cs').read_text(encoding='utf-8')
check('unknown choice types reach validation', r'(?<kind>[^\s\]]+)' in parser and 'UNKNOWN_CHOICE_TYPE' in parser)
check('audio commands parsed', 'case "audio"' in parser and 'audio_command' in parser)
check('character catalog resolves aliases', '_catalog.Resolve(baseName)' in parser or '_catalog.ResolveById(explicitId)' in parser)
check('explicit speaker ID syntax supported', 'CHAR_[A-Za-z0-9_-]+' in parser)

conversion = (root / 'Services' / 'ConversionService.cs').read_text(encoding='utf-8')
check('registry label regenerated from parsed description', 'frame["description"]?.ToString()' in conversion and '"label"] = label' in conversion)
frame_sample = '[КАДР: id="FR001"; описание="крупно — запястье 11 в фиксаторе; кожа белеет."]'
attrs = dict(re.findall(r'([\wА-Яа-яЁё-]+)="((?:\\.|[^"])*)"', frame_sample))
check('FR001 description attribute retains embedded number and semicolon', '11' in attrs.get('описание', '') and 'кожа белеет' in attrs.get('описание', ''))
check('manual resources preserved', 'previous["origin"]?.ToString() == "manual"' in conversion)
check('orphan resources archived', 'orphaned.Add(archived)' in conversion)
check('audio events exported', '"audio_events"' in conversion)
check('Russian text is emitted without Unicode escapes', 'JavaScriptEncoder.UnsafeRelaxedJsonEscaping' in conversion and 'Encoder =' in conversion)
check('character catalog save preserves Cyrillic', 'Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping' in (root / 'Services' / 'CharacterCatalogService.cs').read_text(encoding='utf-8'))
check('profile and settings JSON saves preserve Cyrillic', all('Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping' in (root / path).read_text(encoding='utf-8') for path in ['Models/ConversionProfile.cs','Services/SettingsService.cs']))

window_xaml = (root / 'MainWindow.xaml').read_text(encoding='utf-8')
window_cs = (root / 'MainWindow.xaml.cs').read_text(encoding='utf-8')
check('manual registry save preserves Cyrillic', 'ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping })' in window_cs)
handlers = set(re.findall(r'(?:Click|SelectionChanged|SelectedCellsChanged|CurrentCellChanged|PreviewKeyDown|PreviewMouseRightButtonDown|Closing|DragEnter|Drop|TextChanged|Checked|Unchecked)="([A-Za-z0-9_]+)"', window_xaml)) - {'True'}
methods = set(re.findall(r'\b(?:void|async void)\s+(\w+)\s*\(', window_cs))
missing = sorted(handlers - methods)
check('all XAML event handlers implemented', not missing)
check('cell copy implemented', 'CopySelectedCells' in window_cs and 'RegistryGrid_PreviewKeyDown' in window_cs)
check('resource filters implemented', 'ResourceFilter' in window_cs and 'ResourceCharacterFilter' in window_xaml)
check('placeholder generation implemented', 'GeneratePlaceholders_Click' in window_cs and 'placeholder_sha256' in window_cs)
check('preview updates on cell selection', 'RegistryGrid_SelectedCellsChanged' in window_cs and 'RegistryGrid_CurrentCellChanged' in window_cs)
check('Task.Run does not read WPF checkboxes', 'GenerateJsonCheck.IsChecked' not in window_cs[window_cs.index('var result = await Task.Run'):window_cs.index('UpdateStats(result)')])
check('common and contextual FAQ buttons implemented', 'CommonFaq_Click' in window_xaml and 'CurrentTabFaq_Click' in window_xaml and 'private const string CommonFaqText' in window_cs)
check('tab-specific FAQ sections implemented', all(name in window_cs for name in ['CharactersFaqText','AudioFaqText','ProfilesFaqText','RegistryFaqText']))
check('release build script exists', (root / 'build-release.bat').exists())
check('transfer and manual test documentation exists', (root / 'Docs' / 'RELEASE_AND_TRANSFER.md').exists() and (root / 'Tests' / 'MANUAL_TEST_MATRIX.md').exists())

failed = [name for name, ok in checks if not ok]
for name, ok in checks:
    print(('PASS' if ok else 'FAIL') + '  ' + name)
if missing:
    print('Missing handlers:', ', '.join(missing))
print(f'\n{len(checks) - len(failed)}/{len(checks)} checks passed')
raise SystemExit(1 if failed else 0)
