# Expansion Cosmetics

More to wear and ride for your own character in Pokémon Emerald Expansion on ADMG-101. The mirror in your bedroom gets
more hats and eyewear, and new rows for what you wear on your back, costumes and trails. A garage beside your house
holds vehicles and water rides, each in the color you choose. Items unlock as you play: with badges, Elite Four wins,
holidays and a few other milestones. A server's owner can change when each thing you wear and each water ride unlocks in
the mod's settings. You earn a vehicle each time you beat the Elite Four with a new team, and each win makes the Elite
Four's teams stronger.

The mod turns on character creation, and it works with build 44 of Emerald Expansion for ADMG-101.

No game art is in this repository or in the mod. Its items were drawn for it, and the garage's roof, walls and screen
background are read from your own copy of the game as it runs.

## Build

You need the .NET 10 SDK, and access to the package feed that has `EmeraldExpansion.Sdk`.

```powershell
dotnet build -c Release
```

To install it, put `mod.json` and `bin\Release\net10.0\character-items.dll` in a zip named `character-items-1.0.0.zip`,
and add it with the launcher's mod manager or copy it into the `mods` folder in the game's user data.

## How it's made

| File | What it does |
| --- | --- |
| `Items.cs` | Hats and eyewear, which borrow an entry of the game's part tables while it draws a head |
| `Wings.cs`, `Costumes.cs`, `Trails.cs` | What's worn on the back, costumes, and trails |
| `Booth.cs` | The mirror's new rows, and what it says about items that are still locked |
| `Vehicles.cs`, `Rides.cs`, `Wild.cs` | Vehicles, painted over the game's bike, and the ones that move by themselves |
| `Water.cs` | Water rides, in the place of the surfing Pokémon |
| `Garage.cs`, `GarageArt.cs` | The garage on the map and its screen, and the art it takes from the game |
| `Unlocks.cs` | What unlocks each item, and what the mod saves with your game |
| `Test.cs` | Keys for scripted test runs: built only with `-p:CharacterItemsTest=true`, used only when `CHARACTER_ITEMS_TEST` is set |
| `*.bin` | The mod's own art |

## License

MIT. See [LICENSE](LICENSE). Pokémon is a trademark of Nintendo, and this project isn't affiliated with Nintendo, Game
Freak or The Pokémon Company.
