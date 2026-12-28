"""Point the site and help pages at the product's identity renditions (PRODUCT-IDENTITY rule 8, CYRFLP-0139;
CONTEXT-HELP 0.7 section 12 and EXCHANGE-MARK 0.7 rule 14, CYRFLP-0151).

Idempotent; run after `dotnet run --project scripts/IconGen` and by scripts/help/finalize.py.
- Site pages (site/**/*.html outside site/help): the identity block's brand gets the `site.identity`
  rendition, site/assets/icon-256.png, once, with an empty alt (the name beside it is the reading).
- Help pages (site/help/<locale>/*.html): the `help.head` rendition, site/help/product-mark.svg, before the
  title on its line (CONTEXT-HELP 0.7 section 12: alt="" only when "CyrFlip" is already in the h1, else
  alt="CyrFlip"), and the favicon link to site/help/favicon.ico. For server-subject help pages
  (settings-exchangeserver.html, exchange-account-dialog.html), ensures "Media Exchange Server" appears
  in full in <title> and <h1> (EXCHANGE-MARK 0.7 rule 14) and keeps site/search-index.json in sync.
  Skipped while the generator has not written those files, so a page never links to a missing file.
The brand image is outside the translation fingerprint (scripts/site/sync-doc-quality.py body_hash), so adding it
moves no translation stamp. Only the elements named here are touched; nothing else in a page changes.
"""
import html as html_mod
import json
import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
DOCS = ROOT / "site"
HELP = DOCS / "help"
BRAND = '<span class="brand">'
BRAND_MARK = re.compile(r'<img class="brand-mark"[^>]*>')
PRODUCT_HEAD_RE = re.compile(r'<img class="product-head"[^>]*>')
H1_RE = re.compile(r'<h1>(.*?)</h1>', re.S)
TITLE_RE = re.compile(r'<title>(.*?)</title>', re.S)
SERVER_PAGES = {"settings-exchangeserver.html", "exchange-account-dialog.html"}
SERVER_NAME = "Media Exchange Server"


def _find_filedo_exe():
    if os.environ.get("FILEDO_CLI_DISABLE") == "1":
        return None
    for candidate in (
        os.environ.get("FILEDO_CLI_EXE"),
        shutil.which("filedo"),
        r"C:\GD\tc\SZA\_APP\filedo.exe",
        r"C:\GD\i\filedo.exe",
    ):
        if candidate and os.path.isfile(candidate):
            return candidate
    return None


def _filedo_list_paths(directory, name="*", recurse=True, file_type="file"):
    base = Path(directory)
    if os.environ.get("FILEDO_CLI_NO_SERVICE") != "1":
        exe = _find_filedo_exe()
        if exe:
            try:
                cmd = [exe, "list", str(base), "--name", name, "--type", file_type]
                if not recurse:
                    cmd += ["--depth", "1"]
                cmd += ["nohist", "--json"]
                proc = subprocess.run(cmd, capture_output=True, text=True, encoding="utf-8", check=False)
                if proc.returncode == 0:
                    lines = [ln.strip() for ln in proc.stdout.splitlines() if ln.strip()]
                    if lines and lines[-1].startswith("{"):
                        payload = json.loads(lines[-1])
                        data = payload.get("data") or {}
                        nums = payload.get("numbers") or {}
                        if (
                            data.get("answeredBy") == "index"
                            and not data.get("truncated")
                            and not data.get("incomplete")
                            and (nums.get("unreadableEntries") or 0) == 0
                        ):
                            rows = data.get("entries") if file_type != "file" else data.get("files")
                            if rows is not None:
                                return sorted(base / entry["path"] for entry in rows if entry and entry.get("path"))
            except Exception:
                pass
    matches = base.rglob(name) if recurse else base.glob(name)
    if file_type == "file":
        return sorted(p for p in matches if p.is_file())
    if file_type == "dir":
        return sorted(p for p in matches if p.is_dir())
    return sorted(matches)


def write(path, old, new):
    if new != old:
        path.write_bytes(new.encode("utf-8"))
        return 1
    return 0


def site(changed):
    if not (DOCS / "assets" / "icon-256.png").exists():
        print("apply-identity: site/assets/icon-256.png missing, site pages left alone")
        return changed
    for path in _filedo_list_paths(DOCS, name="*.html", recurse=True, file_type="file"):
        if HELP in path.parents:
            continue
        old = path.read_bytes().decode("utf-8")
        if BRAND not in old or BRAND_MARK.search(old):
            continue
        prefix = "../" * (len(path.relative_to(DOCS).parts) - 1)
        mark = '<img class="brand-mark" src="' + prefix + 'assets/icon-256.png" width="20" height="20" alt="">'
        changed += write(path, old, old.replace(BRAND, BRAND + mark, 1))
    return changed


def sync_search_index(updated_h1):
    search_path = DOCS / "search-index.json"
    if not updated_h1 or not search_path.exists():
        return 0
    old = search_path.read_bytes().decode("utf-8")
    rows = json.loads(old.lstrip("\ufeff"))
    touched = False
    for row in rows:
        for rel, h1_text in updated_h1.items():
            if row.get("url", "").endswith("/" + rel):
                if row.get("title") != h1_text or row.get("headings") != [h1_text]:
                    row["title"] = h1_text
                    row["headings"] = [h1_text]
                    touched = True
                break
    if not touched:
        return 0
    new = json.dumps(rows, ensure_ascii=False, indent=2) + "\n"
    return write(search_path, old, new)


def help_pages(changed):
    head, icon = HELP / "product-mark.svg", HELP / "favicon.ico"
    if not head.exists() or not icon.exists():
        print("apply-identity: site/help/product-mark.svg or favicon.ico missing (run scripts/IconGen), help pages left alone")
        return changed
    updated_h1 = {}
    for path in _filedo_list_paths(HELP, name="*.html", recurse=True, file_type="file"):
        if len(path.relative_to(HELP).parts) != 2:
            continue
        old = path.read_bytes().decode("utf-8")
        new = old
        if 'rel="icon"' not in new:
            new = new.replace('</head>', '<link rel="icon" href="../favicon.ico"></head>', 1)
        if path.name in SERVER_PAGES:
            h1_m = H1_RE.search(new)
            if h1_m and SERVER_NAME not in html_mod.unescape(h1_m.group(1)):
                new = H1_RE.sub(lambda m: '<h1>' + SERVER_NAME + ' - ' + m.group(1) + '</h1>', new, count=1)
            title_m = TITLE_RE.search(new)
            if title_m and SERVER_NAME not in html_mod.unescape(title_m.group(1)):
                new = TITLE_RE.sub(lambda m: '<title>' + SERVER_NAME + ' - ' + m.group(1) + '</title>', new, count=1)
        h1_m = H1_RE.search(new)
        h1_text = html_mod.unescape(h1_m.group(1)) if h1_m else ""
        if path.name in SERVER_PAGES and h1_text:
            updated_h1[path.relative_to(DOCS).as_posix()] = h1_text
        alt = "" if "CyrFlip" in h1_text else "CyrFlip"
        picture = '<img class="product-head" src="../product-mark.svg" width="32" height="32" alt="' + alt + '">'
        if PRODUCT_HEAD_RE.search(new):
            new = PRODUCT_HEAD_RE.sub(lambda _: picture, new, count=1)
        elif '<div class="title-row">' in new:
            new = new.replace('<div class="title-row">', '<div class="title-row">' + picture, 1)
        else:
            new = H1_RE.sub(lambda m: '<div class="title-row">' + picture + m.group(0) + '</div>', new, count=1)
        changed += write(path, old, new)
    changed += sync_search_index(updated_h1)
    return changed


def main():
    changed = help_pages(site(0))
    print("apply-identity: %d page(s) changed" % changed)
    return 0


if __name__ == "__main__":
    sys.exit(main())
