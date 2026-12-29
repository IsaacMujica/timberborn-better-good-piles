# Better Good Piles

Better Good Piles is a Timberborn mod that lets beavers use the goods of a demolished building right where they lie, before they walk to a storage. It was called Recovered Goods Supply before.

[Steam Workshop page](https://steamcommunity.com/sharedfiles/filedetails/?id=3865927651) · [mod.io page](https://mod.io/g/timberborn/m/better-good-piles) · [All my Timberborn mods](https://github.com/IsaacMujica/timberborn-mods)

![Folktails builders take goods from a pile on the road between house sites](pictures/01-pile-folktails.jpg)

## What it does for players

When you demolish a building, its goods are left in a pile on the ground. In the base game, builders first carry the pile to a storage, and then carry the same goods back out for the next building.

- **Piles first:** a beaver that fetches goods for a building site takes them from a pile before going to a storage.
- **A pile in use stays put:** builders don't haul a pile away while it still supplies nearby work.
- A pile that nobody needs is still hauled to storage, as in the base game.
- Works for Folktails and Iron Teeth.

![The same with Iron Teeth](pictures/02-pile-iron-teeth.jpg)

## Requirements

- Timberborn 1.1.2.9 or newer
- [Harmony](https://steamcommunity.com/sharedfiles/filedetails/?id=3284904751) 2.4.1 or newer

It stores nothing in your save, so you can add or remove it at any time.

![A Folktails builder beside a lodge site, with the pile behind](pictures/03-builder-folktails.jpg)

![Iron Teeth builders at a rowhouse site next to the pile](pictures/04-builders-iron-teeth.jpg)

## How it works

- **Choosing a source:** the game picks a storage with `DistrictInventoryPicker.ClosestInventoryWithStock`, which never sees piles. The mod looks at the piles first, the closest one in a straight line before the others. It takes the first pile that holds the good and that the beaver can reach. If there is none, the game picks a storage as always.
- **Holding a pile:** the builders' job of hauling piles away skips a pile for 60 seconds of game time after it appears or last supplied someone. A pile with less than half a day left before it disappears is never held, so its goods are saved.
- **Less searching:** an answer about a pile that can't be reached is kept for 5 seconds.
- **Changes to the game:** six small Harmony patches. If the search fails, the mod switches itself off, writes it in `Player.log`, and the game picks sources by itself again.

## Known limits

- Piles are compared by straight-line distance, not by the length of the way.
- Piles are not in the district's list of storages. A mod that remembers from that list that a good is out of stock can miss them.

## Build it yourself

You need PowerShell 7, the .NET SDK, your own copy of Timberborn and the Harmony mod. The game's files are not included here. The build runs offline, checks that every patch finds its place in your installed game and writes to `staging/`, never to the Mods folder.

```powershell
pwsh -File scripts/Build-Package.ps1 -GamePath "<your Timberborn folder>"
```

If Harmony is not in the same Steam library as the game, add `-HarmonyPath "<folder>"`.

`src/TestObserver.cs` is a test helper. It does nothing unless its files are in the mod's data folder: `rg-test.txt` writes counters to a table every 30 seconds, and `bgp-cmd.txt` lets a script place piles and read the counters.

## Report a problem

Post in the Discussions tab of the [Workshop page](https://steamcommunity.com/sharedfiles/filedetails/?id=3865927651) and attach your full log:

1. Close the game right after the problem happens, because the log is replaced each time the game starts.
2. Press Win+R, paste `%USERPROFILE%\AppData\LocalLow\Mechanistry\Timberborn` and press Enter.
3. Take `Player.log`, or `Player-prev.log` if you already restarted the game.
4. If the game showed an error window, also take the newest zip from `Documents\Timberborn\Error reports`.
5. Upload the files to a file host and paste the link in your post, with what you were doing and your mod list.

## About

- Version described: 0.2.0.0. The version history is in the Workshop page's Change Notes.
- Made with the help of AI: AI tools were used to write, test and document this mod.
- Licence: [MIT](LICENSE). You may reuse and change this code if you keep the copyright notice. It covers this repository only, not the game or other mods.
- This is a fan-made mod. It is not made or endorsed by Mechanistry.
