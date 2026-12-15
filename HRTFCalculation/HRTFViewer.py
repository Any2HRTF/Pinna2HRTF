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
PLANES = {"horizontal": "Azimuth (deg)", "median": "Elevation (deg)", "sagittal": "Polar angle (deg)"}
PLOT_IMAGES = ("HRIR_*_3D_*_plane.jpeg", "HRTF_*_plane.png")


def remove_plot_images(folder):
    for pattern in PLOT_IMAGES:
        for image in Path(folder).glob(pattern):
            image.unlink()


def impulse_responses(sofa):
    if hasattr(sofa, "Data_IR"):
        impulses = np.asarray(sofa.Data_IR, dtype=float)
        delay = np.broadcast_to(np.rint(np.asarray(sofa.Data_Delay, dtype=float)).astype(int), impulses.shape[:2])
        return impulses, float(np.asarray(sofa.Data_SamplingRate).reshape(-1)[0]), delay
    frequencies = np.asarray(sofa.N, dtype=float).reshape(-1)
    spectra = np.asarray(sofa.Data_Real) + 1j * np.asarray(sofa.Data_Imag)
    rate = frequencies.max() * 2
    if np.sum(np.diff(np.diff(frequencies))):
        length = rate / min(np.diff(frequencies).min(), frequencies[0])
        length = int(2 * (np.floor(length / 2 + 1.5) - 1))
        bins, size = np.rint(frequencies * length / rate).astype(int), length // 2 + 1
    else:
        length, bins, size = 2 * (len(frequencies) - 1), np.arange(len(frequencies)), len(frequencies)
    full = np.zeros(spectra.shape[:2] + (size,), dtype=complex)
    full[..., bins] = spectra
    mirrored = np.conj(full[..., 1:-1 if length % 2 == 0 else None][..., ::-1])
    impulses = np.real(np.fft.ifft(np.concatenate([full, mirrored], axis=-1), length, axis=-1))
    return impulses, rate, np.zeros(impulses.shape[:2], dtype=int)


def spectra(sofa):
    if hasattr(sofa, "Data_IR"):
        impulses, rate, _ = impulse_responses(sofa)
        return np.abs(np.fft.rfft(impulses, axis=-1)), np.fft.rfftfreq(impulses.shape[-1], 1 / rate)
    return np.abs(np.asarray(sofa.Data_Real) + 1j * np.asarray(sofa.Data_Imag)), np.asarray(sofa.N, dtype=float).reshape(-1)


def source_positions(sofa):
    position = np.asarray(sofa.SourcePosition, dtype=float).copy()
    if str(sofa.SourcePosition_Type).lower() == "cartesian":
        x, y, z = position.T
        position = np.column_stack([(np.degrees(np.arctan2(y, x)) + 180) % 360 - 180, np.degrees(np.arctan2(z, np.hypot(x, y))), np.sqrt(x * x + y * y + z * z)])
    return position


def plane_directions(position, plane, offset=0.0, tolerance=2.0):
    azimuth, elevation = position[:, 0].copy(), position[:, 1].copy()
    if plane == "horizontal":
        azimuth[azimuth > 180] -= 360
        selected = np.flatnonzero((elevation < offset + tolerance) & (elevation > offset - tolerance))
        angle = azimuth[selected]
    elif plane == "median":
        back = np.abs(azimuth) > 90
        elevation[back], azimuth[back] = 180 - elevation[back], 180 - azimuth[back]
        selected = np.flatnonzero((azimuth < tolerance) & (azimuth > -tolerance))
        angle = elevation[selected]
    elif plane == "sagittal":
        a, e = np.radians(azimuth), np.radians(elevation)
        lateral = np.degrees(np.arcsin(np.clip(np.sin(a) * np.cos(e), -1, 1)))
        polar = np.degrees(np.arctan2(np.sin(e), np.cos(a) * np.cos(e)))
        polar[polar < -90] += 360
        selected = np.flatnonzero((lateral < offset + tolerance) & (lateral > offset - tolerance))
        angle = polar[selected]
    else:
        raise ValueError(f"Unknown plane: {plane}")
    order = np.argsort(angle, kind="stable")
    return selected[order], angle[order]


def smooth(power, frequencies, fraction):
    if not fraction:
        return power
    low, high = frequencies * 2 ** (-0.5 / fraction), frequencies * 2 ** (0.5 / fraction)
    weights = ((frequencies[None, :] >= low[:, None]) & (frequencies[None, :] <= high[:, None])).astype(float)
    weights[frequencies <= 0] = np.eye(len(frequencies))[frequencies <= 0]
    return power @ (weights / weights.sum(axis=1, keepdims=True)).T


def receiver(sofa, ear):
    count = np.asarray(sofa.ReceiverPosition).shape[0]
    index = {"left": 0, "right": 1}[ear]
    if index >= count:
        raise ValueError(f"The SOFA file has no {ear} ear.")
    return index


def plot(command):
    sofa = sf.read_sofa(str(command["source"]), verify=False)
    ear = receiver(sofa, command.get("ear", "left"))
    plane = command.get("plane", "median")
    rows, angle = plane_directions(source_positions(sofa), plane, float(command.get("offset", 0)), float(command.get("tolerance", 2)))
    if len(rows) == 0:
        raise ValueError("No directions lie within the tolerance of this plane.")
    if command.get("display", "magnitude") == "etc":
        impulses, rate, delay = impulse_responses(sofa)
        selected = impulses[rows, ear]
        if not hasattr(sofa, "Data_IR"):
            selected = np.roll(selected, int(round(rate / 1000)) - int(np.argmax((selected ** 2).sum(axis=0))), axis=-1)
        length = selected.shape[-1]
        shift = delay[rows, ear] - delay[rows, ear].min()
        level = np.full((len(rows), length + shift.max()), -np.inf)
        for row, start in enumerate(shift):
            with np.errstate(divide="ignore"):
                level[row, start:start + length] = 20 * np.log10(np.abs(selected[row]))
        axis, axis_label = np.arange(level.shape[1]) * 1000 / rate, "Time (ms)"
    else:
        magnitude, frequencies = spectra(sofa)
        low, high = float(command.get("min_frequency", 0)), float(command.get("max_frequency", np.inf))
        power = smooth(magnitude[rows, ear] ** 2, frequencies, int(command.get("smoothing", 0)))
        keep = (frequencies >= low) & (frequencies <= high)
        if command.get("log_frequency"):
            keep &= frequencies > 0
        if keep.sum() < 2:
            raise ValueError("The frequency range contains fewer than two frequencies.")
        with np.errstate(divide="ignore"):
            level = 10 * np.log10(power[:, keep])
        axis, axis_label = frequencies[keep], "Frequency (Hz)"
    peak = level[np.isfinite(level)].max()
    if command.get("normalize", True):
        level, peak = level - peak, 0.0
    level = np.maximum(level, peak - float(command.get("range", 50)))
    return {"x": axis.tolist(), "y": angle.tolist(), "values": np.round(level, 3).tolist(),
            "x_label": axis_label, "y_label": PLANES[plane], "unit": "dB re max" if command.get("normalize", True) else "dB",
            "minimum": float(level.min()), "maximum": float(level.max())}


def inspect(command):
    source = Path(command["source"])
    sofa = sf.read_sofa(str(source), verify=False)
    _, frequencies = spectra(sofa)
    folder = source.parent
    files = sorted(folder.glob("HRTF_*.sofa")) + sorted(folder.glob("HRIR_*.sofa")) + sorted(folder.glob("Upsampled/*/*.sofa"))
    return {"sources": [{"path": str(path), "label": str(path.relative_to(folder))} for path in files],
            "frequency_range": [float(frequencies[frequencies > 0].min()), float(frequencies.max())],
            "directions": int(np.asarray(sofa.SourcePosition).shape[0]), "ears": int(np.asarray(sofa.ReceiverPosition).shape[0]),
            "colormap": PARULA.hex()}


def export(command):
    from matplotlib.colors import ListedColormap
    from matplotlib.figure import Figure
    from matplotlib.ticker import MaxNLocator, ScalarFormatter
    import matplotlib as mpl
    data = plot(command)
    style = {"font.family": ["Helvetica", "Arial", "DejaVu Sans"], "font.size": 10, "axes.autolimit_mode": "round_numbers",
             "axes.xmargin": 0, "axes.ymargin": 0, "xtick.direction": "in", "ytick.direction": "in"}
    with mpl.rc_context(style):
        figure = Figure(figsize=(6, 5), dpi=200)
        axes = figure.add_subplot()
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
        axes.set_title(f"{command.get('ear', 'left').title()} ear, {command.get('plane', 'median')} plane", fontweight="bold")
        figure.colorbar(mesh, ax=axes, label=data["unit"]).ax.tick_params(direction="in")
        figure.tight_layout()
        figure.savefig(command["output"], facecolor="white")
    return {"output": str(command["output"])}


def execute(command):
    action = command.get("action")
    if action in ("inspect", "plot", "export"):
        return {"inspect": inspect, "plot": plot, "export": export}[action](command)
    raise ValueError("Unknown HRTF viewer command")
