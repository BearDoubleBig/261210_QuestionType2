# -*- coding: utf-8 -*-
"""
Build Colored 3D STEP Models for Epson RC+ 7.0 (MechatronicsC3_C4)
Aligned 1:1 with robot1.pts World Coordinates (mm, Z-up, Origin = Robot Base 0,0,0):
  - P10 (P_PICK_RED_UP)    : (-260, 260, 44)  -> Red hollow cylinder, Opening UP   (Z: 0..44)
  - P11 (P_PICK_RED_DOWN)  : (-260, 160, 44)  -> Red hollow cylinder, Opening DOWN (Z: 0..44)
  - P12 (P_PICK_BLACK_UP)  : ( 260, 260, 44)  -> Black hollow cylinder, Opening UP (Z: 0..44)
  - P13 (P_PICK_BLACK_DOWN): ( 260, 160, 44)  -> Black hollow cylinder, Opening DOWN (Z: 0..44)
  - P21 (P_FEED_PLACE)     : (   0, 378, 152) -> Station 2 World Origin = (+225, +450, 0)

All STEP files are exported with ImportGui (full AP214 COLOUR_RGB) and copied directly into:
  - C:\\EpsonRC70\\Projects\\MechatronicsC3_C4\\CAD\\
  - d:\\Antigravity_Temp\\261210_QuestionType2\\EpsonRC70_MechatronicsC3_C4\\CAD\\
"""
import os
import shutil
import FreeCAD
from FreeCAD import Vector, Rotation, Placement
import FreeCADGui
import Part

BASE_DIR = r"d:\Antigravity_Temp\261210_QuestionType2\FreeCAD_Station2"
OUT_DIR = os.path.join(BASE_DIR, "output", "rc70_world")
WS_CAD = r"d:\Antigravity_Temp\261210_QuestionType2\EpsonRC70_MechatronicsC3_C4\CAD"
RC_CAD = r"C:\EpsonRC70\Projects\MechatronicsC3_C4\CAD"
STATION2_FCSTD = os.path.join(BASE_DIR, "output", "Station2_DigitalTwin.FCStd")

# Exact dimensions matching M7_Workpiece (Ø54 x H44 mm)
PART_R_OUT = 27.0
PART_R_IN = 19.44
PART_H = 44.0
PART_BOT_T = 8.0
PART_CH = 1.5

# Point table XY positions (from C:\EpsonRC70\Projects\MechatronicsC3_C4\robot1.pts)
SLOTS = [
    ("WP_P10_Red_Up",    -260.0, 260.0, True,  True),
    ("WP_P11_Red_Down",  -260.0, 160.0, True,  False),
    ("WP_P12_Black_Up",   260.0, 260.0, False, True),
    ("WP_P13_Black_Down", 260.0, 160.0, False, False),
]

COLORS = {
    "aluminum":   (0.80, 0.84, 0.88),
    "redTrim":    (0.86, 0.15, 0.15),
    "blackTrim":  (0.14, 0.17, 0.22),
    "upRing":     (0.13, 0.77, 0.37),  # Green indicator for Opening UP
    "downRing":   (0.96, 0.62, 0.04),  # Amber indicator for Opening DOWN
    "redPart":    (0.86, 0.15, 0.15),
    "blackPart":  (0.12, 0.14, 0.19),
}


def make_workpiece_solid(opening_up=True):
    """Hollow cylindrical cup centered at Z=22 (bottom at Z=0, top at Z=44)."""
    h_half = PART_H * 0.5
    pts = [
        Vector(0.0, 0.0, -h_half),
        Vector(PART_R_OUT - PART_CH, 0.0, -h_half),
        Vector(PART_R_OUT, 0.0, -h_half + PART_CH),
        Vector(PART_R_OUT, 0.0, h_half - PART_CH),
        Vector(PART_R_OUT - PART_CH, 0.0, h_half),
        Vector(PART_R_IN + PART_CH, 0.0, h_half),
        Vector(PART_R_IN, 0.0, h_half - PART_CH),
        Vector(PART_R_IN, 0.0, -h_half + PART_BOT_T),
        Vector(0.0, 0.0, -h_half + PART_BOT_T),
        Vector(0.0, 0.0, -h_half),
    ]
    wire = Part.makePolygon(pts)
    face = Part.Face(wire)
    solid = face.revolve(Vector(0, 0, 0), Vector(0, 0, 1), 360)
    if not opening_up:
        solid.rotate(Vector(0, 0, 0), Vector(1, 0, 0), 180.0)
    solid.translate(Vector(0, 0, h_half))
    return solid


def add_colored(doc, parent, name, shape, color_key):
    obj = doc.addObject("Part::Feature", name)
    obj.Shape = shape
    if parent is not None:
        parent.addObject(obj)
    if getattr(obj, "ViewObject", None) is not None:
        obj.ViewObject.ShapeColor = COLORS[color_key]
    return obj


def build_dual_supply_tray(doc, parent, name_prefix, center_x, trim_color_key):
    """
    Build a 2-slot supply bin sitting cleanly on Z = 0..16 mm:
      - Aluminum nest block (110 x 210 x 14 mm) with two Ø56 mm through-nests at Y=260 & Y=160
        so Ø54 mm workpieces rest on Z=0 with top at Z=44 (exact match to P10..P13!)
      - Color-coded front trim plate (Red for left tray, Black for right tray)
      - Orientation indicator rings: Green collar on Y=260 (UP), Amber collar on Y=160 (DOWN)
    """
    grp = doc.addObject("App::Part", f"{name_prefix}_Tray")
    parent.addObject(grp)

    tray_w = 110.0
    tray_d = 210.0
    tray_h = 14.0
    center_y = 210.0  # midpoint between Y=160 and Y=260

    block = Part.makeBox(tray_w, tray_d, tray_h, Vector(center_x - tray_w * 0.5, center_y - tray_d * 0.5, 0.0))
    hole_up = Part.makeCylinder(28.2, tray_h + 4.0, Vector(center_x, 260.0, -2.0))
    hole_dn = Part.makeCylinder(28.2, tray_h + 4.0, Vector(center_x, 160.0, -2.0))
    block = block.cut(hole_up).cut(hole_dn)
    add_colored(doc, grp, f"{name_prefix}_NestBlock", block, "aluminum")

    # Color-coded trim bar along inner & outer edges so Red/Black bin is obvious
    trim = Part.makeBox(tray_w, 10.0, tray_h + 2.0, Vector(center_x - tray_w * 0.5, center_y - tray_d * 0.5 - 10.0, 0.0))
    add_colored(doc, grp, f"{name_prefix}_ColorBar", trim, trim_color_key)

    # Raised indicator collar rings (Green = UP at Y=260, Amber = DOWN at Y=160)
    for tag, yy, ckey in [("UpRing", 260.0, "upRing"), ("DownRing", 160.0, "downRing")]:
        r_out = Part.makeCylinder(34.0, 3.0, Vector(center_x, yy, tray_h))
        r_in = Part.makeCylinder(28.2, 5.0, Vector(center_x, yy, tray_h - 1.0))
        ring = r_out.cut(r_in)
        add_colored(doc, grp, f"{name_prefix}_{tag}", ring, ckey)

    return grp


def main():
    os.makedirs(OUT_DIR, exist_ok=True)
    os.makedirs(WS_CAD, exist_ok=True)
    os.makedirs(RC_CAD, exist_ok=True)

    FreeCADGui.showMainWindow()
    mw = FreeCADGui.getMainWindow()
    mw.hide()
    import ImportGui

    doc = FreeCAD.newDocument("SupplyBins_RC70")
    trays_root = doc.addObject("App::Part", "A_SupplyTrays")
    parts_root = doc.addObject("App::Part", "B_Workpieces")

    build_dual_supply_tray(doc, trays_root, "RedBin", -260.0, "redTrim")
    build_dual_supply_tray(doc, trays_root, "BlackBin", 260.0, "blackTrim")

    wp_objs = []
    for name, wx, wy, is_red, is_up in SLOTS:
        solid = make_workpiece_solid(opening_up=is_up)
        solid.translate(Vector(wx, wy, 0.0))
        obj = add_colored(doc, parts_root, name, solid, "redPart" if is_red else "blackPart")
        wp_objs.append((name, obj))

    doc.recompute()

    try:
        view = FreeCADGui.ActiveDocument.ActiveView
        view.viewIsometric()
        view.fitAll()
        FreeCADGui.updateGui()
    except Exception:
        pass

    fcstd_out = os.path.join(OUT_DIR, "SupplyBins_RC70.FCStd")
    doc.saveAs(fcstd_out)
    print(f"[OK] Saved {fcstd_out}")

    # Export 1: Trays only (World-aligned at 0,0,0)
    trays_step = os.path.join(OUT_DIR, "SupplyTrays_WorldAligned.step")
    ImportGui.export([trays_root], trays_step)

    # Export 2: Trays + all 4 colored workpieces (World-aligned at 0,0,0)
    combined_step = os.path.join(OUT_DIR, "SupplyBins_With4Workpieces_WorldAligned.step")
    ImportGui.export([trays_root, parts_root], combined_step)

    # Export 3: Each of the 4 workpieces individually (World-aligned at P10..P13)
    exported_files = [trays_step, combined_step]
    for name, obj in wp_objs:
        p = os.path.join(OUT_DIR, f"{name}.step")
        ImportGui.export([obj], p)
        exported_files.append(p)

    FreeCAD.closeDocument(doc.Name)

    # Export 4: Station2_FullAssembly shifted to World (+225, +450, 0) so importing at (0,0,0) aligns Feed Nest to P21!
    if os.path.exists(STATION2_FCSTD):
        sdoc = FreeCAD.openDocument(STATION2_FCSTD)
        s_root = sdoc.getObject("A00_StaticBase")
        m_root = sdoc.getObject("A01_MovingActuators")
        if s_root and m_root:
            shift = Placement(Vector(225.0, 450.0, 0.0), Rotation())
            s_root.Placement = shift
            m_root.Placement = shift
            sdoc.recompute()
            st2_world = os.path.join(OUT_DIR, "Station2_FullAssembly_WorldAligned.step")
            ImportGui.export([s_root, m_root], st2_world)
            exported_files.append(st2_world)
        FreeCAD.closeDocument(sdoc.Name)

    # Copy all world-aligned STEP files directly into Epson RC+ 7.0 project CAD folder & workspace
    for fpath in exported_files:
        shutil.copy2(fpath, os.path.join(WS_CAD, os.path.basename(fpath)))
        shutil.copy2(fpath, os.path.join(RC_CAD, os.path.basename(fpath)))
        print(f"[OK] Exported & synced: {os.path.basename(fpath)} ({os.path.getsize(fpath)//1024} KB)")

    os._exit(0)


if __name__ in ("__main__", "build_supply_bins_rc70"):
    main()
