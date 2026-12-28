# -*- coding: utf-8 -*-
"""
FreeCAD 26.3 Parametric 3D Solid Builder for FX3UMonitor Station 2 Digital Twin
================================================================================
Source of truth:
  FX3UMonitor/FX3UMonitor/wwwroot/station2-scene.js (機電整合丙級第二題 3D 數位孿生)

Coordinate System & Scale (CAD / Epson RC+ 7.0 Standard):
  - Units: millimeters (mm)
  - Scale: 1 Three.js unit = 100.0 mm
  - Orientation: Right-handed Z-up
      X_cad =  X_3js * 100.0   (Right  = +X)
      Y_cad = -Z_3js * 100.0   (Rear   = +Y, Front = -Y)
      Z_cad =  Y_3js * 100.0   (Up     = +Z)
    (Exact rigid rotation R_x(+90 deg); determinant = +1, no mirroring.)

Usage (headless via FreeCAD 26.3 CLI):
  "C:\\Program Files\\FreeCAD 26.3\\bin\\FreeCADCmd.exe" build_station2_freecad.py

Outputs (under ./output/):
  - Station2_DigitalTwin.FCStd  (Hierarchical FreeCAD assembly with static & moving parts)
  - step/                       (STEP AP214 solids: full assembly, static base, modules, moving parts)
  - stl/                        (Watertight binary STL meshes for Epson RC+ 7.0 & Web3D STLLoader)
"""

import os
import math
import FreeCAD
from FreeCAD import Vector, Rotation, Placement
import Part
import Import
import MeshPart

# ==============================================================================
# 1. Global Constants (matching station2-scene.js exactly, scaled to mm)
# ==============================================================================
SCALE = 100.0  # 1 Three.js unit = 100 mm

STATION_X = -2.25
FEED_Z = 0.72
DISCHARGE_Z = -0.78
ARM_PIVOT_Z = (FEED_Z + DISCHARGE_Z) * 0.5   # -0.03
ARM_RADIUS = (FEED_Z - DISCHARGE_Z) * 0.5    #  0.75

NEST_TOP_Y = 1.18
PART_HEIGHT = 0.44
PART_RADIUS = 0.27
PART_CENTER_Y = NEST_TOP_Y + PART_HEIGHT * 0.5  # 1.40

SLIDE_X = -0.58
SLIDE_Y_DOWN = PART_CENTER_Y  # 1.40
SLIDE_Y_UP = 2.34

ARM_COLUMN_X = -3.35
ARM_BEAM_X = -2.75
ARM_PIVOT_Y = 2.18

JAW_GAP_OPEN = 0.44
JAW_GAP_CLAMPED = 0.28

# STL Tessellation quality (mm / rad) - crisp curves, lightweight for Epson RC+ & Web3D
STL_LINEAR_DEFLECTION = 0.25
STL_ANGULAR_DEFLECTION = 0.25

# Color Palette (0..1 RGB tuples matching station2-scene.js hex codes)
def hex_rgb(hex_val):
    return (
        ((hex_val >> 16) & 0xFF) / 255.0,
        ((hex_val >> 8) & 0xFF) / 255.0,
        (hex_val & 0xFF) / 255.0,
    )

COLORS = {
    "aluminum": hex_rgb(0xCBD5E1),
    "aluminumLight": hex_rgb(0xE2E8F0),
    "aluminumDark": hex_rgb(0x64748B),
    "chrome": hex_rgb(0xF1F5F9),
    "darkSteel": hex_rgb(0x2A3444),
    "cableDuct": hex_rgb(0x94A3B8),
    "baseTint": hex_rgb(0xB8B2C8),
    "cadRed": hex_rgb(0xC81E2B),
    "cadGreenBracket": hex_rgb(0x2E8B57),
    "cadYellowSlide": hex_rgb(0xEAB308),
    "cadValveBlue": hex_rgb(0x38BDF8),
    "cadTerminalGreen": hex_rgb(0x65A30D),
    "cadRelayAmber": hex_rgb(0xF59E0B),
    "airTubeBlue": hex_rgb(0x0EA5E9),
    "clearBowl": hex_rgb(0xFEF3C7),
    "clearTube": hex_rgb(0xE0F2FE),
    "rubber": hex_rgb(0x18181B),
    "brass": hex_rgb(0xD4A348),
    "redWorkpiece": hex_rgb(0xDC2626),
    "blackWorkpiece": hex_rgb(0x1E2430),
    "ledGreen": hex_rgb(0x22C55E),
    "ledBlue": hex_rgb(0x38BDF8),
    "ledRed": hex_rgb(0xEF4444),
    "ledYellow": hex_rgb(0xF59E0B),
}


# ==============================================================================
# 2. Coordinate & Primitive Helpers (Three.js -> FreeCAD Z-up mm)
# ==============================================================================
def p3(x3, y3, z3):
    """Map Three.js (x, y, z) to FreeCAD Z-up Vector (mm)."""
    return Vector(x3 * SCALE, -z3 * SCALE, y3 * SCALE)


def rot3(rx=0.0, ry=0.0, rz=0.0):
    """
    Map Three.js Euler XYZ (radians) to FreeCAD Rotation.
    Three.js X -> CAD +X
    Three.js Y -> CAD +Z
    Three.js Z -> CAD -Y
    Euler XYZ in Three.js applies Z, then Y, then X: R = Rx(rx) * Ry(ry) * Rz(rz).
    """
    r = Rotation()
    if abs(rx) > 1e-9:
        r = r.multiply(Rotation(Vector(1, 0, 0), math.degrees(rx)))
    if abs(ry) > 1e-9:
        r = r.multiply(Rotation(Vector(0, 0, 1), math.degrees(ry)))
    if abs(rz) > 1e-9:
        r = r.multiply(Rotation(Vector(0, 1, 0), math.degrees(-rz)))
    return r


def make_box(sx, sy, sz, pos=(0, 0, 0), rot=(0, 0, 0)):
    """Centered Three.js BoxGeometry(sx, sy, sz) placed at pos with rot."""
    dx, dy, dz = sx * SCALE, sz * SCALE, sy * SCALE
    shape = Part.makeBox(dx, dy, dz, Vector(-dx * 0.5, -dy * 0.5, -dz * 0.5))
    shape.Placement = Placement(p3(*pos), rot3(*rot))
    return shape


def make_cyl(r_top, r_bot, h, pos=(0, 0, 0), rot=(0, 0, 0)):
    """Centered Three.js CylinderGeometry(r_top, r_bot, h) along Three.js Y -> CAD Z."""
    rt, rb, hh = r_top * SCALE, r_bot * SCALE, h * SCALE
    if abs(rt - rb) < 1e-6:
        shape = Part.makeCylinder(rb, hh, Vector(0, 0, -hh * 0.5))
    else:
        shape = Part.makeCone(rb, rt, hh, Vector(0, 0, -hh * 0.5))
    shape.Placement = Placement(p3(*pos), rot3(*rot))
    return shape


def make_hollow_cyl(r_out, r_in, h, pos=(0, 0, 0), rot=(0, 0, 0)):
    """Watertight thick-walled tube (for open-ended Three.js cylinders)."""
    hh = h * SCALE
    outer = Part.makeCylinder(r_out * SCALE, hh, Vector(0, 0, -hh * 0.5))
    inner = Part.makeCylinder(r_in * SCALE, hh + 2.0, Vector(0, 0, -hh * 0.5 - 1.0))
    shape = outer.cut(inner)
    shape.Placement = Placement(p3(*pos), rot3(*rot))
    return shape


def make_torus_horiz(R, r, pos=(0, 0, 0)):
    """Horizontal torus (Three.js TorusGeometry with rotation.x = PI/2 -> CAD XY plane)."""
    shape = Part.makeTorus(R * SCALE, r * SCALE)
    shape.Placement = Placement(p3(*pos), Rotation())
    return shape


def make_sphere(r, pos=(0, 0, 0)):
    shape = Part.makeSphere(r * SCALE)
    shape.Placement = Placement(p3(*pos), Rotation())
    return shape


def make_tube(points_3js, radius_3js):
    """Smooth CAD B-Rep swept circular pipe along 3D spline points."""
    pts = [p3(*pt) for pt in points_3js]
    curve = Part.BSplineCurve()
    curve.interpolate(pts)
    spine = Part.Wire([curve.toShape()])

    # Tangent at start point for perpendicular circular profile
    tangent = curve.tangent(curve.FirstParameter)[0]
    tangent.normalize()
    circle = Part.makeCircle(radius_3js * SCALE, pts[0], tangent)
    profile = Part.Wire([circle])

    pipe = spine.makePipeShell([profile], True, True)
    return pipe


def add_part_feature(doc, parent_group, name, shape, color_key="aluminum"):
    """Add a Part::Feature into a FreeCAD App::Part group with color metadata."""
    obj = doc.addObject("Part::Feature", name)
    obj.Shape = shape
    rgb = COLORS.get(color_key, COLORS["aluminum"])

    # Store color metadata as property so downstream scripts/GUI macros can read it
    obj.addProperty("App::PropertyString", "MaterialKey", "DigitalTwin", "Material key from station2-scene.js")
    obj.MaterialKey = color_key
    obj.addProperty("App::PropertyColor", "DisplayColor", "DigitalTwin", "RGB color for GUI/STEP")
    obj.DisplayColor = (rgb[0], rgb[1], rgb[2], 0.0)

    if getattr(obj, "ViewObject", None) is not None:
        obj.ViewObject.ShapeColor = rgb

    if parent_group is not None:
        parent_group.addObject(obj)
    return obj


def make_group(doc, parent_group, name, placement=None):
    grp = doc.addObject("App::Part", name)
    if placement is not None:
        grp.Placement = placement
    if parent_group is not None:
        parent_group.addObject(grp)
    return grp


def collect_shapes_world(obj, parent_pl=Placement()):
    """Recursively collect all Part::Feature shapes transformed into world coordinates."""
    shapes = []
    cur_pl = parent_pl.multiply(obj.Placement) if hasattr(obj, "Placement") else parent_pl
    if obj.isDerivedFrom("Part::Feature") and not obj.Shape.isNull():
        sh = obj.Shape.copy()
        sh.Placement = cur_pl
        shapes.append(sh)
    elif hasattr(obj, "Group"):
        for child in obj.Group:
            shapes.extend(collect_shapes_world(child, cur_pl))
    return shapes


def export_stl_from_objects(objs, filepath):
    """Export one or more FreeCAD objects/App::Parts to a single watertight binary STL."""
    all_shapes = []
    for obj in objs:
        all_shapes.extend(collect_shapes_world(obj))
    if not all_shapes:
        raise RuntimeError(f"No shapes found to export to {filepath}")
    compound = Part.makeCompound(all_shapes)
    mesh = MeshPart.meshFromShape(
        Shape=compound,
        LinearDeflection=STL_LINEAR_DEFLECTION,
        AngularDeflection=STL_ANGULAR_DEFLECTION,
        Relative=False,
    )
    mesh.write(filepath)
    return mesh.CountFacets


def export_local_step_and_stl(doc, part_grp, step_path, stl_path):
    """
    Export a moving App::Part in LOCAL pivot-at-origin coordinates (Placement = Identity),
    then restore its assembled world Placement in the main document.
    """
    saved_pl = part_grp.Placement.copy()
    part_grp.Placement = Placement()
    doc.recompute()
    Import.export([part_grp], step_path)
    facets = export_stl_from_objects([part_grp], stl_path)
    part_grp.Placement = saved_pl
    doc.recompute()
    return facets


# ==============================================================================
# 3. Module Builders (01 ~ 10 Static, M1 ~ M7 Kinematic Moving Bodies)
# ==============================================================================
def build_01_baseplate(doc, parent):
    grp = make_group(doc, parent, "M01_Baseplate")
    tableW, tableD, tableH = 8.4, 3.8, 0.24

    plate = make_box(tableW, tableH, tableD, pos=(0, -tableH * 0.5, 0))
    # Cut 9 real T-slot grooves (4.2 mm wide x 4.0 mm deep) along X on top surface
    groove_cutters = []
    groove_count = 9
    for i in range(groove_count):
        z = -1.48 + (i * 2.96) / (groove_count - 1)
        groove_cutters.append(make_box(tableW - 0.18, 0.04, 0.042, pos=(0, -0.02, z)))
    plate = plate.cut(Part.makeCompound(groove_cutters))
    add_part_feature(doc, grp, "Baseplate_TSlot", plate, "baseTint")

    sub_frame = make_box(tableW - 0.16, 0.18, tableD - 0.16, pos=(0, -tableH - 0.09, 0))
    add_part_feature(doc, grp, "Baseplate_SubFrame", sub_frame, "aluminumDark")
    return grp


def build_08_cable_ducts(doc, parent):
    grp = make_group(doc, parent, "M08_CableDucts")

    def build_slotted_duct(name, length, is_along_x, x, z):
        h = 0.22
        t = 0.18
        body = make_box(length if is_along_x else t, h, t if is_along_x else length, pos=(0, h * 0.5, 0))
        # Hollow inner channel + comb slots for realistic wiring duct
        wall = 0.025
        inner = make_box(
            (length - 2 * wall) if is_along_x else (t - 2 * wall),
            h - wall,
            (t - 2 * wall) if is_along_x else (length - 2 * wall),
            pos=(0, h * 0.5 + wall, 0),
        )
        duct = body.cut(inner)

        teeth = max(3, int(length / 0.22))
        slot_cutters = []
        for i in range(teeth):
            offset = -length * 0.5 + 0.12 + (i * (length - 0.24)) / max(teeth - 1, 1)
            slot = make_box(
                0.05 if is_along_x else (t + 0.04),
                h * 0.68,
                (t + 0.04) if is_along_x else 0.05,
                pos=(offset if is_along_x else 0, h * 0.5 + 0.04, 0 if is_along_x else offset),
            )
            slot_cutters.append(slot)
        duct = duct.cut(Part.makeCompound(slot_cutters))
        duct.Placement = Placement(p3(x, 0, z), Rotation())
        add_part_feature(doc, grp, name, duct, "cableDuct")

    build_slotted_duct("Duct_Front", 8.16, True, 0.0, 1.78)
    build_slotted_duct("Duct_Rear", 8.16, True, 0.0, -1.78)
    build_slotted_duct("Duct_Right", 3.38, False, 4.08, 0.0)
    build_slotted_duct("Duct_Divider_PneuTerm", 3.38, False, 2.28, 0.0)
    build_slotted_duct("Duct_Divider_TermRelay", 1.60, True, 3.18, 0.02)
    return grp


def build_04_feed_station(doc, parent):
    grp = make_group(doc, parent, "M04_FeedStation", Placement(p3(STATION_X, 0, FEED_Z), Rotation()))

    add_part_feature(doc, grp, "Feed_BaseFlange", make_box(0.84, 0.08, 0.84, pos=(0, 0.04, 0)), "aluminum")
    add_part_feature(doc, grp, "Feed_Pedestal", make_box(0.42, 0.76, 0.42, pos=(0, 0.46, 0)), "aluminum")
    add_part_feature(doc, grp, "Feed_NestCup", make_cyl(0.38, 0.38, 0.34, pos=(0, NEST_TOP_Y - 0.17, 0)), "aluminumLight")
    add_part_feature(doc, grp, "Feed_NestRing", make_torus_horiz(0.32, 0.028, pos=(0, NEST_TOP_Y, 0)), "aluminumDark")

    # s0 & s1 sensors
    add_part_feature(doc, grp, "Sensor_s0_Body", make_cyl(0.05, 0.05, 0.24, pos=(-0.12, 0.78, 0.06)), "brass")
    add_part_feature(doc, grp, "Sensor_s0_LED", make_sphere(0.045, pos=(-0.20, 0.78, 0.16)), "ledGreen")
    add_part_feature(doc, grp, "Sensor_s1_Body", make_cyl(0.05, 0.05, 0.24, pos=(0.12, 0.78, 0.06)), "brass")
    add_part_feature(doc, grp, "Sensor_s1_LED", make_sphere(0.045, pos=(0.20, 0.78, 0.16)), "ledBlue")

    # s2 color sensor & bracket
    add_part_feature(doc, grp, "Sensor_s2_Post", make_box(0.055, 0.50, 0.28, pos=(-0.56, 1.30, 0)), "aluminumDark")
    add_part_feature(doc, grp, "Sensor_s2_Arm", make_box(0.28, 0.055, 0.26, pos=(-0.42, 1.06, 0)), "aluminumDark")
    add_part_feature(doc, grp, "Sensor_s2_Barrel", make_cyl(0.052, 0.052, 0.30, pos=(-0.52, PART_CENTER_Y, 0), rot=(0, 0, math.pi / 2)), "chrome")
    add_part_feature(doc, grp, "Sensor_s2_LED", make_sphere(0.048, pos=(-0.68, PART_CENTER_Y + 0.05, 0)), "ledRed")

    # Side mini terminal strip
    add_part_feature(doc, grp, "Feed_MiniTerminal", make_box(0.18, 0.52, 0.18, pos=(-0.34, 0.34, 0.26)), "darkSteel")
    return grp


def build_05_discharge_chute(doc, parent):
    grp = make_group(doc, parent, "M05_DischargeChute", Placement(p3(STATION_X, 0, DISCHARGE_Z), Rotation()))

    add_part_feature(doc, grp, "Discharge_Foot", make_box(0.84, 0.08, 0.84, pos=(0, 0.04, 0)), "aluminum")
    add_part_feature(doc, grp, "Discharge_LegFront", make_box(0.16, 0.84, 0.10, pos=(-0.22, 0.46, 0.36)), "aluminum")
    add_part_feature(doc, grp, "Discharge_LegRear", make_box(0.16, 0.84, 0.10, pos=(-0.22, 0.46, -0.36)), "aluminum")
    add_part_feature(doc, grp, "Discharge_RingFlange", make_torus_horiz(0.41, 0.055, pos=(0, 0.88, 0)), "aluminumLight")
    add_part_feature(doc, grp, "Discharge_ReceiverTube", make_hollow_cyl(0.38, 0.33, 0.30, pos=(0, NEST_TOP_Y - 0.15, 0)), "aluminumLight")
    add_part_feature(doc, grp, "Discharge_CupRim", make_torus_horiz(0.36, 0.032, pos=(0, NEST_TOP_Y - 0.01, 0)), "aluminum")

    # Slanted chute sub-assembly
    chute_grp = make_group(doc, grp, "Discharge_ChuteRamp", Placement(p3(0.42, 0.62, -0.04), rot3(0, 0, -0.26)))
    add_part_feature(doc, chute_grp, "Chute_Floor", make_box(1.26, 0.04, 0.60, pos=(0, 0, 0)), "chrome")
    add_part_feature(doc, chute_grp, "Chute_WallFront", make_box(1.26, 0.13, 0.035, pos=(0, 0.075, 0.28)), "chrome")
    add_part_feature(doc, chute_grp, "Chute_WallRear", make_box(1.26, 0.13, 0.035, pos=(0, 0.075, -0.28)), "chrome")
    add_part_feature(doc, chute_grp, "Chute_EndStop", make_box(0.04, 0.14, 0.60, pos=(0.61, 0.08, 0)), "aluminumDark")
    return grp


def build_02_slide_column(doc, parent):
    grp = make_group(doc, parent, "M02_SlideColumn", Placement(p3(SLIDE_X, 0, FEED_Z), Rotation()))

    add_part_feature(doc, grp, "Slide_Base", make_box(0.84, 0.10, 0.92, pos=(0.18, 0.05, 0)), "aluminum")
    add_part_feature(doc, grp, "Slide_Column", make_box(0.46, 3.05, 0.58, pos=(0.28, 1.58, 0)), "aluminum")
    add_part_feature(doc, grp, "Slide_TopCap", make_box(0.52, 0.14, 0.66, pos=(0.20, 3.12, 0)), "darkSteel")
    add_part_feature(doc, grp, "Slide_GuideRod_Front", make_cyl(0.055, 0.055, 2.95, pos=(-0.02, 1.56, 0.20)), "chrome")
    add_part_feature(doc, grp, "Slide_GuideRod_Rear", make_cyl(0.055, 0.055, 2.95, pos=(-0.02, 1.56, -0.20)), "chrome")
    add_part_feature(doc, grp, "LimitLED_a1", make_sphere(0.05, pos=(0.04, SLIDE_Y_UP + 0.10, 0.36)), "ledGreen")
    add_part_feature(doc, grp, "LimitLED_a0", make_sphere(0.05, pos=(0.04, SLIDE_Y_DOWN - 0.10, 0.36)), "ledGreen")
    return grp


def build_03_arm_column(doc, parent):
    grp = make_group(doc, parent, "M03_ArmColumn", Placement(p3(ARM_COLUMN_X, 0, ARM_PIVOT_Z), Rotation()))

    add_part_feature(doc, grp, "ArmCol_Base", make_box(0.68, 0.10, 0.68, pos=(0, 0.05, 0)), "aluminum")
    add_part_feature(doc, grp, "ArmCol_Post", make_box(0.36, 3.25, 0.42, pos=(0, 1.68, 0)), "aluminumLight")
    add_part_feature(doc, grp, "ArmCol_GreenBracket", make_box(0.54, 0.56, 0.72, pos=(0.24, ARM_PIVOT_Y, 0)), "cadGreenBracket")
    add_part_feature(doc, grp, "ArmCol_RedRotaryHousing", make_cyl(0.22, 0.22, 0.62, pos=(-0.34, ARM_PIVOT_Y, -0.06), rot=(0, 0, math.pi / 2)), "cadRed")
    add_part_feature(doc, grp, "LimitLED_b0", make_sphere(0.05, pos=(0.24, ARM_PIVOT_Y + 0.32, -0.22)), "ledGreen")
    add_part_feature(doc, grp, "LimitLED_b1", make_sphere(0.05, pos=(0.24, ARM_PIVOT_Y + 0.32, 0.22)), "ledGreen")
    return grp


def build_07_pneumatic_zone(doc, parent):
    grp = make_group(doc, parent, "M07_PneumaticZone")

    # Twin-bowl FRL
    frl = make_group(doc, grp, "FRL_Unit", Placement(p3(0.68, 0, 0.72), Rotation()))
    add_part_feature(doc, frl, "FRL_Post", make_box(0.24, 1.05, 0.18, pos=(0, 0.525, -0.18)), "aluminumLight")
    for idx, x_off in enumerate((-0.17, 0.17), start=1):
        add_part_feature(doc, frl, f"FRL_Bowl_{idx}", make_cyl(0.12, 0.10, 0.36, pos=(x_off, 0.66, 0.04)), "clearBowl")
        add_part_feature(doc, frl, f"FRL_Cap_{idx}", make_box(0.24, 0.20, 0.24, pos=(x_off, 0.94, 0.04)), "darkSteel")
        add_part_feature(doc, frl, f"FRL_Knob_{idx}", make_cyl(0.08, 0.09, 0.16, pos=(x_off, 1.12, 0.04)), "rubber")
    add_part_feature(doc, frl, "FRL_Gauge", make_cyl(0.11, 0.11, 0.06, pos=(-0.17, 0.94, 0.18), rot=(math.pi / 2, 0, 0)), "aluminumLight")

    # Light-Blue Solenoid Valve Manifold
    mani = make_group(doc, grp, "Solenoid_Manifold", Placement(p3(1.48, 0.16, -0.35), Rotation()))
    add_part_feature(doc, mani, "Manifold_Base", make_box(1.12, 0.22, 1.15, pos=(0, 0, 0)), "cadValveBlue")
    for i in range(5):
        vx = -0.40 + i * 0.20
        add_part_feature(doc, mani, f"Solenoid_Valve_{i+1}", make_box(0.16, 0.24, 0.56, pos=(vx, 0.22, -0.10)), "cadValveBlue")
        add_part_feature(doc, mani, f"Solenoid_Coil_{i+1}", make_box(0.14, 0.18, 0.22, pos=(vx, 0.26, 0.28)), "darkSteel")

    # Blue PU pneumatic tubes
    tube1 = make_tube([(1.25, 0.38, -0.2), (0.45, 0.95, 0.35), (-0.35, 1.45, 0.72)], 0.024)
    add_part_feature(doc, grp, "AirTube_ToSlide", tube1, "airTubeBlue")

    tube2 = make_tube([(1.15, 0.38, -0.65), (-0.45, 0.85, -1.42), (-2.15, 1.55, -1.05), (-3.05, 2.12, -0.25)], 0.024)
    add_part_feature(doc, grp, "AirTube_ToRotary", tube2, "airTubeBlue")
    return grp


def build_06_terminal_relay(doc, parent):
    grp = make_group(doc, parent, "M06_TerminalRelay")

    term = make_group(doc, grp, "Terminal_Block", Placement(p3(3.18, 0.14, 0.92), Rotation()))
    add_part_feature(doc, term, "Terminal_Body", make_box(1.18, 0.24, 0.52, pos=(0, 0, 0)), "cadTerminalGreen")
    dividers = [make_box(0.025, 0.27, 0.54, pos=(-0.50 + i * 0.11, 0.01, 0)) for i in range(10)]
    add_part_feature(doc, term, "Terminal_Dividers", Part.makeCompound(dividers), "darkSteel")

    relay = make_group(doc, grp, "Relay_Module", Placement(p3(3.18, 0.12, -0.88), Rotation()))
    add_part_feature(doc, relay, "Relay_Base", make_box(0.92, 0.18, 0.62, pos=(0, 0, 0)), "cadTerminalGreen")
    add_part_feature(doc, relay, "Relay_Amber_1", make_box(0.32, 0.34, 0.32, pos=(-0.22, 0.25, 0)), "cadRelayAmber")
    add_part_feature(doc, relay, "Relay_Amber_2", make_box(0.32, 0.34, 0.32, pos=(0.22, 0.25, 0)), "cadRelayAmber")
    return grp


def build_10_tower_and_ems(doc, parent):
    grp = make_group(doc, parent, "M10_TowerAndEms")

    tower = make_group(doc, grp, "Signal_Tower", Placement(p3(2.15, 0, -1.45), Rotation()))
    add_part_feature(doc, tower, "Tower_Base", make_cyl(0.16, 0.20, 0.12, pos=(0, 0.06, 0)), "darkSteel")
    add_part_feature(doc, tower, "Tower_Pole", make_cyl(0.048, 0.048, 1.45, pos=(0, 0.84, 0)), "chrome")
    add_part_feature(doc, tower, "Tower_GL", make_cyl(0.14, 0.14, 0.26, pos=(0, 1.68, 0)), "ledGreen")
    add_part_feature(doc, tower, "Tower_YL", make_cyl(0.14, 0.14, 0.26, pos=(0, 1.96, 0)), "ledYellow")
    add_part_feature(doc, tower, "Tower_RL", make_cyl(0.14, 0.14, 0.26, pos=(0, 2.24, 0)), "ledRed")
    add_part_feature(doc, tower, "Tower_Cap", make_cyl(0.14, 0.15, 0.08, pos=(0, 2.40, 0)), "darkSteel")

    ems = make_group(doc, grp, "EMS_Box", Placement(p3(1.65, 0, 1.38), Rotation()))
    add_part_feature(doc, ems, "EMS_Enclosure", make_box(0.48, 0.28, 0.42, pos=(0, 0.14, 0)), "cadYellowSlide")
    add_part_feature(doc, ems, "EMS_Stem", make_cyl(0.05, 0.05, 0.08, pos=(0, 0.32, 0)), "chrome")
    add_part_feature(doc, ems, "EMS_MushroomCap", make_cyl(0.14, 0.12, 0.08, pos=(0, 0.38, 0)), "redWorkpiece")
    return grp


# --- Moving Digital Twin Actuators (Home Pose in Assembly, Local Origin at Joint Pivot) ---
def build_moving_slide_and_gripper(doc, parent):
    # M1: Vertical Slide Carriage (pivot at (SLIDE_X, SLIDE_Y_DOWN, FEED_Z))
    m1 = make_group(doc, parent, "M1_VerticalSlideCarriage", Placement(p3(SLIDE_X, SLIDE_Y_DOWN, FEED_Z), Rotation()))
    add_part_feature(doc, m1, "Slide_YellowCarriage", make_box(0.32, 0.72, 0.76, pos=(-0.06, 0, 0)), "cadYellowSlide")
    add_part_feature(doc, m1, "Slide_YellowArm", make_box(0.62, 0.28, 0.28, pos=(-0.48, 0, 0)), "cadYellowSlide")
    add_part_feature(doc, m1, "Slide_FlipMotor", make_cyl(0.20, 0.20, 0.68, pos=(-0.42, 0, 0.26), rot=(0, 0, math.pi / 2)), "darkSteel")
    add_part_feature(doc, m1, "LimitLED_e1", make_sphere(0.048, pos=(-0.42, 0.24, 0.36)), "ledGreen")
    add_part_feature(doc, m1, "LimitLED_e0", make_sphere(0.048, pos=(-0.42, -0.24, 0.36)), "ledGreen")

    # M2: 180-deg Flip Gripper Body (child of M1, pivot at reachX = STATION_X - SLIDE_X)
    reach_x = STATION_X - SLIDE_X  # -1.67
    m2 = make_group(doc, m1, "M2_FlipGripperBody", Placement(p3(reach_x, 0, 0), Rotation()))
    add_part_feature(doc, m2, "Grip_Shaft", make_cyl(0.068, 0.068, 0.44, pos=(1.06, 0, 0), rot=(0, 0, math.pi / 2)), "chrome")
    add_part_feature(doc, m2, "Grip_RedFlange", make_box(0.12, 0.42, 0.48, pos=(0.84, 0, 0)), "cadRed")
    add_part_feature(doc, m2, "Grip_Body", make_box(0.38, 0.24, 0.56, pos=(0.58, 0, 0)), "aluminumLight")
    add_part_feature(doc, m2, "LimitLED_c0", make_sphere(0.044, pos=(0.58, 0.15, 0.16)), "ledGreen")

    # M3a / M3b: Red V-Notched Gripper Jaws (children of M2, translate along +-Z_3js = -+Y_cad)
    def build_jaw_group(name, side):
        jaw_grp = make_group(doc, m2, name, Placement(p3(0, 0, side * JAW_GAP_OPEN), Rotation()))
        finger = make_box(0.58, 0.13, 0.09, pos=(0.14, 0, side * 0.045))
        tip_rear = make_box(0.20, 0.14, 0.065, pos=(0.05, 0, -side * 0.01), rot=(0, side * 0.42, 0))
        tip_front = make_box(0.20, 0.14, 0.065, pos=(-0.07, 0, -side * 0.01), rot=(0, -side * 0.42, 0))
        jaw_solid = finger.fuse([tip_rear, tip_front]).removeSplitter()
        add_part_feature(doc, jaw_grp, f"{name}_Solid", jaw_solid, "cadRed")
        return jaw_grp

    m3a = build_jaw_group("M3a_GripperJawFront", +1)
    m3b = build_jaw_group("M3b_GripperJawBack", -1)
    return m1, m2, m3a, m3b


def build_moving_rotary_swing_arm(doc, parent):
    # M4: Rotary Swing Arm (pivot at (ARM_BEAM_X, ARM_PIVOT_Y, ARM_PIVOT_Z), rotates around X)
    m4 = make_group(doc, parent, "M4_RotarySwingArm", Placement(p3(ARM_BEAM_X, ARM_PIVOT_Y, ARM_PIVOT_Z), Rotation()))
    add_part_feature(doc, m4, "Arm_Axle", make_cyl(0.11, 0.11, 0.46, pos=(-0.18, 0, 0), rot=(0, 0, math.pi / 2)), "chrome")
    add_part_feature(doc, m4, "Arm_RedBeam", make_box(0.20, 0.30, ARM_RADIUS + 0.32, pos=(0, 0, -ARM_RADIUS * 0.5)), "cadRed")
    add_part_feature(doc, m4, "Arm_BeltPlate", make_box(0.04, 0.18, ARM_RADIUS + 0.16, pos=(0.11, 0, -ARM_RADIUS * 0.5)), "aluminumDark")

    # M5: Counter-Rotating Suction Head (child of M4 at (0, 0, -ARM_RADIUS))
    m5 = make_group(doc, m4, "M5_SuctionHead", Placement(p3(0, 0, -ARM_RADIUS), Rotation()))
    offset_x = STATION_X - ARM_BEAM_X  # +0.50
    add_part_feature(doc, m5, "Head_TipBarrel", make_cyl(0.12, 0.12, offset_x + 0.14, pos=(offset_x * 0.5, 0, 0), rot=(0, 0, math.pi / 2)), "cadRed")
    add_part_feature(doc, m5, "Head_CupMount", make_box(0.28, 0.20, 0.28, pos=(offset_x, 0, 0)), "cadRed")
    add_part_feature(doc, m5, "Sensor_ps1_LED", make_sphere(0.05, pos=(offset_x, 0.14, 0)), "ledBlue")
    add_part_feature(doc, m5, "Head_AirHose", make_cyl(0.03, 0.03, 0.55, pos=(offset_x, 0.36, 0)), "clearTube")

    # M6: Suction Cup Drop Assembly (child of M5 at (offset_x, -0.10, 0))
    m6 = make_group(doc, m5, "M6_SuctionCup", Placement(p3(offset_x, -0.10, 0), Rotation()))
    add_part_feature(doc, m6, "Cup_DropRod", make_cyl(0.038, 0.038, 0.36, pos=(0, -0.18, 0)), "chrome")
    add_part_feature(doc, m6, "Cup_RubberCone", make_cyl(0.055, 0.15, 0.12, pos=(0, -0.40, 0)), "rubber")
    return m4, m5, m6


def make_workpiece_solid():
    """
    Revolved watertight hollow cylindrical cup solid (09 Workpiece):
      Outer radius: 27.0 mm (Dia 54 mm)
      Inner cavity radius: 19.44 mm (Dia 38.88 mm)
      Height: 44.0 mm (-22 .. +22 mm)
      Bottom thickness: 8.0 mm
      Chamfers: 1.5 mm
    """
    r_out = PART_RADIUS * SCALE          # 27.0
    r_in = PART_RADIUS * 0.72 * SCALE    # 19.44
    h_half = PART_HEIGHT * 0.5 * SCALE   # 22.0
    bot_t = 0.08 * SCALE                 # 8.0
    ch = 0.015 * SCALE                   # 1.5

    # Closed profile in XZ plane (X >= 0), revolved 360 deg around +Z
    pts = [
        Vector(0.0, 0.0, -h_half),
        Vector(r_out - ch, 0.0, -h_half),
        Vector(r_out, 0.0, -h_half + ch),
        Vector(r_out, 0.0, h_half - ch),
        Vector(r_out - ch, 0.0, h_half),
        Vector(r_in + ch, 0.0, h_half),
        Vector(r_in, 0.0, h_half - ch),
        Vector(r_in, 0.0, -h_half + bot_t),
        Vector(0.0, 0.0, -h_half + bot_t),
        Vector(0.0, 0.0, -h_half),
    ]
    wire = Part.makePolygon(pts)
    face = Part.Face(wire)
    solid = face.revolve(Vector(0, 0, 0), Vector(0, 0, 1), 360)
    return solid


def build_workpiece(doc, parent, name, color_key, pos_3js):
    grp = make_group(doc, parent, name, Placement(p3(*pos_3js), Rotation()))
    add_part_feature(doc, grp, f"{name}_CupSolid", make_workpiece_solid(), color_key)
    return grp


# ==============================================================================
# 4. Main Build & Export Pipeline
# ==============================================================================
def main():
    try:
        script_dir = os.path.dirname(os.path.abspath(__file__))
    except NameError:
        script_dir = r"d:\Antigravity_Temp\261210_QuestionType2\FreeCAD_Station2"
    out_dir = os.path.join(script_dir, "output")
    step_dir = os.path.join(out_dir, "step")
    stl_dir = os.path.join(out_dir, "stl")
    os.makedirs(step_dir, exist_ok=True)
    os.makedirs(stl_dir, exist_ok=True)

    doc = FreeCAD.newDocument("Station2_DigitalTwin")

    # Root assembly groups
    static_root = make_group(doc, None, "A00_StaticBase")
    moving_root = make_group(doc, None, "A01_MovingActuators")

    # Build Static Modules (01 ~ 10)
    m01 = build_01_baseplate(doc, static_root)
    m02 = build_02_slide_column(doc, static_root)
    m03 = build_03_arm_column(doc, static_root)
    m04 = build_04_feed_station(doc, static_root)
    m05 = build_05_discharge_chute(doc, static_root)
    m06 = build_06_terminal_relay(doc, static_root)
    m07 = build_07_pneumatic_zone(doc, static_root)
    m08 = build_08_cable_ducts(doc, static_root)
    m10 = build_10_tower_and_ems(doc, static_root)

    # Build Moving Kinematic Modules (M1 ~ M7)
    m1, m2, m3a, m3b = build_moving_slide_and_gripper(doc, moving_root)
    m4, m5, m6 = build_moving_rotary_swing_arm(doc, moving_root)
    m7_red = build_workpiece(doc, moving_root, "M7_Workpiece_Red", "redWorkpiece", (STATION_X, PART_CENTER_Y, FEED_Z))

    doc.recompute()

    # 1. Save native FreeCAD 26.3 document
    fcstd_path = os.path.join(out_dir, "Station2_DigitalTwin.FCStd")
    doc.saveAs(fcstd_path)
    print(f"[OK] Saved FreeCAD document: {fcstd_path}")

    # 2. Export Full Assembly (STEP + STL)
    full_step = os.path.join(step_dir, "Station2_FullAssembly.step")
    full_stl = os.path.join(stl_dir, "Station2_FullAssembly.stl")
    Import.export([static_root, moving_root], full_step)
    facets = export_stl_from_objects([static_root, moving_root], full_stl)
    print(f"[OK] Exported Full Assembly -> STEP & STL ({facets} triangles)")

    # 3. Export Combined Static Base (STEP + STL) for 1-click Epson RC+ 7.0 import
    static_step = os.path.join(step_dir, "00_StaticBase.step")
    static_stl = os.path.join(stl_dir, "00_StaticBase.stl")
    Import.export([static_root], static_step)
    facets = export_stl_from_objects([static_root], static_stl)
    print(f"[OK] Exported 00_StaticBase -> STEP & STL ({facets} triangles)")

    # 4. Export Individual Static Modules (STEP)
    static_modules = [
        ("01_Baseplate", m01),
        ("02_SlideColumn", m02),
        ("03_ArmColumn", m03),
        ("04_FeedStation", m04),
        ("05_DischargeChute", m05),
        ("06_TerminalRelay", m06),
        ("07_PneumaticZone", m07),
        ("08_CableDucts", m08),
        ("10_TowerAndEms", m10),
    ]
    for fname, grp in static_modules:
        Import.export([grp], os.path.join(step_dir, f"{fname}.step"))
    print(f"[OK] Exported {len(static_modules)} individual static module STEP files")

    # 5. Export Moving Digital Twin Parts in LOCAL PIVOT-AT-ORIGIN coordinates
    #    Note: For hierarchical parents (M1, M2, M4, M5), export ONLY their own direct
    #    Part::Feature geometry (excluding child App::Part joints) so Epson RC+ / Web3D
    #    can rig each kinematic link independently without duplicating child meshes!
    def export_link_only(grp, link_name):
        own_features = [c for c in grp.Group if c.isDerivedFrom("Part::Feature")]
        tmp_doc = FreeCAD.newDocument(f"tmp_{link_name}")
        tmp_grp = make_group(tmp_doc, None, link_name)
        for feat in own_features:
            f_copy = tmp_doc.addObject("Part::Feature", feat.Name)
            f_copy.Shape = feat.Shape.copy()
            tmp_grp.addObject(f_copy)
        tmp_doc.recompute()
        stp_p = os.path.join(step_dir, f"{link_name}.step")
        stl_p = os.path.join(stl_dir, f"{link_name}.stl")
        Import.export([tmp_grp], stp_p)
        tri = export_stl_from_objects([tmp_grp], stl_p)
        FreeCAD.closeDocument(tmp_doc.Name)
        print(f"[OK] Exported kinematic link {link_name} (local pivot @ origin) -> STEP & STL ({tri} triangles)")

    for grp, lname in [
        (m1, "M1_VerticalSlideCarriage"),
        (m2, "M2_FlipGripperBody"),
        (m3a, "M3a_GripperJawFront"),
        (m3b, "M3b_GripperJawBack"),
        (m4, "M4_RotarySwingArm"),
        (m5, "M5_SuctionHead"),
        (m6, "M6_SuctionCup"),
    ]:
        export_link_only(grp, lname)

    # Workpiece (M7) at local origin (0, 0, 0), upright (cavity facing +Z)
    export_link_only(m7_red, "M7_Workpiece")

    print("=== FreeCAD 26.3 Station 2 Digital Twin Build Complete ===")


if __name__ in ("__main__", "build_station2_freecad"):
    main()
