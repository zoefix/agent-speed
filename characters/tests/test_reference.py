"""Reference player checks on a tiny synthetic rig (no art needed).

  python3 -m unittest characters.tests.test_reference
"""
import math
import unittest

import numpy as np

from characters.reference.motions import Director, Motion, band_of
from characters.reference.physics import Physics
from characters.reference.rig import Rig


def tiny_doc():
    square = [0, 0, 10, 0, 10, 10, 0, 10]
    return {
        "canvas": [100, 100],
        "params": [{"id": "Turn", "min": -1, "max": 1, "default": 0}, {"id": "Lift", "min": 0, "max": 1, "default": 0}],
        "bones": [
            {"name": "root", "parent": None, "pivot": [0, 0]},
            {"name": "arm", "parent": "root", "pivot": [0, 0]},
            {"name": "hand", "parent": "arm", "pivot": [10, 0]},
        ],
        "drivers": [
            {"param": "Turn", "bone": "arm", "channel": "rotate", "keys": [[-1, -90], [1, 90]]},
            {"param": "Lift", "bone": "hand", "channel": "y", "keys": [[0, 0], [1, -5]]},
        ],
        "physics": [],
        "parts": [
            {"name": "a", "tag": "topwear", "order": 0, "vertices": square, "uv": square, "triangles": [0, 1, 2, 0, 2, 3],
             "influences": 2, "bones": [1, 2] * 4, "weights": [1, 0, 0, 1, 0, 1, 1, 0]},
        ],
    }


class RigTests(unittest.TestCase):
    def test_defaults_leave_the_mesh_in_place(self):
        rig = Rig(tiny_doc())
        np.testing.assert_allclose(rig.pose(rig.defaults())[0], rig.parts[0]["vertices"], atol=1e-9)

    def test_rotation_turns_around_the_pivot_clockwise_on_screen(self):
        rig = Rig(tiny_doc())
        verts = rig.pose({"Turn": 1})[0]
        np.testing.assert_allclose(verts[1], [0, 10], atol=1e-9)

    def test_child_bones_inherit_and_weights_blend(self):
        rig = Rig(tiny_doc())
        verts = rig.pose({"Turn": 1, "Lift": 1})[0]
        np.testing.assert_allclose(verts[1], [5, 10], atol=1e-9)
        np.testing.assert_allclose(verts[0], [0, 0], atol=1e-9)

    def test_values_are_clamped_to_the_parameter_range(self):
        rig = Rig(tiny_doc())
        np.testing.assert_allclose(rig.pose({"Turn": 5})[0], rig.pose({"Turn": 1})[0], atol=1e-9)

    def test_parents_must_come_first(self):
        doc = tiny_doc()
        doc["bones"].reverse()
        with self.assertRaises(ValueError):
            Rig(doc)


class VariantTests(unittest.TestCase):
    def test_part_opacity_is_the_product_of_its_drivers(self):
        doc = tiny_doc()
        doc["params"] += [{"id": "Var.a", "min": 0, "max": 1, "default": 0}, {"id": "Var.b", "min": 0, "max": 1, "default": 0}]
        doc["partDrivers"] = [{"param": "Var.a", "part": "a", "keys": [[0, 1], [1, 0]]},
                              {"param": "Var.b", "part": "a", "keys": [[0, 1], [1, 0]]}]
        rig = Rig(doc)
        self.assertAlmostEqual(rig.opacities({})[0], 1.0)
        self.assertAlmostEqual(rig.opacities({"Var.a": 0.5, "Var.b": 0.5})[0], 0.25)

    def test_arm_weights_follow_the_nearest_segment_even_when_folded(self):
        from characters.rig.skeleton import arm_from_joints, arm_weights
        arm = arm_from_joints({"shoulder": (0, 0), "elbow": (10, 100), "wrist": (40, 10)})
        chest, upper, fore = arm_weights(np.array([[1.0, 2.0], [6.0, 60.0], [38.0, 20.0], [50.0, -20.0]]), arm)
        np.testing.assert_allclose(chest + upper + fore, 1, atol=1e-9)
        self.assertGreater(chest[0], 0.9)
        self.assertGreater(upper[1], 0.9)
        self.assertGreater(fore[2], 0.9)
        self.assertGreater(fore[3], 0.9)

    def test_face_variants_split_eyes_from_mouth(self):
        from characters.rig.layers import Layer
        from characters.rig.params import variant_controls
        from characters.rig.variants import Variant
        parts = [Layer("eyelash.left@smile", "eyelash", None, "left"), Layer("mouth@smile", "mouth", None)]
        v = Variant("smile", "face", None, parts, ["eyelash.left", "mouth"])
        params, _, part_drivers, meta = variant_controls([v], {"eyelash.left", "mouth", "eyelash.left@smile", "mouth@smile"})
        by_part = {d["part"]: d["param"] for d in part_drivers}
        self.assertEqual(by_part["mouth@smile"], "Mouth.smile")
        self.assertEqual(by_part["mouth"], "Mouth.smile")
        self.assertEqual(by_part["eyelash.left"], "Var.smile")
        self.assertTrue(meta[0]["eyesClosed"])
        self.assertEqual({p["id"] for p in params}, {"Var.smile", "Mouth.smile"})

    def test_arm_swap_stays_nearly_opaque(self):
        from characters.rig.layers import Layer
        from characters.rig.params import variant_controls
        from characters.rig.variants import Variant
        v = Variant("wave", "arm", "right", [Layer("handwear.right@wave", "handwear", None, "right")],
                    ["handwear.right"])
        _, _, part_drivers, _ = variant_controls([v], {"handwear.right", "handwear.right@wave"})
        keys = {d["part"]: np.array(d["keys"], float) for d in part_drivers}
        for t in np.linspace(0, 1, 41):
            new = np.interp(t, keys["handwear.right@wave"][:, 0], keys["handwear.right@wave"][:, 1])
            old = np.interp(t, keys["handwear.right"][:, 0], keys["handwear.right"][:, 1])
            self.assertGreaterEqual(1 - (1 - new) * (1 - old), 0.95)

    def test_an_approach_hint_scales_the_turn_a_gesture_settles_in_by_but_not_its_lead(self):
        from characters.rig.layers import Layer
        from characters.rig.params import variant_controls
        from characters.rig.variants import Variant

        def arm(vid):
            return Variant(vid, "arm", "right", [Layer(f"handwear.right@{vid}", "handwear", None, "right")],
                           ["handwear.right"], lead_deg=20.0, approach_deg=-30.0, approach_fore_deg=12.0)
        _, _, _, meta = variant_controls([arm("fist"), arm("wave")], set(), approach={"fist": 0, "*": 0.5})
        fist, wave = meta
        self.assertEqual(set(fist["approach"].values()), {0.0})
        full = variant_controls([arm("wave")], set())[3][0]["approach"]["Arm.right@wave"]
        self.assertAlmostEqual(wave["approach"]["Arm.right@wave"], full / 2, delta=0.001)
        self.assertEqual(fist["lead"], wave["lead"])

    def test_a_swing_key_naming_a_gestures_arm_scales_its_turns_and_nothing_else(self):
        from characters.rig.layers import Layer
        from characters.rig.params import variant_controls
        from characters.rig.variants import Variant

        def arm(vid):
            return Variant(vid, "arm", "right", [Layer(f"handwear.right@{vid}", "handwear", None, "right")],
                           ["handwear.right"], approach_deg=-30.0, approach_fore_deg=12.0)

        def turns(swing):
            _, drivers, _, meta = variant_controls([arm("fist"), arm("wave")], set(), swing=swing)
            return {d["param"]: d["keys"][-1][1] for d in drivers}, meta

        full, meta = turns(None)
        damped, damped_meta = turns({"Forearm.right@wave": 0.3, "Forearm.right": 0.5, "Arm.right": 0.5})
        self.assertAlmostEqual(damped["Forearm.right@wave"], 0.3 * full["Forearm.right@wave"])
        for pid in ("Arm.right@wave", "Arm.right@fist", "Forearm.right@fist"):
            self.assertEqual(damped[pid], full[pid])
        self.assertEqual(damped_meta, meta)

    def test_old_and_new_arm_meet_halfway_with_the_old_turning_at_most_30_degrees(self):
        from characters.rig.variants import _meet
        for gap in (10.0, -40.0, 100.0):
            lead, approach = _meet(gap, 90, 90)
            self.assertAlmostEqual(gap + lead - approach, 0.0)
            self.assertLessEqual(abs(lead), 30)
            self.assertLessEqual(abs(approach), 90)
        self.assertEqual(_meet(-40.0, 90, 90), (20.0, -20.0))
        self.assertEqual(_meet(100.0, 90, 90), (-30.0, 70.0))
        self.assertEqual(_meet(170.0, 90, 90), (-30.0, 90.0))
        self.assertEqual(_meet(200.0, 60, 60), (-30.0, 60.0))


class FillHiddenTests(unittest.TestCase):
    def scene(self):
        from characters.rig.layers import Layer
        h = w = 40

        def layer(name, tag, color, box):
            rgba = np.zeros((h, w, 4), np.float32)
            x0, y0, x1, y1 = box
            rgba[y0:y1, x0:x1, :3] = color
            rgba[y0:y1, x0:x1, 3] = 1
            return Layer(name, tag, rgba)

        body = layer("topwear", "topwear", (0.2, 0.2, 0.2), (5, 5, 35, 35))
        arm = layer("handwear.right", "handwear", (0.9, 0.1, 0.1), (20, 10, 30, 30))
        owner = np.full((h, w), -1, np.int32)
        owner[2:38, 2:38] = 0
        backdrop = {"names": ["topwear"], "tags": ["topwear"], "owner": owner,
                    "rgb": np.full((h, w, 3), 0.6, np.float32), "coverage": (owner >= 0).astype(np.float32),
                    "hidden": np.zeros((h, w), np.float32)}
        return [body, arm], backdrop

    def test_fill_repaints_only_what_the_arm_covers(self):
        from characters.rig.layers import composite, fill_hidden
        parts, backdrop = self.scene()
        before = composite(parts)
        filled, left = fill_hidden(parts, [backdrop], guard=0)
        np.testing.assert_allclose(composite(parts), before)
        self.assertEqual((filled, left), (200, 0))
        np.testing.assert_allclose(parts[0].rgba[20, 25, :3], 0.6)
        np.testing.assert_allclose(parts[0].rgba[20, 10, :3], 0.2)

    def test_patch_weights_follow_the_owner_layer(self):
        from characters.rig.skeleton import weights_by_owner
        tags = np.full((40, 40), "topwear", object)
        tags[:, 20:] = "face"
        lm = {"face": (0, 0, 10, 10), "chin": 10, "waist": (20, 30), "hem": 40}
        influences = dict(weights_by_owner(np.array([[5.0, 5.0], [30.0, 5.0]]), tags.astype(str), lm))
        np.testing.assert_allclose(influences["chest"], [1, 0])
        np.testing.assert_allclose(influences["face"], [0, 1])


class PhysicsTests(unittest.TestCase):
    def spec(self, wind=1.0):
        return {"name": "hair", "anchor": [0, 0], "segments": [100, 100], "inputs": [{"param": "Sway", "x": 50}],
                "outputs": [{"param": "H1", "segment": 0, "degrees": 10}, {"param": "H2", "segment": 1, "degrees": 10}],
                "stiffness": 30, "damping": 6, "wind": wind}

    def test_still_air_settles_straight_down(self):
        p = Physics([self.spec()], wind_sign=1.0)
        p.reset({})
        for _ in range(240):
            out = p.step(1 / 60, {})
        self.assertAlmostEqual(out["H1"], 0, places=4)

    def test_wind_streams_downwind_and_stays_bounded(self):
        p = Physics([self.spec()], wind_sign=1.0)
        p.reset({})
        for _ in range(300):
            out = p.step(1 / 60, {"Wind": 1})
        self.assertGreater(out["H1"], 0.2)
        self.assertLess(abs(out["H2"]), 1)

    def test_moving_the_anchor_makes_the_hair_lag(self):
        p = Physics([self.spec(wind=0)], wind_sign=1.0)
        p.reset({})
        out = p.step(1 / 60, {"Sway": 1})
        self.assertLess(out["H1"], 0)


class MotionTests(unittest.TestCase):
    def test_motion_curves_ease_between_keys_and_loop(self):
        m = Motion("m", 2.0, {"Turn": [(0, 0), (1, 1), (2, 0)]}, loop=True)
        self.assertAlmostEqual(m.sample(0.5)["Turn"], 0.5)
        self.assertAlmostEqual(m.sample(2.5)["Turn"], 0.5)

    def test_curves_keep_holds_flat_and_never_overshoot(self):
        from characters.reference.motions import Curve
        c = Curve([(0, 0), (1, 1), (2, 1), (3, 0.2), (4, 0.6)])
        xs = np.linspace(0, 4, 401)
        ys = np.array([c(x) for x in xs])
        np.testing.assert_allclose(ys[(xs >= 1) & (xs <= 2)], 1.0, atol=1e-9)
        self.assertLessEqual(ys.max(), 1.0 + 1e-9)
        self.assertGreaterEqual(ys.min(), -1e-9)
        self.assertTrue(np.all(np.diff(ys[(xs >= 2) & (xs <= 3)]) <= 1e-12))

    def test_springs_overshoot_then_settle_and_snap_in_place(self):
        from characters.reference.motions import SecondOrder
        s = SecondOrder(2.6, 0.55, 0.0)
        ys = [s.update(1 / 60, 1.0) for _ in range(240)]
        self.assertGreater(max(ys), 1.02)
        self.assertAlmostEqual(ys[-1], 1.0, places=3)
        s.snap(0.3)
        self.assertAlmostEqual(s.update(1 / 60, 0.3), 0.3)

    def test_moves_start_and_end_at_rest(self):
        from characters.reference.motions import MOVES
        for name, build in MOVES.items():
            m = build("right", "left")
            for pid, v in m.sample(0.0).items():
                self.assertAlmostEqual(v, 0.0, msg=f"{name} {pid} start")
            for pid, v in m.sample(m.duration).items():
                if pid != "Spin":
                    self.assertAlmostEqual(v, 0.0, msg=f"{name} {pid} end")

    def test_bands_follow_the_levels(self):
        self.assertEqual([band_of(n) for n in (0, 1, 5, 9, 12, 13)],
                         ["idle", "cruise", "boost", "overdrive", "redline", "redline"])

    def test_director_keeps_a_full_body_rig_in_range_and_near_its_spot(self):
        params = {}
        for pid in ("AngleX", "AngleY", "AngleZ", "BodyAngleZ", "BodySway", "EyeBallX", "EyeBallY", "PosX", "PosY",
                    "Squash", "Lean", "Hip", "Arm.left", "Arm.right", "Forearm.left", "Forearm.right",
                    "Shoulder.left", "Shoulder.right"):
            params[pid] = {"id": pid, "min": -1, "max": 1, "default": 0}
        for pid in ("Breath", "Wind", "Spin", "SkirtFlare", "FootLift", "FootPoint"):
            params[pid] = {"id": pid, "min": 0, "max": 1, "default": 0}
        d = Director(params, arm_out="right", arm_book="left", orb=-1.0)
        played = set()
        for n in range(60 * 150):
            d.set_level(min(13, (n // 600) % 15))
            values = d.update(1 / 60)
            played.add(d.last_gesture)
            self.assertTrue(all(math.isfinite(v) for v in values.values()))
            self.assertLessEqual(abs(values["PosX"]), 1.2)
            self.assertGreaterEqual(d.stage_x, -1e-9)
        self.assertTrue({"hop", "spin", "step", "sway"} & played)

    def test_director_output_stays_inside_parameter_ranges(self):
        rig = Rig(tiny_doc())
        params = dict(rig.params)
        for pid in ("AngleX", "AngleY", "AngleZ", "EyeBallX", "EyeBallY", "BodySway", "Arm.right", "Forearm.right",
                    "Arm.left", "Forearm.left", "BodyAngleZ"):
            params[pid] = {"id": pid, "min": -1, "max": 1, "default": 0}
        for pid in ("Breath", "Wind"):
            params[pid] = {"id": pid, "min": 0, "max": 1, "default": 0}
        for pid in ("EyeOpen.left", "EyeOpen.right"):
            params[pid] = {"id": pid, "min": 0, "max": 1, "default": 1}
        d = Director(params, arm_out="right", arm_book="left")
        for n in range(60 * 30):
            d.set_level(min(13, n // 120))
            values = d.update(1 / 60)
            self.assertTrue(all(math.isfinite(v) for v in values.values()))
            self.assertTrue(0 <= values["Wind"] <= 1)
            self.assertTrue(0 <= values["EyeOpen.left"] <= 1)


if __name__ == "__main__":
    unittest.main()


class HandTests(unittest.TestCase):
    def hand(self):
        from characters.rig import hands
        pts = [(50, 100)]
        for i, x in enumerate((30, 40, 50, 60, 70)):
            pts += [(x, 90 - 10 * k) for k in range(4)]
        return dict(hands.landmarks(np.array(pts, float), (50, 160)), side="right")

    def test_hand_weights_sum_to_one_and_follow_the_forearm_at_the_cut(self):
        from characters.rig import hands
        h = self.hand()
        verts = np.array([[50.0, 104.0], [50.0, 60.0], [70.0, 62.0]])
        influences = dict(hands.weights(verts, h))
        total = sum(influences.values())
        np.testing.assert_allclose(total, 1, atol=1e-9)
        self.assertGreater(influences["forearm.right"][0], 0.9)
        self.assertGreater(influences["finger.right.2.1"][1] + influences["finger.right.2.2"][1], 0.6)

    def test_split_moves_the_hand_out_of_the_arm_layer(self):
        from characters.rig import hands
        from characters.rig.layers import Layer
        h = self.hand()
        rgba = np.zeros((200, 200, 4), np.float32)
        rgba[40:180, 25:75] = (1, 1, 1, 1)
        arm, part = hands.split(Layer("handwear.right", "handwear", rgba, "right"), h)
        self.assertEqual(arm.alpha[60, 50], 0)
        self.assertEqual(part.alpha[60, 50], 1)
        self.assertEqual(arm.alpha[170, 50], 1)
        self.assertEqual(part.alpha[170, 50], 0)

    def test_a_thin_crease_and_a_white_pinhole_go_with_the_hand(self):
        from characters.rig import hands
        from characters.rig.layers import Layer
        h = self.hand()
        rgba = np.zeros((200, 200, 4), np.float32)
        rgba[40:180, 25:75] = (0.9, 0.7, 0.6, 1)
        reference = np.ones((200, 200, 3), np.float32)
        reference[40:180, 25:75] = (0.9, 0.7, 0.6)
        reference[70:72, 60:75] = (0.8, 0.65, 0.6)
        mask = np.zeros((200, 200), bool)
        mask[45:100, 25:75] = True
        mask[70:72, 60:75] = False
        rgba[60:63, 40:43, 3] = 0
        reference[60:63, 40:43] = 1
        mask[60:63, 40:43] = False
        arm, part = hands.split(Layer("handwear.right", "handwear", rgba, "right"), h, mask, reference)
        self.assertEqual(part.alpha[71, 68], 1)
        self.assertEqual(part.alpha[61, 41], 1)
        np.testing.assert_allclose(part.rgba[61, 41, :3], 1)

    def test_finger_curl_turns_toward_the_palm(self):
        from characters.rig.params import hand_drivers
        h = self.hand()
        drivers = hand_drivers("right", h)
        curl = [d for d in drivers if d["param"] == "Finger.right.2" and d["channel"] == "rotate"]
        self.assertEqual(len(curl), 3)
        self.assertTrue(all(d["keys"][-1][1] != 0 for d in curl))


class StageTests(unittest.TestCase):
    def test_a_jump_with_tucked_legs_keeps_its_size_by_the_middle_ratio(self):
        from characters.reference.stage import pose_scale
        self.assertAlmostEqual(pose_scale((70, 28, 50), (40, 28, 48)), 50 / 48)
        self.assertAlmostEqual(pose_scale((70, 28, None), (40, 28, None)), 70 / 40)

    def test_odometer_holds_its_value_between_samples(self):
        from characters.reference.hud import Odometer
        odo = Odometer()
        seen = set()
        for k in range(60):
            seen.add(odo.update(1 / 60, 100 + k))
        self.assertLessEqual(len(seen), 10)

    def test_switch_swaps_only_when_edge_on(self):
        import math as m
        from characters.reference.stage import Switch
        s = Switch()
        s.request("next")
        swapped_at = None
        for k in range(60):
            values = {}
            out = s.update(1 / 60, values)
            if out is not None:
                swapped_at = values["Spin"]
            if k > 40:
                self.assertEqual(values.get("Spin", 0.0), 0.0)
        self.assertIsNotNone(swapped_at)
        self.assertLess(abs(m.cos(2 * m.pi * swapped_at)), 0.2)


class OrbitTests(unittest.TestCase):
    def test_kepler_orbit_moves_faster_near_the_center(self):
        from characters.reference.orbits import eccentric_anomaly
        e = 0.4

        def plane(mean):
            E = eccentric_anomaly(mean, e)
            return np.array([math.cos(E) - e, math.sqrt(1 - e * e) * math.sin(E)])

        near = np.linalg.norm(plane(0.01) - plane(0.0))
        far = np.linalg.norm(plane(math.pi + 0.01) - plane(math.pi))
        self.assertAlmostEqual(near / far, (1 + e) / (1 - e), places=2)
        for mean in (0.3, 2.0, 5.5):
            E = eccentric_anomaly(mean, e)
            self.assertAlmostEqual(E - e * math.sin(E), mean, places=9)

    def test_orbit_passes_in_front_and_behind(self):
        from characters.reference.orbits import Orbit
        o = Orbit(100.0, 0.2, 10.0, 0.0, 0.0, 0.0)
        depths = [o.at(t / 10, 0, 0)[2] for t in range(100)]
        self.assertLess(min(depths), -0.8)
        self.assertGreater(max(depths), 0.8)


class FixtureTests(unittest.TestCase):
    def test_shared_fixtures_match_the_reference_player(self):
        from characters.tests.make_fixtures import main
        self.assertEqual(main(["--check"]), 0, "run python3 -m characters.tests.make_fixtures")


def body_params(*extra):
    params = {}
    for pid in ("AngleX", "AngleY", "AngleZ", "BodyAngleZ", "BodySway", "EyeBallX", "EyeBallY", "PosX", "PosY",
                "Squash", "Lean", "Hip", "Arm.left", "Arm.right", "Forearm.left", "Forearm.right", "Shoulder.left",
                "Shoulder.right") + extra:
        params[pid] = {"id": pid, "min": -1, "max": 1, "default": 0}
    for pid in ("Breath", "Wind", "Spin", "SkirtFlare", "FootLift", "FootPoint"):
        params[pid] = {"id": pid, "min": 0, "max": 1, "default": 0}
    return params


class ProfileTests(unittest.TestCase):
    def play(self, profile, seconds=150, extra=()):
        d = Director(body_params(*extra), arm_out="right", arm_book="left", orb=-1.0, profile=profile)
        played, frames = set(), []
        for n in range(60 * seconds):
            d.set_level(min(13, (n // 600) % 15))
            frames.append(d.update(1 / 60))
            played.add(d.last_gesture)
        return played, frames

    def test_both_hands_grip_an_object_held_up_and_the_arms_keep_their_pose(self):
        fingers = tuple(f"Finger.{side}.{i}" for side in ("left", "right") for i in range(5))
        d = Director(body_params(*fingers), arm_out="right", arm_book="left", orb=-1.0,
                     profile={"poseHands": {"idle": "grip"}})
        played = set()
        for n in range(60 * 20):
            d.set_level(0)
            values = d.update(1 / 60)
            for side in ("left", "right"):
                self.assertEqual(values[f"Arm.{side}"], 0.0)
            played |= {h.action.name for h in d.hands if h.action is not None}
        self.assertEqual(played, {"grip"})

    def test_the_head_keeps_still_while_a_flute_is_at_the_lips(self):
        fingers = tuple(f"Finger.{side}.{i}" for side in ("left", "right") for i in range(5))
        _, frames = self.play({"poseHands": {"idle": "flute"}}, seconds=20, extra=fingers)
        moved = max(abs(f.get(pid, 0.0)) for f in frames[:600] for pid in ("AngleX", "AngleY", "AngleZ"))
        self.assertLess(moved, 1e-9)
        _, frames = self.play({}, seconds=20, extra=fingers)
        self.assertGreater(max(abs(f.get("AngleX", 0.0)) for f in frames[:600]), 0.01)

    def test_without_a_profile_the_pools_are_claudes(self):
        from characters.reference.motions.director import POOLS
        from characters.reference.motions.profile import MotionProfile
        for band, base in POOLS.items():
            self.assertEqual(MotionProfile().pool(base, band), list(base))
            self.assertEqual(MotionProfile({}).pool(base, band), list(base))

    def test_signature_actions_weigh_three_times_inside_their_bands(self):
        from characters.reference.motions.director import POOLS
        from characters.reference.motions.profile import MotionProfile
        p = MotionProfile({"signature": ["tailswish", "yawn", "spin", "nonsense"], "exclude": ["run"]})
        self.assertEqual(p.pool(POOLS["redline"], "redline").count("tailswish"), 3)
        self.assertEqual(p.pool(POOLS["redline"], "redline").count("spin"), 3)
        self.assertNotIn("yawn", p.pool(POOLS["redline"], "redline"))
        self.assertEqual(p.pool(POOLS["idle"], "idle").count("yawn"), 3)
        self.assertNotIn("run", p.pool(POOLS["overdrive"], "overdrive"))
        self.assertEqual(p.signature, ["tailswish", "yawn", "spin"])

    def test_numbers_are_clamped(self):
        from characters.reference.motions.profile import MotionProfile
        p = MotionProfile({"tempo": 0, "gap": -3, "energy": 99, "sway": "fast", "bounce": float("nan")})
        self.assertEqual((p.tempo, p.gap, p.energy, p.sway, p.bounce), (0.25, 0.25, 4.0, 1.0, 1.0))

    def test_a_seated_character_keeps_her_seat(self):
        from characters.reference.motions.profile import SEATED_FREEZE, SEATED_SKIP
        played, frames = self.play({"seated": True, "signature": ["spin", "nod", "hop"]})
        self.assertFalse(played & SEATED_SKIP)
        self.assertIn("nod", played)
        for values in frames:
            for pid in SEATED_FREEZE:
                if pid in values:
                    self.assertEqual(values[pid], 0.0, pid)

    def test_a_silent_character_never_hums_or_giggles(self):
        played, _ = self.play({"talk": False, "signature": ["hum", "giggle", "nod"]})
        self.assertFalse(played & {"hum", "giggle"})
        self.assertIn("nod", played)

    def test_tail_wings_and_ears_move_and_stay_in_range(self):
        extra = ("TailSwish", "WingFlap", "EarTwitch.left", "EarTwitch.right")
        played, frames = self.play({"signature": ["tailswish", "wingflap", "eartwitch", "pounce", "floatbob"]},
                                   extra=extra)
        self.assertTrue({"tailswish", "wingflap", "eartwitch"} & played)
        for pid in extra:
            series = [v.get(pid, 0.0) for v in frames]
            self.assertGreater(max(series) - min(series), 0.05, pid)
            # Only the springs' follow-through may pass the range a little; the rig clamps it.
            self.assertTrue(all(abs(v) <= 1.1 and math.isfinite(v) for v in series), pid)

    def test_a_slower_tempo_slows_the_beat(self):
        from characters.reference.motions.rhythm import Beat
        slow, fast = Beat(0.5), Beat(1.0)
        for _ in range(600):
            slow.update(1 / 60, "boost")
            fast.update(1 / 60, "boost")
        self.assertAlmostEqual(slow.bpm / fast.bpm, 0.5, places=6)


class StretchTests(unittest.TestCase):
    """Squash stretches (+) or squashes (-) her whole figure over the feet, face included: past HELD either way it
    reads as the art drawn out or pressed flat, so only an instant of a take-off or a landing goes there, and the
    crouch before a leap no longer than CROUCH (spec/CHARACTERS.md, Motion)."""

    HELD, BRIEF, CROUCH = 0.2, 0.25, 0.5

    def longest(self, series, dt, sign=1.0):
        run = longest = 0.0
        for v in series:
            run = run + dt if sign * v > self.HELD + 1e-9 else 0.0
            longest = max(longest, run)
        return longest

    def assert_in_shape(self, series, dt):
        self.assertLess(self.longest(series, dt), self.BRIEF)
        self.assertLess(self.longest(series, dt, -1.0), self.CROUCH)

    def test_no_action_holds_her_drawn_out(self):
        from characters.reference.motions.gestures import face_gesture, head_gesture
        from characters.reference.motions.moves import PROFILE_MOVES, peek, pounce, sidestep
        from characters.reference.motions import FACE_GESTURES, HEAD_GESTURES, MOVES
        from characters.reference.stage import Switch
        actions = {name: build("right", "left") for name, build in MOVES.items()}
        actions.update({name: make("right", "left") for name, (make, _) in PROFILE_MOVES.items()})
        actions.update({name: head_gesture(name) for name in HEAD_GESTURES})
        actions.update({name: face_gesture(name) for name in FACE_GESTURES})
        actions.update({"step": sidestep("right", "left", 0.5), "peek": peek("right", "left", 1.0),
                        "pounce": pounce("right", "left", 1.0)})
        dt = 1 / 240
        for name, m in actions.items():
            with self.subTest(name):
                self.assert_in_shape([m.sample(n * dt).get("Squash", 0.0) for n in range(int(m.duration / dt) + 1)],
                                     dt)
        hop = Switch().hop
        self.assert_in_shape([hop(n * dt) for n in range(int(0.52 / dt) + 1)], dt)

    def test_she_is_never_held_drawn_out_in_any_band(self):
        profile = {"signature": ["stretch", "yawn", "tiptoe", "curtsy", "hop", "pounce"], "bounce": 1.4}
        d = Director(body_params(), arm_out="right", arm_book="left", orb=-1.0, profile=profile)
        played, squash = set(), []
        dt = 1 / 60
        for n in range(int(240 / dt)):
            d.set_level([0, 0, 2, 6, 10, 13, 3, 0][(n * 8) // int(240 / dt)])
            squash.append(d.update(dt)["Squash"])
            played.add(d.last_gesture)
        self.assertTrue({"stretch", "yawn", "tiptoe", "curtsy"} <= played, played)
        self.assert_in_shape(squash, dt)


class AppendageTests(unittest.TestCase):
    def scene(self):
        from characters.rig.layers import Layer
        h = w = 200
        ref = np.ones((h, w, 3), np.float32)

        def layer(name, x0, y0, x1, y1, shade):
            rgba = np.zeros((h, w, 4), np.float32)
            rgba[y0:y1, x0:x1] = (shade, shade, shade, 1.0)
            ref[y0:y1, x0:x1] = shade
            return Layer(name, name, rgba)

        parts = [layer("topwear", 80, 60, 120, 160, 0.5), layer("face", 85, 20, 115, 55, 0.8)]
        ref[120:135, 120:175] = 0.2
        return parts, ref

    def test_art_no_layer_covers_becomes_the_tail(self):
        from characters.rig.appendages import recover_missing
        parts, ref = self.scene()
        self.assertEqual(recover_missing(parts, ref, {"tail": True}), ["tail"])
        tail = next(p for p in parts if p.tag == "tail")
        self.assertGreater(tail.alpha[127, 150], 0.99)
        self.assertEqual(tail.alpha[127, 190], 0.0)
        self.assertLess(parts.index(tail), [p.tag for p in parts].index("topwear"))
        parts, ref = self.scene()
        self.assertEqual(recover_missing(parts, ref, {}), ["extra"])
        parts, ref = self.scene()
        figure = np.ones(ref.shape[:2], np.float32)
        figure[120:135, 120:175] = 0.05
        self.assertEqual(recover_missing(parts, ref, {"tail": True}, figure=figure), [])
        parts, ref = self.scene()
        ref[120:135, 120:175] = (0.9, 0.3, 0.6)
        self.assertEqual(recover_missing(parts, ref, {"tail": True}, figure=figure), ["tail"])

    def test_light_art_recovered_beside_a_soft_edged_layer_leaves_no_seam(self):
        from characters.rig.appendages import recover_missing
        from characters.rig.layers import Layer, coverage
        ref = np.ones((200, 200, 3), np.float32)
        ref[20:110, 60:140] = (0.95, 0.9, 0.85)
        ref[90:190, 30:170] = (0.9, 0.85, 0.8)
        hair = np.zeros((200, 200, 4), np.float32)
        hair[90:190, 30:170] = (0.9, 0.85, 0.8, 1.0)
        hair[90, 30:170, 3] = 0.4
        hair[91, 30:170, 3] = 0.7
        face = np.zeros((200, 200, 4), np.float32)
        face[120:180, 70:130] = (0.95, 0.85, 0.8, 1.0)
        parts = [Layer("front hair", "front hair", hair), Layer("face", "face", face)]
        self.assertEqual(len(recover_missing(parts, ref, {})), 1)
        self.assertGreater(float(coverage(parts)[90, 100]), 0.99)
        self.assertGreater(float(coverage(parts)[88, 100]), 0.99)
        self.assertLess(float(coverage(parts)[20, 60]), 0.99)

    def test_the_rest_check_leaves_out_the_floor_shadow_and_still_counts_a_part_left_out(self):
        from characters.rig.appendages import floor_shadow
        from characters.rig.checks import rest_metrics, rest_problems
        from characters.rig.layers import composite
        parts, ref = self.scene()
        figure = np.ones(ref.shape[:2], np.float32)
        figure[120:135, 120:175] = 0.05
        frame = composite(parts)
        self.assertEqual(len(rest_problems(rest_metrics(frame, ref))), 2)
        shadow = floor_shadow(parts, ref, figure)
        self.assertTrue(shadow[120:135, 120:175].all())
        self.assertFalse(shadow[60:160, 80:120].any())
        self.assertEqual(rest_problems(rest_metrics(frame, ref, shadow)), [])
        self.assertFalse(floor_shadow(parts, ref, np.ones(ref.shape[:2], np.float32)).any())
        ref[120:135, 120:175] = (0.9, 0.3, 0.6)
        self.assertFalse(floor_shadow(parts, ref, figure).any())
        self.assertIsNone(floor_shadow(parts, ref, None))

    def test_shoes_the_split_left_out_become_footwear(self):
        from characters.rig.appendages import recover_missing
        from characters.rig.layers import Layer
        ref = np.ones((200, 200, 3), np.float32)
        ref[20:50, 85:115] = 0.8
        ref[60:170, 90:110] = 0.6
        ref[170:190, 85:115] = 0.2
        def layer(name, y0, y1, x0, x1):
            rgba = np.zeros((200, 200, 4), np.float32)
            rgba[y0:y1, x0:x1] = (0.5, 0.5, 0.5, 1.0)
            return Layer(name, name, rgba)
        parts = [layer("legwear", 60, 170, 90, 110), layer("face", 20, 50, 85, 115)]
        self.assertEqual(recover_missing(parts, ref, {"tail": True}), ["footwear"])

    def boots_scene(self):
        from characters.rig.layers import Layer
        ref = np.ones((200, 200, 3), np.float32)
        ref[20:50, 85:115] = 0.8
        ref[60:160, 60:140] = 0.5
        ref[162:190, 72:92] = 0.85
        ref[162:190, 108:128] = 0.85
        ref[100:130, 150:170] = 0.3
        def layer(name, y0, y1, x0, x1):
            rgba = np.zeros((200, 200, 4), np.float32)
            rgba[y0:y1, x0:x1] = (0.5, 0.5, 0.5, 1.0)
            return Layer(name, name, rgba)
        return ref, [layer("bottomwear", 60, 160, 60, 140), layer("face", 20, 50, 85, 115)]

    def test_boots_below_a_long_skirt_become_one_footwear_layer(self):
        from characters.rig.appendages import recover_missing
        ref, parts = self.boots_scene()
        self.assertEqual(sorted(recover_missing(parts, ref, {})), ["extra", "footwear", "footwear+"])
        boots = [p for p in parts if p.tag == "footwear"]
        self.assertEqual(len(boots), 1)
        self.assertEqual(boots[0].alpha[176, 82], 1.0)
        self.assertEqual(boots[0].alpha[176, 118], 1.0)
        self.assertEqual(boots[0].alpha[115, 160], 0.0)
        self.assertLess(parts.index(boots[0]), [p.tag for p in parts].index("bottomwear"))

    def test_recovery_runs_without_a_hint(self):
        from characters.rig.appendages import recover
        ref, parts = self.boots_scene()
        report = recover(parts, ref, {})
        self.assertIn("footwear", report[0])
        self.assertTrue(any(p.tag == "footwear" for p in parts))

    def test_a_calf_above_a_kicked_up_slipper_joins_the_leg(self):
        from characters.rig.appendages import recover_missing
        from characters.rig.layers import Layer
        ref = np.ones((300, 300, 3), np.float32)
        ref[20:50, 135:165] = 0.8
        ref[120:150, 150:190] = 0.6
        ref[150:200, 140:200] = 0.3
        ref[60:105, 30:260] = 0.5
        def layer(name, *boxes):
            rgba = np.zeros((300, 300, 4), np.float32)
            for y0, y1, x0, x1 in boxes:
                rgba[y0:y1, x0:x1] = (0.5, 0.5, 0.5, 1.0)
            return Layer(name, name, rgba)
        parts = [layer("footwear", (150, 200, 140, 200)), layer("face", (20, 50, 135, 165))]
        self.assertEqual(sorted(recover_missing(parts, ref, {})), ["extra", "legwear"])

    def test_the_tail_chain_runs_from_the_body_to_the_tip(self):
        from characters.rig.appendages import recover_missing, tail_landmarks, tail_weights
        parts, ref = self.scene()
        recover_missing(parts, ref, {"tail": True})
        tail = next(p for p in parts if p.tag == "tail")
        lm = tail_landmarks(tail, parts, (100, 110))
        self.assertLess(abs(lm["root"][0] - 120), 4)
        xs = [p[0] for p in lm["pivots"]]
        self.assertEqual(xs, sorted(xs))
        self.assertGreater(lm["length"], 45)
        vertices = np.array([lm["root"], [140, 127], [160, 127], [176, 127]], np.float64)
        weights = dict(tail_weights(vertices, lm))
        np.testing.assert_allclose(sum(weights.values()), 1.0, atol=1e-9)
        self.assertGreater(weights["lower"][0], 0.99)
        self.assertGreater(weights["tail3"][-1], 0.9)

    def test_wings_turn_about_their_roots_beside_the_spine(self):
        from characters.rig.appendages import wing_landmarks, wing_weights
        from characters.rig.layers import Layer
        rgba = np.zeros((200, 200, 4), np.float32)
        rgba[60:120, 30:95, 3] = 1
        rgba[60:120, 105:170, 3] = 1
        lm = wing_landmarks([Layer("wings", "wings", rgba)], (100, 80))
        self.assertEqual(set(lm), {"left", "right"})
        self.assertLess(lm["left"]["root"][0], 100)
        self.assertGreater(lm["right"]["root"][0], 100)
        roots = [lm["left"]["root"], lm["right"]["root"]]
        weights = dict(wing_weights(np.array([[40.0, 90.0], [160.0, 90.0]] + roots), lm, (100, 80)))
        np.testing.assert_allclose(sum(weights.values()), 1.0, atol=1e-9)
        self.assertGreater(weights["wing.left"][0], 0.9)
        self.assertGreater(weights["wing.right"][1], 0.9)
        self.assertGreater(min(weights["chest"][2:]), 0.99)

    def test_animal_ears_sit_above_the_face(self):
        from characters.rig.appendages import animal_ears
        from characters.rig.layers import Layer
        top = np.zeros((200, 200, 4), np.float32)
        top[5:30, 70:85, 3] = 1
        side = np.zeros((200, 200, 4), np.float32)
        side[40:60, 60:70, 3] = 1
        ears = animal_ears([Layer("ears.left", "ears", top, "left"), Layer("ears.right", "ears", side, "right")],
                           (75, 25, 125, 75))
        self.assertEqual(set(ears), {"left"})
        self.assertEqual(ears["left"]["base"][1], 29)


    def test_a_gap_layers_surround_goes_to_the_lowest_layer_around_it(self):
        from characters.rig.appendages import fill_holes
        from characters.rig.layers import Layer
        ref = np.ones((400, 400, 3), np.float32)
        ref[10:70, 10:70] = (0.1, 0.4, 0.45)
        robe = np.zeros((400, 400, 4), np.float32)
        robe[10:70, 10:66] = 1
        robe[28:44, 28:44] = 0
        straps = np.zeros((400, 400, 4), np.float32)
        straps[24:48, 24:48] = 1
        straps[28:44, 28:44] = 0
        parts = [Layer("topwear", "topwear", robe), Layer("objects", "objects", straps)]
        self.assertGreater(fill_holes(parts, ref), 0)
        self.assertEqual(parts[0].alpha[36, 36], 1.0)
        np.testing.assert_allclose(parts[0].rgba[36, 36, :3], (0.1, 0.4, 0.45))
        self.assertEqual(parts[1].alpha[36, 36], 0.0)
        self.assertEqual(parts[0].alpha[40, 68], 0.0)

    def test_a_piece_cut_off_a_layer_goes_back_to_it_soft_where_it_meets_the_paper(self):
        from characters.rig.appendages import attach_fragments
        from characters.rig.layers import Layer
        ref = np.ones((600, 600, 3), np.float32)
        ref[40:60, 30:70] = 0.2
        ref[30:40, 42:58] = 0.85
        ref[200:210, 200:216] = 0.2
        crown = np.zeros((600, 600, 4), np.float32)
        crown[40:60, 30:70] = 1
        hair = np.zeros((600, 600, 4), np.float32)
        hair[60:100, 20:80] = 1
        ref[60:100, 20:80] = 0.4
        parts = [Layer("back hair", "back hair", hair), Layer("headwear", "headwear", crown)]
        self.assertEqual(attach_fragments(parts, ref), 1)
        self.assertEqual(parts[1].alpha[38, 50], 1.0)
        self.assertAlmostEqual(float(parts[1].alpha[30, 50]), 0.5, places=4)
        self.assertEqual(parts[0].alpha[35, 50], 0.0)
        self.assertEqual(parts[1].alpha[205, 208], 0.0)

    def shin_layers(self, shin):
        from characters.rig.layers import Layer
        ref = np.ones((300, 300, 3), np.float32)
        ref[40:100, 90:210] = 0.4
        ref[130:220, 120:180] = 0.4
        ref[100:130, 130:170] = shin
        skirt = np.zeros((300, 300, 4), np.float32)
        skirt[40:100, 90:210] = 1
        skirt[99, 90:210, 3] = 0.85
        boot = np.zeros((300, 300, 4), np.float32)
        boot[130:220, 120:180] = 1
        return ref, [Layer("footwear", "footwear", boot), Layer("bottomwear", "bottomwear", skirt)]

    def test_a_shin_no_layer_holds_between_hem_and_boot_joins_the_boot(self):
        from characters.rig.appendages import legs_under_hem
        ref, parts = self.shin_layers((0.86, 0.72, 0.68))
        self.assertGreater(legs_under_hem(parts, ref), 0)
        self.assertEqual(parts[0].alpha[115, 150], 1.0)
        np.testing.assert_allclose(parts[0].rgba[115, 150, :3], (0.86, 0.72, 0.68))
        self.assertEqual(parts[0].alpha[99, 150], 1.0)
        self.assertEqual(parts[0].alpha[115, 120], 0.0)

    def test_paper_the_line_art_encloses_between_hem_and_boot_stays_out(self):
        from characters.rig.appendages import legs_under_hem
        ref, parts = self.shin_layers(1.0)
        ref[100:130, 130] = ref[100:130, 169] = 0.2
        self.assertEqual(legs_under_hem(parts, ref), 0)
        self.assertEqual(parts[0].alpha[115, 150], 0.0)

class CheckTests(unittest.TestCase):
    def test_the_rest_check_flags_a_part_missing_from_the_rig(self):
        from characters.rig.checks import rest_metrics, rest_problems
        ref = np.ones((100, 100, 3), np.float32)
        ref[20:80, 30:70] = 0.4
        self.assertEqual(rest_problems(rest_metrics(ref.copy(), ref)), [])
        frame = ref.copy()
        frame[75:80, 30:70] = 1.0
        self.assertEqual(len(rest_problems(rest_metrics(frame, ref))), 2)
        moved = np.zeros((100, 100), bool)
        moved[75:80, 30:70] = True
        self.assertEqual(rest_problems(rest_metrics(frame, ref, moved)), [])

    def test_the_limits_pass_every_sound_pose_and_stop_the_one_without_boots(self):
        from characters.rig.checks import rest_problems
        sound = [(0.316, 0.252), (0.6, 0.304), (0.617, 0.306), (0.754, 0.402), (0.697, 0.361), (0.607, 0.315),
                 (0.632, 0.308), (0.576, 0.27), (0.678, 0.347), (0.627, 0.299), (0.818, 0.214), (0.652, 0.298)]
        for mean, share in sound:
            self.assertEqual(rest_problems({"mean_abs_diff": mean, "px_diff_gt_32_pct": share}), [])
        self.assertEqual(len(rest_problems({"mean_abs_diff": 1.163, "px_diff_gt_32_pct": 0.695})), 2)

    def test_feet_are_shoes_or_legs_reaching_past_the_hem(self):
        from characters.rig.checks import has_feet
        self.assertTrue(has_feet({"bottomwear": 1180, "footwear": 1276}, 1280))
        self.assertFalse(has_feet({"topwear": 460, "bottomwear": 1180}, 1280))
        self.assertTrue(has_feet({"bottomwear": 1024, "legwear": 1230}, 1280))
        self.assertFalse(has_feet({"bottomwear": 1180, "legwear": 1182}, 1280))
        self.assertTrue(has_feet({"topwear": 700, "legwear": 1250}, 1280))

    def test_a_pose_without_the_feet_of_the_idle_pose_is_refused(self):
        from characters.rig.checks import feet_problems
        self.assertEqual(len(feet_problems(True, False)), 1)
        self.assertEqual(feet_problems(True, True), [])
        self.assertEqual(feet_problems(False, False), [])

    def test_a_refused_build_leaves_no_package(self):
        import tempfile
        from pathlib import Path
        from characters.rig.build import refuse
        with tempfile.TemporaryDirectory() as out:
            for name in ("rig.json", "atlas.png"):
                (Path(out) / name).write_text("built before")
            with self.assertRaises(SystemExit) as caught:
                refuse("claude-think", out, ["no shoes"])
            self.assertIn("no shoes", str(caught.exception.code))
            self.assertEqual(list(Path(out).iterdir()), [])

    def test_the_pack_refuses_a_pose_without_the_shoes_of_the_idle_pose(self):
        import json
        import tempfile
        from pathlib import Path
        from characters.rig import pack
        spec = {"id": "x", "packVersion": 1, "name": {}, "vendors": [], "accent": "#000000"}
        with tempfile.TemporaryDirectory() as tmp:
            def pose(name, **bottoms):
                path = Path(tmp) / name
                path.mkdir()
                parts = [{"tag": tag, "vertices": [0, y - 50, 10, y]} for tag, y in bottoms.items()]
                (path / "rig.json").write_text(json.dumps({"canvas": [100, 1280], "parts": parts}))
                return str(path)
            poses = {"idle": pose("idle", bottomwear=1180, footwear=1276),
                     "cruise": pose("cruise", bottomwear=1024, legwear=1230)}
            with self.assertRaisesRegex(ValueError, "think"):
                pack.build(spec, poses, Path(tmp) / "dist", {"think": pose("think", bottomwear=1180)})
            self.assertFalse((Path(tmp) / "dist").exists())


class WaistTests(unittest.TestCase):
    def layers(self, top, bottom):
        from characters.rig.layers import Layer

        def layer(name, y0, y1, x0=40, x1=60):
            rgba = np.zeros((200, 100, 4), np.float32)
            rgba[y0:y1, x0:x1, 3] = 1
            return Layer(name, name, rgba)
        return [layer("face", 10, 30), layer("topwear", *top), layer("bottomwear", *bottom)]

    def test_a_skirt_layer_from_the_shoulders_does_not_lift_the_waist(self):
        from characters.rig.skeleton import landmarks
        torso = {"shoulder": 40.0, "hip": 100.0}
        tidy = landmarks(self.layers((35, 82), (78, 160)), torso)
        self.assertAlmostEqual(tidy["waist"][1], 79.5, delta=1)
        caped = landmarks(self.layers((35, 90), (40, 160)), torso)
        self.assertAlmostEqual(caped["waist"][1], 40 + 0.65 * 60, delta=0.5)
        self.assertAlmostEqual(landmarks(self.layers((35, 90), (40, 160)))["waist"][1], 64.5, delta=1)

    def test_skirt_weights_follow_the_chest_above_the_waist_and_swing_at_the_hem(self):
        from characters.rig.skeleton import skirt_weights
        lm = {"waist": (50, 100), "hem": 200, "skirtMid": 145}
        y = np.array([40.0, 100.0, 150.0, 200.0])
        weights = dict(skirt_weights(y, lm, 50.0))
        np.testing.assert_allclose(sum(weights.values()), 1.0, atol=1e-9)
        self.assertGreater(weights["chest"][0], 0.99)
        self.assertGreater(weights["lower"][1], 0.5)
        self.assertGreater(weights["skirtHem"][3], 0.99)


    def test_a_dress_drawn_into_the_top_swings_with_the_skirt(self):
        from characters.rig.layers import Layer
        from characters.rig.skeleton import weights_for
        lm = {"face": (40, 0, 60, 20), "chin": 20.0, "waist": (50, 100), "hem": 200, "skirtMid": 145}
        top = Layer("topwear", "topwear", np.zeros((4, 4, 4), np.float32))
        weights = dict(weights_for(top, np.array([[50.0, 60.0], [50.0, 195.0]]), lm))
        self.assertGreater(weights["chest"][0], 0.99)
        self.assertGreater(weights["skirtHem"][1], 0.9)

    def test_the_upper_lash_rides_the_lid_down_on_a_blink(self):
        from characters.rig import params
        from characters.rig.layers import Layer
        from characters.rig.skeleton import weights_for
        eye = {"box": (40, 40, 80, 80), "pivot": (60, 64.8)}
        lm = {"face": (0, 0, 120, 140), "chin": 140.0, "eyes": {"left": eye}}
        lash = Layer("eyelash.left", "eyelash", np.zeros((4, 4, 4), np.float32), "left")
        weights = dict(weights_for(lash, np.array([[60.0, 44.0], [60.0, 78.0]]), lm))
        np.testing.assert_allclose(weights["lid.left"], [1, 0])
        np.testing.assert_allclose(weights["eye.left"], [0, 1])
        _, drivers, _ = params.build({"faceWidth": 100.0, "eyes": {"left": eye}}, ["eye.left", "lid.left"])
        drop = next(d for d in drivers if d["bone"] == "lid.left" and d["channel"] == "y")
        self.assertEqual(drop["param"], "EyeOpen.left")
        self.assertAlmostEqual(drop["keys"][0][1], params.LID_DROP * 40)

    def test_no_foot_bone_when_one_foot_is_kicked_up(self):
        from characters.rig.layers import Layer
        from characters.rig.skeleton import _one_foot_raised

        def feet(*boxes):
            rgba = np.zeros((300, 200, 4), np.float32)
            for y0, y1, x0, x1 in boxes:
                rgba[y0:y1, x0:x1, 3] = 1
            return [Layer("footwear", "footwear", rgba)]
        self.assertFalse(_one_foot_raised(feet((260, 290, 40, 80), (262, 290, 120, 160)), 200))
        self.assertTrue(_one_foot_raised(feet((260, 290, 40, 80), (180, 210, 120, 160)), 200))
        self.assertFalse(_one_foot_raised(feet((260, 290, 40, 160)), 200))

    def test_a_seated_character_keeps_skirt_and_legs_with_her_hips(self):
        from characters.rig.layers import Layer
        from characters.rig.skeleton import weights_for
        lm = {"face": (40, 0, 60, 20), "chin": 20, "waist": (50, 100), "hem": 200, "skirtMid": 145, "rigidLower": True}
        y = np.array([[50.0, 60.0], [50.0, 150.0], [50.0, 220.0]])
        flat = np.zeros((1, 1, 4), np.float32)
        legs = dict(weights_for(Layer("legwear", "legwear", flat), y, lm))
        self.assertEqual(set(legs), {"lower"})
        skirt = dict(weights_for(Layer("bottomwear", "bottomwear", flat), y, lm))
        self.assertEqual(set(skirt), {"chest", "lower"})
        self.assertGreater(skirt["lower"][2], 0.99)

    def test_legs_in_skirt_applies_to_a_one_piece_dress_in_topwear(self):
        from characters.rig.layers import Layer
        from characters.rig.skeleton import bones, landmarks, skirt_covers_legs, weights_for

        def box_layer(name, y0, y1, x0=40, x1=60):
            rgba = np.zeros((240, 100, 4), np.float32)
            rgba[y0:y1, x0:x1, 3] = 1.0
            return Layer(name, name, rgba)

        dress = [box_layer("face", 10, 30), box_layer("topwear", 35, 225, 25, 75),
                 box_layer("legwear", 110, 200), box_layer("footwear", 190, 235)]
        lm = landmarks(dress, torso={"shoulder": 35.0, "hip": 115.0})
        self.assertIn("foot", lm)
        self.assertTrue(skirt_covers_legs(dress, lm))
        self.assertTrue(skirt_covers_legs(dress, landmarks(dress)))
        lm.pop("foot", None)
        lm["legsInSkirt"] = True
        self.assertNotIn("foot", [b.name for b in bones(lm)])
        pts = np.array([[50.0, 200.0], [50.0, 225.0]])
        top_w = dict(weights_for(dress[1], pts, lm))
        foot_w = dict(weights_for(dress[3], pts, lm))
        self.assertEqual(set(top_w), set(foot_w))
        for bone in top_w:
            np.testing.assert_allclose(foot_w[bone], top_w[bone])

        short_top = [box_layer("face", 10, 30), box_layer("topwear", 35, 110, 30, 70),
                     box_layer("legwear", 110, 200), box_layer("footwear", 190, 235)]
        self.assertFalse(skirt_covers_legs(short_top, landmarks(short_top, torso={"shoulder": 35.0, "hip": 115.0})))

    def test_body_drawn_into_an_arm_layer_follows_the_body(self):
        from characters.rig.layers import Layer
        from characters.rig.skeleton import weights_for
        left = {"shoulder": (60, 40), "elbow": (20, 60), "wrist": (0, 80), "tip": (-12, 92), "reach": 80.0}
        right = {"shoulder": (140, 40), "elbow": (180, 60), "wrist": (200, 80), "tip": (212, 92), "reach": 80.0}
        lm = {"face": (80, 0, 120, 30), "chin": 30, "waist": (100, 120), "arms": {"left": left, "right": right},
              "bodyInArms": True}
        v = np.array([[30.0, 55.0], [100.0, 90.0], [100.0, 200.0]])
        w = dict(weights_for(Layer("handwear.left", "handwear", np.zeros((1, 1, 4), np.float32), "left"), v, lm))
        np.testing.assert_allclose(sum(w.values()), 1.0)
        self.assertLess(w["chest"][0] + w["lower"][0], 0.01)
        self.assertGreater(w["chest"][1] + w["lower"][1], 0.99)
        self.assertGreater(w["lower"][2], 0.99)

class PaperTests(unittest.TestCase):
    def test_enclosed_white_is_paper_unless_a_layer_or_a_sure_matte_claims_it(self):
        from characters.rig.matte import paper
        ref = np.ones((60, 60, 3), np.float32)
        ref[10:50, 10:50] = 0.3
        ref[20:40, 20:40] = 1.0
        hole = (slice(20, 40), slice(20, 40))
        unsure = np.ones((60, 60), np.float32)
        unsure[hole] = 0.93
        uncovered = np.ones((60, 60), bool)
        uncovered[hole] = False
        self.assertFalse(paper(ref, unsure)[30, 30])
        self.assertTrue(paper(ref, unsure, covered=uncovered)[30, 30])
        self.assertFalse(paper(ref, unsure, covered=np.ones((60, 60), bool))[30, 30])
        sure = unsure.copy()
        sure[hole] = 0.995
        self.assertFalse(paper(ref, sure, covered=uncovered)[30, 30])
        loose = unsure.copy()
        loose[hole] = 0.6
        self.assertTrue(paper(ref, loose, covered=np.ones((60, 60), bool))[30, 30])
        self.assertTrue(paper(ref, np.zeros((60, 60), np.float32))[0, 0])
        self.assertFalse(paper(ref, unsure, covered=uncovered)[15, 15])

    def test_near_white_in_a_hinted_box_is_paper_but_not_the_art_around_it(self):
        from characters.rig.matte import paper_in_boxes
        ref = np.full((100, 200, 3), 0.3, np.float32)
        ref[40:60, 50:53] = 1.0
        ref[40:60, 150:153] = 1.0
        ref[45, 55] = 0.9
        named = paper_in_boxes(ref, [(0.2, 0.3, 0.3, 0.7)])
        self.assertTrue(named[50, 51])
        self.assertFalse(named[45, 55])
        self.assertFalse(named[50, 151])
        self.assertEqual(int(named.sum()), 60)

    def test_white_pockets_between_curls_below_the_chin_are_paper(self):
        from characters.rig.layers import Layer
        from characters.rig.matte import hair_pockets
        ref = np.full((100, 100, 3), 0.5, np.float32)
        ref[60:70, 20:30] = 1.0
        ref[60:70, 60:70] = (1.0, 0.96, 1.0)
        ref[10:20, 40:50] = 1.0
        ref[80:90, 75:85] = 1.0

        def layer(tag, y0, y1, x0, x1):
            rgba = np.zeros((100, 100, 4), np.float32)
            rgba[y0:y1, x0:x1, 3] = 1.0
            return Layer(tag, tag, rgba)

        ref[40:55, 70:85] = 0.9
        ref[45:50, 75:80] = 1.0
        parts = [layer("back hair", 0, 100, 0, 100), layer("face", 5, 30, 35, 55), layer("topwear", 75, 95, 70, 90)]
        pockets = hair_pockets(ref, parts)
        self.assertTrue(pockets[65, 25])
        self.assertFalse(pockets[47, 77])
        self.assertFalse(pockets[65, 65])
        self.assertFalse(pockets[15, 45])
        self.assertFalse(pockets[85, 80])


class TailCopyTests(unittest.TestCase):
    def layer(self, name, color, *boxes):
        from characters.rig.layers import Layer
        rgba = np.zeros((200, 200, 4), np.float32)
        for y0, y1, x0, x1 in boxes:
            rgba[y0:y1, x0:x1] = (*color, 1.0)
        return Layer(name, name, rgba)

    def test_a_tail_hanging_in_front_of_the_skirt_is_drawn_over_it_and_the_copy_goes(self):
        from characters.rig.layers import tail_alone
        ref = np.ones((200, 200, 3), np.float32)
        ref[40:160, 40:180] = 0.2
        ref[100:190, 100:124] = 0.9
        skirt = self.layer("bottomwear", (0.2, 0.2, 0.2), (40, 160, 40, 180), (100, 190, 100, 124))
        skirt.rgba[100:190, 100:124, :3] = 0.9
        tail = self.layer("tail", (0.9, 0.9, 0.9), (100, 190, 100, 124))
        parts, repainted = tail_alone([tail, skirt], ref)
        self.assertEqual([q.name for q in parts], ["bottomwear", "tail"])
        self.assertEqual(repainted, ["bottomwear"])
        self.assertEqual(skirt.alpha[180, 110], 0.0)
        self.assertEqual(skirt.alpha[130, 110], 1.0)
        self.assertLess(skirt.rgba[130, 110, 0], 0.5)

    def test_a_book_the_art_shows_over_a_sleeve_is_drawn_over_that_arm(self):
        from characters.rig.layers import arms_behind_objects, objects_over_arms, reproject
        ref = np.ones((200, 200, 3), np.float32)
        ref[40:160, 40:120] = 0.9
        ref[80:140, 60:140] = 0.1
        book = self.layer("objects", (0.1, 0.1, 0.1), (80, 140, 60, 140))
        sleeve = self.layer("handwear", (0.9, 0.9, 0.9), (40, 160, 40, 120))
        parts = [book, sleeve]
        taken = objects_over_arms(parts, ref)
        reproject(parts, ref)
        self.assertEqual(sleeve.alpha[110, 100], 0.0)
        self.assertLess(book.rgba[110, 100, 0], 0.2)
        parts, given = arms_behind_objects(parts, taken)
        self.assertGreater(given, 0)
        self.assertEqual([q.tag for q in parts], ["handwear", "objects"])
        self.assertEqual(sleeve.alpha[110, 100], 1.0)
        self.assertGreater(sleeve.rgba[110, 100, 0], 0.8)

    def test_a_line_the_split_left_see_through_between_locks_is_solid_but_rims_and_sheer_cloth_stay(self):
        from characters.rig.layers import composite, reproject
        ref = np.ones((200, 200, 3), np.float32)
        ref[20:180, 20:180] = 0.6
        ref[99:102, 70:130] = 0.75
        ref[116:124, 96:104] = 0.7
        ref[118:122, 98:102] = 1.0
        back = self.layer("back hair", (0.6, 0.6, 0.6), (20, 180, 20, 180))
        front = self.layer("front hair", (0.6, 0.6, 0.6), (60, 140, 60, 140))
        back.rgba[99:102, 70:130, 3] = 0.0
        front.rgba[99:102, 70:130, 3] = 0.4
        for layer in (back, front):
            layer.rgba[117:123, 97:103, 3] = 0.5
            layer.rgba[118:122, 98:102, 3] = 0.0
        back.rgba[25:75, 25:75, 3] = 0.5
        reproject([back, front], ref)
        self.assertEqual(front.alpha[100, 100], 1.0)
        np.testing.assert_allclose(front.rgba[100, 100, :3], 0.75, atol=1e-5)
        np.testing.assert_allclose(composite([back, front])[100, 100], 0.75, atol=1e-5)
        self.assertEqual(back.alpha[120, 100] + front.alpha[120, 100], 0.0)
        self.assertEqual(front.alpha[117, 100], 0.5)
        self.assertEqual(back.alpha[45, 45], 0.5)

    def test_a_dark_guess_behind_an_arm_takes_the_layers_own_colors(self):
        from characters.rig.layers import clean_hidden, reproject
        ref = np.ones((200, 200, 3), np.float32)
        ref[40:160, 40:160] = 0.9
        ref[80:120, 80:120] = (0.9, 0.7, 0.6)
        blouse = self.layer("topwear", (0.9, 0.9, 0.9), (40, 160, 40, 160))
        blouse.rgba[85:115, 85:115, :3] = 0.1
        arm = self.layer("handwear", (0.9, 0.7, 0.6), (80, 120, 80, 120))
        owner = reproject([blouse, arm], ref)
        self.assertGreater(clean_hidden([blouse, arm], owner), 0)
        self.assertGreater(blouse.rgba[100, 100, :3].min(), 0.8)
        self.assertTrue(np.allclose(blouse.rgba[50, 50, :3], 0.9))

    def test_a_gap_the_torso_leaves_under_a_sleeve_is_filled_from_the_torso(self):
        from characters.rig.layers import fill_enclosed_under
        torso = self.layer("topwear", (0.9, 0.9, 0.9), (40, 160, 40, 160))
        torso.rgba[80:120, 80:120, 3] = 0.0
        sleeve = self.layer("handwear", (0.3, 0.3, 0.8), (70, 130, 70, 130))
        open_gap = self.layer("topwear", (0.9, 0.9, 0.9), (0, 0, 0, 0))
        self.assertGreater(fill_enclosed_under([torso, sleeve]), 1500)
        self.assertEqual(torso.alpha[100, 100], 1.0)
        self.assertTrue(np.allclose(torso.rgba[100, 100, :3], 0.9))
        self.assertEqual(open_gap.alpha.max(), 0.0)

    def test_a_finger_the_art_shows_on_the_lips_is_drawn_over_the_face(self):
        from characters.rig.layers import arms_over_face
        ref = np.ones((200, 200, 3), np.float32)
        ref[40:120, 60:140] = (0.95, 0.8, 0.75)
        ref[90:94, 85:115] = (0.8, 0.3, 0.3)
        ref[80:160, 96:104] = (0.6, 0.45, 0.4)
        face = self.layer("face", (0.95, 0.8, 0.75), (40, 120, 60, 140))
        face.rgba[90:94, 85:115, :3] = (0.8, 0.3, 0.3)
        mouth = self.layer("mouth", (0.8, 0.3, 0.3), (90, 94, 85, 115))
        arm = self.layer("handwear", (0.6, 0.45, 0.4), (80, 160, 96, 104), (112, 120, 60, 70))
        hair = self.layer("front hair", (0.1, 0.1, 0.1), (30, 45, 50, 150))
        parts, taken = arms_over_face([arm, face, mouth, hair], ref)
        self.assertEqual([q.tag for q in parts], ["face", "mouth", "handwear", "front hair"])
        self.assertEqual(taken, 40 * 8)
        self.assertEqual(arm.alpha[85, 100], 1.0)
        self.assertEqual(arm.alpha[115, 65], 0.0)
        self.assertEqual(face.alpha[85, 100], 1.0)

    def test_the_face_under_a_finger_crossing_the_jaw_stops_at_the_jaw(self):
        from characters.rig.layers import arms_over_face
        ref = np.ones((200, 200, 3), np.float32)
        ref[40:120, 60:140] = (0.95, 0.8, 0.75)
        ref[80:160, 96:104] = (0.6, 0.45, 0.4)
        face = self.layer("face", (0.95, 0.8, 0.75), (40, 120, 60, 140), (120, 135, 95, 105))
        arm = self.layer("handwear", (0.6, 0.45, 0.4), (80, 160, 96, 104))
        parts, taken = arms_over_face([arm, face], ref)
        self.assertGreater(taken, 0)
        self.assertEqual(face.alpha[100, 100], 1.0)
        self.assertEqual(face.alpha[128, 100], 0.0)

    def test_a_flute_plate_the_art_shows_on_the_lips_is_kept_from_patches(self):
        from characters.rig.layers import objects_over_face
        ref = np.ones((200, 200, 3), np.float32)
        ref[40:120, 60:140] = (0.95, 0.8, 0.75)
        ref[95:105, 80:120] = (0.75, 0.6, 0.2)
        flute = self.layer("objects", (0.75, 0.6, 0.2), (95, 105, 40, 120))
        face = self.layer("face", (0.95, 0.8, 0.75), (40, 120, 60, 140))
        face.rgba[95:105, 80:120, :3] = (0.75, 0.6, 0.2)
        mask = objects_over_face([flute, face])
        self.assertTrue(mask[100, 100])
        self.assertFalse(mask[60, 100])

    def test_an_arm_the_face_covers_stays_under_it(self):
        from characters.rig.layers import arms_over_face
        ref = np.ones((200, 200, 3), np.float32)
        ref[40:120, 60:140] = (0.95, 0.8, 0.75)
        face = self.layer("face", (0.95, 0.8, 0.75), (40, 120, 60, 140))
        arm = self.layer("handwear", (0.6, 0.45, 0.4), (110, 160, 90, 110))
        parts, taken = arms_over_face([arm, face], ref)
        self.assertEqual(taken, 0)
        self.assertEqual([q.tag for q in parts], ["handwear", "face"])

    def test_the_soft_rim_of_a_lock_goes_with_the_lock_and_the_shirt_keeps_its_color(self):
        from characters.rig.layers import composite, reproject, unmix_rims
        ref = np.ones((200, 200, 3), np.float32)
        ref[40:160, 40:160] = 0.9
        ref[80:120, 80:120] = 0.2
        ref[79, 80:120] = ref[120, 80:120] = 0.55
        shirt = self.layer("topwear", (0.9, 0.9, 0.9), (40, 160, 40, 160))
        lock = self.layer("front hair", (0.2, 0.2, 0.2), (80, 120, 80, 120))
        owner = reproject([shirt, lock], ref)
        self.assertTrue(np.allclose(shirt.rgba[79, 100, :3], 0.55))
        self.assertEqual(unmix_rims([shirt, lock], ref, owner), 80)
        self.assertTrue(np.allclose(shirt.rgba[79, 100, :3], 0.9, atol=0.01))
        self.assertAlmostEqual(float(lock.alpha[79, 100]), 0.5, places=2)
        self.assertTrue(np.allclose(composite([shirt, lock]), ref, atol=0.01))

    def test_a_lash_the_bangs_drew_is_painted_out_of_the_hair(self):
        from characters.rig.layers import lashes_off_hair
        lash = self.layer("eyelash", (0.1, 0.1, 0.1), (100, 104, 80, 120))
        hair = self.layer("front hair", (0.6, 0.6, 0.9), (60, 110, 60, 140))
        hair.rgba[100:104, 90:100, :3] = 0.12
        hair.rgba[70:72, 60:140, :3] = 0.1
        self.assertGreaterEqual(lashes_off_hair([lash, hair]), 40)
        self.assertEqual(hair.alpha[102, 95], 1.0)
        self.assertTrue(np.allclose(hair.rgba[102, 95, :3], (0.6, 0.6, 0.9), atol=0.02))
        self.assertTrue(np.allclose(hair.rgba[71, 100, :3], 0.1))
        self.assertTrue(np.allclose(lash.rgba[102, 95, :3], 0.1))

    def test_a_lash_corner_joined_to_a_strand_outline_leaves_the_hair_but_the_outline_stays(self):
        from characters.rig.layers import lashes_off_hair
        lash = self.layer("eyelash", (0.1, 0.1, 0.1), (100, 104, 80, 120))
        hair = self.layer("front hair", (0.6, 0.6, 0.9), (60, 110, 60, 140))
        hair.rgba[100:104, 90:100, :3] = 0.12
        hair.rgba[62:104, 90:92, :3] = 0.12
        lashes_off_hair([lash, hair])
        self.assertTrue(np.allclose(hair.rgba[102, 96, :3], (0.6, 0.6, 0.9), atol=0.02))
        self.assertTrue(np.allclose(hair.rgba[75, 91, :3], 0.12))

    def test_a_lash_tip_along_the_edge_of_the_bangs_is_painted_out_even_where_it_is_most_of_the_hair_near_it(self):
        from characters.rig.layers import lashes_off_hair
        lash = self.layer("eyelash", (0.1, 0.1, 0.1), (100, 112, 80, 120))
        hair = self.layer("front hair", (0.6, 0.6, 0.9), (60, 110, 60, 140))
        hair.rgba[104:110, 92:100, :3] = 0.15
        lashes_off_hair([lash, hair])
        self.assertTrue(np.allclose(hair.rgba[107, 97, :3], (0.6, 0.6, 0.9), atol=0.02))

    def test_a_lash_drawn_over_the_bangs_stays_at_rest_in_a_tip_layer_above_the_hair(self):
        from characters.rig.layers import composite, lashes_off_hair
        skin = self.layer("face", (0.95, 0.85, 0.8), (40, 160, 40, 160))
        lash = self.layer("eyelash", (0.1, 0.1, 0.1), (100, 112, 80, 120))
        lash.side = "left"
        hair = self.layer("front hair", (0.6, 0.6, 0.9), (60, 110, 60, 140))
        hair.rgba[104:110, 92:100, :3] = 0.15
        parts = [skin, lash, hair]
        before = composite(parts)
        lashes_off_hair(parts)
        self.assertEqual([p.name for p in parts], ["face", "eyelash", "front hair", "eyelash.tip"])
        tip = parts[3]
        self.assertEqual((tip.tag, tip.side), ("eyelash", "left"))
        self.assertEqual(tip.alpha[107, 97], 1.0)
        self.assertEqual(tip.alpha[80, 100], 0.0)
        self.assertTrue(np.allclose(composite(parts), before, atol=1e-5))
        self.assertTrue(np.allclose(composite(parts[:3])[107, 97], (0.6, 0.6, 0.9), atol=0.02))

    def test_a_lifted_lash_tip_leaves_clean_hair_without_the_grey_of_its_soft_rim(self):
        from characters.rig.layers import composite, lashes_off_hair
        skin = self.layer("face", (0.95, 0.85, 0.8), (40, 160, 40, 160))
        lash = self.layer("eyelash", (0.1, 0.1, 0.1), (100, 112, 80, 120))
        hair = self.layer("front hair", (0.6, 0.6, 0.9), (60, 110, 60, 140))
        hair.rgba[102:112, 90:102, :3] = 0.5
        hair.rgba[103:111, 91:101, :3] = 0.45
        hair.rgba[104:110, 92:100, :3] = 0.15
        parts = [skin, lash, hair]
        before = composite(parts)
        lashes_off_hair(parts)
        self.assertTrue(np.allclose(composite(parts), before, atol=1e-5))
        under = composite(parts[:3])
        for y, x in ((107, 96), (103, 95), (102, 95), (107, 90)):
            self.assertTrue(np.allclose(under[y, x], (0.6, 0.6, 0.9), atol=0.03), (y, x, under[y, x]))

    def test_back_hair_far_behind_the_body_goes_but_not_near_where_it_shows_or_behind_an_arm(self):
        from characters.rig.layers import back_hair_alone
        hair = self.layer("back hair", (0.6, 0.3, 0.1), (20, 190, 20, 180))
        top = self.layer("topwear", (0.9, 0.9, 0.9), (30, 190, 50, 150))
        arm = self.layer("handwear", (0.9, 0.9, 0.9), (60, 120, 150, 175))
        self.assertGreater(back_hair_alone([hair, top, arm]), 2000)
        self.assertEqual(hair.alpha[100, 100], 0.0)
        self.assertEqual(hair.alpha[100, 53], 1.0)
        self.assertEqual(hair.alpha[25, 100], 1.0)
        self.assertEqual(hair.alpha[90, 170], 1.0)

    def test_back_hair_far_under_a_long_sleeve_goes_too(self):
        from characters.rig.layers import back_hair_alone
        hair = self.layer("back hair", (0.6, 0.3, 0.1), (10, 190, 10, 190))
        top = self.layer("topwear", (0.9, 0.9, 0.9), (180, 190, 90, 110))
        sleeve = self.layer("handwear", (0.9, 0.9, 0.9), (20, 180, 20, 180))
        back_hair_alone([hair, top, sleeve])
        self.assertEqual(hair.alpha[100, 100], 0.0)
        self.assertEqual(hair.alpha[100, 25], 1.0)

    def test_a_bit_of_hair_seen_between_the_wing_spars_flaps_with_the_wing_instead_of_floating(self):
        from characters.rig.layers import composite, wings_alone
        hair = self.layer("back hair", (0.6, 0.3, 0.1), (20, 190, 20, 180))
        wing = self.layer("wings", (0.2, 0.2, 0.3), (40, 160, 60, 160))
        wing.rgba[100:104, 100:104, 3] = 0.0
        before = composite([hair, wing])
        wings_alone([hair, wing])
        self.assertEqual(hair.alpha[102, 102], 0.0)
        self.assertTrue(np.allclose(wing.rgba[102, 102], (0.6, 0.3, 0.1, 1.0)))
        self.assertTrue(np.allclose(composite([hair, wing]), before, atol=1e-5))

    def test_a_bit_of_back_hair_seen_through_a_gap_in_the_clothes_keeps_still_with_them(self):
        from characters.rig.layers import back_hair_alone, composite
        hair = self.layer("back hair", (0.6, 0.3, 0.1), (20, 190, 20, 180))
        top = self.layer("topwear", (0.9, 0.9, 0.9), (30, 190, 50, 150))
        top.rgba[100:104, 100:104, 3] = 0.0
        before = composite([hair, top])
        back_hair_alone([hair, top])
        self.assertEqual(hair.alpha[102, 102], 0.0)
        self.assertEqual(top.alpha[102, 102], 1.0)
        self.assertTrue(np.allclose(top.rgba[102, 102, :3], (0.6, 0.3, 0.1)))
        self.assertTrue(np.allclose(composite([hair, top]), before, atol=1e-5))

    def test_a_lip_plate_the_mouth_drew_over_a_flute_goes_to_the_face_so_a_patch_keeps_it(self):
        from characters.rig.layers import composite, features_into_face
        face = self.layer("face", (0.95, 0.85, 0.8), (40, 160, 40, 160))
        mouth = self.layer("mouth", (0.8, 0.3, 0.3), (120, 130, 80, 120))
        mouth.rgba[120:130, 100:120, :3] = 0.5
        keep = np.zeros((200, 200), bool)
        keep[118:132, 100:125] = True
        before = composite([face, mouth])
        self.assertGreater(features_into_face([face, mouth], keep), 150)
        self.assertTrue(np.allclose(composite([face, mouth]), before, atol=1e-5))
        self.assertEqual(mouth.alpha[125, 110], 0.0)
        self.assertEqual(mouth.alpha[125, 90], 1.0)
        self.assertTrue(np.allclose(face.rgba[125, 110, :3], 0.5))

    def test_an_outline_of_a_strand_crossing_an_eye_stays_in_the_hair(self):
        from characters.rig.layers import lashes_off_hair
        lash = self.layer("eyelash", (0.1, 0.1, 0.1), (100, 112, 80, 120))
        hair = self.layer("front hair", (0.6, 0.6, 0.9), (40, 130, 60, 140))
        for y in range(50, 130):
            hair.rgba[y, 100 + (y - 50) // 8:102 + (y - 50) // 8, :3] = 0.15
        before = hair.rgba.copy()
        parts = [lash, hair]
        lashes_off_hair(parts)
        self.assertTrue(np.allclose(hair.rgba, before))
        self.assertEqual(len(parts), 2)

    def test_a_speck_of_hair_alone_over_an_eye_goes_to_the_lashes(self):
        from characters.rig.layers import composite, lashes_off_hair
        lash = self.layer("eyelash", (0.1, 0.1, 0.1), (100, 106, 80, 120))
        hair = self.layer("front hair", (0.6, 0.6, 0.9), (40, 90, 60, 140), (101, 105, 100, 104))
        hair.rgba[101:105, 100:104, :3] = 0.3
        before = composite([lash, hair])
        lashes_off_hair([lash, hair])
        self.assertEqual(hair.alpha[103, 102], 0.0)
        self.assertEqual(hair.alpha[60, 100], 1.0)
        self.assertTrue(np.allclose(composite([lash, hair]), before))

    def test_a_gap_in_the_blouse_under_a_braid_is_filled_from_the_blouse_not_left_to_the_hair_behind(self):
        from characters.rig.layers import fill_enclosed_under
        hair = self.layer("back hair", (0.3, 0.3, 0.6), (0, 200, 0, 200))
        blouse = self.layer("topwear", (0.95, 0.95, 0.95), (60, 200, 40, 160))
        blouse.rgba[60:200, 90:110, 3] = 0.0
        braid = self.layer("front hair", (0.4, 0.4, 0.8), (40, 200, 85, 115))
        outside = self.layer("front hair", (0.4, 0.4, 0.8), (20, 200, 170, 190))
        self.assertGreater(fill_enclosed_under([hair, blouse, braid, outside]), 2000)
        self.assertEqual(blouse.alpha[120, 100], 1.0)
        self.assertTrue(np.allclose(blouse.rgba[120, 100, :3], 0.95))
        self.assertEqual(blouse.alpha[100, 180], 0.0)
        self.assertEqual(blouse.alpha[50, 100], 0.0)

    def test_a_copy_of_the_wings_in_the_back_hair_goes(self):
        from characters.rig.layers import wings_alone
        hair = self.layer("back hair", (0.3, 0.3, 0.3), (40, 160, 80, 120), (60, 120, 20, 80))
        wings = self.layer("wings", (0.8, 0.8, 0.9), (60, 120, 20, 80))
        self.assertGreater(wings_alone([hair, wings]), 0)
        self.assertEqual(hair.alpha[90, 75], 1.0)
        self.assertEqual(hair.alpha[90, 30], 0.0)

    def test_the_wing_outline_copied_under_its_soft_rim_goes_with_the_copy_inside(self):
        from characters.rig.layers import composite, wings_alone
        hair = self.layer("back hair", (0.3, 0.3, 0.3), (40, 160, 130, 170), (58, 122, 18, 82))
        wings = self.layer("wings", (0.8, 0.8, 0.9), (60, 120, 20, 80))
        wings.rgba[58:60, 18:82, 3] = 0.3
        wings.rgba[120:122, 18:82, 3] = 0.3
        wings.rgba[58:122, 18:20, 3] = 0.3
        wings.rgba[58:122, 80:82, 3] = 0.3
        before = composite([hair, wings])
        wings_alone([hair, wings])
        self.assertEqual(hair.alpha[59, 50], 0.0)
        self.assertEqual(hair.alpha[64, 50], 0.0)
        self.assertEqual(hair.alpha[100, 150], 1.0)
        np.testing.assert_allclose(composite([hair, wings]), before, atol=1e-5)

    def test_an_earring_over_the_locks_is_drawn_above_them(self):
        from characters.rig.layers import earrings_over_hair
        ref = np.ones((200, 200, 3), np.float32)
        ref[40:160, 60:100] = (0.8, 0.4, 0.1)
        ref[90:130, 70:80] = (0.9, 0.8, 0.2)
        ear = self.layer("earwear", (0.9, 0.8, 0.2), (90, 130, 70, 80))
        hair = self.layer("front hair", (0.8, 0.4, 0.1), (40, 160, 60, 100))
        hair.rgba[90:130, 70:80, :3] = (0.9, 0.8, 0.2)
        parts, moved = earrings_over_hair([ear, hair], ref)
        self.assertEqual([q.name for q in parts], ["front hair", "earwear"])
        self.assertEqual(moved, 400)

    def test_an_earring_behind_the_locks_stays_under_them(self):
        from characters.rig.layers import earrings_over_hair
        ref = np.ones((200, 200, 3), np.float32)
        ref[40:160, 60:100] = (0.8, 0.4, 0.1)
        ear = self.layer("earwear", (0.9, 0.8, 0.2), (90, 130, 70, 80))
        hair = self.layer("front hair", (0.8, 0.4, 0.1), (40, 160, 60, 100))
        parts, moved = earrings_over_hair([ear, hair], ref)
        self.assertEqual([q.name for q in parts], ["earwear", "front hair"])
        self.assertEqual(moved, 0)

    def test_eyes_drawn_away_from_the_face_go_to_the_toy_they_are_on(self):
        from characters.rig.layers import composite, features_off_face
        toy = self.layer("objects", (0.5, 0.3, 0.2), (120, 190, 60, 140))
        face = self.layer("face", (0.95, 0.85, 0.8), (20, 80, 60, 120))
        eyes = self.layer("eyewhite", (0.1, 0.1, 0.1), (40, 50, 70, 80), (150, 160, 80, 90))
        parts = [toy, face, eyes]
        before = composite(parts)
        self.assertGreater(features_off_face(parts, (60, 20, 120, 80)), 0)
        self.assertEqual(eyes.alpha[155, 85], 0.0)
        self.assertEqual(eyes.alpha[45, 75], 1.0)
        np.testing.assert_allclose(toy.rgba[155, 85, :3], 0.1)
        np.testing.assert_allclose(composite(parts), before, atol=1e-5)

    def test_white_specks_of_the_tail_rim_in_the_front_hair_go_to_the_tail_but_strands_stay(self):
        from characters.rig.layers import composite, hair_specks_off
        tail = self.layer("tail", (0.95, 0.95, 0.95), (100, 180, 100, 160))
        tail.rgba[120:124, 122:124, :3] = 0.1
        strand = [(150, 152, x, x + 10) for x in range(102, 160, 12)]
        hair = self.layer("front hair", (0.1, 0.1, 0.15), (10, 90, 40, 110), (100, 103, 104, 108),
                          (120, 124, 120, 124), *strand)
        hair.rgba[120:124, 120:124, :3] = 0.95
        hidden = self.layer("headwear", (0.4, 0.2, 0.2), (60, 70, 150, 170))
        hair.rgba[63:66, 158:161] = (0.4, 0.2, 0.2, 1.0)
        parts = [tail, hair, hidden]
        before = composite(parts)
        self.assertGreater(hair_specks_off(parts), 0)
        self.assertEqual(hair.alpha[122, 122], 0.0)
        self.assertEqual(hair.alpha[64, 159], 0.0)
        self.assertEqual(hair.alpha[151, 105], 1.0)
        self.assertEqual(hair.alpha[101, 106], 1.0)
        self.assertEqual(hair.alpha[50, 70], 1.0)
        np.testing.assert_allclose(composite(parts), before, atol=1e-5)

    def test_a_sliver_an_ear_hides_in_a_sleeve_is_cleared_but_specks_that_show_stay(self):
        from characters.rig.layers import arm_specks_off, composite
        body = self.layer("topwear", (0.3, 0.3, 0.5), (110, 190, 40, 160))
        sleeve = self.layer("handwear", (0.95, 0.95, 0.95), (120, 180, 60, 120), (40, 44, 100, 110),
                            (60, 63, 20, 26), (140, 143, 150, 156))
        ear = self.layer("ears", (0.2, 0.2, 0.25), (30, 50, 90, 130))
        parts = [body, sleeve, ear]
        before = composite(parts)
        self.assertGreater(arm_specks_off(parts), 0)
        self.assertEqual(sleeve.alpha[42, 105], 0.0)
        self.assertEqual(sleeve.alpha[61, 22], 1.0)
        self.assertEqual(sleeve.alpha[141, 152], 1.0)
        self.assertEqual(sleeve.alpha[150, 90], 1.0)
        np.testing.assert_allclose(composite(parts), before, atol=1e-5)

    def test_with_the_toy_hint_eyes_of_a_toy_held_up_to_the_cheek_go_to_the_toy_but_hers_stay(self):
        from characters.rig.layers import composite, features_off_face
        toy = self.layer("objects", (0.5, 0.3, 0.2), (70, 120, 122, 170))
        face = self.layer("face", (0.95, 0.85, 0.8), (20, 80, 60, 120))
        eyes = self.layer("eyewhite", (0.1, 0.1, 0.1), (40, 50, 70, 80), (85, 90, 126, 131))
        parts = [toy, face, eyes]
        before = composite(parts)
        self.assertEqual(features_off_face(parts, (60, 20, 120, 80)), 0)
        self.assertGreater(features_off_face(parts, (60, 20, 120, 80), toy=True), 0)
        self.assertEqual(eyes.alpha[87, 128], 0.0)
        self.assertEqual(eyes.alpha[45, 75], 1.0)
        np.testing.assert_allclose(composite(parts), before, atol=1e-5)

    def test_a_toy_whose_layer_has_a_hole_under_its_eye_takes_what_shows_there(self):
        from characters.rig.layers import _toy_features, composite
        toy = self.layer("objects", (0.5, 0.3, 0.2), (70, 120, 122, 170))
        toy.rgba[85:90, 126:131, 3] = 0.0
        skin = self.layer("face", (0.95, 0.85, 0.8), (80, 96, 120, 136))
        eye = self.layer("eyewhite", (0.1, 0.1, 0.1), (86, 89, 127, 130))
        eye.rgba[85:90, 126:131, 3] = np.maximum(eye.rgba[85:90, 126:131, 3], 0.5)
        parts = [toy, skin, eye]
        before = composite(parts)
        near = np.zeros((200, 200), bool)
        near[60:130, 110:180] = True
        self.assertGreater(_toy_features(parts, near, 0.5), 0)
        self.assertEqual(toy.alpha[85, 126], 1.0)
        self.assertEqual(skin.alpha[85, 126], 0.0)
        np.testing.assert_allclose(composite(parts), before, atol=1e-5)

    def test_a_layer_grows_far_only_under_still_parts(self):
        from characters.rig.layers import grow_underlays
        torso = self.layer("topwear", (0.9, 0.9, 0.9), (40, 160, 40, 100))
        skirt = self.layer("bottomwear", (0.2, 0.2, 0.2), (40, 160, 100, 140))
        sleeve = self.layer("handwear", (0.3, 0.3, 0.8), (60, 80, 20, 40))
        grow_underlays([torso, skirt, sleeve])
        self.assertEqual(torso.alpha[100, 108], 1.0)
        self.assertEqual(torso.alpha[70, 38], 1.0)
        self.assertEqual(torso.alpha[70, 30], 0.0)

    def test_back_hair_grows_only_a_seam_under_the_body(self):
        from characters.rig.layers import grow_underlays
        hair = self.layer("back hair", (0.5, 0.3, 0.1), (40, 160, 40, 70))
        torso = self.layer("topwear", (0.9, 0.9, 0.9), (40, 160, 60, 120))
        grow_underlays([hair, torso])
        self.assertEqual(hair.alpha[100, 72], 1.0)
        self.assertEqual(hair.alpha[100, 76], 0.0)

    def test_a_plume_on_the_hat_taken_for_tail_goes_to_the_hat(self):
        from characters.rig.layers import tail_off_head
        hat = self.layer("headwear", (0.8, 0.1, 0.1), (10, 45, 60, 140))
        tail = self.layer("tail", (0.95, 0.95, 0.95), (5, 30, 140, 170), (120, 190, 150, 170), (20, 60, 185, 195))
        parts, moved = tail_off_head([tail, hat], (70, 40, 130, 80))
        self.assertEqual(moved, 25 * 30)
        self.assertEqual([q.name for q in parts], ["tail", "headwear"])
        self.assertEqual(hat.alpha[15, 150], 1.0)
        self.assertTrue(np.allclose(hat.rgba[15, 150, :3], 0.95))
        self.assertTrue(np.allclose(hat.rgba[20, 100, :3], (0.8, 0.1, 0.1)))
        self.assertEqual(tail.alpha[15, 150], 0.0)
        self.assertEqual(tail.alpha[150, 160], 1.0)
        self.assertEqual(tail.alpha[40, 190], 1.0)

    def test_a_tail_that_was_only_the_plume_goes(self):
        from characters.rig.layers import tail_off_head
        hat = self.layer("headwear", (0.8, 0.1, 0.1), (10, 45, 60, 140))
        tail = self.layer("tail", (0.95, 0.95, 0.95), (5, 30, 140, 170))
        parts, moved = tail_off_head([tail, hat], (70, 40, 130, 80))
        self.assertEqual(moved, 25 * 30)
        self.assertEqual([q.name for q in parts], ["headwear"])

    def test_a_tassel_the_art_shows_over_the_tail_stays_in_front_of_it(self):
        from characters.rig.layers import tail_alone
        ref = np.ones((200, 200, 3), np.float32)
        ref[40:160, 40:180] = 0.2
        ref[60:190, 100:140] = 0.1
        ref[70:110, 112:128] = (0.9, 0.8, 0.3)
        skirt = self.layer("bottomwear", (0.2, 0.2, 0.2), (40, 160, 40, 180), (60, 190, 100, 140))
        skirt.rgba[60:190, 100:140, :3] = 0.1
        skirt.rgba[70:110, 112:128, :3] = (0.9, 0.8, 0.3)
        tail = self.layer("tail", (0.1, 0.1, 0.1), (60, 190, 100, 140))
        tail.rgba[70:110, 112:128, :3] = 0.5
        parts, _ = tail_alone([tail, skirt], ref)
        self.assertEqual([q.name for q in parts], ["bottomwear", "tail", "bottomwear front"])
        front = parts[2]
        self.assertGreater(front.alpha[90, 120], 0.5)
        self.assertEqual(front.alpha[150, 120], 0.0)
        self.assertTrue(np.allclose(front.rgba[90, 120, :3], (0.9, 0.8, 0.3)))
        self.assertLess(tail.rgba[90, 120, :3].max(), 0.2)

    def test_a_tail_drawn_into_the_front_hair_goes_back_to_the_tail_but_the_strand_stays(self):
        from characters.rig.layers import tail_from_hair
        ref = np.ones((200, 200, 3), np.float32)
        ref[10:40, 80:120] = 0.1
        ref[40:110, 95:105] = 0.1
        ref[110:180, 60:160] = 0.4
        ref[180:195, 90:130] = 0.95
        hair = self.layer("front hair", (0.1, 0.1, 0.1), (10, 110, 95, 105), (110, 180, 60, 160))
        hair.rgba[110:180, 60:160, :3] = 0.4
        tail = self.layer("tail", (0.95, 0.95, 0.95), (180, 195, 90, 130))
        moved = tail_from_hair([tail, hair], ref, (80, 10, 120, 40))
        self.assertGreater(moved, 5000)
        self.assertEqual(tail.alpha[150, 110], 1.0)
        self.assertEqual(hair.alpha[150, 110], 0.0)
        self.assertEqual(hair.alpha[80, 100], 1.0)
        self.assertEqual(tail.alpha[80, 100], 0.0)

    def test_the_top_of_a_tail_drawn_into_the_back_hair_goes_to_the_tail(self):
        from characters.rig.layers import seal_tail, tail_from_back_hair
        hair = self.layer("back hair", (0.2, 0.2, 0.3), (10, 150, 40, 160))
        tail = self.layer("tail", (0.3, 0.3, 0.3), (120, 190, 100, 150))
        tail.rgba[150:152, 110:140, 3] = 0.4
        hair.rgba[90:120, 100:150, :3] = 0.3
        mask = np.zeros((200, 200), bool)
        mask[90:190, 100:150] = True
        parts = [hair, tail]
        self.assertEqual(tail_from_back_hair(parts, mask), 30 * 50)
        self.assertEqual(tail.alpha[100, 125], 1.0)
        self.assertEqual(hair.alpha[100, 125], 1.0)
        self.assertLess(abs(hair.rgba[100, 125, 2] - 0.3), 0.06)
        seal_tail(parts, np.full((200, 200, 3), 0.3, np.float32))
        self.assertEqual(tail.alpha[151, 125], 1.0)
        self.assertEqual(tail_from_back_hair(parts, None), 0)

    def test_what_the_tail_uncovers_by_its_root_shows_the_coat_under_it(self):
        from characters.rig.layers import back_tail_root
        coat = self.layer("bottomwear", (0.1, 0.1, 0.1), (20, 190, 20, 90))
        tail = self.layer("tail", (0.5, 0.5, 0.5), (60, 190, 80, 140))
        self.assertGreater(back_tail_root([coat, tail], (85, 62), 60), 0)
        self.assertEqual(coat.alpha[80, 100], 1.0)
        self.assertAlmostEqual(float(coat.rgba[80, 100, 0]), 0.1, places=5)
        self.assertEqual(coat.alpha[180, 130], 0.0)

    def test_a_notch_between_the_pieces_of_a_tail_is_filled_from_the_art(self):
        from characters.rig.layers import seal_tail
        ref = np.full((200, 200, 3), 0.6, np.float32)
        tail = self.layer("tail", (0.3, 0.3, 0.3), (40, 160, 60, 140))
        tail.rgba[90:110, 120:140, 3] = 0.0
        seal_tail([tail], ref)
        self.assertEqual(tail.alpha[100, 135], 1.0)
        self.assertAlmostEqual(float(tail.rgba[100, 135, 0]), 0.6, places=5)
        self.assertAlmostEqual(float(tail.rgba[60, 100, 0]), 0.3, places=5)
        self.assertEqual(tail.alpha[100, 150], 0.0)

    def test_a_stretch_of_the_tail_hidden_under_a_sleeve_joins_its_two_pieces(self):
        from characters.rig.layers import seal_tail
        ref = np.full((200, 200, 3), 0.6, np.float32)
        tail = self.layer("tail", (0.3, 0.3, 0.3), (80, 120, 20, 180))
        tail.rgba[80:120, 80:130, 3] = 0.0
        sleeve = self.layer("handwear", (0.9, 0.9, 0.9), (40, 160, 75, 135))
        seal_tail([tail, sleeve], ref)
        self.assertEqual(tail.alpha[100, 105], 1.0)
        self.assertAlmostEqual(float(tail.rgba[100, 105, 0]), 0.3, places=2)
        self.assertEqual(tail.alpha[60, 105], 0.0)

    def test_a_copy_of_the_tail_in_the_back_hair_goes_and_a_tail_behind_the_skirt_stays(self):
        from characters.rig.layers import tail_alone
        ref = np.ones((200, 200, 3), np.float32)
        ref[20:160, 40:180] = 0.3
        ref[60:190, 100:126] = 0.8
        hair = self.layer("back hair", (0.3, 0.3, 0.3), (20, 160, 40, 180))
        hair.rgba[60:160, 100:126, :3] = 0.8
        tail = self.layer("tail", (0.8, 0.8, 0.8), (60, 190, 100, 126))
        parts, repainted = tail_alone([hair, tail], ref)
        self.assertEqual([q.name for q in parts], ["back hair", "tail"])
        self.assertEqual(repainted, ["back hair"])
        shows_copy = hair.alpha[90:160, 100:126] * (hair.rgba[90:160, 100:126, 0] > 0.6)
        self.assertEqual(float(shows_copy.max()), 0.0)
        skirt = self.layer("bottomwear", (0.2, 0.2, 0.2), (100, 190, 60, 180))
        ref2 = ref.copy()
        ref2[100:190, 60:180] = 0.2
        tail2 = self.layer("tail", (0.8, 0.8, 0.8), (60, 180, 100, 160))
        parts, repainted = tail_alone([tail2, skirt], ref2)
        self.assertEqual([q.name for q in parts], ["tail", "bottomwear"])
        self.assertEqual(repainted, [])


class HiddenLegTests(unittest.TestCase):
    def test_legs_under_the_skirt_take_the_colors_of_the_legs_that_show(self):
        from characters.rig.layers import Layer, fill_hidden_legs
        legs = np.zeros((200, 100, 4), np.float32)
        legs[40:190, 30:70] = (0.4, 0.4, 0.45, 0.5)
        legs[120:190, 35:65] = (0.95, 0.9, 0.9, 1.0)
        skirt = np.zeros((200, 100, 4), np.float32)
        skirt[20:120, 10:90] = (0.2, 0.2, 0.6, 1.0)
        parts = [Layer("legwear", "legwear", legs), Layer("bottomwear", "bottomwear", skirt)]
        self.assertGreater(fill_hidden_legs(parts), 0)
        np.testing.assert_allclose(parts[0].rgba[80, 50], (0.95, 0.9, 0.9, 1.0))
        np.testing.assert_allclose(parts[0].rgba[150, 50], (0.95, 0.9, 0.9, 1.0))
        self.assertEqual(parts[0].alpha[10, 50], 0.0)


class EyePairTests(unittest.TestCase):
    def test_the_open_eye_of_a_wink_takes_its_side(self):
        from characters.rig.layers import Layer, split_pairs
        rgba = np.zeros((100, 200, 4), np.float32)
        rgba[40:50, 40:60, 3] = 1
        arms = np.zeros((100, 200, 4), np.float32)
        arms[60:90, 20:40, 3] = 1
        parts = split_pairs([Layer("irides", "irides", rgba), Layer("handwear", "handwear", arms)], 100)
        self.assertEqual([(p.name, p.side) for p in parts], [("irides.left", "left"), ("handwear", None)])


class ObjectPieceTests(unittest.TestCase):
    def test_a_fan_in_one_hand_and_a_purse_at_the_waist_part_ways(self):
        from characters.rig.layers import Layer, split_objects
        from characters.rig.skeleton import holding_side
        rgba = np.zeros((200, 200, 4), np.float32)
        rgba[20:60, 20:60, 3] = 1
        rgba[140:180, 140:180, 3] = 1
        rgba[62:64, 62:64, 3] = 1
        pieces = split_objects([Layer("objects", "objects", rgba)])
        self.assertEqual([p.name for p in pieces], ["objects", "objects2"])
        self.assertEqual(pieces[0].alpha[63, 63], 1.0)
        self.assertEqual(pieces[1].alpha[63, 63], 0.0)
        arms = {"left": {"wrist": (10, 70), "tip": (30, 60)}, "right": {"wrist": (190, 20), "tip": (180, 10)}}
        lm = {"arms": arms, "hands": {}}
        self.assertEqual(holding_side(pieces[0], lm, 20), "left")
        self.assertIsNone(holding_side(pieces[1], lm, 20))
        lone = {"arms": {"single": {"shoulder": (100, 100), "elbow": (150, 130), "hand": (150, 150), "wrist": None}},
                "hands": {}}
        self.assertEqual(holding_side(pieces[1], lone, 20), "single")


class ClaspedHandTests(unittest.TestCase):
    def hand(self, side, box):
        from characters.rig.layers import Layer
        rgba = np.zeros((100, 100, 4), np.float32)
        y0, y1, x0, x1 = box
        rgba[y0:y1, x0:x1] = 1
        return Layer(f"hand.{side}", "hand", rgba, side)

    def test_a_hand_over_the_other_counts_as_clasped_and_hands_apart_do_not(self):
        from characters.rig.build import hands_clasped
        self.assertTrue(hands_clasped([self.hand("left", (40, 60, 30, 50)), self.hand("right", (40, 60, 40, 60))]))
        self.assertFalse(hands_clasped([self.hand("left", (40, 60, 10, 30)), self.hand("right", (40, 60, 60, 80))]))
        self.assertFalse(hands_clasped([self.hand("left", (40, 60, 30, 50))]))

    def test_clasped_hands_keep_arms_and_shoulders_together(self):
        from characters.rig import params
        names = ["shoulder.left", "arm.left", "forearm.left"]
        for together, factor in ((False, params.ARM_SWING), (True, params.ARM_SWING * params.TWO_HANDED_SWING)):
            _, drivers, _ = params.build({"faceWidth": 100.0, "twoHanded": together}, names)
            keys = {d["param"]: d["keys"][-1][1] for d in drivers}
            self.assertAlmostEqual(keys["Shoulder.left"], -7.0 * factor)
            self.assertAlmostEqual(keys["Arm.left"], params.ARM_RANGES["left"][0] * factor)


class FaceHandTests(unittest.TestCase):
    def test_a_hand_on_the_face_counts_and_one_beside_it_does_not(self):
        from characters.rig.build import hands_at_face
        from characters.rig.layers import Layer
        face = np.zeros((100, 100, 4), np.float32)
        face[20:60, 30:70] = 1
        hands = []
        for side, x0 in (("left", 60), ("right", 75)):
            rgba = np.zeros((100, 100, 4), np.float32)
            rgba[40:60, x0:x0 + 20] = 1
            hands.append(Layer(f"hand.{side}", "hand", rgba, side))
        self.assertEqual(hands_at_face([Layer("face", "face", face)] + hands), ["left"])

    def test_the_arm_of_a_hand_on_the_face_keeps_still(self):
        from characters.rig import params
        names = ["shoulder.right", "arm.right", "forearm.right", "shoulder.left", "arm.left"]
        _, drivers, _ = params.build({"faceWidth": 100.0, "faceHands": ["right"]}, names)
        keys = {d["param"]: d["keys"][-1][1] for d in drivers}
        still = params.ARM_SWING * params.FACE_HAND_SWING
        self.assertAlmostEqual(keys["Arm.right"], params.ARM_RANGES["right"][0] * still)
        self.assertAlmostEqual(keys["Shoulder.right"], -7.0 * still)
        self.assertAlmostEqual(keys["Arm.left"], params.ARM_RANGES["left"][0] * params.ARM_SWING)


class BodyHandTests(unittest.TestCase):
    def test_a_hand_on_the_clothes_counts_and_one_over_the_stage_does_not(self):
        from characters.rig.build import hands_on_body
        from characters.rig.layers import Layer
        top = np.zeros((100, 100, 4), np.float32)
        top[30:90, 20:60] = 1
        parts = [Layer("topwear", "topwear", top)]
        for side, x0 in (("left", 25), ("right", 70)):
            sleeve = np.zeros((100, 100, 4), np.float32)
            sleeve[10:50, x0:x0 + 20] = 1
            hand = np.zeros((100, 100, 4), np.float32)
            hand[50:70, x0:x0 + 20] = 1
            parts += [Layer(f"handwear.{side}", "handwear", sleeve, side), Layer(f"hand.{side}", "hand", hand, side)]
        self.assertEqual(hands_on_body(parts), ["left"])

    def test_a_long_sleeve_lying_on_the_coat_counts_though_its_hand_is_up_in_the_air(self):
        from characters.rig.build import hands_on_body
        from characters.rig.layers import Layer
        coat = np.zeros((100, 100, 4), np.float32)
        coat[20:100, 20:80] = 1
        sleeve = np.zeros((100, 100, 4), np.float32)
        sleeve[30:90, 50:75] = 1
        hand = np.zeros((100, 100, 4), np.float32)
        hand[5:20, 80:95] = 1
        parts = [Layer("topwear", "topwear", coat), Layer("handwear.right", "handwear", sleeve, "right"),
                 Layer("hand.right", "hand", hand, "right")]
        self.assertEqual(hands_on_body(parts), ["right"])

    def test_a_swing_hint_scales_a_gesture_lead_only_when_it_names_it(self):
        from characters.rig import params
        names = ["arm.right", "forearm.right"]
        for swing, factor in (({"Arm": 0.2}, 1.0), ({"Lift.right": 0.1}, 0.1)):
            _, drivers, _ = params.build({"faceWidth": 100.0}, names, swing=swing)
            keys = {d["param"]: d["keys"][-1][1] for d in drivers}
            self.assertAlmostEqual(keys["Lift.right"], params.LIFT_RANGE * factor)

    def test_the_arm_of_a_hand_on_the_body_sways_less(self):
        from characters.rig import params
        names = ["shoulder.right", "arm.right", "forearm.right", "shoulder.left", "arm.left"]
        _, drivers, _ = params.build({"faceWidth": 100.0, "bodyHands": ["right"]}, names)
        keys = {d["param"]: d["keys"][-1][1] for d in drivers}
        still = params.ARM_SWING * params.BODY_HAND_SWING
        self.assertAlmostEqual(keys["Arm.right"], params.ARM_RANGES["right"][0] * still)
        self.assertAlmostEqual(keys["Shoulder.right"], -7.0 * still)
        self.assertAlmostEqual(keys["Arm.left"], params.ARM_RANGES["left"][0] * params.ARM_SWING)

    def test_the_cuff_a_hand_came_out_of_is_lined_where_the_hand_covered_it(self):
        from characters.rig.hands import _line_cuff
        arm = np.zeros((100, 100, 4), np.float32)
        arm[0:60, 20:60] = (0.3, 0.1, 0.4, 1.0)
        inside = np.zeros((100, 100), bool)
        inside[50:80, 30:50] = True
        arm[..., 3] = np.where(inside, 0.0, arm[..., 3])
        _line_cuff(arm, inside, 40)
        self.assertEqual(arm[55, 40, 3], 1.0)
        self.assertTrue(np.allclose(arm[55, 40, :3], (0.3, 0.1, 0.4), atol=0.02))
        self.assertEqual(arm[70, 40, 3], 0.0)

    def test_the_other_sleeve_gives_up_the_hand_by_where_it_is_drawn(self):
        from characters.rig.hands import clear_ghosts
        from characters.rig.layers import Layer
        mask = np.zeros((60, 60), bool)
        mask[20:40, 20:40] = True
        for above in (True, False):
            arm = np.zeros((60, 60, 4), np.float32)
            arm[0:20, 20:40] = (0.2, 0.2, 0.6, 1.0)
            other = np.zeros((60, 60, 4), np.float32)
            other[10:50, 10:50] = (0.6, 0.2, 0.2, 1.0)
            other[20:40, 20:40, :3] = (0.95, 0.8, 0.7)
            sleeve, own = Layer("handwear.right", "handwear", other, "right"), Layer("handwear.left", "handwear", arm, "left")
            parts = [own, sleeve] if above else [sleeve, own]
            clear_ghosts(parts, mask, keep="handwear.left")
            if above:
                self.assertEqual(sleeve.alpha[30, 30], 0.0)
            else:
                self.assertEqual(sleeve.alpha[30, 30], 1.0)
                self.assertGreater(sleeve.rgba[30, 30, 0] - sleeve.rgba[30, 30, 2], 0.3)

    def test_knuckles_the_front_hair_drew_go_to_the_hand(self):
        from characters.rig.hands import bits_in_hair
        from characters.rig.layers import Layer, composite
        skin, blue = (0.95, 0.8, 0.7), (0.3, 0.3, 0.8)
        hand = np.zeros((100, 100, 4), np.float32)
        hand[40:60, 40:60] = (*skin, 1.0)
        hair = np.zeros((100, 100, 4), np.float32)
        hair[30:70, 62:70] = (*blue, 1.0)
        hair[48:52, 62:65] = (0.85, 0.65, 0.55, 1.0)
        mask = hand[..., 3] > 0.5
        parts = [Layer("hand.right", "hand", hand, "right"), Layer("front hair", "front hair", hair)]
        before = composite(parts)
        self.assertEqual(bits_in_hair(parts, parts[0], mask), 12)
        self.assertEqual(parts[1].alpha[50, 63], 0.0)
        self.assertEqual(parts[1].alpha[50, 67], 1.0)
        self.assertTrue(np.allclose(composite(parts), before, atol=1e-5))


    def test_a_fists_creases_the_front_hair_drew_go_to_the_hand_though_redder_than_its_skin(self):
        from characters.rig.hands import bits_in_hair
        from characters.rig.layers import Layer
        hand = np.zeros((100, 100, 4), np.float32)
        hand[40:60, 40:60] = (0.98, 0.9, 0.85, 1.0)
        hair = np.zeros((100, 100, 4), np.float32)
        hair[30:70, 62:70] = (0.3, 0.3, 0.8, 1.0)
        hair[44:58, 62:65] = (0.97, 0.88, 0.84, 1.0)
        hair[50:52, 62:65] = (0.78, 0.45, 0.46, 1.0)
        hair[35:38, 62:65] = (0.8, 0.5, 0.9, 1.0)
        parts = [Layer("hand.right", "hand", hand, "right"), Layer("front hair", "front hair", hair)]
        # The two knuckle bits (18 px each) with the crease between them would be one piece over the 40 px limit.
        self.assertEqual(bits_in_hair(parts, parts[0], hand[..., 3] > 0.5), 42)
        self.assertEqual(parts[1].alpha[51, 63], 0.0)
        self.assertEqual(parts[1].alpha[36, 63], 1.0)


class BackHairOnBodyTests(unittest.TestCase):
    def test_hair_beside_the_body_follows_it_and_the_curls_farther_out_swing(self):
        from characters.rig.skeleton import back_hair_on_body
        outside = np.zeros((200, 200))
        outside[:, :100] = np.arange(100, 0, -1)[None, :]
        lm = {"faceWidth": 100.0, "face": (80, 0, 120, 40), "waist": (100, 150)}
        vertices = np.array([[100.0, 100.0], [60.0, 100.0], [10.0, 100.0]])
        influences = [("hairTop", np.zeros(3)), ("hairBack1", np.ones(3)), ("hairBack2", np.zeros(3))]
        out = dict(back_hair_on_body(influences, vertices, outside, lm))
        self.assertAlmostEqual(out["chest"][0], 1.0)
        self.assertAlmostEqual(out["hairBack1"][0], 0.0)
        self.assertGreater(out["hairBack1"][1], 0.0)
        self.assertLess(out["hairBack1"][1], 1.0)
        self.assertAlmostEqual(out["hairBack1"][2], 1.0)
        self.assertTrue(np.allclose(sum(w for _, w in back_hair_on_body(influences, vertices, outside, lm)), 1.0))


class LockOnBodyTests(unittest.TestCase):
    def test_a_lock_on_the_body_swings_less(self):
        from characters.rig import params
        for share in (0.0, 1.0):
            _, drivers, _ = params.build({"faceWidth": 100.0, "lockOnBody": share,
                                          "lock": {"root": (50, 10), "mid": (50, 40), "end": 80.0}}, ["lock1", "lock2"])
            keys = {d["param"]: d["keys"][-1][1] for d in drivers}
            self.assertAlmostEqual(keys["HairLock2"], -params.HAIR_LOCK[1] * (1 - params.LOCK_ON_BODY * share))

    def test_the_share_counts_the_lock_over_the_body_not_over_the_back_hair(self):
        from characters.rig.build import lock_on_body
        from characters.rig.layers import Layer

        def layer(name, tag, box):
            rgba = np.zeros((100, 100, 4), np.float32)
            y0, y1, x0, x1 = box
            rgba[y0:y1, x0:x1] = 1
            return Layer(name, tag, rgba)
        parts = [layer("back hair", "back hair", (0, 100, 0, 100)), layer("topwear", "topwear", (0, 100, 40, 60)),
                 layer("front hair", "front hair", (0, 100, 50, 70))]
        self.assertAlmostEqual(lock_on_body(parts, {"face": (40, 0, 60, 20), "chin": 20.0}), 0.5)


class PropHintTests(unittest.TestCase):
    def test_a_prop_follows_the_hand_unless_it_names_a_body_bone(self):
        from characters.rig.build import prop_hint
        hints = {"props": {"idle": [[0.1, 0.2]], "boost": {"points": [[0.3, 0.4]], "follow": "chest"}}}
        self.assertEqual(prop_hint(hints, "idle"), ([[0.1, 0.2]], None))
        self.assertEqual(prop_hint(hints, "boost"), ([[0.3, 0.4]], "chest"))
        self.assertEqual(prop_hint(hints, "cruise"), (None, None))
        self.assertEqual(prop_hint(hints, None), (None, None))
        with self.assertRaises(ValueError):
            prop_hint({"props": {"idle": {"points": [], "follow": "tail1"}}}, "idle")


class LayerTests(unittest.TestCase):
    def test_a_layer_the_face_covers_entirely_is_dropped(self):
        from characters.rig.layers import Layer, drop_empty, reproject
        face = np.zeros((40, 40, 4), np.float32)
        face[5:35, 5:35] = 1
        nose = np.zeros((40, 40, 4), np.float32)
        nose[18:20, 18:20, 3] = 0.2
        parts = [Layer("face", "face", face), Layer("nose", "nose", nose)]
        reproject(parts, np.full((40, 40, 3), 0.5, np.float32))
        self.assertEqual([p.name for p in drop_empty(parts)], ["face"])

    def test_a_held_prop_leaves_the_layers_that_draw_it_but_not_what_hides_behind_it(self):
        from characters.rig.layers import Layer, take_prop

        def layer(name, *boxes):
            rgba = np.zeros((40, 40, 4), np.float32)
            for y0, y1, x0, x1 in boxes:
                rgba[y0:y1, x0:x1] = 1
            return Layer(name, name, rgba)
        body = layer("topwear", (0, 40, 15, 40), (15, 40, 0, 15))
        parts = [layer("back hair", (5, 15, 5, 15)), body, layer("face", (15, 25, 5, 15), (30, 35, 30, 35))]
        mask = np.zeros((40, 40), bool)
        mask[5:25, 5:15] = True
        mask[2:5, 5:15] = True
        parts = take_prop(parts, mask, np.full((40, 40, 3), 0.5, np.float32), grow=0, reach=2)
        self.assertEqual([p.name for p in parts], ["back hair", "topwear", "prop", "face"])
        self.assertEqual(parts[2].tag, "objects")
        self.assertTrue((parts[2].alpha[mask] == 1).all())
        self.assertEqual(parts[0].alpha[10, 10], 0.0)
        self.assertEqual(parts[3].alpha[20, 10], 0.0)
        self.assertEqual(parts[1].alpha[20, 10], 1.0)
        self.assertEqual(parts[3].alpha[32, 32], 1.0)
        self.assertEqual(parts[2].alpha[3, 10], 1.0)

    def test_a_hat_drawn_into_the_top_goes_to_the_head_and_a_tossed_one_is_set_back_on_it(self):
        from characters.rig.layers import Layer, lift_hats

        def layer(name, tag, *boxes):
            rgba = np.zeros((300, 200, 4), np.float32)
            for y0, y1, x0, x1 in boxes:
                rgba[y0:y1, x0:x1] = 1
            return Layer(name, tag, rgba)
        face = (80, 100, 120, 140)
        for gap, seated in ((0, False), (30, True)):
            hair = layer("front hair", "front hair", (90, 110, 70, 130))
            top = layer("topwear", "topwear", (150, 250, 60, 140), (50 - gap, 90 - gap, 70, 130))
            parts, lifted, moved = lift_hats([layer("face", "face", (100, 140, 80, 120)), top, hair], face)
            self.assertEqual(lifted, 1)
            names = [q.name for q in parts]
            hat = parts[names.index("hat")]
            self.assertEqual(hat.tag, "headwear")
            self.assertEqual(top.alpha[60 - gap, 100], 0.0)
            self.assertEqual(top.alpha[200, 100], 1.0)
            self.assertEqual(names.index("hat"), 3 if seated else 2)
            ys = np.nonzero(hat.alpha[:, 100] > 0.5)[0]
            self.assertGreaterEqual(ys.max(), 90 + (10 if seated else -1))
            self.assertEqual(bool(moved.any()), seated)
            if seated:
                self.assertTrue(moved[60 - gap, 100] and moved[ys.max(), 100])

    def test_a_halo_floating_above_the_head_stays_where_the_art_draws_it(self):
        from characters.rig.layers import Layer, lift_hats

        def layer(name, tag, *boxes):
            rgba = np.zeros((300, 200, 4), np.float32)
            for y0, y1, x0, x1 in boxes:
                rgba[y0:y1, x0:x1] = 1
            return Layer(name, tag, rgba)
        ring = ((10, 13, 30, 170), (57, 60, 30, 170), (13, 57, 30, 33), (13, 57, 167, 170))
        top = layer("topwear", "topwear", (150, 250, 60, 140), *ring)
        hair = layer("front hair", "front hair", (90, 110, 70, 130))
        parts, lifted, moved = lift_hats([layer("face", "face", (100, 140, 80, 120)), top, hair], (80, 100, 120, 140))
        self.assertEqual(lifted, 1)
        self.assertEqual([q.name for q in parts], ["face", "topwear", "hat", "front hair"])
        hat = parts[2]
        self.assertEqual(hat.alpha[11, 100], 1.0)
        self.assertEqual(hat.alpha[35, 31], 1.0)
        self.assertEqual(hat.alpha[35, 100], 0.0)
        self.assertEqual(top.alpha[11, 100], 0.0)
        self.assertFalse(moved.any())

    def test_a_robe_front_drawn_into_the_arm_layer_goes_to_the_body_up_to_the_ink_line(self):
        from characters.rig.layers import Layer, split_body_from_arms
        ref = np.ones((200, 200, 3), np.float32)
        ref[60:190, 80:100] = 0.3
        ref[60:190, 100:102] = 0.0
        ref[60:190, 102:150] = 0.6
        rgba = np.zeros((200, 200, 4), np.float32)
        rgba[60:190, 80:150, 3] = 1
        arm = Layer("handwear.right", "handwear", rgba, "right")
        arms = {"left": {"shoulder": (40, 60), "elbow": (35, 120), "wrist": (32, 180)},
                "right": {"shoulder": (140, 60), "elbow": (135, 120), "wrist": (132, 180)}}
        parts, moved = split_body_from_arms([arm], arms, ref, (75, 10, 105, 40))
        self.assertEqual([q.name for q in parts], ["handwear.right", "handwear.right body"])
        self.assertGreater(moved, 1000)
        self.assertEqual(parts[1].tag, "topwear")
        self.assertEqual(parts[1].alpha[120, 90], 1.0)
        self.assertEqual(parts[0].alpha[120, 90], 0.0)
        self.assertEqual(parts[0].alpha[120, 125], 1.0)
        self.assertEqual(parts[1].alpha[120, 125], 0.0)

    def test_hair_painted_behind_a_held_doll_goes_with_the_doll(self):
        from characters.rig.layers import Layer, take_prop
        hair = np.zeros((80, 80, 4), np.float32)
        hair[10:30, 10:30] = 1
        hair[50:80, 0:80] = 1
        hair[28:34, 12:14] = 1
        face = np.zeros((80, 80, 4), np.float32)
        face[12:28, 12:28] = 1
        mask = np.zeros((80, 80), bool)
        mask[12:28, 12:28] = True
        parts = take_prop([Layer("back hair", "back hair", hair), Layer("face", "face", face)], mask,
                          np.full((80, 80, 3), 0.5, np.float32), grow=0, reach=6)
        hair_left, prop, face_left = parts
        self.assertEqual(prop.name, "prop")
        self.assertEqual(hair_left.alpha[11, 11], 0.0)
        self.assertEqual(hair_left.alpha[33, 13], 0.0)
        self.assertEqual(hair_left.alpha[60, 40], 1.0)
        self.assertEqual(prop.alpha[11, 11], 1.0)
        self.assertEqual(prop.alpha[33, 13], 1.0)
        self.assertEqual(face_left.alpha[20, 20], 0.0)

class ParticleTests(unittest.TestCase):
    def test_every_kind_emits_and_draws(self):
        from characters.reference.effects import PARTICLES, Particles
        for kind in PARTICLES:
            p = Particles(kind, (0, 0, 600, 900), accent="#4D6BFE")
            for _ in range(240):
                p.update(1 / 60, 0.0 if kind == "zzz" else 1.0)
            self.assertTrue(p.items, kind)
            rows = len(p.dots(True)) + len(p.dots(False))
            glyphs = len(p.glyphs(True)) + len(p.glyphs(False))
            self.assertTrue(glyphs == len(p.items) if PARTICLES[kind]["look"] == "glyph" else rows > 0, kind)

    def test_sleepy_kinds_drift_only_at_rest(self):
        from characters.reference.effects import Particles
        p = Particles("zzz", (0, 0, 600, 900))
        for _ in range(300):
            p.update(1 / 60, 1.0)
        self.assertFalse(p.items)

    def test_unknown_kinds_are_petals(self):
        from characters.reference.effects import Particles
        self.assertEqual(Particles("lasers", (0, 0, 10, 10)).kind, "petals")
