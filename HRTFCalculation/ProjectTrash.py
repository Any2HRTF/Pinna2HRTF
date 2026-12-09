import os
import subprocess
import sys
from pathlib import Path

from .Config import settings_text
from .Outputs import protected_inputs, sofa_folder


def execute(command):
    path = Path(command["path"])
    if not path.is_absolute() or not path.is_dir() or path.is_symlink():
        raise ValueError("Choose an existing project folder")
    path = path.resolve()
    protected = [Path.home(), Path(__file__).resolve().parent, *(Path(item).resolve() for item in command.get("protected", []) if item)]
    protected.extend(Path.home() / name for name in ("Documents", "Desktop", "Downloads", "Pictures", "Movies", "Music", "Library",
                                                     "Public", "Applications", "Library/Mobile Documents"))
    if os.name != "nt":
        protected.extend(Path(name).resolve() for name in ("/Users", "/Volumes", "/Applications", "/System", "/Library", "/private", "/tmp", "/var"))
    if path == path.parent or os.path.ismount(path) or any(item.is_relative_to(path) for item in protected):
        raise ValueError("The project is saved in a protected location.")
    for other in command.get("other_projects", []):
        root = Path(other.get("save_location") or "").resolve() if other.get("save_location") else None
        if root is not None and (root.is_relative_to(path) or path.is_relative_to(root)):
            raise ValueError(f"The folder contains or is inside the project “{other.get('name', '')}”.")
        for dependency in (*protected_inputs(other.get("config") or {}), sofa_folder(other.get("config") or {})):
            referenced = Path(dependency).resolve() if dependency else None
            if referenced is not None and (referenced.is_relative_to(path) or referenced.is_dir() and path.is_relative_to(referenced)):
                raise ValueError(f"The project “{other.get('name', '')}” uses inputs or results in this folder.")
    revision = command.get("settings_revision")
    if revision is not None:
        verify_registered_project(path, revision)
    if not command.get("owned") and not any((path / name).exists() for name in (".pinna2hrtf", "Project Settings.yaml", ".pinna2hrtf_native_run.yaml", ".pinna2hrtf-preprocessing-signature")):
        raise ValueError("The folder has no Pinna2HRTF project data, so it is not moved to Trash.")
    stat = path.stat()
    identity = f"{stat.st_dev:08X}:{stat.st_ino:016X}"
    if command["action"] == "recycle-plan":
        return {"path": str(path), "identity": identity}
    if command["identity"] != identity:
        raise ValueError("The project folder changed after confirmation")
    if os.name == "nt":
        from ctypes import windll
        if windll.kernel32.GetDriveTypeW(path.anchor) != 3:
            raise ValueError("Recycling needs a local fixed drive")
        system = Path(os.environ["SystemRoot"]) / "System32/WindowsPowerShell/v1.0/powershell.exe"
        env = dict(os.environ, PINNA_RECYCLE_PATH=str(path), PINNA_RECYCLE_ID=identity,
                   PINNA_RECYCLE_HELPER=str(Path(__file__).with_name("ShellRecycle.cs")))
        script = "$ErrorActionPreference = 'Stop'; Add-Type -Path $env:PINNA_RECYCLE_HELPER; [ShellRecycle]::Recycle($env:PINNA_RECYCLE_PATH, $env:PINNA_RECYCLE_ID)"
        subprocess.run([system, "-NoProfile", "-NonInteractive", "-STA", "-Command", script], env=env, check=True)
    elif sys.platform == "darwin":
        script = """function run(args) {
            ObjC.import('Foundation')
            const error = Ref()
            if (!$.NSFileManager.defaultManager.trashItemAtURLResultingItemURLError($.NSURL.fileURLWithPath(args[0]), null, error))
                throw Error(ObjC.unwrap(error[0].localizedDescription))
        }"""
        subprocess.run(["/usr/bin/osascript", "-l", "JavaScript", "-e", script, str(path)], stdout=subprocess.DEVNULL, check=True)
    else:
        raise ValueError("System Trash requires macOS or Windows")
    return {"recycled": str(path)}


def verify_registered_project(folder: Path, revision: str) -> None:
    import hashlib
    import yaml

    settings = folder / "Project Settings.yaml"
    message = "The saved project settings could not be matched to this folder."
    if settings.is_symlink() or not settings.is_file():
        raise ValueError(message)
    original = settings.read_bytes()
    if not isinstance(revision, str) or hashlib.sha256(original).hexdigest() != revision.casefold():
        raise ValueError(message)
    try:
        document = yaml.safe_load(settings_text(original))
        output = document.get("paths", {}).get("output_dir")
        if not isinstance(output, str) or not Path(output).is_absolute() or Path(output).resolve() != folder:
            raise ValueError(message)
    except (AttributeError, OSError, TypeError, yaml.YAMLError) as error:
        raise ValueError(message) from error
