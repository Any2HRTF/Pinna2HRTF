import importlib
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


MACHINE_COMMANDS = ("torso", "project", "mesh", "pressure", "fit-worker", "outputs", "output-worker")


def cli() -> None:
    arguments = sys.argv[1:]
    if not arguments or arguments[0] in {"-h", "--help"}:
        print("usage: Pinna2HRTF {" + "|".join((*STAGES, "run-config", *MACHINE_COMMANDS, "geometry", "ear-canal", "migrate-settings")) + "} [options]")
        return
    step = arguments[0]
    if step in MACHINE_COMMANDS or step in {"geometry", "ear-canal", "migrate-settings"}:
        sys.argv = [f"Pinna2HRTF {step}", *arguments[1:]]
        if step == "ear-canal":
            from .Preprocessing.src.ear_canal_closer import main
            main()
        elif step == "geometry":
            from .Geometry import main
            main()
        elif step == "migrate-settings":
            from .Compatibility import main
            main()
        else:
            from .Commands import machine_command
            machine_command(step)
        return
    if step not in STAGES and step not in STANDALONE:
        raise SystemExit(f"Unknown Pinna2HRTF step: {step}")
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


if __name__ == "__main__":
    cli()
