# Change log

What changed with each commit, newest first. Changes that are not in a commit yet are under "Not committed yet".
A commit can't contain its own id, so the newest entry gets its id with the next update of this file.

## Not committed yet

- Fixed a possible crash report when quitting the game, caused by traffic control reading an asteroid's voxels in the
  background after the game had unloaded them (`Game/Asteroids.cs`, `Game/ShipProbe.cs`):
  - An asteroid is now kept loaded while it is being measured. If the game wants to unload it, measuring stops, and it is
    measured again the next time it is loaded.
  - The look-ahead during a docking flight skips asteroids that have been unloaded.
- Added this change log.

## 2026-12-24 - Added Claude code note. (`7a46d7a`)

- README: added that the plugin was made with Claude Code.

## 2026-12-24 - Add project files. (`74443f3`)

First version of the plugin. It already has the fixes from the first test in the game.

- Four new small blocks (0.25 m, 1x1x1) with their own models (including damaged ones), icons and recipes:
  - **Camera**: view through it from a cockpit's toolbar and keep flying. Escape goes back to the cockpit, the mouse wheel
    zooms.
  - **Remote Control**: fly a ship from the cockpit or control station of another one, when both have an antenna. The
    arrow on the block is forward, the green mark is up.
  - **Action Relay**: sends and hears signals on radio channels 1 to 256. It has actions for when a signal is received and
    when it ends. From a toolbar it can send once (one second), send continuously, or change channel.
  - **Traffic Control**: docks a ship that signals on its channel at the nearest free connector.
- New "Remote Control" page in the terminal, with the ships that can be flown. Each has "Control", and "Control through ..."
  for each of its cameras.
- Keys: Numpad + for the next camera, Numpad 0 to release remote control or take over from traffic control. They can be
  changed in `keys.json`.
- The blocks' settings are saved and loaded with the world, and copied with the blocks.
- Status overlay in the upper right corner.
- Works together with the SE2Joystick plugin, except for the limit named in the README.
- Fixed after the first test in the game:
  - It wasn't clear how to fly by the other ship's camera. That is what the "Control through ..." buttons are for; choosing
    a camera now also closes the terminal, which hid the view.
  - The back of the Remote Control block can now be attached to a grid too, so it can go on the front of a ship.
  - The status overlay covered part of the Remote Control page, so it moved to the upper right corner.
- `launch.cmd` to start the game with the plugin, and scripts to build, deploy and package it.
- The Blender scripts and the converter that make the models and block definitions, in `Art\`.
- README.

## 2026-12-24 - Add .gitattributes. (`952c693`)

- Set up the repository.
