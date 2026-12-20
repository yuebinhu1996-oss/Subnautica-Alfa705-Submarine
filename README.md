# Project 705 "Alfa-Class" (`ALFA-705` / Lira) — 60m Mobile Base Submarine Mod for Subnautica

[v1.4.0 docking and launch changes](CHANGELOG.md#v140)

[![License: MIT](https://img.shields.io/badge/License-MIT-00d2ff.svg)](LICENSE)
[![Game: Subnautica 2.0](https://img.shields.io/badge/Subnautica-2.0%20Living%20Large-0b5ed7.svg)](https://store.steampowered.com/app/264710/Subnautica/)
[![Framework: BepInEx 5 + Nautilus](https://img.shields.io/badge/Framework-BepInEx%205%20%2B%20Nautilus-198754.svg)](https://www.nexusmods.com/subnautica/mods/1262)

**[English](README.md) | [简体中文](README.zh-CN.md)**

**Project 705 "Alfa-Class" (`ALFA-705`)** is a full-scale, 60-meter titanium-hulled mobile base submarine mod for **Subnautica (2.0 Living Large)**. Inspired by the legendary high-speed Soviet Project 705 *Lira* nuclear attack submarine and seamlessly fused with Alterra's industrial aesthetic (`100% Vanilla uGUI + MarmosetUBER PBR`), it combines the mobile base versatility of the Cyclops with nimble zero-radius vectored thrust, automated robotics, dual-vehicle docking, and deep-sea tactical systems.

---

## Key Features

1. **6-Pod 360° Vectored Pump-Jet Propulsion & Supercavitation**
   - Zero-radius differential yaw, lateral strafe, vertical hover, automatic pitch trim (`[LeftAlt] + W/S`), depth hold (`[Z]`), `180°` crash-back water-curtain braking, and `[LeftShift]` MHD supercavitation sprint (with upgrade module).
2. **Double-Height Panoramic AR Bridge Dome & Elevating Pilot Chair**
   - Board from the upper bridge gangway and smoothly descend into the hemispherical bow AR cockpit featuring `DepthNormals` abyssal terrain sonar contours, 6-direction proximity clearance warnings, a `128×128` dual-ring acoustic threat rose, and auto-reversing `CAM-03` Picture-in-Picture.
3. **30-Bay Automated KUKA Warehouse & Pin-Recipe Smart Logistics**
   - 6-axis articulated KUKA gantry robot retrieves and stores items across 30 compartments (`90` slots per bay cluster), complete with a pressurized exterior logistics chute, 6-category filtering, `Shift+Click` stack transfer, and **1-Click `[PULL PINNED]` recipe ingredient extraction**.
4. **Dual Docking Bays: Spherical Prawn Suit Moonpool + Ventral Seamoth Cradle**
   - Aft `D=5.8m` spherical Prawn Suit bay with 4-arm REV-3 robotic capture, ventral 3-ring holographic glide-slope beacon, `[R]` one-key cargo offload to warehouse, and 4 individual starboard arm-swapping racks—plus an independent ventral magnetic Seamoth cradle with crush-depth immunity and nuclear fast-charging.
5. **Nuclear Reactor + 1,113-Cell `4680` Keel Battery Bank & Unified `IPowerInterface` Bus**
   - Load-coupled Cherenkov core breathing (`0.45–1.80 Hz`), thermal generation in hot biomes, depleted rod lifecycle, and native `PowerRelay` integration so Habitat Builder appliances (Fabricators, Battery/Power Cell Chargers, Indoor Growbeds, Beds) run directly off shipboard nuclear power.
6. **Twin `2×8` Revolver Torpedo Drums & Tactical Recon Suite**
   - 16-round bow revolver launchers with `0.9s` semi-active acoustic target lock, `[Y]` live ammo cycling, `[MMB]` twin salvo, `[J]` acoustic decoy launcher, and 3 external gimbal cameras with `1.0×–3.0×` smooth zoom, `[N]` low-light night vision, laser rangefinder, and `[M]` tactical recon ping.
7. **Upper-Deck Mobile Scanner Room & 100% Bilingual Vanilla `uGUI`**
   - Curved holographic mineral scanner with `<=500m` range, `[LARGE VEINS]` drillable deposit filter, `[AUTO-BIOME]` rare mineral lock, and wireless `<=350m` umbilical HUD link to your Prawn Suit—all styled in authentic Alterra `uGUI` with automatic English / Simplified Chinese switching and harvested Cyclops AI voice alerts.

---

## Requirements

- **Subnautica** (Steam latest `2.0 Living Large` build)
- **[BepInEx Pack for Subnautica](https://www.nexusmods.com/subnautica/mods/1108)** (`5.4.21+`)
- **[Nautilus](https://www.nexusmods.com/subnautica/mods/1262)** (Hard Dependency)

---

## Installation (Players)

### Option A: Vortex / Mod Manager (Recommended)
1. Install **BepInEx** and **Nautilus** first.
2. Download `Project705_AlfaClass_Submarine_v1.0.0.zip` from **Releases** or **Nexus Mods** and install via Vortex.

### Option B: Manual Installation
1. Extract `Project705_AlfaClass_Submarine_v1.0.0.zip` directly into your `Subnautica` root folder so the layout is:
   ```text
   Subnautica/
   └── BepInEx/
       └── plugins/
           └── AlfaSubMod/
               ├── AlfaSubMod.dll
               ├── AlfaSubAssets.bin
               ├── material_manifest.json
               └── textures_marmoset/ (95 PBR textures)
   ```
2. Launch Subnautica! The **Project 705 Alfa-Class Submarine** blueprint is unlocked at the **Mobile Vehicle Bay** (`Vehicles` tab) and documented in your PDA Databank.

---

## Crafting Recipes

### Submarine Construction (Mobile Vehicle Bay -> Vehicles, `60s` build)
| Ingredient | Quantity |
| :--- | :---: |
| Plasteel Ingot | `6` |
| Enameled Glass | `4` |
| Advanced Wiring Kit | `2` |
| Lubricant | `3` |
| Lead | `6` |
| Reactor Rod | `2` |

### Custom Alfa-705 Upgrade Modules (Cyclops Upgrade Fabricator -> `8-Slot` Reactor Upgrade Console)
- **Alfa-705 MHD Supercavitation Overdrive** (`Nickel ×2`, `Crystalline Sulfur ×2`, `Aerogel ×2`, `Magnetite ×2`): Press `[LeftShift]` while piloting for a `2.8s` `2.1×` forward/strafe burst (`12s` cooldown).
- **Project 705 Anechoic Stealth Coating** (`Stalker Tooth ×2`, `Silicone Rubber ×3`, `Polyaniline ×2`, `Lead ×2`): `-35%` propulsion noise radius, `2 E/s` Silent Running drain, `-75%` active sonar noise spike.
- **Cherenkov Thermal Cogeneration & Fast-Charge** (`Kyanite ×2`, `Ion Cube ×1`, `Advanced Wiring Kit ×1`, `Copper Wire ×2`): `+45%` Flank cooling, waste-heat battery recovery, and `2.4×` docked Prawn/Seamoth charge & hull repair speed.

---

## Pilot & Shipboard Controls Quick Reference

| Action | Default Key / Input |
| :--- | :--- |
| Forward / Reverse (Crash-Back Brake) / Strafe | `W` / `S` / `A` / `D` |
| Ascend / Descend | `Space` / `C` |
| Speed Gear (`Slow` / `Standard` / `Flank`) | `1` / `2` / `3` or `Mouse Scroll` |
| MHD Supercavitation Burst *(with module)* | `LeftShift` |
| Manual Pitch Trim / Auto-Level | `LeftAlt + W/S` |
| Depth Hold Toggle | `Z` |
| Silent Running Toggle | `X` |
| AESA Active Terrain & Threat Sonar Pulse | `G` |
| Conformal Hull Energy Shield Toggle | `K` |
| Fire Torpedo / Twin Salvo / Cycle Ammo | `T` (or `LMB`) / `MMB` (`Ctrl+T`) / `Y` |
| Launch Acoustic Decoy | `J` |
| External Cameras (`[N]` Night Vision, `[M]` Ping, `[C]` Center) | `V` |
| Hull Breach Repair Indicator Overlay | `F` (or equip `Welder` outside) |
| Exit Pilot Seat / Terminals | `E` / `Esc` |

> **Console Quick-Spawn (Creative / Testing)**: Open developer console and run `item alfasubmarine` or build via Mobile Vehicle Bay in deep water (`>= 20m` depth recommended for 60m hull clearance).

---

## Building from Source (Developers)

1. Install **.NET SDK** (supports `net472` via `Microsoft.NETFramework.ReferenceAssemblies`) and **Blender 4.x / 5.x** (only required if regenerating 3D geometry from `blender/scripts/`).
2. Obtain `AlfaSubAssets.bin` either by downloading the latest release zip into `unity/assets_ready/AlfaSubAssets.bin`, or by running the procedural Blender asset pipeline:
   ```powershell
   & "C:\Program Files (x86)\Steam\steamapps\common\Blender\blender.exe" --background --python .\blender\scripts\build_base_blend.py
   & "C:\Program Files (x86)\Steam\steamapps\common\Blender\blender.exe" --background .\blender\alfa_sub_base.blend --python .\unity\scripts\pack_unity_runtime_assets.py
   ```
3. Compile `AlfaSubMod.dll` (pass `-p:SubnauticaDir="..."` if Subnautica is installed outside the default Steam folder):
   ```powershell
   dotnet build .\src\AlfaSubMod\AlfaSubMod.csproj -c Release -p:SubnauticaDir="C:\Program Files (x86)\Steam\steamapps\common\Subnautica" -p:DeployToGame=false
   ```

---

## License & Credits

Released under the **[MIT License](LICENSE)**.
*Subnautica* and *Alterra* assets/trademarks belong to **Unknown Worlds Entertainment**. Built on top of the community **[BepInEx](https://github.com/BepInEx/BepInEx)** and **[Nautilus](https://github.com/SubnauticaModding/Nautilus)** modding ecosystems.
