# Card Blacklist

A mod for Slay the Spire 2 that lets you decide what can show up in your runs. Create presets that block cards, relics, Ancient rewards, potions and question mark events, then pick one at the start of each run.

![Card view](workshop/previews/1-card-blacklist-1.jpg)

## Features

- Block cards, relics, Ancient rewards, potions and events in a tile view with the original artwork
- As many presets as you like
- Filter by character, colorless cards, curses, relics, Ancient rewards, potions and events. Events are grouped by act, Ancient rewards by Ancient
- Search by name, or start a word with `#` to search effect texts too (e.g. `#Block`)
- Hold Shift to select a range, or block everything in the current view with one click
- Blocked starter cards are removed from your starting deck
- Also lists cards and relics made with [Card Creator](https://github.com/Anbif/SlayTheSpire2-Editor)
- Multiplayer: every player picks their own preset
- English and German interface

| Ancient rewards | Events |
| --- | --- |
| ![Ancient rewards](workshop/previews/8-ancient-rewards.jpg) | ![Events](workshop/previews/6-event-blacklist.jpg) |

## How to use

1. Open **Card Blacklist** in the main menu.
2. Create a preset and click everything you don't want to see.
3. Start a run and choose the preset.

## Good to know

- Active cards are preferred even if they don't match the usual rarity or type of a reward.
- If too little is left active, blocked content can still appear so the game keeps working. Once all active relics are used up, you get the game's fallback relic, Circlet.
- If you leave an Ancient fewer than three active rewards, it offers fewer. If you block all of them, it offers its usual ones.
- Ancient cards and status cards can't be blocked.
- In multiplayer, all players need the same version of this mod. Your preset applies to your own rewards, shared chests and events respect the presets of all players.

## Installation

**Manual**

1. Download `CardBlacklist2-<version>.zip` from the [releases](https://github.com/Anbif/SlayTheSpire2-Blacklister/releases).
2. Extract it into the `mods` folder inside the game folder (create `mods` if it doesn't exist). You should end up with `mods/CardBlacklist2/CardBlacklist2.dll` and `mods/CardBlacklist2/CardBlacklist2.json`.
   To find the game folder: right-click the game in Steam → Manage → Browse local files.
3. Start the game and allow mods when asked.

Made for game version v0.111.1 or later. The game keeps separate saves for modded play.

## Building

You need the [.NET SDK](https://dotnet.microsoft.com/download) 10. The game itself is not required, the signatures of its assemblies come from the NuGet package [Book.StS2.RefLib](https://www.nuget.org/packages/Book.StS2.RefLib).

```sh
dotnet build -c Release                   # result in dist/CardBlacklist2
dotnet build -c Release -p:Install=true   # also copies it into the game's mods folder
```

If the game is not in the default Steam folder, add `-p:GameDir="/path/to/Slay the Spire 2"`.

GitHub Actions builds every push to `main` and offers the mod as a zip under *Artifacts*. Pushing a tag such as `v1.2.3` (matching `version` in `CardBlacklist2.json`) also publishes the zip as a release.

## Steam Workshop

`workshop/` is the workspace for the official [mod uploader](https://github.com/megacrit/sts2-mod-uploader). Build first, which fills `workshop/content`, then:

```sh
ModUploader upload -w /path/to/this/repo/workshop
ModUploader status -w /path/to/this/repo/workshop
```

---

The code is released under the [MIT License](LICENSE). Fan-made mod, not affiliated with Mega Crit. Slay the Spire 2 and its artwork, including what is visible in the screenshots, belong to Mega Crit and are not covered by this license.
