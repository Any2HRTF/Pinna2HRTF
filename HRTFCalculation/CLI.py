import importlib
import os
import sys


# Workflow step commands, in app order, mapped to the internal stage ids used in receipts and logs.
STAGES = {
    "preparation": "scan-preparation",
    "ear-model": "inference",
    "simulation-setup": "preprocessing",
    "calculation": "numcalc",
    "sofa-export": "postprocessing",
}
# Commands that also run without --config, on explicit inputs.
STANDALONE = {
    "ear-model": ("HRTFCalculation.Inference.inference_stl", "cli"),
    "simulation-setup": ("HRTFCalculation.Preprocessing", "preprocess"),
    "calculation": ("HRTFCalculation.RunConfig", "numcalc_cli"),
    "sofa-export": ("HRTFCalculation.RunConfig", "sofa_cli"),
    "run-config": ("HRTFCalculation.RunConfig", "cli"),
}


MACHINE_COMMANDS = ("torso", "project", "mesh", "pressure", "hrtf", "hrtf-worker", "fit-worker", "outputs", "output-worker", "status-worker", "geometry-worker", "mesh-worker", "geometry", "ear-canal")


def cli() -> None:
    arguments = sys.argv[1:]
    if not arguments or arguments[0] in {"-h", "--help"}:
        print("usage: Pinna2HRTF [--version] {" + "|".join((*STAGES, "run-config", *MACHINE_COMMANDS)) + "} [options]")
        return
    if arguments[0] == "--version":
        from . import __version__
        print("Pinna2HRTF " + __version__)
        return
    step = arguments[0]
    if step in MACHINE_COMMANDS:
        sys.argv = [f"Pinna2HRTF {step}", *arguments[1:]]
        from .Commands import machine_command
        machine_command(step)
        return
    if step not in STAGES and step not in STANDALONE:
        raise SystemExit(f"Unknown Pinna2HRTF step: {step}")
    if step in ("ear-model", "simulation-setup"):
        os.environ.setdefault("OPENBLAS_NUM_THREADS", "1")
    if step in ("sofa-export", "run-config"):
        from .FileIdentity import cache_folder
        os.environ["MPL_IGNORE_SYSTEM_FONTS"] = "1"
        os.environ["MPLCONFIGDIR"] = str(cache_folder() / "sofa-matplotlib")
    step_arguments = arguments[1:]
    config_index = next((index for index, argument in enumerate(step_arguments)
                         if argument == "--config" or argument.startswith("--config=")), None)
    if step != "run-config" and config_index is not None:
        if step_arguments[config_index] == "--config":
            if config_index + 1 >= len(step_arguments):
                raise SystemExit("--config requires a path")
            config_path = step_arguments[config_index + 1]
            remaining = step_arguments[:config_index] + step_arguments[config_index + 2:]
        else:
            config_path = step_arguments[config_index].split("=", 1)[1]
            if not config_path:
                raise SystemExit("--config requires a path")
            remaining = step_arguments[:config_index] + step_arguments[config_index + 1:]
        sys.argv = [f"Pinna2HRTF {step}", "--config", config_path, "--stage", step, *remaining]
        module_name, function_name = STANDALONE["run-config"]
    elif step in STANDALONE:
        sys.argv = [f"Pinna2HRTF {step}", *step_arguments]
        module_name, function_name = STANDALONE[step]
    else:
        raise SystemExit(f"Pinna2HRTF {step} requires --config <project.yaml>")
    getattr(importlib.import_module(module_name), function_name)()
