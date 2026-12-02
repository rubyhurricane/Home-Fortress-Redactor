# make_nav_runner.py
# Builds the runner ball of navigation mode (NavRunners.cs) and exports it for Unity.
#
#   "C:/Program Files/Blender Foundation/Blender 5.0/blender.exe" --background --factory-startup \
#       --python make_nav_runner.py -- <out.fbx> [preview.png]
#
# Output goes to Assets/GAME/Resources/NavRunner/NavRunnerBall.fbx: NavRunners loads it with
# Resources.Load<Mesh>, because the component is added from code and has no inspector
# reference to hold it.
#
# UNIT DIAMETER. The ball is 1 m across (radius 0.5) on purpose: NavRunners sets the
# transform's scale to the ball diameter, so the size stays one inspector number and the
# collider radius (0.5 local) lines up with the mesh with no extra maths.
#
# An ICOSPHERE, not a UV sphere. A 6 cm ball needs no more than ~320 triangles, and the
# icosphere spreads them evenly instead of piling them up at the poles. Unity's built-in
# sphere is 768 triangles; there are six runners.

import sys

import bpy

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
OUT_FBX = argv[0] if len(argv) > 0 else "NavRunnerBall.fbx"
OUT_PNG = argv[1] if len(argv) > 1 else None

SUBDIVISIONS = 3      # Blender counts the bare icosahedron as 1: 3 -> 320 tris, 162 verts
RADIUS = 0.5          # unit diameter, see the header

# --- Scene ---------------------------------------------------------------------------

bpy.ops.wm.read_factory_settings(use_empty=True)
scene = bpy.context.scene
scene.unit_settings.system = 'METRIC'
scene.unit_settings.scale_length = 1.0

# Preview colour only (#D84213, what Workbench shows). Unity does not import materials
# from this file — NavRunners builds its own from the NavRunner shader.
mat = bpy.data.materials.new("NavRunner_Ball")
mat.diffuse_color = (0.847, 0.259, 0.075, 1.0)

bpy.ops.mesh.primitive_ico_sphere_add(subdivisions=SUBDIVISIONS, radius=RADIUS,
                                      location=(0.0, 0.0, 0.0))
ball = bpy.context.active_object
ball.name = "NavRunnerBall"
ball.data.name = "NavRunnerBall"
ball.data.materials.append(mat)

# Smooth normals: at 6 cm the facets would read as a dice, not a ball.
for poly in ball.data.polygons:
    poly.use_smooth = True

# --- Export --------------------------------------------------------------------------

bpy.ops.export_scene.fbx(
    filepath=OUT_FBX,
    use_selection=False,
    object_types={'MESH'},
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
tris = sum(len(p.vertices) - 2 for p in ball.data.polygons)
print(f"[make_nav_runner] exported {OUT_FBX} — {len(ball.data.vertices)} verts, {tris} tris")

# --- Preview render ------------------------------------------------------------------

if OUT_PNG:
    bpy.ops.object.camera_add(location=(1.6, -2.0, 1.2))
    cam = bpy.context.active_object
    cam.rotation_euler = (-cam.location).to_track_quat('-Z', 'Y').to_euler()
    cam.data.lens = 50
    scene.camera = cam

    scene.render.engine = 'BLENDER_WORKBENCH'
    scene.display.shading.light = 'STUDIO'
    scene.display.shading.color_type = 'MATERIAL'
    scene.render.resolution_x = 500
    scene.render.resolution_y = 500
    scene.world = bpy.data.worlds.new("World") if scene.world is None else scene.world
    scene.render.filepath = OUT_PNG
    bpy.ops.render.render(write_still=True)
    print(f"[make_nav_runner] preview {OUT_PNG}")
