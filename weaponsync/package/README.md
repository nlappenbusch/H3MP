# H3MP Weapon Sync

Weapon sync for H3MP, as a separate mod: its own DLL, its own config
(`BepInEx/config/nlappenbusch.H3MP.WeaponSync.cfg`), independent of the H3MP Rotwieners build.
Source: https://github.com/nlappenbusch/H3MP (branch feature/weapon-sync, folder weaponsync).

Two parts:
- **Weapon state sync** (needs H3MP, since 0.2.0): what you do with your weapon is shown to the other players:
  revolver cylinder swung out or closed, hammer cocked, safety, slide stop, a slide/bolt/charging handle pulled by hand,
  plus the visible position of the moving parts of every firearm (levers, pumps, bolt handles, covers, selectors ...).
- **Attachment fixes**: attachments on attachments no longer crash the attachment sync (works without H3MP too).

What H3MP already syncs per weapon type and what was missing: docs/BESTANDSLISTE.md in the source folder.

## Install with r2modman

Settings > Profile > Import local mod, pick this zip. Every player in the session should install it.

## Changes

**0.2.0**
- New: weapon state sync (merged from the short lived separate repo H3VR-WeaponSync).
  - All firearms: moving parts (hammer, trigger, cylinder arm, safety and selector levers, covers, pumps, bolt handles,
    levers ...) are mirrored to the other players, smoothly, up to 20 times per second, only when something changes.
  - Revolver: cylinder open/closed incl. swing-out angle, hammer, click sounds.
  - Pistols: safety, slide stop, slide lock, slide pulled/held by hand, magazine release button.
  - Closed bolt rifles/SMGs (AR, AK, MP5 ...): bolt catch, bolt and charging handle pulled by hand, HK charging handle
    locked back.
  - While the controller holds or locks a slide/bolt, the other players' copy stops its own spring physics and follows;
    otherwise the game runs normally, so shots still cycle the action and eject casings.
  - Settings in section [StateSync]: Enabled, MirrorMovingParts, Revolver, Handgun, ClosedBolt, SendRateHz,
    KeepaliveSeconds, Smoothing, Sounds, DebugLog. Every weapon type runs in its own try/catch.
  - Own packet "H3VR_WS" via H3MP's custom packet API; the host relays. Every player needs 0.2.0.

**0.1.0**
- Attachments on attachments (e.g. a bipod, barrel extension or stock on a rail adapter) no longer break the
  attachment sync. When H3MP removed the adapter first, the child's mount had no owner anymore and the game crashed
  while detaching it (134 times in one session). That aborted H3MP's update for the weapon, so attachments stayed
  half attached, hung or floated for the other player. These detaches now run a null safe version of the game's code.
- Setting: [Attachments] SafeOrphanDetach (default on). Every fixed case is logged (source "H3MP Weapon Sync").