# 🚀 Rayet SFS Flight Program (Beta)
 
![Version](https://img.shields.io/badge/version-v1.0.65%20Beta-orange)
![Game](https://img.shields.io/badge/game-Spaceflight%20Simulator-blue)
![Status](https://img.shields.io/badge/status-WIP-red)
 
**Automate your rockets with a visual, block-based flight program.** Built for reusable boosters, Starship-style landings, and Mechazilla catches in Spaceflight Simulator (SFS).
 
> ⚠️ **Beta / Work in progress.** This mod still has many bugs and is under active development. Please report issues in the [Issues](../../issues) tab.
 
---
 
## Table of Contents
 
- [Overview](#overview)
- [Features](#features)
- [Requirements](#requirements)
- [Installation](#installation)
- [Quick Start](#quick-start)
- [Command Blocks Reference](#command-blocks-reference)
- [Saved Programs](#saved-programs)
- [Physics Background](#physics-background)
- [Known Issues](#known-issues)
- [Contributing](#contributing)
- [Credits](#credits)
---
 
## Overview
 
Flight Program adds an in-flight automation editor to SFS. You stack command blocks (similar in spirit to Vizzy, but focused on launch and landing sequences), link the program to a **Probe** or **Capsule** on your rocket, and the mod flies the sequence for you. Programs are saved as files, so they can be reused across rockets.

![overview](assets/auto-land-launchpad.gif)
![overview](assets/bellyflop-landing.gif)
![overview](assets/make-orbit-boostback.gif)
![overview](assets/launch!.gif)
![overview](assets/overview.gif)

 
## Features
 
### Engine & Throttle
- Throttle blocks (0–100%)
- Smooth throttle ramps with a custom target and duration
### Pitch Autopilot
- Fixed-angle pitch lock
- Lock Prograde / Lock Retrograde
- Unlock (back to manual control)
- **Smooth Pitch (gravity turn):** the angle glides between two altitudes, with quick presets for light and heavy rockets
### Orbit & Sensors
- Wait blocks for altitude, apoapsis, periapsis, "reach Ap/Pe", and separation
- **Make Orbit (auto):** circularize (Pe = Ap) or set a custom Pe
### Stage & Part Control
- Activate next stage
- Auto separation
- Part picker: click engines or separators on the rocket to add them to a program
### Auto-Land
- Land on the Launchpad (RTLS), the nearest landmark, or a named landmark
- Adjustable touchdown speed
- Landing legs deploy automatically
### Auto RCS (WASD)
- Timed RCS pushes (forward, back, left, right) that calibrate to the rocket's axes
- Engines cut during RCS pushes and re-ignite afterward
### Logic Blocks (WHEN / IF)
- Containers with sub-blocks that run when a condition is met:
  - Stage fuel / total fuel %
  - Altitude, apoapsis, periapsis
  - At Apoapsis / At Periapsis
  - On separation
### Starship & Mechazilla
- Super Heavy catch and Starship (bellyflop) catch modes
- Mechazilla Tower link with arm position, catch radius, and catch height settings
- Pick the arm parts yourself
- Catch action options: Next Stage / Anchor Only / Toggle Arms
### Editor & Flight Monitor
- Drag-and-drop block ordering, with groups and nested sub-blocks
- Save, load, and delete programs
- **Flight Monitor:** live Alt, Ap, Pe, fuel %, the running command, and the upcoming queue
- Restart, Stop/Abort, and Release Catch buttons
- Programs on other rockets keep running in the background
- Reverting a flight resets the program to Standby
### Compatibility & Language
- Built-in guards against burn-mark errors caused by modded parts
- UI language switch: **English / Bahasa Indonesia**
## Requirements
 
- Spaceflight Simulator with the **SFS ModLoader**
- The mod applies **Harmony** patches at startup
## Installation
 
1. Download `SFSFlightProgram.dll` from the [Releases](../../releases) page.
2. Copy it into your SFS `Mods/SFSFlightProgram` folder.
3. Launch the game. The **Flight Program** button appears in the flight scene.
## Quick Start
 
1. Open **Flight Program** and build a sequence, for example:
   `Throttle 100%` → `Activate Next Stage` → `Smooth Pitch 1–25 km (0° → 75°)` → `Wait Ap ≥ 70 km` → `Make Orbit`
2. Use **Link to Probe**, then click a Probe or Capsule on your rocket.
3. Launch. The Flight Monitor shows the running command and the queue.
## Command Blocks Reference
 
| Category | Blocks |
|---|---|
| Engines | Throttle, Smooth Throttle |
| Pitch Control | Pitch angle, Lock Prograde, Lock Retrograde, Unlock |
| Smooth Pitch | Gravity turn between two altitudes |
| Autopilot | Auto-Land (Launchpad / Nearest / Landmark) |
| Starship | Super Heavy Catch, Starship Catch, Mechazilla Tower |
| RCS (WASD) | RCS ON/OFF, timed W/A/S/D pushes |
| Alt & Orbit | Wait Alt / Ap / Pe, Wait Apoapsis / Periapsis, Wait Separation, Make Orbit |
| Stage & Parts | Activate Next Stage, Auto Separation, Part Picker, Launch |
| Time | Wait (seconds) |
| Logic | WHEN / IF containers with sub-blocks |
 
## Saved Programs
 
Programs are stored as `.xml` files in the `SFSFlightPrograms` folder. Probe links are kept alongside them so a rocket's linked program is restored when you load the save.
 
## Physics Background
 
> These are the standard formulas behind the kinds of maneuvers this mod automates. They are a **general reference** to help you tune your programs, not a description of the mod's exact implementation.
 
Notation: $\mu$ = gravitational parameter of the planet, $R$ = planet radius, $h$ = altitude, $r = R + h$.
 
**Surface gravity at altitude**
 
$$g(h) = \frac{\mu}{r^2}$$
 
**Circular orbit speed** (what *Make Orbit: Circular, Pe = Ap* aims for)
 
$$v_{circ} = \sqrt{\frac{\mu}{r}}$$
 
**Vis-viva equation** (speed at any point of an orbit with semi-major axis $a$)
 
$$v^2 = \mu\left(\frac{2}{r} - \frac{1}{a}\right), \qquad a = \frac{r_a + r_p}{2}$$
 
**Circularization burn at apoapsis**
 
$$\Delta v = \sqrt{\frac{\mu}{r_a}} - \sqrt{\mu\left(\frac{2}{r_a} - \frac{1}{a}\right)}$$
 
**Rocket equation base on Tsiolkovsky formula** (for planning how much Δv a stage has)
 
$$\Delta v = I_{sp}\, g_0 \ln\frac{m_0}{m_f}$$
 
**Gravity turn (Smooth Pitch)**: a linear glide from start pitch $\theta_0$ at altitude $h_0$ to end pitch $\theta_1$ at altitude $h_1$ is the simplest model:
 
$$\theta(h) = \theta_0 + (\theta_1 - \theta_0)\,\frac{h - h_0}{h_1 - h_0}, \qquad h_0 \le h \le h_1$$
 
**Smooth Throttle**: a linear ramp from $T_0$ to $T_1$ over duration $\Delta t$:
 
$$T(t) = T_0 + (T_1 - T_0)\,\frac{t}{\Delta t}$$
 
**Landing burn (suicide burn)**: with maximum thrust $F$, mass $m$, vertical speed $v$, and local gravity $g$, the net deceleration is
 
$$a_{net} = \frac{F}{m} - g$$
 
and the altitude at which a full-thrust burn must start so you reach zero speed at the ground is
 
$$h_{burn} = \frac{v^2}{2\,a_{net}}$$
 
The higher your thrust-to-weight ratio, the later you can start the burn and the less fuel you lose to gravity. For a soft touchdown at speed $v_{td}$, replace $v^2$ with $v^2 - v_{td}^2$.
 
**Fuel percentage** (used by the `WHEN Fuel <= X%` blocks)
 
$$\text{Fuel \%} = \frac{m_{fuel}}{m_{fuel,\,max}} \times 100$$
 
## Known Issues
 
- This is a beta release, and many bugs are still being worked on.
- Landing and catch behavior depends on rocket design. You will likely need to tune values for your own rockets.
When reporting a bug, please include:
- Your SFS and mod version
- The program you were running (attach the `.xml` file if possible)
- Other mods installed
- Steps to reproduce
## Contributing
 
Issues and pull requests are welcome.
 
1. Fork the repository.
2. Create a branch: `git checkout -b feature/my-change`
3. Commit your changes and open a pull request.
## Credits
 
Made by **Rayet/Ark/Arka**. Mod ID: `com.arka.sfsflightprogram`
 
