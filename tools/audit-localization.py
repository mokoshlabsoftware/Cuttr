#!/usr/bin/env python3
"""Check Cuttr's embedded localization and preference color contracts."""
import csv
import re
import string
from pathlib import Path
from generate_localization_signature import load_used_ids, ALPHABET

ROOT = Path(__file__).resolve().parents[1]
APP = ROOT / 'src' / 'Cuttr.App'
TABLE = APP / 'Localization' / 'strings.csv'

def main():
    ids = load_used_ids(TABLE)
    with TABLE.open(encoding='utf-8', newline='') as stream:
        rows = list(csv.DictReader(stream))
    referenced = set()
    for source in APP.rglob('*.cs'):
        if 'obj' in source.parts or 'bin' in source.parts:
            continue
        text = source.read_text(encoding='utf-8-sig')
        referenced.update(re.findall(r'L\.(?:Get|Format|Binding)\("([A-Za-z0-9]{6})"', text))
    # The UI test deliberately requests one absent ID to check diagnostics.
    referenced.discard('AAAAAA')
    assert not referenced - ids, f'Undefined IDs: {referenced - ids}'
    formatter = string.Formatter()
    def placeholders(text):
        return sorted({field for _, field, _, _ in formatter.parse(text) if field is not None})
    for row in rows:
        number = 0
        for char in row['ID']:
            number = number * 62 + ALPHABET.index(char)
        assert number <= 0xffffffff, f'ID is not uint-backed: {row["ID"]}'
        assert row['English'].strip() and row['Context'].strip(), row['ID']
        expected = placeholders(row['English'])
        for language, text in list(row.items())[3:]:
            if text.strip():
                assert placeholders(text) == expected, f'{row["ID"]}: placeholder mismatch in {language}'
                # File-dialog filters must keep their patterns and order in translations.
                if '|*.' in row['English']:
                    assert text.split('|')[1::2] == row['English'].split('|')[1::2], f'{row["ID"]}: changed file patterns'
        assert '\ufffd' not in ''.join(row.values()), f'{row["ID"]}: invalid Unicode'
    for source in APP.rglob('*.xaml'):
        assert not re.search(r'#[0-9A-Fa-f]{6,8}\b', source.read_text(encoding='utf-8-sig')), f'Unaccounted color in {source}'
    print(f'PASS: {len(rows)} unique uint-backed IDs, references, UTF-8, CSV shape, placeholders, file filters, and XAML palette references.')
    for language in list(rows[0])[2:]:
        count = sum(bool(row[language].strip()) for row in rows)
        print(f'{language}: {count}/{len(rows)}; missing translations fall back to English.')

if __name__ == '__main__':
    main()
