import hashlib
import json
import os
import shutil
import stat
import sys
import uuid
from contextlib import contextmanager
from pathlib import Path

DOTNET_EPOCH_TICKS = 621355968000000000


def json_digest(value):
    return hashlib.sha256(json.dumps(value, sort_keys=True, allow_nan=False).encode()).hexdigest()


def sha256(path):
    digest = hashlib.sha256()
    with Path(path).open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


_sha256_cache = None
_CACHE_LIMIT = 4096


def cache_folder():
    if os.name == "nt":
        base = Path(os.environ.get("LOCALAPPDATA") or Path.home() / "AppData" / "Local")
    elif sys.platform == "darwin":
        base = Path.home() / "Library" / "Caches"
    else:
        base = Path(os.environ.get("XDG_CACHE_HOME") or Path.home() / ".cache")
    return base / "Pinna2HRTF"


def _cache_file():
    return cache_folder() / "sha256-cache.json"


def _load_cache():
    global _sha256_cache
    if _sha256_cache is None:
        try:
            loaded = json.loads(_cache_file().read_text(encoding="utf-8"))
            _sha256_cache = loaded if isinstance(loaded, dict) else {}
        except (OSError, ValueError):
            _sha256_cache = {}
    return _sha256_cache


def _store_cache(cache):
    path = _cache_file()
    entries = dict(list(cache.items())[-_CACHE_LIMIT:])
    try:
        path.parent.mkdir(parents=True, exist_ok=True)
        replace_text(path, json.dumps(entries))
    except OSError:
        pass


def cached_sha256(path):
    """sha256 reused across processes while path, inode, size, mtime and ctime are unchanged."""
    resolved = Path(path).resolve()
    def identity():
        info = resolved.stat()
        return f"{resolved}|{info.st_ino}|{info.st_size}|{info.st_mtime_ns}|{info.st_ctime_ns}"
    key = identity()
    cache = _load_cache()
    digest = cache.get(key)
    if not isinstance(digest, str):
        digest = sha256(resolved)
        if identity() == key:
            cache[key] = digest
            _store_cache(cache)
    return digest


def file_identity(path):
    stat = Path(path).stat()
    return {"size": stat.st_size, "mtime": stat.st_mtime}


def windows_mesh_identity(path):
    try:
        info = os.stat(path)
        if not stat.S_ISREG(info.st_mode):
            return ""
        return f"{os.path.abspath(path).lower()}:{info.st_size}:{info.st_mtime_ns // 100 + DOTNET_EPOCH_TICKS}:{cached_sha256(path)}"
    except (OSError, ValueError, TypeError):
        return ""


def mac_mesh_identity_matches(saved, path):
    try:
        info = os.stat(path)
        *location, size, modified = saved.split("|")
        return "|".join(location) == os.path.normpath(path) and size == str(info.st_size) and abs(float(modified) - info.st_mtime) < 0.000001
    except (OSError, ValueError):
        return False


def mesh_identity_matches(saved, path):
    return mac_mesh_identity_matches(saved, path) or saved == windows_mesh_identity(path)


def replace_text(path, text):
    path = Path(path)
    staged = path.with_name(f".{path.name}.{uuid.uuid4().hex}.tmp")
    descriptor = os.open(staged, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o666)
    try:
        with os.fdopen(descriptor, "w", encoding="utf-8") as stream:
            stream.write(text)
        if path.exists():
            shutil.copymode(path, staged)
        os.replace(staged, path)
    finally:
        staged.unlink(missing_ok=True)


def write_json(path, document):
    replace_text(path, json.dumps(document, indent=2))


@contextmanager
def file_lock(path, blocking=True, optional=False):
    try:
        handle = open(path, "a+b")
    except OSError:
        if not optional:
            raise
        yield None
        return
    with handle:
        if os.name == "nt":
            import msvcrt
            handle.seek(0)
            lock = lambda: msvcrt.locking(handle.fileno(), msvcrt.LK_LOCK if blocking else msvcrt.LK_NBLCK, 1)
            def unlock():
                handle.seek(0)
                msvcrt.locking(handle.fileno(), msvcrt.LK_UNLCK, 1)
        else:
            import fcntl
            lock = lambda: fcntl.flock(handle.fileno(), fcntl.LOCK_EX if blocking else fcntl.LOCK_EX | fcntl.LOCK_NB)
            unlock = lambda: fcntl.flock(handle.fileno(), fcntl.LOCK_UN)
        try:
            lock()
        except OSError:
            if blocking:
                raise
            yield False
            return
        try:
            yield True
        finally:
            unlock()
