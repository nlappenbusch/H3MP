# H3MP Weapon Sync

Weapon and attachment sync fixes for H3MP, as a separate mod: its own DLL, its own config
(`BepInEx/config/nlappenbusch.H3MP.WeaponSync.cfg`), independent of the H3MP Rotwieners build.
Works with any H3MP version and does nothing harmful in single player.
Source: https://github.com/nlappenbusch/H3MP (branch feature/weapon-sync, folder weaponsync).

## Install with r2modman

Settings > Profile > Import local mod, pick this zip. Every player in the session should install it.

## Changes

**0.1.0**
- Attachments on attachments (e.g. a bipod, barrel extension or stock on a rail adapter) no longer break the
  attachment sync. When H3MP removed the adapter first, the child's mount had no owner anymore and the game crashed
  while detaching it (134 times in one session). That aborted H3MP's update for the weapon, so attachments stayed
  half attached, hung or floated for the other player. These detaches now run a null safe version of the game's code.
- Setting: [Attachments] SafeOrphanDetach (default on). Every fixed case is logged (source "H3MP Weapon Sync").