import hashlib
import json
import re
import shutil
import uuid
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime
from pathlib import Path

from .FileIdentity import sha256, write_json
from .Outputs import DIRECTORIES, EDITOR_FOLDERS, MANIFEST_RELATIVE, STAGES, classify, fingerprint, may_redirect
from .SolverProjectFiles import EXPORT_RECORD, preprocessing_outputs


def setup_intermediates(root):
    for folder in (root / "Intermediates", root / "Intermediates/Left", root / "Intermediates/Right"):
        if folder.is_symlink() or folder.resolve() != folder:
            raise ValueError(f"Linked intermediate folder: {folder}")
        if folder.exists() and not folder.is_dir():
            raise ValueError(f"Expected an intermediate folder: {folder}")
        if folder.is_dir():
            for path in folder.iterdir():
                if classify(path.relative_to(root).as_posix()) == "Preprocessing":
                    yield path


def check_destinations(store, allow_generated=False):
    for path in setup_intermediates(store.root):
        entry = store.doc["Files"].get(path.relative_to(store.root).as_posix())
        if (allow_generated and entry and path.is_file() and not path.is_symlink()
                and not store.protected(path) and sha256(path).upper() == entry["Sha256"].upper()):
            continue
        raise FileExistsError(f"Reset Simulation setup outputs before continuing. Existing intermediate: {path}")
    for side in ("Left", "Right"):
        folder = store.root / "Projects" / side
        if folder.is_symlink() or folder.resolve() != folder or folder.exists():
            if allow_generated and folder.resolve() == folder and not folder.is_symlink():
                from .Preprocessing import inspect_previous_backup
                if inspect_previous_backup(folder, store.inputs)[0]:
                    continue
            raise FileExistsError(f"Reset Simulation setup outputs before continuing. Existing destination: {folder}")


def verified_sides(store):
    receipt = store.root / ".pinna2hrtf-preprocessing-inputs-v1.json"
    if not receipt.is_file() or receipt.is_symlink():
        return set()
    try:
        outputs = json.loads(receipt.read_bytes())["outputs"]
        return {side for side in ("Left", "Right") if outputs.get(side.lower()) and
                outputs[side.lower()] == preprocessing_outputs(store.root / "Projects" / side)}
    except (OSError, ValueError, KeyError, TypeError, AttributeError):
        return set()


def solver_result(path):
    if path.name == "Memory.txt":
        try:
            rows = [[float(value) for value in line.split()] for line in path.read_text(encoding="utf-8").splitlines()]
        except ValueError:
            return False
        return bool(rows) and all(len(row) == 3 for row in rows)
    with path.open("rb") as stream:
        header = stream.read(1024)
        stream.seek(max(0, path.stat().st_size - 1024))
        tail = stream.read()
    if path.name.endswith(".out"):
        return b"Start time:" in header and b"Mesh2HRTF" in header and b"End time:" in tail
    if path.name.endswith("_log.txt"):
        return b"NumCalc started:" in header and b"NumCalc ended:" in tail
    if path.name in ("pBoundary", "pEvalGrid", "vBoundary", "vEvalGrid"):
        lines = header.splitlines()
        if len(lines) < 4 or not lines[0].startswith(b"Mesh2HRTF ") or not lines[1].strip().isdigit():
            return False
        if not re.fullmatch(rb"\s*\d+\s+\d+\s*", lines[2]) or not tail.strip():
            return False
        for row in (lines[3], tail.rstrip().splitlines()[-1]):
            fields = row.split()
            if len(fields) != (7 if path.name == "vEvalGrid" else 3) or not fields[0].isdigit():
                return False
            try:
                for value in fields[1:]:
                    float(value)
            except ValueError:
                return False
        return True
    return False


def reset(store, boundary, recovery, preview):
    root = store.root
    start = STAGES.index(boundary or STAGES[0])
    setup = start <= STAGES.index("Preprocessing")
    result = dict(deleted=0, protectedInputs=0, modified=0, nonEmpty=0, errors=0, kept=[], messages=[])
    owned = store.doc["Files"]
    known = store.doc["Directories"]
    candidates = {}
    folders = set()
    sides = [root / "Projects" / side for side in ("Left", "Right")]
    external = root / ".pinna2hrtf/external-sofa-outputs.json"
    if external.is_symlink():
        raise ValueError("Linked SOFA ownership file")
    exports = json.loads(external.read_bytes()) if store.destination and external.is_file() else {}

    old_exports = exports.copy()

    def inspect(path, stage, required=False):
        if STAGES.index(stage) < start and not required:
            return
        if path in candidates:
            candidates[path] = stage
            return
        if path.resolve() != path or path.is_symlink() or not path.is_file():
            raise ValueError(f"Cannot reset a linked or special output: {path}")
        if store.protected(path):
            if required:
                raise ValueError(f"Cannot replace a protected input: {path}")
            result["protectedInputs"] += 1
            return
        candidates[path] = stage

    for relative, entry in owned.items():
        name = store.normalized(relative)
        if name.split("/")[0].casefold() in EDITOR_FOLDERS or not classify(name):
            continue
        path = store.safe(relative)
        if path is None:
            raise ValueError(f"Unsafe output path: {relative}")
        if path.exists():
            inspect(path, entry["Stage"])
    for filename in exports:
        path = Path(filename)
        if path.is_absolute() and path.is_relative_to(store.destination) and classify("HRTF/" + path.relative_to(store.destination).as_posix()) and path.exists():
            inspect(path, "Postprocessing")
    for relative, stage in known.items():
        if (STAGES.index(stage) >= start and classify(store.normalized(relative), DIRECTORIES)
                and relative.split("/")[0].casefold() not in EDITOR_FOLDERS):
            path = store.safe(relative)
            if path and path.is_dir() and not store.protected(path):
                folders.add(path)

    if start <= STAGES.index("Numcalc"):
        for side in sides:
            if side.resolve() != side or side.is_symlink():
                raise ValueError(f"Linked simulation folder: {side}")
            if not side.exists():
                continue
            if not side.is_dir() or setup and any(p.is_relative_to(side) or side.is_relative_to(p) for p in store.inputs):
                raise ValueError(f"Cannot replace simulation destination: {side}")
            def visit(folder):
                if setup:
                    folders.add(folder)
                for path in folder.iterdir():
                    name = path.relative_to(root).as_posix()
                    if may_redirect(path.lstat()) and (path.is_symlink() or path.resolve() != path):
                        raise ValueError(f"Linked simulation output: {path}")
                    if path.is_dir():
                        visit(path)
                    elif setup or classify(name) == "Numcalc":
                        inspect(path, classify(name) or "Preprocessing", True)
            visit(side)
    if setup:
        for path in setup_intermediates(root):
            inspect(path, "Preprocessing", True)

    verified = verified_sides(store) if start <= STAGES.index("Numcalc") else set()
    conflicts = []
    with ThreadPoolExecutor() as pool:
        hashes = dict(zip(candidates, pool.map(lambda path: fingerprint(path, candidates[path])["Sha256"], candidates)))
    for path, stage in candidates.items():
        relative = path.relative_to(root).as_posix() if path.is_relative_to(root) else str(path)
        expected = owned.get(relative, {}).get("Sha256") or exports.get(str(path))
        actual = hashes[path]
        if expected and (actual == expected.upper() or path.name == EXPORT_RECORD):
            continue
        parts = Path(relative).parts
        if (not expected and stage == "Numcalc" and len(parts) >= 5 and parts[0] == "Projects"
                and parts[1] in verified and (root.joinpath(*parts[:4]) / "NC.inp").is_file() and solver_result(path)):
            continue
        fixed_intermediate = (stage == "Preprocessing" and relative.startswith("Intermediates/")
                              and not relative.startswith("Intermediates/AcousticTorsoGrids/"))
        if not setup or not (any(path.is_relative_to(side) for side in sides) or fixed_intermediate):
            result["modified"] += 1
            result["kept"].append(relative)
            hashes.pop(path)
            owned.pop(relative, None)
            exports.pop(str(path), None)
            continue
        conflicts.append(relative)
    consent = [start, sorted((name, hashes[root / name]) for name in conflicts)]
    token = hashlib.sha256(json.dumps(consent).encode()).hexdigest()
    if recovery and recovery != token:
        raise ValueError("Outputs changed. Review the project before resetting again.")
    if conflicts and not recovery:
        result.update(conflicts=sorted(conflicts), recovery=token, errors=1,
                      messages=["Move conflicting files before resetting: " + ", ".join(conflicts[:5])])
        return result
    if preview:
        return result

    temporary = root / ".pinna2hrtf" / ("reset-" + uuid.uuid4().hex)
    recovered = root / "Recovered files" / (datetime.now().strftime("%Y-%m-%d %H-%M-%S") + "-" + uuid.uuid4().hex[:8])
    if conflicts and (recovered.resolve() != recovered or store.protected(recovered) or recovered.exists()):
        raise ValueError("Linked recovery folder")
    preserve = {root / name for name in conflicts}
    if setup:
        for side in sides:
            if any(path.is_relative_to(side) for path in preserve):
                preserve.update(path for path in candidates if path.is_relative_to(side))
    moved = []
    removed = []
    temporary.mkdir()
    staging = {temporary}
    try:
        for path, digest in hashes.items():
            local = path.is_relative_to(root)
            relative = path.relative_to(root) if local else Path("External SOFA") / path.relative_to(store.destination)
            if not local and path.stat().st_dev != temporary.stat().st_dev:
                holding = store.destination / temporary.name
                if holding not in staging:
                    holding.mkdir()
                    staging.add(holding)
                target = holding / relative
            else:
                target = (recovered if path in preserve else temporary) / relative
            target.parent.mkdir(parents=True, exist_ok=True)
            if target.resolve() != target or target.exists() or path.resolve() != path:
                raise ValueError(f"Output destination changed: {path}")
            path.rename(target)
            moved.append((path, target))
            if sha256(target).upper() != digest:
                raise ValueError(f"Output changed during reset: {path}")
            if local:
                owned.pop(relative.as_posix(), None)
            exports.pop(str(path), None)
        for folder in sorted(folders, key=lambda p: len(p.parts), reverse=True):
            if folder.resolve() != folder or folder.is_symlink():
                raise ValueError(f"Output directory changed: {folder}")
            if folder.is_dir() and not any(folder.iterdir()) and not any(p.is_relative_to(folder) for p in store.inputs):
                folder.rmdir()
                removed.append(folder)
                known.pop(folder.relative_to(root).as_posix(), None)
        if setup:
            check_destinations(store)
        if any(path.exists() for path in hashes):
            raise ValueError("Outputs changed during reset")
        if exports != old_exports:
            write_json(external, exports)
        write_json(root / MANIFEST_RELATIVE, store.doc)
    except Exception:
        for folder in reversed(removed):
            folder.mkdir(exist_ok=True)
        failures = []
        for path, target in reversed(moved):
            try:
                if path.exists() or path.is_symlink():
                    raise FileExistsError(path)
                target.rename(path)
            except OSError:
                failures.append(str(target))
        if exports != old_exports:
            write_json(external, old_exports)
        if failures:
            raise RuntimeError("Could not restore files. Originals kept at " + ", ".join(failures))
        raise
    result["deleted"] = len(moved) - len(preserve)
    if preserve:
        result["messages"].append(f"Moved {len(preserve)} files to {recovered}")
    for folder in staging:
        try:
            shutil.rmtree(folder)
        except OSError:
            result["messages"].append(f"Could not remove temporary files at {folder}")
    return result
