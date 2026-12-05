from pathlib import Path
import re
import xml.etree.ElementTree as ET

root = Path(__file__).resolve().parents[1]
xml = ET.parse(root / 'MainWindow.xaml').getroot()
excluded = {'Window_Loaded', 'Window_Closing', 'Window_SizeChanged',
            'NavigationBar_MouseLeftButtonDown', 'MinimizeWindowButton_Click', 'CloseWindowButton_Click'}
handlers = {value for element in xml.iter() for key, value in element.attrib.items()
            if value.endswith(('_Click', '_SelectionChanged', '_ValueChanged', '_TextChanged',
                               '_Changed', '_KeyDown', '_PreviewKeyDown', '_MouseLeftButtonUp',
                               '_PreviewMouseDown', '_PreviewMouseUp'))} - excluded
handlers.add('LightChip_Click')
for filename in ['MainWindow.xaml.cs', 'MainWindow.Devices.cs']:
    path = root / filename
    text = path.read_text(encoding='utf-8-sig')
    for handler in sorted(handlers):
        if f'ForwardDisplayAction(nameof({handler})' in text:
            continue
        pattern = rf'(    private (?:async )?void {re.escape(handler)}\(object\?? sender, [^\r\n]+? e\))\s*(\{{|=>\s*([^\r\n]+);)'
        def insert(match):
            check = f'        if (ForwardDisplayAction(nameof({handler}), sender, e)) return;'
            if match[2] == '{':
                return match[1] + '\n    {\n' + check
            return match[1] + '\n    {\n' + check + '\n        ' + match[3] + ';\n    }'
        text, count = re.subn(pattern, insert, text, count=1)
    path.write_text(text, encoding='utf-8', newline='\r\n')
print(f'Wired {len(handlers)} shared UI actions.')
