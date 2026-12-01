import numpy as np
import trimesh
from HRTFCalculation.LiveEvents import emit_live_event


def head(left_ear, right_ear, export_path, radius_scale=1.01, width_scale=1.39, height_scale=1.5, taper_percent=0.0, subdivisions=7, torso_mode="off", torso_width_mm=459.0, torso_depth_mm=238.68, torso_height_mm=134.2):
    ears = [("left", left_ear), ("right", right_ear)]
    ears = [(side, ear) for side, ear in ears if ear is not None]
    if not ears:
        raise ValueError("At least one ear mesh is required")
    outlines = {}
    for side, ear in ears:
        entities = ear.outline().entities
        if len(entities) == 0:
            raise Exception(f"The {side} ear mesh has no boundary loop. Check for non-manifolds!")
        outlines[side] = max((entity.discrete(ear.vertices) for entity in entities), key=len)
    radii = {side: np.abs(np.mean(outline, axis=0)[1]) for side, outline in outlines.items()}
    if len(radii) == 2 and np.abs(radii["left"] - radii["right"]) > 4:
        emit_live_event("Left and right ear sizes differ substantially", level="warning")
        print("Warning: left and right ear radius are quite asymmetrical.")
    radius = np.mean(list(radii.values())) * radius_scale
    print(f"radius: {radius:.2f}")
    print(f"head scale x/y/z: {width_scale:.3f}/1.000/{height_scale:.3f}")
    dummy_head = trimesh.creation.icosphere(subdivisions, radius)

    if not np.isfinite(taper_percent):
        raise ValueError("Head taper must be a finite percentage.")
    if taper_percent != 0:
        width_factors = 1 + dummy_head.vertices[:, 2] * taper_percent / 10000
        if np.any(width_factors <= 0):
            raise ValueError("Head taper would collapse or invert the head. Reduce its strength or the head radius.")
        dummy_head.vertices[:, 1] *= width_factors

    dummy_head.apply_scale((width_scale, 1, height_scale))

    if torso_mode == "geometric":
        from HRTFCalculation.Preprocessing.src.create_torso import geometric_torso
        emit_live_event("Joining the head, neck and geometric torso")
        dummy_head = geometric_torso(dummy_head, radius, torso_width_mm, torso_depth_mm, torso_height_mm)
    elif torso_mode != "off":
        raise ValueError("Torso modelling must be off or geometric. Acoustic torso modelling is not available yet.")
    dummy_head.export(export_path)
    return radius
