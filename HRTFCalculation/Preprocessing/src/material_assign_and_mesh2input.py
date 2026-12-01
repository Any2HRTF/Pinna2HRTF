"""
Estimates the ear canal position for a .ply graded head mesh located in head,
applies the materials with corresponding naming (check the mesh2hrtf documentation / tutorials for more details),
and uses the mesh2input add-on to export the head and create a project folder in filepath which is ready for NumCalc.

Lukas Thalhammer, Acoustics Research Institute
September 2024
"""

import os
import bpy
import bmesh # type: ignore
import numpy as np


def check_addon():
    import addon_utils # type: ignore

    addon_name = 'mesh2input'

    success = addon_utils.enable(addon_name)
    if success:
        print("enabled", success.bl_info['name'])
    else:
        print(addon_name, "is not found")

    return success

def install_addon(path):
    bpy.ops.preferences.addon_install(filepath=path)
    bpy.ops.preferences.addon_enable(module='mesh2input')


def main(head, source_type=None, filepath=None, mesh2hrtf_path=None,
         min_frequency=0, max_frequency=24000, frequency_vector_type="Num steps", frequency_step_count=129, 
         title='PPM model generated HRTF', method='ML-FMM BEM',
         pictures=False, reference=True, computeHRIRs=True, unit='mm', speedOfSound='346.18',
         densityOfMedium='1.1839', evaluationGrids='Default', materialSearchPaths="None",
         tolerance=2, source_position=None, source_assignment_mode="landmark", source_face_count=6):
    bpy.ops.wm.read_factory_settings(use_empty=True)

    if not check_addon():
        if not mesh2hrtf_path:
            raise ValueError("The Blender mesh2input add-on is not enabled and no Mesh2HRTF path was given to install it from. Set paths.mesh2hrtf_path.")
        install_addon(os.path.join(str(mesh2hrtf_path), "Mesh2Input", "mesh2input.py"))

    bpy.ops.wm.ply_import(filepath=head)

    me = bpy.context.object.data
    bpy.context.object.name = 'Reference'

    bm = bmesh.new()
    bm.from_mesh(me)
    bm.faces.ensure_lookup_table()

    m_skin = bpy.data.materials.new("Skin")
    m_skin.diffuse_color = (1,1,0,1)
    m_le = bpy.data.materials.new("Left ear")
    m_le.diffuse_color = (0,0,1,1)
    m_re = bpy.data.materials.new("Right ear")
    m_re.diffuse_color = (1,0,0,1)
    me.materials.append(m_skin)
    me.materials.append(m_le)
    me.materials.append(m_re)
    centers = np.asarray([[f.calc_center_median().x, f.calc_center_median().y, f.calc_center_median().z] for f in bm.faces])
    source_face_count = min(max(int(source_face_count), 1), len(bm.faces))

    if source_position is not None and source_assignment_mode == "landmark":
        source_position = np.asarray(source_position, dtype=float)
        distances = np.linalg.norm(centers - source_position, axis=1)
        indices = np.argsort(distances, kind="stable")[:source_face_count]
        if source_type == "Left ear":
            material_index = 1
        elif source_type == "Right ear":
            material_index = 2
        else:
            material_index = 1 if source_position[1] >= 0 else 2
        for index in indices:
            bm.faces[int(index)].material_index = material_index
        print(f"assigned {source_type} source by landmark at faces {[int(index) for index in indices]}, maximum distance {float(distances[indices].max()):.3f} mm")
    else:
        left_index = None
        right_index = None
        left_y = -np.inf
        right_y = np.inf

        for f in bm.faces:
            med = f.calc_center_median()
            f_dist = np.sqrt(med.x**2 + med.z**2)
            if f_dist < tolerance:
                if med.y > left_y:
                    left_y = med.y
                    left_index = f.index
                if med.y < right_y:
                    right_y = med.y
                    right_index = f.index

        if left_index is None or right_index is None:
            for f in bm.faces:
                med = f.calc_center_median()
                if med.y > left_y:
                    left_y = med.y
                    left_index = f.index
                if med.y < right_y:
                    right_y = med.y
                    right_index = f.index

        left_indices = np.argsort(np.linalg.norm(centers - centers[left_index], axis=1), kind="stable")[:source_face_count]
        right_indices = np.argsort(np.linalg.norm(centers - centers[right_index], axis=1), kind="stable")[:source_face_count]
        for index in left_indices:
            bm.faces[int(index)].material_index = 1
        for index in right_indices:
            bm.faces[int(index)].material_index = 2
        print(f"assigned sources by legacy axis heuristic at faces {[int(index) for index in left_indices]} and {[int(index) for index in right_indices]}")

    bm.to_mesh(me)
    bm.free()

    bpy.ops.mesh2input.inp(
        title=title,
        method=method,
        sourceType=source_type,
        filepath=filepath,
        programPath=mesh2hrtf_path,
        pictures=pictures,
        reference=reference,
        computeHRIRs=computeHRIRs,
        unit=unit,
        speedOfSound=speedOfSound,
        densityOfMedium=densityOfMedium,
        evaluationGrids=evaluationGrids,
        materialSearchPaths=materialSearchPaths,
        minFrequency=min_frequency,
        maxFrequency=max_frequency,
        frequencyVectorType=frequency_vector_type,
        frequencyVectorValue=frequency_step_count
        )

    print("done. ready for NumCalc")
