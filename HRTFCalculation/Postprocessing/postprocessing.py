from pathlib import Path

import mesh2hrtf as m2h
import numpy as np
from ..SofaIO import install_windows_paths
install_windows_paths()
import sofar as sf


def native_hrir_rate(sofa):
    return round(2 * np.asarray(sofa.N).reshape(-1)[-1])


def hrir_export_name(hrtf_path, rate):
    stem = Path(hrtf_path).stem.removeprefix("HRTF_")
    return f"HRIR_{stem}_{rate}Hz.sofa"


def write_free_field_conventions(path):
    sofa = sf.read_sofa(str(path))
    free_field = sf.Sofa({"TF": "SimpleFreeFieldHRTF", "FIR": "SimpleFreeFieldHRIR"}[sofa.GLOBAL_DataType])
    custom = {}
    for name, value in vars(sofa).items():
        if name.startswith("_") or name in free_field._read_only_attr:
            continue
        if hasattr(free_field, name):
            setattr(free_field, name, value)
        elif name.startswith("GLOBAL_"):
            custom[name.removeprefix("GLOBAL_")] = value
    sf.write_sofa(str(path), free_field)
    if custom:
        from netCDF4 import Dataset
        with Dataset(path, "a") as out:
            out.setncatts(custom)


def on_fft_grid(frequencies):
    frequencies = np.asarray(frequencies, dtype=float).reshape(-1)
    return abs(frequencies[0] - (frequencies[1] - frequencies[0])) <= .1


def fft_grid_hrtf(sofa):
    frequencies = np.asarray(sofa.N, dtype=float).reshape(-1)
    if on_fft_grid(frequencies):
        return sofa
    count = max(2, int(round(frequencies[-1] / (frequencies[1] - frequencies[0]))))
    grid = frequencies[-1] * np.arange(1, count + 1) / count
    pressure = np.asarray(sofa.Data_Real) + 1j * np.asarray(sofa.Data_Imag)
    phase = np.unwrap(np.angle(pressure), axis=-1)
    slope = (phase[..., 1] - phase[..., 0]) / (frequencies[1] - frequencies[0])
    intercept = phase[..., 0] - frequencies[0] * slope
    phase -= 2 * np.pi * np.round(intercept / (2 * np.pi))[..., None]
    from scipy.interpolate import interp1d
    support = np.concatenate(([0.0], frequencies))
    magnitude = np.concatenate((np.ones(pressure.shape[:-1] + (1,)), np.abs(pressure)), axis=-1)
    phase = np.concatenate((np.zeros(pressure.shape[:-1] + (1,)), phase), axis=-1)
    regridded = interp1d(support, magnitude, axis=-1)(grid) * np.exp(1j * interp1d(support, phase, axis=-1)(grid))
    result = sf.Sofa(sofa.GLOBAL_SOFAConventions)
    for name, value in vars(sofa).items():
        if not name.startswith("_") and name not in result._read_only_attr and hasattr(result, name):
            setattr(result, name, value)
    result.N = grid
    result.Data_Real = regridded.real
    result.Data_Imag = regridded.imag
    return result


def write_hrir_from_hrtf(hrtf_path, speed_of_sound, resample_rate=None, acoustic_dc=None, torso_mode="off"):
    sofa = fft_grid_hrtf(sf.read_sofa(str(hrtf_path)))
    native_rate = native_hrir_rate(sofa)
    shift = int(np.round(0.30 * native_rate / float(speed_of_sound)))
    hrir = m2h.compute_hrirs(sofa, shift)
    if acoustic_dc is not None:
        ir = np.asarray(hrir.Data_IR)
        hrir.Data_IR = ir + (acoustic_dc[..., None] - 1) / ir.shape[-1]
    hrir.GLOBAL_History = (f"{sofa.GLOBAL_History}\nConverted from {hrtf_path.name} using Mesh2HRTF; "
                           f"causal shift {shift} samples at {native_rate} Hz.").strip()
    if resample_rate is not None and resample_rate != native_rate:
        hrir = m2h.resample_sofa_file(hrir, resample_rate)
    rate = int(np.asarray(hrir.Data_SamplingRate).reshape(-1)[0])
    destination = hrtf_path.with_name(hrir_export_name(hrtf_path, rate))
    if destination.exists():
        raise FileExistsError(destination)
    sf.write_sofa(str(destination), hrir)
    if torso_mode != "off":
        from netCDF4 import Dataset
        with Dataset(destination, "a") as out:
            out.setncattr("Pinna2HRTF_TorsoModel", torso_mode)
    return destination


def normalize_sofa_files(output_dir, level_offset_db):
    gain = 10 ** (level_offset_db / 20)
    for sofa_path in sorted(Path(output_dir).glob("*.sofa")):
        sofa = sf.read_sofa(str(sofa_path))
        if hasattr(sofa, "Data_IR"):
            sofa.Data_IR = np.asarray(sofa.Data_IR) * gain
        if hasattr(sofa, "Data_Real"):
            sofa.Data_Real = np.asarray(sofa.Data_Real) * gain
        if hasattr(sofa, "Data_Imag"):
            sofa.Data_Imag = np.asarray(sofa.Data_Imag) * gain
        sofa.GLOBAL_Comment = f"{getattr(sofa, 'GLOBAL_Comment', '')} Broadband level offset of {level_offset_db:g} dB applied during Pinna2HRTF postprocessing.".strip()
        sf.write_sofa(str(sofa_path), sofa)
