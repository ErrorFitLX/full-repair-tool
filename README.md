# Full Repair Tool

SPT 4.1.6 mod: one-key full repair for stash items with an in-process UI reload.

Select a repairable item and press **F8**: the server restores the item and all of
its armor sub-parts to template max durability, consumes the matching repair kit and
saves the profile. Press **F9** to reload the profile in-process so the new values are
visible immediately - no game restart, no Launcher restart.

## Features

- F8 full repair: weapons, melee weapons, body armor, armored rigs, helmets, plates,
  face covers, helmet attachments (mandibles / appliques), flare guns, illumination sticks.
- F9 in-process profile reload (`TarkovApplication.RecreateCurrentBackend`) - the game
  briefly returns to the title screen and comes back with fresh data.
- Repair kit cost: weapon repair kit for weapons / melee / flares, armor repair kit for
  protective gear; cost = repaired durability points (template based) x a configurable
  ratio (10-200%).
- Feedback: the game's repair-complete sound, a localized notification with the item
  name, and a temporary green dot on the item icon (cleared after the F9 refresh).
- No fake repairs: items without durability (containers, medkits, weapon mods, cosmetic
  masks/caps) are rejected with a clear message.
- Localization: notifications follow the game language (Chinese / English).
- UI Fixes compatibility: use F9 together with UI Fixes without stale weapon presets
  breaking the preset screen. Vanilla behavior is unchanged without UI Fixes.

## Repository layout

```
src/Server   - SPT server mod (FullRepairTool.dll): /fullrepair route, repair, kit cost
src/Client   - BepInEx client plugin: F8, repair sound, notification, repair mark
src/UiCore   - FullRepairUiCore BepInEx plugin: F9 in-process profile reload
```

## Build

Requirements: the .NET SDK (server targets net10.0, clients target netstandard2.1) and
an SPT 4.1.6 installation. The projects reference game assemblies through `<HintPath>`
entries pointing at `E:\SPT`; update them for your own install path, then:

```bash
dotnet build src/Server -c Release
dotnet build src/Client -c Release
dotnet build src/UiCore -c Release
```

Outputs:

- `src/Server/bin/Release/net10.0/FullRepairTool.dll`
- `src/Client/bin/Release/netstandard2.1/FullRepairTool.Client.dll`
- `src/UiCore/bin/Release/netstandard2.1/FullRepairUiCore.dll`

## Installation

Copy the built DLLs into your SPT installation:

- `SPT_Runtime/user/mods/FullRepairTool/FullRepairTool.dll`
- `BepInEx/plugins/FullRepairTool.Client.dll`
- `BepInEx/plugins/FullRepairUiCore.dll`

## Usage

- **F8** - repair the selected item.
- **F9** - reload the profile / UI in-process.
- **F10** - legacy fallback: refresh only the selected item's info window.

BepInEx config (F12 menu): `Feedback/PlayRepairSound`, `Feedback/ShowRepairNotification`,
`Feedback/ShowRepairMark`, `Cost/CostRatioPercent` (10-200).

## Compatibility

- SPT 4.1.6
- FullRepairTool.Client 1.2.5
- FullRepairUiCore 1.2.5
- Server mod 1.2.5
- UI Fixes 6.0.4 compatibility

## Notes

- F8 and F9 are independent: if the UI core fails, F8 data repair still works.
- F9 recreates the backend with the launch token, so no login prompt appears.
- Press F9 shortly after the last F8; it waits ~0.75 s and flushes pending inventory
  operations to keep the latest stash layout.
- If F9 ever hangs, close the game and remove `BepInEx/plugins/FullRepairUiCore.dll`;
  F8 keeps working.

## Changelog

### 1.2.5

- Compatibility with the UI Fixes mod. If UI Fixes is installed, opening the weapon
  presets screen after using the F9 refresh could show an error, an empty list, or
  freeze. The preset screen now filters stale entries safely and refreshes when the
  stock-presets setting changes. Vanilla behavior is unaffected without UI Fixes.

### 1.2.4

- Fixed: after F9 the unread counters on the bottom task bar (Messages / Handbook
  badges) were empty until the next game restart. The counters are now recalculated
  after the in-process reload and kept in sync with the dialogue counters.
- Mod compatibility has been tested.
- F8 is now refused while in a raid: the mod only works in the stash/hideout menus.

### 1.2.3

- First public release.

## License

MIT
