import hashlib
import json
import os
import shutil
import subprocess
import sys
from pathlib import Path

os.environ["OPENBLAS_NUM_THREADS"] = "1"

import numpy as np
import trimesh
import yaml

from support import EARS, contents, main, require, require_equal, run_checks

CHECKS = {}
SETTINGS = "Project Settings.yaml"


def check(function):
    CHECKS[function.__name__] = function
    return function


def new_project(workspace, name="Ear Projekt ä"):
    folder = workspace.folder / name
    ear = folder / "Input" / "Right ear.stl"
    ear.parent.mkdir(parents=True)
    shutil.copy2(EARS["Right"], ear)
    config = workspace.request("project", "defaults")["config"]
    config["paths"].update(output_dir=str(folder), right_ear=str(ear))
    saved = workspace.request("project", "save", path=str(folder / SETTINGS), config=config, revision=None)
    return folder, config, saved["revision"]


def write(path, text):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(text, encoding="utf-8")
    return path


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


@check
def failures_use_stderr_and_exit_status(workspace):
    require(workspace.run("--version").stdout.startswith("Pinna2HRTF "), "--version prints no version")
    require(workspace.run("no-such-command").returncode != 0, "an unknown command succeeded")
    require_equal(workspace.refused("project", "load", path=str(workspace.folder / "missing.yaml")), "FileNotFoundError", "error for a missing file")
    broken = workspace.run("hrtf", stdin="not json")
    require(broken.returncode != 0 and broken.stdout == "", "broken JSON was not refused cleanly")
    require_equal(json.loads(broken.stderr)["error"], "JSONDecodeError", "error for broken JSON")


@check
def workers_answer_every_line_and_survive_errors(workspace):
    for worker in ("status-worker", "geometry-worker", "mesh-worker", "hrtf-worker"):
        lines = ['{"action": "unknown"}', "not json", '{"action": "unknown"}', '{"action": "shutdown"}', '{"action": "unknown"}']
        completed = workspace.run(worker, stdin="\n".join(lines) + "\n")
        replies = [json.loads(line) for line in completed.stdout.splitlines()]
        require_equal(completed.returncode, 0, f"{worker} exit status")
        require_equal(len(replies), 3, f"{worker} replies before shutdown")
        require(all(reply["error"] and reply["error_type"] for reply in replies), f"{worker} hid an error")


@check
def dry_run_writes_nothing(workspace):
    settings = workspace.folder / "dry run" / "project.yaml"
    settings.parent.mkdir()
    require_equal(workspace.run("run-config", "--write-template", settings).returncode, 0, "writing the template")
    config = yaml.safe_load(settings.read_text(encoding="utf-8"))
    config["paths"].update(left_ear=None, right_ear=str(EARS["Right"]), output_dir="results")
    write(settings, yaml.safe_dump(config))
    before = contents(settings.parent)
    completed = workspace.run("run-config", "--config", settings, "--stage", "all", "--dry-run")
    require_equal(completed.returncode, 0, "dry run exit status")
    require_equal(contents(settings.parent), before, "files after a dry run")


@check
def settings_survive_save_and_load(workspace):
    folder, config, revision = new_project(workspace)
    path = folder / SETTINGS
    document = yaml.safe_load(path.read_text(encoding="utf-8"))
    document["numcalc"]["memory"] = "17G"
    document["project"]["created_with_version"] = "1.2.3"
    write(path, yaml.safe_dump(document, allow_unicode=True))
    loaded = workspace.request("project", "load", path=str(path))
    config = loaded["config"]
    require_equal(config["paths"]["left_ear"], None, "ear that was never chosen")
    require_equal(Path(config["paths"]["right_ear"]), folder / "Input" / "Right ear.stl", "right ear")
    config["preprocessing"].update(head_width_factor=1.7, source_position_input_right=[1.0, -2.0, 3.0])
    workspace.request("project", "save", path=str(path), config=config, revision=loaded["revision"])
    again = workspace.request("project", "load", path=str(path), as_saved=True)["config"]
    require_equal(again["preprocessing"]["head_width_factor"], 1.7, "edited head width factor")
    require_equal(again["numcalc"]["memory"], "17G", "setting the apps do not show")
    require_equal(again["project"]["created_with_version"], "1.2.3", "version that created the project")


@check
def save_refuses_to_overwrite_newer_settings(workspace):
    folder, config, revision = new_project(workspace)
    path = folder / SETTINGS
    config["preprocessing"]["title"] = "First"
    current = workspace.request("project", "save", path=str(path), config=config, revision=revision)["revision"]
    before = path.read_bytes()
    config["preprocessing"]["title"] = "Second"
    for stale in (revision, None):
        require_equal(workspace.refused("project", "save", path=str(path), config=config, revision=stale), "SettingsRevisionConflict", "error for an old revision")
        require_equal(path.read_bytes(), before, "settings after a refused save")
    workspace.request("project", "save", path=str(path), config=config, revision=current)
    require(b"Second" in path.read_bytes(), "a save with the current revision was lost")


@check
def moved_project_loads_with_its_new_paths(workspace):
    folder, config, revision = new_project(workspace)
    external = workspace.folder / "elsewhere" / "Left.stl"
    config["paths"]["left_ear"] = str(external)
    workspace.request("project", "save", path=str(folder / SETTINGS), config=config, revision=revision)
    moved = folder.rename(workspace.folder / "Moved project")
    paths = workspace.request("project", "load", path=str(moved / SETTINGS), folder=str(moved))["config"]["paths"]
    require_equal(Path(paths["output_dir"]), moved, "output folder")
    require_equal(Path(paths["right_ear"]), moved / "Input" / "Right ear.stl", "ear inside the project")
    require_equal(Path(paths["left_ear"]), external, "ear outside the project")
    copy = Path(workspace.request("project", "duplicate", source=str(moved), parent=str(workspace.folder), name="After moving")["path"])
    paths = workspace.request("project", "load", path=str(copy / SETTINGS))["config"]["paths"]
    require_equal(Path(paths["output_dir"]), copy, "output folder after moving and duplicating")
    require_equal(Path(paths["right_ear"]), copy / "Input" / "Right ear.stl", "copied ear after moving")
    require_equal(Path(paths["left_ear"]), external, "external ear after moving and duplicating")


@check
def older_settings_still_load(workspace):
    folder = workspace.folder / "old"
    document = {
        "paths": {"right_ear": "Ohr ä.stl"},
        "scan_preparation": {"require_manual_review": True},
        "preprocessing": {"head_ovalness_strength": 0.5, "max_frequency": 16000},
        "postprocessing": {"matlab_executable": "matlab", "amt_path": "amt"},
        "acoustic_torso": {"interpolation": "nearest"},
    }
    text = yaml.safe_dump(document, allow_unicode=True)
    folder.mkdir()
    for encoding in ("utf-8", "utf-8-sig", "utf-16", "cp1252"):
        path = folder / f"{encoding}.yaml"
        path.write_bytes(text.encode(encoding))
        config = workspace.request("project", "load", path=str(path))["config"]
        require_equal(Path(config["paths"]["right_ear"]), folder / "Ohr ä.stl", f"ear path from {encoding}")
        require_equal(config["preprocessing"]["max_frequency"], 16000, f"frequency from {encoding}")
        require("head_ovalness_strength" not in config["preprocessing"], "a retired setting is still loaded")
        require_equal((config["numcalc"]["automatic_instances"], config["numcalc"]["keep_computer_awake"]), (False, True), "parallel calculation settings of an older project")
    misspelled = write(folder / "misspelled.yaml", "preprocessing: {max_freqency: 16000}")
    require_equal(workspace.refused("project", "load", path=str(misspelled)), "ValidationError", "error for a misspelled setting")


@check
def invalid_settings_are_named(workspace):
    folder, config, _ = new_project(workspace)
    require_equal(workspace.request("project", "check", config=config)["issues"], [], "issues with default settings")
    for key, value, field in (("max_frequency", -1, "mesh2hrtf.frequency_steps"), ("head_width_factor", 0, "head.width_factor"), ("mesh_min_edge_length", 0, "mesh_grading.min_edge_length"),
                              ("seam_smoothing_factor", 1.5, "attachment.smoothing_strength")):
        edited = dict(config, preprocessing=dict(config["preprocessing"], **{key: value}))
        issues = {issue["id"]: issue["message"] for issue in workspace.request("project", "check", config=edited)["issues"]}
        require(issues.get(field), f"{key}={value} was not reported as {field}: {issues}")
    for automatic, expected in ((False, ["numcalc.cpu_limit"]), (True, [])):
        edited = dict(config, numcalc=dict(config["numcalc"], max_cpu_load=0, automatic_instances=automatic))
        found = [issue["id"] for issue in workspace.request("project", "check", config=edited)["issues"]]
        require_equal(found, expected, f"issues with a CPU limit of 0 and automatic instances {automatic}")


@check
def project_defaults_round_trip(workspace):
    values = {"project_directory": "", "input_handling": "copy", "evaluation_grid": "", "minimum_frequency": 0, "maximum_frequency": 16000,
              "frequency_steps": 65, "max_instances": 2, "max_cpu_load": 80, "workflow": {"automatic_instances": True, "keep_computer_awake": False}}
    path = workspace.folder / "defaults.json"
    workspace.request("project", "save-defaults", path=str(path), defaults=values)
    require_equal(workspace.request("project", "read-defaults", path=str(path))["defaults"], values, "defaults")
    saved = path.read_bytes()
    workspace.refused("project", "save-defaults", path=str(path), defaults=dict(values, max_cpu_load="80"))
    require_equal(path.read_bytes(), saved, "defaults after a refused save")
    created = workspace.request("project", "new-defaults", parent=str(workspace.folder / "new"), index=3, defaults=values)
    require_equal(created["config"]["preprocessing"]["max_frequency"], 16000, "maximum frequency of a new project")
    require_equal(created["config"]["numcalc"]["automatic_instances"], True, "automatic instances of a new project")
    require_equal(created["config"]["numcalc"]["keep_computer_awake"], False, "keep awake setting of a new project")
    require(not Path(created["save_location"]).exists(), "asking for a new project created its folder")


@check
def status_reports_the_next_step_without_writing(workspace):
    folder, config, _ = new_project(workspace)
    before = contents(folder)
    tools = workspace.folder / "tools"
    config["paths"].update(mesh_grading_executable=str(tools / "grading"), mesh2hrtf_path=str(tools))
    without_tools = workspace.request("project", "status", config=config)["stages"]
    require(without_tools["preprocessing"]["blocked_reason"], "a missing mesh grading tool is not reported")
    write(tools / "grading", "").chmod(0o755)
    stages = workspace.request("project", "status", config=config)["stages"]
    require_equal((stages["preprocessing"]["state"], stages["preprocessing"]["blocked_reason"]), ("ready", None), "simulation setup")
    require(stages["numcalc"]["blocked_reason"], "the calculation is offered before the simulation setup")
    require(stages["postprocessing"]["blocked_reason"], "the export is offered before the calculation")
    failed = workspace.request("project", "status", config=config, stage_outcomes={"preprocessing": "failed"})["stages"]
    require_equal(failed["preprocessing"]["state"], "failed", "failed simulation setup")
    require_equal(contents(folder), before, "project files after asking for the status")


@check
def moved_project_recovers_only_its_own_evaluation_grid(workspace):
    folder, config, revision = new_project(workspace)
    missing = workspace.folder / "old place" / "My Grid"
    config["paths"]["evaluation_grid"] = str(missing)
    workspace.request("project", "save", path=str(folder / SETTINGS), config=config, revision=revision)
    used = folder / "Projects" / "Right" / "EvaluationGrids" / "Grid_0123456789ab"
    grid = {name: digest(write(used / name, f"{name} of the calculation\n")) for name in ("Nodes.txt", "Elements.txt")}
    record = folder / ".pinna2hrtf-preprocessing-inputs-v1.json"
    request = {"path": str(folder / SETTINGS), "folder": str(folder), "as_saved": True}

    def loaded_grid():
        return Path(workspace.request("project", "load", **request)["config"]["paths"]["evaluation_grid"])

    require_equal(loaded_grid(), missing, "missing grid without a record of the simulation")
    write(record, json.dumps({"ears": {"right": {"grid": {**grid, "Nodes.txt": "0" * 64}}}}))
    require_equal(loaded_grid(), missing, "missing grid when the project holds a different one")
    require(not (folder / "Input" / "EvaluationGrids").exists(), "a different evaluation grid was copied")
    status = workspace.request("project", "status", config=config)
    require(status["evaluation_grid_missing"] and str(missing) in (status["stages"]["preprocessing"]["blocked_reason"] or ""), "the missing evaluation grid is not named")
    write(record, json.dumps({"ears": {"right": {"grid": grid}}}))
    before = contents(folder)
    require_equal(Path(workspace.request("project", "load", path=request["path"])["config"]["paths"]["evaluation_grid"]), missing, "grid when only reading the settings")
    require_equal(contents(folder), before, "project files after reading the settings")
    reply = workspace.request("project", "load", **request)
    recovered = folder / "Input" / "EvaluationGrids" / "My Grid"
    require_equal(Path(reply["config"]["paths"]["evaluation_grid"]), recovered, "recovered grid")
    require(any(str(missing) in warning for warning in reply["warnings"]), "the recovered grid is not reported")
    require_equal({name: digest(recovered / name) for name in grid}, grid, "contents of the recovered grid")
    write(recovered / "Nodes.txt", "edited\n")
    require_equal(loaded_grid(), missing, "grid when the recovered copy was changed")
    require_equal((recovered / "Nodes.txt").read_text(encoding="utf-8"), "edited\n", "changed copy after loading")
    shutil.copy2(used / "Nodes.txt", recovered / "Nodes.txt")
    shutil.rmtree(folder / "Projects")
    require_equal(loaded_grid(), recovered, "grid after loading again without the solver files")


@check
def duplicate_is_independent(workspace):
    folder, config, _ = new_project(workspace)
    before = contents(folder)
    request = {"source": str(folder), "parent": str(workspace.folder / "copies"), "name": "Second"}
    copy = Path(workspace.request("project", "duplicate", **request)["path"])
    require_equal(copy, workspace.folder / "copies" / "Second", "folder of the copy")
    document = yaml.safe_load((copy / SETTINGS).read_text(encoding="utf-8"))
    require_equal(Path(document["paths"]["right_ear"]), copy / "Input" / "Right ear.stl", "ear used by the copy")
    require_equal(document["preprocessing"]["title"], "Second", "title of the copy")
    copied = contents(copy)
    require_equal(workspace.refused("project", "duplicate", **request), "FileExistsError", "error for an existing name")
    workspace.refused("project", "duplicate", source=str(folder), parent=str(folder), name="Inside")
    require_equal(contents(copy), copied, "first copy after a refused duplicate")
    require_equal({name: value for name, value in contents(folder).items() if not name.endswith(".lock")},
                  {name: value for name, value in before.items() if not name.endswith(".lock")}, "original project")


@check
def duplicate_with_reset_leaves_unknown_files_in_the_original(workspace):
    folder, config, _ = new_project(workspace)
    unknown = write(folder / "Projects" / "Right" / "own notes.txt", "keep me")
    reply = workspace.request("project", "duplicate", source=str(folder), parent=str(workspace.folder / "copies"), name="Second",
                              reset_from="Preprocessing", config=config)
    copy = workspace.folder / "copies" / "Second"
    require_equal(reply, {"path": str(copy)}, "reply for a copy with a reset")
    require_equal([name for name in contents(copy) if name.startswith(("Projects/", "Recovered files/"))], [], "simulation files in the copy")
    require_equal(unknown.read_text(encoding="utf-8"), "keep me", "unknown file in the original")


@check
def duplicate_exports_to_its_own_folder(workspace):
    folder, config, revision = new_project(workspace)
    config["postprocessing"]["output_sofa_dir"] = str(workspace.folder / "shared results")
    workspace.request("project", "save", path=str(folder / SETTINGS), config=config, revision=revision)
    copy = Path(workspace.request("project", "duplicate", source=str(folder), parent=str(workspace.folder / "copies"), name="Second")["path"])
    document = yaml.safe_load((copy / SETTINGS).read_text(encoding="utf-8"))
    require_equal(document["postprocessing"]["output_sofa_dir"], None, "SOFA folder of the copy")


@check
def duplicate_recognizes_files_of_an_interrupted_step(workspace):
    folder, config, _ = new_project(workspace)
    worker = workspace.start("output-worker", stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    try:
        worker.stdin.write(json.dumps({"root": str(folder), "stage": "Preprocessing", "config": config}) + "\n")
        worker.stdin.flush()
        require(json.loads(worker.stdout.readline())["ready"], "the project was not reserved")
        write(folder / "Intermediates" / "dummy_head.stl", "unfinished")
    finally:
        worker.kill()
        worker.communicate()
    copy = workspace.request("project", "duplicate", source=str(folder), parent=str(workspace.folder / "copies"), name="Second")["path"]
    preflight = workspace.request("outputs", action="preflight", root=copy, stage="Preprocessing")
    require_equal(preflight.get("conflicts"), None, "files of the interrupted step reported as unknown")


@check
def interrupted_steps_leave_unrelated_files_alone(workspace):
    for stage in ("Preprocessing", "Numcalc", "Postprocessing"):
        folder, config, _ = new_project(workspace, stage)
        worker = workspace.start("output-worker", stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
        try:
            worker.stdin.write(json.dumps({"root": str(folder), "stage": stage, "config": config}) + "\n")
            worker.stdin.flush()
            require(json.loads(worker.stdout.readline())["ready"], "the project was not reserved")
        finally:
            worker.kill()
            worker.communicate()
        comparison = write(folder / "HRTF" / "HRTF_comparison.pdf", "personal comparison")
        workspace.request("outputs", action="reset", root=str(folder), stage=stage)
        require(comparison.exists() and comparison.read_text(encoding="utf-8") == "personal comparison",
                f"reset after {stage} removed a personal file")


@check
def ear_model_refuses_to_replace_a_personal_mesh(workspace):
    folder, _, _ = new_project(workspace)
    personal = folder / "Intermediates" / "Right" / "Prediction_Right ear.stl"
    personal.parent.mkdir(parents=True)
    shutil.copy2(EARS["Right"], personal)
    before = digest(personal)
    result = workspace.run("ear-model", "--config", folder / SETTINGS)
    require(result.returncode != 0 and personal.name in result.stderr, "the ear model did not report the conflicting mesh")
    require_equal(digest(personal), before, "personal mesh after a refused prediction")


@check
def using_the_original_ear_keeps_the_prepared_ears(workspace):
    def stage(**changes):
        before = workspace.request("project", "defaults")["config"]
        after = json.loads(json.dumps(before))
        for name, value in changes.items():
            section, field = name.split("__")
            before[section][field], after[section][field] = value
        return workspace.request("project", "setting-reset", before=before, after=after)["stage"]

    for field in ("scan_preparation__reviewed_left", "scan_preparation__reviewed_right", "paths__edited_left_ear", "paths__edited_right_ear"):
        require_equal(stage(**{field: ("/edited.stl", None)}), "inference", f"first step affected by {field}")
    require_equal(stage(scan_preparation__reviewed_left=("/edited.stl", None), scan_preparation__scan_path=("/first.stl", "/second.stl")),
                  "scan-preparation", "first step affected by another scan")


@check
def copied_inputs_never_replace_each_other(workspace):
    first, second = write(workspace.folder / "one" / "ear.stl", "first"), write(workspace.folder / "two" / "ear.stl", "second")
    folder = workspace.folder / "Input"
    copies = [Path(workspace.request("project", "copy-input", source=str(source), folder=str(folder))["path"]) for source in (first, second, first)]
    require_equal([path.read_text(encoding="utf-8") for path in copies], ["first", "second", "first"], "copied inputs")
    require_equal(len(list(folder.iterdir())), 2, "number of copies")


def project_with_results(workspace):
    folder, config, _ = new_project(workspace)
    unchanged, edited = write(folder / "HRTF" / "HRTF_unchanged.sofa", "result"), write(folder / "HRTF" / "HRTF_edited.sofa", "result")
    workspace.request("outputs", action="record", root=str(folder), paths=[str(unchanged), str(edited)])
    write(edited, "changed by the user")
    foreign = write(folder / "HRTF" / "notes.txt", "notes")
    return folder, config, unchanged, edited, foreign


@check
def reset_removes_only_its_own_unchanged_results(workspace):
    folder, config, unchanged, edited, foreign = project_with_results(workspace)
    ear = folder / "Input" / "Right ear.stl"
    ear_digest = digest(ear)
    result = workspace.request("outputs", action="reset", root=str(folder), stage="Postprocessing", config=config)
    require(not unchanged.exists(), "reset kept an unchanged result")
    require_equal(edited.read_text(encoding="utf-8"), "changed by the user", "result the user changed")
    require_equal(foreign.read_text(encoding="utf-8"), "notes", "file of the user")
    require_equal(digest(ear), ear_digest, "input ear")
    require_equal((result["deleted"], result["modified"], result["errors"]), (1, 1, 0), "reported counts")


@check
def reset_moves_unknown_simulation_files_only_after_consent(workspace):
    folder, config, _ = new_project(workspace)
    unknown = write(folder / "Projects" / "Right" / "own notes.txt", "keep me")
    request = {"root": str(folder), "stage": "Preprocessing", "config": config}
    preflight = workspace.request("outputs", action="preflight", **request)
    require_equal(preflight["conflicts"], ["Projects/Right/own notes.txt"], "conflicting files")
    require(workspace.request("outputs", action="reset", **request)["conflicts"], "reset without consent reported no conflict")
    workspace.refused("outputs", action="reset", recovery="0" * 64, **request)
    require_equal(unknown.read_text(encoding="utf-8"), "keep me", "unknown file before consent")
    write(unknown, "changed after asking")
    workspace.refused("outputs", action="reset", recovery=preflight["recovery"], **request)
    token = workspace.request("outputs", action="preflight", **request)["recovery"]
    require_equal(workspace.request("outputs", action="reset", recovery=token, **request)["errors"], 0, "errors after consent")
    recovered = list((folder / "Recovered files").rglob("own notes.txt"))
    require_equal([path.read_text(encoding="utf-8") for path in recovered], ["changed after asking"], "recovered files")
    require(not unknown.exists(), "the unknown file still blocks the simulation setup")


@check
def busy_project_refuses_other_changes(workspace):
    folder, config, unchanged, _, _ = project_with_results(workspace)
    worker = workspace.start("output-worker", stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    try:
        worker.stdin.write(json.dumps({"root": str(folder), "stage": "Postprocessing", "config": config}) + "\n")
        worker.stdin.flush()
        require(json.loads(worker.stdout.readline())["ready"], "the project was not reserved")
        reset = {"action": "reset", "root": str(folder), "stage": "Postprocessing", "config": config}
        require_equal(workspace.refused("outputs", **reset), "RuntimeError", "error for a busy project")
        workspace.refused("project", "duplicate", source=str(folder), parent=str(workspace.folder / "copies"), name="Copy")
        require(unchanged.exists(), "a refused reset removed a result")
        worker.communicate('{"action": "complete"}\n', timeout=30)
    finally:
        worker.kill()
        worker.wait()
    require_equal(workspace.request("outputs", **reset)["deleted"], 1, "deleted results once the project is free")


@check
def editor_files_are_published_together_or_not_at_all(workspace):
    folder, config, _ = new_project(workspace)
    ear = folder / "Input" / "Right ear.stl"
    installed = write(folder / "MeshEdits" / "Right.stl", "old mesh")
    drafts = [write(workspace.folder / "drafts" / name, "new " + name) for name in ("Right.stl", "Right.json")]
    files = [{"source": str(draft), "destination": str(folder / "MeshEdits" / draft.name)} for draft in drafts]
    workspace.refused("project", "publish-editor", root=str(folder), files=files, expected={str(ear): "0" * 64})
    require_equal(installed.read_text(encoding="utf-8"), "old mesh", "mesh after its input changed")
    outside = {"source": str(drafts[0]), "destination": str(ear)}
    workspace.refused("project", "publish-editor", root=str(folder), files=[outside])
    if os.name != "nt":
        fits = folder / "Manual PPM"
        fits.mkdir()
        fits.chmod(0o555)
        blocked = {"source": str(drafts[1]), "destination": str(fits / "Right.json")}
        try:
            require_equal(workspace.refused("project", "publish-editor", root=str(folder), files=[files[0], blocked]), "PermissionError", "error for a folder without write access")
        finally:
            fits.chmod(0o755)
        require_equal(installed.read_text(encoding="utf-8"), "old mesh", "mesh after the second file failed")
    workspace.request("project", "publish-editor", root=str(folder), files=files, expected={str(ear): digest(ear)})
    require_equal([(folder / "MeshEdits" / draft.name).read_text(encoding="utf-8") for draft in drafts], ["new Right.stl", "new Right.json"], "published files")


@check
def trash_refuses_folders_that_are_not_a_free_project(workspace):
    folder, config, _ = new_project(workspace)
    require_equal(Path(workspace.request("project", "recycle-plan", path=str(folder))["path"]), folder, "project offered for the Trash")
    plain = workspace.folder / "photos"
    plain.mkdir()
    dependent = {"name": "Other", "save_location": str(workspace.folder / "other"), "config": config}
    for reason, request in (("the home folder", {"path": str(workspace.home)}), ("a folder without a project", {"path": str(plain)}),
                            ("inputs of another project", {"path": str(folder), "other_projects": [dependent]}),
                            ("settings that changed", {"path": str(folder), "settings_revision": "0" * 64})):
        require_equal(workspace.refused("project", "recycle-plan", **request), "ValueError", f"error for {reason}")


def release(tag, *names, digest="sha256:" + "a" * 64, **fields):
    base = f"https://github.com/Any2HRTF/Pinna2HRTF/releases/download/{tag}/"
    return {"tag_name": tag, "assets": [{"name": name, "size": 10, "digest": digest, "browser_download_url": base + name} for name in names], **fields}


@check
def updates_follow_channel_platform_and_checksum(workspace):
    mac, windows = "Pinna2HRTF-macOS-arm64.dmg", "Pinna2HRTF-Windows_x64.exe"
    releases = [release("v98.0.0", mac, windows), release("v99.0.0-alpha1", mac, prerelease=True), release("v99.0.0-beta2", mac, prerelease=True),
                release("v99.0.0-beta10", mac, prerelease=True), release("v0.0.1", mac), release("v100.0.0", mac, draft=True), release("nightly", mac)]

    def offered(platform, channel, available=releases):
        update = workspace.request("project", "update-check", releases=available, platform=platform, channel=channel)["update"]
        return update and update["tag"]

    require_equal(offered("macos", "stable"), "v98.0.0", "stable update")
    require_equal(offered("macos", "main"), "v98.0.0", "update for the former channel name")
    require_equal(offered("macos", "beta"), "v99.0.0-beta10", "beta update")
    require_equal(offered("macos", "alpha"), "v99.0.0-beta10", "update for the removed alpha channel")
    require_equal(offered("macos", "beta", [release("v99.0.0-alpha1", mac, prerelease=True)]), None, "alpha version")
    require_equal(offered("windows", "beta"), "v98.0.0", "update with a Windows installer")
    require_equal(offered("macos", "beta", [*releases, release("v99.0.0", mac)]), "v99.0.0", "final version after its beta")
    require_equal(offered("macos", "stable", [release("v0.0.1", mac)]), None, "older version")
    unsigned = workspace.request("project", "update-check", releases=[release("v98.0.0", mac, digest=None)], platform="macos", channel="stable")
    require_equal(unsigned["update"]["installer"], None, "installer without a checksum")
    foreign = release("v98.0.0", mac)
    foreign["assets"][0]["browser_download_url"] = "https://example.com/" + mac
    require_equal(workspace.request("project", "update-check", releases=[foreign], platform="macos", channel="stable")["update"]["installer"], None, "installer from another site")


def rim_distance_mm(path):
    mesh = trimesh.load(path)
    edges, uses = np.unique(mesh.edges_sorted, axis=0, return_counts=True)
    rim = np.unique(edges[uses == 1])
    return abs(mesh.vertices[rim, 1].mean())


@check
def ear_distances_match_the_meshes(workspace):
    config = workspace.request("project", "defaults")["config"]["preprocessing"]
    ears = {side.lower(): str(path) for side, path in EARS.items()}
    state = workspace.request("project", "geometry-state", preprocessing=config, measurement=None, **ears)
    left, right, mean = (state[key] for key in ("ear_distance_left", "ear_distance_right", "ear_distance"))
    expected_left, expected_right = (rim_distance_mm(path) for path in EARS.values())
    require(np.allclose((left, right), (expected_left, expected_right), rtol=0, atol=0.1),
            f"ear distances are {left:.2f} and {right:.2f} mm, but the ear rims are at {expected_left:.2f} and {expected_right:.2f} mm")
    require(abs(mean - (expected_left + expected_right) / 2) < 0.1, "the ear distance is not the mean of both sides")
    require(abs(state["head_radius_mm"] - 1.01 * mean) < 1e-9, "the head radius is not 1.01 times the ear distance")
    require(abs(state["head_depth_mm"] - 1.39 * 2 * state["head_radius_mm"]) < 1e-9, "the head depth ignores its factor")
    fixed = workspace.request("project", "geometry-state", preprocessing=dict(config, head_radius_mm=90), measurement=state["measurement"], **ears)
    require_equal(fixed["head_diameter_mm"], 180, "diameter for a chosen radius")


HEAD_RADII_MM = (97.0, 72.0, 108.0)


def whole_head_project(workspace, name, triangles_kept, extra=None, scale=1.0, **scan):
    head = trimesh.creation.icosphere(subdivisions=5)
    head.apply_scale(HEAD_RADII_MM)
    head.update_faces(triangles_kept(head.triangles_center))
    head.remove_unreferenced_vertices()
    if extra is not None:
        head = trimesh.util.concatenate([head, extra])
    head.apply_scale(scale)
    folder = workspace.folder / name
    (folder / "Input").mkdir(parents=True)
    head.export(folder / "Input" / "Head.stl")
    settings = {"scan_preparation": {"enabled": True, "whole_head": True, "scan_path": "Input/Head.stl", **scan},
                "preprocessing": {"mesh_min_edge_length": 5.0, "mesh_max_edge_length": 30.0, "mesh_max_error": 2.0,
                                  "source_position_input_left": [0, 72, 0], "source_position_input_right": [0, -72, 0]}}
    write(folder / "project.yaml", yaml.safe_dump(settings))
    return folder


def change_settings(folder, section, **values):
    settings = yaml.safe_load((folder / "project.yaml").read_text(encoding="utf-8"))
    settings.setdefault(section, {}).update(values)
    write(folder / "project.yaml", yaml.safe_dump(settings))


def placed_microphones(folder):
    placed = {}
    for side in ("Left", "Right"):
        mesh = folder / "Prepared" / f"{side}.stl"
        placed[side.lower()] = {"path": str(mesh), "identity": mesh_identity(mesh)}
    return placed


def mesh_identity(path):
    information = path.stat()
    return f"{path}|{information.st_size}|{information.st_mtime!r}"


def forehead_hole_and_open_neck(centers):
    return (np.linalg.norm(centers - [HEAD_RADII_MM[0], 0, 0], axis=1) > 15) & (centers[:, 2] > -80)


def refused_step(workspace, folder, stage, reason):
    before = contents(folder)
    completed = workspace.run(stage, "--config", folder / "project.yaml")
    require(completed.returncode != 0 and reason in completed.stderr, f"{stage} did not stop with {reason!r}: {completed.stderr[-400:]}")
    require(not (folder / "Projects").exists(), f"{stage} wrote a simulation although it was refused")
    require_equal({name: value for name, value in contents(folder).items() if name in before}, before, "files after a refused step")


@check
def whole_head_is_closed_and_set_up_as_it_is(workspace):
    folder = whole_head_project(workspace, "Whole head", forehead_hole_and_open_neck)
    source = digest(folder / "Input" / "Head.stl")
    completed = workspace.run("simulation-setup", "--config", folder / "project.yaml")
    require_equal(completed.returncode, 0, f"simulation setup: {completed.stderr[-600:]}")
    require_equal(digest(folder / "Input" / "Head.stl"), source, "input head")
    require("Closed 2 holes" in completed.stdout, "the closed holes were not reported")
    neck_width_mm = 2 * HEAD_RADII_MM[0] * np.sqrt(1 - (80 / HEAD_RADII_MM[2]) ** 2)
    x, y, z = HEAD_RADII_MM
    capped_volume = np.pi * x * y * (2 * z / 3 + 80 - 80 ** 3 / (3 * z ** 2))
    for side, direction in (("Left", 1), ("Right", -1)):
        prepared = trimesh.load(folder / "Prepared" / f"{side}.stl")
        simulated = trimesh.load(folder / "Intermediates" / side / "graded_head.ply")
        for mesh in (prepared, simulated):
            require(mesh.is_watertight and mesh.is_winding_consistent, f"the {side.lower()} head has holes or flipped faces")
            require(abs(mesh.volume / capped_volume - 1) < 0.03, f"the {side.lower()} head holds {mesh.volume:.0f} mm³ instead of {capped_volume:.0f} mm³")
            require(np.allclose(mesh.bounds[:, 1], (-y, y), atol=1), f"the {side.lower()} head was moved or resized: {mesh.bounds}")
        receiver_m = json.loads((folder / "Projects" / side / "parameters.json").read_text())["sourceCenter"]
        require(np.allclose(receiver_m, (0, direction * 0.072, 0)), f"the {side.lower()} receiver is at {receiver_m}")
        report = json.loads((folder / "Prepared" / "mesh_preparation.json").read_text())["ears"][side.lower()]
        require(abs(report["closed_hole_widths_mm"][0] - neck_width_mm) < 6, f"neck opening reported as {report['closed_hole_widths_mm']} mm")
    config = workspace.request("project", "load", path=str(folder / "project.yaml"))["config"]
    status = workspace.request("project", "status", config=config, microphone_meshes=placed_microphones(folder))
    require_equal([status["stages"][stage]["state"] for stage in ("scan-preparation", "preprocessing")], ["done", "done"], "states after simulation setup")
    require(not status["stages"]["preprocessing"]["outdated"], "a fresh simulation setup is reported as outdated")
    require("head-model" not in [artifact["id"] for artifact in status["artifacts"]], "the generated head is offered for a whole head")
    change_settings(folder, "scan_preparation", close_holes=False)
    config = workspace.request("project", "load", path=str(folder / "project.yaml"))["config"]
    require(not workspace.request("project", "status", config=config)["scan_preparation_current"], "the prepared head is still current after a changed setting")


@check
def whole_head_refuses_unsuitable_meshes_and_settings(workspace):
    def everything(centers):
        return np.ones(len(centers), dtype=bool)

    conflict = whole_head_project(workspace, "Personal mesh", everything)
    personal = conflict / "Prepared" / "Right.stl"
    personal.parent.mkdir()
    shutil.copy2(EARS["Right"], personal)
    refused_step(workspace, conflict, "preparation", "Right.stl")
    require(not (personal.parent / "Left.stl").exists(), "Preparation replaced one side before checking the other")
    refused_step(workspace, whole_head_project(workspace, "Holes", forehead_hole_and_open_neck, close_holes=False), "preparation", "2 holes")
    refused_step(workspace, whole_head_project(workspace, "Metres", everything, scale=0.001), "preparation", "millimetres")
    second = trimesh.creation.icosphere(subdivisions=4, radius=30)
    second.apply_translation([0, 0, 200])
    refused_step(workspace, whole_head_project(workspace, "Two pieces", everything, extra=second), "preparation", "separate pieces")
    folder = whole_head_project(workspace, "Settings", everything)
    for section, values, reason in (("preprocessing", {"torso_mode": "geometric"}, "geometric torso"),
                                    ("preprocessing", {"torso_mode": "off", "source_position_input_left": None}, "Place the left microphone"),
                                    ("preprocessing", {"source_position_input_left": [0, -72, 0]}, "wrong side"),
                                    ("preprocessing", {"source_position_input_left": [0, 92, 0]}, "away from the head"),
                                    ("ui", {"ear_model_method": "mesh2ppm"}, "parametric ear model")):
        change_settings(folder, section, **values)
        refused_step(workspace, folder, "simulation-setup", reason)


@check
def older_prepared_ears_stay_current(workspace):
    folder, config, _ = new_project(workspace)
    scan = write(folder / "Input" / "Scan.stl", "scan")
    config["paths"]["right_ear"] = None
    config["scan_preparation"].update(enabled=True, scan_path=str(scan), rotation_degrees=0, prepare_left=False)
    prepared = folder / "Prepared" / "Right.stl"
    prepared.parent.mkdir()
    shutil.copy2(EARS["Right"], prepared)

    def identity(path):
        return {"size": path.stat().st_size, "mtime": path.stat().st_mtime}

    newer_or_unrecorded = ("whole_head", "close_holes", "reviewed_left", "reviewed_right", "original_scan_path")
    recorded = {key: value for key, value in config["scan_preparation"].items() if key not in newer_or_unrecorded}
    recorded["crop_polygon_xz"] = [[-31, 48], [27, 48], [27, 8], [21, -25], [11, -38], [-15, -34], [-31, -12], [-37, 15]]
    write(folder / "Prepared" / "mesh_preparation.json", json.dumps({
        "status": "completed", "generation": "1", "source_identity": identity(scan), "signature": {"settings": recorded, "source_sha256": digest(scan)},
        "ears": {"right": {"sha256": digest(prepared), "identity": identity(prepared)}}}))
    require(workspace.request("project", "status", config=config)["scan_preparation_current"], "ears prepared by an earlier version are reported as outdated")
    settings = folder / SETTINGS
    write(settings, yaml.safe_dump(config, allow_unicode=True))
    planned = workspace.run("simulation-setup", "--config", settings, "--dry-run")
    require("Reusing the files" in planned.stdout, f"ears prepared by an earlier version would be prepared again: {(planned.stdout + planned.stderr)[-500:]}")
    config["scan_preparation"]["whole_head"] = True
    require(not workspace.request("project", "status", config=config)["scan_preparation_current"], "cropped ears are reported as a current whole head")


def add_arguments(parser):
    parser.add_argument("--only", nargs="+", metavar="WORD", default=[], help="Run only the checks whose name contains one of these words.")
    parser.add_argument("--without-simulation-setup", action="store_true", help="Omit whole-head checks that need the full runtime for Simulation setup.")


def run(command, folder, options):
    selected = {name: function for name, function in CHECKS.items() if not options.only or any(word in name.replace("_", " ") for word in options.only)}
    if options.without_simulation_setup:
        selected = {name: function for name, function in selected.items() if name not in {"whole_head_is_closed_and_set_up_as_it_is", "whole_head_refuses_unsuitable_meshes_and_settings"}}
    if not selected:
        sys.exit("No check has that name.")
    return run_checks(command, folder, folder / "home", selected, workers=min(6, os.cpu_count() or 1))


if __name__ == "__main__":
    main("Check the project operations of the Pinna2HRTF command without running a simulation.", run, add_arguments)
