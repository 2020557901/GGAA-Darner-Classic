# Darner × GGAA Classic Input Patch

An unofficial Windows x64 patch for the Darner portable launcher. This personal integration was assembled with AI assistance and tested on one PC. It is based on Darner `179a7bd`.

[Download the preview release](https://github.com/2020557901/GGAA-Darner-Classic/releases/tag/v0.1.0-preview.1)

## What it includes

- **PC-native keyboard and mouse.** Installing the patch switches a previously saved input mode to **PC Native**. The Classic controller scheme is applied when a save loads.
- **Context-aware controls.** The patch adds mouse camera control, keyboard driving, and separate wheel behavior for the phone, map, and radio.
- **F9 key-binding editor.** The editor supports alternate bindings and key combinations. Existing `pc-controls.ini` bindings are preserved during installation.
- **Local add-on entitlement simulation.** Available content depends on the game files you supply. Specific Deluxe Edition content has yet to be verified.

## Install or roll back

1. Close Darner and extract `Darner-GGAA-Classic-Patch.zip`.
2. Run `Apply-GGAA.cmd` and select the existing Darner portable folder containing `darner.exe` and `GTA_VI_Launcher.cmd`. The installer checks the base executable hash.
3. Open `GTA_VI_Launcher.cmd` from that folder. The package contains a compiled Windows executable. Your graphics settings, game path, save files, and cache remain in that folder.
4. If an earlier version of this overlay is installed, use its `Restore-GGAA.cmd` first. To roll back this patch, use its own `Restore-GGAA.cmd` and select the same Darner folder.

You supply a compatible Darner installation and your own game files. The download contains the patch and setup files. Runtime caches are generated locally.

## Default controls

| Context | Default controls |
| --- | --- |
| On foot | **WASD** move, mouse looks around, **left click** fires, **right click** aims, **Shift** sprints, **Space** jumps, **F** interacts, **Q** takes cover, **G** toggles focus. |
| Confirm and back | **Z** or **Mouse5** confirms. **X** or **Backspace** goes back. **Shift** is an alternate confirm binding in menus. |
| Driving | **W** accelerates, **S** brakes or reverses, **A/D** steers. Hold **right click** to look around manually. On a bicycle, **W** pedals, **S** brakes, **Space** hops, and **E** rings the bell. |
| Phone and map | On the phone home screen, the wheel switches apps. Inside an app, the wheel sends up/down on the D-pad and right stick. On the map, the wheel zooms and **Alt + wheel** scrolls the sidebar. |
| Radio and stick input | In the radio interface, the wheel sends right-stick up/down and **Alt + mouse** sends left/right. When you hold **Alt** in supported contexts, mouse movement simulates the right stick and **WASD** still controls the left stick. |
| Key editor | **F9** edits bindings. The archive also includes a Chinese key reference. |

## Known limitations and testing

Tab may fail to open the wheel in some situations. Same-slot item switching via the wheel is unresolved in this build. The original `RMB/S` icon can still appear in the wheel.

The Classic scheme was verified in-game using a copy of a save that originally used another scheme. The launcher, binding editor, profile migration, and patch rollback were checked in local test copies. Broader compatibility has yet to be verified.

Full corresponding source, build instructions, and the GPL license are available as separate release assets.

See the [upstream Darner documentation](README.upstream.md) and [build instructions](BUILD.en.md).
