# Lightweight Quest Checkmarks 2.0.0

Adds item checkmarks and tooltips in SPT 4.1.6 and 4.1.7.

## Install

Extract **LightweightQuestCheckmarks-2.0.0-spt4.1.zip** into the SPT folder containing `BepInEx` and `SPT_Runtime`.

- `BepInEx/plugins/LightweightQC/LightweightQuestCheckmarks.dll`
- `SPT_Runtime/user/mods/LightweightQuestCheckmarks/LightweightQuestCheckmarks.Server.dll`

Remove duplicate copies of LQC and disable All Quests Checkmarks.

## Settings

Open **F12 → Lightweight Quest Checkmarks**. Enable **Show hideout requirements**, **Show crafts** or **Show barters** to include those sections in the stash and in raid. Each is off by default.

## Build

Use the .NET 10 SDK and an SPT 4.1.6 installation. Set `GameRoot` to your installation path if it differs from `C:\SPT41`.

```powershell
dotnet build .\LightweightQuestCheckmarks.csproj -c Release
dotnet build .\Server\LightweightQuestCheckmarks.Server.csproj -c Release
```

[Mozilla Public License 2.0](LICENSE)
