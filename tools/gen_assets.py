# Copyright 2026 Arden Arrison
# SPDX-License-Identifier: Apache-2.0

"""
Generates the static assets for the ProceduralFairings mod.

KSA uploads every mesh into one shared GPU buffer when the game loads, so a mod
cannot safely create new meshes at runtime. Instead this script bakes a family
of small "ring wedge" meshes once. At runtime the plugin builds any fairing
shape by placing, rotating and stretching these wedges, one per 15 degrees of
circumference per profile section.

Each wedge is a slice of a unit truncated cone:
  * axis along +X (the part "up" axis in KSA), 0 <= x <= 1
  * bottom radius 1 at x = 0, top radius k at x = 1, k in [0, 1]
  * spans angle 0..WEDGE_DEG measured from +Y towards +Z
  * outer and inner surfaces, so the shell is visible from inside (cutaway view)
Normals are exact for the unit shape; the game's vertex shader uses the
inverse-transpose model matrix, so they stay correct after non-uniform scaling.

Outputs (into mod/ProceduralFairings):
  Meshes/ProceduralFairings_Rings.glb
  ProceduralFairingsRings.xml     (MeshAtlas + one SubPart per taper ratio)

Run:  python tools/gen_assets.py
"""

import json
import math
import os
import struct

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
MOD_DIR = os.path.join(ROOT, "mod", "ProceduralFairings")

# Must match FairingGeometry.cs
RATIO_STEPS = 200            # k = i / RATIO_STEPS, i = 0..RATIO_STEPS
WEDGE_DEG = 15.0             # 24 wedges per full turn
WEDGE_SUBDIV = 3             # 5 degree facets
PREFIX = "ProceduralFairings_Ring"

# A clean white panel region of CoreFairingA_TextureAtlas_Diffuse.
U0, U1 = 0.44, 0.58
V0, V1 = 0.355, 0.300        # v0 at the bottom edge of a section, v1 at the top


def ring_name(i: int) -> str:
    return f"{PREFIX}{i:03d}"


def build_wedge(k: float):
    """Returns (positions, normals, uvs, indices) for one wedge with taper k."""
    pos, nrm, uv, idx = [], [], [], []
    n_cols = WEDGE_SUBDIV + 1
    for side in (0, 1):                      # 0 = outer, 1 = inner
        base = len(pos)
        sgn = 1.0 if side == 0 else -1.0
        for c in range(n_cols):
            a = math.radians(WEDGE_DEG * c / WEDGE_SUBDIV)
            ca, sa = math.cos(a), math.sin(a)
            # surface normal of r(x) = 1 + (k - 1) x  ->  (1 - k, cos a, sin a)
            nx, ny, nz = (1.0 - k), ca, sa
            ln = math.sqrt(nx * nx + ny * ny + nz * nz)
            n = (sgn * nx / ln, sgn * ny / ln, sgn * nz / ln)
            u = U0 + (U1 - U0) * c / WEDGE_SUBDIV
            # bottom vertex
            pos.append((0.0, ca, sa)); nrm.append(n); uv.append((u, V0))
            # top vertex
            pos.append((1.0, k * ca, k * sa)); nrm.append(n); uv.append((u, V1))
        for c in range(WEDGE_SUBDIV):
            a = base + 2 * c          # bottom, current column
            d = a + 1                 # top, current column
            b = a + 2                 # bottom, next column
            cc = a + 3                # top, next column
            if side == 0:             # CCW seen from outside
                idx += [a, b, cc, a, cc, d]
            else:                     # CCW seen from inside
                idx += [a, cc, b, a, d, cc]
    return pos, nrm, uv, idx


def pack_floats(rows):
    return b"".join(struct.pack("<" + "f" * len(r), *r) for r in rows)


def write_glb(path: str):
    blob = bytearray()
    buffer_views, accessors, meshes = [], [], []

    def add_view(data: bytes, target: int) -> int:
        while len(blob) % 4:
            blob.append(0)
        buffer_views.append({"buffer": 0, "byteOffset": len(blob), "byteLength": len(data), "target": target})
        blob.extend(data)
        return len(buffer_views) - 1

    def add_accessor(view, comp, count, typ, mn=None, mx=None) -> int:
        a = {"bufferView": view, "componentType": comp, "count": count, "type": typ}
        if mn is not None:
            a["min"], a["max"] = mn, mx
        accessors.append(a)
        return len(accessors) - 1

    for i in range(RATIO_STEPS + 1):
        k = i / RATIO_STEPS
        pos, nrm, uv, idx = build_wedge(k)
        mn = [min(p[j] for p in pos) for j in range(3)]
        mx = [max(p[j] for p in pos) for j in range(3)]
        p_acc = add_accessor(add_view(pack_floats(pos), 34962), 5126, len(pos), "VEC3", mn, mx)
        n_acc = add_accessor(add_view(pack_floats(nrm), 34962), 5126, len(nrm), "VEC3")
        t_acc = add_accessor(add_view(pack_floats(uv), 34962), 5126, len(uv), "VEC2")
        i_acc = add_accessor(add_view(struct.pack("<" + "H" * len(idx), *idx), 34963), 5123, len(idx), "SCALAR")
        meshes.append({
            "name": ring_name(i),
            "primitives": [{
                "attributes": {"POSITION": p_acc, "NORMAL": n_acc, "TEXCOORD_0": t_acc},
                "indices": i_acc,
                "material": 0,
            }],
        })

    while len(blob) % 4:
        blob.append(0)

    gltf = {
        "asset": {"version": "2.0", "generator": "ProceduralFairings gen_assets.py"},
        "scene": 0,
        "scenes": [{"nodes": list(range(len(meshes)))}],
        "nodes": [{"name": m["name"], "mesh": n} for n, m in enumerate(meshes)],
        "meshes": meshes,
        "materials": [{"name": "ProceduralFairings_Skin"}],
        "buffers": [{"byteLength": len(blob)}],
        "bufferViews": buffer_views,
        "accessors": accessors,
    }
    js = json.dumps(gltf, separators=(",", ":")).encode("utf-8")
    while len(js) % 4:
        js += b" "
    total = 12 + 8 + len(js) + 8 + len(blob)
    with open(path, "wb") as f:
        f.write(struct.pack("<4sII", b"glTF", 2, total))
        f.write(struct.pack("<I4s", len(js), b"JSON"))
        f.write(js)
        f.write(struct.pack("<I4s", len(blob), b"BIN\0"))
        f.write(blob)


def write_xml(path: str):
    lines = [
        '<?xml version="1.0" encoding="utf-8"?>',
        "<!-- Generated by tools/gen_assets.py. Do not edit by hand.\n     Copyright 2026 Arden Arrison. SPDX-License-Identifier: Apache-2.0 -->",
        "<Assets>",
        '  <MeshAtlas Id="ProceduralFairings_RingAtlas" Path="Meshes/ProceduralFairings_Rings.glb" />',
    ]
    for i in range(RATIO_STEPS + 1):
        n = ring_name(i)
        lines += [
            f'  <SubPart Id="{n}">',
            "    <Components>",
            f'      <PartModel Key="{n}_Model">',
            f'        <Mesh Ref="{n}" />',
            '        <Material Ref="CoreFairingA_Material" />',
            "      </PartModel>",
            "    </Components>",
            "  </SubPart>",
        ]
    lines.append("</Assets>")
    with open(path, "w", encoding="utf-8", newline="\n") as f:
        f.write("\n".join(lines) + "\n")


def main():
    os.makedirs(os.path.join(MOD_DIR, "Meshes"), exist_ok=True)
    glb = os.path.join(MOD_DIR, "Meshes", "ProceduralFairings_Rings.glb")
    xml = os.path.join(MOD_DIR, "ProceduralFairingsRings.xml")
    write_glb(glb)
    write_xml(xml)
    print(f"wrote {glb} ({os.path.getsize(glb)} bytes)")
    print(f"wrote {xml}")


if __name__ == "__main__":
    main()
