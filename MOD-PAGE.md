<!--
  The mod-page description. Paste everything below this comment into the listing.

  This is not the README: it is for someone deciding whether to download. Keep it short and
  player-facing (no version history, no internals). The Forge shows "Tarkov" as "T*****": say "EFT".
  No raw HTML on the Forge: the three GIFs sit side by side because they are on one line.

  Short-description field:
    "Backpacks look as full as they are: empty packs collapse flat, full ones fill out, and no two fill the same."
-->

# Dynamic Backpacks

![Empty to full](https://raw.githubusercontent.com/JoelHauser/Empty-Backpacks/main/images/dynamic-backpacks-1.gif) ![Empty to full](https://raw.githubusercontent.com/JoelHauser/Empty-Backpacks/main/images/dynamic-backpacks-2.gif) ![Empty to full](https://raw.githubusercontent.com/JoelHauser/Empty-Backpacks/main/images/dynamic-backpacks-3.gif)

Backpacks look as full as they are. An empty pack collapses flat against your back; as you loot,
it fills out until it looks like the vanilla model when full.

## What it does

- Every backpack changes shape with how much of its space is used, on you, on bots, on bodies
  and in the inventory preview
- Empty packs flatten toward your back, the top slumps and the fabric creases; straps, buckles,
  frames and hip belts keep their shape
- No two bags fill the same: what you put in and where it sits changes the shape. Items to one
  side, a few big hard items, or lots of small ones all look different
- Packs keep their shape when dropped or found lying in the world, and land the right way up
- The shape eases in as you add or take items, and the pack no longer blinks when its contents
  change (a vanilla quirk)
- Works on modded backpacks too, including ones built differently from vanilla packs

## What it doesn't do

It is purely visual. Capacity, grid size, weight, movement and loot are untouched, and nothing is
saved to your profile: remove it any time.

## Install

Unzip over your SPT folder. Client only, no server part. For SPT 4.1.x.

F12 has an on/off switch and a Debug section: a fill demo key that makes your pack fill up and
empty in a loop, and a small camera view of your own pack.

## Compatibility

- [WTT - Clothing and Gear (CAG)](https://github.com/WelcomeToThursday/WTT-CAG): its
  backpacks are supported
- [BackpackGunSlot](https://github.com/diemitze/BackpackGunSlot): the gun hung on the pack follows
  the bag as it fills and empties
- Fika: works without extra network traffic, as long as every player has the mod. Players without
  it see packs as vanilla.
