"""HRTF plane viewer. The MATLAB-compatible path ports SOFAplotHRTF (SOFA Toolbox, EUPL 1.2, Acoustics Research Institute)."""
from pathlib import Path

import numpy as np
from .SofaIO import install_windows_paths
install_windows_paths()
import sofar as sf

PARULA = bytes.fromhex(
    "3e26a83e27ac3f28af3f29b2402ab4402bb7412cba412dbd422ebf422fc24330c54331c84332ca4433cd4434d04535d2"
    "4537d54538d74639d9463adc463bde463de0473ee1473fe34741e54742e64744e84745e94746eb4848ec4849ed484bee"
    "484cf0484ef1484ff24850f34852f44853f54854f64756f74757f74759f8475af9475bfa475dfa465efb4660fb4661fc"
    "4562fc4564fd4465fd4367fd4368fe426afe416bfe406dfe3f6eff3e70ff3c71ff3b73ff3974ff3876fe3677fe3579fd"
    "337afd327cfc317dfc307ffb2f80fa2f82fa2e83f92e84f82e86f82e87f72d88f62d8af52d8bf42d8cf32d8ef22c8ff1"
    "2c90f02b91ef2a93ee2994ed2895ec2797eb2798ea2699e9269ae8259be8259ce7249ee6249fe523a0e523a1e422a2e4"
    "21a3e320a5e31fa6e21ea7e11da8e11da9e01caadf1babde1aacdd19addc17aeda16afd914b0d812b1d610b2d50eb3d4"
    "0bb3d208b4d106b5cf04b6ce02b7cc01b7ca00b8c900b9c700bac601bac402bbc204bbc106bcbf09bdbd0dbdbc10beba"
    "14beb817bfb61ac0b51dc0b320c1b123c1af25c2ae27c2ac29c3aa2bc3a82cc4a62ec4a52fc5a331c5a132c69f33c79d"
    "35c79b36c89938c89639c9943bc9923dca9040ca8d42ca8b45cb8948cb864bcb844ecc8151cc7f54cc7c57cc7a5acc77"
    "5ecd7461cd7264cd6f67cd6c6bcd696ecd6672cd6476cc6179cc5e7dcc5b81cc5984cc5688cb538bcb518fcb4e93ca4b"
    "96ca489ac9469dc943a1c840a4c83ea7c73babc739aec637b2c635b5c533b8c431bbc42fbec32dc2c32cc5c22ac8c129"
    "cbc128cec027d0bf27d3bf27d6be27d9be28dbbd28debc29e1bc2ae3bc2be6bb2de8bb2eeaba30ecba32efba35f1ba37"
    "f3ba39f5ba3bf7ba3df9ba3efbbb3efcbc3efebd3dfebe3cfec03bfec13afec239fec438fec537fec735fec834feca33"
    "fdcb32fdcd31fdce31fcd030fbd22ffbd32efad52ef9d62df9d82cf8d92bf7db2af7dd2af6de29f6e028f5e128f5e327"
    "f5e526f5e626f5e825f5e924f5eb23f5ec22f5ee21f6ef20f6f11ff6f21ef7f41cf7f51bf8f71af8f818f9f916f9fb15"
)
PLANES = {"horizontal": "Azimuth (deg)", "median": "Elevation (deg)"}
ITD_METHODS = ("threshold", "maxiacce")
PLANE_TOLERANCE_DEGREES = 2
PLOT_IMAGES = ("HRIR_*_3D_*_plane.jpeg", "HRTF_*_plane.png")


def remove_plot_images(folder):
    for pattern in PLOT_IMAGES:
        for image in Path(folder).glob(pattern):
            image.unlink()


def impulse_response_file(hrtf):
    hrtf = Path(hrtf)
    grid = hrtf.stem.removeprefix("HRTF_")
    candidates = sorted(hrtf.parent.glob(f"HRIR_{grid}_*Hz.sofa")) or sorted(hrtf.parent.glob(f"HRIR_{grid}.sofa"))
    if not candidates:
        raise ValueError(f"No HRIR file for {hrtf.name}. Run SOFA export again.")
    return candidates[0]


def upsampled_file(hrtf):
    import json
    from .Postprocessing.spatial_upsampling import dense_name
    try:
        folder = Path(hrtf).parent / "Upsampled" / impulse_response_file(hrtf).stem
        subdivisions = json.loads((folder / "upsampling.json").read_text(encoding="utf-8"))["subdivisions"]
    except (ValueError, OSError, KeyError, TypeError):
        return None
    target = folder / dense_name(subdivisions)
    return target if target.is_file() else None


def required_upsampled_file(hrtf):
    target = upsampled_file(hrtf)
    if target is None:
        raise ValueError("No spatially upsampled HRTFs for this SOFA file. Run SOFA export with spatial upsampling.")
    return target


def source_positions(sofa):
    position = np.asarray(sofa.SourcePosition, dtype=float).copy()
    if str(sofa.SourcePosition_Type).lower() == "cartesian":
        x, y, z = position.T
        position = np.column_stack([(np.degrees(np.arctan2(y, x)) + 180) % 360 - 180, np.degrees(np.arctan2(z, np.hypot(x, y))), np.sqrt(x * x + y * y + z * z)])
    return position


def plane_directions(position, plane, offset=0.0):
    azimuth, elevation = position[:, 0].copy(), position[:, 1].copy()
    tolerance = PLANE_TOLERANCE_DEGREES
    if plane == "horizontal":
        azimuth = (azimuth + 180) % 360 - 180
        selected = np.flatnonzero(np.abs(elevation - offset) < tolerance)
        angle = azimuth[selected]
    elif plane == "median":
        back = np.abs(azimuth) > 90
        elevation[back], azimuth[back] = 180 - elevation[back], 180 - azimuth[back]
        selected = np.flatnonzero((azimuth < tolerance) & (azimuth > -tolerance))
        angle = elevation[selected]
    else:
        raise ValueError(f"Unknown plane: {plane}")
    order = np.argsort(angle, kind="stable")
    return selected[order], angle[order]


def smooth(power, frequencies, fraction):
    if not fraction:
        return power
    low, high = frequencies * 2 ** (-0.5 / fraction), frequencies * 2 ** (0.5 / fraction)
    weights = ((frequencies[None, :] >= low[:, None]) & (frequencies[None, :] <= high[:, None])).astype(float)
    return power @ (weights / weights.sum(axis=1, keepdims=True)).T


def receiver(sofa, ear):
    count = np.asarray(sofa.ReceiverPosition).shape[0]
    index = {"left": 0, "right": 1}[ear]
    if index >= count:
        raise ValueError(f"The SOFA file has no {ear} ear.")
    return index


def selected_directions(sofa, command):
    rows, angle = plane_directions(source_positions(sofa), command.get("plane", "median"), float(command.get("offset", 0)))
    if len(rows) == 0:
        raise ValueError(f"No directions lie within {PLANE_TOLERANCE_DEGREES}° of this plane.")
    return rows, angle, receiver(sofa, command.get("ear", "left"))


def impulse_response_sofa(command):
    source = required_upsampled_file(command["source"]) if command.get("upsampled") else impulse_response_file(command["source"])
    return sf.read_sofa(str(source), verify=False)


def sampling_rate(sofa):
    return float(np.asarray(sofa.Data_SamplingRate).reshape(-1)[0])


def sample_delays(sofa):
    return np.broadcast_to(np.asarray(sofa.Data_Delay, dtype=float), np.asarray(sofa.Data_IR).shape[:2])


def energy_time_levels(sofa, rows, ear):
    impulses = np.asarray(sofa.Data_IR, dtype=float)[rows, ear]
    delay = np.rint(sample_delays(sofa)[rows, ear]).astype(int)
    length, shift = impulses.shape[-1], delay - delay.min()
    level = np.full((len(rows), length + shift.max()), -np.inf)
    for row, start in enumerate(shift):
        with np.errstate(divide="ignore"):
            level[row, start:start + length] = 20 * np.log10(np.abs(impulses[row]))
    return np.arange(level.shape[1]) * 1000 / sampling_rate(sofa), "Time (ms)", level


def magnitude_sofa(command):
    return sf.read_sofa(str(required_upsampled_file(command["source"]) if command.get("upsampled") else command["source"]), verify=False)


def magnitude_levels(command, sofa, rows, ear):
    if command.get("upsampled"):
        impulses = np.asarray(sofa.Data_IR, dtype=float)[rows, ear]
        frequencies = np.fft.rfftfreq(impulses.shape[-1], 1 / sampling_rate(sofa))
        magnitude = np.abs(np.fft.rfft(impulses, axis=-1))
        simulated = np.asarray(sf.read_sofa(str(command["source"]), verify=False).N, dtype=float).reshape(-1)
        half_bin = (frequencies[1] - frequencies[0]) / 2
        within = (frequencies >= simulated.min() - half_bin) & (frequencies <= simulated.max() + half_bin)
        frequencies, magnitude = frequencies[within], magnitude[:, within]
    else:
        frequencies = np.asarray(sofa.N, dtype=float).reshape(-1)
        magnitude = np.abs(np.asarray(sofa.Data_Real)[rows, ear] + 1j * np.asarray(sofa.Data_Imag)[rows, ear])
    power = smooth(magnitude ** 2, frequencies, int(command.get("smoothing", 0)))
    keep = (frequencies >= float(command.get("min_frequency", 0))) & (frequencies <= float(command.get("max_frequency", np.inf)))
    if keep.sum() < 2:
        raise ValueError("The frequency range contains fewer than two frequencies.")
    with np.errstate(divide="ignore"):
        level = 10 * np.log10(power[:, keep])
    return frequencies[keep], "Frequency (Hz)", level


def levels(command, sofa, rows, ear):
    if command.get("display", "magnitude") == "etc":
        return energy_time_levels(sofa, rows, ear)
    return magnitude_levels(command, sofa, rows, ear)


def display_sofa(command):
    return impulse_response_sofa(command) if command.get("display", "magnitude") == "etc" else magnitude_sofa(command)


def limited(level, command):
    peak = level[np.isfinite(level)].max()
    if command.get("normalize", True):
        level, peak = level - peak, 0.0
    return np.maximum(level, peak - float(command.get("range", 50)))


def plot(command):
    if command.get("display") == "itd":
        raise ValueError("Use the itd action for interaural time differences.")
    sofa = display_sofa(command)
    rows, angle, ear = selected_directions(sofa, command)
    axis, axis_label, level = levels(command, sofa, rows, ear)
    level = limited(level, command)
    return {"x": axis.tolist(), "y": angle.tolist(), "values": np.round(level, 3).tolist(),
            "x_label": axis_label, "y_label": PLANES[command.get("plane", "median")], "unit": "dB re max" if command.get("normalize", True) else "dB",
            "minimum": float(level.min()), "maximum": float(level.max())}


def directions(command):
    sofa = display_sofa(command)
    ear = receiver(sofa, command.get("ear", "left"))
    position = source_positions(sofa)
    everything = np.arange(position.shape[0])
    axis, axis_label, level = levels(command, sofa, everything, ear)
    level = limited(level, command)
    plane_rows, _ = plane_directions(position, command.get("plane", "median"), float(command.get("offset", 0)))
    return {"azimuth": np.round((position[:, 0] + 180) % 360 - 180, 3).tolist(), "elevation": np.round(position[:, 1], 3).tolist(),
            "x": axis.tolist(), "x_label": axis_label, "values": np.round(level, 1).tolist(), "plane": plane_rows.tolist(),
            "unit": "dB re max" if command.get("normalize", True) else "dB", "minimum": float(level.min()), "maximum": float(level.max())}


def interaural_time_differences(impulses, delay, rate, method):
    from scipy.signal import butter, hilbert, resample_poly, sosfiltfilt
    oversampling = 8
    filtered = resample_poly(sosfiltfilt(butter(8, min(3000, rate * 0.45), fs=rate, output="sos"), impulses, axis=-1), oversampling, 1, axis=-1)
    if method == "threshold":
        envelope = np.abs(filtered)
        onset = np.argmax(envelope >= envelope.max(axis=-1, keepdims=True) * 10 ** (-10 / 20), axis=-1)
        arrival = (onset / oversampling + delay) / rate
        return arrival[:, 0] - arrival[:, 1]
    envelope = np.abs(hilbert(filtered, axis=-1))
    left, right = envelope[:, 0], envelope[:, 1]
    size = 2 * envelope.shape[-1]
    correlation = np.fft.irfft(np.fft.rfft(left, size) * np.conj(np.fft.rfft(right, size)), size)
    lag = np.argmax(correlation, axis=-1)
    lag = np.where(lag >= size // 2, lag - size, lag)
    return (lag / oversampling + delay[:, 0] - delay[:, 1]) / rate


def itd(command):
    if command.get("plane", "horizontal") != "horizontal":
        raise ValueError("Interaural time differences are shown for the horizontal plane.")
    method = command.get("itd_method", "threshold")
    if method not in ITD_METHODS:
        raise ValueError(f"Unknown ITD method: {method}")
    sofa = impulse_response_sofa(command)
    if np.asarray(sofa.ReceiverPosition).shape[0] < 2:
        raise ValueError("Interaural time differences need both ears.")
    rows, angle = plane_directions(source_positions(sofa), "horizontal", float(command.get("offset", 0)))
    if len(rows) == 0:
        raise ValueError(f"No directions lie within {PLANE_TOLERANCE_DEGREES}° of this plane.")
    impulses = np.asarray(sofa.Data_IR, dtype=float)[rows, :2]
    difference = interaural_time_differences(impulses, sample_delays(sofa)[rows, :2], sampling_rate(sofa), method) * 1e6
    return {"x": angle.tolist(), "y": np.round(difference, 2).tolist(), "x_label": "Azimuth (deg)", "y_label": "ITD (µs)", "method": method}


def inspect(command):
    sofa = sf.read_sofa(str(command["source"]), verify=False)
    frequencies = np.asarray(sofa.N, dtype=float).reshape(-1)
    upsampled = upsampled_file(command["source"])
    if upsampled is not None:
        dense = sf.read_sofa(str(upsampled), verify=False)
        upsampled = {"path": str(upsampled), "directions": int(np.asarray(dense.SourcePosition).shape[0])}
    return {"frequency_range": [float(frequencies.min()), float(frequencies.max())],
            "directions": int(np.asarray(sofa.SourcePosition).shape[0]), "ears": int(np.asarray(sofa.ReceiverPosition).shape[0]),
            "upsampled": upsampled, "colormap": PARULA.hex()}


def plane_title(command):
    plane, offset = command.get("plane", "median"), float(command.get("offset", 0))
    shifted = f" at {offset:g}° elevation" if offset and plane == "horizontal" else ""
    return f"{plane} plane{shifted}"


def export(command):
    from matplotlib.colors import ListedColormap
    from matplotlib.figure import Figure
    from matplotlib.ticker import MaxNLocator, ScalarFormatter
    import matplotlib as mpl
    interaural = command.get("display") == "itd"
    data = itd(command) if interaural else plot(command)
    style = {"font.family": ["Helvetica", "Arial", "DejaVu Sans"], "font.size": 10, "axes.autolimit_mode": "round_numbers",
             "axes.xmargin": 0, "axes.ymargin": 0, "xtick.direction": "in", "ytick.direction": "in"}
    with mpl.rc_context(style):
        figure = Figure(figsize=(6, 5) if not interaural else (6, 3.6), dpi=200)
        axes = figure.add_subplot()
        if interaural:
            axes.plot(data["x"], data["y"], color="#0072bd", linewidth=1.5, marker="o", markersize=2.5)
            axes.axhline(0, color="0.6", linewidth=0.8)
            axes.grid(True, color="0.9")
        else:
            values = np.asarray(data["values"])
            mesh = axes.pcolormesh(data["x"], data["y"], values[:-1, :-1], shading="flat", vmin=data["minimum"], vmax=data["maximum"],
                                   cmap=ListedColormap(np.frombuffer(PARULA, dtype=np.uint8).reshape(-1, 3) / 255))
        if command.get("log_frequency") and data["x_label"].startswith("Frequency"):
            axes.set_xscale("log")
        else:
            axes.xaxis.set_major_locator(MaxNLocator(nbins=6, steps=[1, 2, 5, 10]))
            axes.xaxis.set_major_formatter(ScalarFormatter(useOffset=False))
        axes.yaxis.set_major_locator(MaxNLocator(nbins=10, steps=[1, 2, 5, 10]))
        axes.autoscale()
        axes.spines[["top", "right"]].set_visible(False)
        axes.set(xlabel=data["x_label"], ylabel=data["y_label"])
        subject = "Interaural time difference" if interaural else f"{command.get('ear', 'left').title()} ear"
        axes.set_title(f"{subject}, {plane_title(command)}{', upsampled' if command.get('upsampled') else ''}", fontweight="bold")
        if not interaural:
            figure.colorbar(mesh, ax=axes, label=data["unit"]).ax.tick_params(direction="in")
        figure.tight_layout()
        figure.savefig(command["output"], facecolor="white")
    return {"output": str(command["output"])}


MESH_FACES = 4000


def simulation_mesh_folder(source, ear):
    side = "Right" if ear == "right" else "Left"
    for folder in Path(source).resolve().parents:
        mesh = folder / "Projects" / side / "ObjectMeshes" / "Reference"
        if (mesh / "Nodes.txt").is_file() and (mesh / "Elements.txt").is_file():
            return mesh
    return None


def mesh(command):
    folder = simulation_mesh_folder(command["source"], command.get("ear", "left"))
    if folder is None:
        return {"path": None, "vertices": [], "faces": []}
    vertices = np.loadtxt(folder / "Nodes.txt", skiprows=1, ndmin=2)[:, 1:4]
    faces = np.loadtxt(folder / "Elements.txt", skiprows=1, ndmin=2, dtype=np.int64)[:, 1:4]
    if len(faces) > MESH_FACES:
        from .ScanPreparation import _meshlab
        meshlab = _meshlab()
        meshes = meshlab.MeshSet()
        meshes.add_mesh(meshlab.Mesh(vertex_matrix=vertices, face_matrix=faces))
        meshes.meshing_decimation_quadric_edge_collapse(targetfacenum=MESH_FACES, preservenormal=True, autoclean=True)
        vertices, faces = meshes.current_mesh().vertex_matrix(), meshes.current_mesh().face_matrix()
    return {"path": str(folder), "vertices": np.round(vertices, 5).tolist(), "faces": faces.astype(int).tolist()}


def execute(command):
    action = command.get("action")
    if action in ("inspect", "plot", "export", "directions", "itd", "mesh"):
        return {"inspect": inspect, "plot": plot, "export": export, "directions": directions, "itd": itd, "mesh": mesh}[action](command)
    raise ValueError("Unknown HRTF viewer command")
