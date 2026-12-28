"""Finish a demo capture run: cross-links, termbase, discovery and site registries.

Run after Generate-Help.ps1 (or after all disjoint -Locale groups complete).
Only generated help pages and the documented help entries of shared registries are rewritten.
"""
import hashlib
import html
import json
import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
HELP = ROOT / 'site/help'

# PAGE-STYLE 3.19 / Sza.UiKit.Web 0.1.0 (CYRFLP-0163, CYRFLP-0190, CYRFLP-0420): additive CSS layer loaded after sza-kit.css and
# before help.css on all offline help pages (scriptless file:// invariant preserved: no <script> tag).
UIKIT_HELP_LINKS = (
    '<link rel="stylesheet" href="../uikit/tokens.css">'
    '<link rel="stylesheet" href="../uikit/glyphs.css">'
    '<link rel="stylesheet" href="../uikit/sza-uikit.css">'
)


def ensure_uikit_links(text):
    if UIKIT_HELP_LINKS in text:
        return text
    anchor = '<link rel="stylesheet" href="../sza-kit.css">'
    if anchor in text:
        return text.replace(anchor, anchor + UIKIT_HELP_LINKS, 1)
    return text


def _find_filedo_exe():
    if os.environ.get('FILEDO_CLI_DISABLE') == '1':
        return None
    for candidate in (
        os.environ.get('FILEDO_CLI_EXE'),
        shutil.which('filedo'),
        r'C:\GD\tc\SZA\_APP\filedo.exe',
        r'C:\GD\i\filedo.exe',
    ):
        if candidate and os.path.isfile(candidate):
            return candidate
    return None


def _filedo_list_paths(directory, name='*', recurse=True, file_type='file'):
    base = Path(directory)
    if os.environ.get('FILEDO_CLI_NO_SERVICE') != '1':
        exe = _find_filedo_exe()
        if exe:
            try:
                cmd = [exe, 'list', str(base), '--name', name, '--type', file_type]
                if not recurse:
                    cmd += ['--depth', '1']
                cmd += ['nohist', '--json']
                proc = subprocess.run(cmd, capture_output=True, text=True, encoding='utf-8', check=False)
                if proc.returncode == 0:
                    lines = [ln.strip() for ln in proc.stdout.splitlines() if ln.strip()]
                    if lines and lines[-1].startswith('{'):
                        payload = json.loads(lines[-1])
                        data = payload.get('data') or {}
                        nums = payload.get('numbers') or {}
                        if (
                            data.get('answeredBy') == 'index'
                            and not data.get('truncated')
                            and not data.get('incomplete')
                            and (nums.get('unreadableEntries') or 0) == 0
                        ):
                            rows = data.get('entries') if file_type != 'file' else data.get('files')
                            if rows is not None:
                                return sorted(base / entry['path'] for entry in rows if entry and entry.get('path'))
            except Exception:
                pass
    matches = base.rglob(name) if recurse else base.glob(name)
    if file_type == 'file':
        return sorted(p for p in matches if p.is_file())
    if file_type == 'dir':
        return sorted(p for p in matches if p.is_dir())
    return sorted(matches)


def _filedo_dir_total_bytes(directory):
    base = Path(directory)
    if os.environ.get('FILEDO_CLI_NO_SERVICE') != '1':
        exe = _find_filedo_exe()
        if exe:
            try:
                proc = subprocess.run(
                    [exe, 'sizes', str(base), '--depth', '1', 'nohist', '--json'],
                    capture_output=True, text=True, encoding='utf-8', check=False,
                )
                if proc.returncode == 0:
                    lines = [ln.strip() for ln in proc.stdout.splitlines() if ln.strip()]
                    if lines and lines[-1].startswith('{'):
                        payload = json.loads(lines[-1])
                        data = payload.get('data') or {}
                        nums = payload.get('numbers') or {}
                        if (
                            data.get('answeredBy') == 'index'
                            and not data.get('truncated')
                            and not data.get('incomplete')
                            and (nums.get('unreadableEntries') or 0) == 0
                            and nums.get('totalBytes') is not None
                        ):
                            return int(nums['totalBytes'])
            except Exception:
                pass
    return sum(p.stat().st_size for p in base.rglob('*') if p.is_file())


if '--uikit-only' in sys.argv:
    changed = 0
    pages = [p for p in _filedo_list_paths(HELP, '*.html', recurse=True) if len(p.relative_to(HELP).parts) == 2]
    for path in pages:
        old = path.read_text(encoding='utf-8')
        new = ensure_uikit_links(old)
        if new != old:
            path.write_text(new, encoding='utf-8', newline='\n')
            changed += 1
    print(f'Help UIKit CSS links synced: {changed} changed of {len(pages)} pages')
    raise SystemExit(0)
BASE = 'https://serzhyale.github.io/CyrFlip/'
deck = json.loads((ROOT / 'scripts/help/strings.json').read_text(encoding='utf-8'))
locales = list(deck['Help'])
inventory = json.loads((ROOT / 'help-map.json').read_text(encoding='utf-8-sig'))
rows = {row['id']: row for row in inventory['surfaces']}
titles = {}
captures = []
for locale in locales:
    localized = json.loads((HELP / locale / 'titles.json').read_text(encoding='utf-8'))
    for key, value in localized.items():
        titles.setdefault(key, {})[locale] = value
    capture = json.loads((HELP / locale / 'capture-info.json').read_text(encoding='utf-8'))
    captures.extend(capture['captures'])

relationships = {
    'settings.General': ['settings-form--settings-search-dialog', 'settings-transfer-dialog', 'backup-restore-dialog', 'welcome.0'],
    'settings.WindowsLanguages': ['layout-picker-dialog', 'hotkey-dialog'],
    'settings.Conversions': ['layout-conversion-dialog', 'hotkey-dialog'],
    'settings.Symbols': ['symbols-window'],
    'settings.Clipboard': ['clipboard-history-window', 'clipboard-history-search-window', 'exchange-export-dialog'],
    'clipboard-history-window': ['clipboard-history-search-window', 'settings.Hotkeys'],
    'settings.QuickNotes': ['quick-notes-window', 'exchange-export-dialog'],
    'settings.Translate': ['translation-dialog', 'translation-result-window', 'hotkey-dialog'],
    'settings.Launcher': ['launcher-scenario-dialog', 'yt-dlp-link-dialog', 'hotkey-dialog', 'scheduled-operations-window', 'scheduled-journal-window', 'scheduled-remote-window'],
    'scheduled-operations-window': ['scheduled-journal-window', 'scheduled-remote-window'],
    'settings.TrafficLight': ['traffic-light-window', 'traffic-light-quick-add-dialog', 'traffic-light-target-dialog'],
    'traffic-light-window': ['traffic-light-quick-add-dialog', 'traffic-light-target-dialog'],
    'settings.ExchangeServer': ['exchange-account-dialog'],
    'settings.About': ['support-bundle-dialog', 'welcome.0'],
    'settings-form': ['settings.General', 'settings.Hotkeys', 'settings.About'],
    'welcome-dialog': ['welcome.0'],
}
for step in range(5):
    relationships['welcome.' + str(step)] = ['settings.General'] + (['welcome.' + str(step + 1)] if step < 4 else [])
edges = {key: set() for key in rows}
for parent, children in relationships.items():
    for child in children:
        edges[parent].add(child)
        edges[child].add(parent)

purpose_pages = {
    'clipboard-history-window': 'settings.Clipboard', 'clipboard-history-search-window': 'settings.Clipboard',
    'quick-notes-window': 'settings.QuickNotes', 'symbols-window': 'settings.Symbols',
    'traffic-light-window': 'settings.TrafficLight', 'translation-result-window': 'settings.Translate',
    'launcher-scenario-dialog': 'settings.Launcher', 'exchange-account-dialog': 'settings.ExchangeServer',
}

# SITE-STRUCTURE 0.5 section 10 (CYRFLP-0146): a help page links the guide section that covers its screen, never the top
# of the manual. The map is the program's own (src/CyrFlip/GuideLinks.cs, its surface table), read here so the settings
# window and the help set cannot disagree; a page with no entry stops the run instead of linking the whole guide.
GUIDE_SECTIONS = dict(re.findall(r'\["([^"]+)"\]\s*=\s*"([^"]+)"', (ROOT / 'src/CyrFlip/GuideLinks.cs').read_text(encoding='utf-8-sig')))


def guide_section(surface_id):
    if surface_id not in GUIDE_SECTIONS:
        raise SystemExit('No guide section for help surface ' + surface_id + ': add it to src/CyrFlip/GuideLinks.cs')
    return GUIDE_SECTIONS[surface_id]

for surface in inventory['surfaces']:
    if surface['id'] in titles:
        surface['name'] = titles[surface['id']]['en']
    if edges[surface['id']]:
        surface['related'] = sorted(edges[surface['id']])
    if surface['form'] != 'page':
        continue
    for locale in locales:
        path = HELP / locale / (surface['help'] + '.html')
        page = path.read_text(encoding='utf-8')
        if surface['id'] == 'index':
            # Settings follow the existing pillar order; other windows follow their map order.
            pages = [r for r in inventory['surfaces'] if r['form'] == 'page' and r['id'] != 'index']
            pages.sort(key=lambda r: (0 if r['id'].startswith('settings.') else 1))
            links = ''.join('<li><a href="' + r['help'] + '.html">' + html.escape(titles[r['id']][locale]) + '</a></li>' for r in pages)
            page = re.sub(r'<ul>.*?</ul>', '<ul>' + links + '</ul>', page, flags=re.S)
        else:
            links = ['<a href="index.html">' + html.escape(deck['Help'][locale]) + '</a>']
            for related in sorted(edges[surface['id']]):
                target = rows[related]
                if target['form'] == 'page':
                    links.append('<a href="' + target['help'] + '.html">' + html.escape(titles[related][locale]) + '</a>')
            guide = BASE + (locale + '/' if locale in ('ru', 'uk') else '') + 'guide.html#' + guide_section(surface['id'])
            links += ['<a href="settings-hotkeys.html">' + html.escape(deck['Your shortcuts'][locale]) + '</a>',
                      '<a href="' + guide + '">' + html.escape(deck['Guide'][locale]) + '</a>',
                      '<a href="https://sza.od.ua/">SZA</a>']
            if surface['id'] in ('settings.Launcher', 'launcher-scenario-dialog', 'yt-dlp-link-dialog'):
                links.append('<a href="https://serzhyale.github.io/OneClickRunner/">OneClickRunner</a>')
            if surface['id'] in ('settings.ExchangeServer', 'exchange-account-dialog'):
                links += ['<a href="https://fastmediasorter.sza.od.ua/">FastMediaSorter Android</a>',
                          '<a href="https://serzhyale.github.io/FastMediaSorter_Lite/">FastMediaSorter Windows</a>']
            related = '<nav id="related"><h2>' + html.escape(deck['Related'][locale]) + '</h2>' + ' · '.join(links) + '</nav>'
            page = re.sub(r'<nav id="related">.*?</nav>', lambda _: related, page, flags=re.S)
            if surface['id'] in purpose_pages:
                parent = rows[purpose_pages[surface['id']]]
                parent_html = (HELP / locale / (parent['help'] + '.html')).read_text(encoding='utf-8')
                purpose = re.search(r'<section id="purpose">.*?<p>(.*?)</p>', parent_html, re.S).group(1)
                page = re.sub(r'(<section id="purpose">.*?<p>).*?(</p>)', lambda m: m[1] + purpose + m[2], page, count=1, flags=re.S)
        path.write_text(page, encoding='utf-8')

(ROOT / 'help-map.json').write_text(json.dumps(inventory, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
(HELP / 'titles.json').write_text(json.dumps(titles, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
(HELP / 'captures.json').write_text(json.dumps({'generator': 'scripts/help/Generate-Help.ps1', 'captures': captures}, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
termbase_path = ROOT / 'site/termbase.json'
termbase = json.loads(termbase_path.read_text(encoding='utf-8-sig'))
termbase['helpSurfaces'] = titles
termbase_path.write_text(json.dumps(termbase, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')

# Index links on each existing landing/guide surface. Keep the existing page body intact.
for locale in locales:
    if locale == 'en':
        continue
    path = ROOT / 'site' / locale / 'index.html'
    if not path.exists():  # every language has its own landing file (RU and UK are standalone pages too).
        continue
    page = path.read_text(encoding='utf-8-sig')
    snippet = '<p class="context-help-link"><a href="../help/' + locale + '/index.html">' + html.escape(deck['Help'][locale]) + '</a></p>'
    # The link goes with the newline written after it, so a second run puts back exactly what it took away.
    page = re.sub(r'<p class="context-help-link">.*?</p>\n?', '', page, flags=re.S)
    page = page.replace('</main>', snippet + '\n</main>', 1)
    path.write_text(page, encoding='utf-8')
path = ROOT / 'site/index.html'
page = path.read_text(encoding='utf-8-sig')
page = re.sub(r'<p class="context-help-link">.*?</p>\n?', '', page, flags=re.S)
snippet = '<p class="context-help-link"><a href="help/en/index.html">' + html.escape(deck['Help']['en']) + '</a></p>'
page = page.replace('</main>', snippet + '\n</main>', 1)
path.write_text(page, encoding='utf-8')
for locale in ('en', 'ru', 'uk'):
    path = ROOT / 'site' / ('' if locale == 'en' else locale) / 'guide.html'
    page = path.read_text(encoding='utf-8-sig')
    page = re.sub(r'<p class="context-help-link">.*?</p>\n?', '', page, flags=re.S)
    target =('help/' if locale == 'en' else '../help/') + locale + '/index.html'
    page = page.replace('</main>', '<p class="context-help-link"><a href="' + target + '">' + html.escape(deck['Help'][locale]) + '</a></p>\n</main>', 1)
    path.write_text(page, encoding='utf-8')

# The translation-freshness meta (DocumentationQualityTests) follows the source bodies these edits change.
def refresh_source_digest(source, translations):
    body = re.search(r'<body\b[^>]*>(.*)</body>', source.read_text(encoding='utf-8-sig'), re.S | re.I).group(1)
    body = re.split(r'<footer\b', body, flags=re.I)[0].replace('\r\n', '\n')
    body = re.sub(r'<!-- release-facts: .*?<!-- /release-facts -->', '', body, flags=re.S)
    body = re.sub(r'<img class="brand-mark"[^>]*>', '', body)  # scripts/site/apply-identity.py, not content
    digest = hashlib.sha256(body.encode('utf-8')).hexdigest()
    for path in translations:
        if not path.exists():
            continue
        page = path.read_text(encoding='utf-8-sig')
        page, count = re.subn(r'(name="source-sha256" content=")[0-9a-f]+(")', lambda m: m.group(1) + digest + m.group(2), page, count=1)
        if count:
            path.write_text(page, encoding='utf-8')

refresh_source_digest(ROOT / 'site/index.html', [ROOT / 'site' / locale / 'index.html' for locale in locales if locale != 'en'])
refresh_source_digest(ROOT / 'site/guide.html', [ROOT / 'site' / locale / 'guide.html' for locale in ('ru', 'uk')])

for locale, filename in [('en', 'README.md'), ('ru', 'README_RU.md'), ('uk', 'README_UK.md')]:
    path = ROOT / filename
    page = path.read_text(encoding='utf-8-sig')
    # The block is appended with one leading newline; taking that newline away with it keeps a rerun from adding one.
    page = re.sub(r'\n<!-- S0075 -->.*?<!-- /S0075 -->\n', '', page, flags=re.S)
    page += '\n<!-- S0075 -->\n' + deck['Help is available offline. Press F1 in a CyrFlip window or use its help button.'][locale] + ' [' + deck['Help'][locale] + '](' + BASE + 'help/' + locale + '/index.html).\n<!-- /S0075 -->\n'
    path.write_text(page, encoding='utf-8')

# PRODUCT-IDENTITY rule 8 / CONTEXT-HELP 0.6 item Q: the product's picture and favicon on every help page, and the
# brand picture on the site pages this run touched. One script holds the rule for both paths (CYRFLP-0139).
import importlib.util
_spec = importlib.util.spec_from_file_location('apply_identity', ROOT / 'scripts/site/apply-identity.py')
_identity = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(_identity)
_identity.main()

# Published addresses and search entries are generated from the same page list.
all_pages = sorted(p.relative_to(ROOT / 'site').as_posix() for p in _filedo_list_paths(HELP, '*.html', recurse=True))
# CONTEXT-HELP 0.2 item G (DOC-EXTERNAL-QUALITY 0.13 item O): a help page is out of the sitemap and carries
# noindex, and robots.txt does not block it. The generator writes the tag; this keeps every page holding it.
NOINDEX = '<meta name="robots" content="noindex">'
for page in all_pages:
    path = ROOT / 'site' / page
    text = path.read_text(encoding='utf-8')
    updated = ensure_uikit_links(text)
    if NOINDEX not in updated:
        updated, count = re.subn(r'(<meta name="referrer" content="no-referrer">)', lambda m: m.group(1) + NOINDEX, updated, count=1)
        if not count:
            updated = updated.replace('<head>', '<head>' + NOINDEX, 1)
    if updated != text:
        path.write_text(updated, encoding='utf-8', newline='\n')
sitemap_path = ROOT / 'site/sitemap.xml'
sitemap = sitemap_path.read_text(encoding='utf-8-sig')
sitemap = re.sub(r'\s*<url><loc>' + re.escape(BASE) + r'help/.*?</loc>(?:<lastmod>[^<]*</lastmod>)?</url>', '', sitemap)
sitemap_path.write_text(sitemap, encoding='utf-8')
search_path = ROOT / 'site/search-index.json'
search = [row for row in json.loads(search_path.read_text(encoding='utf-8-sig')) if '/help/' not in row['url']]
for page in all_pages:
    locale = page.split('/')[1]
    text = (ROOT / 'site' / page).read_text(encoding='utf-8')
    title = html.unescape(re.search(r'<h1>(.*?)</h1>', text).group(1))
    search.append({'url': BASE + page, 'lang': locale, 'title': title, 'description': deck['Help is available offline. Press F1 in a CyrFlip window or use its help button.'][locale], 'headings': [title]})
search_path.write_text(json.dumps(search, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
held_path = ROOT / 'site/site-held-addresses.jsonl'
held = [json.loads(line) for line in held_path.read_text(encoding='utf-8-sig').splitlines() if line.strip()]
held = [row for row in held if not row['path'].startswith('help/')]
for locale, filename in [('en', 'README.md'), ('ru', 'README_RU.md'), ('uk', 'README_UK.md')]:
    held.append({'path': 'help/' + locale + '/index.html', 'anchor': '', 'held_by': [{'surface': 'README', 'file': filename}]})
held_path.write_text('\n'.join(json.dumps(row, ensure_ascii=False) for row in held) + '\n', encoding='utf-8')

registry_path = ROOT / 'dev/DOCUMENT_REGISTRY.jsonl'
registry = [json.loads(line) for line in registry_path.read_text(encoding='utf-8-sig').splitlines() if line.strip()]
registry = [row for row in registry if not row['file'].startswith('site/help/')]
known = {row['file'] for row in registry}
for filename in ['site/' + page for page in all_pages] + ['DOCS_SURFACES.md']:
    if filename not in known:
        registry.append({'file': filename, 'topic': 'context help', 'area': 'in-app help', 'triggers': ['window, control, help copy or locale changes'], 'role': 'render' if filename.endswith('.html') else 'source'})
registry_path.write_text('\n'.join(json.dumps(row, ensure_ascii=False) for row in sorted(registry, key=lambda row: row['file'])) + '\n', encoding='utf-8')

def _filedo_hash_dir_map(directory):
    exe = _find_filedo_exe()
    if not exe:
        return {}
    try:
        proc = subprocess.run(
            [exe, 'hash', str(directory), 'nohist', '--json'],
            capture_output=True, text=True, encoding='utf-8', check=False,
        )
        if proc.returncode != 0:
            return {}
        lines = [ln.strip() for ln in proc.stdout.splitlines() if ln.strip()]
        if not lines or not lines[-1].startswith('{'):
            return {}
        payload = json.loads(lines[-1])
        files = (payload.get('data') or {}).get('files') or []
        out = {}
        base = Path(directory).resolve()
        for entry in files:
            rel = entry.get('path')
            digest = entry.get('hash')
            if rel and digest:
                full = (base / rel).resolve()
                out[str(full).lower()] = digest.lower()
        return out
    except Exception:
        return {}


def _filedo_hash_file(path, cache):
    key = str(Path(path).resolve()).lower()
    if key in cache:
        return cache[key]
    exe = _find_filedo_exe()
    if exe:
        try:
            proc = subprocess.run(
                [exe, 'hash', str(path), 'nohist', '--json'],
                capture_output=True, text=True, encoding='utf-8', check=False,
            )
            if proc.returncode == 0:
                lines = [ln.strip() for ln in proc.stdout.splitlines() if ln.strip()]
                if lines and lines[-1].startswith('{'):
                    digest = ((json.loads(lines[-1]).get('data') or {}).get('hash') or '').lower()
                    if digest:
                        cache[key] = digest
                        return digest
        except Exception:
            pass
    digest = hashlib.sha256(Path(path).read_bytes()).hexdigest()
    cache[key] = digest
    return digest


# Rung 2: capture inputs and images are held by byte digests. The gate detects stale UI inputs.
modern_inputs = [
    p for p in _filedo_list_paths(ROOT / 'src/CyrFlip.Modern', '*.cs', recurse=True)
    if 'bin' not in p.relative_to(ROOT / 'src/CyrFlip.Modern').parts
    and 'obj' not in p.relative_to(ROOT / 'src/CyrFlip.Modern').parts
]
inputs = _filedo_list_paths(ROOT / 'src/CyrFlip', '*.cs', recurse=False) + modern_inputs + [
    ROOT / 'tests/CyrFlip.Tests/HelpArtifacts.cs',
    ROOT / 'tests/CyrFlip.Tests/ThemeCoverageTests.cs',
    ROOT / 'tests/CyrFlip.Modern.Tests/ModernHelpArtifacts.cs',
]
_hash_cache = {}
_hash_cache.update(_filedo_hash_dir_map(HELP))
_hash_cache.update(_filedo_hash_dir_map(ROOT / 'src/CyrFlip'))
_modern_dir = ROOT / 'src/CyrFlip.Modern'
if _modern_dir.is_dir():
    for _sub in _filedo_list_paths(_modern_dir, '*', recurse=False, file_type='dir'):
        if _sub.name not in ('bin', 'obj'):
            _hash_cache.update(_filedo_hash_dir_map(_sub))
freshness = {'inputs': {p.relative_to(ROOT).as_posix(): _filedo_hash_file(p, _hash_cache) for p in sorted(inputs)},
             'images': {p.relative_to(ROOT).as_posix(): _filedo_hash_file(p, _hash_cache) for p in _filedo_list_paths(HELP, '*.png', recurse=True)}}
(HELP / 'freshness.json').write_text(json.dumps(freshness, indent=2) + '\n', encoding='utf-8')
size = _filedo_dir_total_bytes(HELP)
if size > 128 * 1024 * 1024:
    raise SystemExit('Help exceeds the 128 MiB uncompressed budget')
print(f'Help finalized: {len(all_pages)} pages, {len(captures)} captures, {size / 1024 / 1024:.1f} MiB')
