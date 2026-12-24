#!/usr/bin/env python3
"""Build the website with the documentation of every release and of main."""
import argparse
import html
import io
import re
import shutil
import subprocess
import sys
import tarfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT))
from HRTFCalculation.Updates import CHANNELS, parse_version

FIRST_VERSION = (2, 0, 0, CHANNELS.index("stable"), 0)
SHARED_FILES = ("versions.css", "versions.js", "copy.js")
REDIRECT = """<!doctype html>
<html lang="en">
<head>
  <meta charset="utf-8">
  <title>Pinna2HRTF docs</title>
  <link rel="canonical" href="{target}">
  <script>location.replace("{target}" + location.search + location.hash);</script>
  <meta http-equiv="refresh" content="0; url={target}">
</head>
<body><p><a href="{target}">Open the documentation</a></p></body>
</html>
"""


def git(*arguments):
    return subprocess.run(["git", "-C", str(ROOT), *arguments], check=True, capture_output=True).stdout


def documented_releases():
    releases = []
    for tag in git("tag", "--list", "v*").decode().split():
        version = parse_version(tag)
        if version and version >= FIRST_VERSION:
            releases.append((version, tag))
    releases.sort(reverse=True)
    latest = next((version for version, _ in releases if CHANNELS[version[3]] == "stable"), None)
    if latest is None:
        raise SystemExit("No release tag from v2.0.0 on was found. Fetch the tags first.")
    return [(version, tag) for version, tag in releases if CHANNELS[version[3]] == "stable" or version > latest], latest


def label(version, tag):
    if CHANNELS[version[3]] == "stable" and version[2] == 0:
        return f"{version[0]}.{version[1]}"
    return tag.lstrip("v")


def export_tag(tag, destination):
    with tarfile.open(fileobj=io.BytesIO(git("archive", tag, "website"))) as archive:
        archive.extractall(destination, filter="data")
    return destination / "website"


def add_docs(source, destination):
    pages = sorted((source / "docs").glob("*.html"))
    shutil.copytree(source / "docs", destination)
    css = (source / "styles.css").read_text(encoding="utf-8")
    docs_css = (source / "docs/styles.css").read_text(encoding="utf-8")
    contents = [page.read_text(encoding="utf-8") for page in pages]
    used = set(re.findall(r"assets/[\w./-]+", "\n".join([css, docs_css, *contents])))
    for name in used | {"favicon-macos.png"}:
        target = destination / name
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(source / name, target)
    (destination / "site.css").write_text(css, encoding="utf-8")
    (destination / "styles.css").write_text(docs_css.replace("../assets/", "assets/"), encoding="utf-8")
    for page, text in zip(pages, contents):
        text = text.replace("../index.html", "@home@").replace("../styles.css", "site.css").replace("../", "").replace("@home@", "../../index.html")
        (destination / page.name).write_text(text, encoding="utf-8")
    return {page.name for page in pages}


def add_switch(folder, page, current, versions):
    links = []
    for name, note, pages in versions:
        target = f"../{name}/{page if page in pages else 'index.html'}"
        selected = ' aria-current="true"' if name == current else ""
        detail = f" <small>{html.escape(note)}</small>" if note else ""
        links.append(f'<li><a href="{html.escape(target)}"{selected}><span>{html.escape(name)}</span>{detail}</a></li>')
    switch = f'<details class="docs-version"><summary><span><span class="docs-version-word">Version </span>{html.escape(current)}</span></summary><ul>{"".join(links)}</ul></details>'
    path = folder / page
    text = path.read_text(encoding="utf-8")
    for marker, addition in (("</head>", '  <link rel="stylesheet" href="../versions.css?v=3">\n'), ("</header>", f"  {switch}\n  "), ("</body>", '  <script src="../versions.js?v=2"></script>\n')):
        if text.count(marker) != 1:
            raise SystemExit(f"{path} needs exactly one {marker}")
        text = text.replace(marker, addition + marker)
    path.write_text(text, encoding="utf-8")


def build(output):
    website = ROOT / "website"
    releases, latest = documented_releases()
    shutil.copytree(website, output, ignore=lambda folder, names: ["docs"] if Path(folder) == website else [])
    docs = output / "docs"
    docs.mkdir()
    for name in SHARED_FILES:
        shutil.copy2(website / "docs" / name, docs / name)
    versions = [("main", "in development", add_docs(website, docs / "main"))]
    latest_name = None
    exports = output.parent / (output.name + "-tags")
    try:
        for version, tag in releases:
            name = label(version, tag)
            exports.joinpath(tag).mkdir(parents=True)
            pages = add_docs(export_tag(tag, exports / tag), docs / name)
            versions.append((name, "latest" if version == latest else "", pages))
            if version == latest:
                latest_name, latest_pages = name, pages
    finally:
        shutil.rmtree(exports, ignore_errors=True)
    for name, _, pages in versions:
        for page in pages:
            add_switch(docs / name, page, name, versions)
    for page in latest_pages | versions[0][2]:
        target = f"{latest_name if page in latest_pages else 'main'}/{page}"
        (docs / page).write_text(REDIRECT.format(target=target), encoding="utf-8")
    print("Documentation versions:", ", ".join(f"{name} ({note})" if note else name for name, note, _ in versions))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path, help="new folder for the finished website")
    arguments = parser.parse_args()
    if arguments.output.exists():
        parser.error(f"{arguments.output} already exists")
    build(arguments.output.resolve())
