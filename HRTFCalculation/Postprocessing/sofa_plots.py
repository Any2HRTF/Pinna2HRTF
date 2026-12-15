"""Python port of the MagMedian and MagHorizontal plots of SOFAplotHRTF (SOFA Toolbox, EUPL 1.2, Acoustics Research Institute)."""
from pathlib import Path

import numpy as np
from ..SofaIO import install_windows_paths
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
PLANES = {"median": "Elevation (deg)", "horizontal": "Azimuth (deg)"}


def impulse_responses(sofa):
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
    return np.real(np.fft.ifft(np.concatenate([full, mirrored], axis=-1), length, axis=-1)), rate


def source_positions(sofa):
    position = np.asarray(sofa.SourcePosition, dtype=float).copy()
    if str(sofa.SourcePosition_Type).lower() == "cartesian":
        x, y, z = position.T
        position = np.column_stack([(np.degrees(np.arctan2(y, x)) + 180) % 360 - 180, np.degrees(np.arctan2(z, np.hypot(x, y))), np.sqrt(x * x + y * y + z * z)])
    return position


def plane_magnitudes(impulses, rate, position, receiver, plane, threshold=2, floor=-50):
    azimuth, elevation = position[:, 0].copy(), position[:, 1].copy()
    if plane == "horizontal":
        azimuth[azimuth > 180] -= 360
        selected = np.flatnonzero((elevation < threshold) & (elevation > -threshold))
        angle = azimuth[selected]
    else:
        back = np.abs(azimuth) > 90
        elevation[back], azimuth[back] = 180 - elevation[back], 180 - azimuth[back]
        selected = np.flatnonzero((azimuth < threshold) & (azimuth > -threshold))
        angle = elevation[selected]
    length = impulses.shape[-1]
    magnitude = 20 * np.log10(np.abs(np.fft.fft(impulses[selected, receiver], axis=-1)))[:, :length // 2]
    magnitude -= magnitude.max()
    magnitude[magnitude < floor] = floor
    order = np.argsort(angle, kind="stable")
    return np.arange(magnitude.shape[1]) * rate / length, angle[order], magnitude[order]


def plot_planes(sofa_path, output_dir):
    from matplotlib.colors import ListedColormap
    from matplotlib.figure import Figure
    from matplotlib.ticker import MaxNLocator, ScalarFormatter
    import matplotlib as mpl
    sofa = sf.read_sofa(str(sofa_path), verify=False)
    impulses, rate = impulse_responses(sofa)
    position = source_positions(sofa)
    colormap = ListedColormap(np.frombuffer(PARULA, dtype=np.uint8).reshape(-1, 3) / 255)
    style = {"font.family": ["Helvetica", "Arial", "DejaVu Sans"], "font.size": 10, "axes.autolimit_mode": "round_numbers",
             "axes.xmargin": 0, "axes.ymargin": 0, "xtick.direction": "in", "ytick.direction": "in"}
    written = []
    for plane, label in PLANES.items():
        with mpl.rc_context(style):
            figure = Figure(figsize=(10, 5.5), dpi=150)
            for receiver, title in enumerate(["Left ear", "Right ear"][:impulses.shape[1]]):
                axes = figure.add_subplot(1, 2, receiver + 1)
                frequency, angle, magnitude = plane_magnitudes(impulses, rate, position, receiver, plane)
                if len(angle) < 2:
                    continue
                mesh = axes.pcolormesh(frequency, angle, magnitude[:-1, :-1], shading="flat", cmap=colormap, vmin=magnitude.min(), vmax=magnitude.max())
                axes.xaxis.set_major_locator(MaxNLocator(nbins=5, steps=[1, 2, 5, 10]))
                axes.yaxis.set_major_locator(MaxNLocator(nbins=10, steps=[1, 2, 5, 10]))
                axes.autoscale()
                axes.spines[["top", "right"]].set_visible(False)
                axes.xaxis.set_major_formatter(ScalarFormatter(useOffset=False))
                axes.ticklabel_format(style="plain")
                axes.set(xlabel="Frequency (Hz)", ylabel=label)
                axes.set_title(title, fontweight="bold")
                figure.colorbar(mesh, ax=axes).ax.tick_params(direction="in")
            figure.tight_layout()
            target = Path(output_dir) / f"{Path(sofa_path).stem}_{plane}_plane.png"
            figure.savefig(target, facecolor="white")
            written.append(target)
    return written
