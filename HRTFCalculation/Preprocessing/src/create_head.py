import numpy as np
import trimesh
from HRTFCalculation.Config import DEFAULT_HEAD_TAPER_PERCENT
from HRTFCalculation.Geometry import resolve_head_radius
from HRTFCalculation.LiveEvents import emit_live_event


def head(ear_distances, export_path, radius_factor=None, width_factor=1.39, height_factor=1.5, taper_percent=DEFAULT_HEAD_TAPER_PERCENT, subdivisions=7, torso_mode="off", torso_width_mm=459.0, torso_depth_mm=238.68, torso_height_mm=134.2, *, radius_mm=None):
    radii = {side: abs(distance) for side, distance in ear_distances.items()}
    if not radii:
        raise ValueError("At least one ear mesh is required")
    if len(radii) == 2 and np.abs(radii["left"] - radii["right"]) > 4:
        emit_live_event("Left and right ear distances from the head center differ by more than 4 mm", level="warning")
        print("Warning: left and right ear distances from the head center differ by more than 4 mm.")
    radius = resolve_head_radius(float(np.mean(list(radii.values()))), radius_mm, radius_factor)
    print(f"radius: {radius:.2f}")
    print(f"head factors x/y/z: {width_factor:.3f}/1.000/{height_factor:.3f}")
    dummy_head = trimesh.creation.icosphere(subdivisions, radius)

    if not np.isfinite(taper_percent):
        raise ValueError("Head taper must be a finite percentage.")
    if taper_percent != 0:
        width_factors = 1 + dummy_head.vertices[:, 2] * taper_percent / 10000
        if np.any(width_factors <= 0):
            raise ValueError("Head taper would collapse or invert the head. Reduce its strength or the head radius.")
        dummy_head.vertices[:, 1] *= width_factors

    dummy_head.apply_scale((width_factor, 1, height_factor))

    if torso_mode == "geometric":
        from HRTFCalculation.Preprocessing.src.create_torso import geometric_torso
        emit_live_event("Joining the head, neck and geometric torso")
        dummy_head = geometric_torso(dummy_head, radius, torso_width_mm, torso_depth_mm, torso_height_mm)
    elif torso_mode != "off":
        raise ValueError("Torso modelling must be off or geometric. Acoustic torso modelling is not available yet.")
    dummy_head.export(export_path)
    return radius
