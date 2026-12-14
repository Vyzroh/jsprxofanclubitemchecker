# Path of Exile 2 Standalone PoB2 Overlay Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (or swarm execution) to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build a standalone, ToS-compliant Windows in-game `Ctrl+D` overlay for *Path of Exile 2* powered by an in-process headless *Path of Building (PoE2)* LuaJIT worker that displays both PoB2's overall character stats sidebar (`Before -> After (Δ)`) and the hovered item card with green/red stat differences.

**Architecture:** The repository is first migrated onto `PathOfBuildingCommunity/PathOfBuilding-PoE2` (`dev`) while keeping all custom files strictly isolated in `src/OverlayBridge.lua`, `overlay/`, and `docs/superpowers/`. A `.NET 7` (`net7.0-windows`) tray application installs a PoE2-foreground-scoped `WH_KEYBOARD_LL` `Ctrl+D` hook, synthesizes `VK_C` clipboard capture without touching `Alt` or releasing held `Ctrl`, evaluates items in `~10–25 ms` on a dedicated background thread P/Invoking `runtime/lua51.dll` + `runtime/zlib1.dll`, and renders a non-focus-stealing (`WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE`) dual-panel UI inside a pre-warmed transparent `WebView2` window. A PowerShell staging pipeline produces a self-contained `win-x64` `.zip` bundle stripping GUI-only PoB2 binaries so end users can run without `.NET` or `git`.

**Architecture Diagram:**
```mermaid
flowchart LR
    subgraph Game["Path of Exile 2 (Windowed Fullscreen)"]
        Hover["Hovered Item"]
    end

    subgraph Host["PoB2Overlay.exe (net7.0-windows)"]
        Hook["HotkeyHookService + ForegroundProcessFilter<br/>(WH_KEYBOARD_LL scoped to PathOfExile*.exe)"]
        Clip["ClipboardCaptureService<br/>(VK_C tap + sequence wait + restore)"]
        Builds["BuildLibraryService + BuildImporter<br/>(Builds/*.xml watcher + pobb.in/share code)"]
        Store["SettingsStore<br/>(%LOCALAPPDATA%/PoB2Overlay)"]
        Worker["LuaEngineWorker (Single Background Thread)<br/>P/Invoke runtime/lua51.dll"]
        UI["OverlayWindow (WS_EX_TOPMOST | WS_EX_NOACTIVATE)<br/>Pre-warmed Transparent WebView2 + TrayController"]
    end

    subgraph Lua["PoB2 Headless Engine (src/OverlayBridge.lua)"]
        Bridge["OverlayBridge_Dispatch(json)<br/>HeadlessWrapper.lua + FFI zlib1.dll (15+32)"]
    end

    Hover -- "1. Ctrl+D" --> Hook
    Hook -- "2. Swallow D, trigger capture" --> Clip
    Clip -- "3. Raw item text" --> Worker
    Builds -- "4. load_build_xml" --> Worker
    Store <--> Builds
    Worker -- "5. lua_pcall" --> Bridge
    Bridge -- "6. JSON {buildMeta, itemCard, candidates[]}" --> UI
    UI -- "7. set_context (loadout/skill/set/quality)" --> Worker
```

**Tech Stack:** `.NET 7` (`net7.0-windows`, SDK `7.0.410`), `Microsoft.Web.WebView2` `1.0.4370.26`, WPF (`UseWPF`) + WinForms (`UseWindowsForms` for `NotifyIcon`), Win32 `user32.dll`/`kernel32.dll`/`shell32.dll` P/Invoke, `xUnit`, PoB2 x64 `runtime/lua51.dll` (LuaJIT 2.1 + FFI) + `runtime/zlib1.dll` (`zlib 1.3.1`) + `runtime/lua/dkjson.lua`, vanilla ES module HTML/CSS/JS, PowerShell 5.1.

**Spec:** [2026-12-13-poe2-standalone-overlay-design.md](file:///c:/Users/vyzzr/Documents/jsprxofanclubitemchecker/docs/superpowers/specs/2026-12-13-poe2-standalone-overlay-design.md)

---

## Global Constraints

1. **GGG Terms of Use Red Lines (Mandatory):**
   - **NO** DLL injection or DirectX 12 / Vulkan / swapchain graphics hooking into `PathOfExile*.exe`.
   - **NO** `OpenProcess` with `PROCESS_VM_READ` or `ReadProcessMemory` on the game client (`PROCESS_QUERY_LIMITED_INFORMATION` solely to read executable basename and elevation token for UIPI diagnostics is allowed).
   - **NO** reading unpacked `Content.ggpk` / live game memory, **NO** packet sniffing, and **NO** mouse movement, auto-clicking, or multi-action gameplay automation.
2. **Display & Focus Hygiene:**
   - Overlay requires PoE2 in **Windowed Fullscreen** or **Windowed** mode.
   - Overlay window **must** apply `WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE` and show via `SW_SHOWNOACTIVATE` / `SWP_NOACTIVATE` so PoE2 **never** loses foreground focus.
3. **Scoped Hotkey & Safe Clipboard Synthesis:**
   - `Ctrl+D` must **only** be intercepted when an allowlisted PoE2 executable (`PathOfExileSteam.exe`, `PathOfExile.exe`, `PathOfExile_x64.exe`, `PathOfExile2.exe`, `PathOfExile_x64Steam.exe`) or window class `POEWindowClass` is the foreground window. Outside PoE2, `Ctrl+D` passes straight through via `CallNextHookEx`.
   - When `Ctrl` is physically held during `Ctrl+D`, synthesize **only `VK_C` key-down + `VK_C` key-up** (never release physical `VK_CONTROL` prematurely, and **never** synthesize `VK_MENU` / `Alt`).
4. **Zero Tracked Upstream PoB2 File Modifications:**
   - Do **not** edit `src/Launch.lua`, `src/HeadlessWrapper.lua`, `src/_SimpleGraphic.def.lua`, `src/Modules/Build.lua`, `src/Classes/ItemsTab.lua`, or any other upstream PoB2 file. All custom code lives exclusively in `src/OverlayBridge.lua`, `overlay/`, and `docs/superpowers/`.
5. **Toolchain & Git Safety:**
   - Target Windows x64 `net7.0-windows` with **zero C/C++ compilation** (`cl.exe` / `gcc` are not installed).
   - **Never** run `git push --force` to `origin` without explicit user permission.

---

## Review Focus (Critical Failure Modes & Owning Tests)

1. **Clipboard Race, Large/Non-Text Payloads & Restoration Safety:**
   - *Failure modes:* Empty space hover leaves clipboard sequence unchanged (risking stale previous item popup); user had a 200 KB log or image on clipboard before `Ctrl+D`; CRLF vs LF line endings; transient `OpenClipboard` lock by Windows Clipboard History (`Win+V`).
   - *Verified by:* `ClipboardCaptureServiceTests.ReturnsNoItemHovered_WhenSequenceUnchanged`, `ClipboardCaptureServiceTests.SkipsSnapshotRestore_WhenPriorTextExceeds64KBOrIsPoEItem`, `ClipboardCaptureServiceTests.RetriesClipboardRead_OnTransientLock` (**Task 5**), and `test_malformed_and_crlf_inputs` (**Task 2**).
2. **PoE2-Specific Item Formats, Unidentified Gear & Non-Equippables:**
   - *Failure modes:* Unidentified PoE2 drops have 0 explicit mods; PoE2 items contain `Spirit: N`, `Charm Slots:`, `Sockets: S S`, `(rune)`, `(desecrated)`, `Reload Time`, and brand-new unparsed mods (`^xF05050`); hovering Currency, Waystones, Uncut Skill Gems, or Tablets produces valid `Item Class:` text with `item.base == nil`.
   - *Verified by:* `test_evaluate_poe2_rune_armour_and_spirit_sceptre`, `test_unidentified_item_sets_flag_and_compares_base`, `test_non_equippable_currency_and_waystone_returns_non_equippable_kind` (**Task 2**), and `LuaEngineWorkerTests.EvaluatesEquippableAndNonEquippablePoE2Items` (**Task 3**).
3. **Multi-Slot Ranking & 2H <-> 1H+Offhand Displacement:**
   - *Failure modes:* Rings (`Ring 1`, `Ring 2`, plus Ritualist `Ring 3` when unlocked), Charms (`Charm 1..3`), Dual-Wield Weapons, and allocated `Jewel` sockets require deterministic best-slot sorting; equipping a 2H Quarterstaff/Crossbow while wearing Wand + Focus also unequips `Weapon 2`.
   - *Verified by:* `test_ring_and_charm_multislot_ranking`, `test_2h_replacing_1h_and_focus_reports_displaced_offhand` (**Task 2**), and `LuaEngineWorkerTests.ReturnsSortedMultiSlotCandidates` (**Task 3**).
4. **Brace-Linked Loadouts (`"Act 1-3 {1}"`), Unsynced Multi-Tree Fallback & Persistence:**
   - *Failure modes:* Enumerating `build.loadoutsList` silently drops brace-linked `maxroll`/`pobb.in` loadouts (`Build.lua:688-788` only populates them in `build.controls.buildLoadouts.list[2 .. (#list - 4)]`); some builds have multiple `treeTab.specList` trees without synced Item/Skill sets; re-opening the app forgets which stage the player selected.
   - *Verified by:* `test_brace_linked_loadouts_and_unsynced_multitree_fallback` (**Task 2**) and `SettingsAndBuildLibraryTests.PersistsAndRestoresLoadoutIndexPerBuildKey` (**Task 4**).
5. **Self-Contained `win-x64` Bundle Outside Repo & OneDrive Documents Discovery:**
   - *Failure modes:* Stripping a transitive native DLL (`abseil_dll.dll`/`fmt.dll`/`vcruntime140_1.dll` required by `re2.dll`, or required `TreeData` Lua/JSON files) causes startup failure on another PC; hardcoded `%USERPROFILE%\Documents` fails when OneDrive redirects Documents to `%USERPROFILE%\OneDrive\Documents`.
   - *Verified by:* `PathResolverTests.PrefersBundledPob2Dir_OverAncestorRepoDir` (**Task 3**), `SettingsAndBuildLibraryTests.ResolvesBuildsDirFromInjectedDocumentsFolder` (**Task 4**), and `package-release.ps1`'s out-of-repo temp extraction smoke test (**Task 7**).

---

## File Structure

All created files and their single responsibilities:

```text
docs/superpowers/
  specs/2026-12-13-poe2-standalone-overlay-design.md   # Approved engineering spec
  plans/2026-12-13-poe2-standalone-overlay.md          # This implementation plan

src/
  OverlayBridge.lua                                    # Headless PoB2 bootstrap, FFI zlib1 Inflate/Deflate, JSON command dispatcher

overlay/
  PoB2Overlay.sln                                      # .NET 7 solution (App + xUnit Tests)
  README.md                                            # Developer & end-user setup, Windowed Fullscreen & UAC notes
  scripts/
    test_overlay_bridge.py                             # Standalone ctypes TDD test suite for src/OverlayBridge.lua
    package-release.ps1                                # Self-contained win-x64 publish, headless asset stager & out-of-repo smoke verifier

  PoB2Overlay/
    PoB2Overlay.csproj                                 # net7.0-windows EXE (UseWPF + UseWindowsForms + WebView2 1.0.4370.26)
    App.xaml / App.xaml.cs                             # Single-instance Mutex, DI/service wiring, WebView2 availability check, startup/shutdown
    Models/
      OverlayContracts.cs                              # Immutable JSON DTOs matching OverlayBridge.lua request/response schema
    Engine/
      PathResolver.cs                                  # Resolves PoB2 src/ + runtime/ (settings override -> ./pob2 -> ancestor repo)
      LuaNative.cs                                     # 9 P/Invoke bindings to runtime/lua51.dll + SetDllDirectoryW
      LuaEngineWorker.cs                               # Single-thread Channel<T> worker hosting warm LuaJIT state
    Builds/
      SettingsStore.cs                                 # Loads/saves %LOCALAPPDATA%\PoB2Overlay\settings.json & last_build.xml
      BuildImporter.cs                                 # Decodes PoB2 share codes & fetches pobb.in / maxroll / poe.ninja / mobalytics URLs
      BuildLibraryService.cs                           # Discovers Builds\*.xml via FOLDERID_Documents & runs debounced FileSystemWatcher
    Native/
      Win32Interop.cs                                  # user32/kernel32 constants & P/Invoke (hooks, SendInput, clipboard, window styles, DPI, UIPI)
      ForegroundProcessFilter.cs                       # HWND-cached foreground process/class allowlist & elevation mismatch detector
      HotkeyHookService.cs                             # Scoped WH_KEYBOARD_LL Ctrl+D & Esc interceptor
      ClipboardCaptureService.cs                       # Safe VK_C-only synthesis, sequence wait, bounded retry read & clipboard restore
      OverlayPositioner.cs                             # Cursor-offset dual-panel placement clamped to active monitor work area & DPI
    UI/
      OverlayWindow.xaml / OverlayWindow.xaml.cs       # Pre-warmed transparent topmost non-activating WebView2 host window & JS bridge
      ImportDialog.xaml / ImportDialog.xaml.cs         # Lightweight modal for pasting share codes / URLs or picking .xml files
      TrayController.cs                                # System tray NotifyIcon & context menu
    wwwroot/
      index.html                                       # Dual-panel semantic markup & top control bar
      styles.css                                       # Dark-glass PoE2 rarity borders, tabular 3-col stat diff layout, responsive scrollbars
      app.js                                           # Zero-latency slot tab switching, All/Changed filter, WebView2 message handlers

  PoB2Overlay.Tests/
    PoB2Overlay.Tests.csproj                           # net7.0-windows xUnit test project referencing PoB2Overlay
    PathResolverTests.cs                               # Portable vs dev repo path precedence tests
    LuaEngineWorkerTests.cs                            # Real lua51.dll worker integration & <100ms warm latency benchmark tests
    BuildImporterTests.cs                              # URL regex extraction, Base64url + ZLib/GZip decode & mocked HttpClient tests
    SettingsAndBuildLibraryTests.cs                    # Per-build loadout persistence & debounced FileSystemWatcher reload tests
    NativeLogicTests.cs                                # ForegroundProcessFilter, OverlayPositioner clamping & ClipboardCaptureService unit tests
    WebAssetsContractTests.cs                          # Verifies wwwroot assets exist and contract payloads roundtrip cleanly
```

---

## Task 1: Migrate Repository to `PathOfBuildingCommunity/PathOfBuilding-PoE2` (`dev`) & Preserve Docs

**Files:**
- Preserve across branch switch: `docs/superpowers/specs/2026-12-13-poe2-standalone-overlay-design.md`, `docs/superpowers/plans/2026-12-13-poe2-standalone-overlay.md`
- Update `.gitignore` ONLY if needed? **NO** — keep zero tracked upstream file edits; `.gitignore` stays upstream-clean (untracked build outputs inside `overlay/` are ignored via `overlay/.gitignore`).
- Create: `overlay/.gitignore`

**Interfaces:**
- **Consumes:** Upstream git remote `https://github.com/PathOfBuildingCommunity/PathOfBuilding-PoE2.git` (`dev` branch).
- **Produces:** Clean working `dev` branch rooted on `upstream-poe2/dev` (with old PoE1 state archived locally at `archive/poe1-2.69.1`), containing PoB2 `src/` (Crossbows, Focus, Charms, Runes, Spirit, Presence Radius), x64 `runtime/lua51.dll` + `runtime/zlib1.dll`, `docs/superpowers/**`, and `overlay/.gitignore`.

- [ ] **Step 1: Verify current PoE1 baseline and back up `docs/superpowers/` outside git working tree**
  Run:
  ```powershell
  $backup = Join-Path $env:TEMP "pob2_overlay_docs_backup"
  if (Test-Path $backup) { Remove-Item -Recurse -Force $backup }
  Copy-Item -Recurse "docs\superpowers" $backup
  Get-ChildItem -Recurse $backup | Select-Object FullName
  ```
  Expected: Both `2026-12-13-poe2-standalone-overlay-design.md` and `2026-12-13-poe2-standalone-overlay.md` listed in `$backup`.

- [ ] **Step 2: Archive local PoE1 branch and fetch `PathOfBuildingCommunity/PathOfBuilding-PoE2` (`dev`)**
  Run:
  ```powershell
  git branch archive/poe1-2.69.1
  if (-not (git remote | Select-String -SimpleMatch "upstream-poe2")) {
      git remote add upstream-poe2 https://github.com/PathOfBuildingCommunity/PathOfBuilding-PoE2.git
  }
  git fetch upstream-poe2 dev
  ```
  Expected: `archive/poe1-2.69.1` created at `55021d35f` (or current HEAD); `upstream-poe2/dev` fetched cleanly.

- [ ] **Step 3: Switch local `dev` branch onto `upstream-poe2/dev` and restore `docs/superpowers/` + `overlay/.gitignore`**
  Run:
  ```powershell
  Remove-Item -Recurse -Force "docs\superpowers" -ErrorAction SilentlyContinue
  git checkout -B dev upstream-poe2/dev
  New-Item -ItemType Directory -Force -Path "docs\superpowers" | Out-Null
  Copy-Item -Recurse "$env:TEMP\pob2_overlay_docs_backup\*" "docs\superpowers\"
  ```
  Create `overlay/.gitignore` ignoring `bin/`, `obj/`, `dist/`, `.vs/`, `*.user`, `TestResults/`.

- [ ] **Step 4: Verify PoB2 runtime binaries, PoE2 item bases, and PoE2 sidebar stats exist**
  Run:
  ```powershell
  python -c "
  import os
  req = ['runtime/lua51.dll', 'runtime/zlib1.dll', 'runtime/lua/dkjson.lua', 'src/HeadlessWrapper.lua', 'src/Modules/BuildDisplayStats.lua']
  missing = [p for p in req if not os.path.exists(p)]
  assert not missing, f'Missing: {missing}'
  with open('src/Modules/BuildDisplayStats.lua', encoding='utf-8') as f:
      bds = f.read()
  assert 'Spirit' in bds, 'Spirit missing from BuildDisplayStats.lua'
  bases = os.listdir('src/Data/Bases')
  print('Bases count:', len(bases), 'Sample:', sorted(bases)[:10])
  assert any(b in bases for b in ['crossbow.lua', 'focus.lua', 'charm.lua', 'quarterstaff.lua']), f'PoE2 bases missing: {bases}'
  print('PoB2 migration verified OK')
  "
  ```
  Expected: Prints `PoB2 migration verified OK` with PoE2 bases (`crossbow.lua`, `focus.lua`, etc.) and `Spirit` present in `src/Modules/BuildDisplayStats.lua`.

- [ ] **Step 5: Commit preserved docs & `overlay/.gitignore` (do NOT force-push `origin`)**
  Run:
  ```powershell
  git add docs/superpowers overlay/.gitignore
  git status -s
  git commit -m "docs: add PoE2 standalone overlay spec and implementation plan on PoB2 dev"
  ```
  Expected: Commit succeeds on local `dev`; zero upstream PoB2 files modified (`git diff upstream-poe2/dev -- src runtime` outputs nothing).

---

## Task 2: Headless PoB2 Lua Bridge (`src/OverlayBridge.lua`) & FFI `zlib1.dll`

**Files:**
- Create: `overlay/scripts/test_overlay_bridge.py`
- Create: `src/OverlayBridge.lua`

**Interfaces:**
- **Consumes:**
  - `src/HeadlessWrapper.lua` (`build`, `newBuild()`, `loadBuildFromXML(xmlText, name)`, `runCallback("OnFrame")`)
  - `runtime/zlib1.dll` via LuaJIT `ffi` (`zlibVersion`, `inflateInit2_`, `inflate`, `inflateEnd`, `compress2`, `deflateInit2_`, `deflate`, `deflateEnd`)
  - `runtime/lua/dkjson.lua` (`dkjson.decode`, `dkjson.encode`)
  - PoB2 internals: `new("Item"):Item(raw)`, `new("Tooltip"):Tooltip()`, `build.calcsTab:GetMiscCalculator()`, `build.itemsTab:AddItemTooltip(tooltip, item, slot)`, `build:AddStatComparesToTooltip(tooltip, calcBase, output, header)`, `build.displayStats`, `build:FormatStat(statData, val, overCap)`, `build:SyncLoadouts()`, `build.controls.buildLoadouts.list`, `build:GetLoadoutByName(name)`, `build:SetActiveLoadout(loadout)`, `build.treeTab.specList`
- **Produces:**
  - Global Lua function `OverlayBridge_Dispatch(requestJson: string): string` handling actions:
    - `"ping"` -> `{ ok, version, treeVersion, hasCustomBuild }`
    - `"load_build_xml"` `{ xml, buildName?, savedLoadoutIndex? }` -> `{ ok, buildMeta, baseStats }`
    - `"evaluate_item"` `{ rawItemText, qualityMode? }` -> `{ ok, kind: "equippable"|"non_equippable"|"invalid", buildMeta, itemCard, baseStats, candidates[] }`
    - `"set_context"` `{ loadoutIndex?, useSecondWeaponSet?, mainSocketGroup?, qualityMode? }` -> `{ ok, buildMeta, baseStats, evaluation? }`
  - Overridden global `Inflate(data): string?, string?` (`windowBits = 15 + 32` auto-detecting Zlib & Gzip) and `Deflate(data, isGzip?): string?, string?`.

- [ ] **Step 1: Write the failing Python `ctypes` test suite `overlay/scripts/test_overlay_bridge.py`**
  Write `overlay/scripts/test_overlay_bridge.py` loading `runtime/lua51.dll` via `ctypes`, executing `dofile("OverlayBridge.lua")` with cwd `src/`, and invoking `OverlayBridge_Dispatch(json.dumps(req))` for 8 concrete tests:
  1. `test_ping_and_zlib_gzip_inflate_roundtrip`: Verifies `ping.ok == True` and tests Lua `Inflate(Deflate(payload, false))` (Zlib) and `Inflate(Deflate(payload, true))` (Gzip) both roundtrip identically.
  2. `test_evaluate_poe2_rune_armour_and_spirit_sceptre`: Evaluates a PoE2 `Ctrl+C` Body Armour with `Sockets: S S` + `(rune)` mod + `(desecrated)` or unparsed fake mod line `"99% increased Imaginary Stat"`, asserting `kind == "equippable"`, `itemCard.sections` contain parsed hex spans (zero raw `^7` or `^x` escapes leaked!), `unparsedModCount >= 1`, and `sidebarStats` includes `"Spirit"` / `"Total Life"` / `"Fire Resist"`.
  3. `test_ring_and_charm_multislot_ranking`: Loads a build with an empty `Ring 2` and occupied `Ring 1` (plus belt with Charm slot), evaluates a Rare Ring and a Charm, asserting `candidates[0].slotName == "Ring 2"` (`isBest == True`, empty slot ranked ahead of occupied `Ring 1`) and `len(candidates) >= 2`.
  4. `test_2h_replacing_1h_and_focus_reports_displaced_offhand`: Equips a 1H Wand in `Weapon 1` + Focus in `Weapon 2` in the test XML, evaluates a 2H Quarterstaff or Crossbow, and asserts `candidates[0].displacedOffhand` names the unequipped Focus.
  5. `test_unidentified_item_sets_flag_and_compares_base`: Evaluates an `Unidentified` Rare PoE2 Body Armour, asserting `itemCard.unidentified == True` and `kind == "equippable"`.
  6. `test_non_equippable_currency_and_waystone_returns_non_equippable_kind`: Evaluates a PoE2 `Exalted Orb` (`Item Class: Stackable Currency`) and `Waystone (Tier 15)`, asserting `ok == True` and `kind == "non_equippable"`.
  7. `test_brace_linked_loadouts_and_unsynced_multitree_fallback`:
     - Part A: Loads a multi-loadout XML with brace-linked titles (`"Act 1-3 {1}"` and `"Endgame {2}"` across `<Spec>`, `<SkillSet>`, `<ItemSet>`, `<ConfigSet>`), asserts `len(buildMeta.loadouts) == 2` (proving `build.controls.buildLoadouts.list[2..#list-4]` is used rather than `build.loadoutsList`), calls `set_context({"loadoutIndex": 2})`, and verifies level/skills/stats switch to Endgame.
     - Part B: Loads an XML with 2 `<Spec>` trees (`"Leveling"`, `"Crit Swap"`) and only 1 `"Default"` ItemSet/SkillSet, asserting fallback exposes 2 selectable loadouts and `set_context({"loadoutIndex": 2})` switches `treeTab.activeSpec == 2`.
  8. `test_malformed_and_crlf_inputs_and_quality_toggle`: Tests `\r\n` CRLF item text, empty/garbage text (`kind == "invalid"`, `ok == True`, worker stays alive for subsequent calls), `set_context({"useSecondWeaponSet": True})`, and `qualityMode = "actual"` vs `"normalise20"` changing weapon/armour local stats on a 0%-quality non-corrupted item.

- [ ] **Step 2: Run `test_overlay_bridge.py` to verify it FAILS**
  Run:
  ```powershell
  python overlay/scripts/test_overlay_bridge.py
  ```
  Expected: Fails because `src/OverlayBridge.lua` does not exist yet.

- [ ] **Step 3: Implement `src/OverlayBridge.lua`**
  Key implementation details in `src/OverlayBridge.lua`:
  - **Bootstrap:** Set `_G.arg = _G.arg or {}`, configure `package.path` (`./?.lua;../runtime/lua/?.lua;../runtime/lua/?/init.lua;` .. `package.path`) and `package.cpath` (`../runtime/?.dll;` .. `package.cpath`), stub `io.read = function() return "" end`, call `dofile("HeadlessWrapper.lua")`, check `__mainObject__.promptMsg`, then override `Inflate` (`windowBits = 15 + 32`) and `Deflate` (`windowBits = isGzip and (15 + 16) or 15` via `deflateInit2_`) using `ffi.load("../runtime/zlib1.dll")`. Call `newBuild()` once so `build` is always initialized.
  - **Color Escape Parser (`parseColorSpans(text)`):** Maps PoB `^0..^9` (`Global.lua` `colorCodes` / standard hex table: `^0=#000000`, `^1=#FF0000`, `^2=#00FF00`, `^3=#0000FF`, `^4=#FFFF00`, `^5=#FF00FF`, `^6=#00FFFF`, `^7=#FFFFFF`, `^8=#B2B2B2`, `^9=#666666`) and `^x(%x%x%x%x%x%x)` into `{ { text = "...", color = "#RRGGBB" }, ... }`.
  - **Loadout Enumeration & Switching (`getLoadouts()` / `applyLoadout(idx)`):**
    - Call `build:SyncLoadouts()`. Inspect `local ddList = build.controls.buildLoadouts and build.controls.buildLoadouts.list or {}`.
    - Extract synced names from `ddList[2]` through `ddList[#ddList - 4]` (verifying `ddList[1] == "^7^7Loadouts:"` and `#ddList >= 6`). For each name, resolve `local lo = build:GetLoadoutByName(name)` -> `{ index, name = StripEscapes(name), rawName = name, mode = "synced", treeSpecIndex = lo.specId, skillSetId = lo.skillSetId, itemSetId = lo.itemSetId, configSetId = lo.configSetId }`.
    - Fallback: if `#synced <= 1` and `#build.treeTab.specList > 1`, enumerate `build.treeTab.specList` (`mode = "tree_only"`).
    - Switching: for `mode == "synced"`, call `build:SetActiveLoadout(build:GetLoadoutByName(entry.rawName))`; for `mode == "tree_only"`, call `build.treeTab:SetActiveSpec(entry.treeSpecIndex, true)`.
  - **Weapon Set Switching:** Set `build.itemsTab.activeItemSet.useSecondWeaponSet = bool` (or trigger `weaponSwap1.onClick()` / `weaponSwap2.onClick()` if present so weapon-set-bound socket groups auto-adjust), set `build.buildFlag = true`, call `runCallback("OnFrame")`.
  - **Item Evaluation (`evaluateItem(rawText, qualityMode)`):**
    - Normalize `\r\n` -> `\n`. Require `Rarity:` or `Item Class:` header; else return `{ ok = true, kind = "invalid", reason = "Not a PoE2 item string" }`.
    - Construct `local item = new("Item"):Item(cleanRaw)`. If `not item.base`, return `{ ok = true, kind = "non_equippable", itemCard = extractBasicHeader(cleanRaw) }`.
    - If `qualityMode == "normalise20"` and not `item.corrupted`, call `item:NormaliseQuality()`. Always call `item:BuildModList()`.
    - Build item card lines by running `local cardTooltip = new("Tooltip"):Tooltip()` with `build.itemsTab.showStatDifferences = false` -> `build.itemsTab:AddItemTooltip(cardTooltip, item)` (then restore `showStatDifferences = true`), splitting `cardTooltip.lines` on `block` boundaries into `sections` and counting lines containing `colorCodes.UNSUPPORTED` (`^xF05050`) for `unparsedModCount`.
    - Enumerate candidate slots using `ItemsTab.lua`'s active weapon-set filter (`itemsTab:UpdateSockets()`, `itemsTab:IsItemValidForSlot(item, slotName)`), plus Flask/Charm handling; compute `slotOutput = calcFunc(override)`, detect 2H offhand displacement when `slotName == "Weapon 1"` or `"Weapon 1 Swap"` and `item.base.weapon` is 2-handed while the corresponding `Weapon 2` slot currently holds an item (and isn't valid Bow+Quiver), sort candidates using `ItemsTab.lua:5189-5206`'s comparator, generate `tooltipDiffLines` via `build:AddStatComparesToTooltip(...)`, and generate `sidebarStats` from `build.displayStats` against `calcBase` and `slotOutput`.
    - Wrap all dispatch execution in `xpcall(..., debug.traceback)` so malformed input never crashes the Lua VM; always return valid JSON `{ ok = false, error = ... }` on unexpected internal errors.

- [ ] **Step 4: Run `test_overlay_bridge.py` to verify all 8 tests PASS**
  Run:
  ```powershell
  python overlay/scripts/test_overlay_bridge.py
  ```
  Expected: All 8 tests pass (`OK`), warm evaluation latency logged `< 35 ms`.

- [ ] **Step 5: Commit Task 2**
  Run:
  ```powershell
  git add src/OverlayBridge.lua overlay/scripts/test_overlay_bridge.py
  git status -s
  git commit -m "feat(bridge): add headless PoB2 OverlayBridge.lua with zlib1 FFI and ctypes test suite"
  ```
  Expected: Clean commit touching only `src/OverlayBridge.lua` and `overlay/scripts/test_overlay_bridge.py`.

---

## Task 3: `.NET 7` Solution, JSON Contracts, Dual-Layout Path Resolver & In-Process `lua51.dll` Worker

**Files:**
- Create: `overlay/PoB2Overlay.sln`
- Create: `overlay/PoB2Overlay/PoB2Overlay.csproj`
- Create: `overlay/PoB2Overlay/Models/OverlayContracts.cs`
- Create: `overlay/PoB2Overlay/Engine/PathResolver.cs`
- Create: `overlay/PoB2Overlay/Engine/LuaNative.cs`
- Create: `overlay/PoB2Overlay/Engine/LuaEngineWorker.cs`
- Create: `overlay/PoB2Overlay.Tests/PoB2Overlay.Tests.csproj`
- Create: `overlay/PoB2Overlay.Tests/PathResolverTests.cs`
- Create: `overlay/PoB2Overlay.Tests/LuaEngineWorkerTests.cs`

**Interfaces:**
- **Consumes:** `src/OverlayBridge.lua`, `runtime/lua51.dll` (x64 C exports `luaL_newstate`, `luaL_openlibs`, `luaL_loadbufferx`/`luaL_loadstring`, `lua_getfield`, `lua_pushlstring`, `lua_pcall`, `lua_tolstring`, `lua_settop`, `lua_close`).
- **Produces:**
  - `public sealed record Pob2Paths(string RootDir, string SrcDir, string RuntimeDir, string BridgeScriptPath, string LuaDllPath)`
  - `public static class PathResolver { public static Pob2Paths Resolve(string? configuredRoot, string appBaseDir); }`
  - `public interface ILuaEngineWorker : IAsyncDisposable`
    - `Task<PingResponse> PingAsync(CancellationToken ct = default)`
    - `Task<LoadBuildResponse> LoadBuildXmlAsync(string xml, string buildName, int? savedLoadoutIndex = null, CancellationToken ct = default)`
    - `Task<EvaluateItemResponse> EvaluateItemAsync(string rawItemText, string qualityMode = "actual", CancellationToken ct = default)`
    - `Task<SetContextResponse> SetContextAsync(SetContextRequest request, CancellationToken ct = default)`

- [ ] **Step 1: Scaffold `PoB2Overlay.sln`, `.csproj` files (`net7.0-windows`, `PlatformTarget=x64`, `Microsoft.Web.WebView2 1.0.4370.26`), and write failing xUnit tests**
  Create `overlay/PoB2Overlay/PoB2Overlay.csproj` (`OutputType=WinExe`, `TargetFramework=net7.0-windows`, `Platforms=x64`, `PlatformTarget=x64`, `UseWPF=true`, `UseWindowsForms=true`, `Nullable=enable`, `PackageReference Include="Microsoft.Web.WebView2" Version="1.0.4370.26"`) and `overlay/PoB2Overlay.Tests/PoB2Overlay.Tests.csproj` (`net7.0-windows`, `PlatformTarget=x64`, `xunit`, `xunit.runner.visualstudio`, `Microsoft.NET.Test.Sdk`).
  Write failing tests in:
  - `PathResolverTests.cs`:
    - `PrefersExplicitOverride_WhenValid`
    - `PrefersBundledPob2Dir_OverAncestorRepoDir` (creates temp `<base>/pob2/src/OverlayBridge.lua` + `<base>/pob2/runtime/lua51.dll` inside an ancestor tree and verifies `<base>/pob2` wins)
    - `WalksUpAncestors_InDevCheckoutMode`
    - `ThrowsDirectoryNotFoundException_WithClearDiagnostic_WhenMissing`
  - `LuaEngineWorkerTests.cs` (decorated with `[CollectionDefinition("LuaWorker", DisableParallelization = true)]` / `[Collection("LuaWorker")]`, and all tests across `PoB2Overlay.Tests` must use absolute paths via `AppContext.BaseDirectory` / `Path.GetTempPath()` because `LuaEngineWorker` sets process-wide `Directory.SetCurrentDirectory(paths.SrcDir)` for PoB2's relative Lua `io.open`/`LoadModule`):
    - `BootsHeadlessPob2_AndRespondsToPing`
    - `EvaluatesEquippableAndNonEquippablePoE2Items` (verifies Rare Ring returns `Kind == "equippable"`, `Candidates.Count >= 2`, `SidebarStats` contains `Spirit` & `Life`; Currency returns `Kind == "non_equippable"`)
    - `ReturnsSortedMultiSlotCandidates_AndSwitchesContext`
    - `WarmItemEvaluation_CompletesUnder100Milliseconds` (runs 5 warm `EvaluateItemAsync` calls and asserts median elapsed `< 100 ms`)

- [ ] **Step 2: Run `dotnet test` (with stubbed classes throwing `NotImplementedException`) to verify FAIL**
  Run (`BypassSandbox: true` ONLY if NuGet restore needs network on first restore; try sandboxed first):
  ```powershell
  dotnet test overlay/PoB2Overlay.sln --nologo
  ```
  Expected: Compiles and fails in `PathResolverTests` and `LuaEngineWorkerTests` with `NotImplementedException`.

- [ ] **Step 3: Implement `OverlayContracts.cs`, `PathResolver.cs`, `LuaNative.cs`, and `LuaEngineWorker.cs`**
  - `OverlayContracts.cs`: `System.Text.Json` DTOs (`JsonPropertyName` camelCase) for `TextSpan`, `CardLine`, `CardSection`, `ItemCardDto`, `ReplacedItemDto`, `SidebarStatDto`, `SlotCandidateDto`, `LoadoutDto`, `SkillOptionDto`, `BuildMetaDto`, `PingResponse`, `LoadBuildResponse`, `EvaluateItemResponse`, `SetContextRequest`, `SetContextResponse`.
  - `PathResolver.cs`: Checks (1) `configuredRoot`, (2) `Path.Combine(appBaseDir, "pob2")`, (3) ancestor directories from `appBaseDir` up to 6 levels, validating both `src\OverlayBridge.lua` and `runtime\lua51.dll` exist.
  - `LuaNative.cs`: `CallingConvention.Cdecl` P/Invoke bindings to `lua51.dll` (`LUA_GLOBALSINDEX = -10002` in Lua 5.1 / LuaJIT!) plus `kernel32.dll` `SetDllDirectoryW`. UTF-8 marshaling via `lua_pushlstring` and `lua_tolstring` (`Marshal.Copy` using returned `UIntPtr len`) so non-ASCII item names/glyphs never corrupt.
  - `LuaEngineWorker.cs`: Starts a dedicated thread (`"PoB2-LuaJIT-Worker"`), calls `SetDllDirectoryW(paths.RuntimeDir)`, sets `Directory.SetCurrentDirectory(paths.SrcDir)` during bootstrap/calls (or passes `paths.SrcDir` into Lua before `dofile` so Lua resolves relative paths cleanly), loads `OverlayBridge.lua`, verifies `OverlayBridge_Dispatch` is a function, and loops over `Channel<WorkItem>.Reader` serializing every `OverlayBridge_Dispatch(json)` call on that thread and clearing the Lua stack (`lua_settop(L, 0)`) after every call to prevent stack leaks.

- [ ] **Step 4: Run `dotnet test` to verify all Task 3 tests PASS**
  Run:
  ```powershell
  dotnet test overlay/PoB2Overlay.sln --nologo
  ```
  Expected: `Passed! - Failed: 0`, including `WarmItemEvaluation_CompletesUnder100Milliseconds`.

- [ ] **Step 5: Commit Task 3**
  Run:
  ```powershell
  git add overlay/PoB2Overlay.sln overlay/PoB2Overlay overlay/PoB2Overlay.Tests
  git commit -m "feat(engine): add .NET 7 solution, PathResolver, and in-process lua51.dll worker"
  ```

---

## Task 4: Settings Store, Local `Builds\*.xml` Auto-Discovery + `FileSystemWatcher` & Share Code / URL Importer

**Files:**
- Create: `overlay/PoB2Overlay/Builds/SettingsStore.cs`
- Create: `overlay/PoB2Overlay/Builds/BuildImporter.cs`
- Create: `overlay/PoB2Overlay/Builds/BuildLibraryService.cs`
- Create: `overlay/PoB2Overlay.Tests/BuildImporterTests.cs`
- Create: `overlay/PoB2Overlay.Tests/SettingsAndBuildLibraryTests.cs`

**Interfaces:**
- **Consumes:** `Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)` (`FOLDERID_Documents`), `HttpClient`, `System.IO.Compression.ZLibStream` / `GZipStream`, `ILuaEngineWorker`.
- **Produces:**
  - `public sealed class OverlaySettings` (`Pob2RootPath`, `CustomBuildsFolderPath`, `ActiveBuildSourceKind` [`"XmlFile"` | `"ImportedCache"`], `ActiveBuildPath`, `QualityMode` [`"actual"` | `"normalise20"`], `RestoreClipboard` [`true`], `ShowChangedStatsOnly` [`false`], `AllowlistedProcesses`, `LoadoutIndexByBuildKey` [`Dictionary<string, int>`])
  - `public sealed class SettingsStore` (`Load()`, `Save(OverlaySettings)`, `SaveCachedBuildXml(string xml)`, `LoadCachedBuildXml()`, `GetSavedLoadout(string buildKey)`, `SetSavedLoadout(string buildKey, int loadoutIndex)`)
  - `public sealed class BuildImporter`
    - `public static string DecodeShareCodeToXml(string rawCode)` (trims whitespace, converts `-`->`+` and `_`->`/`, pads `=`, Base64-decodes, decompresses Zlib `0x78` or Gzip `0x1F 0x8B` header, verifies `<PathOfBuilding` root tag)
    - `public static Uri? TryResolveBuildSiteRawUrl(string inputUrl)` (`pobb.in/<id>` -> `https://pobb.in/pob/<id>`, `maxroll.gg/poe2/pob/<id>` or `maxroll.gg/poe/pob/<id>` -> `https://maxroll.gg/poe/api/pob/<id>`, `poe.ninja/poe2/pob/<id>` -> `https://poe.ninja/poe2/pob/raw/<id>`, `pob.codes/b/<id>` -> `https://api.pob.codes/<id>/raw`)
    - `public Task<ImportedBuildXml> ImportFromCodeOrUrlAsync(string codeOrUrl, CancellationToken ct = default)`
  - `public sealed class BuildLibraryService : IDisposable`
    - `IReadOnlyList<DiscoveredBuildFile> DiscoverLocalBuilds()` (scans `<BuildsDir>\**\*.xml` sorted by `LastWriteTimeUtc` descending)
    - `Task<LoadBuildResponse?> LoadInitialOrMostRecentBuildAsync(CancellationToken ct = default)`
    - `Task<LoadBuildResponse> ActivateXmlFileAsync(string xmlPath, CancellationToken ct = default)` (starts 300 ms debounced `FileSystemWatcher` with `FileShare.ReadWrite` 3x50 ms retry)
    - `Task<LoadBuildResponse> ActivateImportedCodeOrUrlAsync(string codeOrUrl, CancellationToken ct = default)`
    - `event Action<LoadBuildResponse>? BuildReloaded`

- [ ] **Step 1: Write failing xUnit tests in `BuildImporterTests.cs` and `SettingsAndBuildLibraryTests.cs`**
  - `BuildImporterTests`:
    - `DecodesZlibAndGzipUrlSafeShareCodes_ToValidPobXml`
    - `RejectsNonPobDecodedPayload_WithDescriptiveException`
    - `ResolvesPobbinMaxrollPoeNinjaAndPobCodesUrls`
    - `ImportsFromUrl_UsingInjectedHttpMessageHandler`
  - `SettingsAndBuildLibraryTests`:
    - `PersistsAndRestoresLoadoutIndexPerBuildKey`
    - `ResolvesBuildsDirFromInjectedDocumentsFolder_AndPicksMostRecentXml` (simulates OneDrive-redirected `<temp>/OneDrive/Documents/Path of Building (PoE2)/Builds/monk.xml`)
    - `FileSystemWatcher_DebouncesRapidWrites_AndReloadsActiveXml` (writes twice within 80 ms to watched `.xml`, asserts single debounced reload fires within 1.5 s using a mock/fake `ILuaEngineWorker`).

- [ ] **Step 2: Run `dotnet test` to verify new tests FAIL**
  Run:
  ```powershell
  dotnet test overlay/PoB2Overlay.sln --filter "FullyQualifiedName~BuildImporterTests|FullyQualifiedName~SettingsAndBuildLibraryTests" --nologo
  ```
  Expected: Fails with `NotImplementedException`.

- [ ] **Step 3: Implement `SettingsStore.cs`, `BuildImporter.cs`, and `BuildLibraryService.cs`**
  - `SettingsStore.cs`: Takes configurable `storageDir` constructor arg (defaulting to `Path.Combine(Environment.GetFolderPath(SpecialFolder.LocalApplicationData), "PoB2Overlay")`), writes atomic temp-file + `File.Move(..., overwrite: true)` JSON, computes stable `buildKey` (normalized lowercase full file path for `.xml` files, or `sha256:<hex16>` of XML for imported codes).
  - `BuildImporter.cs`: Handles both raw share codes and URLs (if `HttpClient` returns raw `<PathOfBuilding...>` XML directly, accepts it as-is; otherwise passes response body through `DecodeShareCodeToXml`).
  - `BuildLibraryService.cs`: Injects `Func<string> documentsDirProvider` (default `() => Environment.GetFolderPath(SpecialFolder.MyDocuments)`), watches `Changed | Created | Renamed` on the active XML's parent folder, debounces via `CancellationTokenSource` timer (`300 ms`), reads with `new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)`, looks up `SettingsStore.GetSavedLoadout(buildKey)`, calls `_worker.LoadBuildXmlAsync(...)`, and raises `BuildReloaded`.

- [ ] **Step 4: Run `dotnet test` to verify all Task 4 tests PASS**
  Run:
  ```powershell
  dotnet test overlay/PoB2Overlay.sln --nologo
  ```
  Expected: All tests in `PoB2Overlay.Tests` pass (`Failed: 0`).

- [ ] **Step 5: Commit Task 4**
  Run:
  ```powershell
  git add overlay/PoB2Overlay/Builds overlay/PoB2Overlay.Tests/BuildImporterTests.cs overlay/PoB2Overlay.Tests/SettingsAndBuildLibraryTests.cs
  git commit -m "feat(builds): add SettingsStore, share-code/URL importer, and FileSystemWatcher hot-reload"
  ```

---

## Task 5: Win32 Foreground-Scoped `Ctrl+D` Hook, Safe `VK_C`-Only Clipboard Capture, Monitor Clamping & UIPI Diagnostics

**Files:**
- Create: `overlay/PoB2Overlay/Native/Win32Interop.cs`
- Create: `overlay/PoB2Overlay/Native/ForegroundProcessFilter.cs`
- Create: `overlay/PoB2Overlay/Native/HotkeyHookService.cs`
- Create: `overlay/PoB2Overlay/Native/ClipboardCaptureService.cs`
- Create: `overlay/PoB2Overlay/Native/OverlayPositioner.cs`
- Create: `overlay/PoB2Overlay.Tests/NativeLogicTests.cs`

**Interfaces:**
- **Consumes:** Win32 `user32.dll` (`SetWindowsHookExW(WH_KEYBOARD_LL=13)`, `CallNextHookEx`, `GetForegroundWindow`, `GetWindowThreadProcessId`, `GetClassNameW`, `GetAsyncKeyState`, `SendInput`, `GetClipboardSequenceNumber`, `OpenClipboard`, `GetClipboardData`, `SetClipboardData`, `EmptyClipboard`, `CloseClipboard`, `GetCursorPos`, `MonitorFromPoint`, `GetMonitorInfoW`, `GetDpiForMonitor`, `SetWindowLongPtrW`, `SetWindowPos`, `ShowWindow`), `kernel32.dll`/`advapi32.dll` (`OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION)`, `QueryFullProcessImageNameW`, `OpenProcessToken`, `GetTokenInformation(TokenElevation)`).
- **Produces:**
  - `public sealed class ForegroundProcessFilter`
    - `bool IsPoe2Window(IntPtr hwnd, string? processName, string? windowClass)`
    - `bool IsTargetElevatedWhileCurrentProcessIsNot(IntPtr hwnd)` (UIPI mismatch check)
  - `public sealed class HotkeyHookService : IDisposable`
    - `event Action? ItemCheckTriggered` (fired asynchronously off hook thread on `Ctrl+D` inside PoE2)
    - `event Action? DismissTriggered` (fired on `Esc`, or on outside mouse click via on-demand `WH_MOUSE_LL` when `IsOverlayVisible == true`)
    - `event Action? CycleSlotTriggered` (fired on `Tab` when `IsOverlayVisible == true`)
    - `bool IsOverlayVisible { get; set; }` (toggling `true` installs an on-demand `WH_MOUSE_LL=14` hook; toggling `false` immediately unhooks `WH_MOUSE_LL` so zero mouse hook runs during normal gameplay!)
    - `RectInt32 OverlayScreenBoundsPx { get; set; }` (screen-pixel bounds checked on `WM_LBUTTONDOWN` / `WM_RBUTTONDOWN` to detect outside clicks, since a `WS_EX_NOACTIVATE` window never fires WPF `Window.Deactivated`)
  - `public interface IClipboardBackend` (abstracts `GetSequenceNumber()`, `TryGetText(out string?)`, `TrySetText(string)`, `IsCtrlPhysicallyDown()`, `SendVcTap()`, `SendFullCtrlC()`)
  - `public sealed record ClipboardCaptureResult(ClipboardCaptureStatus Status, string? RawItemText)` (`Status`: `CapturedItem`, `NoItemHovered`, `NonItemText`, `ClipboardLocked`)
  - `public sealed class ClipboardCaptureService` (`Task<ClipboardCaptureResult> CaptureHoveredItemAsync(bool restorePriorClipboard, CancellationToken ct = default)`)
  - `public static class OverlayPositioner` (`RectInt32 CalculateBounds(PointInt32 cursorPx, SizeInt32 overlaySizePx, RectInt32 monitorWorkAreaPx, int cursorOffsetPx = 24, int edgePaddingPx = 12)`)

- [ ] **Step 1: Write failing xUnit tests in `NativeLogicTests.cs`**
  - `ForegroundFilter_MatchesAllowlistedPoe2ExesAndWindowClass_RejectsBrowsers` (`PathOfExileSteam.exe`, `PathOfExile2.exe`, class `POEWindowClass` -> `true`; `chrome.exe`, `msedge.exe`, `explorer.exe` -> `false`).
  - `ClipboardCaptureService_SendsOnlyVkCTap_WhenCtrlHeld_AndRestoresPriorNonItemText` (mocks `IClipboardBackend` with `IsCtrlPhysicallyDown() == true`, prior text `"https://github.com/my-link"`, increments sequence on `SendVcTap()` to `"Item Class: Rings\nRarity: RARE\n..."`, asserts `SendVcTap` called once, `SendFullCtrlC` called 0 times, result is `CapturedItem`, and `"https://github.com/my-link"` is restored).
  - `ClipboardCaptureService_ReturnsNoItemHovered_WhenSequenceUnchanged` (asserts timeout within `~100 ms` returns `NoItemHovered` without returning stale prior PoE item on clipboard!).
  - `ClipboardCaptureService_SkipsSnapshotRestore_WhenPriorTextExceeds64KBOrIsPoEItem` (asserts neither >64 KB strings nor prior `"Item Class: ..."` strings trigger post-capture overwrite).
  - `ClipboardCaptureService_RetriesClipboardRead_OnTransientLock` (first 2 `TryGetText` calls fail, 3rd succeeds -> `CapturedItem`).
  - `OverlayPositioner_PlacesRightOfCursor_FlipsLeftNearRightEdge_AndClampsToWorkArea` (tests center cursor, bottom-right corner cursor on 2560x1440 monitor, and secondary negative-coordinate monitor `[-1920..0]`).

- [ ] **Step 2: Run `dotnet test` to verify `NativeLogicTests` FAIL**
  Run:
  ```powershell
  dotnet test overlay/PoB2Overlay.sln --filter "FullyQualifiedName~NativeLogicTests" --nologo
  ```
  Expected: Fails with `NotImplementedException`.

- [ ] **Step 3: Implement `Win32Interop.cs`, `ForegroundProcessFilter.cs`, `HotkeyHookService.cs`, `ClipboardCaptureService.cs`, and `OverlayPositioner.cs`**
  - `HotkeyHookService.cs`: Stores `LowLevelKeyboardProc` and `LowLevelMouseProc` delegates in rooted instance fields so GC never collects unmanaged callbacks! In the keyboard callback, checks `vkCode == 'D'` with `Ctrl` down and `!Alt && !Shift && !Win` -> checks `_filter.IsPoe2Foreground()` (with 1-entry `(lastHwnd, isPoe2)` cache so repeated checks cost 0 syscalls) -> if true, calls `Task.Run(() => ItemCheckTriggered?.Invoke())` and returns `(IntPtr)1` to swallow `D`. Also intercepts `VK_ESCAPE` (returns `1`, fires `DismissTriggered`) and `VK_TAB` (when no modifiers held, returns `1`, fires `CycleSlotTriggered`) **only** when `IsOverlayVisible && _filter.IsPoe2Foreground()`. When `IsOverlayVisible` transitions to `true`, installs an on-demand `WH_MOUSE_LL` hook that checks `WM_LBUTTONDOWN` (`0x0201`) / `WM_RBUTTONDOWN` (`0x0204`) cursor coordinates against `OverlayScreenBoundsPx`: if the click lands outside `OverlayScreenBoundsPx`, fires `Task.Run(() => DismissTriggered?.Invoke())` and passes the click straight through via `CallNextHookEx` so the user's in-game movement/attack click executes seamlessly; unhooks `WH_MOUSE_LL` immediately when `IsOverlayVisible` becomes `false`.
  - `ClipboardCaptureService.cs`: Snapshots `prevSeq` and optional prior plain text (`length <= 65536` and doesn't start with `"Item Class:"` / `"Rarity:"`). Checks `IsCtrlPhysicallyDown()` -> calls `SendVcTap()` (`VK_C` keydown + keyup; ZERO `Alt`, ZERO `VK_CONTROL` keyup) or fallback `SendFullCtrlC()` if user already released `Ctrl`. Polls sequence every `4 ms` up to `90 ms`. Reads text with `3 x 5 ms` retry, verifies `"Item Class:"` or `"Rarity:"` prefix, restores snapshot if taken, and returns `ClipboardCaptureResult`.
  - `OverlayPositioner.cs`: Tries placing at `cursor.X + cursorOffsetPx`; if `right > workArea.Right - edgePaddingPx`, flips to `cursor.X - overlaySize.Width - cursorOffsetPx`; clamps `X` and `Y` inside `[workArea.Left + pad, workArea.Right - width - pad]` and `[workArea.Top + pad, workArea.Bottom - height - pad]`.

- [ ] **Step 4: Run `dotnet test` to verify all Task 5 tests PASS**
  Run:
  ```powershell
  dotnet test overlay/PoB2Overlay.sln --nologo
  ```
  Expected: All tests pass (`Failed: 0`).

- [ ] **Step 5: Commit Task 5**
  Run:
  ```powershell
  git add overlay/PoB2Overlay/Native overlay/PoB2Overlay.Tests/NativeLogicTests.cs
  git commit -m "feat(native): add PoE2-scoped Ctrl+D hook, VK_C clipboard capture, and monitor-clamped positioner"
  ```

---

## Task 6: Pre-Warmed Transparent WebView2 Dual-Panel Overlay UI, Top Control Bar & System Tray Host

**Files:**
- Create: `overlay/PoB2Overlay/wwwroot/index.html`
- Create: `overlay/PoB2Overlay/wwwroot/styles.css`
- Create: `overlay/PoB2Overlay/wwwroot/app.js`
- Create: `overlay/PoB2Overlay/UI/OverlayWindow.xaml` & `OverlayWindow.xaml.cs`
- Create: `overlay/PoB2Overlay/UI/ImportDialog.xaml` & `ImportDialog.xaml.cs`
- Create: `overlay/PoB2Overlay/UI/TrayController.cs`
- Create: `overlay/PoB2Overlay/App.xaml` & `App.xaml.cs`
- Create: `overlay/PoB2Overlay.Tests/WebAssetsContractTests.cs`

**Interfaces:**
- **Consumes:** `ILuaEngineWorker`, `BuildLibraryService`, `SettingsStore`, `HotkeyHookService`, `ClipboardCaptureService`, `OverlayPositioner`, `Microsoft.Web.WebView2.Wpf.WebView2`.
- **Produces:**
  - Host -> WebView2 JSON messages (`CoreWebView2.PostWebMessageAsJson`):
    - `{ type: "evaluation", payload: EvaluateItemResponse, showChangedOnly: bool, uipiWarning: bool }`
    - `{ type: "toast", level: "info"|"warn"|"error", title: string, detail: string, autoHideMs: int }`
    - `{ type: "cycle_slot" }` (triggers 0 ms client-side candidate slot tab advance on `Tab`)
    - `{ type: "build_updated", buildMeta: BuildMetaDto }`
  - WebView2 -> Host JSON messages (`window.chrome.webview.postMessage`):
    - `{ type: "ready" }`
    - `{ type: "close" }`
    - `{ type: "set_context", loadoutIndex?: int, useSecondWeaponSet?: bool, mainSocketGroup?: int, qualityMode?: string }`
    - `{ type: "toggle_changed_only", value: bool }`
    - `{ type: "open_import_dialog" }`
    - `{ type: "resize", widthDip: double, heightDip: double }` (so C# resizes/clamps the `WS_EX_NOACTIVATE` window snugly around content)

- [ ] **Step 1: Update `PoB2Overlay.csproj` to copy `wwwroot\**` to output directory and write failing tests in `WebAssetsContractTests.cs`**
  Add `<Content Include="wwwroot\**" CopyToOutputDirectory="PreserveNewest" />` to `PoB2Overlay.csproj`.
  Write `WebAssetsContractTests.cs` verifying:
  - `WwwrootAssets_CopiedToOutput_AndContainRequiredIdsAndMessageHandlers` (checks `index.html`, `styles.css`, `app.js` exist in build output and define `#panel-sidebar`, `#panel-item`, `#loadout-select`, `#skill-select`, `#slot-tabs`, `evaluation`, `cycle_slot`, `set_context`).
  - `HostToWebViewEnvelope_SerializesRealPoB2Evaluation_WithLoadoutsAndColorSpans` (evaluates a real PoE2 item via `LuaEngineWorker`, wraps in `HostEnvelope`, serializes/deserializes cleanly with camelCase keys matching `app.js` fields).

- [ ] **Step 2: Run `dotnet test` to verify `WebAssetsContractTests` FAIL**
  Run:
  ```powershell
  dotnet test overlay/PoB2Overlay.sln --filter "FullyQualifiedName~WebAssetsContractTests" --nologo
  ```
  Expected: Fails because `wwwroot/*` and `HostEnvelope` do not exist yet.

- [ ] **Step 3: Implement `wwwroot/index.html`, `wwwroot/styles.css`, and `wwwroot/app.js`**
  - **Top Control Bar:**
    - Active build badge (`Invoker Lv.88 · Monk` — click opens `ImportDialog`), **Loadout dropdown** (`#loadout-select`, visible when `buildMeta.loadouts.length > 1`, hidden otherwise), **Main Skill dropdown** (`#skill-select`), **Weapon Set pills** (`[Set I]` / `[Set II]`), **Quality pills** (`[Actual Q]` / `[20% Q]`), **Candidate Slot pills** (`#slot-tabs`, e.g., `[Ring 1 ★] [Ring 2]` + `Tab` hint when `candidates.length > 1`), and `×` close button (`Esc`).
    - **CRITICAL `WS_EX_NOACTIVATE` Dropdown Rule:** Implement `#loadout-select` and `#skill-select` as **custom in-DOM popover menus** (`<div class="custom-dropdown">` + `<button>` trigger + `<ul class="dropdown-menu">` rendered inside the WebView2 viewport), **NOT** native HTML `<select>` elements—because Chromium renders native `<select>` popups as separate child HWNDs that immediately auto-close inside a `WS_EX_NOACTIVATE` parent window!
  - **Panel 1 (Left — Overall Character Stats `Before -> After (Δ)`):**
    - `[All Stats | Changed Only]` filter toggle; 3-column aligned table (`font-variant-numeric: tabular-nums`): `Stat` | `Current` | `With Item (Δ)`.
    - Groups: Offence, Attributes, Mitigation & Max Hits, Pools & Sustain (Life, ES, Mana, **Spirit**), Defences & Resistances (including `(+overcap%)`), Utility (Move Speed, **Presence Radius**).
    - Positive deltas in `#33FF77`, negative deltas in `#DD0022`, unchanged rows softly muted so changes stand out immediately.
  - **Panel 2 (Right — Item Card & Stat-Difference Tooltip):**
    - Rarity-themed PoE2 header & border (`NORMAL` `#C8C8C8`, `MAGIC` `#8888FF`, `RARE` `#FFFF77`, `UNIQUE` `#AF6025`, `RELIC` `#60C060`), rendering `itemCard.sections` with exact `{ text, color }` spans.
    - Amber warning banner if `itemCard.unidentified == true` (*"Unidentified — comparing base item stats only"*), red notice badge if `unparsedModCount > 0` (*"N mod(s) not yet supported in PoB2"*), and amber notice if `candidate.displacedOffhand` is set (*"Also unequips `<Offhand>`"*).
    - Below divider: renders `candidate.tooltipHeader` + `replacing <Item>` + `tooltipDiffLines` for the selected slot tab (plus collapsed/secondary slot blocks beneath).
  - **Toast / Non-Equippable View:** Compact card mode for `kind == "non_equippable"` (Currency, Waystones, Gems) or `"No PoB2 build loaded — click to import"`.

- [ ] **Step 4: Implement `OverlayWindow`, `ImportDialog`, `TrayController`, and `App`**
  - `OverlayWindow.xaml/.cs`: Borderless transparent WPF window (`WindowStyle="None" AllowsTransparency="True" Background="Transparent" ShowInTaskbar="False" Topmost="True"`). In `OnSourceInitialized`, applies `WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE` via `SetWindowLongPtrW` and hooks `WndProc` (`WM_MOUSEACTIVATE` -> returns `MA_NOACTIVATE = 3` so clicking slot/loadout/skill controls inside the overlay **never steals active window focus from PoE2**!). Maps `https://overlay.local` to `<AppBaseDir>\wwwroot` via `SetVirtualHostNameToFolderMapping`, sets `DefaultBackgroundColor = System.Drawing.Color.Transparent`, pre-loads `index.html` while hidden at startup, and shows/repositions via `OverlayPositioner` + `SetWindowPos(..., SWP_NOACTIVATE | SWP_SHOWWINDOW)` while updating `_hotkeyHook.OverlayScreenBoundsPx` and `_hotkeyHook.IsOverlayVisible = true`. Because `WS_EX_NOACTIVATE` windows never receive WPF `Window.Deactivated`, auto-hiding works via (1) `HotkeyHookService.DismissTriggered` (`Esc` or on-demand `WH_MOUSE_LL` outside-click), (2) `×` close message, and (3) a `200 ms` `DispatcherTimer` running **only while visible** (or `SetWinEventHook(EVENT_SYSTEM_FOREGROUND)`) that hides the overlay if `GetForegroundWindow()` is no longer PoE2 (and `ImportDialog` is not open).
  - `ImportDialog.xaml/.cs`: Clean dark dialog triggered from tray or overlay header allowing (a) selecting any discovered `.xml` from `Builds\`, (b) browsing for a custom `.xml`, or (c) pasting a PoB2 share code / `pobb.in` / `maxroll` / `poe.ninja` URL.
  - `TrayController.cs`: WinForms `NotifyIcon` with status tooltip, quick build switcher submenu, *Import Share Code / URL...*, *Reload Build*, *Quality: Actual / 20%*, and *Exit*.
  - `App.xaml.cs`: Acquires single-instance `Mutex`, verifies Evergreen WebView2 (`CoreWebView2Environment.GetAvailableBrowserVersionString()`, showing a friendly `MessageBox` with Microsoft's Bootstrapper URL if missing), boots `PathResolver` -> `LuaEngineWorker` -> `BuildLibraryService.LoadInitialOrMostRecentBuildAsync()` -> pre-warms `OverlayWindow` -> starts `HotkeyHookService` + `TrayController`.

- [ ] **Step 5: Run `dotnet build` and `dotnet test` to verify zero warnings/errors and all tests PASS**
  Run:
  ```powershell
  dotnet build overlay/PoB2Overlay.sln -c Release --nologo
  dotnet test overlay/PoB2Overlay.sln -c Release --nologo
  ```
  Expected: `Build succeeded. 0 Error(s)` and `Passed! - Failed: 0`.

- [ ] **Step 6: Commit Task 6**
  Run:
  ```powershell
  git add overlay/PoB2Overlay overlay/PoB2Overlay.Tests/WebAssetsContractTests.cs
  git commit -m "feat(ui): add pre-warmed transparent WebView2 dual-panel overlay, import dialog, and tray host"
  ```

---

## Task 7: Self-Contained `win-x64` Release Packaging Script, Out-of-Repo Smoke Verification & User Guide

**Files:**
- Create: `overlay/scripts/package-release.ps1`
- Create: `overlay/README.md`

**Interfaces:**
- **Consumes:** `overlay/PoB2Overlay/PoB2Overlay.csproj`, `<repoRoot>/src/`, `<repoRoot>/runtime/`.
- **Produces:**
  - `overlay/dist/PoB2Overlay-win-x64/` (staged portable directory)
  - `overlay/dist/PoB2Overlay-win-x64.zip` (self-contained shareable archive requiring zero `.NET` or `git` installation)
  - CLI smoke-test flag `--headless-self-test <outputLogPath>` in `App.xaml.cs` (evaluated **before** acquiring the single-instance `Mutex` so packaging succeeds even while the user's overlay is running in the tray; boots `PathResolver` + `LuaEngineWorker` from current `AppBaseDir`, runs `Ping` + sample PoE2 item `EvaluateItemAsync`, writes `SELF_TEST_OK` to `<outputLogPath>` since `OutputType=WinExe` has no console stdout attached in PowerShell, and exits `0` without opening GUI/hooks).

- [ ] **Step 1: Add `--headless-self-test <outputLogPath>` CLI flag to `App.xaml.cs` and test failure when `<publishDir>\pob2\` is unpopulated**
  In `App.xaml.cs` `OnStartup`: check `e.Args` **before** acquiring the single-instance `Mutex`. If `e.Args[0] == "--headless-self-test"`, read `string logPath = e.Args[1]`, resolve `PathResolver.Resolve(null, AppContext.BaseDirectory)`, boot `LuaEngineWorker`, call `PingAsync` + `EvaluateItemAsync` on a sample PoE2 Rare item, write `"SELF_TEST_OK"` to `logPath` via `File.WriteAllText(logPath, "SELF_TEST_OK")`, and `Environment.Exit(0)` (on any exception, write `"SELF_TEST_ERROR: " + ex` to `logPath` and `Environment.Exit(1)`).

- [ ] **Step 2: Write `overlay/scripts/package-release.ps1` to publish, stage minimal headless PoB2 files, strip GUI bloat, and run an out-of-repo temp extraction smoke test**
  `overlay/scripts/package-release.ps1` performs:
  1. `dotnet publish overlay/PoB2Overlay/PoB2Overlay.csproj -c Release -r win-x64 --self-contained true -o overlay/dist/PoB2Overlay-win-x64`
  2. Stages `pob2\src\` copying `src\*` (`OverlayBridge.lua`, `HeadlessWrapper.lua`, `_SimpleGraphic.def.lua`, `Launch.lua`, `GameVersions.lua`, `manifest.xml`, `Classes\`, `Modules\`, `Data\`, and only non-image `.lua`/`.json`/`.txt` files under `TreeData\` — skipping `src\Export\`, `src\Builds\`, and bulky `.png`/`.dds`/`.jpg` tree sprite textures if `--headless-self-test` passes without them; automatically retains any file if needed).
  3. Stages `pob2\runtime\` copying `runtime\lua\**` and only headless-required native DLLs (`lua51.dll`, `zlib1.dll`, `z.dll`, `lzip.dll`, `zstd.dll`, `lua-utf8.dll`, `re2.dll`, `abseil_dll.dll`, `fmt.dll`, `socket.dll`, `concrt140.dll`, `msvcp140*.dll`, `vcruntime140*.dll`), explicitly **excluding** GUI binaries (`Path*Building*.exe`, `SimpleGraphic.dll`, `glfw3.dll`, `libGLESv2.dll`, `libEGL.dll`, `d3dcompiler_47.dll`, `libwebpdecoder.dll`, `Update.exe`, `SimpleGraphic\**`).
  4. Compresses `overlay/dist/PoB2Overlay-win-x64` into `overlay/dist/PoB2Overlay-win-x64.zip`.
  5. **Out-of-Repo Extraction Smoke Test (Mandatory Gate):** Extracts `PoB2Overlay-win-x64.zip` into `$env:TEMP\PoB2Overlay_SmokeTest` (completely outside `<repoRoot>` so ancestor repo fallback cannot mask missing staged files!), runs `$proc = Start-Process -FilePath "$smokeDir\PoB2Overlay.exe" -ArgumentList @("--headless-self-test", "$smokeDir\self-test.log") -Wait -PassThru`, asserts `$proc.ExitCode -eq 0` and `(Get-Content "$smokeDir\self-test.log") -match "SELF_TEST_OK"`, asserts zero GUI DLLs (`SimpleGraphic.dll`, `libGLESv2.dll`, `d3dcompiler_47.dll`) exist in the zip, prints final `.zip` size, and cleans up `$env:TEMP\PoB2Overlay_SmokeTest`.

- [ ] **Step 3: Run `package-release.ps1` and verify out-of-repo extracted bundle passes `SELF_TEST_OK`**
  Run:
  ```powershell
  powershell -ExecutionPolicy Bypass -File overlay/scripts/package-release.ps1
  ```
  Expected: `dotnet publish` succeeds, staging completes, out-of-repo `$env:TEMP\PoB2Overlay_SmokeTest\PoB2Overlay.exe --headless-self-test <logPath>` exits `0` writing `SELF_TEST_OK` to `<logPath>`, and `overlay/dist/PoB2Overlay-win-x64.zip` is created.

- [ ] **Step 4: Write `overlay/README.md` covering End-User Setup, Developer Workflow, Windowed Fullscreen/UAC Troubleshooting, and Upstream PoB2 Updates**
  Include:
  - End-user quick start (unzip `PoB2Overlay-win-x64.zip`, set PoE2 to *Windowed Fullscreen*, load local `.xml` or paste `pobb.in`/Maxroll link, hover item + `Ctrl+D`, `Tab` to switch slots, `Esc` to close).
  - UAC / Administrator matching note & GGG ToS compliance summary.
  - Developer build/test/package commands (`python overlay/scripts/test_overlay_bridge.py`, `dotnet test overlay/PoB2Overlay.sln`, `powershell -File overlay/scripts/package-release.ps1`) and `git fetch upstream-poe2 && git merge upstream-poe2/dev` update workflow.

- [ ] **Step 5: Run full verification suite (`test_overlay_bridge.py`, `dotnet test`, `git diff upstream-poe2/dev -- src runtime`) and commit Task 7**
  Run:
  ```powershell
  python overlay/scripts/test_overlay_bridge.py
  dotnet test overlay/PoB2Overlay.sln -c Release --nologo
  git status -s
  git add overlay/PoB2Overlay/App.xaml.cs overlay/scripts/package-release.ps1 overlay/README.md
  git commit -m "build(release): add self-contained win-x64 packager, out-of-repo smoke test, and README"
  ```
  Expected: All Python + xUnit + out-of-repo smoke tests pass, `overlay/dist/` remains git-ignored, and zero upstream tracked PoB2 files are modified.
