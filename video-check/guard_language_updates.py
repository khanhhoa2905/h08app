from pathlib import Path
root = Path(__file__).resolve().parents[1]
path = root / 'MainWindow.xaml.cs'
text = path.read_text(encoding='utf-8-sig')
start = text.index('    private void ApplyLanguage(string language)')
body_start = text.index('{', start)
end = text.index('    private string T(', body_start)
body = text[body_start + 1:end].rstrip()
assert body.endswith('}')
body = body[:-1].rstrip()
body += '\n        LanguageComboBox.SelectedIndex = language == "en" ? 1 : 0;'
new = '{\n        var wasSynchronizing = _synchronizingSharedUi;\n        _synchronizingSharedUi = true;\n        try\n        {\n'
new += '\n'.join('    ' + line if line else '' for line in body.splitlines())
new += '\n        }\n        finally { _synchronizingSharedUi = wasSynchronizing; }\n    }\n\n'
text = text[:body_start] + new + text[end:]
path.write_text(text, encoding='utf-8', newline='\r\n')
print('Language updates no longer emit device actions.')
