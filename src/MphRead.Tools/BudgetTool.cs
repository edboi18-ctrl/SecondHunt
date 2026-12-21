using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using MphRead.Formats;
using MphRecomp.Render;

namespace MphRead
{
    // -budget: what each vanilla room costs the DS's 3D engine, read from the player's own extracted game files.
    // The custom adventure's rooms are held to the DS hardware ceiling (DsBudget), and these numbers are the reference
    // for how dense the original rooms are.
    //
    //   -budget                      every room: polygons, vertices, the busiest node, texture and palette KiB
    //   -budget <room name>          one room, with its ten busiest nodes
    //   -budget csv <file>           every room, written as CSV (opens in Excel)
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
            if (!ToolPaths.UseDesktopExtraction())
            {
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
            Console.WriteLine(failed == 0 ? "All budget checks passed." : $"{failed} budget check(s) failed.");
            Environment.ExitCode = failed == 0 ? 0 : 1;
        }
    }
}
