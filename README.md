<p align="center"><img src="docs/images/logo-transparent.png" alt="PKForge" width="140" /></p>

<p align="center"><b>A Pokémon save editor and bank for Android and Windows, with support for dual-screen and Windows handhelds.</b></p>

<p align="center">
  <a href="https://github.com/ArchieDxncan/PKForge/releases/latest"><img src="https://img.shields.io/github/v/release/ArchieDxncan/PKForge?label=Download&color=2B4E95" alt="Download" /></a>
  <a href="https://github.com/sofianeelhor/PKForge"><img src="https://img.shields.io/badge/Original-PKForge-2B4E95" alt="The original PKForge" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-GPLv3-blue" alt="License" /></a>
</p>

---

This is a fork of [PKForge](https://github.com/sofianeelhor/PKForge) that brings it to
Windows and Windows handhelds like the ROG Ally, with a storage screen laid out like
Pokémon HOME, a HOME tracker that keeps your Pokémon linked wherever they go, and sound
effects. Everything PKForge already does is still here: the original README follows below.

Every successful build of this fork is published on its
**[Releases](https://github.com/ArchieDxncan/PKForge/releases)** page, and the app's update
check offers the newest one.

## What's new in this fork

- **Windows and Windows handhelds.** PKForge runs on Windows 10 and 11 as well as
  Android, full screen and in handheld proportions, with the ROG Ally's controls (LT/RT,
  LB/RB, View, Menu), any XInput controller, the keyboard or the mouse, and a live battery
  indicator with its percentage.
- **A storage screen like Pokémon HOME.** The Bank on the left, the open game (or HOME,
  read only) on the right, one cursor that crosses between them. The triggers pick
  **Swap**, **Normal** or **Range**, and the pointer takes that mode's colour; the bumpers
  change box. Pick up a group and it keeps its shape on the way. The game's party is
  there too, Box Spaces shows every box at a glance, and tapping a box's name renames it.
  The Normal menu has Compare, Poképark, Duplicate, Copy to Bank, Export, and More
  options for everything the classic screens offer. The classic screens stay a setting
  away.
- **A Bank view.** The Bank card opens one Bank box with the classic Bank's side panel
  beside it, with the same cursor and controls.
- **A bigger Bank.** The Bank starts with 100 boxes and still adds more when they fill.
- **Pokémon HOME tracker.** Browse your HOME boxes in the Bank's screen, see which
  Pokémon are not in HOME yet, and see at a glance which ones are in sync: a green badge
  when the game copy and HOME's agree, an amber one when one side is behind. Settings ›
  Look and feel can show the badge on game and Bank Pokémon too, only on those linked to
  HOME. **Update from HOME** brings HOME's newer level, moves, EVs, evolution and
  nickname into the game copy in its own slot, the party included, and keeps what only
  the game copy has: its met date and place, PID, held item and ball.
- **HOME links that survive the trip back.** Taking a Pokémon from HOME back to the game
  it came from gives it its original PID again, so HOME still knows it. Every transfer
  PKForge makes notes who the Pokémon was before, so its HOME link follows it from the
  Bank to any game. With Pokémon History on, it gets back what HOME had when it returns
  to a newer game: its tracker, met data, ribbons and marks.
- **Sync you can trust.** A copy is only in sync when it really matches HOME's: more
  levels, a later evolution, new moves or more EVs on either side always show, and HOME
  is never left "ahead" for something an update cannot bring.
- **Sound effects.** Add your own sound pack in Settings › Look and feel › Sound effects
  (WAV files named as in the DS games, like `SEQ_SE_DECIDE4.wav`). Moving, choosing, menus,
  picking up and putting down, changing box and the PC turning on each play their own
  sound, at once. The files are copied into the app and never shipped with it.
- **More ways to sort your games.** Home's filter adds Newest release first, Recently
  played, Most played and Trainer name.
- **Held-item icons.** Turn the held-item badge on boxed Pokémon off in Settings › Look
  and feel.

---

# The original PKForge

<p align="center">
  <a href="https://discord.gg/bMtzZmTDfu"><img src="https://img.shields.io/badge/Discord-Join%20the%20server-5865F2?logo=discord&logoColor=white" alt="Discord" /></a>
  <a href="https://github.com/sofianeelhor/PKForge/releases"><img src="https://img.shields.io/badge/Download-APK-2B4E95" alt="Download" /></a>
  <a href="https://github.com/sofianeelhor/PKForge/wiki"><img src="https://img.shields.io/badge/Wiki-Read%20the%20manual-2B4E95" alt="Wiki" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-GPLv3-blue" alt="License" /></a>
</p>

A Pokémon save editor and cross-generation Bank for Android, tuned for dual-screen
handhelds like the AYN Thor.
Built on [PKHeX.Core](https://github.com/kwsch/PKHeX) with the
[Auto Legality Mod](https://github.com/santacrab2/PKHeX-Plugins) built in, so
legalizing a Pokémon works fully offline, on device.

<p align="center">
  <img src="docs/screenshots/dual-screen.png" alt="A box on the main screen, the Pokémon inspector on the second screen" width="100%" />
</p>

Every screen, every emulator and every feature is explained with screenshots in the
**[PKForge wiki](https://github.com/sofianeelhor/PKForge/wiki)**.

Not affiliated with Nintendo, Game Freak, or The Pokémon Company.

> [!CAUTION]
> pkforgeapp.com is **not** an official PKForge site and is not run by the maintainer. Do not download anything from it. Only use releases from this repository.

## Features

- **Manage your Pokémon.** Open any save from a linked emulator or a single file and
  take full control of your team and boxes. Edit stats, IVs, EVs, moves, nature,
  ability, held item, Met/Origin, Tera type, Hyper Training, shininess, friendship,
  Pokérus, and more, with a live legality check as you go.
- **One-tap legalize.** The Auto Legality Mod is built into the app, so legalizing a
  Pokémon works fully offline, on device.
- **Move Pokémon between games.** Grab a Pokémon from one save and drop it into another,
  across generations, from Gen 1 to Gen 9 and back. A preview shows every change and
  the legality verdict before anything is written.
- **A Bank like Pokémon Home.** Store your whole collection in a cross-game Bank with
  as many themed boxes as you need. Organize with the gamepad, keep living dexes, and pull
  anything back out into any save whenever you need it.
- **Track your collection.** The Living Dex tracker follows all 1025 Pokémon across
  every generation, including shiny variants, so you always know what you still need.
- **Living Dex Autopilot.** Builds a living dex from the Pokémon you already own across
  all your games and the Bank. It moves Pokémon (never copies them), evolves trade
  evolutions on the way, and writes nothing until you confirm.
- **Browse and inject events.** The full Mystery Gift database is bundled and works
  offline. Browse Wonder Cards from old distributions and inject them straight into
  your save.
- **Edit the bag.** The bag editor handles any pouch, any item, any quantity, with
  presets and one-tap refills.
- **Item Bank.** Keep items across saves and generations in the Bank's Items tab, send
  them to any game that has them, or make items for any game.
- **Edit the trainer.** Change your name, IDs, money, and gender on the trainer card,
  and manage trainer profiles and records.
- **RNG tools.** Inspect PID, IVs, and nature, and reroll a nature while keeping
  shininess.
- **Batch edit.** The organizer handles multi-select operations: copy, move, duplicate,
  delete, release, and send to the Bank or Poképark in bulk.
- **Breed and hatch.** The egg factory and Day Care / Nursery tools generate eggs and
  hatch Pokémon, including one egg of every species.
- **Complete the Pokédex.** Mark everything seen, generate a living dex, and track
  what is missing. The National Pokédex gathers what all your games have seen and caught.
- **Play with your Pokémon.** The Poképark is a living world where up to 60 of your
  Pokémon live by their tempers, friendships and rivalries, act out scenes together and
  have rare events. Feed them, play with them, take photos. The Nuzlocke report tracks
  first encounters and dupes per route, and the encounter browser shows every way to
  catch a species in each game.
- **Pokémon HOME tracker.** Read your HOME boxes (read only) from
  [HOME-Live-Plugin](https://github.com/Manu098vm/HOME-Live-Plugin) dumps or straight off a
  Switch running sys-botbase. Copy a HOME Pokémon back into any game, even Black or Ruby, and
  PKForge keeps the two linked: when the game copy levels up, evolves or learns moves, the HOME
  card says which HOME copies are behind. When HOME's copy is the newer one (played on the
  Switch), it says the game copy is behind and can update it from HOME in its own slot, keeping
  what only the game has. It also recognises HOME Pokémon already in your games,
  and can build an updated copy for a Switch game to deposit into HOME after Pokémon Bank
  closes (a generated copy, not an official transfer).
- **Pokéwalker.** Take a Poképark resident on walks counted by your phone's step
  counter, with the Poké Radar, Dowsing, catches and HeartGold / SoulSilver sync.
- **Battle tools.** Matchups, tiers, a team check, speed tiers and common sets.
- **Achievements.** 94 of them, stamped in a Trainer Passport and earned from your
  collection, your saves, the Poképark and the Pokéwalker. Many unlock a color scheme.
- **Color schemes.** More than 50, with pixel art scenes behind the main screens.
- **Home-screen widgets.** A living Poképark, the Pokéwalker, your partner Pokémon and
  the Day Care egg, set up from Settings.
- **Every save in one place.** The Saves section lists every save with named snapshots,
  comparisons and conversions for another emulator, plus a Hall of Fame museum across
  all your playthroughs. An optional PKForge folder mirrors the Bank as readable files.
- **Share your teams.** Import and export Showdown sets, and generate QR codes to move
  a set between devices.
- **Game-specific editors.** Grand Underground, Poké Beans, Fashion, and more for each
  game.
- **World & events.** Clock repair for Ruby / Sapphire / Emerald, roaming legendaries,
  re-arming one-time encounters, Entralink and Dream World, Apricorn Box and Pokéwalker,
  honey trees, event flags, and key item events such as the Eon Ticket or the GS Ball.
- **Organize boxes.** Box manager (move, lock, copy, rename, wallpapers), sort by dex,
  level, IVs, type or age, and a legality check and audit of the whole save.
- **ROM hacks.** Pokémon Unbound, Radical Red, GS Chronicles, Elite Redux, Origin
  HeartGold, Fire Red Extended, Crystal Advance Redux, Emerald Exceeded, Pokémon
  Recharged Yellow, Pokémon Quetzal, Pokémon Soul Gold, pokeemerald-expansion hacks
  (Heart & Soul, Lazarus, Lucid, Emerald Enhanced, Perfect Emerald, Team Rocket Edition,
  Black Pearl, Fire Emerald and standard expansion saves), Luminescent Platinum and
  Pokémon Compass are supported with their own data. Recognized hacks that can't be
  edited yet open read-only under their own name; unknown hacks open read-only with a
  warning.
- **HaX and Hardcore modes.** HaX lifts the legality limits. Hardcore turns data editing
  off for challenge runs and RetroAchievements players, while moving Pokémon stays
  possible.
- **Built for handhelds.** Fully playable with a gamepad or by touch. On dual-screen
  devices the second screen shows the Pokémon inspector, game art, Pokédex entries or
  the Poképark journal.
- **Keep your saves safe.** Every write is validated, then preceded by a restore point.
  Only the Pokémon you touched may change, and risky saves open read-only. The 20 most
  recent restore points are kept.

## Screenshots

<p align="center">
  <img src="docs/screenshots/home.png" alt="Home" width="49%" />
  <img src="docs/screenshots/editor.png" alt="Editor" width="49%" />
</p>

<p align="center">
  <img src="docs/screenshots/bank.png" alt="Bank" width="49%" />
  <img src="docs/screenshots/living-dex.png" alt="Living Dex" width="49%" />
</p>

<p align="center">
  <img src="docs/screenshots/mystery-gift.png" alt="Mystery Gift" width="49%" />
  <img src="docs/screenshots/bag.png" alt="Bag" width="49%" />
</p>

<p align="center">
  <img src="docs/screenshots/rng.png" alt="RNG tools" width="49%" />
</p>

<p align="center">
  <img src="docs/screenshots/trainer-card.png" alt="Trainer card" width="49%" />
  <img src="docs/screenshots/showdown-qr.png" alt="Showdown QR" width="49%" />
</p>

<p align="center">
  <img src="docs/screenshots/nuzlocke.png" alt="Nuzlocke report" width="49%" />
  <img src="docs/screenshots/encounters.png" alt="Encounter browser" width="49%" />
</p>

<p align="center">
  <img src="docs/screenshots/generate.png" alt="Generate a Pokémon" width="49%" />
  <img src="docs/screenshots/transfer.png" alt="Transfer preview" width="49%" />
</p>

<p align="center">
  <img src="docs/screenshots/autopilot.png" alt="Living Dex Autopilot" width="49%" />
  <img src="docs/screenshots/link.png" alt="Linking an emulator" width="49%" />
</p>

## Supported games

PKForge reads and edits saves from every mainline generation, plus the GameCube side
games and popular romhacks:

- **Generation I:** Red, Blue, Green (JP), Yellow
- **Generation II:** Gold, Silver, Crystal
- **Generation III:** Ruby, Sapphire, Emerald, FireRed, LeafGreen, Pokémon Box: Ruby & Sapphire, Colosseum, XD: Gale of Darkness
- **Generation IV:** Diamond, Pearl, Platinum, HeartGold, SoulSilver
- **Generation V:** Black, White, Black 2, White 2
- **Generation VI:** X, Y, Omega Ruby, Alpha Sapphire
- **Generation VII:** Sun, Moon, Ultra Sun, Ultra Moon, Let's Go Pikachu, Let's Go Eevee
- **Generation VIII:** Sword, Shield, Brilliant Diamond, Shining Pearl, Legends: Arceus
- **Generation IX:** Scarlet, Violet
- **Romhacks:** Pokémon Unbound, Radical Red, GS Chronicles, Elite Redux, Origin HeartGold, Fire Red Extended, Crystal Advance Redux, Emerald Exceeded, Pokémon Recharged Yellow, Pokémon Quetzal, Pokémon Soul Gold, pokeemerald-expansion hacks, Luminescent Platinum, Pokémon Compass

## Supported emulators

Link a storage unit and PKForge finds your saves automatically:

- **Game Boy / Game Boy Color:** RetroArch, Linkboy, Pizza Boy C, My OldBoy!
- **Game Boy Advance:** RetroArch, Linkboy, Pizza Boy A, My Boy!
- **Nintendo DS:** melonDS, DraStic, RetroArch
- **GameCube:** Dolphin
- **Nintendo 3DS:** Azahar, Lime3DS, Citra MMJ
- **Nintendo Switch:** Eden
- **All in one:** PokeDaisy (Game Boy, Game Boy Advance and Nintendo DS)

On Windows: RetroArch, melonDS, Dolphin, Azahar / Lime3DS / Citra, and Eden (or yuzu, suyu,
citron, sudachi). PKForge offers each emulator's default save folder when it finds one.

You can also open a single save file directly.

## Installation

Download the APK from [Releases](https://github.com/sofianeelhor/PKForge/releases) and
allow installs from unknown sources. First run walks you through linking an emulator or
opening a single save file.

### Windows

Download `PKForge-<version>-windows-x64.zip` (or `-arm64` for ARM PCs) from
[Releases](https://github.com/sofianeelhor/PKForge/releases), unzip it anywhere you can write
to (not Program Files, so it can update itself) and run `PKForge.App.exe`. Windows 10 1809 or
later. Your data lives in `%LOCALAPPDATA%`, not beside the exe.

Controls: the mouse, any Xbox / XInput controller, or the keyboard (melonDS's layout):

| Pad | Keys |
| --- | --- |
| A | X, Enter, Space |
| B | Z, Esc, Backspace |
| X / Y | S / A |
| L / R | Q / W, Page Up / Page Down |
| Start / Select | Tab / Shift |
| D-pad | Arrow keys |

**Storage screens** follow Pokémon HOME's layout by default: the Bank on the left, the open
game (or HOME, read only) on the right, one cursor that crosses between them. The triggers
(LT/RT on the ROG Ally and other Windows handhelds, ZL/ZR on Android handhelds, E/R on a
keyboard) pick the cursor mode: **Swap** (A picks up and puts down), **Normal** (A opens the
Pokémon's menu) or **Range** (A starts a rectangle, A again lifts it). The bumpers (LB/RB, L/R)
change box. Y picks up, or swaps what you hold with the slot under the cursor. Box Spaces shows
every box at a glance. Menu/+ has Change game, Game tools (the game's full screen) and Bank tools.
Settings › Look and feel › Storage screens switches back to the Classic screens. Only XInput
controllers are read on Windows.

Right-click is a long press. PKForge opens full screen; F11 switches to a window and back
(it remembers which). Alt+F4 or Settings › Quit PKForge closes it. With two monitors, Settings ›
Look and feel › Second screen puts the lower screen on the other one. Home-screen
widgets, launcher shortcuts and the Pokéwalker's step counter are Android only.

New to PKForge? Start with [Getting Started](https://github.com/sofianeelhor/PKForge/wiki/Getting-Started).
If PKForge finds no saves, the folder picked is usually the wrong one: see
[Choosing the right folder](https://github.com/sofianeelhor/PKForge/wiki/Choosing-the-Right-Folder).

## 💬 Discord

Join for updates, support, bug reports, feature requests, or just to chat about the project.

👉 **[Join the PKForge Discord](https://discord.gg/bMtzZmTDfu)**

[![Discord](https://discordapp.com/api/guilds/1542192456018427926/widget.png?style=banner3&time-)](https://discord.gg/bMtzZmTDfu)

## Building

.NET 10 SDK with the `maui-android` workload, Android SDK (API 36). For Windows, the
`maui-windows` workload on a Windows PC.

```bash
git submodule update --init --recursive
dotnet test tests/PKForge.Domain.Tests/PKForge.Domain.Tests.csproj
dotnet test tests/PKForge.Engine.Tests/PKForge.Engine.Tests.csproj
dotnet build src/PKForge.App/PKForge.App.csproj -f net10.0-android
```

Windows (on Windows; `PKForgePlatform=windows` skips the Android target):

```bash
dotnet publish src/PKForge.App/PKForge.App.csproj -f net10.0-windows10.0.19041.0 -c Release -p:PKForgePlatform=windows -r win-x64 -o publish/PKForge
```

Version tags build and publish the APK and the Windows zips from CI.

### Layout

```
src/PKForge.Domain          contracts and DTOs, no engine or Android dependencies
src/PKForge.Engine          adapters over pinned PKHeX.Core
src/PKForge.AutoMod         compiles the Auto Legality Mod against our Core
src/PKForge.Infrastructure  bank, backups, atomic save writer
src/PKForge.App             MAUI app, SkiaSharp UI, gamepad and second screen
                            (Platforms/Android and Platforms/Windows hold each platform's side)
src/PKForge.Chrome          the design system: tokens and painters, pure Skia
tools/ChromePreview         renders the design system off-device
docs/                       this page's images
```

## Credits

- [PKHeX](https://github.com/kwsch/PKHeX) by Kaphotics and every contributor over the
  years, the engine everything runs on
- [spritedmistery](https://www.instagram.com/spritedmistery/), the PKForge logo, the app's
  look, its color schemes and logos (the Gengar, Delta and shiny achievement themes included),
  its buttons, and the Poképark's map
- AlchemyBats, the tileset the Poképark's map is built on (tiles by AlchemyBats)
- [PKHeX-Plugins / Auto Legality Mod](https://github.com/santacrab2/PKHeX-Plugins), the
  offline legalizer built into the app
- [PKSM](https://github.com/FlagBrew/PKSM), the pixel chrome this UI builds on (GPL-3,
  see [UI attribution](src/PKForge.App/Resources/UI/ATTRIBUTION.md))
- [SteamGridDB](https://www.steamgriddb.com), cartridge icons, second-screen logos, and
  hero banners for the game library (community submissions; see
  [game art attribution](src/PKForge.App/Resources/GameArt/ATTRIBUTION.md))
- [Pokémon Showdown](https://pokemonshowdown.com) by [Smogon](https://www.smogon.com) and
  the artists of its sprite projects, front sprites and box icons; its tiers and random
  battle sets (MIT, see [battle data attribution](src/PKForge.Domain/Resources/ATTRIBUTION.md))
- [Smogon usage statistics](https://www.smogon.com/stats/), through
  [data.pkmn.cc](https://data.pkmn.cc), the numbers of the battle helper
- [PMDCollab SpriteCollab](https://sprites.pmdcollab.org) and its artists, the Poképark's
  animated sprites and portraits (CC BY-NC 4.0), fetched at runtime and credited by name in
  the park
- [PokeAPI](https://pokeapi.co), item art and cries fetched at runtime and cached on device,
  and the evolution data of the Poképark (BSD-3)
- [Open-Meteo](https://open-meteo.com), the Poképark's real weather (CC BY 4.0)
- [game-icons.net](https://game-icons.net) (CC-BY 3.0, © Lorc, Delapouite, Guard13007,
  Carl Olsen and other contributing artists), UI symbols
- [Bulbagarden Archives](https://archives.bulbagarden.net), Pokérus status sprites
- Sprites and Pokémon names © Nintendo, Creatures Inc., GAME FREAK inc.

## License

GPLv3 or later, inherited from PKHeX.Core. See [LICENSE](LICENSE).
