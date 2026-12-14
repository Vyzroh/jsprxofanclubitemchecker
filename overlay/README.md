# PoB2 Standalone `Ctrl+D` Item-Checker Overlay

A standalone Windows in-game item checker for *Path of Exile 2* powered by an embedded headless *Path of Building (PoE2)* LuaJIT engine — **no running PoB2 GUI window required**.

When hovering over an item in PoE2 and pressing **`Ctrl+D`**, a non-focus-stealing overlay displays:
1. **Overall Character Stats (`Before → After (Δ)`):** DPS, Attributes, EHP, Max Hits, Life, Mana, **Spirit**, Defences, Resistances (with overcap), Movement Speed, and **Presence Radius**.
2. **Item Card & Stat-Difference Breakdown:** Rarity-framed PoE2 item card (including Runes/Soul Cores, Desecrated mods, Spirit, Charms, and Unidentified/Unparsed banners) plus *"Equipping this item in `<Slot>` will give you:"* green/red stat deltas across all candidate slots (`Ring 1/2/3`, `Charm 1..3`, `Weapon 1/2`, Jewels).

---

## End-User Quick Start (Standalone `.zip` Release)

1. Download and unzip `PoB2Overlay-win-x64.zip` anywhere (no `.NET` SDK or `git` installation needed; Windows 10/11 x64 + Evergreen WebView2 Runtime).
2. In *Path of Exile 2*, set **Display Mode** to **Windowed Fullscreen** (or **Windowed**). *(Exclusive Fullscreen prevents any external overlay from drawing over the game.)*
3. Run `PoB2Overlay.exe`. It sits quietly in the Windows system tray and auto-loads the newest `.xml` build in `Documents\Path of Building (PoE2)\Builds\` (including OneDrive-redirected Documents).
   - No local `.xml`? Right-click the tray icon → **Select / Import Build...** and paste a PoB2 share code or `pobb.in` / `maxroll` / `poe.ninja` / `pob.codes` URL.
4. In PoE2, hover any item and press **`Ctrl+D`**:
   - **`Tab`** (or click slot pills): switch candidate slots (`Ring 1` / `Ring 2`, etc.) instantaneously.
   - **Header controls:** switch PoB2 **Loadouts** (e.g., Leveling vs. Endgame), **Main Skill**, **Weapon Set I / II / III**, **Actual Q / 20% Q**, and **All / Changed** stats.
   - **`Esc`**, **`×`**, or clicking back into PoE2 dismisses the overlay without stealing focus.

### Troubleshooting & Third-Party Tool Rules
- **UAC / Admin Privilege Mismatch:** Do not run PoE2 "As Administrator" unless `PoB2Overlay.exe` runs at the same level; Windows UIPI blocks non-elevated `Ctrl+D` hooks and clipboard capture over elevated games.
- **Clipboard:** Each `Ctrl+D` reads the clipboard once. The optional tray setting **Restore Prior Clipboard** (off by default) adds a read of your own clipboard before the copy so it can put your text back.
- **Third-party tool rules:** Designed to follow GGG's published rules for third-party tools; only Grinding Gear Games decides what is allowed. Strictly external `WS_EX_TOPMOST | WS_EX_NOACTIVATE` window + `Ctrl+D` → `Ctrl+C` clipboard text read + 100% local PoB2 evaluation (`0` server actions, zero memory reading, zero DLL/DirectX/Vulkan hooking, zero gameplay/mouse automation).

---

## Developer Workflow

```powershell
# 1. Test headless LuaJIT bridge (src/OverlayBridge.lua)
python overlay/scripts/test_overlay_bridge.py

# 2. Build & run .NET 7 test suite (xUnit)
dotnet test overlay/PoB2Overlay.sln -c Release --nologo

# 3. Package self-contained win-x64 release zip + run out-of-repo smoke test
powershell -ExecutionPolicy Bypass -File overlay/scripts/package-release.ps1
```

### Pulling Upstream PoB2 Patch Updates
All custom files are isolated to `src/OverlayBridge.lua`, `overlay/`, and `docs/superpowers/` with zero modifications to tracked PoB2 files (`git diff upstream-poe2/dev -- src runtime` stays empty):

```powershell
git fetch upstream-poe2
git merge upstream-poe2/dev
```

---

This is an unofficial fan tool. It is not affiliated with or endorsed by Grinding Gear Games.
