# Changelog

## v1.4.0

- The Prawn bay transfers the pilot to the catwalk after the hatch seals. Board again and hold Space or W to launch. Leave the capture zone before returning.
- Restored underwater movement after leaving the suit. New demonstration suits start with charged cells.
- Aim at a docked Seamoth from below to release and pilot it.
- Stop propulsion loops on shutdown and load the scanner hologram closer to its table.

## v1.3.0

- Promotes the December 6 shipboard and save-recovery hotfix to version 1.3.0. The plugin and assembly both report the new version.

## v1.2.0-hotfix.20261206

- Preserve player-built interior objects' completed or partial construction progress across saves. Medical cabinets identify the first-aid kit production timer in English, Chinese and Russian.
- Restore the docked Prawn Suit and its cargo by their original object IDs. Saves already missing an object and its contents cannot reconstruct them from an ID alone.
- Improve clearance under the stowed logistics arm. The helm HUD now labels the configurable Leave Helm key (default B).
- Release creature decoys below the ventral outlet, keeping them outside the hull.
- Includes the intervening shipboard, UI, collision and creature-interaction fixes.

## Changes in 1.2.0

- Reduced shipboard frame-time spikes by cutting repeated work on the bridge, storage cabinets and interior displays.
- Improved exterior hull contact handling near terrain and reduced the cost of checking surrounding obstacles.
- Adjusted the upper reactor-room stair collision so the landing lines up better with the stairs.
- Reduced rendering work for the live bridge view while preserving the sonar image.

## [1.0.0] - 2026-12-02 — Initial Open-Source & Community Release

### Added
- **60m Project 705 "Alfa-Class" (`ALFA-705`) Titanium Mobile Base Submarine** craftable at the Mobile Vehicle Bay (`Vehicles` tab) with full 3D fabrication beam sequence and PDA Databank entry.
- **6-Pod 360° Vectored Pump-Jet Propulsion**: Zero-radius yaw, lateral strafe, crash-back `180°` reverse braking, `[LeftAlt]+W/S` pitch trim, `[Z]` depth hold, and counter-rotating helical tip-vortex trails.
- **Panoramic AR Bridge Dome**: Elevating pilot chair with automatic upper gangway safety gate, `DepthNormals` abyssal terrain sonar contours, 6-direction proximity clearance warnings, `128×128` dual-ring acoustic threat rose, and auto-reversing `CAM-03` Picture-in-Picture.
- **30-Bay Automated KUKA Robotics Warehouse**: 6-axis articulated gantry robot, exterior pressurized logistics chute, 6-category filter pills, `Shift+Click` `10×` transfer, and 1-click `[PULL PINNED]` recipe ingredient extraction.
- **Dual Vehicle Docking**:
  - Aft `D=5.8m` spherical Prawn Suit bay with 4-arm REV-3 robotic capture, ventral 3-ring glide-slope beacon, `[R]` one-key cargo offload, and 4 individual starboard arm-swap racks.
  - Dedicated ventral magnetic Seamoth cradle with docked crush-depth immunity and nuclear fast-charging/repair.
- **Nuclear Power Grid & 8-Slot Upgrade Console**: Load-coupled Cherenkov core pulse, `1,113`-cell `4680` keel battery bank, `DepletedReactorRod` lifecycle, native `IPowerInterface` interior Habitat Builder appliance power bus, and 3 craftable custom Alfa-705 upgrade modules (`MHD Supercavitation Overdrive`, `Anechoic Stealth Coating`, `Cherenkov Cogeneration`).
- **Tactical Combat & Recon**: Twin `2×8` bow revolver torpedo drums with `0.9s` acoustic target lock & `[Y]` ammo cycling, `[J]` decoy launcher, conformal hull energy shield, telescoping optronic periscope mast, and 3 external gimbal cameras with `[N]` night vision, laser rangefinder, and `[M]` recon ping.
- **Mobile Scanner Room & Bilingual Vanilla `uGUI`**: `<=500m` resource scanner with `[LARGE VEINS]` filter, `[AUTO-BIOME]` lock, `<=350m` wireless Prawn umbilical link, 5-station shipboard intercom express, cruise proximity auto-doors, harvested Cyclops AI voice alerts with native cyan subtitles, and 100% English / Simplified Chinese localization.
