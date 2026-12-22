# Room budget tool

`-budget` reports what each room costs the DS's 3D engine: polygons, vertices, the busiest node, and texture and
palette memory. It reads your own extracted game files and changes nothing.

The custom adventure's rooms are held to the DS hardware ceiling. The vanilla numbers are the reference for how dense
the original rooms are.

## The ceiling

| Limit | Value | Source |
| --- | --- | --- |
| Vertices per frame | 6,144 | [BlocksDS, 3D graphics](https://blocksds.skylyrac.net/tutorial/intermediate/3d_graphics/) |
| Polygons per frame | 2,048 triangles or 1,536 quads | BlocksDS |
| Texture memory | 512 KiB (VRAM banks A to D, 128 KiB each) | BlocksDS |

Past the vertex or polygon limit the hardware drops what is sent.

## Running it (Windows)

The tool reads the files the Second Hunt app already extracted from your ROM. It looks for that extraction's
`paths.txt` in `src\MphRead\bin\Debug\net9.0`. The paths in it are full paths, so a copy works.

1. Install the [.NET 9 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/9.0) (x64). The projects target
   `net9.0`.
2. Get this repository's source into its own folder, not the folder you unzipped the game into: `git clone`, or
   **Code > Download ZIP** on GitHub.
3. Build once, from the source folder: `dotnet build src\MphRead.Tools\MphRead.Tools.csproj`
4. Copy the game's `paths.txt` next to the build. Where it is depends on the data folder you picked on first launch
   (SECOND HUNT SETTINGS > APP > FILES > DATA FOLDER shows it):
   - APPDATA: `copy "%LOCALAPPDATA%\Second Hunt\game\paths.txt" src\MphRead\bin\Debug\net9.0\`
   - PORTABLE: `copy "<game folder>\data\game\paths.txt" src\MphRead\bin\Debug\net9.0\`
5. Run the commands below.

```
dotnet build src\MphRead.Tools\MphRead.Tools.csproj
cd src\MphRead.Tools\bin\Debug\net9.0
MphRead.Tools.exe -budget                      every room
MphRead.Tools.exe -budget "Alinos Gateway"     one room and its ten busiest nodes (room or in-game name)
MphRead.Tools.exe -budget csv budget.csv       every room as a CSV file for Excel
MphRead.Tools.exe -budget import room.glb      a room made in Blender, built the way the map maker builds it
MphRead.Tools.exe -budgettest                  checks the counter itself; needs no game files
```

## Checking a room you made

`-budget import <file>` reads a glTF, GLB, OBJ or Collada file, builds it with the map maker's own compiler and counts
the result. Add `project=<new file>.shproj` to also save it as a map maker project, and `out=<folder>` to choose where
the built room goes.

- The map maker joins two triangles into one quad where they share an edge, are flat and convex, and have the same
  colours and picture position at that edge. The picture doesn't change. An original room's quads mostly survive Blender
  this way, but bent walls and uneven vertex colours stay triangles, so also compare a wrecked room with its original
  exported and imported the same way.
- Neighbouring polygons with matching corners go into strips, which send the corners they share once. The DS keeps 6,144
  corners a frame as well as 2,048 polygons, so both numbers matter.
- The map maker's "Auto room portals" setting splits a room at anything it takes for a doorway, and is on in a new
  project. Gaps in rubble can fool it, and each cut adds polygons: the wrecked Meditation Room went from 1,308 to
  2,856. Add `portals=off` to build, count and save the room with the setting off. The whole room then draws at once,
  so it has to stay under 2,048 polygons by itself.
- To split a big room only at its real doorways, put a box or an Empty named `room_portal` (`room_portal_2`, ...) in each
  one, as wide and high as the opening and thin along the way through, and use `portals=off`. The opening must be closed
  all round: a portal the rooms join around is left out, with a note.
- Textures count only what the room draws. A compiled map also holds the map maker's whole texture library.
- A picture of your own is kept (up to 256 x 256). A picture that is still close to one of the game's textures is
  replaced by the game's own, so a light edit does not show. The `picture:` lines say which ones that happened to.
- The map maker's PUBLISH refuses a map whose imports reproduce a fifth or more of a game room (`MapGuard.cs`).

## Reading the numbers

- **polys**: triangles plus quads. Each counts as one polygon.
- **vtxSent**: vertices the display lists send. Strips send shared vertices once.
- **vtxMax**: three per triangle and four per quad, which matches the BlocksDS figures (2,048 x 3 = 1,536 x 4 =
  6,144). The real per-frame cost sits between `vtxSent` and `vtxMax`.
- **busiest node**: the room node with the most polygons. The game draws a room node by node, and only the nodes the
  camera can see through the room's portals.
- **texKiB / palKiB**: texture and palette bytes in the room model's first recolor.
- **flag**: marks a whole room over the ceiling. A whole room can be over and still play fine, because one frame
  draws only part of it. Players, enemies, effects and the HUD also add their own polygons on top of the room.

The counter is `MphRecomp.Core/Render/DsBudget.cs`. It reads display lists the same way `DsDisplayList.Decode` does.
