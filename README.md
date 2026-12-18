# FullRepairTool (Full Repair Tool)

A one-click repair tool for stash items in SPT 4.1.6.

## Usage

- Select an item and press F8: restore it to full durability and consume the matching repair kit.
- Press F9: refresh the game UI so the repaired durability shows immediately, with no game restart.
- F10: legacy fallback refresh key.

Only available in the stash/hideout, not in a raid.
All three keys can be changed in the F12 settings menu.

## Installation

Close the game, copy the BepInEx and SPT_Runtime folders from the archive into your SPT game root folder, overwrite any existing files, then start the server and the game as usual.

## Compatibility

- SPT 4.1.6

## Notes

- Repairs consume repair kits; if a kit does not have enough resource left, you will get a failure message.
- If F9 hangs, close the game and delete `BepInEx\plugins\FullRepairUiCore.dll`; F8 will still repair items normally.

For more detailed instructions and downloads, see the Releases page.
