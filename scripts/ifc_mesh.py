"""Independent measurements of triangulated IFC solids in world coordinates."""

import ifcopenshell.geom
import ifcopenshell.util.shape
import numpy as np


def measure(settings, product, direction=None):
    shape = ifcopenshell.geom.create_shape(settings, product)
    points = ifcopenshell.util.shape.get_vertices(shape.geometry)
    faces = ifcopenshell.util.shape.get_faces(shape.geometry)
    assert len(points) >= 8 and len(faces) >= 12, product
    # Use a nearby origin for signed tetrahedra. Absolute survey coordinates
    # can otherwise lose more than a cubic centimetre on a small wall.
    triangles = (points - points[0])[faces]
    volume = abs(np.linalg.det(triangles).sum()) / 6
    assert volume > 0, product
    if direction is not None:
        x, y = direction
        points = points @ np.array([[x, -y, 0], [y, x, 0], [0, 0, 1]])
    return points.min(axis=0), points.max(axis=0), volume
