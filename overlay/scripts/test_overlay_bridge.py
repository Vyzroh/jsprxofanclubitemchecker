import ctypes
import json
import os
import sys
import time
import unittest


REPO_ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
SRC_DIR = os.path.join(REPO_ROOT, "src")
RUNTIME_DIR = os.path.join(REPO_ROOT, "runtime")
LUA_DLL = os.path.join(RUNTIME_DIR, "lua51.dll")
BRIDGE_LUA = os.path.join(SRC_DIR, "OverlayBridge.lua")

LUA_GLOBALSINDEX = -10002


class LuaHost:
    def __init__(self):
        if hasattr(os, "add_dll_directory"):
            os.add_dll_directory(RUNTIME_DIR)
        ctypes.windll.kernel32.SetDllDirectoryW(RUNTIME_DIR)
        self.lib = ctypes.CDLL(LUA_DLL)

        self.lib.luaL_newstate.restype = ctypes.c_void_p
        self.lib.luaL_openlibs.argtypes = [ctypes.c_void_p]
        self.lib.luaL_loadbuffer.argtypes = [
            ctypes.c_void_p,
            ctypes.c_char_p,
            ctypes.c_size_t,
            ctypes.c_char_p,
        ]
        self.lib.luaL_loadbuffer.restype = ctypes.c_int
        self.lib.luaL_loadfile.argtypes = [ctypes.c_void_p, ctypes.c_char_p]
        self.lib.luaL_loadfile.restype = ctypes.c_int
        self.lib.lua_getfield.argtypes = [ctypes.c_void_p, ctypes.c_int, ctypes.c_char_p]
        self.lib.lua_pushlstring.argtypes = [ctypes.c_void_p, ctypes.c_char_p, ctypes.c_size_t]
        self.lib.lua_pcall.argtypes = [ctypes.c_void_p, ctypes.c_int, ctypes.c_int, ctypes.c_int]
        self.lib.lua_pcall.restype = ctypes.c_int
        self.lib.lua_tolstring.argtypes = [ctypes.c_void_p, ctypes.c_int, ctypes.POINTER(ctypes.c_size_t)]
        self.lib.lua_tolstring.restype = ctypes.c_void_p
        self.lib.lua_settop.argtypes = [ctypes.c_void_p, ctypes.c_int]
        self.lib.lua_close.argtypes = [ctypes.c_void_p]

        self._prev_cwd = os.getcwd()
        os.chdir(SRC_DIR)
        self.L = self.lib.luaL_newstate()
        if not self.L:
            raise RuntimeError("luaL_newstate returned NULL")
        self.lib.luaL_openlibs(self.L)

        if not os.path.exists(BRIDGE_LUA):
            raise FileNotFoundError(f"Missing bridge script: {BRIDGE_LUA}")

        rc = self.lib.luaL_loadfile(self.L, BRIDGE_LUA.encode("utf-8"))
        if rc != 0:
            raise RuntimeError(f"luaL_loadfile failed: {self._pop_string()}")
        rc = self.lib.lua_pcall(self.L, 0, 0, 0)
        if rc != 0:
            raise RuntimeError(f"OverlayBridge.lua bootstrap failed: {self._pop_string()}")

    def _pop_string(self):
        sz = ctypes.c_size_t(0)
        ptr = self.lib.lua_tolstring(self.L, -1, ctypes.byref(sz))
        val = ctypes.string_at(ptr, sz.value).decode("utf-8", errors="replace") if ptr else ""
        self.lib.lua_settop(self.L, 0)
        return val

    def dispatch(self, payload: dict) -> dict:
        encoded = json.dumps(payload).encode("utf-8")
        self.lib.lua_getfield(self.L, LUA_GLOBALSINDEX, b"OverlayBridge_Dispatch")
        self.lib.lua_pushlstring(self.L, encoded, len(encoded))
        rc = self.lib.lua_pcall(self.L, 1, 1, 0)
        out = self._pop_string()
        if rc != 0:
            raise AssertionError(f"OverlayBridge_Dispatch Lua error: {out}")
        return json.loads(out)

    def eval_lua(self, code: str) -> str:
        raw = code.encode("utf-8")
        rc = self.lib.luaL_loadbuffer(self.L, raw, len(raw), b"test_chunk")
        if rc != 0:
            raise AssertionError(f"luaL_loadbuffer error: {self._pop_string()}")
        rc = self.lib.lua_pcall(self.L, 0, 1, 0)
        out = self._pop_string()
        if rc != 0:
            raise AssertionError(f"Lua chunk error: {out}")
        return out

    def close(self):
        if self.L:
            self.lib.lua_close(self.L)
            self.L = None
        os.chdir(self._prev_cwd)


RING_AND_CHARM_BUILD_XML = """<?xml version="1.0" encoding="UTF-8"?>
<PathOfBuilding2>
  <Build level="85" targetVersion="0_1" className="Monk" ascendClassName="Invoker" mainSocketGroup="1"/>
  <Tree activeSpec="1">
    <Spec title="Default" treeVersion="0_1" classId="0" ascendClassId="1" nodes=""/>
  </Tree>
  <Skills activeSkillSet="1">
    <SkillSet id="1" title="Default">
      <Skill enabled="true" slot="" mainActiveSkill="1" label="">
        <Gem nameSpec="Ice Strike" level="20" quality="0" enabled="true" skillId="Metadata/Items/Gems/SkillGemIceStrike"/>
      </Skill>
    </SkillSet>
  </Skills>
  <Items activeItemSet="1">
    <Item id="1">Rarity: RARE
Bramble Finger
Gold Ring
Item Level: 75
Implicits: 1
10% increased Rarity of Items found
+40 to maximum Life
+15% to Fire Resistance</Item>
    <Item id="2">Rarity: RARE
Beast Tether
Rawhide Belt
Item Level: 75
Implicits: 2
Has 2 Charm Slots
32% increased Life Recovery from Flasks
+50 to maximum Life</Item>
    <Item id="3">Rarity: MAGIC
Dousing Thawing Charm of the Bear
Thawing Charm
Item Level: 75
Implicits: 1
Used when you become Frozen
25% increased Duration</Item>
    <ItemSet id="1" title="Default" weaponSet="1">
      <Slot name="Ring 1" itemId="1"/>
      <Slot name="Belt" itemId="2"/>
      <Slot name="Charm 1" itemId="3"/>
    </ItemSet>
  </Items>
  <Config activeConfigSet="1">
    <ConfigSet id="1" title="Default"/>
  </Config>
</PathOfBuilding2>"""


WAND_FOCUS_BUILD_XML = """<?xml version="1.0" encoding="UTF-8"?>
<PathOfBuilding2>
  <Build level="70" targetVersion="0_1" className="Witch" ascendClassName="Stormweaver" mainSocketGroup="1"/>
  <Tree activeSpec="1">
    <Spec title="Default" treeVersion="0_1" classId="3" ascendClassId="1" nodes=""/>
  </Tree>
  <Skills activeSkillSet="1">
    <SkillSet id="1" title="Default"/>
  </Skills>
  <Items activeItemSet="1">
    <Item id="1">Rarity: RARE
Gale Song
Attuned Wand
Item Level: 70
Implicits: 0
+25% increased Spell Damage
+35 to maximum Mana</Item>
    <Item id="2">Rarity: RARE
Empyrean Ward
Engraved Focus
Energy Shield: 60
Item Level: 70
Implicits: 0
+40 to maximum Energy Shield
+20% to Cold Resistance</Item>
    <ItemSet id="1" title="Default" weaponSet="1">
      <Slot name="Weapon 1" itemId="1"/>
      <Slot name="Weapon 2" itemId="2"/>
    </ItemSet>
  </Items>
  <Config activeConfigSet="1">
    <ConfigSet id="1" title="Default"/>
  </Config>
</PathOfBuilding2>"""


BRACE_LINKED_LOADOUTS_XML = """<?xml version="1.0" encoding="UTF-8"?>
<PathOfBuilding2>
  <Build level="85" targetVersion="0_1" className="Monk" ascendClassName="Invoker" mainSocketGroup="1"/>
  <Tree activeSpec="1">
    <Spec title="Act 1-3 {1}" treeVersion="0_1" classId="0" ascendClassId="1" nodes=""/>
    <Spec title="Endgame {2}" treeVersion="0_1" classId="0" ascendClassId="1" nodes=""/>
  </Tree>
  <Skills activeSkillSet="1">
    <SkillSet id="1" title="Leveling Skills {1}">
      <Skill enabled="true" mainActiveSkill="1">
        <Gem nameSpec="Ice Strike" level="5" quality="0" enabled="true"/>
      </Skill>
    </SkillSet>
    <SkillSet id="2" title="Endgame Skills {2}">
      <Skill enabled="true" mainActiveSkill="1">
        <Gem nameSpec="Tempest Flurry" level="20" quality="20" enabled="true"/>
      </Skill>
    </SkillSet>
  </Skills>
  <Items activeItemSet="1">
    <Item id="1">Rarity: RARE
Act Ring
Ruby Ring
Implicits: 1
+20% to Fire Resistance
+25 to maximum Life</Item>
    <Item id="2">Rarity: RARE
Endgame Ring
Ruby Ring
Implicits: 1
+30% to Fire Resistance
+110 to maximum Life</Item>
    <ItemSet id="1" title="Act Gear {1}" weaponSet="1">
      <Slot name="Ring 1" itemId="1"/>
    </ItemSet>
    <ItemSet id="2" title="Endgame Gear {2}" weaponSet="1">
      <Slot name="Ring 1" itemId="2"/>
    </ItemSet>
  </Items>
  <Config activeConfigSet="1">
    <ConfigSet id="1" title="Act Config {1}"/>
    <ConfigSet id="2" title="Endgame Config {2}"/>
  </Config>
</PathOfBuilding2>"""


UNSYNCED_MULTITREE_XML = """<?xml version="1.0" encoding="UTF-8"?>
<PathOfBuilding2>
  <Build level="80" targetVersion="0_1" className="Monk" ascendClassName="Invoker" mainSocketGroup="1"/>
  <Tree activeSpec="1">
    <Spec title="Leveling" treeVersion="0_1" classId="0" ascendClassId="1" nodes=""/>
    <Spec title="Crit Swap" treeVersion="0_1" classId="0" ascendClassId="1" nodes=""/>
  </Tree>
  <Skills activeSkillSet="1">
    <SkillSet id="1" title="Default"/>
  </Skills>
  <Items activeItemSet="1">
    <ItemSet id="1" title="Default" weaponSet="1"/>
  </Items>
  <Config activeConfigSet="1">
    <ConfigSet id="1" title="Default"/>
  </Config>
</PathOfBuilding2>"""


class OverlayBridgeTests(unittest.TestCase):
    host = None

    @classmethod
    def setUpClass(cls):
        cls.host = LuaHost()

    @classmethod
    def tearDownClass(cls):
        if cls.host is not None:
            cls.host.close()

    def test_1_ping_and_zlib_gzip_inflate_roundtrip(self):
        res = self.host.dispatch({"action": "ping"})
        self.assertTrue(res["ok"])
        self.assertTrue(res.get("version"))
        self.assertNotIn(res.get("version"), ("?", "unknown"))
        self.assertTrue(res.get("treeVersion"))

        roundtrip = self.host.eval_lua(
            """
            local sample = string.rep("PathOfBuilding2-Spirit-Runes-Presence-1234567890!", 20)
            local z = Deflate(sample, false)
            local uz = Inflate(z)
            local g = Deflate(sample, true)
            local ug = Inflate(g)
            if uz ~= sample or ug ~= sample then
                return "MISMATCH"
            end
            return "ROUNDTRIP_OK"
            """
        )
        self.assertEqual(roundtrip, "ROUNDTRIP_OK")

    def test_2_evaluate_poe2_rune_armour_and_spirit_sceptre(self):
        self.host.dispatch({"action": "load_build_xml", "xml": RING_AND_CHARM_BUILD_XML, "buildName": "MonkTest"})
        armour_raw = """Item Class: Body Armours
Rarity: RARE
Empyrean Shell
Raider Plate
--------
Quality: +20% (augmented)
Armour: 240 (augmented)
--------
Requires: Level 11, 21 Str
--------
Sockets: S S
--------
Item Level: 65
--------
+12% to Fire Resistance (rune)
--------
+65 to maximum Life (desecrated)
99% increased Imaginary Stat
--------
Corrupted"""
        res = self.host.dispatch({"action": "evaluate_item", "rawItemText": armour_raw, "qualityMode": "actual"})
        self.assertTrue(res["ok"])
        self.assertEqual(res["kind"], "equippable")
        self.assertEqual(res["itemCard"]["unparsedModCount"], 1)
        self.assertGreaterEqual(len(res["itemCard"]["sections"]), 4)
        header_lines = ["".join(sp["text"] for sp in ln["spans"]) for ln in res["itemCard"]["sections"][0]["lines"]]
        self.assertEqual(header_lines, ["Empyrean Shell", "Raider Plate"])

        all_text = []
        for sec in res["itemCard"]["sections"]:
            self.assertGreater(len(sec["lines"]), 0)
            for line in sec["lines"]:
                line_str = "".join(sp["text"] for sp in line["spans"])
                self.assertFalse(line_str.startswith("Tip:"), f"Unexpected PoB Tip line leaked: {line_str}")
                for span in line["spans"]:
                    self.assertNotIn("^x", span["text"])
                    self.assertNotIn("^7", span["text"])
                    self.assertRegex(span["color"], r"^#[0-9A-Fa-f]{6}$")
                    all_text.append(span["text"])
        self.assertTrue(any("Empyrean Shell" in t for t in all_text))

        stats_by_key = {s["key"]: s for s in res["candidates"][0]["sidebarStats"]}
        for required_key in ("Spirit", "Life", "FireResist", "Str", "Dex", "Int", "Evasion"):
            self.assertIn(required_key, stats_by_key)
            self.assertNotEqual(stats_by_key[required_key]["labelColor"], "#FFFFFF", f"{required_key} lost its PoB2 color")

        distinct_groups = {s["group"] for s in res["candidates"][0]["sidebarStats"]}
        self.assertGreaterEqual(len(distinct_groups), 6)

        sceptre_raw = """Item Class: Sceptres
Rarity: RARE
Soul Beacon
Rattling Sceptre
Spirit: 100
Item Level: 45
Grants Skill: Level 12 Skeletal Warrior Minion
+22% increased Spirit"""
        sres = self.host.dispatch({"action": "evaluate_item", "rawItemText": sceptre_raw, "qualityMode": "actual"})
        self.assertTrue(sres["ok"])
        self.assertEqual(sres["kind"], "equippable")
        spirit_row = next(s for s in sres["candidates"][0]["sidebarStats"] if s["key"] == "Spirit")
        self.assertNotEqual(spirit_row["deltaText"], "")

    def test_3_ring_and_charm_multislot_ranking(self):
        self.host.dispatch({"action": "load_build_xml", "xml": RING_AND_CHARM_BUILD_XML, "buildName": "RingCharm"})
        ring_raw = """Item Class: Rings
Rarity: RARE
Doom Band
Ruby Ring
Item Level: 75
+25% to Fire Resistance
+75 to maximum Life
+35% to Cold Resistance"""
        res = self.host.dispatch({"action": "evaluate_item", "rawItemText": ring_raw, "qualityMode": "actual"})
        self.assertTrue(res["ok"])
        self.assertEqual(res["kind"], "equippable")
        self.assertGreaterEqual(len(res["candidates"]), 2)
        self.assertEqual(res["candidates"][0]["slotName"], "Ring 2")
        self.assertTrue(res["candidates"][0]["isBest"])

        charm_raw = """Item Class: Charms
Rarity: MAGIC
Dousing Ruby Charm
--------
Lasts 4.00 Seconds
Consumes 20 of 40 Charges on use
Currently has 40 Charges
--------
Requires: Level 30
--------
Item Level: 65
--------
Used when you take Fire damage from a Hit (implicit)
--------
25% increased Duration"""
        cres = self.host.dispatch({"action": "evaluate_item", "rawItemText": charm_raw, "qualityMode": "actual"})
        self.assertTrue(cres["ok"])
        self.assertEqual(cres["kind"], "equippable")
        self.assertEqual(cres["itemCard"]["unparsedModCount"], 0)
        self.assertEqual(len(cres["candidates"]), 1)
        self.assertGreater(len(cres["candidates"][0]["tooltipDiffLines"]), 1)
        fire_res_row = next(s for s in cres["candidates"][0]["sidebarStats"] if s["key"] == "FireResist")
        self.assertEqual(fire_res_row["polarity"], "positive")

    def test_4_2h_replacing_1h_and_focus_reports_displaced_offhand(self):
        self.host.dispatch({"action": "load_build_xml", "xml": WAND_FOCUS_BUILD_XML, "buildName": "WandFocus"})
        staff_raw = """Item Class: Quarterstaves
Rarity: RARE
Tempest Pillar
Wrapped Quarterstaff
Physical Damage: 45-85
Critical Hit Chance: 10.00%
Attacks per Second: 1.40
Item Level: 60
+40% increased Physical Damage
+25 to Dexterity"""
        res = self.host.dispatch({"action": "evaluate_item", "rawItemText": staff_raw, "qualityMode": "actual"})
        self.assertTrue(res["ok"])
        self.assertEqual(res["kind"], "equippable")
        self.assertEqual(res["candidates"][0]["slotName"], "Weapon 1")
        self.assertIn("Empyrean Ward", res["candidates"][0].get("displacedOffhand") or "")

    def test_5_unidentified_item_sets_flag_and_compares_base(self):
        self.host.dispatch({"action": "load_build_xml", "xml": RING_AND_CHARM_BUILD_XML, "buildName": "Unid"})
        unid_raw = """Item Class: Body Armours
Rarity: RARE
Raider Plate
--------
Armour: 140
--------
Requires: Level 11, 21 Str
--------
Item Level: 45
--------
Unidentified"""
        res = self.host.dispatch({"action": "evaluate_item", "rawItemText": unid_raw, "qualityMode": "actual"})
        self.assertTrue(res["ok"])
        self.assertEqual(res["kind"], "equippable")
        self.assertTrue(res["itemCard"]["unidentified"])
        self.assertEqual(res["itemCard"]["unparsedModCount"], 0)
        self.assertGreaterEqual(len(res["candidates"]), 1)

    def test_6_non_equippable_currency_and_waystone_returns_non_equippable_kind(self):
        self.host.dispatch({"action": "load_build_xml", "xml": RING_AND_CHARM_BUILD_XML, "buildName": "NonEquip"})
        for raw in [
            "Item Class: Stackable Currency\nRarity: CURRENCY\nExalted Orb\nStack Size: 1/20",
            "Item Class: Waystones\nRarity: NORMAL\nWaystone (Tier 15)\nWaystone Tier: 15",
        ]:
            res = self.host.dispatch({"action": "evaluate_item", "rawItemText": raw, "qualityMode": "actual"})
            self.assertTrue(res["ok"])
            self.assertEqual(res["kind"], "non_equippable")

    def test_7_brace_linked_loadouts_and_unsynced_multitree_fallback(self):
        loaded = self.host.dispatch(
            {"action": "load_build_xml", "xml": BRACE_LINKED_LOADOUTS_XML, "buildName": "LinkedLoadouts"}
        )
        self.assertTrue(loaded["ok"])
        loadouts = loaded["buildMeta"]["loadouts"]
        self.assertEqual(len(loadouts), 2)
        self.assertEqual(loadouts[0]["index"], 1)
        self.assertEqual(loadouts[1]["index"], 2)

        switched = self.host.dispatch({"action": "set_context", "loadoutIndex": 2})
        self.assertTrue(switched["ok"])
        self.assertEqual(switched["buildMeta"]["activeLoadoutIndex"], 2)
        life_after = next(s["before"] for s in switched["baseStats"] if s["key"] == "Life")
        life_before = next(s["before"] for s in loaded["baseStats"] if s["key"] == "Life")
        self.assertNotEqual(life_before, life_after)

        unsynced = self.host.dispatch(
            {"action": "load_build_xml", "xml": UNSYNCED_MULTITREE_XML, "buildName": "UnsyncedTrees"}
        )
        self.assertTrue(unsynced["ok"])
        self.assertEqual(len(unsynced["buildMeta"]["loadouts"]), 2)
        sw2 = self.host.dispatch({"action": "set_context", "loadoutIndex": 2})
        self.assertTrue(sw2["ok"])
        self.assertEqual(sw2["buildMeta"]["activeLoadoutIndex"], 2)

        # True unsynced multi-tree fallback (mismatched ItemSet titles so SyncLoadouts produces 0 synced entries)
        true_unsynced_xml = UNSYNCED_MULTITREE_XML.replace(
            '<ItemSet id="1" title="Default" weaponSet="1"/>',
            '<ItemSet id="1" title="Gear A" weaponSet="1"/><ItemSet id="2" title="Gear B" weaponSet="1"/>',
        )
        tu = self.host.dispatch({"action": "load_build_xml", "xml": true_unsynced_xml, "buildName": "TrueUnsynced"})
        self.assertTrue(tu["ok"])
        self.assertEqual(len(tu["buildMeta"]["loadouts"]), 2)
        sw3 = self.host.dispatch({"action": "set_context", "loadoutIndex": 2})
        self.assertTrue(sw3["ok"])
        self.assertEqual(sw3["buildMeta"]["activeLoadoutIndex"], 2)

    def test_8_malformed_and_crlf_inputs_and_quality_toggle(self):
        self.host.dispatch({"action": "load_build_xml", "xml": RING_AND_CHARM_BUILD_XML, "buildName": "EdgeCases"})
        bad = self.host.dispatch({"action": "evaluate_item", "rawItemText": "   not a poe item \r\n ", "qualityMode": "actual"})
        self.assertTrue(bad["ok"])
        self.assertEqual(bad["kind"], "invalid")

        armour_crlf = (
            "Item Class: Body Armours\r\n"
            "Rarity: RARE\r\n"
            "Storm Carapace\r\n"
            "Raider Plate\r\n"
            "Armour: 140\r\n"
            "Requires: Level 11, 21 Str\r\n"
            "Item Level: 40\r\n"
            "+50 to maximum Life\r\n"
        )
        t0 = time.perf_counter()
        actual = self.host.dispatch({"action": "evaluate_item", "rawItemText": armour_crlf, "qualityMode": "actual"})
        elapsed_ms = (time.perf_counter() - t0) * 1000.0
        print(f"\n[perf] Warm evaluate_item latency: {elapsed_ms:.2f} ms")
        self.assertTrue(actual["ok"])
        self.assertEqual(actual["kind"], "equippable")
        self.assertEqual(actual["itemCard"]["quality"], 0)

        norm20 = self.host.dispatch({"action": "set_context", "useSecondWeaponSet": True, "qualityMode": "normalise20"})
        self.assertTrue(norm20["ok"])
        self.assertTrue(norm20["buildMeta"]["useSecondWeaponSet"])
        self.assertEqual(norm20["buildMeta"]["weaponSet"], 2)
        self.assertEqual(norm20["evaluation"]["itemCard"]["quality"], 20)

        eq20 = self.host.dispatch({"action": "set_context", "equippedQualityMode": "normalise20"})
        self.assertTrue(eq20["ok"])
        self.assertEqual(eq20["buildMeta"]["equippedQualityMode"], "normalise20")
        self.assertEqual(eq20["buildMeta"]["qualityMode"], "normalise20")
        eq_actual = self.host.dispatch({"action": "set_context", "equippedQualityMode": "actual"})
        self.assertEqual(eq_actual["buildMeta"]["equippedQualityMode"], "actual")
        self.assertLess(elapsed_ms, 50.0)

    def test_9_minion_build_prepends_minion_sidebar_stats(self):
        minion_xml = """<?xml version="1.0" encoding="UTF-8"?>
<PathOfBuilding2>
  <Build level="75" targetVersion="0_1" className="Witch" ascendClassName="Infernalist" mainSocketGroup="1"/>
  <Tree activeSpec="1">
    <Spec title="Default" treeVersion="0_1" classId="3" ascendClassId="1" nodes=""/>
  </Tree>
  <Skills activeSkillSet="1">
    <SkillSet id="1" title="Default">
      <Skill enabled="true" mainActiveSkill="1">
        <Gem nameSpec="Raging Spirits" level="18" quality="0" enabled="true" gemId="Metadata/Items/Gems/SkillGemRagingSpirits" skillId="RagingSpiritsPlayer"/>
      </Skill>
    </SkillSet>
  </Skills>
  <Items activeItemSet="1">
    <ItemSet id="1" title="Default" weaponSet="1"/>
  </Items>
  <Config activeConfigSet="1">
    <ConfigSet id="1" title="Default"/>
  </Config>
</PathOfBuilding2>"""
        loaded = self.host.dispatch({"action": "load_build_xml", "xml": minion_xml, "buildName": "MinionWitch"})
        self.assertTrue(loaded["ok"])
        minion_rows = [s for s in loaded["baseStats"] if s["group"] == "minion"]
        self.assertGreater(len(minion_rows), 0)
        self.assertTrue(any(s["key"] == "Minion.TotalDPS" for s in minion_rows))


    def test_10_equipped_1_0_bow_is_compared_and_missing_weapon_warns(self):
        build_xml = """<?xml version="1.0" encoding="UTF-8"?>
<PathOfBuilding2>
  <Build level="82" targetVersion="0_1" className="Ranger" ascendClassName="Deadeye" mainSocketGroup="1"/>
  <Tree activeSpec="1">
    <Spec title="Default" treeVersion="1_0" classId="2" ascendClassId="1" nodes=""/>
  </Tree>
  <Skills activeSkillSet="1">
    <SkillSet id="1" title="Default">
      <Skill enabled="true" mainActiveSkill="1">
        <Gem nameSpec="Tornado Shot" level="18" quality="0" enabled="true" gemId="Metadata/Items/Gems/SkillGemTornadoShot" skillId="TornadoShotPlayer"/>
      </Skill>
    </SkillSet>
  </Skills>
  <Items activeItemSet="1">
    <Item id="1">Rarity: RARE
Test Rain
Warbow
Quality: 40
Implicits: 2
+20% to Maximum Quality
50% reduced Projectile Range
90% increased Physical Damage
Adds 24 to 41 Physical Damage
Corrupted</Item>
    <ItemSet id="1" title="Default" weaponSet="1">
      <Slot name="Weapon 1" itemId="1"/>
    </ItemSet>
  </Items>
  <Config activeConfigSet="1">
    <ConfigSet id="1" title="Default"/>
  </Config>
</PathOfBuilding2>"""
        new_bow = """Item Class: Bows
Rarity: RARE
Test Nock
Greatbow
Quality: +40%
Item Level: 80
+20% to Maximum Quality (implicit)
50% reduced Projectile Range (implicit)
59% increased Physical Damage
Adds 19 to 34 Physical Damage
Corrupted"""

        def evaluate(xml):
            loaded = self.host.dispatch({"action": "load_build_xml", "xml": xml, "buildName": "Deadeye"})
            self.assertTrue(loaded["ok"])
            res = self.host.dispatch({"action": "evaluate_item", "rawItemText": new_bow, "qualityMode": "actual"})
            self.assertEqual(res["kind"], "equippable")
            self.assertEqual(len(res["candidates"]), 1)
            cand = res["candidates"][0]
            return cand, next(s for s in cand["sidebarStats"] if s["key"] == "TotalDPS")

        cand, dps = evaluate(build_xml)
        self.assertEqual(cand["replacedItem"]["name"], "Test Rain, Warbow")
        self.assertNotEqual(dps["before"], "0.0")
        self.assertIsNone(cand.get("emptySlotWarning"))

        # What PoB2 0.25.0 exports for the same character: it does not know Warbow and drops the item.
        start, end = build_xml.index("    <Item id="), build_xml.index("    <ItemSet ")
        stripped = build_xml[:start] + build_xml[end:].replace('      <Slot name="Weapon 1" itemId="1"/>\n', "")
        cand, dps = evaluate(stripped)
        self.assertIsNone(cand.get("replacedItem"))
        self.assertEqual(dps["before"], "0.0")
        self.assertIn("Weapon 1 is empty", cand["emptySlotWarning"])


    def test_11_equip_item_fills_empty_weapon_slot_and_survives_reload(self):
        build_xml = """<?xml version="1.0" encoding="UTF-8"?>
<PathOfBuilding2>
  <Build level="82" targetVersion="0_1" className="Ranger" ascendClassName="Deadeye" mainSocketGroup="1"/>
  <Tree activeSpec="1">
    <Spec title="Default" treeVersion="1_0" classId="2" ascendClassId="1" nodes=""/>
  </Tree>
  <Skills activeSkillSet="1">
    <SkillSet id="1" title="Default">
      <Skill enabled="true" mainActiveSkill="1">
        <Gem nameSpec="Tornado Shot" level="18" quality="0" enabled="true" gemId="Metadata/Items/Gems/SkillGemTornadoShot" skillId="TornadoShotPlayer"/>
      </Skill>
    </SkillSet>
  </Skills>
  <Items activeItemSet="1">
    <Item id="1">Rarity: RARE
Test Brand
Broadhead Quiver
Implicits: 0
+50 to maximum Life</Item>
    <ItemSet id="1" title="Default" weaponSet="1">
      <Slot name="Weapon 1" itemId="0"/>
      <Slot name="Weapon 2" itemId="0"/>
    </ItemSet>
  </Items>
  <Config activeConfigSet="1">
    <ConfigSet id="1" title="Default"/>
  </Config>
</PathOfBuilding2>"""
        # Detailed in-game copy format, as Ctrl+D captures it.
        warbow = """Item Class: Bows
Rarity: Rare
Tempest Rain
Warbow
--------
Quality: +40% (augmented)
Physical Damage: 204-344 (augmented)
Fire Damage: 6-9 (fire)
Critical Hit Chance: 5.00%
Attacks per Second: 1.10
--------
Requires: Level 75, 41 Str, 153 Dex
--------
Sockets: S S
--------
Item Level: 76
--------
18% increased Physical Damage (rune)
Bow Attacks fire an additional Arrow (rune)
--------
{ Implicit Modifier }
+20% to Maximum Quality
50% reduced Projectile Range
--------
{ Prefix Modifier "Vicious" (Tier: 5) \u2014 Damage, Physical, Attack }
90(85-109)% increased Physical Damage
{ Suffix Modifier "of the Vampire" (Tier: 1) \u2014 Life, Physical, Attack }
Leeches 9.63(9-9.9)% of Physical Damage as Life
--------
Corrupted"""
        new_bow = "Item Class: Bows\nRarity: RARE\nTest Nock\nGreatbow\nItem Level: 80\n59% increased Physical Damage"

        def check(raw):
            res = self.host.dispatch({"action": "evaluate_item", "rawItemText": raw, "qualityMode": "actual"})
            self.assertEqual(res["kind"], "equippable")
            return res["candidates"][0]

        loaded = self.host.dispatch({"action": "load_build_xml", "xml": build_xml, "buildName": "Deadeye"})
        self.assertTrue(loaded["ok"])
        before = check(warbow)
        self.assertTrue(before["canEquip"])
        self.assertIn("Weapon 1 is empty", before["emptySlotWarning"])

        wrong = self.host.dispatch({"action": "equip_item", "rawItemText": warbow, "slotName": "Helmet"})
        self.assertFalse(wrong["ok"])

        equipped = self.host.dispatch({"action": "equip_item", "rawItemText": warbow, "slotName": "Weapon 1"})
        self.assertTrue(equipped["ok"], equipped.get("error"))
        self.assertEqual(equipped["itemName"], "Tempest Rain, Warbow")
        self.assertEqual(equipped["alsoEquipped"], "Test Brand, Broadhead Quiver")
        same = equipped["evaluation"]["candidates"][0]
        self.assertFalse(same["canEquip"])
        self.assertIsNone(same.get("emptySlotWarning"))

        def assert_replaces_warbow():
            cand = check(new_bow)
            self.assertIn("(replacing Tempest Rain, Warbow)", cand["tooltipHeader"])
            dps = next(s for s in cand["sidebarStats"] if s["key"] == "TotalDPS")
            self.assertNotEqual(dps["before"], "0.0")
            return dps["before"]

        dps_now = assert_replaces_warbow()
        reloaded = self.host.dispatch({"action": "load_build_xml", "xml": equipped["xml"], "buildName": "Deadeye"})
        self.assertTrue(reloaded["ok"])
        self.assertEqual(assert_replaces_warbow(), dps_now)


if __name__ == "__main__":
    unittest.main(verbosity=2)
