#!/usr/bin/env python3
"""Generates ORBIT's placeholder glTF 2.0 (.glb) models using only the standard library.

Conventions: right-handed, Y-up, 1 unit = 1 meter, pivot at bottom-centre (0, 0, 0),
+Z faces the Control Hub.
"""

import argparse
import json
import math
import struct
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parent.parent
DEFAULT_MODELS_DIR = REPO_ROOT / "src" / "frontend" / "public" / "models"
DEFAULT_SHOWCASE_OUT = REPO_ROOT / "samples" / "orbit-showcase-app" / "public" / "models" / "showroom_hero.glb"

GLB_MAGIC = 0x46546C67
CHUNK_JSON = 0x4E4F534A
CHUNK_BIN = 0x004E4942
ARRAY_BUFFER = 34962
ELEMENT_ARRAY_BUFFER = 34963
COMPONENT_FLOAT = 5126
COMPONENT_USHORT = 5123
COMPONENT_UINT = 5125


def rgb(hex_color, alpha=1.0):
    channels = []
    for shift in (16, 8, 0):
        c = ((hex_color >> shift) & 0xFF) / 255.0
        channels.append(c / 12.92 if c <= 0.04045 else ((c + 0.055) / 1.055) ** 2.4)
    return channels + [alpha]


def _sub(a, b):
    return (a[0] - b[0], a[1] - b[1], a[2] - b[2])


def _cross(a, b):
    return (a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0])


def _dot(a, b):
    return a[0] * b[0] + a[1] * b[1] + a[2] * b[2]


def _normalize(v):
    length = math.sqrt(_dot(v, v))
    if length < 1e-12:
        return (0.0, 1.0, 0.0)
    return (v[0] / length, v[1] / length, v[2] / length)


class Geo:
    def __init__(self):
        self.pos = []
        self.nrm = []
        self.idx = []

    def add(self, other):
        base = len(self.pos)
        self.pos.extend(other.pos)
        self.nrm.extend(other.nrm)
        self.idx.extend(i + base for i in other.idx)
        return self

    def add_flat_triangle(self, a, b, c):
        normal = _normalize(_cross(_sub(b, a), _sub(c, a)))
        base = len(self.pos)
        self.pos.extend([a, b, c])
        self.nrm.extend([normal, normal, normal])
        self.idx.extend([base, base + 1, base + 2])

    def translate(self, dx, dy, dz):
        self.pos = [(x + dx, y + dy, z + dz) for x, y, z in self.pos]
        return self

    def scale(self, sx, sy, sz):
        self.pos = [(x * sx, y * sy, z * sz) for x, y, z in self.pos]
        self.nrm = [_normalize((x / sx, y / sy, z / sz)) for x, y, z in self.nrm]
        return self

    def rotate_x(self, angle):
        c, s = math.cos(angle), math.sin(angle)
        self.pos = [(x, y * c - z * s, y * s + z * c) for x, y, z in self.pos]
        self.nrm = [(x, y * c - z * s, y * s + z * c) for x, y, z in self.nrm]
        return self

    def rotate_z(self, angle):
        c, s = math.cos(angle), math.sin(angle)
        self.pos = [(x * c - y * s, x * s + y * c, z) for x, y, z in self.pos]
        self.nrm = [(x * c - y * s, x * s + y * c, z) for x, y, z in self.nrm]
        return self

    def orient_to_normals(self):
        for t in range(0, len(self.idx), 3):
            i0, i1, i2 = self.idx[t], self.idx[t + 1], self.idx[t + 2]
            face = _cross(_sub(self.pos[i1], self.pos[i0]), _sub(self.pos[i2], self.pos[i0]))
            avg = (
                self.nrm[i0][0] + self.nrm[i1][0] + self.nrm[i2][0],
                self.nrm[i0][1] + self.nrm[i1][1] + self.nrm[i2][1],
                self.nrm[i0][2] + self.nrm[i1][2] + self.nrm[i2][2],
            )
            if _dot(face, avg) < 0:
                self.idx[t + 1], self.idx[t + 2] = i2, i1
        return self


BOX_FACES = (
    ((1, 0, 0), (0, 1, 0), (0, 0, 1)),
    ((-1, 0, 0), (0, 0, 1), (0, 1, 0)),
    ((0, 1, 0), (0, 0, 1), (1, 0, 0)),
    ((0, -1, 0), (1, 0, 0), (0, 0, 1)),
    ((0, 0, 1), (1, 0, 0), (0, 1, 0)),
    ((0, 0, -1), (0, 1, 0), (1, 0, 0)),
)


def make_box(w, h, d, cx=0.0, cy=0.0, cz=0.0):
    half = (w / 2.0, h / 2.0, d / 2.0)
    geo = Geo()
    for normal, u, v in BOX_FACES:
        base = len(geo.pos)
        for su, sv in ((-1, -1), (1, -1), (1, 1), (-1, 1)):
            geo.pos.append((
                cx + normal[0] * half[0] + su * u[0] * half[0] + sv * v[0] * half[0],
                cy + normal[1] * half[1] + su * u[1] * half[1] + sv * v[1] * half[1],
                cz + normal[2] * half[2] + su * u[2] * half[2] + sv * v[2] * half[2],
            ))
            geo.nrm.append(normal)
        geo.idx.extend([base, base + 1, base + 2, base, base + 2, base + 3])
    return geo


def make_cylinder(radius_top, radius_bottom, height, segments, cx=0.0, cy=0.0, cz=0.0):
    geo = Geo()
    half = height / 2.0
    slope = radius_bottom - radius_top
    for i in range(segments + 1):
        theta = 2.0 * math.pi * i / segments
        ct, st = math.cos(theta), math.sin(theta)
        normal = _normalize((ct * height, slope, st * height))
        geo.pos.append((cx + radius_top * ct, cy + half, cz + radius_top * st))
        geo.nrm.append(normal)
        geo.pos.append((cx + radius_bottom * ct, cy - half, cz + radius_bottom * st))
        geo.nrm.append(normal)
    for i in range(segments):
        t0, b0, t1, b1 = 2 * i, 2 * i + 1, 2 * i + 2, 2 * i + 3
        geo.idx.extend([t0, t1, b0, b0, t1, b1])

    def cap(radius, y, normal_y):
        if radius <= 0.0:
            return
        center = len(geo.pos)
        geo.pos.append((cx, y, cz))
        geo.nrm.append((0.0, normal_y, 0.0))
        for i in range(segments + 1):
            theta = 2.0 * math.pi * i / segments
            geo.pos.append((cx + radius * math.cos(theta), y, cz + radius * math.sin(theta)))
            geo.nrm.append((0.0, normal_y, 0.0))
        for i in range(segments):
            a, b = center + 1 + i, center + 2 + i
            if normal_y > 0:
                geo.idx.extend([center, b, a])
            else:
                geo.idx.extend([center, a, b])

    cap(radius_top, cy + half, 1.0)
    cap(radius_bottom, cy - half, -1.0)
    return geo


def make_torus(major_r, minor_r, tubular_seg, radial_seg, cx=0.0, cy=0.0, cz=0.0):
    geo = Geo()
    for i in range(tubular_seg + 1):
        u = 2.0 * math.pi * i / tubular_seg
        cu, su = math.cos(u), math.sin(u)
        for j in range(radial_seg + 1):
            v = 2.0 * math.pi * j / radial_seg
            cv, sv = math.cos(v), math.sin(v)
            ring = major_r + minor_r * cv
            geo.pos.append((cx + ring * cu, cy + minor_r * sv, cz + ring * su))
            geo.nrm.append((cv * cu, sv, cv * su))
    stride = radial_seg + 1
    for i in range(tubular_seg):
        for j in range(radial_seg):
            p00 = i * stride + j
            p01 = p00 + 1
            p10 = p00 + stride
            p11 = p10 + 1
            geo.idx.extend([p00, p01, p10, p10, p01, p11])
    return geo


def make_torus_knot(radius, tube, tubular_seg, radial_seg, p, q, cx=0.0, cy=0.0, cz=0.0):
    def curve(u):
        q_over_p = q / p * u
        cs = math.cos(q_over_p)
        return (
            radius * (2.0 + cs) * 0.5 * math.cos(u),
            radius * (2.0 + cs) * 0.5 * math.sin(u),
            radius * math.sin(q_over_p) * 0.5,
        )

    geo = Geo()
    for i in range(tubular_seg + 1):
        u = i / tubular_seg * p * 2.0 * math.pi
        p1 = curve(u)
        p2 = curve(u + 0.01)
        tangent = _sub(p2, p1)
        n = (p2[0] + p1[0], p2[1] + p1[1], p2[2] + p1[2])
        b = _normalize(_cross(tangent, n))
        n = _normalize(_cross(b, tangent))
        for j in range(radial_seg + 1):
            v = j / radial_seg * 2.0 * math.pi
            ox = -tube * math.cos(v)
            oy = tube * math.sin(v)
            offset = (ox * n[0] + oy * b[0], ox * n[1] + oy * b[1], ox * n[2] + oy * b[2])
            geo.pos.append((cx + p1[0] + offset[0], cy + p1[1] + offset[1], cz + p1[2] + offset[2]))
            geo.nrm.append(_normalize(offset))
    stride = radial_seg + 1
    for i in range(tubular_seg):
        for j in range(radial_seg):
            a = i * stride + j
            b = a + stride
            c = b + 1
            d = a + 1
            geo.idx.extend([a, b, d, b, c, d])
    return geo.orient_to_normals()


def make_crystal(radius, stretch, cx=0.0, cy=0.0, cz=0.0):
    geo = Geo()
    for sx in (1, -1):
        for sy in (1, -1):
            for sz in (1, -1):
                a = (cx + sx * radius, cy, cz)
                b = (cx, cy + sy * radius * stretch, cz)
                c = (cx, cy, cz + sz * radius)
                if sx * sy * sz < 0:
                    b, c = c, b
                geo.add_flat_triangle(a, b, c)
    return geo


class Builder:
    def __init__(self):
        self.nodes = []
        self.meshes = []
        self.materials = []
        self.accessors = []
        self.views = []
        self.bin = bytearray()
        self.roots = []

    def material(self, name, base, metallic=0.0, roughness=0.8, emissive=None, blend=False):
        entry = {
            "name": name,
            "pbrMetallicRoughness": {
                "baseColorFactor": [round(v, 5) for v in base],
                "metallicFactor": metallic,
                "roughnessFactor": roughness,
            },
        }
        if emissive is not None:
            entry["emissiveFactor"] = [round(v, 5) for v in emissive[:3]]
        if blend:
            entry["alphaMode"] = "BLEND"
            entry["doubleSided"] = True
        self.materials.append(entry)
        return len(self.materials) - 1

    def _view(self, data, target):
        while len(self.bin) % 4:
            self.bin.append(0)
        offset = len(self.bin)
        self.bin.extend(data)
        self.views.append({"buffer": 0, "byteOffset": offset, "byteLength": len(data), "target": target})
        return len(self.views) - 1

    def _mesh(self, name, geo, material):
        flat_pos = [c for p in geo.pos for c in p]
        flat_nrm = [c for n in geo.nrm for c in n]
        count = len(geo.pos)
        mins = [min(p[i] for p in geo.pos) for i in range(3)]
        maxs = [max(p[i] for p in geo.pos) for i in range(3)]

        pos_view = self._view(struct.pack("<%df" % len(flat_pos), *flat_pos), ARRAY_BUFFER)
        self.accessors.append({
            "bufferView": pos_view, "componentType": COMPONENT_FLOAT, "count": count,
            "type": "VEC3", "min": [round(v, 6) for v in mins], "max": [round(v, 6) for v in maxs],
        })
        pos_acc = len(self.accessors) - 1

        nrm_view = self._view(struct.pack("<%df" % len(flat_nrm), *flat_nrm), ARRAY_BUFFER)
        self.accessors.append({
            "bufferView": nrm_view, "componentType": COMPONENT_FLOAT, "count": count, "type": "VEC3",
        })
        nrm_acc = len(self.accessors) - 1

        if count < 65536:
            idx_data = struct.pack("<%dH" % len(geo.idx), *geo.idx)
            component = COMPONENT_USHORT
        else:
            idx_data = struct.pack("<%dI" % len(geo.idx), *geo.idx)
            component = COMPONENT_UINT
        idx_view = self._view(idx_data, ELEMENT_ARRAY_BUFFER)
        self.accessors.append({
            "bufferView": idx_view, "componentType": component, "count": len(geo.idx), "type": "SCALAR",
        })
        idx_acc = len(self.accessors) - 1

        self.meshes.append({
            "name": name,
            "primitives": [{
                "attributes": {"POSITION": pos_acc, "NORMAL": nrm_acc},
                "indices": idx_acc,
                "material": material,
                "mode": 4,
            }],
        })
        return len(self.meshes) - 1

    def node(self, name, translation=None, geo=None, material=None, parent=None):
        entry = {"name": name}
        if translation is not None and any(abs(v) > 0 for v in translation):
            entry["translation"] = [round(v, 6) for v in translation]
        if geo is not None:
            entry["mesh"] = self._mesh(name, geo, material)
        self.nodes.append(entry)
        index = len(self.nodes) - 1
        if parent is None:
            self.roots.append(index)
        else:
            self.nodes[parent].setdefault("children", []).append(index)
        return index

    def to_glb(self):
        while len(self.bin) % 4:
            self.bin.append(0)
        document = {
            "asset": {"version": "2.0", "generator": "ORBIT generate_server_glbs.py"},
            "scene": 0,
            "scenes": [{"nodes": self.roots}],
            "nodes": self.nodes,
            "meshes": self.meshes,
            "materials": self.materials,
            "accessors": self.accessors,
            "bufferViews": self.views,
            "buffers": [{"byteLength": len(self.bin)}],
        }
        json_bytes = json.dumps(document, separators=(",", ":")).encode("utf-8")
        json_bytes += b" " * ((4 - len(json_bytes) % 4) % 4)
        bin_bytes = bytes(self.bin) + b"\x00" * ((4 - len(self.bin) % 4) % 4)
        total = 12 + 8 + len(json_bytes) + 8 + len(bin_bytes)
        return b"".join([
            struct.pack("<III", GLB_MAGIC, 2, total),
            struct.pack("<II", len(json_bytes), CHUNK_JSON), json_bytes,
            struct.pack("<II", len(bin_bytes), CHUNK_BIN), bin_bytes,
        ])


PALETTES = {
    "general": {"body": 0x34456A, "accent": 0x4A5F8C, "trim": 0x8AA4D6},
    "gpu": {"body": 0x45345F, "accent": 0x5F4783, "trim": 0xFFA631},
    "highmem": {"body": 0x2C4F58, "accent": 0x3F7480, "trim": 0x7FD8E6},
}


def add_anchors(b):
    b.node("CableSocket_Control", (0.0, 0.25, 0.62))
    b.node("CableSocket_Data", (0.0, 1.55, 0.62))
    b.node("WorkloadBay_0", (-0.38, 2.26, 0.0))
    b.node("WorkloadBay_1", (0.0, 2.26, 0.0))
    b.node("WorkloadBay_2", (0.38, 2.26, 0.0))


def build_server(archetype):
    palette = PALETTES[archetype]
    gpu = archetype == "gpu"
    highmem = archetype == "highmem"
    b = Builder()

    body = b.material("Body", rgb(palette["body"]), 0.15, 0.65)
    accent = b.material("Accent", rgb(palette["accent"]), 0.2, 0.6)
    trim = b.material("Trim", rgb(palette["trim"]), 0.5, 0.4)
    dark = b.material("Dark", rgb(0x161D2C), 0.3, 0.7)
    metal = b.material("Metal", rgb(0x8D9BB5), 0.8, 0.35)
    glass = b.material("Glass", [0.5, 0.72, 1.0, 0.22], 0.0, 0.1, blend=True)
    cpu_mat = b.material("Cpu", rgb(0x1D4F4A), 0.2, 0.5, emissive=rgb(0x2DE2C0))
    ram_mat = b.material("Ram", rgb(0x1B3F66), 0.2, 0.5, emissive=rgb(0x39A7FF))
    strip_mat = b.material("Strip", rgb(0x1D4F4A), 0.2, 0.5, emissive=rgb(0x2DE2C0))
    gpu_mat = b.material("Gpu", rgb(0x6B3D10), 0.3, 0.45, emissive=rgb(0xFFA631))

    chassis = Geo()
    chassis.add(make_box(1.4, 0.12, 1.2, 0.0, 0.06, 0.0))
    chassis.add(make_box(1.4, 1.98, 0.12, 0.0, 1.11, -0.54))
    chassis.add(make_box(0.1, 1.98, 1.2, -0.65, 1.11, 0.0))
    chassis.add(make_box(0.1, 1.98, 1.2, 0.65, 1.11, 0.0))
    if gpu:
        chassis.add(make_box(1.4, 0.06, 1.2, 0.0, 2.13, 0.0))
    else:
        chassis.add(make_box(1.4, 0.1, 1.2, 0.0, 2.15, 0.0))
    if highmem:
        chassis.add(make_box(0.06, 1.98, 1.2, 0.0, 1.11, 0.0))
    b.node("Chassis", geo=chassis, material=body)

    rails = Geo()
    for y in (0.88, 1.52):
        rails.add(make_box(0.04, 0.04, 1.1, -0.58, y, 0.0))
        rails.add(make_box(0.04, 0.04, 1.1, 0.58, y, 0.0))
        rails.add(make_box(1.16, 0.04, 0.04, 0.0, y, 0.58))
    b.node("ShelfRails", geo=rails, material=trim)

    if not gpu and not highmem:
        blades = Geo()
        for i in range(5):
            blades.add(make_box(0.04, 1.7, 0.05, -0.5 + i * 0.25, 1.1, -0.46))
        b.node("Blades", geo=blades, material=accent)

    cpu_x = -0.32 if highmem else 0.0
    cpu_size = 0.4 if highmem else 0.52
    b.node("CpuPlate", geo=make_box(0.5 if highmem else 0.82, 0.03, 0.7, cpu_x, 1.645, -0.08), material=dark)
    b.node("CpuCore", (cpu_x, 1.76, -0.08), geo=make_box(cpu_size, 0.2, cpu_size), material=cpu_mat)

    ram_x = -0.30 if highmem else 0.0
    ram_w = 0.38 if highmem else 0.26
    b.node("RamBank", (ram_x, 0.96, 0.02), geo=make_box(ram_w, 0.5, 0.3, 0.0, 0.25, 0.0), material=ram_mat)

    sticks = Geo()
    if highmem:
        for i in range(4):
            sticks.add(make_box(0.08, 0.46, 0.28, 0.12 + i * 0.13, 1.19, 0.02))
        b.node("MemoryStacks", geo=sticks, material=accent)
    else:
        for x in (-0.42, -0.3, 0.3, 0.42):
            sticks.add(make_box(0.07, 0.46, 0.28, x, 1.19, 0.02))
        b.node("RamSticks", geo=sticks, material=accent)

    if gpu:
        b.node("GpuHeatsink", geo=make_box(0.92, 0.4, 0.36, 0.0, 0.5, -0.18), material=dark)
        b.node("GpuModule", (0.0, 0.50, 0.28), geo=make_box(1.0, 0.5, 0.1), material=gpu_mat)
        for x in (-0.25, 0.25):
            fan = b.node("Fan", (x, 0.5, 0.36))
            rotor = make_cylinder(0.19, 0.19, 0.03, 20).rotate_x(math.pi / 2)
            for i in range(3):
                rotor.add(make_box(0.32, 0.05, 0.02, 0.0, 0.0, 0.02).rotate_z(i * math.pi / 3))
            b.node("FanRotor", geo=rotor, material=metal, parent=fan)
        shroud = make_box(1.4, 0.04, 1.0).rotate_x(0.12).translate(0.0, 2.14, -0.02)
        b.node("CoolingShroud", geo=shroud, material=accent)
        b.node("Fin", geo=make_box(0.06, 0.5, 0.7, -0.73, 1.3, -0.05), material=trim)
        b.node("Fin", geo=make_box(0.06, 0.5, 0.7, 0.73, 1.3, -0.05), material=trim)
    else:
        sleds = Geo()
        columns = (-0.3, 0.3) if highmem else (0.0,)
        width = 0.46 if highmem else 1.0
        for y in (0.24, 0.42, 0.6):
            for x in columns:
                sleds.add(make_box(width, 0.14, 0.5, x, y, 0.15))
        b.node("DriveSleds", geo=sleds, material=dark)

    if highmem:
        for x in (-0.35, 0.35):
            b.node("Duct", geo=make_cylinder(0.13, 0.15, 0.08, 12, x, 2.24, -0.38), material=dark)

    b.node("StatusStrip", (0.0, 2.06, 0.56), geo=make_box(0.9, 0.05, 0.04), material=strip_mat)
    b.node("GlassFront", (0.0, 1.06, 0.595), geo=make_box(1.2, 1.9, 0.02), material=glass)
    add_anchors(b)
    return b.to_glb()


def build_control_hub():
    b = Builder()
    base = b.material("HubBase", rgb(0x34456A), 0.2, 0.6)
    ring_mat = b.material("HubRingMat", rgb(0x7A5A16), 0.5, 0.4, emissive=rgb(0xFFB454))
    core_mat = b.material("HubCoreMat", rgb(0x1D4F4A), 0.2, 0.3, emissive=rgb(0x2DE2C0))

    body = Geo()
    body.add(make_cylinder(1.1, 1.1, 0.2, 8, 0.0, 0.1, 0.0))
    body.add(make_cylinder(0.72, 0.95, 1.1, 8, 0.0, 0.75, 0.0))
    body.add(make_cylinder(0.8, 0.8, 0.1, 8, 0.0, 1.25, 0.0))
    body.add(make_cylinder(0.05, 0.1, 0.7, 8, 0.0, 2.05, 0.0))
    b.node("HubBody", geo=body, material=base)
    b.node("HubRing", (0.0, 1.35, 0.0), geo=make_torus(0.9, 0.05, 48, 8), material=ring_mat)
    b.node("HubCore", (0.0, 1.35, 0.0), geo=make_crystal(0.34, 1.4), material=core_mat)
    b.node("CableOrigin", (0.0, 0.35, 0.0))
    return b.to_glb()


def build_workload_pod():
    b = Builder()
    body_mat = b.material("PodBodyMat", rgb(0x2A8F7E), 0.2, 0.55)
    beacon_mat = b.material("PodBeaconMat", rgb(0x1D4F4A), 0.2, 0.4, emissive=rgb(0x2DE2C0))
    body = Geo()
    body.add(make_box(0.45, 0.12, 0.45, 0.0, 0.06, 0.0))
    body.add(make_box(0.40, 0.10, 0.40, 0.0, 0.17, 0.0))
    body.add(make_box(0.34, 0.06, 0.34, 0.0, 0.25, 0.0))
    b.node("PodBody", geo=body, material=body_mat)
    b.node("PodBeacon", (0.0, 0.31, 0.0), geo=make_box(0.08, 0.08, 0.08), material=beacon_mat)
    return b.to_glb()


def build_showroom_hero():
    b = Builder()
    pedestal_mat = b.material("Pedestal", rgb(0x2B3550), 0.4, 0.5)
    knot_mat = b.material("HeroKnot", rgb(0xC8D2E8), 0.9, 0.25)
    ring_mat = b.material("OrbitRing", rgb(0x39A7FF), 0.6, 0.3, emissive=rgb(0x39A7FF))

    b.node("ShowroomPedestal", geo=make_cylinder(1.1, 1.2, 0.25, 64, 0.0, 0.125, 0.0), material=pedestal_mat)
    b.node("HeroKnot", (0.0, 1.35, 0.0), geo=make_torus_knot(0.62, 0.17, 420, 40, 2, 3), material=knot_mat)
    b.node("OrbitRingA", (0.0, 1.35, 0.0), geo=make_torus(1.45, 0.03, 128, 24), material=ring_mat)
    b.node("OrbitRingB", (0.0, 1.35, 0.0),
           geo=make_torus(1.25, 0.025, 128, 24).rotate_x(math.radians(60)), material=ring_mat)
    return b.to_glb()


def write_glb(path, data):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(data)
    print(f"{path}  ({len(data):,} bytes)")


def main():
    parser = argparse.ArgumentParser(description="Generate ORBIT placeholder glTF 2.0 (.glb) models.")
    parser.add_argument("--models-dir", type=Path, default=DEFAULT_MODELS_DIR,
                        help="Output directory for the ORBIT scene models.")
    parser.add_argument("--showcase-out", type=Path, default=DEFAULT_SHOWCASE_OUT,
                        help="Output file for the showcase app hero mesh.")
    parser.add_argument("--skip-models", action="store_true",
                        help="Only generate the showcase hero mesh.")
    args = parser.parse_args()

    if not args.skip_models:
        write_glb(args.models_dir / "server-general.glb", build_server("general"))
        write_glb(args.models_dir / "server-gpu.glb", build_server("gpu"))
        write_glb(args.models_dir / "server-highmem.glb", build_server("highmem"))
        write_glb(args.models_dir / "control-hub.glb", build_control_hub())
        write_glb(args.models_dir / "workload-pod.glb", build_workload_pod())

    write_glb(args.showcase_out, build_showroom_hero())


if __name__ == "__main__":
    main()
