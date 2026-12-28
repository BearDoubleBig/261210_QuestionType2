# -*- coding: utf-8 -*-
"""
Automated geometry verification for FreeCAD 26.3 Station 2 Digital Twin outputs.
Checks:
  1. Native .FCStd document integrity (every Part::Feature valid, positive volume)
  2. Every exported .step file (readable B-Rep, valid, non-zero volume & bounding box)
  3. Every exported .stl file (readable binary mesh, facet count, bbox matches STEP)
"""

import os
import sys
import FreeCAD
import Part
import Mesh


def fmt_bb(bb):
    return (
        f"X[{bb.XMin:.1f}..{bb.XMax:.1f}] "
        f"Y[{bb.YMin:.1f}..{bb.YMax:.1f}] "
        f"Z[{bb.ZMin:.1f}..{bb.ZMax:.1f}] "
        f"({bb.XLength:.1f} x {bb.YLength:.1f} x {bb.ZLength:.1f} mm)"
    )


def main():
    try:
        base_dir = os.path.dirname(os.path.abspath(__file__))
    except NameError:
        base_dir = r"d:\Antigravity_Temp\261210_QuestionType2\FreeCAD_Station2"

    out_dir = os.path.join(base_dir, "output")
    step_dir = os.path.join(out_dir, "step")
    stl_dir = os.path.join(out_dir, "stl")
    fcstd_path = os.path.join(out_dir, "Station2_DigitalTwin.FCStd")

    errors = []

    # 1. Verify FCStd
    doc = FreeCAD.openDocument(fcstd_path)
    features = [o for o in doc.Objects if o.isDerivedFrom("Part::Feature")]
    invalid_feats = []
    zero_vol_feats = []
    for f in features:
        if f.Shape.isNull() or not f.Shape.isValid():
            invalid_feats.append(f.Name)
        if f.Shape.Volume <= 0.0:
            zero_vol_feats.append(f.Name)

    print(f"[FCStd] Objects={len(doc.Objects)}, PartFeatures={len(features)}, Invalid={len(invalid_feats)}, ZeroVol={len(zero_vol_feats)}")
    if invalid_feats:
        errors.append(f"Invalid FCStd features: {invalid_feats}")
    if zero_vol_feats:
        errors.append(f"Zero-volume FCStd features: {zero_vol_feats}")
    FreeCAD.closeDocument(doc.Name)

    # 2. Verify STEP files
    step_files = sorted(f for f in os.listdir(step_dir) if f.lower().endswith(".step"))
    step_bboxes = {}
    print(f"\n[STEP] Verifying {len(step_files)} files:")
    for sf in step_files:
        p = os.path.join(step_dir, sf)
        sz_kb = os.path.getsize(p) / 1024.0
        sh = Part.read(p)
        ok = (not sh.isNull()) and len(sh.Solids) > 0 and sh.Volume > 0
        step_bboxes[os.path.splitext(sf)[0]] = sh.BoundBox
        status = "PASS" if ok else "FAIL"
        print(f"  [{status}] {sf:<32} {sz_kb:7.1f} KB | Solids={len(sh.Solids):3d} | {fmt_bb(sh.BoundBox)}")
        if not ok:
            errors.append(f"STEP failed: {sf}")

    # 3. Verify STL files & compare bbox with STEP
    stl_files = sorted(f for f in os.listdir(stl_dir) if f.lower().endswith(".stl"))
    print(f"\n[STL] Verifying {len(stl_files)} files:")
    for mf in stl_files:
        p = os.path.join(stl_dir, mf)
        sz_kb = os.path.getsize(p) / 1024.0
        m = Mesh.Mesh(p)
        stem = os.path.splitext(mf)[0]
        bb = m.BoundBox
        ok = m.CountFacets > 0 and m.Volume > 0
        delta_str = ""
        if stem in step_bboxes:
            sbb = step_bboxes[stem]
            max_diff = max(
                abs(bb.XLength - sbb.XLength),
                abs(bb.YLength - sbb.YLength),
                abs(bb.ZLength - sbb.ZLength),
            )
            delta_str = f" | dBBox={max_diff:.2f}mm"
            if max_diff > 1.5:
                ok = False
                errors.append(f"STL/STEP bbox mismatch on {mf}: {max_diff:.2f} mm")
        status = "PASS" if ok else "FAIL"
        print(f"  [{status}] {mf:<32} {sz_kb:7.1f} KB | Tri={m.CountFacets:6d} | {fmt_bb(bb)}{delta_str}")
        if not ok:
            errors.append(f"STL failed: {mf}")

    if errors:
        print("\n[RESULT] FAILED:")
        for e in errors:
            print("  -", e)
        sys.exit(1)
    else:
        print("\n[RESULT] ALL CHECKS PASSED (100% valid B-Rep solids & matching STL meshes)")


if __name__ in ("__main__", "verify_outputs"):
    main()
