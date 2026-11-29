# 🚀 Rayet SFS Flight Program (Beta)

![Version](https://img.shields.io/badge/version-v1.0.62%20Beta-orange)
![Game](https://img.shields.io/badge/game-Spaceflight%20Simulator-blue)
![Status](https://img.shields.io/badge/status-WIP-red)

**Automate your rockets with a visual, block-based flight program.** Built for reusable boosters, Starship-style landings, and Mechazilla catches in Spaceflight Simulator (SFS).

> ⚠️ **Beta / Work in progress.** This mod still has many bugs and is under active development. Please report issues in the [Issues](../../issues) tab.

🇮🇩 [Baca dalam Bahasa Indonesia](#-bahasa-indonesia)

---

## Table of Contents

- [Overview](#overview)
- [Features](#features)
- [Requirements](#requirements)
- [Installation](#installation)
- [Quick Start](#quick-start)
- [Command Blocks Reference](#command-blocks-reference)
- [Saved Programs](#saved-programs)
- [Known Issues](#known-issues)
- [Contributing](#contributing)
- [Credits](#credits)
- [Bahasa Indonesia](#-bahasa-indonesia)

---

## Overview

Flight Program adds an in-flight automation editor to SFS. You stack command blocks (similar in spirit to Vizzy, but focused on launch and landing sequences), link the program to a **Probe** or **Capsule** on your rocket, and the mod flies the sequence for you. Programs are saved as files, so they can be reused across rockets.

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
2. Copy it into your SFS `Mods` folder.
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

Made by **Rayet**. Mod ID: `com.arka.sfsflightprogram`

---

# 🇮🇩 Bahasa Indonesia

**Rayet SFS Flight Program (Beta)** menambahkan editor otomasi penerbangan berbasis blok ke Spaceflight Simulator. Anda menyusun urutan perintah, menautkannya ke Probe atau Capsule di roket, lalu mod menerbangkan roketnya secara otomatis. Cocok untuk booster yang bisa dipakai ulang, pendaratan ala Starship, dan catch Mechazilla.

> ⚠️ Masih **Beta/WIP** dan banyak bug. Laporkan temuan Anda di tab [Issues](../../issues).

## Fitur

- Throttle dan smooth throttle
- Autopilot pitch: lock sudut, prograde, retrograde, serta smooth pitch (gravity turn) berdasarkan ketinggian
- Wait untuk altitude, Ap, Pe, dan separation, serta pembuatan orbit otomatis
- Aktivasi stage, auto separation, dan pemilih part langsung dari roket
- Auto-land ke Launchpad (RTLS), landmark terdekat, atau landmark tertentu, dengan kaki pendaratan terbuka otomatis
- RCS WASD otomatis
- Blok logika WHEN/IF dengan sub-blok
- Mode Super Heavy dan Starship catch, plus link ke Mechazilla Tower
- Simpan, muat, dan hapus program; drag-and-drop untuk mengatur urutan blok
- Flight Monitor (Alt, Ap, Pe, fuel, perintah yang sedang jalan, dan antrean)
- Antarmuka Bahasa Indonesia dan Inggris

## Kebutuhan

- Spaceflight Simulator dengan **SFS ModLoader**
- Mod ini memakai patch **Harmony**

## Instalasi

1. Unduh `SFSFlightProgram.dll` dari halaman [Releases](../../releases).
2. Salin ke folder `Mods` SFS.
3. Jalankan game. Tombol **Flight Program** akan muncul di scene penerbangan.

## Mulai Cepat

1. Buka **Flight Program** dan susun urutan, misalnya:
   `Throttle 100%` → `Activate Next Stage` → `Smooth Pitch 1–25 km (0° → 75°)` → `Wait Ap ≥ 70 km` → `Buat Orbit`
2. Pilih **Link ke Probe**, lalu klik Probe atau Capsule di roket.
3. Luncurkan. Flight Monitor menampilkan perintah yang sedang berjalan dan antreannya.

## Masalah yang Diketahui

- Ini rilis beta dengan banyak bug yang masih dikerjakan.
- Perilaku landing dan catch bergantung pada desain roket, jadi nilainya perlu disesuaikan.

## Kredit

Dibuat oleh **Rayet**. Mod ID: `com.arka.sfsflightprogram`
