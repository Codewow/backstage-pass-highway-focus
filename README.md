# Backstage Pass Highway Focus

A BepInEx mod that resizes and moves note highways on your own screen. Make your own highway bigger and shrink
online band members' highways. It is visual only: it changes where highways are drawn, never what notes they show.

## Screenshots

![Highway Focus settings with the layout preview](docs/screenshots/highway-focus-settings.png)
*The Highway Focus rows in Settings, with a live preview of the layout.*

## Where the options are

- **Settings > General > Highway Focus:** layout, online players' highway size and placement, and whether their HUD
  follows the highway. A preview shows the layout while one of these rows is selected.
- **Each player's Advanced settings panel.**
- **Each player's pause menu > Highway:** size and position of that player's highway, live.
- **F5 during a song:** the adjustment overlay.

## Install

Install it with the Backstage Pass Mod Manager (Mods page, F10 > Install mod...) from the release zip.

## Settings

`BepInEx/config/local.backstagepass.highwayfocus.cfg`:

| Section | Key | Default | |
| --- | --- | --- | --- |
| General | Enabled | true | Turn the mod off. |
| General | Hotkey | F5 | Toggles the overlay during a song. |
| UI | Scale | 0 | Overlay scale; 0 = automatic. |
| UI | ShowPreviewFrames | true | Outline each highway's area while the overlay is open. |
| Menus | Enabled | true | Add rows to Settings and each player's Advanced settings. |
| Menus | PauseMenuOption | true | Add "Highway" to each player's pause menu. |
| Menus | ShowPreview | true | Show the layout preview in menus. |
| Menus | PreviewPosition | Auto | Where the menu preview is drawn. |

## Build

Copy `local.props.example` to `local.props`, set `GameDir` to the game folder (with BepInEx installed and the game
launched once), then `dotnet build -c Release`.

## License

MIT. See [LICENSE](LICENSE).
