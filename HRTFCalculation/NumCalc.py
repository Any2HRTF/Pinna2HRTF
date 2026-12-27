from __future__ import annotations

import json
import os
import re
import signal
import subprocess
import sys
import tempfile
import time
from collections import deque
from contextlib import ExitStack, contextmanager
from functools import lru_cache
from pathlib import Path

from .LiveEvents import emit_live_event


@lru_cache(maxsize=16)
def _completed_direct_run_steps(log_path: Path, size: int, mtime_ns: int) -> frozenset[int]:
    """Read the single NC.out written by a direct, all-frequency NumCalc run."""
    text = log_path.read_text(encoding="utf-8", errors="replace")
    if not re.search(r"(?m)^End time:\s*\S", text):
        return frozenset()
    headers = list(re.finditer(r"(?m)^Step\s+(\d+),\s+Frequency\s*=", text))
    ends = [header.start() for header in headers[1:]] + [len(text)]
    return frozenset(
        int(header.group(1)) for header, end in zip(headers, ends)
        if "Time Statistic For The Current Step" in text[header.end():end]
    )


def frequency_step_complete(source_dir: Path, step: int) -> bool:
    output_dir = source_dir / "be.out" / f"be.{step}"
    required_outputs = {"pBoundary", "pEvalGrid", "vBoundary", "vEvalGrid"}
    if not output_dir.is_dir() or not all((output_dir / name).is_file() and (output_dir / name).stat().st_size > 0 for name in required_outputs):
        return False
    log_path = source_dir / f"NC{step}-{step}_log.txt"
    if log_path.is_file() and "---------- NumCalc ended:" in log_path.read_text(encoding="utf-8", errors="replace"):
        return True
    direct_log = source_dir / "NC.out"
    if not direct_log.is_file():
        return False
    info = direct_log.stat()
    return step in _completed_direct_run_steps(direct_log, info.st_size, info.st_mtime_ns)


def resolve_numcalc_executable(numcalc_path: Path) -> Path:
    """Return the NumCalc binary for a file path, or for a folder containing NumCalc.

    Custom executable file names are honoured on every platform.
    """
    path = Path(numcalc_path).expanduser().resolve()
    if path.is_dir():
        candidate = path / ("NumCalc.exe" if os.name == "nt" else "NumCalc")
        if not candidate.is_file():
            raise FileNotFoundError(f"The NumCalc folder {path} does not contain {candidate.name}. Choose the NumCalc executable itself.")
        return candidate
    if not path.is_file():
        raise FileNotFoundError(f"Missing NumCalc executable: {path}")
    return path


def solver_inputs(project: Path) -> tuple[list[Path], int]:
    parameters = json.loads((project / "parameters.json").read_text(encoding="utf-8"))
    sources, frequencies = parameters.get("numSources"), parameters.get("numFrequencies")
    if type(sources) is not int or sources < 1 or type(frequencies) is not int or frequencies < 1:
        raise ValueError(f"Invalid source or frequency count in {project / 'parameters.json'}")
    source_dirs = [project / "NumCalc" / f"source_{index}" for index in range(1, sources + 1)]
    for source_dir in source_dirs:
        if not (source_dir / "NC.inp").is_file():
            raise FileNotFoundError(f"Missing NumCalc solver input: {source_dir / 'NC.inp'}")
    return source_dirs, frequencies


def read_ram_estimates(source_dir: Path) -> list[list[float]]:
    return [[float(value) for value in line.split()] for line in (source_dir / "Memory.txt").read_text(encoding="utf-8").splitlines()]


def _estimate_ram(executable: Path, adaptive_arguments: list[str], source_dir: Path) -> None:
    with tempfile.TemporaryFile(mode="w+", encoding="utf-8", errors="replace", prefix="pinna2hrtf-estimate-ram-") as log:
        return_code = subprocess.run([str(executable), *adaptive_arguments, "-estimate_ram"], cwd=source_dir, stdout=log, stderr=subprocess.STDOUT).returncode
        if return_code != 0 or not (source_dir / "Memory.txt").is_file():
            log.seek(0)
            output = log.read()[-4000:].strip()
            raise RuntimeError(f"NumCalc -estimate_ram failed in {source_dir} (exit code {return_code}).\n{output or 'NumCalc printed no output.'}")


def _terminate(process: subprocess.Popen) -> None:
    if process.poll() is not None:
        return
    try:
        if os.name == "nt":
            process.terminate()
        else:
            os.killpg(process.pid, signal.SIGTERM)
        process.wait(timeout=10)
    except ProcessLookupError:
        pass
    except subprocess.TimeoutExpired:
        if os.name == "nt":
            process.kill()
        else:
            try:
                os.killpg(process.pid, signal.SIGKILL)
            except ProcessLookupError:
                pass
        try:
            process.wait(timeout=5)
        except subprocess.TimeoutExpired:
            pass


@contextmanager
def _computer_kept_awake():
    if sys.platform == "darwin":
        awake = subprocess.Popen(["/usr/bin/caffeinate", "-i", "-w", str(os.getpid())])
        try:
            yield
        finally:
            awake.terminate()
            awake.wait()
    elif os.name == "nt":
        import ctypes
        continuous, system_required = 0x80000000, 0x00000001
        ctypes.windll.kernel32.SetThreadExecutionState(ctypes.c_uint(continuous | system_required))
        try:
            yield
        finally:
            ctypes.windll.kernel32.SetThreadExecutionState(ctypes.c_uint(continuous))
    else:
        yield


def _available_memory_gb() -> float:
    import psutil
    available = psutil.virtual_memory().available
    if os.name == "nt":
        import ctypes

        class MemoryStatus(ctypes.Structure):
            _fields_ = [("length", ctypes.c_uint32), ("load_percent", ctypes.c_uint32),
                        *((name, ctypes.c_uint64) for name in ("total_physical", "available_physical", "total_commit", "available_commit",
                                                               "total_virtual", "available_virtual", "available_extended_virtual"))]

        status = MemoryStatus(length=ctypes.sizeof(MemoryStatus))
        if ctypes.windll.kernel32.GlobalMemoryStatusEx(ctypes.byref(status)):
            available = min(available, status.available_commit)
    return available / 1e9


def _slurm_allocation_gb() -> float:
    per_node = int(os.environ.get("SLURM_MEM_PER_NODE", 0))
    per_cpu = int(os.environ.get("SLURM_MEM_PER_CPU", 0)) * int(os.environ.get("SLURM_CPUS_ON_NODE", 0))
    return (per_node or per_cpu) * 1048576 / 1e9 or float("inf")


class AutomaticInstances:
    MINIMUM_RESERVE_GB = 1.5
    RESERVE_SHARE = 0.08
    POSTPROCESSING_MEMORY_SHARE = 0.6

    def __init__(self, max_ram_load_gb: float | None):
        import psutil
        total_gb = psutil.virtual_memory().total / 1e9
        usable_cores = len(os.sched_getaffinity(0)) if hasattr(os, "sched_getaffinity") else os.cpu_count() or 1
        self.maximum = min(psutil.cpu_count(logical=False) or usable_cores, usable_cores)
        self.limit_gb = min(total_gb, max_ram_load_gb or float("inf"), _slurm_allocation_gb())
        self.reserve_gb = max(self.MINIMUM_RESERVE_GB, self.RESERVE_SHARE * total_gb)
        self.available_without_solvers_gb = 0.0

    def held_gb(self, required_gb: float, source_dir: Path, step: int, started: float) -> float:
        boundary = source_dir / "be.out" / f"be.{step}" / "pBoundary"
        postprocessing = boundary.is_file() and boundary.stat().st_mtime >= started
        return required_gb * (self.POSTPROCESSING_MEMORY_SHARE if postprocessing else 1)

    def free_gb(self, held_gb: float) -> float:
        available_gb = _available_memory_gb()
        self.available_without_solvers_gb = min(max(self.available_without_solvers_gb, available_gb), available_gb + held_gb)
        return min(min(available_gb, self.available_without_solvers_gb - held_gb) - self.reserve_gb, self.limit_gb - held_gb)


def run_local_numcalc(project_path: Path | list[Path], numcalc_path: Path, max_ram_load_gb: float | None, ram_safety_factor: float, max_cpu_load: int, max_instances: int, starting_order: str, wait_time: int, adaptive_fmm_length: bool,
                      automatic_instances: bool = False, keep_computer_awake: bool = True) -> None:
    if max_instances < 1:
        raise ValueError("max_instances must be at least 1")
    import psutil
    executable = resolve_numcalc_executable(numcalc_path)
    adaptive_arguments = ["-adapt_fmmlength"] if adaptive_fmm_length else []
    running = []
    import threading
    solver_finished = threading.Event()
    awake = ExitStack()

    def notify_when_finished(process):
        process.wait()
        solver_finished.set()

    previous_sigterm = None
    handles_sigterm = threading.current_thread() is threading.main_thread()
    if handles_sigterm:
        previous_sigterm = signal.getsignal(signal.SIGTERM)
        def terminate_stage(signum, frame):
            raise SystemExit(128 + signum)
        signal.signal(signal.SIGTERM, terminate_stage)
    try:
        if isinstance(project_path, (list, tuple)):
            projects = [Path(path) for path in project_path if (Path(path) / "parameters.json").exists()]
        else:
            projects = [project_path] if (project_path / "parameters.json").exists() else [path for path in project_path.iterdir() if (path / "parameters.json").exists()]
        if not projects:
            raise FileNotFoundError(f"No Mesh2HRTF projects found at {project_path}")
        from .SolverProjectFiles import claim_generated_outputs, snapshot_generated_outputs
        snapshots = {project: snapshot_generated_outputs(project) for project in projects}
        pending = []
        for project in projects:
            source_dirs, frequency_count = solver_inputs(project)
            steps = set(range(1, frequency_count + 1))
            for source_dir in source_dirs:
                memory_file = source_dir / "Memory.txt"
                estimates = read_ram_estimates(source_dir) if memory_file.exists() else []
                if len(estimates) != frequency_count or {row[0] for row in estimates} != steps or (adaptive_fmm_length and not all(frequency_step_complete(source_dir, step) for step in steps)):
                    _estimate_ram(executable, adaptive_arguments, source_dir)
                    estimates = read_ram_estimates(source_dir)
                if len(estimates) != frequency_count or {row[0] for row in estimates} != steps:
                    raise ValueError(f"NumCalc RAM estimates do not cover all frequency steps in {source_dir}")
                for step, frequency, ram in estimates:
                    if not frequency_step_complete(source_dir, int(step)):
                        pending.append((float(ram), project, source_dir, int(step), frequency))
        if automatic_instances or starting_order == "high":
            pending.sort(key=lambda item: item[0], reverse=True)
        elif starting_order == "low":
            pending.sort(key=lambda item: item[0])
        else:
            pending.sort(key=lambda item: item[0], reverse=True)
            low_to_high = pending[::-1]
            pending = [item for pair in zip(pending, low_to_high) for item in pair]
            pending = list(dict.fromkeys(pending))
        total_steps = len(pending)
        automatic = AutomaticInstances(max_ram_load_gb) if automatic_instances else None
        too_large = [item for item in pending if automatic and item[0] * ram_safety_factor > automatic.limit_gb]
        pending = deque(item for item in pending if item not in too_large)
        if pending:
            emit_live_event(f"Running {len(pending)} unfinished frequency steps", key="numcalc-overview")
        elif too_large:
            emit_live_event("All unfinished frequency steps exceed the memory limit", key="numcalc-overview")
        else:
            emit_live_event("All frequency steps are already complete")
        print(f"Running {len(pending)} unfinished frequency steps with adaptive FMM expansion length={adaptive_fmm_length}", flush=True)
        total_ram = psutil.virtual_memory().total / 1073741824
        ram_budget = max_ram_load_gb or total_ram
        if automatic:
            max_instances = automatic.maximum
            print(f"Choosing instances automatically: at most {max_instances}, with {automatic.reserve_gb:.1f} GB of memory kept free", flush=True)
        warned_memory_steps: set[tuple[str, int, str]] = set()
        completed_steps = 0
        last_start = float("-inf")
        started_at = {}
        if pending and keep_computer_awake:
            awake.enter_context(_computer_kept_awake())
        while pending or running:
            solver_finished.clear()
            finished = []
            for item in running:
                process, log_file, ram, project, item_source_dir, step, frequency = item
                return_code = process.poll()
                if return_code is not None:
                    log_file.close()
                    if return_code != 0:
                        raise RuntimeError(f"NumCalc failed for {project.name}, step {step}, frequency {frequency} Hz; see {log_file.name}")
                    if not frequency_step_complete(item_source_dir, step):
                        raise RuntimeError(f"NumCalc produced incomplete output for {project.name}, step {step}, frequency {frequency} Hz; see {log_file.name}")
                    finished.append(item)
            for item in finished:
                running.remove(item)
            if finished:
                completed_steps += len(finished)
                emit_live_event(
                    f"Completed {completed_steps} of {total_steps} frequency steps",
                    key="numcalc-progress",
                )
            while pending and len(running) < max_instances:
                if automatic:
                    held_ram = sum(automatic.held_gb(item[2] * ram_safety_factor, item[4], item[5], started_at[item[0]]) for item in running)
                    safe_available_ram = automatic.free_gb(held_ram)
                    index = next((index for index, item in enumerate(pending) if item[0] * ram_safety_factor <= safe_available_ram), None)
                    if index is None:
                        if running:
                            break
                        index = len(pending) - 1
                    ram, project, source_dir, step, frequency = pending[index]
                    required_ram = ram * ram_safety_factor
                    memory_note = f"{max(safe_available_ram, 0):.2f} GB is free for NumCalc"
                else:
                    index = 0
                    ram, project, source_dir, step, frequency = pending[0]
                    required_ram = ram * ram_safety_factor
                    used_ram = sum(item[2] * ram_safety_factor for item in running)
                    if used_ram + required_ram > ram_budget:
                        break
                    if running:
                        if time.monotonic() - last_start < wait_time:
                            break
                        if psutil.cpu_percent(interval=0.1) >= max_cpu_load:
                            break
                    available_ram = psutil.virtual_memory().available / 1073741824
                    safe_available_ram = available_ram * 0.9
                    if running and required_ram > safe_available_ram:
                        break
                    memory_note = f"{available_ram:.2f} GB is available with a 10% safety margin"
                del pending[index]
                warning_key = (project.name, step, str(source_dir))
                if required_ram > safe_available_ram and warning_key not in warned_memory_steps:
                    warned_memory_steps.add(warning_key)
                    emit_live_event(
                        f"High memory demand for {project.name} at {frequency:g} Hz; see the log",
                        level="warning",
                    )
                    print(
                        f"Warning: estimated RAM for {project.name}, {frequency:g} Hz is {required_ram:.2f} GB; "
                        f"only {memory_note}.",
                        flush=True,
                    )
                log_path = source_dir / f"NC{step}-{step}_log.txt"
                log_file = log_path.open("w", encoding="utf-8")
                command = [sys.executable, str(Path(__file__).with_name("SolverProcess.py")),
                           str(os.getpid()), str(psutil.Process().create_time()), str(executable),
                           *adaptive_arguments, "-istart", str(step), "-iend", str(step)]
                priority = {}
                if automatic and os.name == "nt":
                    priority["creationflags"] = subprocess.BELOW_NORMAL_PRIORITY_CLASS
                elif automatic:
                    command = ["/usr/bin/nice", "-n", "10", *command]
                started = time.time()
                process = subprocess.Popen(command, cwd=source_dir, stdout=log_file, stderr=subprocess.STDOUT, start_new_session=os.name != "nt", **priority)
                started_at[process] = started
                running.append((process, log_file, ram, project, source_dir, step, frequency))
                last_start = time.monotonic()
                threading.Thread(target=notify_when_finished, args=(process,), daemon=True).start()
                print(f"Started {project.name}, step {step}, {frequency:g} Hz, estimated {ram:.2f} GB", flush=True)
            if not automatic and pending and not running and pending[0][0] * ram_safety_factor > ram_budget:
                raise MemoryError(f"The smallest pending NumCalc step requires {pending[0][0] * ram_safety_factor:.2f} GB, above the configured {ram_budget:.2f} GB budget")
            if pending or running:
                solver_finished.wait(1)
        for project, snapshot in snapshots.items():
            claim_generated_outputs(project, snapshot)
        if too_large:
            required_ram = max(item[0] for item in too_large) * ram_safety_factor
            message = (
                f"{len(too_large)} of {total_steps} frequency steps exceed the NumCalc memory limit of {automatic.limit_gb:g} GB. "
                f"The largest step needs {required_ram:.6g} GB."
            )
            if completed_steps:
                message += " The other steps are complete."
            raise MemoryError(message)
    finally:
        if handles_sigterm:
            signal.signal(signal.SIGTERM, previous_sigterm)
        for process, log_file, _, _, _, _, _ in running:
            _terminate(process)
            log_file.close()
        awake.close()
