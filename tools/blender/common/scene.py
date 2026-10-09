"""Scene and object helpers shared by every WingSim aircraft pipeline (run inside Blender).

Model space convention used by every WingSim aircraft model (Blender axes):
  * origin  : nose tip, on the fuselage centre line
  * -Y      : forward (nose), +Y aft
  * +Z      : up
  * -X      : right wing (pilot's right), +X left wing
  * units   : metres, real-world scale
The glTF exporter turns this into Y-up / +Z-forward, which is the glTF "asset faces +Z" convention.
The runtime maps it into the simulation body frame (X fwd, Y right, Z down) as
  body = (-Y, -X, -Z).
"""
import bpy
import mathutils


def mesh_objects(objs=None):
    return [o for o in (objs if objs is not None else bpy.data.objects) if o.type == 'MESH']


def world_bounds(objs):
    mn = mathutils.Vector((float('inf'),) * 3)
    mx = mathutils.Vector((float('-inf'),) * 3)
    for o in objs:
        for v in o.data.vertices:
            w = o.matrix_world @ v.co
            for i in range(3):
                mn[i] = min(mn[i], w[i])
                mx[i] = max(mx[i], w[i])
    return mn, mx


def object_bounds(o):
    return world_bounds([o])


def world_verts(objs):
    return [o.matrix_world @ v.co for o in objs for v in o.data.vertices]


def section_points(objs, axis, value):
    """Points where the edges of `objs` cross the plane `axis = value` (exact planar section; works
    on low-poly meshes whose vertices are far from the plane)."""
    pts = []
    for o in objs:
        vs = [o.matrix_world @ v.co for v in o.data.vertices]
        for e in o.data.edges:
            a, b = vs[e.vertices[0]], vs[e.vertices[1]]
            da, db = a[axis] - value, b[axis] - value
            if (da < 0) != (db < 0):
                pts.append(a + (b - a) * (da / (da - db)))
    return pts


def bake_transforms_and_flatten():
    """Bakes world transforms into mesh data, removes the hierarchy and every non-mesh object."""
    meshes = mesh_objects()
    worlds = {o.name: o.matrix_world.copy() for o in meshes}
    for o in meshes:
        if o.data.users > 1:
            o.data = o.data.copy()
    for o in meshes:
        o.parent = None
        o.data.transform(worlds[o.name])
        o.matrix_world = mathutils.Matrix.Identity(4)
    for o in [o for o in bpy.data.objects if o.type != 'MESH']:
        bpy.data.objects.remove(o, do_unlink=True)
    for o in mesh_objects():
        if len(o.data.polygons) == 0:
            bpy.data.objects.remove(o, do_unlink=True)
    purge_orphans()


def transform_all(matrix):
    for o in mesh_objects():
        o.data.transform(matrix)
        o.data.update()


def purge_orphans():
    for _ in range(3):
        for coll in (bpy.data.meshes, bpy.data.materials, bpy.data.images):
            for block in list(coll):
                if block.users == 0:
                    coll.remove(block)


def ensure_collection(name, parent=None):
    coll = bpy.data.collections.get(name)
    if coll is None:
        coll = bpy.data.collections.new(name)
        (parent or bpy.context.scene.collection).children.link(coll)
    return coll


def move_to_collection(obj, coll):
    for c in list(obj.users_collection):
        c.objects.unlink(obj)
    coll.objects.link(obj)


def join(objects, name):
    """Joins meshes into the first one (keeps material slots) and renames the result."""
    objects = [o for o in objects if o is not None]
    if not objects:
        return None
    target = objects[0]
    if len(objects) > 1:
        bpy.ops.object.select_all(action='DESELECT')
        for o in objects:
            o.select_set(True)
        bpy.context.view_layer.objects.active = target
        bpy.ops.object.join()
    target.name = name
    target.data.name = name
    return target


def frame_matrix(origin, x_axis, up_hint=(0.0, 0.0, 1.0)):
    """World matrix with its origin at `origin`, local X along `x_axis`, local Z = `up_hint`
    orthogonalised against X and local Y completing a right-handed frame."""
    x = mathutils.Vector(x_axis).normalized()
    up = mathutils.Vector(up_hint)
    z = (up - x * up.dot(x)).normalized()
    y = z.cross(x)
    return mathutils.Matrix((
        (x.x, y.x, z.x, origin[0]),
        (x.y, y.y, z.y, origin[1]),
        (x.z, y.z, z.z, origin[2]),
        (0, 0, 0, 1)))


def set_frame(obj, origin, x_axis, up_hint=(0.0, 0.0, 1.0)):
    """Places the object's origin at `origin` with local X along `x_axis` (geometry stays put).

    Local Z is `up_hint` orthogonalised against X, local Y completes a right-handed frame.
    """
    frame = frame_matrix(origin, x_axis, up_hint)
    world = obj.matrix_world.copy()
    obj.data.transform(frame.inverted() @ world)
    obj.matrix_world = frame


def parent_keep_transform(child, parent):
    world = child.matrix_world.copy()
    child.parent = parent
    child.matrix_parent_inverse = mathutils.Matrix.Identity(4)
    child.matrix_world = world


def set_origin(obj, point):
    """Moves the object origin to `point` (world) without moving the geometry."""
    offset = mathutils.Vector(point) - obj.matrix_world.translation
    obj.data.transform(mathutils.Matrix.Translation(-offset))
    obj.matrix_world.translation += offset


def new_empty(name, parent=None, location=(0, 0, 0), matrix=None):
    """Empty node at `location` (or with the full world `matrix`)."""
    e = bpy.data.objects.new(name, None)
    bpy.context.scene.collection.objects.link(e)
    e.matrix_world = matrix if matrix is not None else mathutils.Matrix.Translation(location)
    if parent is not None:
        parent_keep_transform(e, parent)
    return e


def apply_hierarchy(parts, hierarchy, root):
    """Parents every part to `hierarchy[name]` (another part or the root), keeping world transforms."""
    for child, parent in hierarchy.items():
        if child not in parts:
            continue
        parent_keep_transform(parts[child], parts.get(parent, root))
