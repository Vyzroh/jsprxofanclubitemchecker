# Path of Exile 2 Standalone PoB2 Item-Checker Overlay — Design Specification

**Date:** 2026-12-13  
**Status:** Design Proposed (User-Approved Architecture; Ready for Review & Implementation Plan)  
**Target Repository:** `c:\Users\vyzzr\Documents\jsprxofanclubitemchecker` (to be migrated onto `PathOfBuildingCommunity/PathOfBuilding-PoE2` `dev`)

---

## 1. Intent & Why

When evaluating loot or trade/vendor items inside *Path of Exile 2* (PoE2), players currently have to Alt-Tab out of the game, copy the item (`Ctrl+C`), switch to *Path of Building (PoE2)*, paste the item into the Items tab, and inspect both the hover stat-difference tooltip and the left-hand character stats sidebar.

This project provides a **standalone, ToS-compliant Windows in-game overlay** powered directly by an embedded, persistent headless *Path of Building (PoE2)* calculation engine—**without requiring the PoB2 GUI application to be open**. When hovering over an item in PoE2 and pressing **`Ctrl+D`**, a non-focus-stealing topmost overlay appears over the game showing two synchronized panels side-by-side:

1. **Panel 1 — Overall Character Stats Sidebar (`Before -> After (Δ)`):** PoB2's left-sidebar summary stats (Offence/DPS, Hit/Crit/Speed, Attributes, Effective Hit Pool, Phys/Ele/Chaos Max Hit, Life, Mana, Spirit, Evasion/Armour/Block/Phys Reduction, Fire/Cold/Lightning/Chaos Resistances + Overcap, Movement Speed Modifier, and Presence Radius), showing current baseline values alongside the exact new values and green/red deltas if the hovered item is equipped in the selected slot.
2. **Panel 2 — Hovered Item Card & PoB2 Stat-Difference Breakdown:** The formatted PoE2 item card (rarity header, name/base, weapon/defence/spirit properties, requirements colored against character level/attributes, rune/implicit/explicit/desecrated modifiers, corruption state) followed by PoB2's *"Equipping this item in `<Slot>` will give you: (replacing `<Equipped Item>`)"* green/red stat-delta summary.

---

## 2. Goals, Non-Goals, and Anti-Goals

### Goals
- **Sub-75 ms `Ctrl+D` response time:** Keep the PoB2 LuaJIT calculation engine warm in memory so `Ctrl+D` -> clipboard copy -> item parse -> multi-slot calculation -> dual-panel render feels instantaneous (`~10–25 ms` Lua evaluation + `~15–35 ms` clipboard round-trip).
- **Standalone operation (no PoB2 GUI required):** Run as a lightweight background tray app that hosts `runtime/lua51.dll` directly in-process and loads builds from local PoB2 `.xml` files, compressed share codes, or `pobb.in` / `maxroll` / `poe.ninja` links.
- **Live build-file hot-reload:** Automatically detect saves to the active `.xml` build file (via `FileSystemWatcher`) so if the user *does* edit and save their build in external PoB2, the overlay updates automatically without restarting.
- **Zero-latency multi-slot, loadout & build-context switching:** Pre-compute all valid candidate slots (e.g., `Ring 1` vs. `Ring 2`, `Charm 1..3`, `Weapon 1` vs. `Weapon 2`, allocated `Jewel` sockets) in one pass so switching candidate slot tabs takes `0 ms`, and allow quick in-overlay controls for **Multi-Loadout / Progression-Stage switching** (e.g., *Act 1–3*, *Early Maps*, *Endgame* — syncing Tree Spec + Skill Set + Item Set + Config Set), Weapon Set (`I` / `II`), Main Skill, and Item Quality (`Actual` vs. `20%`).
- **Dual dev-checkout & shareable standalone `win-x64` release bundle:** Work seamlessly both when launched directly from a developer's git checkout (`<repoRoot>\src` + `<repoRoot>\runtime`) and when packaged as a self-contained `win-x64` `.zip` release that other players can download and run without installing `.NET` or `git`.
- **Clean upstream maintainability:** Isolate all custom code so pulling league/patch updates from `PathOfBuildingCommunity/PathOfBuilding-PoE2` (`dev`) produces zero or near-zero merge conflicts.

### Non-Goals (Out of Scope for v1)
- Trade market price-checking or querying GGG's Trade API (tools like *Exiled Exchange 2* and *Sidekick* already cover trade pricing; this overlay focuses 100% on offline build-impact calculation).
- Full build editing (passive tree allocation, gem link editing, item crafting) inside the overlay—PoB2 itself remains the build editor.
- Linux or macOS overlay support (v1 targets Windows 10/11 x64 desktop APIs).
- Live GGG OAuth character API syncing inside the standalone host for v1 (local PoB2 `.xml` files, share codes, and `pobb.in`/`maxroll`/`poe.ninja` links are primary; users importing via GGG OAuth in PoB2 automatically save `.xml` to `Builds\`).

### Anti-Goals (Hard Boundaries — Never Do These)
- **NO GGG ToS violations:** Never inject DLLs into the PoE2 process, never hook DirectX 12 / Vulkan (`Present`/swapchain), never call `OpenProcess` / `ReadProcessMemory` on PoE2, never read unpacked `Content.ggpk`/bundle memory from the running client, never sniff network packets, and never automate gameplay/mouse movement/clicks or send server-side actions.
- **NO focus stealing from PoE2:** Popping up the overlay on `Ctrl+D` must never deactivate the PoE2 window, interrupt held movement/mouse buttons, or minimize the game.
- **NO global `Ctrl+D` hijacking outside PoE2:** Pressing `Ctrl+D` in a web browser, IDE, or Windows Explorer must pass through untouched (`Ctrl+D` is intercepted **only** when a PoE2 client executable is the active foreground window).
- **NO "stuck `Ctrl` / `Alt`" modifier bugs:** Never synthesize `Alt` (`Ctrl+Alt+C`) by default and never prematurely send `VK_CONTROL` key-up while the user is physically holding `Ctrl`.
- **NO invasive edits across PoB2 `src/`:** Do not scatter overlay logic across existing PoB2 Lua modules (`Launch.lua`, `Main.lua`, `ItemsTab.lua`, `Build.lua`) where upstream PoB2 commits will constantly conflict.

---

## 3. Constraints

### GGG Terms of Use & Game Client Constraints
- **Governing Policy:** GGG's shared Terms of Use (`https://www.pathofexile.com/legal/terms-of-use-and-privacy-policy`, Section 7 Restrictions) prohibits client/memory modification and automation, while tolerating external OS-level topmost windows paired with single-keypress client-side clipboard reads (`Ctrl+C` performs **0 server-side actions**).
- **Display Mode Requirement:** PoE2 **must** run in **Windowed Fullscreen** or **Windowed** mode. Exclusive Fullscreen bypasses the Windows Desktop Window Manager (DWM), preventing external topmost windows from rendering above the game without minimizing it.
- **UAC / UIPI Privilege Matching:** Windows User Interface Privilege Isolation (UIPI) blocks a standard-privilege process from receiving low-level hotkeys or sending `SendInput` (`VK_C`) when the foreground game runs Elevated (as Administrator). Both PoE2 and the overlay should run at matching privilege levels (standard user recommended).

### Workstation & Runtime Constraints (Verified on Target Machine)
- **OS & Architecture:** Windows x64 (`runtime/` ships 64-bit PE `0x8664` binaries; legacy 32-bit `runtime-win32.zip` lacks 64-bit parity and must **not** be used).
- **Installed & Ready Toolchains:**
  - `.NET SDK 7.0.410` with `Microsoft.WindowsDesktop.App` (`7.0.20` and `9.0.14`) — compiles Win32/WPF/WinForms + P/Invoke directly.
  - `Microsoft Edge WebView2 Runtime 159.0.4402.55` — already installed system-wide.
  - `Node.js v26.15.0` (`npm`, `pnpm`) and `Python 3.13.5`.
- **Missing Toolchain Constraint:** Visual Studio C++ Build Tools (`cl.exe` / `link.exe`) and MinGW (`gcc`) are **not** installed on this workstation. The chosen `.NET` + P/Invoke architecture requires **zero C/C++ compilation**, using PoB2's precompiled x64 `runtime/lua51.dll` (LuaJIT 2.1 with `luaopen_ffi` + `luaopen_jit`) and `runtime/zlib1.dll` (`zlib 1.3.1`).

---

## 4. Approaches Considered & Chosen Approach

Three standalone Windows architectures were evaluated against the machine's installed runtimes and PoB2's bundled x64 binaries:

| Option | Summary | Key Pros | Key Cons |
| :--- | :--- | :--- | :--- |
| **Option 1 (Chosen): `.NET 7` Win32/WPF Native Host + WebView2 (HTML/CSS) + In-Process `lua51.dll` Worker** | C# host handles Win32 keyboard/clipboard hooks, `WS_EX_NOACTIVATE` topmost windowing, tray icon, `FileSystemWatcher`, and P/Invokes `runtime/lua51.dll` on a dedicated background thread; pre-warmed transparent WebView2 renders the dual-panel UI. | Zero C++ compiler needed; clean native Win32 hook/focus control; WebView2 already installed; HTML/CSS Grid/Flexbox renders PoE2 item cards, rune dividers, and 3-column stat diff tables crisply at any DPI; single process (`~10–12 ms` warm eval, zero IPC port/pipe issues). | Requires pre-initializing a hidden transparent WebView2 instance at startup (`DefaultBackgroundColor = Transparent`) so the first `Ctrl+D` popup has zero cold-render latency. |
| **Option 2: Pure `.NET 7` WPF + In-Process `lua51.dll` Worker** | Same C# native host and in-process `lua51.dll` worker, but renders both panels purely in WPF XAML (`AllowsTransparency="True"`). | Zero browser engine overhead; single framework; low memory footprint. | Building and maintaining complex PoE2 item card typography, inline `^xRRGGBB` rich-text spans, dynamic multi-column delta tables, and responsive panel sizing is significantly more verbose and rigid in XAML than HTML/CSS. |
| **Option 3: Electron (`Node v26`) + Warm Headless PoB2 Worker** | Chromium/Electron main + renderer process (similar to *Exiled Exchange 2*) talking to a headless LuaJIT worker. | Web UI stack familiar to web developers. | `~180+ MB` Chromium distribution; no `cl.exe` on machine makes `node-gyp` native modules brittle (requiring prebuilt `koffi` or a sidecar `.exe`); Electron's `globalShortcut` hijacks `Ctrl+D` OS-wide unless replaced by a native foreground-scoped hook anyway. |

### Why Option 1 Was Chosen (Including Engine Hosting Sub-Decision)
1. **Native Win32 precision + Web UI velocity:** Win32 low-level input hooks (`WH_KEYBOARD_LL`), `SendInput`, `WM_CLIPBOARDUPDATE`, and `WS_EX_NOACTIVATE` non-focus-stealing topmost windows are first-class citizens in `.NET` P/Invoke, while HTML/CSS inside the already-installed WebView2 runtime is ideal for dense, high-contrast PoE2 item cards and aligned stat-comparison tables.
2. **In-process `runtime/lua51.dll` beats spawning `Path of Building.exe`:** Binary inspection revealed `runtime/Path{space}of{space}Building.exe` uses `IMAGE_SUBSYSTEM_WINDOWS_GUI` (`subsystem: 2`) and explicitly imports `AllocConsole` + `WriteConsoleW` when running `#@` headless scripts—which can flash a console window and bypass redirected `stdout` pipes despite `CREATE_NO_WINDOW`. Hosting `runtime/lua51.dll` directly on a dedicated C# thread via 7 standard Lua C API P/Invoke calls completely eliminates console flashes, TCP port conflicts, firewall prompts, and orphaned child processes, and achieved **`10.0–12.4 ms`** warm item-check latency in live benchmarking on this machine.

---

## 5. Repo Migration to `PathOfBuilding-PoE2`

> **Important Scope Separation:** Currently, `c:\Users\vyzzr\Documents\jsprxofanclubitemchecker` (`origin`: `https://github.com/Vyzroh/jsprxofanclubitemchecker`) is a clone of **PoE1** `PathOfBuildingCommunity/PathOfBuilding` (`v2.69.1`). Passing PoE2 items to the PoE1 codebase fails base-item lookup (`data.itemBases[baseName] == nil`) and lacks PoE2 stats (`Spirit`, `Presence Radius`, Crossbows, Focus, Quarterstaves, Spears, Flails, Belt Charms, Runes/Soul Cores, Desecrated mods, and PoE2 `0_1+` passive trees).

Before or as Step 0 of implementation, the repository must transition cleanly onto **`PathOfBuildingCommunity/PathOfBuilding-PoE2` (`dev` branch)** while keeping custom overlay code strictly isolated:

### File Isolation Boundary
All custom project files live in exactly three isolated paths that **do not exist upstream**:
1. `docs/superpowers/` — Design specs and implementation plans.
2. `overlay/` — The `.NET 7` standalone host, WebView2 frontend, tests, and self-contained `win-x64` release staging script (`PoB2Overlay.sln`, C# project, static HTML/CSS/JS assets, packaging script).
3. `src/OverlayBridge.lua` — A single self-contained Lua bridge script that `dofile("HeadlessWrapper.lua")`s and exposes JSON commands to the C# `lua51.dll` host **without modifying `Launch.lua`, `HeadlessWrapper.lua`, `_SimpleGraphic.def.lua`, `ItemsTab.lua`, or `Build.lua`**.

### Safe Git Transition Procedure (For the Implementation Plan)
1. **Backup / Preserve Specs First:** Commit or stash/copy `docs/superpowers/` to a temporary branch (e.g., `poe1-archive` or `specs-backup`) so zero design/plan docs are lost.
2. **Add PoB2 Upstream Remote:**
   - Add `upstream-poe2` pointing to `https://github.com/PathOfBuildingCommunity/PathOfBuilding-PoE2.git` and fetch `upstream-poe2/dev`.
3. **Switch `dev` Base to `upstream-poe2/dev`:**
   - Since PoE1 PoB and PoE2 PoB have diverged histories, create/reset the working branch from `upstream-poe2/dev` (keeping the old PoE1 `dev` state safely tagged/branched locally as `archive/poe1-2.69.1` first), then restore `docs/superpowers/` onto the new PoB2-based branch.
   - Verify `runtime/lua51.dll`, `runtime/zlib1.dll`, `runtime/lua/dkjson.lua`, `runtime/lua/base64.lua`, `runtime/lua/xml.lua`, and `src/HeadlessWrapper.lua` are present in the PoB2 tree.
   - **Git safety rule:** Do **not** `git push --force` to `origin` without explicit user confirmation.
4. **Future Upstream Updates:** Because zero tracked upstream PoB2 files are modified, updating for a new PoE2 league/patch is a clean `git fetch upstream-poe2 && git merge upstream-poe2/dev` (or `git rebase upstream-poe2/dev`).

---

## 6. System Architecture & Data Flow

```mermaid
flowchart LR
    subgraph PoE2["Path of Exile 2 (Windowed Fullscreen)"]
        Game["Hovered Item in PoE2"]
    end

    subgraph Host[".NET 7 Standalone Process (PoB2Overlay.exe)"]
        Hook["Scoped WH_KEYBOARD_LL Hook<br/>(Only when PoE2 is foreground)"]
        Clip["Safe Ctrl+C Synthesizer<br/>(VK_C down/up) + Clipboard Listener"]
        Tray["System Tray + Settings<br/>+ FileSystemWatcher (Builds/*.xml)"]
        Queue["Single-Thread Lua Job Queue<br/>(Channel / BlockingCollection)"]
        LuaVM["Dedicated LuaJIT Thread<br/>(P/Invoke runtime/lua51.dll + zlib1.dll)<br/>src/OverlayBridge.lua"]
        WV2["Topmost Non-Activating Overlay Window<br/>(WS_EX_TOPMOST | WS_EX_NOACTIVATE)<br/>Pre-warmed Transparent WebView2"]
    end

    subgraph Disk["Local Files & Web Imports"]
        XML["Documents/Path of Building (PoE2)/Builds/*.xml"]
        Cache["%LOCALAPPDATA%/PoB2Overlay/settings.json + last_build.xml"]
        Sites["pobb.in / maxroll / poe.ninja<br/>(HTTPS via C# HttpClient)"]
    end

    Game -- "1. User presses Ctrl+D" --> Hook
    Hook -- "2. Suppress D, tap VK_C" --> Clip
    Clip -- "3. Read item text on WM_CLIPBOARDUPDATE" --> Queue
    XML -- "Auto-discover & hot-reload" --> Tray
    Sites -- "Fetch & ZLib inflate" --> Tray
    Cache <--> Tray
    Tray -- "Load / reload XML" --> Queue
    Queue -- "4. Serialized lua_pcall" --> LuaVM
    LuaVM -- "5. JSON {buildMeta, itemCard, baseStats, candidates[]}" --> WV2
    WV2 -- "6. User switches loadout/slot/skill/weapon-set" --> Queue
```

---

### 6.1 Native `.NET 7` Host, Input Hook & Window Lifecycle

1. **Single-Instance & System Tray App:**
   - Enforces single instance via named `Mutex` (`Local\PoB2StandaloneOverlay`).
   - Lives in the Windows notification area (system tray) with context menu actions: *Select Build XML...*, *Import Share Code / URL...*, *Show Last Item Check*, *Reload Current Build*, *Settings (Hotkey / Quality Mode)*, and *Exit*.
2. **Foreground-Scoped Low-Level Keyboard Hook (`WH_KEYBOARD_LL`):**
   - On `WM_KEYDOWN` / `WM_SYSKEYDOWN` for `VK_D` while `Ctrl` (`VK_LCONTROL` / `VK_RCONTROL`) is pressed (and `Alt`/`Shift`/`Win` are not pressed):
   - Query `GetForegroundWindow()` -> `GetWindowThreadProcessId()` -> process image basename (cached per `HWND` to keep the hook callback `< 0.2 ms`).
   - **Allowlist:** Match PoE2 client process names (`PathOfExileSteam.exe`, `PathOfExile.exe`, `PathOfExile_x64.exe`, `PathOfExile2.exe`, `PathOfExile_x64Steam.exe`, configurable in `settings.json`) or window class `POEWindowClass`.
   - If the foreground window is **not** PoE2 (and not our own overlay), immediately call `CallNextHookEx` so `Ctrl+D` works normally in browsers and other apps.
   - If the foreground window **is** PoE2: return non-zero (`1`) to swallow `VK_D` so PoE2 does not receive `D`, and enqueue an asynchronous capture task off the hook callback thread (never block inside `WH_KEYBOARD_LL`, or Windows silently unhooks slow callbacks).
3. **Safe `Ctrl+C` Synthesis & Clipboard Capture (Zero Stuck-Modifier Race):**
   - Snapshot `uint prevSeq = GetClipboardSequenceNumber()` and optionally snapshot existing plain-text clipboard content (if `< 64 KB` and not already a PoE item) for restoration.
   - Because the user is *already* physically holding `Ctrl`, synthesize **only `VK_C` key-down followed by `VK_C` key-up** via `SendInput` (if `GetAsyncKeyState(VK_CONTROL)` confirms `Ctrl` is still down; if the user released `Ctrl` ultra-fast within those ~2 ms, send a clean atomic `[Ctrl down, C down, C up, Ctrl up]` sequence). **Never** synthesize `Alt` (`Ctrl+Alt+C`) by default, avoiding PoE2's stuck-Alt bug and `advancedCopy` scaling bugs.
   - Wait asynchronously for `WM_CLIPBOARDUPDATE` (via `AddClipboardFormatListener`) or poll `GetClipboardSequenceNumber() != prevSeq` every `4 ms` up to a **`90 ms` timeout**.
   - Read `CF_UNICODETEXT` with bounded retry (`3` attempts x `5 ms` backoff in case another clipboard watcher briefly locks `OpenClipboard`). Restore previous non-item clipboard text if clipboard-restore is enabled.
4. **Topmost Non-Activating Window Lifecycle & Positioning:**
   - Extended window styles applied via `SetWindowLongPtr(GWL_EXSTYLE)`:
     - `WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE` (hides from Alt-Tab switcher and guarantees clicking or showing the window never steals keyboard/window focus from PoE2).
   - Shown via `ShowWindow(hwnd, SW_SHOWNOACTIVATE)` and `SetWindowPos(hwnd, HWND_TOPMOST, ..., SWP_NOACTIVATE | SWP_SHOWWINDOW)`.
   - **Positioning:** Determine the monitor containing the cursor (`MonitorFromPoint(cursorPos, MONITOR_DEFAULTTONEAREST)` -> `GetMonitorInfoW` work area). Position the dual-panel container near the cursor (offset horizontally so it does not cover the hovered inventory/ground slot directly under the cursor) and **clamp strictly inside the monitor's `rcWork` bounds** respecting per-monitor DPI scaling.
   - **Dismissal Rules:**
     - Pressing **`Esc`** while the overlay is visible dismisses the overlay (swallowing `Esc` once so PoE2 doesn't also open the pause menu, or configurable pass-through).
     - Pressing **`Ctrl+D` again** on a new item updates the overlay in-place without hide/show flicker.
     - **Click-outside PoE2 resume:** If the user clicks back inside PoE2 outside the overlay bounds (detected via lightweight mouse click check or cursor leaving a configurable distance margin / clicking the overlay's `×` button), hide the overlay cleanly (`ShowWindow(SW_HIDE)`).
     - If PoE2 loses foreground to another desktop app (Alt-Tab to browser), auto-hide the overlay until returning.

---

### 6.2 Warm In-Process `runtime/lua51.dll` Worker Thread

LuaJIT states are single-threaded and have thread-affinity assumptions around JIT stack/FFI state. The C# host runs **one dedicated long-lived `Thread` (`IsBackground = true`, `"PoB2-LuaJIT-Worker"`)** consuming commands from a `Channel<LuaCommand>` (each carrying a `TaskCompletionSource<string>`).

#### P/Invoke Surface (`runtime/lua51.dll`)
Call `SetDllDirectoryW("<repoRoot>\\runtime")` before loading `lua51.dll`, and set the worker's working directory (`Environment.CurrentDirectory`) to `<repoRoot>\src` so PoB2's relative `LoadModule` / `io.open` paths resolve identically to GUI PoB2. Only **7 standard Lua 5.1 C exports** are required:
- `IntPtr luaL_newstate()`
- `void luaL_openlibs(IntPtr L)`
- `int luaL_loadbuffer(IntPtr L, byte[] buff, UIntPtr sz, string name)` (UTF-8 clean, supports embedded nulls)
- `void lua_pushlstring(IntPtr L, byte[] s, UIntPtr len)`
- `void lua_getfield(IntPtr L, int idx, string k)` (to look up global bridge entry point `OverlayBridge_Dispatch`)
- `int lua_pcall(IntPtr L, int nargs, int nresults, int errfunc)`
- `IntPtr lua_tolstring(IntPtr L, int idx, out UIntPtr len)` + `void lua_settop(IntPtr L, int idx)` + `void lua_close(IntPtr L)`

#### Three Mandatory Headless Bootstrap Rules (Empirically Verified)
Before `src/OverlayBridge.lua` executes `dofile("HeadlessWrapper.lua")`, it **must** apply these three fixes discovered during live `lua51.dll` testing:
1. **Define global `arg = {}`:** `luaL_newstate()` does not create CLI `_G.arg`; without `arg = {}`, `Modules/Main.lua` crashes during `Init` with `attempt to index global 'arg' (a nil value)`.
2. **Stub `io.read = function() return "" end`:** `HeadlessWrapper.lua` calls `io.read("*l")` whenever `__mainObject__.promptMsg` is set on startup error, which would otherwise deadlock the background worker thread forever. Instead, inspect `__mainObject__.promptMsg` after `dofile("HeadlessWrapper.lua")` and surface any error cleanly in JSON.
3. **Use PoB's chained constructors:** Always instantiate PoB classes as `new("Item"):Item(rawText)` and `new("Tooltip"):Tooltip()` (passing constructor args directly to `new("Item", rawText)` throws `Extra argument passed to new()` in `Modules/Common.lua`).

#### LuaJIT FFI `zlib1.dll` Override for `Inflate` & `Deflate`
In headless mode, `src/_SimpleGraphic.def.lua` stubs `Inflate(data)` and `Deflate(data)` to return `""`. After `dofile("HeadlessWrapper.lua")` (which executes `_SimpleGraphic.def.lua`), `src/OverlayBridge.lua` overrides global `Inflate` and `Deflate` in-memory using LuaJIT `require("ffi")` bound to `../runtime/zlib1.dll` (`zlib 1.3.1`):
- `Inflate(data)` uses `inflateInit2_(strm, 15 + 32, zlibVersion(), sizeof(z_stream))` — **`windowBits = 15 + 32` enables automatic Zlib + Gzip header detection**, satisfying both compressed share codes (Zlib) and internal PoB compressed data files like timeless/jewel lookup tables (Gzip).
- `Deflate(data, isGzip)` uses `deflateInit2_(strm, 6, Z_DEFLATED, isGzip and (15 + 16) or 15, 8, Z_DEFAULT_STRATEGY, ...)`.

---

### 6.3 Lua `src/OverlayBridge.lua` API & JSON Contract

`src/OverlayBridge.lua` configures `package.path` (`./?.lua;../runtime/lua/?.lua;../runtime/lua/?/init.lua`) and `package.cpath` (`../runtime/?.dll`), boots `HeadlessWrapper.lua`, patches `Inflate`/`Deflate`, initializes an empty fallback build via `newBuild()`, and registers global `function OverlayBridge_Dispatch(requestJson) -> responseJson` using bundled `require("dkjson")`.

#### Supported Commands (`action`)
1. `ping` — Health/readiness check returning PoB2 version, tree version, and whether a user build is loaded.
2. `load_build_xml` — `{ action = "load_build_xml", xml = "<PathOfBuilding>...", buildName = "My Monk", sourcePath = "...", savedLoadoutIndex = 2 }`
   - Calls `loadBuildFromXML(req.xml, req.buildName)`.
   - Enumerates PoB2 **Loadouts** via `build:SyncLoadouts()` (`src/Modules/Build.lua`):
     - Uses `build.loadoutsList` / `build:GetLoadoutByName(loadoutName)` (which resolves `{ specId, itemSetId, skillSetId, configSetId }`, including `{braces}` link tags used by `maxroll` and `pobb.in` multi-stage guides).
     - Fallback for builds with multiple passive trees (`#build.treeTab.specList > 1`) that don't use synced loadout names: exposes each `specList` entry as a selectable stage (`{ index, name, treeSpecIndex = i, skillSetId = activeSkillSetId, itemSetId = activeItemSetId, configSetId = activeConfigSetId }`).
   - If `req.savedLoadoutIndex` (restored by C# from `settings.json` for this build path/hash) is valid, applies it immediately before warming calculations.
   - Runs an `OnFrame` pass to ensure `build.calcsTab.mainOutput` and `miscCalculator` are warm, resets `lastItemRaw = nil`, and returns `buildMeta` (including `loadouts` and `activeLoadoutIndex`) + `baseStats`.
3. `evaluate_item` — `{ action = "evaluate_item", rawItemText = "Item Class: ...", qualityMode = "actual" | "normalise20" }`
   - Sanitizes and parses `rawItemText` via `new("Item"):Item(rawItemText)`.
   - If `qualityMode == "normalise20"` and not `item.corrupted`, calls `item:NormaliseQuality()`. Calls `item:BuildModList()`.
   - Validates `item.base`: if `item.base == nil` (e.g., Currency, Waystone, Uncut Gem, Tablet, or unrecognized item class), returns `{ ok = true, kind = "non_equippable", itemHeader = ... }` cleanly without erroring.
   - Acquires `local calcFunc, calcBase = build.calcsTab:GetMiscCalculator()`.
   - Enumerates all valid candidate slots for the active weapon set (`ItemsTab.lua` logic: `itemsTab:IsItemValidForSlot(item, slotName)`, active weapon set / swap check, plus allocated jewel/charm sockets after `itemsTab:UpdateSockets()`). Also handles Flasks (`{ toggleFlask = item }`) and Charms/Tinctures (`{ toggleCharm = item }` / slot replacement per PoB2's `ItemsTab`).
   - Evaluates `calcFunc(override)` for each candidate slot and **sorts candidates using PoB2's exact slot ranker**:
     1. Empty slot (`selItemId == 0`) first
     2. Same unique / same base sub-type
     3. `output.FullDPS` -> `output.CombinedDPS` -> `output.TotalEHP` -> slot label.
   - For each candidate slot, computes:
     - `tooltipDiffLines`: formatted stat-delta lines via `build:AddStatComparesToTooltip(slotTooltip, calcBase, slotOutput, header)` (preserving structured color spans).
     - `sidebarStats`: full left-sidebar rows computed by iterating `build.displayStats` (and `build.minionDisplayStats` when applicable) against both `calcBase` and `slotOutput`, applying PoB2's `FormatStat` rules, `lowerIsBetter` polarity, absolute delta (`after - before`), and relative `%` delta.
4. `set_context` — `{ action = "set_context", loadoutIndex = 1..L, useSecondWeaponSet = true|false, mainSocketGroup = 1..N, qualityMode = "actual"|"normalise20" }`
   - If `loadoutIndex` is provided and differs from the active loadout: switches the build's progression stage via PoB2's `build:SetActiveLoadout(loadout)` (`Build.lua`, atomically updating `treeTab:SetActiveSpec`, `itemsTab:SetActiveItemSet`, `skillsTab:SetActiveSkillSet`, and `configTab:SetActiveConfigSet`; or `treeTab:SetActiveSpec` on tree-only fallback builds) and re-runs `build:SyncLoadouts()`. The C# host persists the chosen `loadoutIndex` keyed by build file path / XML hash in `%LOCALAPPDATA%\PoB2Overlay\settings.json` so re-opening the overlay remembers the player's current progression stage.
   - Updates `build.itemsTab.activeItemSet.useSecondWeaponSet` (and synced weapon-set passive spec if configured in PoB2) and/or `build.mainSocketGroup` if explicitly passed, sets `build.buildFlag = true`, ticks `runCallback("OnFrame")`, refreshes `buildMeta` (`skills`, `useSecondWeaponSet`, `activeLoadoutIndex`, `level`), and if a `lastItemRaw` is cached, immediately re-runs `evaluate_item` and returns the refreshed payload in `~15–25 ms`.

#### JSON Response Schema (`evaluate_item`)
```json
{
  "ok": true,
  "kind": "equippable",
  "buildMeta": {
    "buildName": "Invoker Ice Strike",
    "level": 88,
    "className": "Monk",
    "ascendClassName": "Invoker",
    "activeLoadoutIndex": 3,
    "loadouts": [
      { "index": 1, "name": "Act 1-3", "treeSpecIndex": 1, "skillSetId": 1, "itemSetId": 1, "configSetId": 1 },
      { "index": 2, "name": "Early Maps", "treeSpecIndex": 2, "skillSetId": 2, "itemSetId": 2, "configSetId": 2 },
      { "index": 3, "name": "Endgame", "treeSpecIndex": 3, "skillSetId": 3, "itemSetId": 3, "configSetId": 3 }
    ],
    "useSecondWeaponSet": false,
    "mainSocketGroup": 1,
    "skills": [
      { "index": 1, "label": "Ice Strike" },
      { "index": 2, "label": "Tempest Bell" }
    ],
    "qualityMode": "actual"
  },
  "itemCard": {
    "name": "Doom Band",
    "baseName": "Ruby Ring",
    "itemClass": "Rings",
    "rarity": "RARE",
    "unidentified": false,
    "corrupted": false,
    "quality": 0,
    "sections": [
      {
        "type": "header",
        "lines": [
          { "spans": [{ "text": "Doom Band", "color": "#FFFF77" }] },
          { "spans": [{ "text": "Ruby Ring", "color": "#FFFF77" }] }
        ]
      },
      {
        "type": "requirements",
        "lines": [
          { "spans": [{ "text": "Requires Level 48", "color": "#FFFFFF" }] }
        ]
      },
      {
        "type": "implicits",
        "lines": [
          { "spans": [{ "text": "+28% to Fire Resistance", "color": "#8888FF" }] }
        ]
      },
      {
        "type": "explicits",
        "lines": [
          { "spans": [{ "text": "+75 to maximum Life", "color": "#8888FF" }] },
          { "spans": [{ "text": "+35% to Cold Resistance", "color": "#8888FF" }] }
        ]
      }
    ]
  },
  "candidates": [
    {
      "slotName": "Ring 1",
      "slotLabel": "Ring 1",
      "isBest": true,
      "replacedItem": { "name": "Bramble Finger", "rarity": "RARE" },
      "tooltipHeader": "Equipping this item in Ring 1 will give you:",
      "tooltipDiffLines": [
        { "spans": [{ "text": "+42 to Total Life (+2.4%)", "color": "#33FF77" }] },
        { "spans": [{ "text": "+28% to Fire Resistance", "color": "#33FF77" }] },
        { "spans": [{ "text": "-12% to Lightning Resistance", "color": "#DD0022" }] }
      ],
      "sidebarStats": [
        {
          "group": "offence",
          "key": "TotalDPS",
          "label": "Hit DPS",
          "before": "142,580.4",
          "after": "148,910.2",
          "deltaText": "+6,329.8 (+4.4%)",
          "polarity": "positive",
          "labelColor": "#FFFFFF",
          "valueColor": "#FFFFFF"
        },
        {
          "group": "pools",
          "key": "Spirit",
          "label": "Total Spirit",
          "before": "160",
          "after": "160",
          "deltaText": "",
          "polarity": "neutral",
          "labelColor": "#FFFFFF",
          "valueColor": "#FFFFFF"
        }
      ]
    }
  ]
}
```
*(Note: PoB color escape codes `^0..^9` and `^xRRGGBB` from `src/Data/Global.lua` are parsed once in `OverlayBridge.lua` into clean `{ text, color }` spans so the frontend never leaks raw `^7` / `^x33FF77` tokens.)*

---

### 6.4 WebView2 Dual-Panel Overlay UI

1. **Zero-Cold-Start Initialization:**
   - On app startup, the overlay window creates and initializes `WebView2` while hidden off-screen/invisible, sets `CoreWebView2Controller.DefaultBackgroundColor = Color.Transparent`, loads the local virtual-hosted asset bundle (`https://overlay.local/index.html` via `SetVirtualHostNameToFolderMapping` — zero network sockets), and awaits `"ready"`.
   - C# communicates with WebView2 via `CoreWebView2.PostWebMessageAsJson(payload)` (zero HTTP serialization overhead); UI button clicks post back via `window.chrome.webview.postMessage(...)`.
2. **Compact Top Control Bar (Shared Across Both Panels):**
   - **Active Build Badge / Picker Trigger:** Shows build name, class/ascendancy, level, and auto-sync timestamp (plus a subtle *"Build updated"* pulse when `FileSystemWatcher` reloads).
   - **Loadout / Progression-Stage Dropdown (when `buildMeta.loadouts.length > 1`):** Compact selector (e.g., `Act 1–3`, `Early Maps`, `Endgame`) that dispatches `set_context({ loadoutIndex })` to switch synced Tree + Skills + Items + Config together. Hidden cleanly when a build only has a single loadout (`loadouts.length <= 1`) to avoid visual clutter.
   - **Main Skill Selector:** Compact dropdown of the active loadout's socket groups (`Ice Strike`, `Tempest Bell`, etc.).
   - **Weapon Set Toggle:** `[Set I]` / `[Set II]` pill switch.
   - **Quality Toggle:** `[Actual Q]` / `[20% Q]` pill switch.
   - **Candidate Slot Switcher (when `candidates.length > 1`):** `[Ring 1 ★]` `[Ring 2]` (or `[Weapon 1 ★]` `[Weapon 2]`, `[Charm 1..3]`, `[Jewel #1..N]`), also cycleable via **`Tab`** while the overlay is open. Switching tabs swaps both Panel 1's `After (Δ)` column and highlights the selected slot block in Panel 2 in **`0 ms`** client-side without re-calling Lua.
   - **Close (`×`) button** + `Esc` hint.
3. **Panel 1 (Left) — Overall Character Stats (`Before -> After (Δ)`):**
   - Renders PoB2's `BuildDisplayStats` rows grouped cleanly with subtle dark dividers matching PoB2's sidebar flow:
     - **Offence:** Average Hit / Average Damage, Attack/Cast Rate, Crit Chance, Effective Crit Chance, Crit Multiplier, Hit Chance, Hit DPS / DoT DPS / Total DPS / Full DPS.
     - **Attributes:** Strength, Dexterity, Intelligence (with red warning highlight if equipping the item drops an attribute below gear/gem requirements!).
     - **Mitigation & Max Hits:** Effective Hit Pool (EHP), Phys Max Hit, Elemental / Fire / Cold / Lightning Max Hit, Chaos Max Hit.
     - **Pools & Sustain:** Total Life, `%Inc Life from Tree`, Unreserved Life, Life Regen/Recovery, Energy Shield, Total Mana, Unreserved Mana, Mana Regen, **Total Spirit / Unreserved Spirit**.
     - **Defences & Resistances:** Armour, Phys. Damage Reduction, Evasion Rating, Evade Chance, Block Chance, Fire / Cold / Lightning / Chaos Resistances (including `(+overcap%)` so losing overcapped res vs. dropping below 75% cap is immediately obvious!).
     - **Utility:** Movement Speed Modifier, **Presence Radius**.
   - **3-Column Tabular Layout (`tabular-nums`):**
     - `Stat Label` | `Current` | `With Item (Δ)`
     - Unchanged rows stay muted/clean (`Current` value shown, `Δ` blank/dash) so changed rows in **PoB Green (`#33FF77`)** and **PoB Red (`#DD0022`)** pop out at a glance. Includes a quick `[All Stats | Changed Only]` filter pill for compact viewing.
4. **Panel 2 (Right) — Hovered Item Card & PoB2 Stat-Difference Tooltip:**
   - **Item Card:** Authentic dark PoE2 tooltip framing colored by rarity (`Normal` white, `Magic` blue, `Rare` yellow, `Unique` orange, `Relic` foil green), showing Item Name, Base Type, Quality/Spirit/Armour/ES/Evasion/Weapon DPS properties, `Sockets: S S`, Requirements (with unmet requirements highlighted red), Rune/Soul Core lines, Enchant/Implicit lines, Explicit/Desecrated/Fractured lines (unsupported PoB2 mods highlighted in PoB's `#F05050` red so the player knows if a brand-new mod isn't modeled by PoB2 yet!), and `Corrupted` / `Unidentified` tags.
   - **Stat-Difference Section:** Directly beneath the item card divider, renders PoB2's *"Equipping this item in `<Slot>` will give you: (replacing `<Equipped Item>`)"* delta lines for the active candidate slot (with secondary candidate slots collapsible/stacked below, matching PoB2's hover tooltip).

---

### 6.5 Build Loading, Persistence & Auto-Sync

1. **Auto-Discovery of Local PoB2 Builds Folder:**
   - Resolve the user's Documents folder via Win32 `SHGetKnownFolderPath(FOLDERID_Documents)` (`Environment.GetFolderPath(SpecialFolder.MyDocuments)`) so OneDrive-redirected `Documents` folders work seamlessly.
   - Default scan path: `<Documents>\Path of Building (PoE2)\Builds\` (recursively listing `*.xml`), with manual folder override supported for portable PoB2 installs (`<PoB2Dir>\Builds\`).
   - On first run, if `.xml` builds exist and none is configured yet, automatically load the most recently modified `.xml` build and notify via a brief status badge.
2. **`FileSystemWatcher` Live Hot-Reload:**
   - Watch the active `.xml` file's directory for `Changed` / `Created` / `Renamed` events (PoB2 may write via temp-file rename or overwrite).
   - Debounce events by **`300 ms`** and open with `FileShare.ReadWrite` retry (`3` attempts x `50 ms`) so mid-write file locks never crash.
   - Push `load_build_xml` to the Lua worker (`~80–150 ms` warm reload).
3. **Share Code & Build-Site URL Import (`pobb.in`, `maxroll`, `poe.ninja`):**
   - Users can paste either a raw PoB2 compressed share code or a URL (`https://pobb.in/<id>`, `https://maxroll.gg/poe2/pob/<id>`, `https://poe.ninja/poe2/pob/<id>`, `https://mobalytics.gg/...` raw code) into the Import dialog.
   - Because headless `_SimpleGraphic.def.lua` stubs `LaunchSubScript`, **all HTTPS requests happen in C# via `HttpClient`** (e.g., `GET https://pobb.in/pob/<id>`), then C# URL-safe Base64-decodes (`-` -> `+`, `_` -> `/`, padding `=`) and decompresses via `ZLibStream` / `GZipStream` (or delegates to Lua's `zlib1.dll` FFI `Inflate`), validates `<PathOfBuilding` root XML, loads it into the worker, and caches it to `%LOCALAPPDATA%\PoB2Overlay\last_build.xml` + `settings.json` for instant offline startup next session.

---

### 6.6 PoE2 Edge Cases & Error UX

| Scenario | Behavior |
| :--- | :--- |
| **`Unidentified` Gear Item** | `Item.lua` parses base type + base defences/weapon stats with 0 explicit mods and sets `unidentified = true`. Overlay displays a prominent amber banner on Panel 2: *"Unidentified — comparing base item stats only"* and still shows base-type `Before -> After` impact (useful for checking base upgrade potential or implicit values). |
| **Runes / Soul Cores, Desecrated Mods, Spirit & Charms** | Handled natively by `PathOfBuilding-PoE2`'s `Item.lua` and `ModRunes.lua` / `ModVeiled.lua` from standard `Ctrl+C` text (`Sockets: S S`, `(rune)`, `(desecrated)`, `Spirit: N`, `Charm` slots). Unsupported mod lines render in PoB's `#F05050` red with a small *"1 unparsed mod (not included in calc)"* badge so players are never misled by a silently ignored modifier. |
| **Non-Equippable Item (`Currency`, `Waystones`, `Uncut Gems`, `Tablets`, `Relics/Quest`)** | When `Ctrl+D` is pressed over non-gear, show a compact info toast/mini-card (`"<Item Name> (<Item Class>) — not an equippable character item"`) that auto-dismisses after `2.5 s` or on `Esc`, rather than failing silently or crashing `IsItemValidForSlot`. |
| **Empty Space Hover (No Item Under Cursor)** | `GetClipboardSequenceNumber()` does not increment within `90 ms` (or clipboard text does not start with `Item Class:` / `Rarity:`). Do **not** pop up a stale previous item; either do nothing or flash a tiny `1.2 s` subtle pill near cursor (`"No item hovered"`). |
| **2H <-> 1H + Offhand / Focus / Shield Transitions** | PoB2's `CalcSetup.lua` automatically disables incompatible off-hand `Weapon 2` (e.g., equipping a Quarterstaff/Crossbow/2H Mace while currently wearing Wand + Focus, or equipping a Shield/Focus while wearing a 2H weapon). When `Weapon 2` is displaced, Panel 2 explicitly notes `"(also unequipping <Offhand Name>)"` if both slots are affected. |
| **No Build Loaded Yet** | Pressing `Ctrl+D` still displays **Panel 2's Item Card**, while Panel 1 shows an inline *"No PoB2 build loaded — Pick a `.xml` build or paste a `pobb.in` / PoB2 code"* button right in the header. |
| **Exclusive Fullscreen / Admin UIPI Mismatch** | Tray status & first-run diagnostics check if PoE2 is running elevated while `PoB2Overlay.exe` is non-elevated (`OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION)` elevation check) and surface a clear warning in the tray/settings dialog explaining UAC matching and PoE2's *Windowed Fullscreen* setting. |

---

### 6.7 Packaging, Path Resolution & Shareable `win-x64` Release Bundle

v1 must run seamlessly in **both** a local developer git checkout and a redistributable standalone `.zip` package shared with other players (who do **not** have `.NET`, `git`, or a repo clone installed):

1. **Deterministic PoB2 Engine Path Resolution:**
   At startup, `PoB2Overlay.exe` locates the PoB2 `src/` and `runtime/` directories in this exact precedence order:
   1. Explicit `pob2RootPath` override in `%LOCALAPPDATA%\PoB2Overlay\settings.json` (if configured and valid).
   2. **Bundled Portable Layout (`<AppBaseDir>\pob2\src` + `<AppBaseDir>\pob2\runtime`):** Used in distributed `.zip` releases where PoB2's headless scripts and runtime DLLs sit directly beside `PoB2Overlay.exe`.
   3. **Developer Checkout Layout (walking up ancestor directories from `<AppBaseDir>`):** Used during `dotnet run` / `F5` development inside `<repoRoot>\overlay\...`, automatically finding `<repoRoot>\src\OverlayBridge.lua` and `<repoRoot>\runtime\lua51.dll`.
2. **Self-Contained `win-x64` Publish & Staging Pipeline:**
   - A repeatable build/packaging script under `overlay/` runs `dotnet publish -c Release -r win-x64 --self-contained true` so the `.NET` WindowsDesktop runtime is bundled directly—requiring **zero `.NET` installation** on end-user machines.
   - The staging step populates `<publishDir>\pob2\` with:
     - `pob2\src\` (including `src\OverlayBridge.lua`, `HeadlessWrapper.lua`, `_SimpleGraphic.def.lua`, `Launch.lua`, `Classes\`, `Modules\`, `Data\`, `TreeData\`, and `manifest.xml` — excluding heavy dev-only folders like `src\Export\`).
     - `pob2\runtime\` containing **only headless-required binaries and Lua libraries**: `lua51.dll`, `zlib1.dll`, `z.dll`, `lzip.dll`, `zstd.dll`, `lua-utf8.dll`, `re2.dll` (plus its C++/Abseil runtime DLLs `abseil_dll.dll`, `fmt.dll`, `msvcp140*.dll`, `vcruntime140*.dll`, `concrt140.dll`), `socket.dll`, and `runtime\lua\**`.
     - **Strips unused GUI-only binaries & assets** (`Path of Building.exe`, `SimpleGraphic.dll`, `glfw3.dll`, `libGLESv2.dll`, `libEGL.dll`, `d3dcompiler_47.dll`, `libwebpdecoder.dll`, `SimpleGraphic\Fonts\`, `Update.exe`, and passive tree `.png`/`.dds` sprite textures if verified unused by headless `PassiveTree.lua` metadata loading). The staging script runs an automated headless smoke check (`ping` + sample `load_build_xml` + `evaluate_item`) against the staged folder before zipping to guarantee no required DLL or data file was stripped.
3. **End-User Prerequisites & PoB2 Patch Updates:**
   - **OS & WebView2:** Runs on any Windows 10/11 x64 PC. Evergreen WebView2 Runtime is preinstalled on Windows 11 and current Windows 10; if `CoreWebView2Environment.GetAvailableBrowserVersionString()` throws on an older Windows 10 machine, `PoB2Overlay.exe` shows a clear native `MessageBox` offering a one-click link to Microsoft's official Evergreen WebView2 Bootstrapper.
   - **Updating for New PoE2 Patches:** Maintainer runs `git fetch upstream-poe2 && git merge upstream-poe2/dev` and re-runs the packaging script to produce an updated release `.zip` (power users can also drop an updated `pob2\src\` folder directly into their unpacked bundle).

---

## 7. Decisions: User-Confirmed vs. Proposed Defaults

### User-Confirmed Decisions
- **Trigger & Display:** Pressing `Ctrl+D` while hovering an item in PoE2 opens an in-game overlay showing **both** (1) overall character stats (`Before -> After` like PoB's left sidebar, including PoE2 stats like Spirit & Presence Radius) and (2) the hovered item card + PoB green/red stat-difference breakdown.
- **Operating Mode:** **Standalone overlay** that works **without** the PoB GUI application open.
- **Codebase Base:** Migrate this repository onto **`PathOfBuildingCommunity/PathOfBuilding-PoE2` (`dev` branch)**.
- **Architecture:** **Option 1** — `.NET 7` native Windows host + pre-warmed transparent `WebView2` (HTML/CSS) dual-panel UI + persistent warm in-process `runtime/lua51.dll` LuaJIT worker.
- **Distribution & Packaging:** Support **both** local dev-checkout execution and a **shareable self-contained `win-x64` release `.zip` bundle** (bundling `.NET`, `OverlayBridge.lua`, `src/`, and minimal headless `runtime/` files so other players can download and run without `.NET` or `git`).
- **Multi-Loadout / Progression-Stage Switching:** Include a **Loadout dropdown** in the overlay header (shown when `loadouts.length > 1`, persisted per build in `settings.json`) that switches synced PoB2 Loadouts (`Tree Spec` + `Skill Set` + `Item Set` + `Config Set`, e.g., *Act 1–3*, *Early Maps*, *Endgame*).

### Proposed Engineering Defaults (Open for User Override)
1. **Clipboard Copy Mode:** Default to synthesizing standard **`Ctrl+C`** (tapping `VK_C` only while physical `Ctrl` is held) rather than `Ctrl+Alt+C`, avoiding PoE2's stuck-Alt bug and `advancedCopy` magnitude-scaling issues.
2. **Item Quality Default:** Default to **`Actual Quality`** (evaluate the item exactly as hovered in-game), with a 1-click `[Actual Q | 20% Q]` toggle in the overlay header (remembered across checks).
3. **Hotkey Scope & Dismissal:** Intercept `Ctrl+D` *only* when PoE2 is the foreground window; dismiss overlay on `Esc`, clicking `×`, or clicking outside the overlay back into PoE2; cycle candidate slots (`Ring 1` / `Ring 2`) with `Tab` or mouse click.
4. **Sidebar Stat Visibility:** Default Panel 1 to showing **all active PoB2 sidebar stats** (matching PoB's left sidebar familiarity, with unchanged stats muted and changed stats highlighted green/red), plus a `[All | Changed Only]` toggle.
5. **Clipboard Preservation:** Snapshot plain-text clipboard content before `Ctrl+C` (when not already a PoE item) and restore it immediately after reading the hovered item text.

---

## 8. What's Left to the Builder

The following implementation details are intentionally left to the implementation plan and builder:
- Exact C# solution/namespace layout under `overlay/` (e.g., `overlay/PoB2Overlay/PoB2Overlay.csproj`, targeting `net7.0-windows` or `net9.0-windows` since both `7.0.20` and `9.0.14` WindowsDesktop runtimes are installed; verify `dotnet build` SDK target compatibility with installed `.NET SDK 7.0.410`, which targets `net7.0-windows`).
- Exact NuGet version of `Microsoft.Web.WebView2` (or thin COM hosting) and frontend asset structure (vanilla HTML/CSS/TypeScript or lightweight zero-build ES modules served via `SetVirtualHostNameToFolderMapping`).
- Exact CSS visual tokens (font sizes, panel widths/max-heights, scrollbar styling, dark-glass backdrop opacity, PoE2 rarity border artwork/gradients).
- Exact PoB2 `BuildDisplayStats.lua` / `ItemsTab.lua` / `Build.lua` (`SyncLoadouts` / `SetActiveLoadout`) field names once re-based onto `PathOfBuildingCommunity/PathOfBuilding-PoE2` `dev` (verifying any minor field differences between PoB1 `v2.69.1` and current PoB2 `dev`, such as Belt Charm slots and Weapon Set passive tree spec switching).
- Exact PowerShell/MSBuild staging script layout under `overlay/` for building the self-contained `win-x64` `.zip` release and verifying via an automated headless smoke test which `TreeData` sprite images (`.png`/`.dds`) vs. `.lua`/`.json` tree definitions can be safely excluded from the headless bundle.
- Automated test suite setup (`xUnit`/`NUnit` tests for C# clipboard parser, loadout persistence, P/Invoke `OverlayBridge.lua` integration tests with multi-loadout XMLs and sample PoE2 item texts covering Weapons, Crossbows, Sceptres with Spirit, Armour with Runes, Rings, Charms, Unidentified items, and Currency/Waystones).
