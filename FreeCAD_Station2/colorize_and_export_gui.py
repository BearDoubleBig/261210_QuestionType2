# -*- coding: utf-8 -*-
"""
Colorize output/Station2_DigitalTwin.FCStd using FreeCAD 26.3 GUI engine in FreeCADCmd.exe.
- Applies exact module RGB colors & transparencies from station2-scene.js to all 99 solid parts
- Writes GuiDocument.xml, ShapeAppearance, and isometric Thumbnail.png into Station2_DigitalTwin.FCStd
- Re-exports colored STEP AP214 files via ImportGui.export for Epson RC+ 7.0
"""
import os
import zipfile
import FreeCAD
import FreeCADGui

BASE_DIR = r"d:\Antigravity_Temp\261210_QuestionType2\FreeCAD_Station2"
OUT_DIR = os.path.join(BASE_DIR, "output")
STEP_DIR = os.path.join(OUT_DIR, "step")
FCSTD_PATH = os.path.join(OUT_DIR, "Station2_DigitalTwin.FCStd")

TRANSPARENCY_MAP = {
    "clearBowl": 48,
    "clearTube": 55,
    "cadRelayAmber": 15,
}


def main():
    FreeCADGui.showMainWindow()
    mw = FreeCADGui.getMainWindow()
    mw.hide()
    import ImportGui

    doc = FreeCAD.openDocument(FCSTD_PATH)
    colored = 0
    transparent = 0

    for obj in doc.Objects:
        vo = getattr(obj, "ViewObject", None)
        if vo is None:
            continue
        if hasattr(obj, "DisplayColor"):
            c = obj.DisplayColor
            rgb = (float(c[0]), float(c[1]), float(c[2]))
            vo.ShapeColor = rgb
            colored += 1
            if hasattr(obj, "MaterialKey") and obj.MaterialKey in TRANSPARENCY_MAP:
                vo.Transparency = TRANSPARENCY_MAP[obj.MaterialKey]
                transparent += 1

    doc.recompute()

    # Set clean isometric view for thumbnail & default open view
    try:
        view = FreeCADGui.ActiveDocument.ActiveView
        view.viewIsometric()
        view.fitAll()
        FreeCADGui.updateGui()
    except Exception as ve:
        print(f"[WARN] View setup note: {ve}")

    doc.save()
    print(f"[OK] Colored {colored} solid parts ({transparent} transparent) and saved {FCSTD_PATH}")

    # Re-export colored STEP AP214 for Full Assembly, 00_StaticBase, and static modules
    static_root = doc.getObject("A00_StaticBase")
    moving_root = doc.getObject("A01_MovingActuators")
    if static_root and moving_root:
        ImportGui.export([static_root, moving_root], os.path.join(STEP_DIR, "Station2_FullAssembly.step"))
        ImportGui.export([static_root], os.path.join(STEP_DIR, "00_StaticBase.step"))
        print("[OK] Re-exported colored STEP AP214: Station2_FullAssembly.step & 00_StaticBase.step")

    static_map = [
        ("01_Baseplate", "M01_Baseplate"),
        ("02_SlideColumn", "M02_SlideColumn"),
        ("03_ArmColumn", "M03_ArmColumn"),
        ("04_FeedStation", "M04_FeedStation"),
        ("05_DischargeChute", "M05_DischargeChute"),
        ("06_TerminalRelay", "M06_TerminalRelay"),
        ("07_PneumaticZone", "M07_PneumaticZone"),
        ("08_CableDucts", "M08_CableDucts"),
        ("10_TowerAndEms", "M10_TowerAndEms"),
    ]
    for fname, obj_name in static_map:
        obj = doc.getObject(obj_name)
        if obj is not None:
            ImportGui.export([obj], os.path.join(STEP_DIR, f"{fname}.step"))
    print(f"[OK] Re-exported {len(static_map)} colored individual static module STEP files")

    # Re-export colored kinematic link STEP files (local pivot @ origin)
    link_names = [
        "M1_VerticalSlideCarriage",
        "M2_FlipGripperBody",
        "M3a_GripperJawFront",
        "M3b_GripperJawBack",
        "M4_RotarySwingArm",
        "M5_SuctionHead",
        "M6_SuctionCup",
        "M7_Workpiece_Red",
    ]
    for lname in link_names:
        grp = doc.getObject(lname)
        if grp is None:
            continue
        out_name = "M7_Workpiece" if lname == "M7_Workpiece_Red" else lname
        own_features = [c for c in grp.Group if c.isDerivedFrom("Part::Feature")]
        tmp_doc = FreeCAD.newDocument(f"tmp_col_{out_name}")
        tmp_grp = tmp_doc.addObject("App::Part", out_name)
        for feat in own_features:
            f_copy = tmp_doc.addObject("Part::Feature", feat.Name)
            f_copy.Shape = feat.Shape.copy()
            tmp_grp.addObject(f_copy)
            if hasattr(feat, "DisplayColor") and getattr(f_copy, "ViewObject", None) is not None:
                c = feat.DisplayColor
                f_copy.ViewObject.ShapeColor = (float(c[0]), float(c[1]), float(c[2]))
                if hasattr(feat, "MaterialKey") and feat.MaterialKey in TRANSPARENCY_MAP:
                    f_copy.ViewObject.Transparency = TRANSPARENCY_MAP[feat.MaterialKey]
        tmp_doc.recompute()
        ImportGui.export([tmp_grp], os.path.join(STEP_DIR, f"{out_name}.step"))
        FreeCAD.closeDocument(tmp_doc.Name)
    print(f"[OK] Re-exported {len(link_names)} colored kinematic link STEP files")

    FreeCAD.closeDocument(doc.Name)

    # Verify FCStd archive contains GuiDocument.xml & ShapeAppearance
    with zipfile.ZipFile(FCSTD_PATH, "r") as zf:
        names = zf.namelist()
        has_gui = "GuiDocument.xml" in names
        has_thumb = "thumbnails/Thumbnail.png" in names
        appearance_files = [n for n in names if "ShapeAppearance" in n]
        print(f"[VERIFY] FCStd archive: GuiDocument.xml={has_gui}, Thumbnail={has_thumb}, ShapeAppearanceCount={len(appearance_files)}")

    os._exit(0)


if __name__ in ("__main__", "colorize_and_export_gui"):
    main()
