using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using MphRead.Formats;
using MphRead.Formats.Collision;
using MphRecomp.Arenas;
using MphRecomp.Arenas.Editor;
using MphRecomp.Render;
using OpenTK.Mathematics;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace MphRead
{
    // -budget: what each vanilla room costs the DS's 3D engine, read from the player's own extracted game files.
    // The custom adventure's rooms are held to the DS hardware ceiling (DsBudget), and these numbers are the reference
    // for how dense the original rooms are.
    //
    //   -budget                      every room: polygons, vertices, the busiest node, texture and palette KiB
    //   -budget <room name>          one room, with its ten busiest nodes
    //   -budget csv <file>           every room, written as CSV (opens in Excel)
    //   -budget import <mesh file> [out=<dir>] [project=<file.shproj>] [portals=off]
    //                                a room made in Blender (glTF, GLB, OBJ, Collada), built the way the map maker's PLAY
    //                                builds it and then counted; project= also saves it as a map maker project;
    //                                portals=off builds and saves it with the map maker's auto room portals off
    //   -budgettest                  checks the counter on hand-made display lists (no game files needed)
    //
    // A room's whole-model numbers are an upper bound for one frame: the game draws only the nodes the camera can see
    // through the room's portals, and players, enemies, effects and the HUD add their own polygons on top.
    internal static class BudgetTool
    {
        private sealed record RoomRow(int Id, string Name, string InGame, int Nodes, DsCost Total, string BusiestNode,
            DsCost Busiest, int TextureBytes, int PaletteBytes);

        public static void Run(string[] args)
        {
            string startDir = Environment.CurrentDirectory;     // UseDesktopExtraction moves to the game's build folder
            if (!ToolPaths.UseDesktopExtraction())
            {
                return;
            }
            if (args.Length >= 3 && args[1] == "import")
            {
                MeasureImport(args, startDir);
                return;
            }
            if (args.Length >= 3 && args[1] == "csv")
            {
                List<RoomRow> rows = MeasureAll();
                WriteCsv(rows, args[2]);
                Console.WriteLine($"Wrote {rows.Count} rooms to {Path.GetFullPath(args[2])}");
                return;
            }
            if (args.Length >= 2)
            {
                RoomDetail(args[1]);
                return;
            }
            PrintTable(MeasureAll());
        }

        // each room once: some ids lead to the same room (a CSV from the 1.1 cart listed 12 rooms twice)
        private static IEnumerable<RoomMetadata> Rooms()
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (RoomMetadata meta in RoomsById())
            {
                if (seen.Add(meta.Name))
                {
                    yield return meta;
                }
            }
        }

        private static IEnumerable<RoomMetadata> RoomsById()
        {
            for (int id = 0; id < 400; id++)
            {
                RoomMetadata? meta;
                try
                {
                    meta = Metadata.GetRoomById(id, noThrow: true);
                }
                catch (ArgumentException)
                {
                    yield break;
                }
                if (meta == null)
                {
                    if (id > 0 && Metadata.GetRoomById(id - 1, noThrow: true) == null)
                    {
                        yield break;
                    }
                    continue;
                }
                yield return meta;
            }
        }

        private static RoomRow? Measure(RoomMetadata meta)
        {
            Model model;
            try
            {
                model = Read.ReadRoomModelUncached(meta);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or ProgramException)
            {
                Console.WriteLine($"  [SKIP] {meta.Name}: {ex.Message}");
                return null;
            }
            DsCost total = DsBudget.ModelCost(model);
            string busiestName = "";
            var busiest = new DsCost();
            foreach (Node node in model.Nodes)
            {
                DsCost cost = DsBudget.NodeCost(model, node);
                if (cost.Polygons > busiest.Polygons)
                {
                    busiest = cost;
                    busiestName = node.Name;
                }
            }
            (int tex, int pal) = DsBudget.TextureMemory(model);
            return new RoomRow(meta.Id, meta.Name, meta.InGameName ?? "", model.Nodes.Count, total, busiestName, busiest, tex, pal);
        }

        private static List<RoomRow> MeasureAll()
        {
            var rows = new List<RoomRow>();
            foreach (RoomMetadata meta in Rooms())
            {
                if (Measure(meta) is RoomRow row)
                {
                    rows.Add(row);
                }
            }
            return rows;
        }

        private static string Kib(int bytes) => (bytes / 1024f).ToString("F1", CultureInfo.InvariantCulture);

        private static string Flag(DsCost cost, int textureBytes)
        {
            var flags = new List<string>();
            if (cost.Polygons > DsBudget.MaxPolygons)
            {
                flags.Add("POLYS");
            }
            if (cost.Sent > DsBudget.MaxVertices)
            {
                flags.Add("VERTS");
            }
            if (textureBytes > DsBudget.TextureVramBytes)
            {
                flags.Add("TEX");
            }
            return flags.Count == 0 ? "" : "over: " + string.Join(",", flags);
        }

        private static void PrintTable(List<RoomRow> rows)
        {
            Console.WriteLine($"DS ceiling per frame: {DsBudget.MaxPolygons} polygons, {DsBudget.MaxVertices} vertices, "
                + $"{DsBudget.TextureVramBytes / 1024} KiB of textures.");
            Console.WriteLine("Room totals are the whole model; one frame draws only what the camera sees.");
            Console.WriteLine();
            Console.WriteLine($"{"id",4} {"room",-24} {"polys",6} {"tris",6} {"quads",6} {"vtxSent",7} {"vtxMax",7} "
                + $"{"nodes",5} {"busiest node",-20} {"polys",6} {"texKiB",7} {"palKiB",6}  flag");
            foreach (RoomRow r in rows)
            {
                Console.WriteLine($"{r.Id,4} {Trim(r.Name, 24),-24} {r.Total.Polygons,6} {r.Total.Triangles,6} "
                    + $"{r.Total.Quads,6} {r.Total.Sent,7} {r.Total.Unshared,7} {r.Nodes,5} {Trim(r.BusiestNode, 20),-20} "
                    + $"{r.Busiest.Polygons,6} {Kib(r.TextureBytes),7} {Kib(r.PaletteBytes),6}  {Flag(r.Total, r.TextureBytes)}");
            }
            if (rows.Count == 0)
            {
                return;
            }
            Console.WriteLine();
            Console.WriteLine($"{rows.Count} rooms. Median polygons {Median(rows, r => r.Total.Polygons)}, "
                + $"largest {rows.Max(r => r.Total.Polygons)} ({rows.MaxBy(r => r.Total.Polygons)!.Name}). "
                + $"Median texture {Kib(Median(rows, r => r.TextureBytes))} KiB, "
                + $"largest {Kib(rows.Max(r => r.TextureBytes))} KiB ({rows.MaxBy(r => r.TextureBytes)!.Name}).");
        }

        private static void RoomDetail(string name)
        {
            RoomMetadata? meta = Rooms().FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase)
                || string.Equals(m.InGameName, name, StringComparison.OrdinalIgnoreCase));
            if (meta == null)
            {
                Console.WriteLine($"No room named '{name}'. Run -budget with no room name to list them.");
                return;
            }
            Model model = Read.ReadRoomModelUncached(meta);
            DsCost total = DsBudget.ModelCost(model);
            (int tex, int pal) = DsBudget.TextureMemory(model);
            Console.WriteLine($"{meta.Id} {meta.Name} ({meta.InGameName})");
            Console.WriteLine($"  polygons {total.Polygons} ({total.Triangles} triangles, {total.Quads} quads), "
                + $"vertices sent {total.Sent}, unshared {total.Unshared}");
            Console.WriteLine($"  textures {Kib(tex)} KiB in {model.Recolors.FirstOrDefault()?.Textures.Count ?? 0} textures, "
                + $"palettes {Kib(pal)} KiB  {Flag(total, tex)}");
            Console.WriteLine("  busiest nodes:");
            foreach ((Node node, DsCost cost) in model.Nodes.Select(n => (n, DsBudget.NodeCost(model, n)))
                .Where(p => p.Item2.Polygons > 0).OrderByDescending(p => p.Item2.Polygons).Take(10))
            {
                Console.WriteLine($"    {Trim(node.Name, 32),-32} {cost.Polygons,6} polys {cost.Sent,6} vertices sent");
            }
        }

        private static void MeasureImport(string[] args, string startDir)
        {
            string file = Path.GetFullPath(args[2], startDir);
            string Option(string name, string fallback)
                => args.FirstOrDefault(a => a.StartsWith(name + "=", StringComparison.Ordinal))?[(name.Length + 1)..] ?? fallback;
            string outDir = Path.GetFullPath(Option("out", Path.Combine(Path.GetTempPath(), "mph-budget-import")), startDir);
            string project = Option("project", "");
            string portals = Option("portals", "on");
            if (portals != "on" && portals != "off")
            {
                Console.WriteLine($"portals={portals}: use portals=on or portals=off.");
                Environment.ExitCode = 1;
                return;
            }

            var library = TextureLibrary.Load();
            MeshImport.GuardLibrary = library;
            MapDocument doc = ImportDocument(file);
            doc.AutoPortals = portals == "on";
            if (project.Length > 0)
            {
                project = Path.GetFullPath(project, startDir);
                if (File.Exists(project))
                {
                    Console.WriteLine($"{project} already exists: give project= a new name.");
                    Environment.ExitCode = 1;
                    return;
                }
                doc.Name = Path.GetFileNameWithoutExtension(project);
                Directory.CreateDirectory(Path.GetDirectoryName(project)!);
                doc.Save(project);
            }
            // what became of each picture: an edit too close to the game's own texture is drawn as the original
            foreach (string note in MeshImport.ImageNotes)
            {
                Console.WriteLine($"  picture: {note}");
            }
            if (MeshImport.ImageLine.Length > 0)
            {
                Console.WriteLine($"  {MeshImport.ImageLine}");
            }
            Model model = CompileImport(doc, library, outDir);
            DsCost total = DsBudget.ModelCost(model);
            (int tex, int pal, int textures) = DrawnTextures(model);
            Console.WriteLine($"{Path.GetFileName(file)}, built by the map maker");
            Console.WriteLine($"  polygons {total.Polygons} ({total.Triangles} triangles, {total.Quads} quads), "
                + $"vertices sent {total.Sent}, unshared {total.Unshared}");
            Console.WriteLine($"  textures drawn {Kib(tex)} KiB in {textures} textures, palettes {Kib(pal)} KiB  {Flag(total, tex)}");
            Console.WriteLine($"  room portals {MapCompiler.LastPortals.Count} (auto room portals {portals})");
            Console.WriteLine("  busiest nodes:");
            foreach ((Node node, DsCost cost) in model.Nodes.Select(n => (n, DsBudget.NodeCost(model, n)))
                .Where(p => p.Item2.Polygons > 0).OrderByDescending(p => p.Item2.Polygons).Take(10))
            {
                Console.WriteLine($"    {Trim(node.Name, 32),-32} {cost.Polygons,6} polys {cost.Sent,6} vertices sent");
            }
            if (project.Length > 0)
            {
                Console.WriteLine($"Saved the map maker project {project}");
            }
        }

        // the file's pieces and named markers ("spawn" ...) on an empty map, where the file has them
        private static MapDocument ImportDocument(string file)
        {
            var doc = new MapDocument { World = new BlockWorld() };
            foreach (MeshImport.Piece piece in MeshImport.Load(file))
            {
                MeshImport.Register(piece);
                doc.Markers.Add(new MapMarker { Kind = MapMarker.Mesh, Part = piece.Key, Room = Path.GetFileName(file) });
            }
            doc.Markers.AddRange(MeshImport.Things);
            return doc;
        }

        private static Model CompileImport(MapDocument doc, TextureLibrary? library, string outDir)
        {
            MapMarker? spawn = doc.Markers.FirstOrDefault(m => m.Kind == MapMarker.Spawn);
            Vector3 at = spawn == null ? Vector3.Zero : new Vector3(spawn.X, spawn.Y, spawn.Z);
            string room = MapCompiler.Compile(doc.World, outDir, at, spawn?.Yaw ?? 0, library, autoPortals: doc.AutoPortals,
                markers: doc.Markers);
            return Read.GetRoomModelInstance(room).Model;
        }

        // a compiled map's model holds the whole texture library, so only what its meshes draw counts
        private static (int Texture, int Palette, int Count) DrawnTextures(Model model)
        {
            Recolor recolor = model.Recolors[0];
            var materials = model.Meshes.Select(m => model.Materials[m.MaterialId]).Where(m => m.TextureId >= 0).ToList();
            var textures = materials.Select(m => m.TextureId).Distinct().ToList();
            int tex = textures.Select(id => recolor.Textures[id]).Sum(t => DsBudget.TextureBytes(t.Width, t.Height, t.Format));
            int pal = materials.Select(m => m.PaletteId).Where(id => id >= 0).Distinct().Sum(id => recolor.PaletteData[id].Count * 2);
            return (tex, pal, textures.Count);
        }

        private static void WriteCsv(List<RoomRow> rows, string path)
        {
            var sb = new StringBuilder();
            sb.AppendLine("id,room,in_game_name,polygons,triangles,quads,vertices_sent,vertices_unshared,nodes,"
                + "busiest_node,busiest_node_polygons,texture_bytes,palette_bytes");
            foreach (RoomRow r in rows)
            {
                sb.AppendLine(string.Join(",", r.Id, Csv(r.Name), Csv(r.InGame), r.Total.Polygons, r.Total.Triangles,
                    r.Total.Quads, r.Total.Sent, r.Total.Unshared, r.Nodes, Csv(r.BusiestNode), r.Busiest.Polygons,
                    r.TextureBytes, r.PaletteBytes));
            }
            File.WriteAllText(path, sb.ToString());
        }

        private static string Csv(string s) => s.Contains(',') || s.Contains('"') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

        private static string Trim(string s, int width) => s.Length <= width ? s : s[..(width - 1)] + "~";

        private static int Median(List<RoomRow> rows, Func<RoomRow, int> pick)
        {
            int[] values = rows.Select(pick).OrderBy(v => v).ToArray();
            return values[values.Length / 2];
        }

        // -budgettest: the counter on hand-made lists, so it can be checked without game files
        public static void Test()
        {
            int failed = 0;
            void Check(string name, IEnumerable<(InstructionCode, uint)> list, int tris, int quads, int sent)
            {
                DsCost c = DsBudget.Count(list);
                bool ok = c.Triangles == tris && c.Quads == quads && c.Sent == sent;
                if (!ok)
                {
                    failed++;
                }
                Console.WriteLine($"  [{(ok ? "PASS" : "FAIL")}] {name}: {c.Triangles} tris, {c.Quads} quads, {c.Sent} sent"
                    + (ok ? "" : $" (expected {tris}, {quads}, {sent})"));
            }
            static IEnumerable<(InstructionCode, uint)> Prim(uint type, int vertices, bool end = true)
            {
                yield return (InstructionCode.BEGIN_VTXS, type);
                for (int i = 0; i < vertices; i++)
                {
                    yield return (i % 2 == 0 ? InstructionCode.VTX_16 : InstructionCode.VTX_10, 0);
                }
                if (end)
                {
                    yield return (InstructionCode.END_VTXS, 0);
                }
            }

            Check("two triangles", Prim(0, 6), 2, 0, 6);
            Check("two quads", Prim(1, 8), 0, 2, 8);
            Check("triangle strip of 6 vertices", Prim(2, 6), 4, 0, 6);
            Check("quad strip of 6 vertices", Prim(3, 6), 0, 2, 6);
            Check("strip with no END_VTXS", Prim(2, 5, end: false), 3, 0, 5);
            Check("next BEGIN_VTXS closes the last", Prim(0, 3, end: false).Concat(Prim(1, 4)), 1, 1, 7);
            Check("leftover vertex draws nothing", Prim(0, 4), 1, 0, 4);
            Check("other commands are ignored", new (InstructionCode, uint)[]
            {
                (InstructionCode.BEGIN_VTXS, 0), (InstructionCode.COLOR, 0), (InstructionCode.NORMAL, 0),
                (InstructionCode.VTX_XY, 0), (InstructionCode.TEXCOORD, 0), (InstructionCode.VTX_XZ, 0),
                (InstructionCode.VTX_DIFF, 0), (InstructionCode.END_VTXS, 0)
            }, 1, 0, 3);
            Check("unshared vertices", Prim(2, 6), 4, 0, 6);
            int unshared = DsBudget.Count(Prim(2, 6).Concat(Prim(1, 4))).Unshared;
            Console.WriteLine($"  [{(unshared == 16 ? "PASS" : "FAIL")}] unshared vertices of 4 tris + 1 quad: {unshared} (expected 16)");
            if (unshared != 16)
            {
                failed++;
            }
            int texBytes = DsBudget.TextureBytes(64, 64, TextureFormat.Palette4Bit);
            Console.WriteLine($"  [{(texBytes == 2048 ? "PASS" : "FAIL")}] 64x64 16-colour texture: {texBytes} bytes (expected 2048)");
            if (texBytes != 2048)
            {
                failed++;
            }
            failed += TestImport();
            failed += TestSlivers();
            failed += TestJoined();
            failed += TestQuads();
            Console.WriteLine(failed == 0 ? "All budget checks passed." : $"{failed} budget check(s) failed.");
            Environment.ExitCode = failed == 0 ? 0 : 1;
        }

        // a made-up room through the map maker: a floor of two triangles with its own 16 x 16 picture, a wall of two without
        // one, and a "spawn" marker shape. Stands in for the game's textures, so it needs no game files
        private static int TestImport()
        {
            string dir = Path.Combine(Path.GetTempPath(), "mph-budgettest");
            Directory.CreateDirectory(dir);
            using (var picture = new Image<Rgba32>(16, 16))
            {
                for (int i = 0; i < 256; i++)
                {
                    picture[i % 16, i / 16] = i % 2 == 0 ? new Rgba32(200, 40, 40) : new Rgba32(30, 30, 60);
                }
                picture.SaveAsPng(Path.Combine(dir, "floor.png"));
            }
            File.WriteAllText(Path.Combine(dir, "room.mtl"), "newmtl floor\nmap_Kd floor.png\nnewmtl wall\n");
            string file = Path.Combine(dir, "room.obj");
            File.WriteAllLines(file, new[]
            {
                "mtllib room.mtl",
                "v 0 0 0", "v 0 0 8", "v 8 0 8", "v 8 0 0", "v 0 4 0", "v 8 4 0", "v 4 1 4", "v 4 1 5", "v 5 1 4",
                "vt 0 0", "vt 0 1", "vt 1 1", "vt 1 0",
                "o floor", "usemtl floor", "f 1/1 2/2 3/3", "f 1/1 3/3 4/4",
                "o back", "usemtl floor", "f 1/1 4/2 6/3", "f 1/1 6/3 5/4",
                "o spawn", "usemtl wall", "f 7 8 9"
            });
            // two closed rooms joined by a doorway, which auto room portals split and portals=off leaves whole
            string doorway = Path.Combine(dir, "doorway.obj");
            File.WriteAllLines(doorway, DoorwayRooms());
            _ = Paths.AllPaths;     // no game files: empty paths, so reading the compiled room does not throw
            MeshImport.GameTextures.Source = () => Array.Empty<(string, int, int, byte[])>();
            MeshImport.GameTextures.Reset();
            MapDocument doc = ImportDocument(file);
            Model model = CompileImport(doc, null, Path.Combine(dir, "room"));
            int read = MeshImport.ImagesRead, missing = MeshImport.ImagesMissing;
            MapDocument split = ImportDocument(doorway);
            CompileImport(split, null, Path.Combine(dir, "split"));
            int portalsOn = MapCompiler.LastPortals.Count;
            split.AutoPortals = false;
            CompileImport(split, null, Path.Combine(dir, "whole"));
            int portalsOff = MapCompiler.LastPortals.Count;
            // the same rooms with the doorway marked in Blender: a box named "room_portal"
            string marked = Path.Combine(dir, "marked.obj");
            File.WriteAllLines(marked, DoorwayRooms(portal: true));
            MapDocument placed = ImportDocument(marked);
            placed.AutoPortals = false;
            CompileImport(placed, null, Path.Combine(dir, "marked"));
            int portalsPlaced = MapCompiler.LastPortals.Count;
            MeshImport.GameTextures.Source = null;
            MeshImport.GameTextures.Reset();

            DsCost cost = DsBudget.ModelCost(model);
            int spawns = doc.Markers.Count(m => m.Kind == MapMarker.Spawn);
            bool pictured = read == 1 && missing == 0;
            bool ok = cost.Polygons == 2 && cost.Quads == 2 && spawns == 1 && pictured;
            Console.WriteLine($"  [{(ok ? "PASS" : "FAIL")}] imported room: {cost.Polygons} polygons, {spawns} spawn, "
                + $"{read} pictures" + (ok ? "" : " (expected 2 quads, 1, 1)"));
            // the floor's 16 x 16 picture has two colours; a compiled map may also draw a plain texture on the wall
            (int tex, _, int count) = DrawnTextures(model);
            bool texOk = count >= 1 && tex >= DsBudget.TextureBytes(16, 16, TextureFormat.Palette4Bit);
            Console.WriteLine($"  [{(texOk ? "PASS" : "FAIL")}] imported room's textures: {tex} bytes in {count}");
            bool portalsOk = portalsOn > 0 && portalsOff == 0 && portalsPlaced == 1;
            Console.WriteLine($"  [{(portalsOk ? "PASS" : "FAIL")}] doorway: {portalsOn} room portals, {portalsOff} with portals=off, "
                + $"{portalsPlaced} from a room_portal box" + (portalsOk ? "" : " (expected some, 0, 1)"));
            return (ok ? 0 : 1) + (texOk ? 0 : 1) + (portalsOk ? 0 : 1);
        }

        // hair-thin triangles in an imported room: a floor cut by a 4 mm strip, with a thin one hanging over it (3 long, 0.0002
        // wide) and a 1 cm one beside that. All are drawn; the game's own sphere sweep must land on the floor over the strip
        // and pass the hanging one, also beyond its end, but still stop at the 1 cm one
        private static int TestSlivers()
        {
            string dir = Path.Combine(Path.GetTempPath(), "mph-budgettest");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "slivers.obj");
            File.WriteAllLines(file, new[]
            {
                "v 0 0 0", "v 0 0 8", "v 3.998 0 8", "v 3.998 0 0", "v 4.002 0 0", "v 4.002 0 8", "v 8 0 8", "v 8 0 0",
                "v 1 2 2", "v 4 2 2", "v 2 2 2.0002", "v 1 2 6", "v 4 2 6", "v 2 2 6.01",
                "o floor", "f 1 2 3", "f 1 3 4", "f 5 6 7", "f 5 7 8",
                "o strip", "f 4 3 6", "f 4 6 5",
                "o thin", "f 9 11 10",
                "o narrow", "f 12 14 13"
            });
            MeshImport.GameTextures.Source = () => Array.Empty<(string, int, int, byte[])>();
            MeshImport.GameTextures.Reset();
            MapDocument doc = ImportDocument(file);
            MapCompiler.Baked baked = MapCompiler.Bake(doc.World, null, doc.Markers, null);
            string room = MapCompiler.Compile(doc.World, Path.Combine(dir, "slivers"), new Vector3(6, 0, 4), 0, null, autoPortals: false,
                markers: doc.Markers);
            MeshImport.GameTextures.Source = null;
            MeshImport.GameTextures.Reset();
            CollisionInstance collision = Formats.Collision.Collision.GetCollision(Metadata.GetRoomByName(room).Item1!);
            var candidates = ((MphCollisionInfo)collision.Info).Entries.Where(e => e.DataCount > 0)
                .Select(e => new CollisionCandidate(collision, e)).ToList();
            var results = new CollisionResult[8];
            // a ball of radius 0.4 dropped from above y = 2 to just over the floor, or onto it
            int Drop(float x, float z, float to) => CollisionDetection.CheckSphereBetweenPoints(candidates, new Vector3(x, 3, z),
                new Vector3(x, to, z), 0.4f, results.Length, includeOffset: false, TestFlags.Players, null!, results);
            bool counted = baked.Drawn.Count == 8 && baked.Collision.Count == 3 && baked.ExtraWalls.Count == 3;
            Console.WriteLine($"  [{(counted ? "PASS" : "FAIL")}] thin triangles: {baked.Drawn.Count} drawn, {baked.Collision.Count} collided, "
                + $"{baked.ExtraWalls.Count} kept as walls for the room portals" + (counted ? "" : " (expected 8, 3, 3)"));
            int seam = Drop(4, 4, 0.2f), over = Drop(2.5f, 2, 1), beyond = Drop(5, 2, 1), narrow = Drop(2.3f, 6.004f, 1);
            bool hits = seam > 0 && over == 0 && beyond == 0 && narrow > 0;
            Console.WriteLine($"  [{(hits ? "PASS" : "FAIL")}] thin triangles in the game's sweep: {seam} hits on the floor over the strip, "
                + $"{over} at the hanging one, {beyond} past its end, {narrow} at the 1 cm one" + (hits ? "" : " (expected some, 0, 0, some)"));
            return (counted ? 0 : 1) + (hits ? 0 : 1);
        }

        // flat mesh triangles joined into polygons: a room whose floor is cut into 450 triangles, where a hunter in the corner
        // must still be told about both walls within the 40 faces the game asks for, and shapes that must join only so far
        private static int TestJoined()
        {
            string dir = Path.Combine(Path.GetTempPath(), "mph-budgettest");
            Directory.CreateDirectory(dir);
            var lines = new List<string>();
            int count = 0;
            void Tri(params float[] p)
            {
                for (int i = 0; i < 9; i += 3)
                {
                    lines.Add(FormattableString.Invariant($"v {p[i]} {p[i + 1]} {p[i + 2]}"));
                }
                lines.Add($"f {count + 1} {count + 2} {count + 3}");
                count += 3;
            }
            void Quad(params float[] p)
            {
                Tri(p[0], p[1], p[2], p[3], p[4], p[5], p[6], p[7], p[8]);
                Tri(p[0], p[1], p[2], p[6], p[7], p[8], p[9], p[10], p[11]);
            }
            MapCompiler.Baked Baked(string name, out string file)
            {
                file = Path.Combine(dir, name + ".obj");
                File.WriteAllLines(file, lines);
                lines.Clear();
                count = 0;
                MapDocument doc = ImportDocument(file);
                return MapCompiler.Bake(doc.World, null, doc.Markers, null);
            }
            static double Area(IEnumerable<Vector3> points)
            {
                Vector3[] p = points.ToArray();
                Vector3 sum = Vector3.Zero;
                for (int i = 1; i + 1 < p.Length; i++) sum += Vector3.Cross(p[i] - p[0], p[i + 1] - p[0]);
                return sum.Length / 2;
            }
            int failed = 0;
            void Check(bool ok, string what)
            {
                Console.WriteLine($"  [{(ok ? "PASS" : "FAIL")}] joined collision: {what}");
                if (!ok) failed++;
            }
            MeshImport.GameTextures.Source = () => Array.Empty<(string, int, int, byte[])>();
            MeshImport.GameTextures.Reset();

            lines.Add("o room");
            for (int x = 0; x < 15; x++)
            {
                for (int z = 0; z < 15; z++)
                {
                    float x0 = x * 0.4f, x1 = (x + 1) * 0.4f, z0 = z * 0.4f, z1 = (z + 1) * 0.4f;
                    Quad(x0, 0, z0, x0, 0, z1, x1, 0, z1, x1, 0, z0);
                }
            }
            Quad(0, 0, 0, 6, 0, 0, 6, 3, 0, 0, 3, 0);
            Quad(0, 0, 0, 0, 3, 0, 0, 3, 6, 0, 0, 6);
            MapCompiler.Baked room = Baked("cut-floor", out string roomFile);
            int floor = room.Collision.Count(f => f.Plane.Y > 0.99f);
            double area = room.Collision.Where(f => f.Plane.Y > 0.99f).Sum(f => Area(f.Points));
            Check(room.Drawn.Count == 454 && floor <= 4 && room.Collision.Count == floor + 2 && Math.Abs(area - 36) < 0.01,
                $"a floor of 450 triangles is {floor} polygons over {area:0.00} square units, {room.Drawn.Count} triangles still drawn");
            // the game's own sweep, into the corner, for the 40 faces PlayerCollision asks for
            MapDocument roomDoc = ImportDocument(roomFile);
            string compiled = MapCompiler.Compile(roomDoc.World, Path.Combine(dir, "cut-floor"), new Vector3(3, 0, 3), 0, null, autoPortals: false,
                markers: roomDoc.Markers);
            CollisionInstance collision = Formats.Collision.Collision.GetCollision(Metadata.GetRoomByName(compiled).Item1!);
            var candidates = ((MphCollisionInfo)collision.Info).Entries.Where(e => e.DataCount > 0)
                .Select(e => new CollisionCandidate(collision, e)).ToList();
            var results = new CollisionResult[40];
            int hits = CollisionDetection.CheckSphereBetweenPoints(candidates, new Vector3(0.7f, 0.6f, 0.7f), new Vector3(0.4f, 0.4f, 0.4f), 0.8f,
                results.Length, includeOffset: true, TestFlags.Players, null!, results);
            bool wallX = results.Take(hits).Any(r => r.Plane.X > 0.99f), wallZ = results.Take(hits).Any(r => r.Plane.Z > 0.99f);
            Check(hits < 40 && wallX && wallZ, $"a hunter in its corner touches {hits} faces, {(wallX && wallZ ? "both walls among them" : "NOT both walls")}");

            // an L (never one convex polygon), a wall with a front and a back, a roof of two slopes, and a square whose one
            // corner is 4 mm off the plane (joined) beside one 4 cm off (not)
            lines.Add("o ell");
            Quad(0, 0, 0, 0, 0, 2, 2, 0, 2, 2, 0, 0);
            Quad(2, 0, 0, 2, 0, 2, 4, 0, 2, 4, 0, 0);
            Quad(0, 0, 2, 0, 0, 4, 2, 0, 4, 2, 0, 2);
            MapCompiler.Baked ell = Baked("ell", out _);
            lines.Add("o pane");
            Quad(0, 0, 0, 4, 0, 0, 4, 3, 0, 0, 3, 0);
            Quad(0, 0, 0, 0, 3, 0, 4, 3, 0, 4, 0, 0);
            MapCompiler.Baked pane = Baked("pane", out _);
            lines.Add("o roof");
            Quad(0, 0, 0, 0, 0, 4, 2, 0.2f, 4, 2, 0.2f, 0);
            Quad(2, 0.2f, 0, 2, 0.2f, 4, 4, 0, 4, 4, 0, 0);
            MapCompiler.Baked roof = Baked("roof", out _);
            lines.Add("o near");
            Quad(0, 0, 0, 0, 0, 2, 2, 0.004f, 2, 2, 0, 0);
            MapCompiler.Baked near = Baked("near", out _);
            lines.Add("o far");
            Quad(0, 0, 0, 0, 0, 2, 2, 0.04f, 2, 2, 0, 0);
            MapCompiler.Baked far = Baked("far", out _);
            bool sides = pane.Collision.Count == 2 && pane.Collision[0].Plane.Z * pane.Collision[1].Plane.Z < 0;
            Check(ell.Collision.Count == 2 && Math.Abs(ell.Collision.Sum(f => Area(f.Points)) - 12) < 0.01 && sides && roof.Collision.Count == 2
                && near.Collision.Count == 1 && far.Collision.Count == 2,
                $"an L is {ell.Collision.Count}, a two-sided wall {pane.Collision.Count}, a roof {roof.Collision.Count}, a square 4 mm off flat "
                + $"{near.Collision.Count}, one 4 cm off {far.Collision.Count} (expected 2, 2, 2, 1, 2)");

            // two flat pieces side by side are one polygon, unless their surfaces differ (a material's preset word)
            lines.Add("o left");
            Quad(0, 0, 0, 0, 0, 2, 2, 0, 2, 2, 0, 0);
            lines.Add("o right");
            Quad(2, 0, 0, 2, 0, 2, 4, 0, 2, 4, 0, 0);
            MapCompiler.Baked alike = Baked("alike", out _);
            lines.Add("usemtl plain");
            Quad(0, 0, 0, 0, 0, 2, 2, 0, 2, 2, 0, 0);
            lines.Add("usemtl pane (invisible)");
            Quad(2, 0, 0, 2, 0, 2, 4, 0, 2, 4, 0, 0);
            MapCompiler.Baked unlike = Baked("unlike", out _);
            Check(alike.Collision.Count == 1 && unlike.Collision.Count == 2 && unlike.Wall.Count(w => w) == 1,
                $"two flat pieces side by side are {alike.Collision.Count}, a solid and an invisible one {unlike.Collision.Count} (expected 1, 2)");

            // a hilly piece with a flat patch and a hole in it: every polygon convex, on its plane, and the same area as drawn
            lines.Add("o hills");
            var random = new Random(3);
            var heights = new float[21, 21];
            for (int x = 0; x <= 20; x++)
                for (int z = 0; z <= 20; z++) heights[x, z] = x is > 4 and < 16 && z is > 4 and < 16 ? 1 : (float)random.NextDouble() * 1.5f;
            for (int x = 0; x < 20; x++)
            {
                for (int z = 0; z < 20; z++)
                {
                    if (x is > 8 and < 11 && z is > 8 and < 11) continue;
                    Quad(x, heights[x, z], z, x, heights[x, z + 1], z + 1, x + 1, heights[x + 1, z + 1], z + 1, x + 1, heights[x + 1, z], z);
                }
            }
            MapCompiler.Baked hills = Baked("hills", out _);
            MeshImport.GameTextures.Source = null;
            MeshImport.GameTextures.Reset();
            double drawn = hills.Drawn.Sum(t => Area(new[] { t.A, t.B, t.C })), solid = hills.Collision.Sum(f => Area(f.Points));
            bool shaped = hills.Collision.All(f =>
            {
                Vector3 n = f.Plane.Xyz;
                for (int i = 0; i < f.Points.Count; i++)
                {
                    Vector3 a = f.Points[i], b = f.Points[(i + 1) % f.Points.Count], c = f.Points[(i + 2) % f.Points.Count];
                    if (Vector3.Dot(Vector3.Cross(b - a, c - b), n) <= 0 || MathF.Abs(Vector3.Dot(n, a) - f.Plane.W) > 0.007f) return false;
                }
                return f.Points.Count <= MapOptimizer.MaxCollisionPoints;
            });
            Check(shaped && Math.Abs(drawn - solid) < 0.05 && hills.Collision.Count < hills.Drawn.Count - 150,
                $"hills with a flat patch: {hills.Drawn.Count} triangles, {hills.Collision.Count} polygons, area {drawn:0.00} and {solid:0.00}"
                + (shaped ? "" : ", NOT all convex and flat"));
            return failed;
        }

        // two 12 x 12 rooms, 6 high, side by side along x; the wall between them has a doorway 2 wide and 3 high
        private static List<string> DoorwayRooms(bool portal = false)
        {
            var lines = new List<string> { "o rooms" };
            int count = 0;
            void Quad(params float[] p)
            {
                for (int i = 0; i < 12; i += 3)
                {
                    lines.Add(FormattableString.Invariant($"v {p[i]} {p[i + 1]} {p[i + 2]}"));
                }
                lines.Add($"f {count + 1} {count + 2} {count + 3}");
                lines.Add($"f {count + 1} {count + 3} {count + 4}");
                count += 4;
            }
            for (int x = 0; x <= 13; x += 13)
            {
                Quad(x, 0, 0, x, 0, 12, x + 12, 0, 12, x + 12, 0, 0);
                Quad(x, 6, 0, x + 12, 6, 0, x + 12, 6, 12, x, 6, 12);
                Quad(x, 0, 0, x + 12, 0, 0, x + 12, 6, 0, x, 6, 0);
                Quad(x, 0, 12, x, 6, 12, x + 12, 6, 12, x + 12, 0, 12);
            }
            Quad(0, 0, 0, 0, 6, 0, 0, 6, 12, 0, 0, 12);
            Quad(25, 0, 0, 25, 0, 12, 25, 6, 12, 25, 6, 0);
            // the dividing wall's two faces, around the doorway
            Quad(12, 0, 0, 12, 0, 5, 12, 6, 5, 12, 6, 0);
            Quad(12, 0, 7, 12, 0, 12, 12, 6, 12, 12, 6, 7);
            Quad(12, 3, 5, 12, 3, 7, 12, 6, 7, 12, 6, 5);
            Quad(13, 0, 0, 13, 6, 0, 13, 6, 5, 13, 0, 5);
            Quad(13, 0, 7, 13, 6, 7, 13, 6, 12, 13, 0, 12);
            Quad(13, 3, 5, 13, 6, 5, 13, 6, 7, 13, 3, 7);
            // the doorway's floor, lintel and sides
            Quad(12, 0, 5, 12, 0, 7, 13, 0, 7, 13, 0, 5);
            Quad(12, 3, 5, 13, 3, 5, 13, 3, 7, 12, 3, 7);
            Quad(12, 0, 5, 13, 0, 5, 13, 3, 5, 12, 3, 5);
            Quad(12, 0, 7, 12, 3, 7, 13, 3, 7, 13, 0, 7);
            if (portal)
            {
                lines.Add("o room_portal");
                Quad(12.4f, 0, 5, 12.4f, 0, 7, 12.6f, 3, 7, 12.6f, 3, 5);
            }
            return lines;
        }

        // joining triangles into quads and strips must not change the picture: a bumpy sheet with mixed colours, picture
        // offsets and cut directions is written both ways, and every point sampled on one must look the same on the other
        private static int TestQuads()
        {
            const int Size = 12;
            var random = new Random(1);
            var corners = new List<ArenaModelWriter.Corner>();
            void Tri(ArenaModelWriter.Corner a, ArenaModelWriter.Corner b, ArenaModelWriter.Corner c) => corners.AddRange(new[] { a, b, c });
            for (int x = 0; x < Size; x++)
            {
                for (int z = 0; z < Size; z++)
                {
                    int material = (x / 3 + z / 3) % 3 - 1;     // untextured, solid and see-through patches
                    var shift = new Vector2(random.Next(-3, 4), random.Next(-3, 4));
                    ArenaModelWriter.Corner At(int i, int j) => new(new Vector3(i, i < 6 ? i * 0.25f : MathF.Sin(i + j * 0.7f), j),
                        new Vector3(x % 4 == 0 ? (i * 7 + j * 5) % 11 / 10f : 0.5f), material, new Vector2(i * 0.5f, j * 0.5f) + shift);
                    ArenaModelWriter.Corner a = At(x, z), b = At(x, z + 1), c = At(x + 1, z + 1), d = At(x + 1, z);
                    if (z % 5 == 4) d = d with { Color = new Vector3(0.1f) };   // corners that don't match along the cut
                    if (random.Next(2) == 0) { Tri(a, b, c); Tri(c, d, a); }
                    else { Tri(d, a, b); Tri(b, c, z % 5 == 4 ? d with { Color = Vector3.One } : d); }
                }
            }
            // a dart (never a DS quad) and a triangle with a point on its side
            ArenaModelWriter.Corner Flat(float x, float z) => new(new Vector3(x, 9, z), Vector3.One);
            Tri(Flat(0, 0), Flat(4, 8), Flat(4, 2));
            Tri(Flat(4, 2), Flat(4, 8), Flat(8, 0));
            Tri(Flat(0, 20), Flat(0, 24), Flat(4, 20));
            Tri(Flat(4, 20), Flat(0, 24), Flat(8, 20));

            var pixels = Enumerable.Range(0, 64).Select(i => new TextureData((uint)(i % 2 == 0 ? 0x801F : 0xFC00), 255)).ToList();
            ArenaModelWriter.TexMaterial Picture(string name, int alpha, RenderMode mode) => new()
                { Name = name, Texture = new Texture(TextureFormat.DirectRgb, 8, 8), Data = pixels, Alpha = alpha, RenderMode = mode };
            var materials = new[] { Picture("solid", 31, RenderMode.Normal), Picture("glass", 12, RenderMode.Translucent) };
            string dir = Path.Combine(Path.GetTempPath(), "mph-budgettest");
            (DsCost Cost, List<Drawn> Triangles) Written(bool quads)
            {
                string path = Path.Combine(dir, quads ? "quads_Model.bin" : "triangles_Model.bin");
                File.WriteAllBytes(path, ArenaModelWriter.Write("quads", corners, materials, quads: quads).Model);
                Model model = Read.ReadModelFile("quads", path, null);
                return (DsBudget.ModelCost(model), model.Meshes.SelectMany(m => DrawnTriangles(model, m)).ToList());
            }
            var plain = Written(false);
            var joined = Written(true);
            int count = corners.Count / 3;
            bool same = plain.Triangles.Count == count && joined.Triangles.Count == count
                && plain.Triangles.All(t => t.SameIn(joined.Triangles)) && joined.Triangles.All(t => t.SameIn(plain.Triangles));
            bool ok = same && plain.Cost.Quads == 0 && plain.Cost.Triangles == count && joined.Cost.Quads > 0
                && joined.Cost.Triangles + joined.Cost.Quads * 2 == count;
            Console.WriteLine($"  [{(ok ? "PASS" : "FAIL")}] joined quads: {count} triangles written as {joined.Cost.Quads} quads and "
                + $"{joined.Cost.Triangles} triangles, {plain.Cost.Sent} corners sent as {joined.Cost.Sent}, {(same ? "the same" : "NOT the same")} picture");
            // a flat wall in one colour, cut every which way: 12 x 12 quads in 12 strips of 26 corners
            var odds = corners.GetRange(corners.Count - 12, 12);
            corners.Clear();
            for (int x = 0; x < Size; x++)
            {
                for (int z = 0; z < Size; z++)
                {
                    ArenaModelWriter.Corner At(int i, int j) => new(new Vector3(i, 0, j), Vector3.One, 0, new Vector2(i * 0.25f, j * 0.25f));
                    ArenaModelWriter.Corner a = At(x, z), b = At(x, z + 1), c = At(x + 1, z + 1), d = At(x + 1, z);
                    if (random.Next(2) == 0) { Tri(a, b, c); Tri(c, d, a); }
                    else { Tri(d, a, b); Tri(b, c, d); }
                }
            }
            var wall = Written(false);
            var strips = Written(true);
            bool stripsOk = strips.Cost.Triangles + strips.Cost.Quads * 2 == Size * Size * 2 && strips.Cost.Sent < wall.Cost.Sent / 2
                && wall.Triangles.All(t => t.SameIn(strips.Triangles)) && strips.Triangles.All(t => t.SameIn(wall.Triangles));
            Console.WriteLine($"  [{(stripsOk ? "PASS" : "FAIL")}] strips: a wall of {Size * Size} quads, {wall.Cost.Sent} corners sent as {strips.Cost.Sent}, "
                + $"{strips.Cost.Polygons} polygons");
            // the dart and the point on a side, alone: nothing may join
            corners.Clear();
            corners.AddRange(odds);
            DsCost odd = Written(true).Cost;
            bool oddOk = odd.Quads == 0 && odd.Triangles == 4;
            Console.WriteLine($"  [{(oddOk ? "PASS" : "FAIL")}] shapes that aren't quads: {odd.Triangles} triangles, {odd.Quads} quads");
            return (ok ? 0 : 1) + (stripsOk ? 0 : 1) + (oddOk ? 0 : 1);
        }

        private static IEnumerable<Drawn> DrawnTriangles(Model model, Mesh mesh)
        {
            float[] v = DsDisplayList.Decode(model, mesh, isRoom: true);
            const int Stride = DsDisplayList.Stride;
            for (int t = 0; t < v.Length; t += Stride * 3)
            {
                yield return new Drawn(mesh.MaterialId, Enumerable.Range(0, 3).Select(k => v[(t + k * Stride)..(t + (k + 1) * Stride)]).ToArray());
            }
        }

        // a decoded triangle: its material and three corners of DsDisplayList.Stride numbers
        private sealed record Drawn(int Material, float[][] Corners)
        {
            private Vector3 At(int k) => new(Corners[k][0], Corners[k][1], Corners[k][2]);
            private Vector3 Cross => Vector3.Cross(At(1) - At(0), At(2) - At(0));

            // the same place, colour, picture and facing at points over this triangle, somewhere in the others
            public bool SameIn(List<Drawn> others)
            {
                foreach (Vector3 w in new Vector3[] { new(1 / 3f), new(0.8f, 0.1f, 0.1f), new(0.1f, 0.8f, 0.1f), new(0.1f, 0.1f, 0.8f), new(0.45f, 0.45f, 0.1f) })
                {
                    float[] point = Mix(w);
                    if (!others.Any(o => o.Material == Material && o.Shows(point, Cross))) return false;
                }
                return true;
            }

            private float[] Mix(Vector3 w) => Enumerable.Range(0, DsDisplayList.Stride)
                .Select(i => Corners[0][i] * w.X + Corners[1][i] * w.Y + Corners[2][i] * w.Z).ToArray();

            private bool Shows(float[] point, Vector3 facing)
            {
                Vector3 n = Cross, p = new Vector3(point[0], point[1], point[2]) - At(0), e = At(1) - At(0), f = At(2) - At(0);
                float area = n.LengthSquared;
                if (area < 1e-12f || Vector3.Dot(n, facing) <= 0) return false;
                float s = Vector3.Dot(Vector3.Cross(p, f), n) / area, t = Vector3.Dot(Vector3.Cross(e, p), n) / area;
                if (s < -1e-3f || t < -1e-3f || s + t > 1.001f) return false;
                float[] here = Mix(new Vector3(1 - s - t, s, t));
                for (int i = 0; i < here.Length; i++)
                {
                    float off = here[i] - point[i];
                    if (i is 10 or 11) off -= MathF.Round(off);     // a polygon may start at another whole repeat of the picture
                    if (MathF.Abs(off) > (i < 3 ? 0.005f : 0.02f)) return false;
                }
                return true;
            }
        }
    }
}
