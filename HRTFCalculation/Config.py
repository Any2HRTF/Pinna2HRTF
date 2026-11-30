from __future__ import annotations

import os
import platform
import sys
from pathlib import Path
from typing import Any, Literal

import yaml
import warnings
from .Compatibility import LEGACY_DISTANCE_IMPORTED, import_legacy_distance, import_legacy_head_settings, read_settings

from pydantic import BaseModel, ConfigDict, Field, field_validator, model_validator


DEFAULT_EVALUATION_GRID = "ARI_Grid"
BUNDLED_EVALUATION_GRID_PATH = Path(__file__).resolve().parent / "EvaluationGrids" / DEFAULT_EVALUATION_GRID
OUTPUT_DIR_REQUIRED = "Set paths.output_dir to a writable project folder. Only settings loaded from a YAML file default to that file's folder."


def worktree_root() -> Path:
    candidates = []
    env_root = os.environ.get("PINNA2HRTF_ROOT")
    if env_root:
        candidates.append(Path(env_root).expanduser())
    if getattr(sys, "frozen", False):
        candidates.append(Path(sys.executable).resolve())
    candidates.extend([Path.cwd().resolve(), Path(__file__).resolve()])
    for candidate in candidates:
        start = candidate if candidate.is_dir() else candidate.parent
        for root in (start, *start.parents):
            if (root / "Paper").exists() and (root / "External").exists():
                return root
            if root.name == "Pinna2HRTF" and (root.parent / "Paper").exists() and (root.parent / "External").exists():
                return root.parent
            if (root / "pyproject.toml").exists() and (root / "HRTFCalculation").exists():
                return root
    return Path(__file__).resolve().parent.parent


def default_resource(name: str) -> Path:
    path = Path(__file__).resolve().parent / "Inference" / "resources" / name
    if sys.platform == "darwin" and path.suffix == ".pth":
        native = path.with_suffix(".coreml.json")
        if native.is_file():
            return native
    return path


def executable_name(name: str) -> str:
    if platform.system() == "Windows" and not name.lower().endswith(".exe"):
        return f"{name}.exe"
    return name


class PathsConfig(BaseModel):
    model_config = ConfigDict(extra="forbid")

    edited_left_ear: Path | None = None
    edited_right_ear: Path | None = None
    left_ear: Path | None = None
    right_ear: Path | None = None
    output_dir: Path | None = None
    external_deps_dir: Path = Field(default_factory=lambda: worktree_root() / "External")
    mesh2hrtf_path: Path | None = None
    numcalc_executable: Path | None = None
    mesh_grading_executable: Path | None = None
    evaluation_grid: str = DEFAULT_EVALUATION_GRID


class ScanPreparationConfig(BaseModel):
    model_config = ConfigDict(extra="forbid", allow_inf_nan=False)

    enabled: bool = False
    scan_path: Path | None = None
    original_scan_path: Path | None = None
    rotation_degrees: float | None = None
    require_manual_review: bool = False
    reviewed_left: Path | None = None
    reviewed_right: Path | None = None
    prepare_left: bool = True
    prepare_right: bool = True
    target_edge_mm: float = Field(default=0.75, gt=0)
    left_margin_mm: float = Field(default=20.0, ge=0)
    right_margin_mm: float = Field(default=10.0, ge=0)
    side_min_mm: float = Field(default=30.0, ge=0)
    side_max_mm: float = Field(default=110.0, gt=0)
    crop_polygon_xz: list[tuple[float, float]] = Field(default_factory=lambda: [
        (-31, 48), (27, 48), (27, 8), (21, -25), (11, -38),
        (-15, -34), (-31, -12), (-37, 15)])

    @model_validator(mode="after")
    def validate_crop(self):
        if self.side_max_mm <= self.side_min_mm:
            raise ValueError("side_max_mm must exceed side_min_mm")
        if len(self.crop_polygon_xz) < 3:
            raise ValueError("crop_polygon_xz requires at least three vertices")
        points = self.crop_polygon_xz
        turns = []
        for i in range(len(points)):
            a, b, c = points[i-2], points[i-1], points[i]
            turns.append((b[0]-a[0])*(c[1]-b[1]) - (b[1]-a[1])*(c[0]-b[0]))
        if not (all(t > 0 for t in turns) or all(t < 0 for t in turns)):
            raise ValueError("crop_polygon_xz must be strictly convex and ordered")
        return self


class InferenceConfig(BaseModel):
    model_config = ConfigDict(extra="forbid")

    enabled: bool = False
    model_config_file: Path = Field(default_factory=lambda: default_resource("Local 3 Views.yaml"))
    model_checkpoint: Path = Field(default_factory=lambda: default_resource("Local 3 Views.pth"))
    target_left_folder: str = "Input/Left"
    target_right_folder: str = "Input/Right"
    prediction_left_folder: str = "Intermediates/Left"
    prediction_right_folder: str = "Intermediates/Right"
    prediction_parameters_left_folder: str = "Intermediates/Left"
    prediction_parameters_right_folder: str = "Intermediates/Right"
    use_predictions_for_preprocessing: bool = False


class ManualPPMConfig(BaseModel):
    model_config = ConfigDict(extra="forbid")

    enabled: bool = False
    left_mesh: Path | None = None
    right_mesh: Path | None = None
    left_parameters: Path | None = None
    right_parameters: Path | None = None
    left_blend: Path | None = None
    right_blend: Path | None = None
    left_source: Path | None = None
    right_source: Path | None = None
    left_source_identity: str | None = None
    right_source_identity: str | None = None
    template_blend: Path | None = None


class PreprocessingConfig(BaseModel):
    model_config = ConfigDict(extra="forbid")

    enabled: bool = True
    write_intermediates: bool = True
    head_radius_scale: float = 1.01
    head_width_scale: float = 1.39
    head_height_scale: float = 1.5
    head_taper_percent: float = Field(default=0.0, allow_inf_nan=False)
    torso_mode: Literal["off", "geometric", "acoustic"] = "off"
    torso_width_mm: float = Field(default=459.0, gt=0, allow_inf_nan=False)
    torso_depth_mm: float = Field(default=238.68, gt=0, allow_inf_nan=False)
    torso_height_mm: float = Field(default=134.2, gt=0, allow_inf_nan=False)
    ear_cut_clearance_scale: float = 1.3
    ear_cut_mode: Literal["ellipse", "projected_footprint", "exact"] = "ellipse"
    ear_canal_closer_mode: Literal["legacy", "interpolated"] = "legacy"
    projected_cut_margin: float = 10.0
    ear_distance: float | None = None

    @model_validator(mode="before")
    @classmethod
    def legacy_distance(cls, data):
        return import_legacy_head_settings(import_legacy_distance({"preprocessing": data}))["preprocessing"] if isinstance(data, dict) else data

    @field_validator("ear_distance")
    @classmethod
    def validate_distance(cls, value):
        if value is not None:
            from .Geometry import positive
            return positive(value, "Ear distance")
        return value
    seam_smoothing_iterations: int = 5
    seam_smoothing_factor: float = 0.35
    mesh_min_edge_length: float = 0.5
    mesh_max_edge_length: float = 10.0
    mesh_max_error: float = 0.5
    mesh_gamma: float = 0.2
    mesh_gamma_opposite: float = 0.1
    skip_mesh_grading: Literal[False] = False
    source_type_left: str = "Left ear"
    source_type_right: str = "Right ear"
    title: str = "HRTF Simulation"
    method: str = "ML-FMM BEM"
    min_frequency: int = 0
    max_frequency: int = 24000
    frequency_vector_type: str = "Num steps"
    frequency_step_count: int = Field(default=129, ge=2)
    compute_hrirs: bool = True
    pictures: bool = False
    reference: bool = True
    unit: str = "mm"
    speed_of_sound: str = "346.18"
    air_density: str = "1.1839"
    material_search_paths: str = "None"
    source_assignment_tolerance: float = 2.0
    source_assignment_mode: Literal["landmark", "legacy_axis"] = "landmark"
    source_assignment_face_count: int = Field(default=6, ge=1)
    source_position_left: tuple[float, float, float] | None = None
    source_position_right: tuple[float, float, float] | None = None
    source_position_input_left: tuple[float, float, float] | None = None
    source_position_input_right: tuple[float, float, float] | None = None

class NumCalcConfig(BaseModel):
    model_config = ConfigDict(extra="forbid")

    enabled: bool = False
    mode: Literal["local", "slurm"] = "local"
    adaptive_fmm_length: bool = True
    max_ram_load_gb: float | None = None
    ram_safety_factor: float = 1.05
    starting_order: Literal["high", "low", "alternate"] = "alternate"
    wait_time: int = 15
    max_instances: int = Field(default=1, ge=1)
    max_cpu_load: int = 90
    memory: str = "64G"
    partition: str = "c"
    qos: str = "c_medium"
    time_limit: str = "24:00:00"
    array_concurrency: int = 4


class PostprocessingConfig(BaseModel):
    model_config = ConfigDict(extra="forbid")

    enabled: bool = False
    output_sofa_dir: Path | None = None
    overwrite: bool = True
    resample_hrirs: bool = False
    sampling_rate: int = Field(default=48000, ge=2)
    normalize: bool = True
    level_offset_db: float = -30.0
    spatial_upsampling: bool = False
    spatial_subdivisions: int = Field(default=3, ge=0, le=5)
    spatial_normalize: bool = False
    matlab_executable: Path | None = Field(default=None, deprecated="Ignored; spatial upsampling no longer uses MATLAB.")
    amt_path: Path | None = Field(default=None, deprecated="Ignored; spatial upsampling no longer uses the AMT.")

    @field_validator("sampling_rate")
    @classmethod
    def validate_sampling_rate(cls, value: int) -> int:
        if value <= 0 or value % 10:
            raise ValueError("sampling_rate must be a positive integer divisible by 10 Hz")
        return value


class AcousticTorsoConfig(BaseModel):
    model_config = ConfigDict(extra="forbid")

    gain: float = Field(default=1 / 3, ge=0, allow_inf_nan=False)
    min_source_elevation_deg: float | None = Field(default=None, ge=-90, le=90, allow_inf_nan=False)
    max_angular_gap_deg: float = Field(default=12.0, gt=0, lt=90, allow_inf_nan=False)
    symmetry: Literal["auto", "require", "off"] = "auto"
    missing_policy: Literal["error", "skip"] = "error"
    delay_model: Literal["algazi", "reijniers"] = "algazi"
    model_source_distance_m: float = Field(default=100.0, gt=0, allow_inf_nan=False)
    apply_shadow: bool = True
    normalize_reflection_mix: bool = True

    @model_validator(mode="before")
    @classmethod
    def import_retired_options(cls, value):
        from .Compatibility import import_retired_acoustic_interpolation
        return import_retired_acoustic_interpolation(value)


class UIConfig(BaseModel):
    model_config = ConfigDict(extra="forbid")

    ear_model_method: Literal["mesh2ppm", "manual", "none"] | None = None
    last_opened_config: Path | None = None
    last_opened_project: Path | None = None
    mesh_background: str = "white"
    show_axes: bool = True


class PipelineConfig(BaseModel):
    model_config = ConfigDict(extra="forbid")

    paths: PathsConfig = Field(default_factory=PathsConfig)
    scan_preparation: ScanPreparationConfig = Field(default_factory=ScanPreparationConfig)
    inference: InferenceConfig = Field(default_factory=InferenceConfig)
    manual_ppm: ManualPPMConfig = Field(default_factory=ManualPPMConfig)
    preprocessing: PreprocessingConfig = Field(default_factory=PreprocessingConfig)
    numcalc: NumCalcConfig = Field(default_factory=NumCalcConfig)
    postprocessing: PostprocessingConfig = Field(default_factory=PostprocessingConfig)
    ui: UIConfig = Field(default_factory=UIConfig)
    acoustic_torso: AcousticTorsoConfig = Field(default_factory=AcousticTorsoConfig)

    @model_validator(mode="after")
    def acoustic_hrir_output(self):
        if self.preprocessing.torso_mode == "acoustic" and not self.preprocessing.compute_hrirs:
            raise ValueError("Acoustic torso modelling requires preprocessing.compute_hrirs: true.")
        return self

    def resolved(self, base_dir: Path | None = None) -> "PipelineConfig":
        clone = self.model_copy(deep=True)
        method = clone.ui.ear_model_method
        if method is not None:
            clone.manual_ppm.enabled = method == "manual"
            clone.inference.enabled = clone.inference.use_predictions_for_preprocessing = method == "mesh2ppm"
        base = Path(base_dir or Path.cwd()).resolve()
        if clone.paths.output_dir is None:
            if base_dir is None:
                raise ValueError(OUTPUT_DIR_REQUIRED)
            clone.paths.output_dir = base
        for section_name in ("paths", "scan_preparation", "inference", "manual_ppm", "postprocessing", "ui"):
            section = getattr(clone, section_name)
            for name, value in section:
                if isinstance(value, Path):
                    setattr(section, name, resolve_path(value, base))
        inference_folder_replacements = {
            "Intermediates/Prediction STL Left": "Intermediates/Left",
            "Intermediates/Prediction STL Right": "Intermediates/Right",
            "Intermediates/Prediction Parameters Left": "Intermediates/Left",
            "Intermediates/Prediction Parameters Right": "Intermediates/Right",
        }
        for name in ("prediction_left_folder", "prediction_right_folder", "prediction_parameters_left_folder", "prediction_parameters_right_folder"):
            value = getattr(clone.inference, name)
            if value in inference_folder_replacements:
                setattr(clone.inference, name, inference_folder_replacements[value])
        if clone.paths.mesh2hrtf_path is None:
            clone.paths.mesh2hrtf_path = clone.paths.external_deps_dir / "src" / "Mesh2HRTF" / "mesh2hrtf"
        if clone.paths.numcalc_executable is None:
            clone.paths.numcalc_executable = clone.paths.external_deps_dir / "bin" / executable_name("NumCalc")
        if clone.paths.mesh_grading_executable is None:
            clone.paths.mesh_grading_executable = clone.paths.external_deps_dir / "bin" / executable_name("hrtf_mesh_grading")
        if clone.postprocessing.output_sofa_dir is None:
            clone.postprocessing.output_sofa_dir = clone.paths.output_dir / "HRTF"
        return clone

    def yaml_dict(self) -> dict[str, Any]:
        return self.model_dump(mode="json", exclude_none=True)


def resolve_path(path: Path, base: Path) -> Path:
    expanded = Path(path).expanduser()
    if expanded.is_absolute():
        return expanded
    return (base / expanded).resolve()


def load_config(path: str | Path) -> PipelineConfig:
    config_path = Path(path).expanduser().resolve()
    _, text, _ = read_settings(config_path)
    return config_from_text(text, config_path.parent)


def config_from_text(text: str, config_dir: Path) -> PipelineConfig:
    data = yaml.safe_load(text) or {}
    config = PipelineConfig.model_validate(import_legacy_distance(data)).resolved(config_dir)
    preprocessing = data.get("preprocessing")
    if isinstance(preprocessing, dict) and "head_radius" in preprocessing and "ear_distance" not in preprocessing:
        warnings.warn(LEGACY_DISTANCE_IMPORTED, UserWarning)
    return config


def save_config(config: PipelineConfig | dict[str, Any], path: str | Path) -> None:
    config_path = Path(path).expanduser().resolve()
    config_path.parent.mkdir(parents=True, exist_ok=True)
    data = config.yaml_dict() if isinstance(config, PipelineConfig) else PipelineConfig.model_validate(import_legacy_distance(config)).yaml_dict()
    with config_path.open("w", encoding="utf-8") as file:
        yaml.safe_dump(data, file, sort_keys=False)


def template_config() -> dict[str, Any]:
    template = PipelineConfig().yaml_dict()
    template["paths"] = {
        "left_ear": "/path/to/left.stl",
        "right_ear": "/path/to/right.stl",
        "output_dir": "runs/example",
        "evaluation_grid": DEFAULT_EVALUATION_GRID,
    }
    del template["inference"]["model_config_file"], template["inference"]["model_checkpoint"]
    return template
