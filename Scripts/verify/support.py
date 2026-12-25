import argparse
import concurrent.futures
import hashlib
import json
import os
import shutil
import subprocess
import sys
import tempfile
import time
import traceback
from pathlib import Path

CHECKOUT = Path(__file__).resolve().parents[2]
EARS = {side: CHECKOUT / "Test Data" / "Input" / side / f"{side}.stl" for side in ("Left", "Right")}


def installed_command():
    name = "Scripts/Pinna2HRTF.exe" if os.name == "nt" else "bin/Pinna2HRTF"
    return CHECKOUT / ".venv" / name


def require(condition, message):
    if not condition:
        raise AssertionError(message)


def require_equal(actual, expected, subject):
    require(actual == expected, f"{subject}: expected {expected!r}, got {actual!r}")


def contents(folder):
    return {path.relative_to(folder).as_posix(): hashlib.sha256(path.read_bytes()).hexdigest()
            for path in sorted(folder.rglob("*")) if path.is_file()}


class Workspace:
    def __init__(self, command, folder, home):
        self.command = command
        self.folder = folder
        self.home = home
        self.folder.mkdir(parents=True)
        for name in ("Local", "Roaming"):
            (self.home / "AppData" / name).mkdir(parents=True, exist_ok=True)
        self.environment = {name: value for name, value in os.environ.items() if not name.startswith(("PINNA2HRTF_", "PYTHON", "OPENBLAS_"))}
        self.environment.update(HOME=str(self.home), USERPROFILE=str(self.home), APPDATA=str(self.home / "AppData" / "Roaming"),
                                LOCALAPPDATA=str(self.home / "AppData" / "Local"), XDG_CACHE_HOME=str(self.home / ".cache"), PYTHONDONTWRITEBYTECODE="1")

    def run(self, *arguments, stdin="", timeout_s=120):
        return subprocess.run([str(self.command), *map(str, arguments)], input=stdin, capture_output=True, text=True,
                              encoding="utf-8", errors="replace", cwd=self.folder, env=self.environment, timeout=timeout_s)

    def start(self, *arguments, **options):
        return subprocess.Popen([str(self.command), *map(str, arguments)], text=True, encoding="utf-8", errors="replace",
                                cwd=self.folder, env=self.environment, **options)

    def request(self, *arguments, **payload):
        completed = self.run(*arguments, stdin=json.dumps(payload))
        require(completed.returncode == 0, f"{' '.join(arguments)} failed: {completed.stderr.strip()[-600:]}")
        return json.loads(completed.stdout)

    def refused(self, *arguments, **payload):
        completed = self.run(*arguments, stdin=json.dumps(payload))
        require(completed.returncode != 0, f"{' '.join(arguments)} accepted a request it must refuse: {completed.stdout[:300]}")
        require_equal(completed.stdout, "", "stdout of a failed command")
        return json.loads(completed.stderr.strip().splitlines()[-1])["error"]


def run_checks(command, folder, home, checks, workers):
    def run_one(item):
        name, check = item
        started = time.monotonic()
        try:
            check(Workspace(command, folder / name.replace("_", " "), home))
            failure = None
        except AssertionError as error:
            failure = str(error)
        except Exception:
            failure = traceback.format_exc()
        return name, failure, time.monotonic() - started

    failed = 0
    with concurrent.futures.ThreadPoolExecutor(workers) as pool:
        for name, failure, elapsed_s in pool.map(run_one, checks.items()):
            failed += failure is not None
            print(f"{'FAIL' if failure else 'pass'}  {name.replace('_', ' ')} ({elapsed_s:.1f} s)", flush=True)
            if failure:
                print("      " + failure.strip().replace("\n", "\n      "), flush=True)
    return failed


def main(description, run, add_arguments=lambda parser: None):
    parser = argparse.ArgumentParser(description=description)
    parser.add_argument("--command", type=Path, default=installed_command(), help="Pinna2HRTF command to check, such as the one inside an installed app. Default: the one in .venv.")
    parser.add_argument("--keep", action="store_true", help="Keep the working folder. It is always kept when a check fails.")
    add_arguments(parser)
    options = parser.parse_args()
    command = options.command.expanduser().absolute()
    if not command.is_file():
        parser.error(f"There is no Pinna2HRTF command at {command}")
    folder = Path(tempfile.mkdtemp(prefix="pinna2hrtf verify ")).resolve()
    print(f"Checking {command}", flush=True)
    started = time.monotonic()
    failed = 1
    try:
        failed = run(command, folder, options)
    finally:
        if failed or options.keep:
            print(f"Files kept in {folder}")
        else:
            shutil.rmtree(folder)
    print(f"{f'{failed} failed' if failed else 'All checks passed'} in {time.monotonic() - started:.0f} s")
    sys.exit(1 if failed else 0)
