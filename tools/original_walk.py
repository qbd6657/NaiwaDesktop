import math
from pathlib import Path
from typing import NamedTuple

import numpy as np
from PIL import Image

from walk_timing import balance, STRIDE, FRAMES_PER_SECOND, FRAMES_PER_STEP, JOINTS, STEPS, foot_motion, foot_transform, ground_audit


WIDTH, HEIGHT = 1024, 1536
PATCH = (110, 958, 930, HEIGHT)
LAST_FRAME = STEPS * FRAMES_PER_STEP


class LegPose(NamedTuple):
    hip: np.ndarray
    new_hip: np.ndarray
    knee: np.ndarray
    new_knee: np.ndarray
    ankle: np.ndarray
    new_ankle: np.ndarray
    thigh_angle: float
    shin_angle: float
    foot_angle: float


def smooth(values):
    weight = np.clip(values, 0, 1)
    return weight * weight * (3 - 2 * weight)


def leg_divide(y):
    # Follow the actual gap between the legs and between the original feet.
    return np.interp(y, (1072, 1090, 1100, 1180, 1300, 1360, 1390, 1420, 1535),
                     (528, 528, 529, 534, 556, 589, 565, 481, 481))


def rotation(before, after):
    old = np.asarray(before)
    new = np.asarray(after)
    cross = old[0] * new[1] - old[1] * new[0]
    return math.atan2(cross, np.dot(old, new))


def turn(points, origin, destination, angle):
    x, y = (points - origin).T
    c, s = np.cos(angle), np.sin(angle)
    return np.column_stack((x * c - y * s, x * s + y * c)) + destination


def leg_pose(t, side):
    hip, knee, ankle, _, _ = (np.array(point) for point in JOINTS[side])
    _, lift, foot_angle, _, _ = foot_motion(t, side)
    new_ankle = np.array(foot_transform(ankle, t, side))
    dx, dy, roll = balance(t)
    origin = np.array((512, 1485.312))
    new_ankle = turn(new_ankle[None,:],origin+(dx,dy),origin,-roll)[0]
    foot_angle -= roll
    travel = new_ankle - ankle
    # Direct the knee along its passing arc. The nearly straight standing
    # leg otherwise snaps sideways as an IK solver approaches full extension.
    new_hip = hip + np.array((0.065 * travel[0] - 0.10 * lift, -0.18 * lift))
    fraction = (knee[1] - hip[1]) / (ankle[1] - hip[1])
    new_knee = knee + (1 - fraction) * (new_hip - hip) + fraction * travel
    bend = (.35 if side else .54) * lift + .24*max(0, -travel[1])
    new_knee += np.array((-bend, -0.085 * lift))
    thigh_angle = rotation(knee - hip, new_knee - new_hip)
    shin_angle = rotation(ankle - knee, new_ankle - new_knee)
    return LegPose(hip, new_hip, knee, new_knee, ankle, new_ankle, thigh_angle, shin_angle, foot_angle)


def section_curve(y, stations, points):
    first, knee, ankle = points
    lengths = np.diff(stations)
    upper = (knee - first) / lengths[0]
    lower = (ankle - knee) / lengths[1]
    medial = (upper + lower) / 2
    above = y < stations[1]
    segment = np.where(above, 0, 1)
    interval = lengths[segment, None]
    u = ((y - stations[segment]) / interval[:, 0]).clip(0, 1)[:, None]
    p0 = np.asarray(points)[segment]
    p1 = np.asarray(points)[segment + 1]
    slopes = np.array((upper, medial, lower))
    m0, m1 = slopes[segment] * interval, slopes[segment + 1] * interval
    u2, u3 = u * u, u * u * u
    centers = ((2*u3 - 3*u2 + 1) * p0 + (u3 - 2*u2 + u) * m0
               + (-2*u3 + 3*u2) * p1 + (u3 - u2) * m1)
    tangent = ((6*u2 - 6*u) * p0 + (3*u2 - 4*u + 1) * m0
               + (-6*u2 + 6*u) * p1 + (3*u2 - 2*u) * m1) / interval
    centers += tangent * (y - np.clip(y, stations[0], stations[-1]))[:, None]
    return centers, tangent


def move_leg(vertices, poses, side):
    pose = poses[side]
    x = vertices[:, 0]
    y = vertices[:, 1]

    # Guide the original contour with one smooth curve from hip to ankle.
    # Every horizontal ring retains its original width through the knee.
    samples = np.array([pose.hip[1], pose.knee[1], pose.ankle[1]])
    original, old_tangent = section_curve(y, samples, (pose.hip, pose.knee, pose.ankle))
    moved, new_tangent = section_curve(y, samples, (pose.new_hip, pose.new_knee, pose.new_ankle))
    angles = (np.arctan2(new_tangent[:, 1], new_tangent[:, 0])
              - np.arctan2(old_tangent[:, 1], old_tangent[:, 0]))
    leg = turn(vertices, original, moved, angles * 0.50)

    # Rotate all toes together. The blend lives above the ankle, where the
    # leg meets the foot, so the toe shapes and source highlights are retained.
    foot_mix = smooth((y - pose.ankle[1] + 49) / 59)
    foot = turn(vertices, pose.ankle, pose.new_ankle, pose.foot_angle)
    leg += (foot - leg) * foot_mix[:, None]

    # Above the fork, both meshes share one moving pelvis. Each side of it
    # follows the thigh below it. Only the upper edge blends into the torso.
    far, near = poses
    pelvis_far = turn(vertices, far.hip, far.new_hip, far.thigh_angle)
    pelvis_near = turn(vertices, near.hip, near.new_hip, near.thigh_angle)
    across = smooth((x - 438) / 192)[:, None]
    pelvis = pelvis_far + (pelvis_near - pelvis_far) * across
    influence = smooth((y - PATCH[1]) / 131)[:, None]
    # Limit additional local vertical rotation at the hip to preserve thigh depth.
    pelvis = vertices + (pelvis - vertices) * influence * np.array((1, 0.62))
    branch = smooth((y - 1091) / 97)[:, None]
    return pelvis + (leg - pelvis) * branch


class OriginalRig:
    def __init__(self, idle):
        self.idle = idle
        self.texture = np.asarray(idle)
        self.parts = []
        rows = np.unique(np.r_[np.arange(PATCH[1], HEIGHT - 1, 9), 1090, 1091, 1100, 1180, 1300, 1360, 1390, 1420, HEIGHT - 1])
        seam = leg_divide(rows)
        for side in range(2):
            left = np.full_like(seam, PATCH[0]) if side == 0 else seam
            right = seam if side == 0 else np.full_like(seam, PATCH[2])
            columns = 27
            x = left[:, None] + (right - left)[:, None] * np.linspace(0, 1, columns)
            grid = np.column_stack((x.ravel(), np.repeat(rows, columns)))
            faces = []
            for line in range(len(rows) - 1):
                for col in range(columns - 1):
                    a = line * columns + col
                    b, c, d = a + 1, a + columns + 1, a + columns
                    cell = grid[[a, b, c, d]]
                    x0, y0 = np.floor(cell.min(0)).astype(int)
                    x1, y1 = np.ceil(cell.max(0)).astype(int)
                    if np.any(self.texture[y0:y1 + 2, x0:x1 + 2, 3]):
                        faces.extend(((a, b, c), (a, c, d)))
            faces = np.asarray(faces)
            self.parts.append((grid, faces))


def main():
    import struct
    assets = Path(__file__).resolve().parents[1] / 'assets'
    ground_audit()
    rig = OriginalRig(Image.open(assets/'idle.png').convert('RGBA'))
    with (assets/'walk.rig').open('wb') as out:
        out.write(struct.pack('<4i', LAST_FRAME+1, FRAMES_PER_STEP, FRAMES_PER_SECOND, STRIDE))
        for i in range(LAST_FRAME+1):
            out.write(struct.pack('<ddd', *balance(i/FRAMES_PER_STEP)))
        for side,(grid,faces) in enumerate(rig.parts):
            ids, faces = np.unique(faces.ravel(),return_inverse=True)
            grid = grid[ids]
            faces = faces.reshape(-1,3)
            out.write(struct.pack('<ii', len(grid), len(faces)))
            out.write(faces.astype('<i4').tobytes())
            for i in range(LAST_FRAME+1):
                poses = [leg_pose(i/FRAMES_PER_STEP, j) for j in range(2)]
                v = move_leg(grid,poses,side)
                edges = v[faces[:,1:]] - v[faces[:,:1]]
                area = np.linalg.det(edges)
                if area.min() <= 0:
                    raise ValueError((side,i,area.min()))
                if i in (0,LAST_FRAME): assert np.allclose(grid,v)
                if i == 2*FRAMES_PER_STEP: loop = v
                if i == 4*FRAMES_PER_STEP: assert np.allclose(loop,v)
                out.write((v-np.array(PATCH[:2])).astype('<f4').tobytes())
            print(side,len(grid),len(faces))


if __name__ == '__main__':
    main()

