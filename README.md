# Rayet SFS Flight Program

A Vizzy-style flight computer for [Spaceflight Simulator](https://store.steampowered.com/app/1718870/Spaceflight_Simulator/). Stack command blocks in the build editor, press launch, and the rocket flies the program: ascent, orbit, boostback, landing, tower catch, interplanetary transfer, and docking.

![Version](https://img.shields.io/badge/version-v1.0.139%20Beta-orange)
![SFS](https://img.shields.io/badge/SFS-1.5.9.8%2B-blue)
![Platform](https://img.shields.io/badge/platform-PC%20%7C%20Android-lightgrey)
![Loader](https://img.shields.io/badge/loader-SFS%20ModLoader%20%2B%20Harmony-green)

> **Status: Beta.** The mod is a work in progress and has known bugs. Save your game before you test a new program.

![Overview](assets/gifs/overview.gif)

## Demo

### Launch

Build a program, press launch, and watch the Flight Monitor step through each block.

![Launch](assets/gifs/launch.gif)

### Make orbit and boostback

`Make Orbit` raises the periapsis to a circular orbit or to a Pe you choose. The booster then flips and burns back toward the pad.

![Make orbit and boostback](assets/gifs/make-orbit-boostback.gif)

### Auto-land on the launchpad

`Auto-Land` targets the launchpad (RTLS), a planet landmark, another vessel's pad, or a custom angle, then lands with a hoverslam burn.

![Auto-land on the launchpad](assets/gifs/auto-land-launchpad.gif)

### Starship bellyflop landing

Bellyflop mode glides the ship belly-down, flips before the burn, and touches down on its legs.

![Bellyflop landing](assets/gifs/bellyflop-landing.gif)

## Features

- **Block editor in Build mode.** Drag and drop blocks, group them into phases, nest blocks inside logic containers, and scroll with the mouse wheel.
- **Flight Monitor in flight.** The window shows the running block, a six-item queue of upcoming blocks, and telemetry (altitude, Ap, Pe, total fuel, stage fuel). You can restart or abort the program at any time.
- **Part picker.** Click engines or separators on the rocket to build an `Activate Parts` block. White outlines mark the selection.
- **Save and load.** Programs save as XML files and reload with their part references rebound to the rocket.
- **Two languages.** Switch between Bahasa Indonesia and English from the editor.
- **PC and Android.** One codebase builds for both, with a scaled touch layout on mobile.

## Command blocks

The Studio window groups blocks into 13 categories.

| Category | Blocks |
|---|---|
| Engines | Set Throttle, Smooth Throttle (target % over N seconds) |
| Pitch Control | Lock Pitch angle, Lock Prograde, Lock Retrograde, Unlock (manual) |
| Smooth Pitch | Glide pitch between two altitudes for a gravity turn |
| Autopilot | Auto-Land (Launchpad, Nearest, named landmark, or angle) |
| Starship | Starship Catch, Super Heavy Catch, Mechazilla Tower Link, bellyflop landing mode |
| Transfer | Wait Launch Window, Transfer To Orbit, Capture Orbit |
| Docking | Rendezvous Target, Auto Dock Port, Undock & Back Away |
| RCS (WASD) | RCS on/off, timed RCS thrust in W, A, S, or D |
| Alt & Orbit | Make Orbit, wait for altitude, Ap, or Pe thresholds, wait to reach Ap or Pe, Wait Separation |
| Stage & Parts | Activate Next Stage, Activate Parts, Auto Separation, launch combo (throttle 100% + stage) |
| Time | Wait N seconds |
| Logic | When or If blocks that run sub-blocks on a fuel, altitude, Ap, Pe, or separation condition |
| Save / Load | Name, save, load, and delete programs |

## Landing system

The landing computer works through these phases:

`Boostback Burn` → `Coast` → `Entry Burn` → `Glide` → `Landing Burn` → `Terminal Alignment` → `Touchdown Settle`

Starship mode adds `Bellyflop Coast`, `Bellyflop Glide`, and `Bellyflop Flip`. A rocket that starts in orbit begins with `Orbital Deorbit`.

**Waypoints.** The scanner lists four kinds of target: the launchpad, a planet landmark, a pad on another vessel, and a custom angle. Each waypoint gets a feasibility report with a level of `Clear`, `Warning`, or `Blocked`. The report includes distance, predicted miss, required and available delta-v, live TWR, pad width, and surface slope or deck tilt.

**Tuning.** Landing constants live in `AutoLandTuning`: nominal burn throttle 0.76, ignition safety margin 1.12, max hoverslam deceleration 2.5 g, default touchdown speed 2.0 m/s.

## Mechazilla catch

Link tower arms with `Mechazilla Tower Link`, then use `Super Heavy Catch` or `Starship Catch` to fly the vehicle into the arms. Each catch block takes a height (Mechazilla-relative or pad-relative), a lateral X offset, and a final approach speed in m/s. A catch clamp component holds the vehicle once the arms close.

## Interplanetary transfer

- `Wait Launch Window` waits for the departure window to a target body, with an optional lead time.
- `Transfer To Orbit` burns for the target and sets a capture altitude (or `Auto Safe`).
- `Capture Orbit` circularizes on arrival.

Supported routes: same body, parent to moon, moon to parent, and sibling bodies. The planner searches a porkchop-style window and reports ejection delta-v, capture delta-v, and time of flight.

## Rendezvous and docking

The autopilot moves through phasing setup, transfer window, transfer burn, intercept coast, mid-course trim, relative velocity kill, RCS fly-around, standoff alignment, final approach, magnetic capture, and docked. A bay slide-in phase handles docking inside a bay.

- `Rendezvous Target` closes to a hold distance (default 25 m) from a named vessel or the nearest one.
- `Auto Dock Port` docks with a chosen port. The Rendezvous window lists vessels with free ports and lets you pick your port and the target port.
- `Undock & Back Away` separates and moves away to a set distance (default 25 m).

## Multi-vessel flight

- **Probe links.** Open a part's menu, choose **Flight Program**, and link a saved program to that part. Pick a start trigger: on launch, on separation, or after the primary program completes. Links save with the blueprint.
- **Dual cam window.** A second camera window follows another rocket.
- **Tracking overlay.** On-screen markers point to tracked rockets.
- **Background physics guard.** The mod checks unloaded rockets for orbit and velocity drift and restores the saved location when it detects one.
- **Timewarp cap.** While two rockets fly at once, physics warp stops at 3x.
- **Flight Termination System.** Destroys a rocket with a chain of tank explosions.

## Install

1. Install the official SFS ModLoader.
2. Download `SFSFlightProgram.dll` for your platform from `dist/PC/` or `dist/Android/`.
3. Copy the DLL into the `Mods/` folder of the ModLoader.
4. Start the game and open the build editor. The **Flight Program** window opens in minimized form. Click **Open Vizzy Editor** to expand it.

Requires SFS **1.5.9.8** or newer. Programs save to `SFSFlightPrograms/` inside the game's persistent data path.

## Build from source

Requirements: .NET SDK, PowerShell, and a local copy of Spaceflight Simulator.

1. Open `SFSFlightProgram/SFSFlightProgram.csproj` and set `SfsManagedDir` to your game's `Managed` folder.
2. Run the build script from the repository root:

```powershell
.\build-all.ps1              # PC and Android
.\build-all.ps1 -Target PC
.\build-all.ps1 -Target Android
```

Output lands in `dist/PC/` and `dist/Android/`. The project targets `net48` with C# 7.3.

To build the Android DLL against the game's own assemblies, copy `Assembly-CSharp.dll`, `0Harmony.dll`, and the `UnityEngine*.dll` files into `libs/Android/`. Without them, the script builds a universal DLL from the PC references. See `libs/Android/REQUIRED_DLLS.txt`.

## Project layout

| File | Role |
|---|---|
| `Class1.cs` | Mod entry point, block definitions, save manager, Build-mode Studio UI, Flight Monitor |
| `FlightComputer.Execution.cs` | Block interpreter and steering |
| `FlightComputer.AutoLand*.cs` | Booster and Starship landing guidance |
| `AutoLandWaypointSystem.cs` | Waypoint scanner and feasibility reports |
| `FlightComputer.SuperHeavyCatch.cs`, `FlightComputer.StarshipCatch.cs` | Tower catch guidance |
| `MechazillaCatchCoordinator.cs`, `MechazillaCatchClamp.cs` | Tower arm and clamp logic |
| `InterplanetaryMath.cs`, `FlightComputer.Interplanetary.cs` | Transfer windows and burns |
| `RendezvousMath.cs`, `FlightComputer.Rendezvous.cs`, `DockingNavUI.cs` | Rendezvous, docking, and the port picker |
| `ProbeLinkManager.cs`, `PartMenuLinkPatch.cs`, `BlueprintLinkPersistencePatch.cs` | Probe program links |
| `FlightComputerManager.cs`, `MultiRocketPhysicsPatch.cs`, `DualFlightTimewarpPatch.cs`, `DualCamWindow.cs`, `RocketTrackingOverlay.cs` | Multi-vessel support |
| `SeparationEventPatch.cs`, `FlightTerminationSystem.cs` | Separation events and FTS |
| `PlatformCompat.cs` | Mobile layout and safe Harmony patching |

## Credits

Created by **Rayet**. Built on [Harmony](https://github.com/pardeike/Harmony) and the official Spaceflight Simulator ModLoader.
