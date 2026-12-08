# Draws the default icons for the expression menu (white line art on transparent, 256x256).
# Pure Python (no PIL). Usage: py -3 tools/make_face_icons.py <output folder>
import math, struct, sys, zlib, os

S = 256

def png(path, px):
    raw = b''.join(b'\x00' + bytes(row) for row in px)
    def chunk(t, d):
        c = struct.pack('>I', len(d)) + t + d
        return c + struct.pack('>I', zlib.crc32(t + d) & 0xffffffff)
    data = b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', S, S, 8, 6, 0, 0, 0)) + chunk(b'IDAT', zlib.compress(raw, 9)) + chunk(b'IEND', b'')
    open(path, 'wb').write(data)

def cov(d):  # signed distance -> coverage (antialiased)
    return max(0.0, min(1.0, 0.5 - d))

def seg(px, py, ax, ay, bx, by):
    dx, dy = bx - ax, by - ay
    t = max(0.0, min(1.0, ((px - ax) * dx + (py - ay) * dy) / (dx * dx + dy * dy)))
    return math.hypot(px - ax - t * dx, py - ay - t * dy)

def face_sd(x, y, cx, cy, s):
    """Distance to a smiley's strokes (ring, eyes, smile), scale s (1 = full size)"""
    r, w = 96 * s, 7 * s
    d = abs(math.hypot(x - cx, y - cy) - r) - w
    for ex in (-36, 36):
        d = min(d, math.hypot(x - (cx + ex * s), y - (cy - 22 * s)) - 13 * s)
    # smile: arc below the center, round ends
    a = math.degrees(math.atan2(y - cy, x - cx))
    rr = 54 * s
    if 25 <= a <= 155:
        d = min(d, abs(math.hypot(x - cx, y - cy) - rr) - w)
    for aa in (25, 155):
        d = min(d, math.hypot(x - (cx + rr * math.cos(math.radians(aa))), y - (cy + rr * math.sin(math.radians(aa)))) - w)
    return d

def render(fn):
    return [[c for x in range(S) for c in (255, 255, 255, int(255 * fn(x + 0.5, y + 0.5)))] for y in range(S)]

def face(x, y):
    return cov(face_sd(x, y, 128, 128, 1.0))

def faces(x, y):
    a = 0.0
    for cx in (72, 184):
        for cy in (72, 184):
            a = max(a, cov(face_sd(x, y, cx, cy, 0.5)))
    return a

def pattern(x, y):
    # A faded face behind, a full face in front (covering it)
    back = cov(face_sd(x, y, 96, 100, 0.68)) * 0.5
    front_disk = cov(math.hypot(x - 160, y - 158) - 96 * 0.68 - 6)
    front = cov(face_sd(x, y, 160, 158, 0.68))
    return max(front, back * (1 - front_disk))

def hand(x, y):
    # Left hand, palm toward you (thumb on the right)
    def rbox(px, py, cx, cy, hw, hh, r):
        qx, qy = abs(px - cx) - hw + r, abs(py - cy) - hh + r
        return math.hypot(max(qx, 0), max(qy, 0)) + min(max(qx, qy), 0) - r
    d = rbox(x, y, 120, 170, 54, 50, 26)
    for fx, top in ((80, 70), (107, 52), (134, 56), (160, 78)):
        d = min(d, seg(x, y, fx, 160, fx, top) - 12)
    d = min(d, seg(x, y, 168, 178, 214, 132) - 13)
    return cov(d)

out = sys.argv[1] if len(sys.argv) > 1 else '.'
os.makedirs(out, exist_ok=True)
for name, fn in (('kk_face', face), ('kk_faces', faces), ('kk_pattern', pattern), ('kk_hand', hand)):
    png(os.path.join(out, name + '.png'), render(fn))
    print('wrote', name)
