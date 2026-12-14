# PoB2 Standalone `Ctrl+D` Item-Checker Overlay

A standalone Windows in-game item checker for *Path of Exile 2* powered by an embedded headless *Path of Building (PoE2)* LuaJIT engine — **no running PoB2 GUI window required**.

When hovering over an item in PoE2 and pressing **`Ctrl+D`**, a non-focus-stealing overlay displays:
1. **Overall Character Stats (`Before → After (Δ)`):** DPS, Attributes, EHP, Max Hits, Life, Mana, **Spirit**, Defences, Resistances (with overcap), Movement Speed, and **Presence Radius**.
2. **Item Card & Stat-Difference Breakdown:** Rarity-framed PoE2 item card (including Runes/Soul Cores, Desecrated mods, Spirit, Charms, and Unidentified/Unparsed banners) plus *"Equipping this item in `<Slot>` will give you:"* green/red stat deltas across all candidate slots (`Ring 1/2/3`, `Charm 1..3`, `Weapon 1/2`, Jewels).

---

## End-User Quick Start (Standalone `.zip` Release)

1. Download and unzip `PoB2Overlay-win-x64.zip` anywhere (no `.NET` SDK or `git` installation needed; Windows 10/11 x64 + Evergreen WebView2 Runtime).
2. In *Path of Exile 2*, set **Display Mode** to **Windowed Fullscreen** (or **Windowed**). *(Exclusive Fullscreen prevents any external overlay from drawing over the game.)*
3. Run `PoB2Overlay.exe`. It sits in the Windows system tray and loads your build automatically:
   - **Path of Building (PoE2) users:** the newest PoE2 `.xml` build in your PoB2 build folder is loaded (`Documents\Path of Building (PoE2)\Builds\`, OneDrive-redirected Documents, or the custom **Build save path** set in PoB2's Options). Every time you save a build in PoB2 the overlay switches to it. Turn this off with the tray toggle **Follow Latest Saved PoB2 Build** to keep one build pinned.
   - **Characters from your account:** import the character in Path of Building (PoE2) (Import/Export Build → Import character) and save the build; the overlay switches to it on its own.
   - **Log in to Path of Exile** (only in builds that ship a GGG-registered API client id; off in the public release): right-click the tray icon → **Select / Import Build...** → **Log in to Path of Exile**, then pick a PoE2 character and press **Import Character**. Its gear, skills and passive tree are imported through the official Path of Exile API, kept as the active build, and re-downloaded when the overlay starts and every 15 minutes (or on demand with **Sync Character from Path of Exile** in the tray). Access is read-only (`account:characters`); log out in the dialog and revoke access any time under *Manage Applications* on pathofexile.com.
   - Or paste a PoB2 share code or `pobb.in` / `maxroll` / `poe.ninja` / `pob.codes` URL in the same dialog.
4. In PoE2, hover any item and press **`Ctrl+D`**:
   - **`Tab`** (or click slot pills): switch candidate slots (`Ring 1` / `Ring 2`, etc.) instantaneously.
   - **Header controls:** switch PoB2 **Loadouts** (e.g., Leveling vs. Endgame), **Main Skill**, **Weapon Set I / II / III**, **Actual Q / 20% Q**, and **All / Changed** stats.
   - **Equip in `<Slot>`:** puts the checked item into the build loaded in the overlay and remembers it. Use it on gear you are wearing when the build is missing it (PoB2 0.25.0 and older leave 1.0 items out of exports). It changes nothing in the game or in your PoB2 files; saving that build in PoB2 again replaces the overlay's copy.
   - **`Esc`**, **`×`**, or clicking back into PoE2 dismisses the overlay without stealing focus.
   - **`⚙` Settings** (in the overlay header, or **Settings...** in the tray menu): pick the colors for upgrades and downgrades, and change the item-check hotkey away from `Ctrl+D`. The hotkey can be one key on its own (`F1`–`F12`, `Insert`, `Home` and similar) or `Ctrl` plus a key. Keys the game or the overlay already uses, such as `Ctrl+C`, `Ctrl+V`, `Ctrl+F`, `Ctrl+Q/W/E/R/T`, plain letters, `Space`, `Enter`, `Esc` and `Tab`, are refused, and likely clashes get a warning. A new hotkey still sends exactly one `Ctrl+C` per press.

5. **Updates:** from version 0.1.5 the overlay checks the [releases page](https://github.com/Vyzroh/jsprxofanclubitemchecker/releases) when it starts. When a newer version is out you get a tray notification; click it (or **Install Update** in the tray menu) to read what's new and press **Update and Restart**. The overlay downloads the release zip, installs it only if its SHA-256 matches the checksum published with the release, swaps its files and restarts. Your settings, builds and login stay in `%LOCALAPPDATA%\PoB2Overlay`, and other files in the overlay folder are left alone. Turn the check, or pre-releases, off in **⚙ Settings → Updates**, and check by hand with **Check for Updates...** in the tray menu. Versions 0.1.4 and older can't update themselves, so download 0.1.5 by hand once.

### Troubleshooting & Third-Party Tool Rules
- **UAC / Admin Privilege Mismatch:** Do not run PoE2 "As Administrator" unless `PoB2Overlay.exe` runs at the same level; Windows UIPI blocks non-elevated `Ctrl+D` hooks and clipboard capture over elevated games.
- **Clipboard:** Each `Ctrl+D` reads the clipboard once. The optional tray setting **Restore Prior Clipboard** (off by default) adds a read of your own clipboard before the copy so it can put your text back.
- **Third-party tool rules:** Designed to follow GGG's published rules for third-party tools; only Grinding Gear Games decides what is allowed. Strictly external `WS_EX_TOPMOST | WS_EX_NOACTIVATE` window + `Ctrl+D` → `Ctrl+C` clipboard text read + 100% local PoB2 evaluation (optional read-only character download through the official API, `0` game actions, zero memory reading, zero DLL/DirectX/Vulkan hooking, zero gameplay/mouse automation).

---

## Developer Workflow

```powershell
# 1. Test headless LuaJIT bridge (src/OverlayBridge.lua)
python overlay/scripts/test_overlay_bridge.py

# 2. Build & run .NET 7 test suite (xUnit)
dotnet test overlay/PoB2Overlay.sln -c Release --nologo

# 3. Package self-contained win-x64 release zip + run out-of-repo smoke test
powershell -ExecutionPolicy Bypass -File overlay/scripts/package-release.ps1 -Version 0.1.5
```

### Publishing a Release

The in-app updater compares the running version with the release tags, so keep them in step:

1. Set `<Version>` in `overlay/PoB2Overlay/PoB2Overlay.csproj` (or pass `-Version`) to the new version, e.g. `0.1.5`.
2. Run the package script. Besides `PoB2Overlay-win-x64.zip` it writes `PoB2Overlay-win-x64.zip.sha256`.
3. Create the GitHub release with the tag `v0.1.5` and upload **both** files. Mark it as a pre-release for test builds; users who turned pre-releases off in Settings won't be offered it. The updater skips any release that has no checksum it can check against.

### Path of Exile API Client Id

Account import uses GGG's OAuth 2.1 authorization code flow for **public clients with PKCE** and never reuses Path of Building's own client. It needs this app's own OAuth client, registered with Grinding Gear Games (see the [developer docs](https://www.pathofexile.com/developer/docs); applications are granted by GGG and new applications may be closed). Register it as a public client with the `account:characters` scope and the redirect URI `http://127.0.0.1:18732/callback`.

Bake the id into a release, or set it per machine in `%LOCALAPPDATA%\PoB2Overlay\settings.json` (`PoeApiClientId`, `PoeApiRedirectUri`, `PoeApiContact`):

```powershell
powershell -ExecutionPolicy Bypass -File overlay/scripts/package-release.ps1 -PoeApiClientId yourclientid -PoeApiContact you@example.com
```

Without a client id the login button stays disabled and everything else works as before. Requests send the required `OAuth {clientId}/{version} (contact: ...)` User-Agent, follow the `X-Rate-Limit-*` / `Retry-After` headers (requests are held back locally before a limit would trip), and tokens are stored encrypted for the current Windows user (DPAPI).

### Pulling Upstream PoB2 Patch Updates
All custom files are isolated to `src/OverlayBridge.lua`, `overlay/`, and `docs/superpowers/` with zero modifications to tracked PoB2 files (`git diff upstream-poe2/dev -- src runtime` stays empty):

```powershell
git fetch upstream-poe2
git merge upstream-poe2/dev
```

---

This product isn't affiliated with or endorsed by Grinding Gear Games in any way.
