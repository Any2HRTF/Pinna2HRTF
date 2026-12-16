import argparse
import contextlib
import importlib
import json
import sys


def project():
    parser = argparse.ArgumentParser(prog="Pinna2HRTF project")
    commands = parser.add_subparsers(dest="action", required=True)
    from .Project import ACTIONS, execute
    for action in ACTIONS:
        commands.add_parser(action)
    for option in ("source", "parent", "name"):
        commands.choices["duplicate"].add_argument("--" + option)
    args = vars(parser.parse_args())
    action = args.pop("action")
    if any(args.values()):
        if not all(args.values()):
            parser.error("--source, --parent and --name must be supplied together")
        request = args
    else:
        request = json.load(sys.stdin)
    return execute(dict(request, action=action))


def run_command(command):
    if command == "geometry-worker":
        argparse.ArgumentParser(prog="Pinna2HRTF geometry-worker").parse_args()
        from .Geometry import serve
        serve()
        return
    if command == "output-worker":
        argparse.ArgumentParser(prog="Pinna2HRTF output-worker").parse_args()
        from .Outputs import serve
        serve()
        return
    if command == "geometry":
        from .Geometry import main
        main()
        return
    if command == "ear-canal":
        from .Preprocessing.src.ear_canal_closer import main
        main()
        return
    if command == "fit-worker":
        if sys.argv[1:]:
            argparse.ArgumentParser(prog="Pinna2HRTF fit-worker").parse_args()
        with contextlib.redirect_stdout(sys.stderr):
            from .ManualPPMFitting import serve
        serve()
        return
    with contextlib.redirect_stdout(sys.stderr):
        if command == "project":
            result = project()
        else:
            argparse.ArgumentParser(prog=f"Pinna2HRTF {command}").parse_args()
            module = {"torso": "AcousticTorso", "mesh": "MeshEditing", "pressure": "PressureField", "hrtf": "HRTFViewer", "outputs": "Outputs"}[command]
            execute = importlib.import_module("." + module, __package__).execute
            result = execute(json.load(sys.stdin))
    print(json.dumps(result, allow_nan=False))


def machine_command(command):
    try:
        run_command(command)
    except Exception as error:
        print(json.dumps({"error": type(error).__name__, "message": str(error)}), file=sys.stderr)
        raise SystemExit(1) from None
