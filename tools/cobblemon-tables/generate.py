"""Builds src/PKForge.Engine/Cobblemon/Data/cobblemon-ids.json from a Cobblemon source checkout.

    python3 tools/cobblemon-tables/generate.py "<Cobblemon source>/common/src/main"

Every id PKForge needs to read and write Cobblemon's Pokémon, taken from Cobblemon's own data:
species and their forms (data/cobblemon/species), moves, abilities and held items by their
official numbers (the Showdown data Cobblemon ships, whose `num` is the games' own index),
the held items Cobblemon names differently from Showdown (CobblemonItems.kt), and marks and
ribbons by their index number (data/cobblemon/marks, which is PKHeX's RibbonIndex).
Run it again for a new Cobblemon version.
"""
import json, os, re, sys, zipfile

main = sys.argv[1]
data = os.path.join(main, 'resources', 'data', 'cobblemon')
out = os.path.join(os.path.dirname(__file__), '..', '..', 'src', 'PKForge.Engine', 'Cobblemon', 'Data', 'cobblemon-ids.json')

def showdown_id(text):
    return re.sub(r'[^a-z0-9]', '', text.lower())

# Species: id (the file name) -> national number and forms (showdown form id -> name and the aspects that choose it).
# species_additions (other mods' forms) are not read: Cobblemon's own files only.
species = {}
for root, _, files in os.walk(os.path.join(data, 'species')):
    for f in files:
        if not f.endswith('.json'):
            continue
        d = json.load(open(os.path.join(root, f), encoding='utf-8'))
        forms = {showdown_id(form['name']): {'name': form['name'], 'aspects': form.get('aspects', [])}
                 for form in d.get('forms', []) if form.get('name')}
        # In the species file's order: Cobblemon shows the LAST form whose aspects a Pokémon has.
        species[f[:-5]] = {'dex': d['nationalPokedexNumber'], 'forms': forms}

# Showdown tables: the first `num` of each top-level entry.
zf = zipfile.ZipFile(os.path.join(data, 'showdown.zip'))

def numbers(name):
    text = zf.read(f'data/{name}.js').decode('utf-8')
    table, current = {}, None
    for line in text.splitlines():
        m = re.match(r'^  "?([a-z0-9]+)"?: \{', line)
        if m:
            current = m.group(1)
            continue
        m = re.match(r'^    num: (-?\d+),?$', line)
        if m and current and current not in table:
            n = int(m.group(1))
            if n > 0:
                table[current] = n
    return dict(sorted(table.items()))

moves, abilities, items = numbers('moves'), numbers('abilities'), numbers('items')

# Held items Cobblemon names differently from Showdown: heldItem("path", remappedName = "id").
kotlin = open(os.path.join(main, 'kotlin', 'com', 'cobblemon', 'mod', 'common', 'CobblemonItems.kt'), encoding='utf-8').read()
item_paths = {p: s for p, s in re.findall(r'heldItem\("([a-z0-9_]+)",\s*remappedName\s*=\s*"([a-z0-9]+)"', kotlin)}
# CobblemonHeldItemManager's own remaps of vanilla Minecraft items.
item_paths.update({'minecraft:bone': 'thickclub', 'minecraft:snowball': 'snowball', 'minecraft:gold_block': 'bignugget'})

# Marks and ribbons: cobblemon:<file> -> index number (PKHeX's RibbonIndex).
marks = {}
for f in sorted(os.listdir(os.path.join(data, 'marks'))):
    if f.endswith('.json'):
        d = json.load(open(os.path.join(data, 'marks', f), encoding='utf-8'))
        if 'indexNumber' in d:
            marks['cobblemon:' + f[:-5]] = d['indexNumber']

# Species features that make aspects (Cobblemon chooses a form by its aspects): the feature's NBT name ->
# its kind, aspect format and choices. A flag's aspect is its name; a choice's, its format with the choice.
features = {}
for folder in ('species_features', 'global_species_features'):
    root = os.path.join(data, folder)
    if not os.path.isdir(root):
        continue
    for f in sorted(os.listdir(root)):
        if not f.endswith('.json'):
            continue
        d = json.load(open(os.path.join(root, f), encoding='utf-8'))
        kind = d.get('type')
        if kind not in ('choice', 'weighted_choice', 'flag') or not d.get('isAspect', True) or not d.get('keys'):
            continue
        choices = d.get('choices', [])
        choices = [c if isinstance(c, str) else c.get('value') for c in choices]
        features[d['keys'][0]] = {
            'kind': 'flag' if kind == 'flag' else 'choice',
            'format': d.get('aspectFormat', '{{choice}}'),
            'choices': [c for c in choices if c],
        }

table = {
    'species': dict(sorted(species.items())),
    'features': dict(sorted(features.items())),
    'moves': moves, 'abilities': abilities, 'items': items,
    'itemPaths': dict(sorted(item_paths.items())), 'marks': marks,
}
with open(out, 'w', encoding='utf-8') as fp:
    json.dump(table, fp, ensure_ascii=False, separators=(',', ':'), sort_keys=False)
print(f"{len(species)} species, {len(moves)} moves, {len(abilities)} abilities, {len(items)} items, "
      f"{len(item_paths)} renamed items, {len(marks)} marks -> {os.path.normpath(out)}")
