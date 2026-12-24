# Remote, Camera, Action, and Traffic Control Prototype

Built with Claude Code.

A Space Engineers 2 prototype plugin with four new small blocks (0.25 m, 1x1x1): look through cameras, fly ships by
remote control, set things off by radio, and have ships docked for you.

## Before you run it

This is a prototype plugin, not part of the game. A plugin is code that runs inside Space
Engineers 2 with the same access to your PC as any program you start, and it is not signed or
checked by anyone. Only run it if you trust the person who gave you this zip, and back up any
save you care about first.

**Worlds that have these blocks need the plugin.** If you load such a world without it, the game leaves the blocks out,
and saving then loses them for good.

## Try it

1. Unzip anywhere (keep the `Content` folder next to the DLL).
2. Double-click `launch.cmd`. It finds Space Engineers 2 through Steam and starts it with the plugin.
   If it can't find Steam, run `.\find-game.ps1 -SteamDir "<folder containing steam.exe>"` once in PowerShell.
3. Load a world. The blocks are in the build menu under Automation > Controllers.

Prefer starting from Steam? Add this to the game's Launch Options instead:
`-plugins:"C:\full\path\to\SE2RemoteCameraActionTraffic.dll"`

## What it does

- **Camera** - put it on a cockpit's toolbar and choose "View through camera". You keep flying while you look. Escape
  goes back to the cockpit view; the mouse wheel zooms.
- **Remote Control** - put it on a ship with an antenna. Sit in a cockpit or at a control station of another ship with an
  antenna, open the terminal, and pick the ship on the "Remote Control" page. Your stick, boost, dampener, light and
  parking keys then go to that ship. The arrow on the block is forward, its green mark is up. Your view stays where it
  is. To fly by that ship's camera, use "Control through ..." on the page, or press Numpad + while flying. Leaving the seat or losing the antenna link releases it.
- **Action Relay** - choose a radio channel, 1 to 256. It has two lists of actions, "When signal received" and "When
  signal ends". From any toolbar it can send a signal once (one second), send continuously, or change channel. It reaches
  relays on the same ship, and on others by antenna. It doesn't react to its own signal.
- **Traffic Control** - choose a channel. When a ship with an Action Relay on that channel, a Remote Control block and a
  connector signals, it is flown to the nearest free connector on the Traffic Control's grid and docked. If the ship is
  docked or parked elsewhere, it lets go first.

Settings are saved with the world, in the blocks themselves, and are copied with them.

| Block | Needed | Optional | Power |
|---|---|---|---|
| Camera | 3 electronic parts, 1 glass, 1 wire, 2 construction components | 1 steel plate | 0.05 kW |
| Remote Control | 6 electronic parts, 1 motor, 2 wire, 3 construction components | 1 steel plate | 0.1 kW |
| Action Relay | 4 electronic parts, 3 wire, 2 construction components | 1 steel plate | 0.05 kW |
| Traffic Control | 8 electronic parts, 1 power cell, 3 wire, 4 construction components | 1 steel plate | 0.2 kW |

## Keys

- **Numpad +** - look through a camera (of the ship you fly remotely, or your own), then the next, then back to the cockpit view - `nextCamera`
- **Numpad 0** - release remote control, or take over from traffic control - `release`
- **Escape** - leave the camera view

To rebind, create `keys.json` next to `SE2RemoteCameraActionTraffic.dll`, e.g. `{"nextCamera": "Keyboard::F6"}`.

## Known limits

- Prototype: single player only.
- Traffic control needs thrusters in all six directions on the ship, and a station (or ship) that isn't moving. It was made
  for space; near a planet's ground keep an eye on it.
- Remote control and docking stop when a world is loaded; the ship is left with its controls released.
- With the SE2Joystick plugin: turning the stick while traffic control docks the ship you sit in can disturb the docking.
- While you look through a camera or fly by remote control, the cockpit steers in its "angular" mode, not by aiming at a point.
- A camera very far away may show asteroids missing: the game loads those around you, not around the camera.
- Built against Space Engineers 2 4.1.1.97 (Steam). A game update can break it.

## Logs

- Plugin: `%APPDATA%\SpaceEngineers2\RemoteCameraActionTraffic\`
- Game: `%APPDATA%\SpaceEngineers2\Temp\Logs\` (search for "Plugin NOT loaded" if nothing happens)

## Third-party

Uses [Harmony](https://github.com/pardeike/Harmony) (`0Harmony.dll`), MIT licence - see
`0Harmony-LICENSE.txt`.

## Build from source

`run-game.ps1` builds, deploys a copy to `bin\Deploy` and launches the game. `launch.cmd` launches the last build.
`package.ps1` makes the shareable zip in `dist\`. `Art\` holds the Blender script and the converter for the models.
