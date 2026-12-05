from pathlib import Path
import re

root = Path(__file__).resolve().parents[1]
literal = re.compile(r'\$?"(?:\\.|[^"\\])*"')
for filename in ['MainWindow.Operator.cs', 'ImageReviewControl.cs']:
    path = root / filename
    text = path.read_text(encoding='utf-8-sig')
    start = text.find('    private static readonly Dictionary<string, string> VietnameseOperatorLabels')
    end = text.find('    private void ApplyOperatorLabels()', start) if start >= 0 else -1
    sections = [(0, start), (end, len(text))] if start >= 0 else [(0, len(text))]
    for left, right in reversed(sections):
        region = text[left:right]
        def wrap(match):
            token = match.group()
            line = region[region.rfind('\n', 0, match.start()) + 1:region.find('\n', match.end()) if '\n' in region[match.end():] else len(region)]
            if not any(ord(c) > 127 for c in token) or '.Replace(' in line or '_captureProfiles.Add(new CaptureProfile' in line:
                return token
            return 'UiText.Text(' + token + ')'
        region = literal.sub(wrap, region)
        text = text[:left] + region + text[right:]
    path.write_text(text, encoding='utf-8', newline='\r\n')
print('Localized operator and review messages.')
