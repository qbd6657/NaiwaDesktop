from math import cos, floor, hypot, pi, sin


STEPS = 6
FRAMES_PER_SECOND = 60
FRAMES_PER_STEP = 30
STRIDE = 78
JOINTS = (
    ((483, 1048), (417, 1205), (458, 1315), (285, 1403), (521, 1379)),
    ((612, 1048), (617, 1211), (680, 1362), (546, 1471), (743, 1440)),
)


def smooth(value):
    value = max(0.0, min(1.0, value))
    return value * value * (3.0 - 2.0 * value)


def mix(a, b, u):
    return a + (b - a) * u


def distance_offset(t):
    distance = t - 0.5
    if t < 1:
        distance = t * t / 2
    elif t > STEPS - 1:
        distance = STEPS - 1 - (STEPS - t) ** 2 / 2
    return STRIDE * distance


def landing_position(step, index):
    if step < 0:
        return 0.0
    # Preserve the projected separation due to depth in the three-quarter view.
    stagger = (-16, 9)[index] if step < STEPS-2 else 0
    return -min(step + 1, STEPS - 1) * STRIDE + stagger


def balance(t):
    # Sway toward the loaded leg. Compress at weight acceptance, rise mid-step.
    fade = smooth(t/.54) * smooth((STEPS-t)/.54)
    load = -sin(pi*(t+.055))
    roll = (.012*load - .005 + .003*sin(2*pi*t)) * fade
    x = (15*load - 5) * fade
    y = (10*cos(2*pi*(t-.065)) - 2) * fade
    # Rotation around the image transform origin instead of the hip.
    return x - (1485.312-1010)*sin(roll), y, roll


def foot_motion(t, index):
    step = min(STEPS - 1, floor(t))
    phase = t - step
    previous = max((s for s in range(step) if index == 1 - s % 2), default=-1)
    planted = landing_position(previous, index)
    landing = landing_position(step, index)
    if index != 1 - step % 2:
        return planted, 0.0, 0.0, 0.0, 'support'

    release, touchdown = 0.12, 0.935
    excursion = min(1.0, (abs(landing - planted) / (2 * STRIDE)) ** .45)
    push_angle, heel_angle = -0.155 * excursion, 0.085 * excursion
    if phase < release:
        return planted, 0.0, push_angle * smooth(phase / release), 0.0, 'toe'
    if phase >= touchdown:
        tilt = heel_angle * (1 - smooth((phase - touchdown) / (1 - touchdown)))
        return landing, 0.0, tilt, 1.0, 'heel'

    u = (phase - release) / (touchdown - release)
    advance = u - sin(2 * pi * u) / (2 * pi)
    arc = sin(pi * u) ** 2
    clearance = (32 if index else 40) * excursion * arc * (1.24 - 0.48 * u)
    angle = mix(push_angle, heel_angle, advance) - 0.045 * excursion * arc * (1 - u)
    if index:
        # Keep the nearer toes low while they pass the rear heel.
        angle -= .085 * excursion * arc
    return mix(planted, landing, advance), clearance, angle, advance, 'air'


def foot_transform(p, t, index, *, world=False):
    _, _, _, toe, heel = JOINTS[index]
    travel, lift, angle, pivot_weight, _ = foot_motion(t, index)
    px, py = (mix(a, b, pivot_weight) for a, b in zip(toe, heel))
    x, y = p[0] - px, p[1] - py
    root = 0.0 if world else distance_offset(t)
    return px + x * cos(angle) - y * sin(angle) + travel + root, py + x * sin(angle) + y * cos(angle) - lift


def ground_audit():
    contacts = [{}, {}]
    worst_drift = 0.0
    for subframe in range(STEPS * 200 + 1):
        t = subframe / 200
        step = min(STEPS - 1, floor(t))
        for index, (hip, knee, ankle, toe, heel) in enumerate(JOINTS):
            _, _, _, _, kind = foot_motion(t, index)
            if kind == 'air':
                continue
            planted_point = foot_transform(heel if kind == 'heel' else toe, t, index, world=True)
            first = contacts[index].setdefault((step, kind), planted_point)
            worst_drift = max(worst_drift, hypot(first[0] - planted_point[0], first[1] - planted_point[1]))
    if worst_drift > 1e-6:
        raise ValueError(f'Support point moved by {worst_drift} source pixels')
    for step in (2, 3, 4):
        # Compare forward travel after removing the resting depth offset.
        offsets = [foot_motion(step,i)[0] for i in range(2)]
        assert offsets[step%2] < offsets[1-step%2]
    for i in range(2):
        for t in (0, STEPS):
            assert abs(foot_transform(JOINTS[i][2],t,i)[0]-JOINTS[i][2][0]) < 1e-6
    return worst_drift


if __name__ == '__main__':
    print(f'PASS {STEPS * 200 + 1} poses. Planted contact drift: {ground_audit():.6f} px.')



