from __future__ import annotations

import codecs
import os
import platform
import sys
from pathlib import Path, PurePosixPath, PureWindowsPath
from typing import Any, Literal

import yaml
from pydantic import BaseModel, ConfigDict, Field, field_validator, model_validator


DEFAULT_HEAD_TAPER_PERCENT = 20.0
DEFAULT_HEAD_RADIUS_FACTOR = 1.01
DEFAULT_EVALUATION_GRID = "ARI_Grid"
BUNDLED_EVALUATION_GRID_PATH = Path(__file__).resolve().parent / "EvaluationGrids" / DEFAULT_EVALUATION_GRID
EVALUATION_GRID_FILES = ("Nodes.txt", "Elements.txt")
OUTPUT_DIR_REQUIRED = "Set paths.output_dir to a writable project folder. Only settings loaded from a YAML file default to that file's folder."


def worktree_root() -> Path:
    candidates = []
    env_root = os.environ.get("PINNA2HRTF_ROOT")
    if env_root:
        candidates.append(Path(env_root).expanduser())
    if getattr(sys, "frozen", False):
        candidates.append(Path(sys.executable).resolve())
    candidates.append(Path(__file__).resolve())
    for candidate in candidates:
        start = candidate if candidate.is_dir() else candidate.parent
        for root in (start, *start.parents):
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
    reviewed_left: Path | None = None
    reviewed_right: Path | None = None
    prepare_left: bool = True
    prepare_right: bool = True
    whole_head: bool = False
    close_holes: bool = True
    target_edge_mm: float = Field(default=0.75, gt=0)
    left_margin_mm: float = Field(default=20.0, ge=0)
    right_margin_mm: float = Field(default=20.0, ge=0)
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
    head_radius_mm: float | None = Field(default=None, gt=0, allow_inf_nan=False)
    head_radius_factor: float | None = Field(default=DEFAULT_HEAD_RADIUS_FACTOR, gt=0, allow_inf_nan=False)
    head_width_factor: float = Field(default=1.39, gt=0, allow_inf_nan=False)
    head_height_factor: float = Field(default=1.5, gt=0, allow_inf_nan=False)
    head_taper_percent: float = Field(default=DEFAULT_HEAD_TAPER_PERCENT, allow_inf_nan=False)
    torso_mode: Literal["off", "geometric", "acoustic"] = "off"
    torso_width_mm: float = Field(default=459.0, gt=0, allow_inf_nan=False)
    torso_depth_mm: float = Field(default=238.68, gt=0, allow_inf_nan=False)
    torso_height_mm: float = Field(default=134.2, gt=0, allow_inf_nan=False)
    ear_cut_clearance_scale: float = 1.3
    ear_cut_mode: Literal["ellipse", "projected_footprint", "exact"] = "ellipse"
    ear_canal_closer_mode: Literal["legacy", "interpolated"] = "legacy"
    projected_cut_margin: float = 10.0
    ear_distance: float | None = None
    ear_lateral_offset_mm: float | None = Field(default=None, allow_inf_nan=False)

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
    skip_mesh_grading: bool = False
    source_type_left: str = "Left ear"
    source_type_right: str = "Right ear"
    title: str = "HRTF Simulation"
    method: str = "ML-FMM BEM"
    min_frequency: int = Field(default=0, ge=0)
    max_frequency: int = Field(default=24000, gt=0)
    frequency_vector_type: Literal["Num steps", "Step size"] = "Num steps"
    frequency_step_count: int = Field(default=129, ge=1)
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

    @model_validator(mode="after")
    def validate_frequency_plan(self):
        error, _ = frequency_plan(self.min_frequency, self.max_frequency, self.frequency_step_count, self.frequency_vector_type)
        if error:
            raise ValueError(error)
        return self

    @property
    def hrir_frequency_warning(self) -> str | None:
        return frequency_plan(self.min_frequency, self.max_frequency, self.frequency_step_count, self.frequency_vector_type)[1]

    @property
    def exports_hrirs(self) -> bool:
        return self.compute_hrirs and self.hrir_frequency_warning is None


def frequency_plan(minimum: int, maximum: int, value: int, vector_type: str) -> tuple[str | None, str | None]:
    if minimum < 0 or maximum <= 0 or maximum < minimum:
        return "Choose a nonnegative minimum and a positive maximum at least as large as the minimum.", None
    if value < 1:
        return "Use a positive frequency step count or step size.", None
    if maximum == minimum:
        count = 1
    elif vector_type == "Step size":
        intervals, remainder = divmod(maximum - minimum, value)
        if remainder:
            return "The frequency step size must divide the frequency range exactly.", None
        count = intervals + 1
    elif value < 2:
        return "Use at least two frequency steps for a range, or set both endpoints to the same positive frequency.", None
    else:
        count = value
    if minimum > 0:
        return None, "HRIR export requires a minimum frequency of 0 Hz. Only HRTFs will be exported."
    if count < 3:
        return None, "HRIR export requires at least two calculated frequencies above 0 Hz. Only HRTFs will be exported."
    return None, None


class NumCalcConfig(BaseModel):
    model_config = ConfigDict(extra="forbid")

    enabled: bool = False
    mode: Literal["local", "slurm"] = "local"
    adaptive_fmm_length: bool = True
    max_ram_load_gb: float | None = None
    ram_safety_factor: float = 1.05
    starting_order: Literal["high", "low", "alternate"] = "alternate"
    wait_time: int = 15
    automatic_instances: bool = False
    max_instances: int = Field(default=1, ge=1)
    max_cpu_load: int = 90
    keep_computer_awake: bool = True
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
    resample_hrirs: bool = True
    sampling_rate: int = Field(default=48000, ge=2)
    normalize: bool = True
    level_offset_db: float = -30.0
    spatial_upsampling: bool = False
    spatial_subdivisions: int = Field(default=3, ge=0, le=5)
    spatial_normalize: bool = False

    @field_validator("sampling_rate")
    @classmethod
    def validate_sampling_rate(cls, value: int) -> int:
        if value <= 0 or value % 10:
            raise ValueError("sampling_rate must be a positive integer divisible by 10 Hz")
        return value


class AcousticTorsoConfig(BaseModel):
    model_config = ConfigDict(extra="forbid")

    gain: float = Field(default=1 / 3, ge=0, allow_inf_nan=False)
    max_angular_gap_deg: float = Field(default=12.0, gt=0, lt=90, allow_inf_nan=False)
    delay_model: Literal["algazi", "reijniers"] = "algazi"
    model_source_distance_m: float = Field(default=100.0, gt=0, allow_inf_nan=False)
    apply_shadow: bool = True
    normalize_reflection_mix: bool = True

    @model_validator(mode="before")
    @classmethod
    def drop_retired(cls, data):
        if isinstance(data, dict):
            return {key: value for key, value in data.items() if key not in RETIRED_SETTINGS["acoustic_torso"]}
        return data


class ProjectInfoConfig(BaseModel):
    model_config = ConfigDict(extra="forbid")

    created_with_version: str | None = None


class UIConfig(BaseModel):
    model_config = ConfigDict(extra="forbid")

    ear_model_method: Literal["mesh2ppm", "manual", "none"] | None = None
    last_opened_config: Path | None = None
    last_opened_project: Path | None = None
    mesh_background: str = "white"
    show_axes: bool = True


# Settings that no longer have an effect; older project files may still contain them, and saving drops them.
RETIRED_SETTINGS = {
    "scan_preparation": ("require_manual_review",),
    "preprocessing": ("head_adaptive_ovalness", "head_ovalness_strength", "head_min_width_scale", "head_max_height_scale", "head_y_deformation"),
    "postprocessing": ("matlab_executable", "amt_path"),
    "acoustic_torso": ("interpolation", "min_source_elevation_deg", "symmetry", "missing_policy"),
}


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
    project: ProjectInfoConfig = Field(default_factory=ProjectInfoConfig)

    @model_validator(mode="before")
    @classmethod
    def drop_retired(cls, data):
        for section, keys in RETIRED_SETTINGS.items():
            for key in keys if isinstance(data, dict) and isinstance(data.get(section), dict) else ():
                data[section].pop(key, None)
        return data

    @model_validator(mode="after")
    def acoustic_hrir_output(self):
        if self.preprocessing.torso_mode == "acoustic" and not self.preprocessing.exports_hrirs:
            raise ValueError("Acoustic torso modelling requires HRIR export. Use a minimum frequency of 0 Hz and at least two calculated frequencies above 0 Hz.")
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
    if expanded.is_absolute() or PureWindowsPath(str(path)).is_absolute() or PurePosixPath(str(path)).is_absolute():
        return expanded
    return (base / expanded).resolve()


def evaluation_grid_path(config: PipelineConfig) -> Path:
    grid = Path(config.paths.evaluation_grid)
    if config.paths.evaluation_grid == DEFAULT_EVALUATION_GRID:
        return BUNDLED_EVALUATION_GRID_PATH
    if not grid.is_absolute():
        return config.paths.mesh2hrtf_path / "Mesh2Input" / "EvaluationGrids" / "Data" / grid
    return grid


def evaluation_grid_missing(config: PipelineConfig) -> bool:
    return not all((evaluation_grid_path(config) / name).is_file() for name in EVALUATION_GRID_FILES)


def settings_text(raw: bytes) -> str:
    for bom, encoding in ((codecs.BOM_UTF8, "utf-8-sig"), (codecs.BOM_UTF16_LE, "utf-16-le"), (codecs.BOM_UTF16_BE, "utf-16-be")):
        if raw.startswith(bom):
            return raw.decode(encoding)
    for encoding in ("utf-8", "cp1252"):
        try:
            return raw.decode(encoding)
        except UnicodeDecodeError:
            pass
    return raw.decode("latin-1")


def load_config(path: str | Path) -> PipelineConfig:
    config_path = Path(path).expanduser().resolve()
    return config_from_text(settings_text(config_path.read_bytes()), config_path.parent)


def config_from_text(text: str, config_dir: Path) -> PipelineConfig:
    return PipelineConfig.model_validate(yaml.safe_load(text) or {}).resolved(config_dir)


def save_config(config: PipelineConfig | dict[str, Any], path: str | Path) -> None:
    config_path = Path(path).expanduser().resolve()
    config_path.parent.mkdir(parents=True, exist_ok=True)
    data = config.yaml_dict() if isinstance(config, PipelineConfig) else PipelineConfig.model_validate(config).yaml_dict()
    with config_path.open("w", encoding="utf-8") as file:
        yaml.safe_dump(data, file, sort_keys=False)


def template_config() -> dict[str, Any]:
    template = PipelineConfig().yaml_dict()
    template["preprocessing"].pop("head_radius_factor")
    template["preprocessing"]["head_radius_mm"] = None
    template["paths"] = {
        "left_ear": "/path/to/left.stl",
        "right_ear": "/path/to/right.stl",
        "output_dir": "runs/example",
        "evaluation_grid": DEFAULT_EVALUATION_GRID,
    }
    del template["inference"]["model_config_file"], template["inference"]["model_checkpoint"]
    return template
