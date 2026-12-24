import re
from urllib.parse import quote

from . import __version__

RELEASE_PAGE = "https://github.com/Any2HRTF/Pinna2HRTF/releases/tag/"
DOWNLOADS = "https://github.com/Any2HRTF/Pinna2HRTF/releases/download/"
DIGEST = re.compile(r"sha256:([0-9a-f]{64})")
CHANNELS = ("alpha", "beta", "stable")
RENAMED_CHANNELS = {"main": "stable"}
INSTALLERS = {"macos": ("macos", ".dmg"), "windows": ("windows", ".exe")}
VERSION = re.compile(r"v?(\d+)\.(\d+)(?:\.(\d+))?(?:[-.]?(alpha|beta|a|b)[-.]?(\d+)?)?", re.IGNORECASE)


def parse_version(text):
    match = VERSION.fullmatch(text.strip())
    if match is None:
        return None
    major, minor, patch, stage, number = match.groups()
    channel = {"a": 0, "b": 1}[stage[0].lower()] if stage else 2
    return int(major), int(minor), int(patch or 0), channel, int(number or 1) if stage else 0


def find_installer(release, platform):
    name_part, suffix = INSTALLERS[platform]
    for asset in release.get("assets") or []:
        name = str(asset.get("name", "")).lower()
        if name_part in name and name.endswith(suffix):
            return asset
    return None


def verified_download(asset):
    url = str(asset.get("browser_download_url") or "")
    digest = DIGEST.fullmatch(str(asset.get("digest") or ""))
    size = asset.get("size")
    if not url.startswith(DOWNLOADS) or digest is None or not isinstance(size, int) or size <= 0:
        return None
    return {"url": url, "size": size, "sha256": digest.group(1)}


def check(command):
    current = parse_version(__version__)
    channel = command.get("channel") or CHANNELS[current[3]]
    channel = RENAMED_CHANNELS.get(channel, channel)
    lowest = CHANNELS.index(channel)
    offers = []
    for release in command["releases"]:
        tag = release.get("tag_name") or ""
        version = parse_version(tag)
        installer = find_installer(release, command["platform"])
        if version is None or release.get("draft") or installer is None:
            continue
        release_channel = min(version[3], 1) if release.get("prerelease") else version[3]
        if version > current and release_channel >= lowest:
            offers.append((version, release_channel, tag, installer))
    update = None
    if offers:
        _, release_channel, tag, installer = max(offers, key=lambda offer: offer[:3])
        update = {"tag": tag, "version": tag.lstrip("vV"), "channel": CHANNELS[release_channel], "url": RELEASE_PAGE + quote(tag, safe=""), "installer": verified_download(installer)}
    return {"current": __version__, "channel": channel, "update": update}
