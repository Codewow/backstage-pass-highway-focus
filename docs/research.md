# Research: how gameplay highways are laid out

Source: the decompiled C# signatures (DiffableCs) and the ISIL/assembly method bodies of the game's
assemblies. Nothing was dumped from a running game. Constants were read from the PE file's `.rdata`
at the addresses the ISIL loads them from.

## 1. Classes involved

| Class (assembly) | Role |
| --- | --- |
| `RebirthClient.Gameplay.GameplayManager` (RebirthClient.Scenes) | Spawns one `PlayerController` per band member, owns the layout. |
| `RebirthClient.Gameplay.Controllers.HighwayController : PlayerController` | Instrument player (guitar/drums/pad) with a `Highway` (field `+0x88`). Vocals use `VocalsController` and a separate image, not this path. |
| `RebirthClient.Common.Visuals.Highway.Highway` (RebirthClient.Common) | The highway MonoBehaviour. `Camera` (`HighwayCamera`, `+0x20`), `CanvasHud` (`RectTransform`, `+0x38`), `Player`. |
| `HighwayCamera` | `[RequireComponent(Camera)]`; exposes `Camera` (`+0x40`). Adds a URP mask pass in `OnBeginCameraRendering`. |
| `RebirthClient.Common.Rendering.CameraTargetTexture` | `RawImage` + one `RenderTexture` that several cameras render into (`AddCamera` sets `camera.targetTexture`). `ClearRenderTexture()` is public. |
| `RebirthClient.Common.Players.LocalPlayer` / `NetworkPlayer` (both `: Player`) | Local (this PC) vs remote (online) band members. |

Relevant `GameplayManager` fields: `_playerContainer`, `_distanceBetweenHighways` (`+0x40`),
`_playerHudContainer` (`+0x48`), `_playerTrackImage : CameraTargetTexture` (`+0x50`),
`_vocalistTrackImage` (`+0x58`), `_canvasTransform : RectTransform` (`+0x140`),
`_playerIndexDictionary : Dictionary<int, PlayerController>` (`+0x158`),
`_highways : List<HighwayController>` (`+0x1B8`).

## 2. Rendering model: one camera per highway, one shared RenderTexture

`GameplayManager.SpawnPlayer` instantiates the controller, calls `Highway.TransferCanvasHud(_playerHudContainer)`
and `_playerTrackImage.AddCamera(highway.Camera.Camera)`. So:

* every instrument highway has **its own Camera**;
* all of them render into **one RenderTexture** (`_playerTrackImage`), shown by a `RawImage` over the venue;
* the highways sit far apart in **world space**, so each camera sees only its own highway.

## 3. The layout method: `GameplayManager.PositionTracks()` (private, no parameters)

Called every frame from `GameplayManager.Update()` (right after `ValidatePlayerState`). Decoded from the ISIL:

```
n   = _highways.Count
min = n == 1 ? 0.92 : n == 2 ? 0.88 : 0.71          // .rdata 0x1862DFA58 / 54 / 4C
W,H = Screen.width, Screen.height
for i in 0..n-1:
    hc = _highways[i]
    hc.transform.position = (i * _distanceBetweenHighways, 1000, 1000)    // world placement
    h  = min(min, (W / n) / (H * 0.835))                                   // 0x1862DFA50
    r  = Rect(i / n, 0, 1 / n, h)
    if (hc.Highway.Camera.Camera.rect != r) { camera.rect = r; dirty = true }
    if (hc.Highway.CanvasHud != null) {
        hud.anchoredPosition3D = ((i / n + 0.5 / n - 0.5) * _canvasTransform.sizeDelta.x, 0, 0)
        hud.localScale         = Vector3.one * h
    }
if (dirty) _playerTrackImage.ClearRenderTexture()
```

So the layout is just **camera viewport rects** (equal-width columns, bottom-aligned) plus a matching
position/scale for each per-player HUD RectTransform. Examples (16:9): 1 player `(0,0,1,0.92)`;
2 players `(0,0,.5,.88)`, `(.5,0,.5,.88)`; 4 players `(i/4, 0, .25, ~.53)`.

### Why hooking it is render-only

`PositionTracks` touches only `Transform.position` of the controllers (world placement; left alone),
`Camera.rect`, the HUD `RectTransform` and a texture clear. No timing, hit window, scroll speed, score,
input or network state is read or written. The mod:

* **Prefix** – puts back the rect the game computed last frame, so the game's "rect changed" check does not
  fire every frame (which would clear the texture each frame);
* **Postfix** – remembers the game's rect `G` (after the method `camera.rect == G` always holds), then sets
  its own viewport rect and, if enabled, HUD position/scale. With "Default" nothing is overridden and the
  game's own values are restored exactly.

No other game code sets a camera rect (only `GameplayManager` among game assemblies calls `Camera.set_rect`),
and no game code overrides camera projection matrices.

## 4. Enlarging past the screen edge (crop)

A one-player highway already spans the full width (`w = 1`). Unity clamps a viewport rect to the target and
derives the aspect from the clamped rect, which would squash the image. To make a highway bigger than its
column, the mod sets the clamped rect and a projection matrix equal to `Crop(R→V) * P(aspect of R)`, i.e. the
camera renders the sub-window `V` of an image that would fill the (partly off-screen) rect `R`.

The managed wrappers `Camera.set_projectionMatrix`, `Camera.ResetProjectionMatrix` and `Camera.ResetAspect`
are **stripped** from this build (absent from the method dump), but their icalls are registered in
`UnityPlayer.dll` (`UnityEngine.Camera::set_projectionMatrix_Injected`, `...::ResetProjectionMatrix_Injected`,
`...::ResetAspect_Injected`). Unity 6 `_Injected` icalls take the **native** object pointer
(`m_CachedPtr`, managed object `+0x10`) – confirmed from `Camera.set_rect` ISIL. If the icalls can't be
resolved, the mod falls back to keeping rects inside the screen (scale is limited instead of cropping).

Cropping only ever removes parts of the image; it can't show anything the game would not.

## 5. Local vs remote players

`HighwayController.Player` is a `Player`; `LocalPlayer` = on this PC (local controllers),
`NetworkPlayer` = remote online member (`User : SocialUser`). Local players have no stable "controller id"
exposed to the layout, so the mod numbers local players **1..4 in band order** (ascending key in
`_playerIndexDictionary`; fallback: order in `_highways`) and shows the profile name and instrument next
to each number in the overlay. Instrument comes from `PlayerController.Part.Instrument`
(`RebirthCommon.Info.Instrument`: FiveFretGuitar, FiveFretRhythm, FourLaneDrums, ProDrums, FourLanePad,
FiveLanePad, Vocals, Harmony), grouped as Guitar / Drums / Pad for optional per-instrument settings.

## 6. Per-player HUD

Each highway's score/streak/multiplier HUD (`HighwayCanvasHud` and friends under `Highway.CanvasHud`) is a
RectTransform moved by `TransferCanvasHud` into `_playerHudContainer`, inside the single gameplay canvas
(`_canvasTransform`). `PositionTracks` places it at the highway column's centre (x only, y = 0) and scales
it by the rect height. The mod reproduces that formula for its own rect when "keep HUD attached" is on:
`x = (R.x + R.w/2 - 0.5) * canvasWidth`, `y = R.y * canvasHeight`, `scale = R.h` (capped).
The y term assumes the HUD is bottom-anchored like the highways (the game never moves it vertically) –
**verify in game**. Band-wide HUD (`PlayersDisplay` top bar, star/score displays) is not per highway and
is left alone.

## 7. Existing in-game settings

There is **no** highway size/position option. `GraphicsSettingsPreset.HighwayRenderScale` /
`SettingsContainer.HighwayRenderScale` with `UseHighwayRenderScale` is a render-resolution (quality) scale
of the highway cameras, not a layout size, so nothing to reuse. Per-profile options are track speed,
lefty flip, hit window / accuracy meter display, colour shuffle.

## 8. Guardrails check

* Vocals highway (`_vocalistTrackImage`) is not touched.
* Note modifiers (`NoteModifier`) change notes, not the highway viewport; the viewport change cannot reveal
  notes (same projection content, only magnified/shrunk or cropped). Remote highways can only be shrunk
  (40–100 %).
* Not hooked: networking, input, `Highway` timing (`UpdateToTime`, hit windows, track speed), scoring.
* Hooked method has no parameters and returns void (no generic-struct signatures, no `__args`).

## 9. Multi-display feasibility (assessment only, not in v1)

**(1) Cameras.** Yes – each highway has its own `Camera`, but today all of them render into one
RenderTexture (`_playerTrackImage`). Routing a highway to another monitor means taking its camera out of
that texture (`CameraTargetTexture.RemoveCamera(cam)` sets `targetTexture = null`), then
`cam.targetDisplay = k` and `cam.rect = (0,0,1,1)`. `Camera.set_targetDisplay` exists in this build.
The camera then renders straight to display k as a URP base camera; its clear settings were authored for
compositing into a transparent texture over the venue, so on its own display it would show a black (or
undefined, if it doesn't clear colour) background – must be checked at runtime and possibly set to a solid
colour clear. The game's `PositionTracks` would still set `rect` each frame (harmless if we override in the
postfix as v1 already does) and `ClearRenderTexture` would no longer affect that camera.

**(2) HUD.** The per-player HUD is not its own canvas: it is a RectTransform under `_playerHudContainer` in
the single shared gameplay canvas. `Canvas.targetDisplay` is per canvas (Screen Space Overlay only), so each
extra display needs a new Canvas (`renderMode = ScreenSpaceOverlay`, `targetDisplay = k`, a `CanvasScaler`
matching the game's reference resolution) and the player's `CanvasHud` re-parented into it (and back on
song end – the game destroys/re-parents HUDs on player despawn). `HUDCameraOverlay` (`_canvasToUnparent`,
`_targetTexture`) suggests some HUD canvas is moved at runtime; the main canvas render mode is not visible
offline (scene data) – verify.

**(3) Venue camera / UI.** The venue/band view is the main camera (`MainCameraConfigurator` sets its layer
mask; `RebirthClient.Venues.Common.VenueCameraManager` and a Cinemachine brain drive it). Menus, the
player-track `RawImage`, the band top bar and pause menu are on display 0. Nothing else needs to move;
display 0 would keep the venue + remaining highways.

**(4) Display/Screen code.** The only game code touching it is `SettingsContainer.UseResolutionSettings`
(`Screen.SetResolution`, `Display.main.systemWidth/Height`). No game code uses `Display.displays` or
`targetDisplay`. In this build's `UnityEngine.CoreModule`, **`Display.Activate()` is stripped** (the method
dump only has `get_main`, rendering/system size, `RelativeMouseAt`, `RecreateDisplayList`), so the interop
`Display.Activate` would throw. The icall `UnityEngine.Display::ActivateDisplayImpl` is registered in
`UnityPlayer.dll`, so it can be called via `IL2CPP.ResolveICall` with the display's native pointer
(`Display.displays[k]` – the `displays` array itself is a static field, filled by `RecreateDisplayList`).
`Screen.width/height` keep reporting display 0, which is what `PositionTracks` and `CameraTargetTexture`
use – no conflict.

**(5) Sketch and risks.**
Sketch: config `DisplayForLocalPlayer[n]`; at song start, for each local highway assigned to display k>0:
activate display k once (icall), remove its camera from `_playerTrackImage`, set `targetDisplay`/full rect/
solid clear, create (or reuse) an overlay canvas for display k and move the HUD there; on song end/despawn
undo (re-add camera, re-parent HUD) before the game destroys objects.
Risks:
* `Display.Activate` is one-way – a display can't be deactivated until the game exits; activating it
  takes that monitor fullscreen (Windows multi-display only works with the main window fullscreen /
  exclusive mode; in windowed mode extra displays are unsupported).
* Performance: each extra display is another swapchain and backbuffer; each highway camera renders at the
  full resolution of its display instead of a column of a shared texture.
* Input focus: the game window on display 0 keeps focus; clicking another display's window can steal
  focus/pause on focus loss. Controllers are unaffected, but mouse UI (and this mod's IMGUI overlay) only
  works on display 0.
* The game re-parents/destroys HUD objects on despawn; a moved HUD must be returned first or it will leak.
* Unverifiable offline: clear flags of the highway cameras, URP behaviour with several base cameras on
  different displays, the game's canvas render mode. Feasible, but a separate feature (v2+).

## 10. Rows in the game's own menus (v0.2)

**Where.** `RebirthClient.Menu.SettingsMenu.SettingsMenu` (RebirthClient.Scenes) has one GameObject per tab
(`_generalSettingsTab` `+0x20`, `_audioSettingsTab`, `_graphicsSettingsTab`, ...); `ShowGeneralSettings()` etc. just
`SetActive` them. The general tab is the one players see as the gameplay settings (not verifiable offline: tab
titles live in scene/localization data). Its rows are `SettingField` subclasses (`EnumSettingField` +
`CarouselField`, `ToggleSettingField` + `ToggleField`, `FloatSettingField` + `SliderField`) bound to `Setting`
assets; `SettingFieldLocalizer.Awake` writes the setting's name into `_nameText`.
Per player: `AdvancedSettingsPanelMenu : PanelMenu` (`_showHitWindowToggle +0x40`, `_showAccuracyStatsToggle +0x48`,
`_inputCalibrationSlider +0x50`); `OnInitialize()` wires them to the player's `Profile` via runtime `UnityAction`s.

**Hooks** (postfix/prefix only, no struct or generic parameters):
* `SettingsMenu.Start` / `SettingsMenu.OnEnable` postfix: append the section after the tab's last visible row.
* `AdvancedSettingsPanelMenu.OnInitialize` postfix: add "Highway size" / "Highway position" after the calibration row.
* `TooltipText.SetTooltipKey(string)` prefix: keys starting with `backstagepass.highwayfocus.` are answered with
  `SetTooltip(key, text)` (same body as `SetTooltipKey` minus `Localize.Key`), so the rows get descriptions.

**Cloning safely.** A template row (the largest ancestor of a field holding no other navigatable) is instantiated
under an inactive holder, so no Awake/OnEnable runs. Then: every `SettingField` is destroyed (no binding to the
game's settings remains), every `UnityEventBase` field of every component (found through IL2CPP field metadata)
gets `RemoveAllListeners()` and its persistent call list cleared (`m_PersistentCalls.m_Calls`, `m_CallsDirty`), the
label is set (localizer's `_nameText`, else `LocalizeText.SetTextDirectly` + disable), and only then is the row moved
into the list and activated. Carousels use `_disableLocalization = true` (`SetValueWithoutNotify` then shows the key
text as is, ISIL-confirmed) and `SetValueKeysWithoutNotify`. Values are polled each frame (`RowSync`, edge-triggered
both ways) and written only to the mod's `FocusSettings`/JSON. `HierarchicalNavGroup.SetHierarchyDirty()` makes
keyboard/controller navigation pick the new rows up. Any exception removes all added rows and turns the
integration off for the session.

**Panel → player.** `PanelMenu.Player` = `Manager(+0x30).PlayerPanel(+0x20).Player(+0x80)` (ISIL of
`PanelMenu.get_Player`). The game's players live in `GlobalVariables.Players` (`PlayerContainer`, 4 slots, local and
online). The layout numbers local *highway* players 1..4 in band order. Mapping:
* during a song: exact – the layout remembers which `Player` object owns which local slot (`LayoutApplier.KnownSlots`);
* outside a song: estimate – rank among the occupied, local, non-vocal slots of `PlayerContainer` in slot order.
  This equals the in-song numbering if the band order follows the player-slot order (expected, not verified offline).
  If a player's instrument changes between menu and song (e.g. to vocals) the estimate can be off; the F5 panel
  always shows the exact numbering.

**Preview.** Menus show no highways, so while one of the rows is selected an IMGUI schematic is drawn (right side;
`[Menus] PreviewPosition`): an example band laid out with the game's formula (`GameLayout`) and `LayoutEngine` for the
current resolution, crop shown in red, strikeline at an *estimated* 18 % of the highway height. The Advanced panel
shows it only outside a song; during a song the real highway moves live.

## 11. "Highway" in the pause menu (v0.3)

**How the game builds player panels.** `PanelMenuManager` (one per player panel) keeps a stack of `MenuInfo`.
`PushMenu(...)` saves the current panel's `SelectedElement`, pushes, and `RefreshMenu()` → `MakeMenu(info)` runs
synchronously: the current panel object is destroyed and the new one is instantiated under `_menuContent (+0x38)`.
* prefab path (`PushMenu(PanelMenu prefab, Action<PanelMenu> onInitialize)`): `Instantiate(prefab)`, then
  `onInitialize(panel)`, then `PanelMenu.Initialize(manager, savedSelection)`;
* custom path (`PushMenu(string nameKey, bool allowPoppingWithBack, bool hideNavBar, IReadOnlyList<CustomPanelMenuEntry>)`,
  used by the game itself with a `List<CustomPanelMenuEntry>`): `Instantiate(_customPanelMenuPrefab +0xB8)`, sets
  `MenuLocalizationKey`/`AllowPoppingWithBack`/`HideNavigationBar` on the instance, `Initialize`, then for each entry
  `Instantiate(_optionPrefab +0xC0, panel.transform)` + `PanelOptionConfigurator.Initialize(entry)`.
* header: `_headerText (+0x70)` = `Localize.KeyTemplate(panel.MenuLocalizationKey, ("profile", player name))`, header
  object shown only if the text is not empty.
* Back: `HandleMenuAction` pops when the navigation didn't consume the input and `_currentMenu.AllowPoppingWithBack`.
  Popping rebuilds the previous panel from its `MenuInfo` (a new instance; `OnInitialize` runs again) and restores the
  saved selection.

`PanelMenu.Initialize`: sets `Manager`, `NavGroup = GetComponent<NavGroup>()`, calls `OnInitialize()`, selects element 0,
`OnRefresh()`, then `NavGroup.SelectElement(savedSelection)`. A postfix on a panel's `OnInitialize` therefore runs
before the saved selection is restored.

`PanelOptionConfigurator.Initialize(text, showArrow, onSubmit, onSelected)`: disables `_localizeText (+0x28)`, sets
`_text (+0x30)` directly (the text is used as is), `_arrow (+0x38).SetActive(showArrow)`,
`_buttonNavigatable.AddOnSubmitListener(onSubmit)`.

**Pause panel.** `PausePanelMenu.OnInitialize` only calls the base and finds the `GameplayManager` (`+0x48`); its
options are authored in the prefab (`ButtonNavigatable._onSubmit` persistent calls to `RestartSong`,
`ExitToMusicLibrary`, `QuitTour`, ...). Its own sub-panel (confirmation) is pushed with `PanelMenu.PushMenu(prefab, onInit)`
from a button callback, so pushing from a pause option is the game's own pattern.

**What the mod does.**
* postfix `PausePanelMenu.OnInitialize`: if the panel's `Player` owns a local highway in this song
  (`LayoutApplier.KnownSlots`, exact), copy one of the pause options (the one with a `PanelOptionConfigurator`, else
  the manager's `_optionPrefab`) under the inactive clone holder, empty all its UnityEvents, `Initialize("Highway",
  showArrow: true, onSubmit)` and insert it: after the last page-opening option (`PushMenu`/`PushHudPage`) that comes
  before the first leaving option (`ExitToMusicLibrary`, `QuitTour`, `LeaveParty`, practice/quickplay switch), else
  right before the first leaving option, else after Restart, else last (`PauseMenuModel.InsertIndex`, from the
  options' persistent method names, so it is language independent). Vocals and online players get no option.
* on submit: `manager.PushMenu(pauseHeaderKey, allowPoppingWithBack: true, hideNavBar: false, empty List)`; into the
  new panel (`_currentMenu`) go slider rows copied from a player panel's slider (`AdvancedSettingsPanelMenu
  ._inputCalibrationSlider`, found with `Resources.FindObjectsOfTypeAll`; else any `SliderField` inside a `PanelMenu`),
  stripped like the settings rows (§10), and a "Reset this player" option from `_optionPrefab`. The header text is
  replaced with "Highway". Choice rows (Layout, Online placement) are sliders over the choice index; every row's
  value text is written by the mod after the game's update (`LateUpdate`).
* the rows only write `FocusSettings` (saved ~1 s later) through `RowSync`, like the other menu rows.

**Layout while paused.** `GameplayManager.Update` calls `ValidatePlayerState()` then `PositionTracks()` every frame,
gated only by a non-null field (`+0x228`) and a non-empty list (`+0x1B0`), not by `Paused`; `Update` runs while
paused (time scale doesn't stop it), so changes show live behind the pause menu. As a guard, if the layout hook has
not run for 0.25 s when a value changes, the mod calls `PositionTracks()` once (render-only, §3).

**Online.** Nothing here touches the session: pushing/popping a player panel is local UI; the pause menu itself
decides whether the song pauses.
