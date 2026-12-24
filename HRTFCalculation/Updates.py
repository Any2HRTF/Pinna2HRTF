import re
from urllib.parse import quote

from . import __version__

RELEASE_PAGE = "https://github.com/Any2HRTF/Pinna2HRTF/releases/tag/"
CHANNELS = ("alpha", "beta", "main")
INSTALLERS = {"macos": ("macos", ".dmg"), "windows": ("windows", ".exe")}
VERSION = re.compile(r"v?(\d+)\.(\d+)(?:\.(\d+))?(?:[-.]?(alpha|beta|a|b)[-.]?(\d+)?)?", re.IGNORECASE)


def parse_version(text):
    match = VERSION.fullmatch(text.strip())
    if match is None:
        return None
    major, minor, patch, stage, number = match.groups()
    channel = {"a": 0, "b": 1}[stage[0].lower()] if stage else 2
    return int(major), int(minor), int(patch or 0), channel, int(number or 1) if stage else 0


def has_installer(release, platform):
    name_part, suffix = INSTALLERS[platform]
    names = [str(asset.get("name", "")).lower() for asset in release.get("assets") or []]
    return any(name_part in name and name.endswith(suffix) for name in names)


def check(command):
    current = parse_version(__version__)
    channel = command.get("channel") or CHANNELS[current[3]]
    lowest = CHANNELS.index(channel)
    offers = []
    for release in command["releases"]:
        tag = release.get("tag_name") or ""
        version = parse_version(tag)
        if version is None or release.get("draft") or not has_installer(release, command["platform"]):
            continue
        release_channel = min(version[3], 1) if release.get("prerelease") else version[3]
        if version > current and release_channel >= lowest:
            offers.append((version, release_channel, tag))
    update = None
    if offers:
        _, release_channel, tag = max(offers)
        update = {"tag": tag, "version": tag.lstrip("vV"), "channel": CHANNELS[release_channel], "url": RELEASE_PAGE + quote(tag, safe="")}
    return {"current": __version__, "channel": channel, "update": update}
