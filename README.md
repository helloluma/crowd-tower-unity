# Crowd Tower

![Crowd Tower: a tall tower in a city, every floor and the plaza below it full of people](crowd-tower.webp)

A high-rise full of people, running in your browser. About 6,000 people walk its floors, shop, eat, talk, queue for the lifts and ride them, and nobody walks through anybody.

Drag to go round the tower. Right-drag or use the arrow keys to slide the view. Scroll, or press plus and minus, to move in and out. Click a person and they wave. Press R to go back to the opening view.

## Open it

Double-click `start.command`. It serves the built page at http://127.0.0.1:4175/. `wall.command` opens the same page full screen, as a picture for a wall.

## Build it

Needs Unity 6000.3.30f1 with Web Build Support, and Blender for the people.

1. `tools/fetch_people.sh` fetches the Microsoft Rocketbox avatars into `source-assets/` (about 3.5 GB).
2. `tools/bake_people.py`, run by Blender, turns them into the 87 bodies the tower uses.
3. `tools/dump_world.mjs` copies the tower, the city and the lift cabin out of the three.js version of Crowd Tower while that page is running. It needs `playwright-core`.
4. `./build.command` builds the page into `Build/web`.

The fetched avatars, the baked files and the built page are not in this repository. The steps above remake them.

## Check it

`tools/sim_check/run.sh 10` runs the walking rules by themselves for ten simulated minutes. It needs no build.

## Credits

The people are Microsoft Rocketbox avatars, MIT licence: `Assets/Resources/People/LICENSE-Rocketbox.md`.
