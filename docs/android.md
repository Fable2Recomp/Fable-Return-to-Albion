# Android (ARM64)

Refii runs on Android phones (ARM64, Android 12 / API 31 or newer) as a Godot app. The APK
holds the Godot host, the native runtime and a self-contained compiler: the player picks
their own Fable 2 ISO and title update on the phone, and the app extracts the game and
generates, compiles and links the game module there: about 20 minutes on a Galaxy S25+ and
70-80 on a Galaxy S10e, and again after any update whose phone compiler bundle differs
(runtime libraries, headers, hooks or version configs). The APK contains no game files,
generated source or game module.

Tested on a Galaxy S25+ (Snapdragon 8 Elite, 12 GB, Android 17) and a Galaxy S10e
(Snapdragon 855, 8 GB, Android 12): the game plays with an Xbox controller or touch
controls, saves and loads, and mods, photo mode, Murgo's mirror, the pub games and RexNet
co-op work, with the gaps listed at the end.

## What it changes outside Android

- **Native.** The runtime and host build with the NDK behind `if(ANDROID)` in CMake
  (`cmake/refii_android_toolchain.cmake`, `cmake/refii_android.cmake`, and the shadow SDK's
  `thirdparty/sdl_android.cmake`). Phone-only native code sits in `*_android` files beside
  the shared ones (`lifecycle_android.cpp`, `babel_text_hooks_android.cpp`,
  `refii_app_android.h`, the shadow SDK's `threading_owner_lifetime_android.h`), and the
  shadow SDK gains POSIX/Android paths for threads, fibers, input and the window. Desktop
  builds take the same sources.
- **C#.** Android-only code lives in `Godot/src/android` (Fable 2's own in
  `Godot/src/Titles/Fable2/android`), mostly as `partial` files of the shared classes it
  extends or `AndroidPlatformHost`; shared files keep at most a one-line platform hook.
  Textures upload through the shared `Engine_TextureUpload` pipeline, which probes GPU
  format support and runs ASTC transcoding when BC formats are unavailable. The NativeAOT
  export's MSBuild settings are in `Godot/src/android/Android.targets`. Shared code asks
  `Engine_Platform.IsAndroid`, not `OperatingSystem.IsAndroid()`, which is false under
  NativeAOT's linux-bionic.
- **Shaders.** The `lite` and `ultra_low` variants include the same shader bodies as the
  desktop; what they leave out is behind `#ifdef FABLE_LITE` and `FABLE_ULTRA_LOW` defines
  in those bodies, not in second copies.
- **Settings.** Lossless optimizations default ON across both desktop and Android. The
  unified 5-tier `graphics_preset` (`Ultra Low`, `Low`, `Balanced`, `High`, `Ultra`, plus
  `Custom`) in `Godot/src/launcher/settings/GraphicsPresets.cs` is shared across desktop and
  mobile builds and adapts to renderer and touch capabilities (`SettingMetadata.ActiveCapabilities`).
- **Godot.** The desktop runs our own Godot 4.8 on .NET 10. Android stays on the official
  4.7.1: `export-apk.py` takes its copy of the project back to it (`pin_android_engine`), so
  shared C# has to compile against both; a 4.8 name goes inside `#if GODOT4_8_OR_GREATER`. The Android
  templates carry seventeen engine patches (`tools/android/godot-patches/README.md`); the four
  C# binding races they fix (0004, 0005, 0007, 0008) are not Android-specific, only rarer on
  desktop.

Shared C# that runs on Android must also work under NativeAOT: no reflection-based
System.Text.Json (use `Engine_Json` and the source-generated contexts), no OpenSSL (hash
through `Engine_Hash`, no HTTPS), and no thread started from a module initializer.

## Where Android code goes

- Phone-only C# goes in `Godot/src/android` (one title's own in `Godot/src/Titles/<title>/android`), as a
  `partial` file of the shared class or a helper of its own. The shared file keeps at most a one-line
  call, gated by `Engine_Platform.IsAndroid`.
- Phone-only native code goes in a `*_android.cpp/.h` beside the shared file, added under `if(ANDROID)`;
  Android build settings go in `cmake/refii_android*.cmake` and `Godot/src/android/Android.targets`.
- Nothing is copied to separate it. The lite shaders are the full shaders plus defines, built by
  `Engine_ShaderVariant`; `FABLE_LITE` blocks inside the shared shader bodies are the exception that
  avoids second copies.
- Android docs go in `docs/`: `Godot/docs` ships in every install's SDK.

`AndroidSeparationTests` holds this: it counts the lines in each shared file that name the phone
against `Godot/tests/Refii.Tests/AndroidSeparationBaseline.txt` and fails when one goes up. A hook that
really has to stay in a shared file raises that file's count in the same commit (or run the tests with
`REFII_WRITE_ANDROID_BASELINE=1`), so it shows up in review.

## Build the APK

`tools/android/build-apk.py` builds a signed APK (an export of Godot's debug template) in
one step from a config file naming the tools. It runs, each as a script of its own:

1. **templates**, only when missing: the patched Godot 4.7.1 Android templates
   (`godot-patches/build-templates.py`). This step needs SCons, the Godot source with
   Swappy installed (`misc/scripts/install_swappy_android.py`) and `ANDROID_HOME` set to an
   SDK with NDK r29; `build-apk.py` does not set it. `build-apk.py` refuses templates built
   with other patches than `godot-patches/` (they record theirs in `patches.txt`).
2. **native**: `build-native.py --rexnet`, the ARM64 runtime libraries.
3. **bundle**: `pack-phone-bundle.py`, the phone compiler bundle for this runtime.
4. **export**: `export-apk.py --phone-compiler-bundle --nativeaot --netplay`, which
   publishes the C# ahead of time, packages and signs the APK and verifies it. The APK
   carries `LICENSE` and `THIRD_PARTY_NOTICES.txt`; the launcher's Licences tab shows them.

| Needs | Version |
|---|---|
| Godot .NET editor and Android templates | 4.7.1 stable mono (or the 4.7.1 source, SCons, Swappy and NDK r29 to patch the templates) |
| .NET SDK | 9.0 with the `android` workload (the desktop is on .NET 10) |
| Java, Android SDK, NDK | JDK 17; platform 36 and build-tools 36.1.0; NDK r28c (28.2.13676358) |
| Native tools | CMake 3.25+, Ninja, Python 3.11+, rustup with `aarch64-linux-android` |
| ReXGlue generator | only to generate a module on the PC (`build-native.py --game-directory`): the desktop `rexglue` built from this checkout's SDK, as the config's optional `host_codegen` |
| Phone compiler tools | `build-phone-tools.py`, or an earlier phone compiler bundle (see below) |

Initialize the submodules first (`git submodule update --init --recursive`), copy
`tools/android/build-apk.example.toml` outside the checkout, fill in the paths, and run:

```sh
python tools/android/build-apk.py --config ~/.config/refii-android/build-apk.toml \
  --output ../android-local/release-01
```

`--output` must be a new directory outside the checkout; `--dry-run` prints the commands,
and `--native <earlier output>/native` reuses a native build. It writes
`refii-android.apk`, `SHA256SUMS.txt`, `build-apk.json` (commit, step times, the bundle's
hashes and host bridge ABI), the exporter's reports under `apk/` and each step's log under
`logs/`.

**Signing.** Without `keystore` the exporter makes a new debug key. An APK only updates an
installed one signed with the same key and package, so keep one key. The passwords come
from the file `passwords_json` names (`REFII_ANDROID_STORE_PASSWORD`,
`REFII_ANDROID_KEY_PASSWORD`) or from those environment variables, and are never printed.

**The phone compiler tools.** The bundle's executables (ARM64/Bionic builds of Clang, lld and the
ReXGlue generator, and the phone bridge) are built by `build-phone-tools.py`: `pack-phone-bundle.py`
takes them from the folder `phone_tools_from` names (that output, or an earlier `build-apk.py`
output's `compiler-bundle/`), with its NDK sysroot, Clang resources and recipe pins, and overlays
this checkout's headers, payload hooks, version configs and runtime libraries.
`tools/android/NATIVE.md` records their LLVM pin and contract.

Tests: `dotnet test Godot/refii-launcher.sln` and
`python -B -m unittest discover -s tools/android/tests -p 'test_*.py'`.

### Release builds (GitHub)

`.github/workflows/android-arm64.yml` builds the release APK on GitHub's ubuntu runners, as
the desktop platforms are built, and `releases.yml` publishes it with them as
`Fable Return to Albion-android-arm64.apk` (to a tag's draft release, or the nightly). It runs
three jobs (`reusable-build-android.yml`):

- **templates**: the patched Godot templates (`build-templates.py`), from Godot's source and
  official templates;
- **llvm**: the phone compiler's Clang and LLD, cross-built from llvm-project at the
  `NATIVE.md` pin (`build-phone-tools.py --llvm-only`);
- **apk**: `build-native.py`, then `build-phone-tools.py --tools-from` the llvm job's output
  (the generator and bridge are always this checkout's), then `build-apk.py --native`.

The first two take an hour and several hours from nothing and change only with their pins, so
each is kept in the Actions cache under a key of its pin and its scripts, saved from `main` only
(tag and pull-request runs read `main`'s). The cache drops an entry unused for 7 days: the next
build after a quiet week builds it again.

Every release build is signed with the project's release key and installs as
`org.refii.android`. The workflow reads four repository secrets: `ANDROID_KEYSTORE_B64` (the
keystore, base64), `ANDROID_KEY_ALIAS`, `ANDROID_STORE_PASSWORD` and `ANDROID_KEY_PASSWORD`. A
pull request from a fork has none and builds with a throwaway key; a tag or nightly build without
them fails. Make the keystore once and keep it: an APK signed with another key cannot update an
install.

```sh
keytool -genkeypair -v -keystore release.keystore -alias refii -keyalg RSA -keysize 4096 -validity 36500
base64 -w0 release.keystore   # the ANDROID_KEYSTORE_B64 secret
```

The config's `version_name` names the build (the tag, or `nightly-<date>-<commit>`);
`version_code` is left at the preset's, so every build installs over any other and a player can
move between the nightly and the betas either way. The launcher tells builds apart by the APK's
SHA-256, not its version code.

The same scripts run on any machine: `build-apk.py` needs no input and exits non-zero at the
first failed step, so a scheduled job can call it as it is.

## Install or update on a phone

`adb install -r refii-android.apk`, or open the APK on the phone. Install over an earlier
build signed with the same key to keep its saves and extracted game; never uninstall first.
In the launcher, **Launch options → Install → Extract and compile on this phone** prepares
the game. An update whose phone compiler bundle differs says so ("This update changes the
game's code") and turns Play into **Build Game Code**; the build starts when the player
chooses it.

**In-app updates.** The launcher looks at the project's releases when it opens and on the
Updates tab (`AndroidSelfUpdate`), on the channel chosen there (the numbered betas or the
nightly), and offers a build whose APK differs from the one running: it compares the running
`base.apk`'s SHA-256 with the digest GitHub states for the release's
`…-android-arm64.apk`. Update downloads it through Godot into the app's cache
(`cache/update/update.apk`), checks its size and digest, and hands it to Android's package
installer through the `RefiiInstall` plugin (`installApk`, a `PackageInstaller` session, its
outcome heard by `RefiiUpdateReceiver`). Android shows its own confirmation; the first time it
first asks to allow the app to install apps (**Allow from this source**), after which Update is
chosen again and the download is reused. Android then replaces the app and closes it; saves, the
extracted game and settings are kept. A cancelled install keeps the download until the launcher
next opens. An update never runs during a compile or bake, and Play and Build wait for it. A
release build only installs over one signed with the same key: a preview build signed with
another key is a separate app (`org.refii.androidpresentationprobe`), whose heroes move across
with Export saves and Import save. The
launcher then removes the extracted game copies and builds it no longer uses. A rebuild reuses
every unit whose inputs did not change (`phone-object-cache`); a change to the compiler, its flags
or `AndroidPhoneCompiler.RecipeRevision` compiles every unit once.

## On the phone

- **Settings** are the app's `files/runtime/refii.toml` (and Fable 3's `refiii.toml`), the same keys
  as the desktop's; the launcher's Launch options edit them in the desktop's tabs, and a setting both
  games read is written to both files. On a touch layout each tab lists what a player sets (the
  graphics preset, frame cap, FPS counter, render scale, baked lamp shadows, camera, vibration,
  RexNet and split screen); everything else is under each tab's **Advanced** (`SettingMetadata`),
  and desktop-only display/Forward+ settings (window mode, VSync, FSR upscaler, MSAA/TAA) are
  hidden automatically when those capabilities are absent. A row's reset goes back to the
  `Balanced` preset's value (and 30 FPS cap on touch). `debug_channel = true` opens the debug
  channel on `127.0.0.1` (port in `files/runtime/debug/refii-debug.json`; forward it with adb).
  `android_render_thread` defaults to `true` across the engine so Godot's renderer runs on its own
  thread where supported, from a fresh install's first launch (`thread_model.android` in
  `project.godot`). `android_tex_upload_cache`
  (on by default) keeps each texture's GPU-ready form on disk for a GPU without BC, for faster
  repeat loads; `android_eac_normals` (off) stores normal maps there as EAC RG11, at half the
  video memory and a slower load. `android_compress_mesh_attributes` (off) stores models that are
  not skinned with Godot's attribute compression, 20 bytes a vertex instead of 36; a model over 32 m
  or with UVs past ±8 keeps the float layout.
- **Logs and saves.** Export (the launcher's Install tab and File menu, and Options in game)
  writes a zip to Download: the logs, settings, device and save for a bug report
  (`Fable2-logs-and-saves-…`), or the save folder alone as a backup (`Fable2-saves-…`).
  **Import save**, in the launcher only and refused once the game has started, restores the
  save from an export that has one, after exporting the current save to Download
  (`Fable2-saves-before-import-…`). The phone's RexNet identity and friends are never
  exported or replaced.
- **The save folder in the Files app.** The save folder is in the app's private storage, so no
  file manager can see it. `RefiiSavesProvider` shows it in Android's Files app, under the app's
  name, with the same profile and game folders as on a desktop. The Saves tab's **Open Saves
  Folder** opens the selected game's folder there (`AndroidSavesFolder`). Saves copied in from
  a desktop's save folder count straight away, and the tab lists them again when the player comes
  back to the app. Only Android's document UI can reach the folder; other apps get only the files
  the player picks for them.
- **Controls.** An Xbox controller, or the touch controls (`AndroidTouchControls`): a move
  stick that appears under the left thumb, a camera drag anywhere else, A/B/X/Y, Lock and
  Spells at the side edges, Menu, Emotes and View pills, each labelled with the controller
  button it presses, an Options pill, and a D-pad in menus. They press the same pad as a
  controller (`GameInput.Touch`). Fable 2 and Fable 3 play from the same controls; the parts
  only Fable 2 has (spells, decorating, the pub games, the mirror) stay out of Fable 3. The back
  gesture pauses or backs out; leaving the app holds the game.
- **Mods.** The launcher's Modding tab is the desktop's Modding panel; the APK bundles
  `mods-src/` switched off. **Install from file…** opens Android's document picker, and the
  chosen `.f2mod` is checked and installed as on a PC, named after the file (or after the
  package's title in lower case when the picker gives no name: `Toggle Sprint` →
  `toggle_sprint`). There is no folder to open, no URL install and no editor. A soft mod runs
  as on a PC: its files, rows, images, Lua, `settings.json`, `input.json` and `godot/*.gd`.
  A hard mod (`native/` sources) asks for consent as on a PC and is compiled into the game
  code with the desktop's checks; changing the enabled hard mods makes the launcher offer
  Build Game Code. Mod actions reach the touchscreen through their `touch` pills and captions
  ([Mods on a touchscreen](#mods-on-a-touchscreen)) and a controller through the mod wheel on Back.
- **Co-op.** RexNet needs the `--rexnet` native build and `--netplay` export (both in
  `build-apk.py`). With RexNet up the game signs in with the RexNet profile. When the game
  starts, a profile that was saved to less recently than another one takes a copy of the
  newest saves, so turning RexNet on or off keeps your heroes; the profile's own older saves
  go to a hidden `.<XUID>.replaced-<time>` folder (`xam_save_profile_android.h`). Add a friend
  by copying their friend code (Multiplayer, My friend code) and choosing Add a friend; join
  from Multiplayer, Friends, or with Interact on another player's orb.

## Android graphics preset

Launch options has a unified **Graphics preset** card at the top of its Display and Graphics tabs:
**Ultra Low**, **Low**, **Balanced**, **High**, **Ultra** or **Custom** (a preset setting changed
by hand), with a line summarizing the active preset for the current renderer and input capabilities.
A phone starts on **Balanced** (or **Ultra Low** if its GPU is an Adreno older than the 700s or
under 7 GB RAM), with a 30 FPS cap either way. A 20 FPS cap is the player's choice in Options.

| Preset | Render scale (Mobile) | Sun shadow (Mobile) | Also |
|---|---|---|---|
| Ultra Low | 40% | none | `ultra_low` shaders, 4 placed lights, 25% undergrowth, no normal maps, flat-lit leaves and cut-outs, vertex-lit props, early tree handover, modern lighting without ground-contact shadows, lean canvas |
| Low | 45% | none | `lite` shaders with normal maps, 8 placed lights, flat-lit cut-outs, depth-first hedges (`android_cutout_depth_prepass`), thinned trees |
| Balanced | 50% | where the theme casts one (80 m, 2048, Soft Low) | `lite` shaders, 16 placed lights, 75% undergrowth, thinned trees and far-tree billboards |
| High | 67% | 120 m, Soft Medium | `lite` shaders, 32 placed lights, full undergrowth, terrain normal maps, far-tree billboards at 3x distance |
| Ultra | 85% | 200 m, 4096, full tree reach | `full` shaders, HDR 2D color, High water quality, real distant trees without billboards |

Lossless optimizations (nearest-first drawing of solid surfaces `android_opaque_front_to_back`,
sun-shadow and lamp skips, fog trims, bake-mode shader specialization, building occlusion in towns
`occlusion_culling = auto`, viewport-bounded heat haze, coarser generated levels for far scenery,
dedicated render thread `android_render_thread`, prime core affinity `android_guest_prime_core`,
and LOH compaction `android_loh_compaction`) default ON across the engine and are not part of any
preset.

Every preset except Ultra draws far trees as pictures of their models (`tree_billboards`), as the
Xbox 360 game did; High starts them at three times the usual distance. The pictures are captured
once per area and again when the light changes, so they don't change as the camera turns.

Only Ultra Low switches to the modern lighting model (`android_modern_lighting`); Low, Balanced,
High, and Ultra keep the fable lighting model. Legacy stored names (`android_low`, `android_low_lean`,
`android_mid`, `android`, `android_high`) and desktop `performance_preset` migrate automatically to
the unified 5-tier system (`Revision = 22`).

Game speed on these phones is limited by the guest's game thread. It runs on the fastest core at a
raised priority (`android_guest_prime_core`, default ON), and every other thread is kept off that core
(`android_host_off_prime`), including threads the game thread creates, which would otherwise inherit
its one-core placement. Fable 3 is not pinned.

The low-memory tier (`android_low_ram_mode`) trades a little picture and waiting for memory: normal
maps and large colour maps one size smaller where the GPU has no BC formats, the pause and Items menus
built when first opened, and a bound on the hero's decoded texture sources. Material shortcuts stay on
(`lite_material_folds_low_ram` `all`). It is the device's own setting, not part of a preset, so changing
it doesn't make the preset read Custom: `auto` (the default) turns it on under 7 GB of memory, and
**Low-memory mode** (Launch options, Advanced) sets it from the next start. A new install under 7 GB
starts on Ultra Low.

Finished character composites are kept in `cache/<Title>/composites/<build>` in the form they upload,
up to 256 MB, longest unused first out. `android_composite_cache = false` turns that off.

The preset values are in `Godot/src/launcher/settings/GraphicsPresets.cs`; raising its `Revision`
updates devices still on a named preset once. Picking Ultra on a touch layout, in Launch options or
in-game, first warns that it isn't intended for casual use and has performance issues, and applies
only if confirmed.

### In-game Options

- **Graphics settings** opens the Graphics column beside the buttons: the preset, picked from the
  list it opens on, the **Frame limit** (a button each for no cap, 20, 30, 40 and 60 FPS), and the
  settings that change the picture, each applied at once (`Godot/src/android/AndroidGraphicsOptions.cs`).
  A coloured line under each says what it costs and **?** says what it does; changing one makes the
  preset Custom. Options itself opens on the buttons alone, and back closes the column first.
- **Graphics rows:** Resolution, Distant detail, Object distance, Tree distance, Plant density,
  Shadow distance, Shadow quality, Shadow softness, Lamps, Lamp shadows and Bloom. A row the presets
  move with other settings steps them together. Plant density applies at the next loading screen.
  The launcher's list uses the same names (`Godot/src/launcher/settings/SettingMetadata.cs`).
- **Skip intro videos** (the launcher's Display settings, `android_skip_intro_videos`, off by
  default) skips the logo videos at startup. Later cutscenes are not affected.
- **Baked lamp shadows** (the launcher's Graphics settings, `android_baked_shadows`, Off by default)
  picks when lamp and torch shadows are baked on the phone. Fable 2 only.
  - **Before playing** (`true`): Play first runs the desktop's static shadow sweep (lamp shadows and
    ground AO for every area, about 2.5 GB, hours on a phone) as a foreground job. A cancelled sweep
    resumes at the next Play.
  - **While playing** (`while_playing`): an area's lamp shadows bake in the background the first time
    it is entered. Ground AO is left to the sweep.
  - **Off** (`false`): no bake; baked files on the phone are ignored.
- **FPS counter** shows the frame rate in the top left corner, and
  **Vibration** sets the rumble's strength or turns it off (`vibration_strength`, 50% by default).
- **Diagnostics** unfolds **Performance stats** and **Developer tools**, the desktop's F5 and F6.
- **Controller buttons:** tap a game button, then press the controller's button for it; the two
  swap. Saved as `android-controller-map.json` beside `refii.toml`.
- **Edit touch controls:** the layout of the kind of screen Options was opened on (the world,
  menus, a pub game...): drag to move, Smaller and Bigger, Reset screen, and named presets of every
  screen. Saved as `android-touch-layouts.json` beside `refii.toml`.

## Mods on a touchscreen

What a mod states for the touch controls. The rest of the mod API is in the modding guide
([Godot/docs/modding](../Godot/docs/modding/README.md)); these parts only matter on a phone, so they are documented here.

An action in a mod's `input.json` ([Input actions](../Godot/docs/modding/settings-and-input.md)) may carry one more field:

| Field | Meaning |
|---|---|
| `touch` | optional: how a phone's touchscreen presses it — a pill of its own, or a caption on the on-screen button it is bound to |

An action whose only binding is a touch pill is kept: only a touchscreen presses it, and the
Controls page has no row for it.

A phone has no keyboard, and the touch controls draw the pad's buttons, not the keys: an action
bound to keys alone would never fire there. `"touch"` says how the screen presses it.

```json
{
	"toggle":  { "label": "Skateboard on or off", "keys": ["K"], "touch": "Skate" },
	"blue":    { "label": "Fire blue (touch)", "touch": { "pill": "Blue", "when": "portal_gun.mode" } },
	"ollie":   { "label": "Hop", "keys": ["Space"], "buttons": ["A"], "touch": { "caption": "Hop", "when": "skate.on" } }
}
```

| `touch` | Meaning |
|---|---|
| `"Skate"` | a PILL of its own, named so, held while a finger is on it |
| `true` | a pill named by the action's `label` |
| `{ "pill": "Blue" }` | the same as `"Blue"`; `label` is read when `pill` is absent |
| `{ "caption": "Hop" }` | no pill: the on-screen button the action's `buttons` name (A, B, X or Y) is captioned "Hop", and stands even where the hero could not use it otherwise |
| `"when": "<key>"` | with either: it stands only while that published value (`Refii.publish`, `host.publish`) is at least 0.5 — a mode's controls appear with the mode |

- Pills go in the touch controls' top row, filling leftward from Emotes in the load order and the
  file's order, and on into a second row beneath when the first is full. They look like Menu's and
  Emotes'. A pill with `"when"` hangs under its own mod's first pill instead (the skateboard's
  Wheelie under Skate), so the row never moves as a mode comes and goes. The player moves and resizes them with **Edit touch controls...** like any other
  control, and the layout keeps them by action, so a pill comes back where it was put.
- A pill or an area presses the action for player one with the other devices, through the same
  `input_action` event, claims and rebinds: a script cannot tell a tap from a key.
- THE ON-SCREEN PAD IS PLAYER ONE'S PAD. An action with no pill of its own is pressed by the touch
  controls' buttons and triggers its `buttons` name, under its chord, as a controller's would: the
  skateboard's `"A"` hop fires on the screen's A. An action with a pill is pressed by the pill alone,
  so a pill on an action bound to `Back` keeps the screen's Emotes from pressing it too.
- Pills and captions stand only in play, not in menus, wheels or photo mode.
- A pill steers as the face buttons do: a thumb that slides off it turns the camera while the pill
  stays held, so a held action can be aimed with the same thumb.

A mod's own drawing can be tapped too. A Godot script states a rectangle of the screen with
`host.touch_area("my_mod.size", rect)` — the root viewport's coordinates, where its `CanvasLayer`
draws; an empty `Rect2()` removes it — and a finger landing there presses the action, held while
it stays. The area takes the finger before the move stick and the camera. A HUD piece can be the
area itself: its `"touch"` names the action, and the piece is tapped where it is drawn (see
[HUD pieces](../Godot/docs/modding/ui-and-hud.md)). `host.touch_mode()` says whether the touchscreen is the device in
use now, for a mod that draws differently there, and `host.touch_stick()` reads the on-screen move
stick (x right, y up, -1..1) for a mod that steers by the stick itself.

```gdscript
func _process(_delta: float) -> void:
	var wanted := Rect2(centre - Vector2(radius, radius), Vector2(radius, radius) * 2.0) if host.touch_mode() else Rect2()
	if wanted != area:
		area = wanted
		host.touch_area("minimap.size", wanted)
```

The calls, on a Godot script's `host` (Lua asks `touch_mode` and `touch_stick` through `Refii.ask_host`; an area is a rectangle of a script's own drawing, so `touch_area` is Godot's alone). The modding guide carries the same tables ([On a touchscreen](../Godot/docs/modding/settings-and-input.md#on-a-touchscreen)):

| Call | Meaning |
|---|---|
| `touch_area(action, rect) -> bool` | on a touchscreen a finger on `rect` (the root viewport's coordinates) presses the action for player one; an empty `Rect2()` removes it |
| `touch_mode() -> bool` | whether the touchscreen is the device in use now: the touch controls are drawn |
| `touch_stick() -> Vector2` | the touch controls' move stick, x right and y up, -1..1; zero with no thumb on it |

A HUD piece in `ui/hud.json` ([HUD pieces](../Godot/docs/modding/ui-and-hud.md)) has two touchscreen fields:

| Field | Meaning |
|---|---|
| `touch` | a picture's input action (`"slot4"`, scoped to the mod, or `"my_mod.slot4"`): on a touchscreen a finger on player one's copy, where it is drawn, presses it |
| `touchScale` | on a group: a number the scale is multiplied by on a touchscreen device (a phone), where the screen is small and the pieces are tapped with a thumb: a bar the right size on a monitor is too small to see or press there. Not stated, or not above 0, it is 1 |

A mod's own screen ([A screen of your own](../Godot/docs/modding/ui-and-hud.md#a-screen-of-your-own)) takes the
taps on a touchscreen: a finger lands on it as the mouse's left button, a swipe scrolls as the mouse
wheel does, and the touch controls draw only Options and a Close pill (Start) over it — their pad
does not reach the game here. Give every key the screen offers a button to tap when
`host.touch_mode()` is true; a typed field needs a keyboard a phone does not have.

## A mod's own light() on a phone

A mod's own `light()` function runs on the Mobile renderer too, where two lossless optimizations
default ON to skip lighting work the game's own shaders never use (engine patch 0014). The rest of
the lighting API is in the modding guide's [Lights](../Godot/docs/modding/effects.md#lights).

- **No sun shadow on faces turned away from the sun.** Where the surface's normal is turned more than about
  97 degrees from the sun (`dot(NORMAL, LIGHT) < -0.125`), the sun's shadow is not looked up, so the sun's
  `ATTENUATION` is 1 there, as if unshadowed. Shade such faces with `ATTENUATION` only where `dot(NORMAL, LIGHT)`
  is above 0, as the game's shaders do. Godot's own wrap, backlight and transmittance keep the full shadow.
- **No call for a lamp out of range.** `light()` is not called for an omni or spot light whose `ATTENUATION`
  at the pixel is zero: past its range, or outside a spot's cone. A shader that adds light without multiplying
  by `ATTENUATION` gets nothing there.

Desktop Forward+ builds do neither. The settings that turn them off are `android_sun_shadow_skip_facing_away`
(**Skip shadow on unlit sides**) and `android_lamp_skip_out_of_range` (**Lamps stop at their range**): set either
to `false` in `refii.toml` (outside the graphics presets, so presets stay unaffected).

## A game module compiled on a PC

For development the game module can instead be generated and compiled on a PC:
`build-native.py --game-directory <extracted game>` builds `librefii_generated.so`,
`prepare-import.py` packs it with a save and `android-runtime.json`, and the app loads it
from its own files. `tools/android/NATIVE.md` covers the native build, the SDK overlays and
the module's ABI checks; [android-runtime.md](android-runtime.md) covers the runtime's private
configuration and diagnostics.

## Known gaps

- Memory on the Galaxy S10e (8 GB): Android has ended the game for low memory after a short
  time in the background.
