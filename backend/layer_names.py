"""ASCII display names without changing prompt text or layer identity."""
import unicodedata


def ascii_layer_name(value):
    if value.isascii() or not value:
        return value
    name = unicodedata.normalize('NFKD', value).encode('ascii', 'ignore').decode('ascii')
    return name if name.strip() else 'Layer'


def normalize_layer_names(doc):
    if not doc.get('layerWorkspace'):
        for entry in doc.get('layers', []) + doc.get('layerFolders', []):
            entry['name'] = ascii_layer_name(entry['name'])

    def normalize_entry(entry):
        if entry.get('layerName') is not None:
            entry['layerName'] = ascii_layer_name(entry['layerName'])
        if entry.get('displayName') is not None:
            entry['displayName'] = ascii_layer_name(entry['displayName'])
        elif entry.get('prompt') and ascii_layer_name(entry['prompt']) != entry['prompt']:
            entry['displayName'] = ascii_layer_name(entry['prompt'])
        if entry.get('region'):
            normalize_entry(entry['region'])

    for collection in ('results', 'outputs', 'sourceRegions', 'partRegions'):
        for entry in doc.get(collection, []):
            normalize_entry(entry)
