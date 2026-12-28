import concurrent.futures
import json
import os
import shutil
import subprocess
import sys
import time
from pathlib import Path

os.environ["OPENBLAS_NUM_THREADS"] = "1"

import numpy as np
import psutil
import sofar
import trimesh
import yaml
from scipy.special import eval_legendre, spherical_jn, spherical_yn

from support import EARS, Workspace, contents, main, require, require_equal, run_checks

REFERENCE = Path(__file__).with_name("reference_levels.json")
REFERENCE_TOLERANCE_DB = 1.0
WHOLE_HEAD_TOLERANCE_DB = 0.35
SPEED_OF_SOUND_M_S = 346.18
LEVEL_OFFSET_DB = -30.0
FREQUENCIES_HZ = [1000.0, 2000.0]
SAMPLING_RATE_HZ = 48000
SETTINGS = {
    "paths": {"left_ear": "Input/Left.stl", "right_ear": "Input/Right.stl"},
    "preprocessing": {"min_frequency": 0, "max_frequency": 2000, "frequency_step_count": 3,
                      "mesh_min_edge_length": 5.0, "mesh_max_edge_length": 30.0, "mesh_max_error": 2.0},
    "numcalc": {"wait_time": 1, "max_instances": max(1, min(4, (os.cpu_count() or 2) // 2))},
    "postprocessing": {"level_offset_db": LEVEL_OFFSET_DB, "resample_hrirs": True, "sampling_rate": SAMPLING_RATE_HZ},
}


def run_stage(workspace, stage, project):
    started = time.monotonic()
    completed = workspace.run(stage, "--config", project / "project.yaml", timeout_s=600)
    (workspace.folder / f"{stage}.log").write_text(completed.stdout + completed.stderr, encoding="utf-8")
    require(completed.returncode == 0, f"{stage} failed:\n{(completed.stdout + completed.stderr)[-2000:]}")
    print(f"ran   {stage} ({time.monotonic() - started:.0f} s)", flush=True)


def read_sofa(folder, kind):
    found = list(folder.glob(f"{kind}_*.sofa"))
    require_equal(len(found), 1, f"number of {kind} files in {folder.name}")
    return sofar.read_sofa(str(found[0]), verify=True, verbose=False)


def pressure(hrtf):
    return hrtf.Data_Real + 1j * hrtf.Data_Imag


def levels_db(hrtf):
    return 20 * np.log10(np.abs(pressure(hrtf)))


def angles_to_ears(source_positions):
    azimuth, elevation = np.radians(source_positions[:, 0]), np.radians(source_positions[:, 1])
    towards_left = np.cos(elevation) * np.sin(azimuth)
    return np.stack([np.arccos(np.clip(towards_left, -1, 1)), np.arccos(np.clip(-towards_left, -1, 1))], axis=1)


def rigid_sphere_response(frequency_hz, angles, source_distance_m, radius_m):
    wavenumber = 2 * np.pi * frequency_hz / SPEED_OF_SOUND_M_S

    def outgoing(order, argument, derivative=False):
        return spherical_jn(order, argument, derivative) - 1j * spherical_yn(order, argument, derivative)

    series = sum((2 * order + 1) * eval_legendre(order, np.cos(angles)) * outgoing(order, wavenumber * source_distance_m)
                 / outgoing(order, wavenumber * radius_m, True) for order in range(30))
    return series * source_distance_m / (wavenumber * radius_m ** 2)


def correlation(first, second):
    return abs(np.vdot(first, second)) / (np.linalg.norm(first) * np.linalg.norm(second))


def is_solving(process):
    try:
        return "numcalc" in process.name().lower() and "-istart" in process.cmdline()
    except psutil.Error:
        return False


def stop_calculation(workspace, prepared, method):
    project = workspace.folder / method
    shutil.copytree(prepared, project)
    with (workspace.folder / f"{method}.log").open("w", encoding="utf-8") as log:
        calculation = workspace.start("calculation", "--config", project / "project.yaml", stdout=log, stderr=subprocess.STDOUT)
        process = psutil.Process(calculation.pid)
        descendants = []
        deadline = time.monotonic() + 60
        while time.monotonic() < deadline and calculation.poll() is None:
            descendants = process.children(recursive=True)
            names = {child.name() for child in descendants if child.is_running()}
            if any(map(is_solving, descendants)):
                break
            time.sleep(0.1)
        else:
            calculation.kill()
            raise AssertionError("NumCalc never started")
        runtime = process.children()[0] if process.name().lower() == "cmd.exe" else process
        getattr(runtime, method)()
        calculation.wait(timeout=30)
    if sys.platform == "darwin":
        require("caffeinate" in names, "the computer may sleep during a calculation")
    _, alive = psutil.wait_procs(descendants, timeout=5)
    for child in alive:
        child.kill()
    require(not alive, f"NumCalc kept running after {method} stopped the calculation")
    finished = [log for log in project.glob("Projects/*/NumCalc/source_1/NC*_log.txt") if "NumCalc ended:" in log.read_text(encoding="utf-8", errors="replace")]
    require(not finished, f"NumCalc finished a frequency after {method} stopped the calculation")
    require(calculation.returncode != 0, "a stopped calculation reported success")
    return project


def stop_calculations(workspace, prepared):
    stop_calculation(workspace, prepared, "kill")
    return stop_calculation(workspace, prepared, "terminate")


def result_checks(project, prepared, cancelled, results_folder):
    hrtf, hrir = read_sofa(project / "HRTF", "HRTF"), read_sofa(project / "HRTF", "HRIR")
    angles = angles_to_ears(hrtf.SourcePosition)
    levels = levels_db(hrtf)
    np.savetxt(results_folder / "levels_db.txt", levels.reshape(len(levels), -1), fmt="%.6f")

    def copy_of_project(workspace):
        target = workspace.folder / "Copied project"
        shutil.copytree(project, target)
        return target

    def results(folder):
        return {name: value for name, value in contents(folder).items() if name.startswith(("HRTF/", "Projects/"))}

    def simulation_meshes_are_closed(workspace):
        for side in ("Left", "Right"):
            mesh = trimesh.load(project / "Intermediates" / side / "graded_head.ply")
            require(mesh.is_watertight and mesh.is_winding_consistent, f"the {side.lower()} simulation mesh has holes or flipped faces")
            require(mesh.volume > 0, f"the {side.lower()} simulation mesh is inside out")
            width_mm = mesh.extents[1]
            require(120 < width_mm < 220, f"the {side.lower()} head is {width_mm:.0f} mm wide")

    def sofa_files_follow_their_convention(workspace):
        require_equal((hrtf.GLOBAL_SOFAConventions, hrir.GLOBAL_SOFAConventions), ("SimpleFreeFieldHRTF", "SimpleFreeFieldHRIR"), "conventions")
        require_equal(hrtf.N.tolist(), FREQUENCIES_HZ, "frequencies")
        require_equal(float(hrir.Data_SamplingRate), float(SAMPLING_RATE_HZ), "sampling rate")
        nodes = np.loadtxt(project / "Projects" / "Left" / "EvaluationGrids" / "ARI_Grid" / "Nodes.txt", skiprows=1)
        require_equal((hrtf.Data_Real.shape, hrir.Data_IR.shape[:2]), ((len(nodes), 2, 2), (len(nodes), 2)), "directions, ears and frequencies")
        require(np.isfinite(pressure(hrtf)).all() and np.isfinite(hrir.Data_IR).all(), "the results contain NaN or infinity")
        for data in (hrtf, hrir):
            left_m, right_m = np.asarray(data.ReceiverPosition).reshape(2, 3)[:, 1]
            require(0.05 < left_m < 0.1 and -0.1 < right_m < -0.05, f"the first receiver is not the left ear: {left_m}, {right_m}")

    def nearer_ear_is_louder(workspace):
        nearest_left, nearest_right = np.argmin(angles, axis=0)
        for name, source, near, far in (("left", nearest_left, 0, 1), ("right", nearest_right, 1, 0)):
            difference_db = levels[source, near] - levels[source, far]
            require((difference_db > 1).all(), f"a source on the {name} is only {difference_db.round(2)} dB louder at the {name} ear")

    def results_resemble_a_rigid_sphere(workspace):
        radius_m = np.abs(np.asarray(hrtf.ReceiverPosition).reshape(2, 3)[:, 1]).mean()
        distances_m = hrtf.SourcePosition[:, 2, None]
        spectrum = np.fft.rfft(hrir.Data_IR, axis=-1)
        bins_hz = np.fft.rfftfreq(hrir.Data_IR.shape[-1], 1 / SAMPLING_RATE_HZ)
        for index, frequency_hz in enumerate(FREQUENCIES_HZ):
            sphere = rigid_sphere_response(frequency_hz, angles, distances_m, radius_m)
            error_db = np.abs(levels[:, :, index] - LEVEL_OFFSET_DB - 20 * np.log10(np.abs(sphere)))
            require(np.median(error_db) < 3, f"levels at {frequency_hz:.0f} Hz are {np.median(error_db):.1f} dB from a rigid sphere")
        require(np.isclose(bins_hz, FREQUENCIES_HZ[0]).any(), "the HRIR has no 1000 Hz bin")
        measured = spectrum[:, :, np.argmin(np.abs(bins_hz - FREQUENCIES_HZ[0]))]
        match = correlation(rigid_sphere_response(FREQUENCIES_HZ[0], angles, distances_m, radius_m), measured)
        require(match > 0.75, f"arrival times in the HRIR do not match a rigid sphere (correlation {match:.2f})")

    def results_match_the_reference(workspace):
        reference = json.loads(REFERENCE.read_text(encoding="utf-8"))["levels_db"]
        expected = np.array(reference).reshape(levels.shape)
        difference_db = np.abs(levels - expected).max()
        print(f"note  levels differ from the reference by up to {difference_db:.2f} dB", flush=True)
        require(difference_db <= REFERENCE_TOLERANCE_DB, f"levels differ from the reference by up to {difference_db:.2f} dB. New levels: {results_folder / 'levels_db.txt'}")

    def status_reports_finished_steps(workspace):
        copied = copy_of_project(workspace)
        config = workspace.request("project", "load", path=str(copied / "project.yaml"))["config"]
        before = contents(copied)
        status = workspace.request("project", "status", config=config, include_solver_results=True)
        for stage in ("preprocessing", "numcalc", "postprocessing"):
            require_equal(status["stages"][stage]["state"], "done", f"state of {stage}")
        for side in ("left", "right"):
            require_equal(status["sides"][side]["numcalc"], {"done": 2, "total": 2}, f"finished frequencies on the {side}")
        for stage in ("preprocessing", "numcalc", "postprocessing"):
            require(workspace.request("project", "verify-outputs", config=config, stage=stage)["valid"], f"{stage} results are reported as incomplete")
        require_equal(contents(copied), before, "project files after asking for the status")

    def moved_project_without_its_evaluation_grid_stays_finished(workspace):
        copied = copy_of_project(workspace)
        settings = copied / "project.yaml"
        config = yaml.safe_load(settings.read_text(encoding="utf-8"))
        config["paths"]["evaluation_grid"] = str(workspace.folder / "old place" / "ARI_Grid")
        settings.write_text(yaml.safe_dump(config), encoding="utf-8")
        config = workspace.request("project", "load", path=str(settings))["config"]
        status = workspace.request("project", "status", config=config, include_solver_results=True)
        require_equal(status["summary"], "Evaluation grid not found", "summary without the evaluation grid")
        config = workspace.request("project", "load", path=str(settings), folder=str(copied))["config"]
        status = workspace.request("project", "status", config=config, include_solver_results=True)
        for stage in ("preprocessing", "numcalc", "postprocessing"):
            require_equal(status["stages"][stage]["state"], "done", f"state of {stage} with the recovered grid")

    def whole_head_with_closed_holes_gives_the_same_levels(workspace):
        whole = workspace.folder / "Whole head"
        (whole / "Input").mkdir(parents=True)
        head = trimesh.load(project / "Intermediates" / "Left" / "stitched_head.stl")
        receiver_mm = json.loads((project / "Intermediates" / "Left" / "source_landmark.json").read_text(encoding="utf-8"))["position"]
        forehead = head.vertices[np.argmax(head.vertices[:, 0])]
        crown = head.vertices[np.argmax(head.vertices[:, 2])]
        centers = head.triangles_center
        head.update_faces((np.linalg.norm(centers - forehead, axis=1) > 12) & (np.linalg.norm(centers - crown, axis=1) > 20))
        head.remove_unreferenced_vertices()
        require(not head.is_watertight, "the whole head has no holes to close")
        head.export(whole / "Input" / "Head.stl")
        settings = {**SETTINGS, "paths": {},
                    "scan_preparation": {"enabled": True, "whole_head": True, "scan_path": "Input/Head.stl", "prepare_right": False},
                    "preprocessing": {**SETTINGS["preprocessing"], "source_position_input_left": receiver_mm}}
        (whole / "project.yaml").write_text(yaml.safe_dump(settings), encoding="utf-8")
        for stage in ("simulation-setup", "calculation", "sofa-export"):
            run_stage(workspace, stage, whole)
        whole_levels = levels_db(read_sofa(whole / "HRTF", "HRTF"))
        require_equal(whole_levels.shape[1], 1, "ears in the whole head results")
        difference_db = np.percentile(np.abs(whole_levels[:, 0] - levels[:, 0]), 95)
        require(difference_db < WHOLE_HEAD_TOLERANCE_DB, f"a whole head differs by {difference_db:.2f} dB from the same head built from its ear")

    def viewers_read_the_results(workspace):
        source = str(next((project / "HRTF").glob("HRTF_*.sofa")))
        inspected = workspace.request("hrtf", action="inspect", source=source)
        require_equal((inspected["directions"], inspected["ears"], inspected["frequency_range"]), (len(levels), 2, FREQUENCIES_HZ), "HRTF summary")
        solver = str(project / "Projects" / "Left" / "NumCalc" / "source_1" / "NC.inp")
        steps = workspace.request("pressure", action="inspect", source=solver)["steps"]
        require_equal([step["frequency"] for step in steps], FREQUENCIES_HZ, "pressure frequencies")

    def finished_frequencies_are_not_calculated_again(workspace):
        copied = copy_of_project(workspace)

        def solver_files():
            return {path: path.stat().st_mtime_ns for path in copied.glob("Projects/*/NumCalc/source_1/be.out/*/*")}

        before = solver_files()
        require_equal(len(before), 16, "solver result files")
        require_equal(workspace.run("calculation", "--config", copied / "project.yaml").returncode, 0, "second calculation")
        require_equal(solver_files(), before, "solver results after a second calculation")

    def automatic_instances_report_the_memory_limit_when_no_step_fits(workspace):
        limited = workspace.folder / "Limited memory"
        shutil.copytree(prepared, limited)
        settings = dict(SETTINGS, numcalc={"automatic_instances": True, "max_ram_load_gb": 0.055})
        config = limited / "project.yaml"
        config.write_text(yaml.safe_dump(settings), encoding="utf-8")
        completed = workspace.run("calculation", "--config", config)
        require(completed.returncode != 0, "NumCalc ignored the memory limit")
        require("0.055 GB" in completed.stderr, f"incorrect memory limit: {completed.stderr[-500:]}")
        require("other steps are complete" not in completed.stderr, "NumCalc reported completed steps when none fit")
        require(not list(limited.rglob("be.out/be.*/*")), "NumCalc wrote results above the memory limit")

    def automatic_instances_give_the_same_solver_results(workspace):
        automatic = workspace.folder / "Automatic"
        shutil.copytree(prepared, automatic)
        settings = dict(SETTINGS, numcalc={"automatic_instances": True, "max_instances": 1})
        (automatic / "project.yaml").write_text(yaml.safe_dump(settings), encoding="utf-8")
        completed = workspace.run("calculation", "--config", automatic / "project.yaml", timeout_s=600)
        require_equal(completed.returncode, 0, f"calculation with automatic instances: {completed.stderr[-1000:]}")
        require("Choosing instances automatically" in completed.stdout, "the calculation ignored automatic instances")

        def solver_results(folder):
            return {name: value for name, value in contents(folder).items() if "/be.out/" in name}

        require_equal(len(solver_results(automatic)), 16, "solver result files with automatic instances")
        require_equal(solver_results(automatic), solver_results(project), "solver results with automatic instances")

    def copied_project_exports_the_same_results(workspace):
        copied = copy_of_project(workspace)
        shutil.rmtree(copied / "HRTF")
        completed = workspace.run("sofa-export", "--config", copied / "project.yaml")
        require_equal(completed.returncode, 0, "export of a copied project")
        require(np.array_equal(pressure(read_sofa(copied / "HRTF", "HRTF")), pressure(hrtf)), "the copied project exported different HRTFs")

    def refuses_export(workspace, change):
        copied = copy_of_project(workspace)
        change(copied)
        before = results(copied)
        completed = workspace.run("sofa-export", "--config", copied / "project.yaml")
        require(completed.returncode != 0 and "StageNotCurrent" in completed.stderr, "outdated results were exported")
        require_equal(results(copied), before, "results after a refused export")

    def export_refuses_a_changed_setting(workspace):
        def change(copied):
            settings = yaml.safe_load((copied / "project.yaml").read_text(encoding="utf-8"))
            settings["preprocessing"]["head_width_factor"] = 1.5
            (copied / "project.yaml").write_text(yaml.safe_dump(settings), encoding="utf-8")
        refuses_export(workspace, change)

    def export_refuses_a_changed_ear(workspace):
        refuses_export(workspace, lambda copied: shutil.copy2(copied / "Input" / "Left.stl", copied / "Input" / "Right.stl"))

    def export_refuses_changed_solver_input(workspace):
        def change(copied):
            with (copied / "Projects" / "Left" / "NumCalc" / "source_1" / "NC.inp").open("a", encoding="utf-8") as stream:
                stream.write("\n")
        refuses_export(workspace, change)

    def resetting_the_export_keeps_the_simulation(workspace):
        copied = copy_of_project(workspace)
        kept = {name: value for name, value in contents(copied).items()
                if name.startswith("Input/") or name.startswith("Projects/") and "/Output2HRTF/" not in name and not name.endswith(".pinna2hrtf-export.json")}
        workspace.request("outputs", action="reset", root=str(copied), stage="Postprocessing")
        after = contents(copied)
        require(not [name for name in after if name.endswith(".sofa")], "SOFA files are left after resetting the export")
        require_equal({name: after.get(name) for name in kept}, kept, "ears and simulation after resetting the export")

    def resetting_the_setup_asks_about_no_generated_file(workspace):
        copied = copy_of_project(workspace)
        preflight = workspace.request("outputs", action="preflight", root=str(copied), stage="Preprocessing")
        require_equal(preflight.get("conflicts"), None, "files reported as unknown after a complete run")

    def cancelled_calculation_is_unfinished(workspace):
        config = workspace.request("project", "load", path=str(cancelled / "project.yaml"))["config"]
        status = workspace.request("project", "status", config=config, include_solver_results=True)
        require(status["stages"]["numcalc"]["state"] != "done", "a cancelled calculation is reported as done")
        before = contents(cancelled)
        completed = workspace.run("sofa-export", "--config", cancelled / "project.yaml")
        require(completed.returncode != 0, "a cancelled calculation was exported")
        require(not list((cancelled / "HRTF").glob("*.sofa")), "a cancelled calculation left SOFA files")
        require_equal({name: value for name, value in contents(cancelled).items() if "/NumCalc/" in name},
                      {name: value for name, value in before.items() if "/NumCalc/" in name}, "solver files after a refused export")

    return {name: value for name, value in locals().items() if callable(value) and name not in {"copy_of_project", "results", "refuses_export"}}


def run(command, folder, options):
    workspace = Workspace(command, folder / "pipeline", folder / "home")
    project = workspace.folder / "Coarse project"
    (project / "Input").mkdir(parents=True)
    for side, ear in EARS.items():
        shutil.copy2(ear, project / "Input" / f"{side}.stl")
    (project / "project.yaml").write_text(yaml.safe_dump(SETTINGS), encoding="utf-8")
    run_stage(workspace, "simulation-setup", project)
    prepared = folder / "prepared"
    shutil.copytree(project, prepared)
    with concurrent.futures.ThreadPoolExecutor(1) as pool:
        cancellation = pool.submit(stop_calculations, Workspace(command, folder / "cancel", folder / "home"), prepared)
        run_stage(workspace, "calculation", project)
        cancelled = cancellation.result()
        print("pass  stopping or killing a calculation stops NumCalc", flush=True)
    run_stage(workspace, "sofa-export", project)
    return run_checks(command, folder / "checks", folder / "home", result_checks(project, prepared, cancelled, workspace.folder), workers=min(4, os.cpu_count() or 1))


if __name__ == "__main__":
    main("Run a coarse simulation of both test ears through SOFA export and check the results.", run)
