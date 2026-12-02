# make_drone.py
# Builds the flying mob's quadcopter model and exports it for Unity.
#
#   "C:/Program Files/Blender Foundation/Blender 5.0/blender.exe" --background --factory-startup \
#       --python make_drone.py -- <out.fbx> [preview.png]
#
# A script rather than a hand-made .blend so the model can be regenerated and tweaked in
# text. Sizes are in metres: the flyer is 0.3 m across, matching AirNavigationSystem's
# agent size.
#
# NAMES MATTER to the Unity side:
#   Rotor_*  — spun by DroneVisual around their local up axis; origin is the hub.
#   Eye      — marks the FRONT. The Unity setup tool checks where it ended up after import
#              and turns the model if the axis conversion left it facing backwards.
#   Body     — the root everything hangs from.

import math
import sys

import bpy

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
OUT_FBX = argv[0] if len(argv) > 0 else "Drone.fbx"
OUT_PNG = argv[1] if len(argv) > 1 else None

# --- Scene ---------------------------------------------------------------------------

bpy.ops.wm.read_factory_settings(use_empty=True)
scene = bpy.context.scene
scene.unit_settings.system = 'METRIC'
scene.unit_settings.scale_length = 1.0


def material(name, rgb, emission=None, alpha=1.0, metallic=0.0, rough=0.5):
    m = bpy.data.materials.new(name)
    m.use_nodes = True
    bsdf = m.node_tree.nodes.get("Principled BSDF")
    bsdf.inputs["Base Color"].default_value = (*rgb, 1.0)
    bsdf.inputs["Metallic"].default_value = metallic
    bsdf.inputs["Roughness"].default_value = rough
    if emission is not None:
        bsdf.inputs["Emission Color"].default_value = (*emission, 1.0)
        bsdf.inputs["Emission Strength"].default_value = 4.0
    if alpha < 1.0:
        bsdf.inputs["Alpha"].default_value = alpha
    m.diffuse_color = (*rgb, alpha)  # what Workbench shows in the preview
    return m


MAT_BODY = material("Drone_Body", (0.06, 0.065, 0.075), metallic=0.3, rough=0.35)
MAT_ACCENT = material("Drone_Accent", (1.0, 0.42, 0.05), rough=0.45)
MAT_ROTOR = material("Drone_Rotor", (0.18, 0.18, 0.2), rough=0.6)
MAT_EYE = material("Drone_Eye", (1.0, 0.08, 0.05), emission=(1.0, 0.1, 0.05))


def finish(obj, name, mat, parent=None):
    obj.name = name
    obj.data.name = name
    obj.data.materials.append(mat)
    if parent is not None:
        obj.parent = parent
        obj.matrix_parent_inverse = parent.matrix_world.inverted()
    bpy.ops.object.shade_smooth() if obj.type == 'MESH' else None
    return obj


def select_only(obj):
    bpy.ops.object.select_all(action='DESELECT')
    obj.select_set(True)
    bpy.context.view_layer.objects.active = obj


def apply_all(obj):
    select_only(obj)
    bpy.ops.object.transform_apply(location=False, rotation=True, scale=True)


# --- Body ----------------------------------------------------------------------------

bpy.ops.mesh.primitive_cube_add(size=1.0, location=(0, 0, 0))
body = bpy.context.active_object
body.scale = (0.11, 0.15, 0.045)
apply_all(body)
bev = body.modifiers.new("Bevel", 'BEVEL')
bev.width = 0.015
bev.segments = 3
finish(body, "Body", MAT_BODY)
select_only(body)
bpy.ops.object.modifier_apply(modifier="Bevel")

# Canopy: a flattened dome on top, in the accent colour.
bpy.ops.mesh.primitive_uv_sphere_add(radius=1.0, segments=24, ring_count=12, location=(0, 0.005, 0.022))
canopy = bpy.context.active_object
canopy.scale = (0.045, 0.06, 0.022)
apply_all(canopy)
finish(canopy, "Canopy", MAT_ACCENT, body)

# Eye: the front. Blender's front is -Y.
bpy.ops.mesh.primitive_uv_sphere_add(radius=0.013, segments=16, ring_count=8, location=(0, -0.078, 0.0))
eye = bpy.context.active_object
finish(eye, "Eye", MAT_EYE, body)

# --- Arms, motors, rotors -------------------------------------------------------------

ARM_REACH = 0.105   # centre to motor, metres
ROTOR_RADIUS = 0.05

corners = {
    "FL": (-1, -1),
    "FR": (1, -1),
    "BL": (-1, 1),
    "BR": (1, 1),
}

for tag, (sx, sy) in corners.items():
    mx = sx * ARM_REACH / math.sqrt(2)
    my = sy * ARM_REACH / math.sqrt(2)
    angle = math.atan2(my, mx)

    # Arm: a cylinder lying along its diagonal.
    bpy.ops.mesh.primitive_cylinder_add(radius=0.008, depth=ARM_REACH, vertices=12,
                                        location=(mx * 0.5, my * 0.5, 0.0),
                                        rotation=(0.0, math.pi / 2, angle))
    arm = bpy.context.active_object
    finish(arm, f"Arm_{tag}", MAT_BODY, body)

    # Motor pod.
    bpy.ops.mesh.primitive_cylinder_add(radius=0.016, depth=0.026, vertices=16,
                                        location=(mx, my, 0.006))
    motor = bpy.context.active_object
    finish(motor, f"Motor_{tag}", MAT_ACCENT, body)

    # Guard ring around the rotor.
    bpy.ops.mesh.primitive_torus_add(major_radius=ROTOR_RADIUS + 0.006, minor_radius=0.004,
                                     major_segments=32, minor_segments=8,
                                     location=(mx, my, 0.022))
    guard = bpy.context.active_object
    finish(guard, f"Guard_{tag}", MAT_ACCENT, body)

    # Rotor: hub + two blades, ORIGIN AT THE HUB so it spins in place.
    bpy.ops.mesh.primitive_cylinder_add(radius=0.006, depth=0.008, vertices=12,
                                        location=(mx, my, 0.024))
    rotor = bpy.context.active_object
    blade_len = ROTOR_RADIUS - 0.004
    for i in range(2):
        a = math.radians(30 + 180 * i)
        # Each blade runs from the hub outward, with a little pitch so it reads as a prop.
        bpy.ops.mesh.primitive_cube_add(
            size=1.0,
            location=(mx + math.cos(a) * blade_len * 0.5, my + math.sin(a) * blade_len * 0.5, 0.024),
            rotation=(0.18, 0.0, a))
        blade = bpy.context.active_object
        blade.scale = (blade_len, 0.012, 0.0025)
        apply_all(blade)
        bpy.ops.object.select_all(action='DESELECT')
        blade.select_set(True)
        rotor.select_set(True)
        bpy.context.view_layer.objects.active = rotor
        bpy.ops.object.join()
    finish(rotor, f"Rotor_{tag}", MAT_ROTOR, body)

# Landing skids.
for sx in (-1, 1):
    bpy.ops.mesh.primitive_cylinder_add(radius=0.005, depth=0.16, vertices=10,
                                        location=(sx * 0.05, 0.0, -0.04),
                                        rotation=(math.pi / 2, 0.0, 0.0))
    skid = bpy.context.active_object
    finish(skid, f"Skid_{'L' if sx < 0 else 'R'}", MAT_BODY, body)
    for sy in (-1, 1):
        bpy.ops.mesh.primitive_cylinder_add(radius=0.004, depth=0.03, vertices=8,
                                            location=(sx * 0.045, sy * 0.045, -0.026),
                                            rotation=(0.0, sx * 0.25, 0.0))
        strut = bpy.context.active_object
        finish(strut, f"Strut_{'L' if sx < 0 else 'R'}{'F' if sy < 0 else 'B'}", MAT_BODY, body)

# --- Export --------------------------------------------------------------------------

bpy.ops.object.select_all(action='SELECT')
bpy.ops.export_scene.fbx(
    filepath=OUT_FBX,
    use_selection=False,
    object_types={'MESH', 'EMPTY'},
    apply_unit_scale=True,
    apply_scale_options='FBX_SCALE_UNITS',
    axis_forward='-Z',
    axis_up='Y',
    bake_space_transform=True,
    mesh_smooth_type='FACE',
    use_mesh_modifiers=True,
    add_leaf_bones=False,
    bake_anim=False,
)
print(f"[make_drone] exported {OUT_FBX}")

# --- Preview render ------------------------------------------------------------------

if OUT_PNG:
    bpy.ops.object.camera_add(location=(0.42, -0.5, 0.32))
    cam = bpy.context.active_object
    direction = -cam.location
    cam.rotation_euler = direction.to_track_quat('-Z', 'Y').to_euler()
    cam.data.lens = 50
    scene.camera = cam

    bpy.ops.object.light_add(type='SUN', location=(1, -1, 2))
    bpy.context.active_object.data.energy = 3.0

    scene.render.engine = 'BLENDER_WORKBENCH'
    scene.display.shading.light = 'STUDIO'
    scene.display.shading.color_type = 'MATERIAL'
    scene.display.shading.show_shadows = True
    scene.display.shading.show_cavity = True
    scene.render.resolution_x = 900
    scene.render.resolution_y = 700
    scene.render.film_transparent = False
    scene.world = bpy.data.worlds.new("World") if scene.world is None else scene.world
    scene.render.filepath = OUT_PNG
    bpy.ops.render.render(write_still=True)
    print(f"[make_drone] preview {OUT_PNG}")
