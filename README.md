# Lightweight Quest Checkmarks 2.0.1

Lightweight Quest Checkmarks (LQC) adds colored checkmarks to items in SPT 5.0. Hover a checkmark to see which tasks need the item, how many you still need, and how many you own.

## Install

Download **LightweightQuestCheckmarks-2.0.1.zip** from Releases and extract it into the SPT folder containing `BepInEx` and `SPT_Runtime`. Keep the folder structure intact.

- `BepInEx/plugins/LightweightQC/LightweightQuestCheckmarks.dll`
- `SPT_Runtime/user/mods/LightweightQuestCheckmarks/LightweightQuestCheckmarks.Server.dll`

Remove any duplicate copies of the old client and disable All Quests Checkmarks before starting the server and game. Use the [SPT 4.1 build](https://github.com/xpire-ce/LightweightQuestCheckmarks/tree/spt-4.1) for SPT 4.1.6 and 4.1.7.

## Settings

Open **F12 → Lightweight Quest Checkmarks**.

- **Main tasks** use green checkmarks and localized chapter names. Enable **Checkmarks → Merge main tasks with regular tasks** to group them with side quests.
- **Active** quests use amber and **Upcoming** quests use magenta. Found-in-raid items have brighter badges. The tooltip shows when a handover requires found-in-raid items.
- **Badge priority** controls which color wins when an item has several uses. You can change the colors and limit the number of future quests shown.
- Enable **Show hideout requirements**, **Show barters** or **Show crafts** to see additional uses. These options are off by default.

The client reads quest progress from the game. The server companion supplies future and custom quest requirements and the optional barter and craft data.

## Build from source

Use the .NET 10 SDK and an SPT 5.0 installation. Launch the game once to generate the assemblies in `BepInEx/interop`. Run these commands from the repository root, adjusting the game path for your installation.

```powershell
$game = 'C:\SPT5-0-BE'
dotnet build .\LightweightQuestCheckmarks.csproj -c Release "-p:GameRoot=$game"
dotnet build .\Server\LightweightQuestCheckmarks.Server.csproj -c Release "-p:GameRoot=$game"
```

The client DLL is in `bin/Release/net10.0`. The server DLL is in `Server/bin/Release/net10.0`. Copy them to the matching install paths above. Building does not install the mod.

## License

[Mozilla Public License 2.0](LICENSE)
