using System;
using System.Linq;
using MphRead.Rendering;
using MphRecomp.Arenas.Editor;
using MphRecomp.Config;

namespace MphRead
{
    // -thermaltest: the x-ray visor's colours, heats, bodies, map mark and bindings (Rendering/ThermalPalette.cs, App
    // CampaignRenderer.Thermal.cs and .ThermalXray.cs). Needs no game files.
    internal static class ThermalTest
    {
        private static bool _pass = true;

        private static void Check(string name, bool ok)
        {
            _pass &= ok;
            Console.WriteLine($"  [{(ok ? "ok" : "FAIL")}] {name}");
        }

        public static void Run(string[] args)
        {
            foreach ((string name, float[] ramp) in new[] { ("heat", ThermalPalette.HeatRamp), ("icy room", ThermalPalette.RoomRamp(-1)),
                ("cold room", ThermalPalette.RoomRamp(-0.5f)), ("cool room", ThermalPalette.RoomRamp(0)), ("hot room", ThermalPalette.RoomRamp(1)) })
            {
                float[] light = Enumerable.Range(0, ThermalPalette.Steps)
                    .Select(i => 0.299f * ramp[i * 3] + 0.587f * ramp[i * 3 + 1] + 0.114f * ramp[i * 3 + 2]).ToArray();
                Check($"{name} ramp: {ThermalPalette.Steps} colours", ramp.Length == ThermalPalette.Steps * 3);
                Check($"{name} ramp: every channel is a DS 5-bit value", ramp.All(c => c is >= 0 and <= 1 && MathF.Abs(c * 31 - MathF.Round(c * 31)) < 1e-4f));
                Check($"{name} ramp: brighter with every step", light.Zip(light.Skip(1)).All(p => p.Second >= p.First - 0.012f) && light[^1] > light[0]);
            }
            Check("the room is cold", ThermalPalette.HeatOf((Entities.EntityBase?)null) == 0
                && ThermalPalette.HeatOf(EntityType.Platform) == 0 && ThermalPalette.HeatOf(EntityType.Object) == 0);
            float[] hot = ThermalPalette.RoomRamp(1), ice = ThermalPalette.RoomRamp(-1);
            Check("a hot room is red, a cold one blue", hot[^3] > 2 * hot[^1] && ice[^1] > ice[^3]);
            Check("a hot room stays darker than the bodies in it", hot[^3] + hot[^2] < ThermalPalette.HeatRamp[22 * 3] + ThermalPalette.HeatRamp[22 * 3 + 1] - 0.25f);
            float[] Rooms(int first, int last) => Metadata.RoomMetadata.Values
                .Where(m => Metadata.GetAreaInfo(m.Id) >= first && Metadata.GetAreaInfo(m.Id) <= last)
                .Select(m => ThermalPalette.TemperatureOf(m)).ToArray();
            Check("rooms: Alinos hot, the Archives cool, the Outpost cold, Arcterra icy", Rooms(0, 1).All(t => t == 1)
                && Rooms(2, 3).All(t => t == 0) && Rooms(4, 5).All(t => t < 0) && Rooms(6, 7).All(t => t == -1));
            foreach (var group in Metadata.RoomMetadata.Values.Where(m => Metadata.GetAreaInfo(m.Id) > 7)
                .GroupBy(m => MathF.Round(ThermalPalette.TemperatureOf(m), 1)).OrderBy(g => g.Key))
            {
                Console.WriteLine($"  other rooms at {group.Key:0.0}: {string.Join(", ", group.Select(m => m.Name))}");
            }
            Check("hunters are hotter than any thing that isn't alive", new[] { EntityType.Halfturret, EntityType.ItemInstance, EntityType.Door,
                EntityType.JumpPad, EntityType.ForceField }.All(t => ThermalPalette.HeatOf(t) is > 0 and < 0.8f) && ThermalPalette.HeatOf(EntityType.Player) >= 0.8f);
            Check("a living enemy is hotter than a turret", ThermalPalette.HeatOf(EnemyType.Geemer) > ThermalPalette.HeatOf(EnemyType.AlimbicTurret));
            Check("the living have bones, machines and things don't", ThermalPalette.HasSkeleton(EnemyType.Geemer) && ThermalPalette.HasSkeleton(EnemyType.LesserIthrak)
                && !ThermalPalette.HasSkeleton(EnemyType.AlimbicTurret) && !ThermalPalette.HasSkeleton(EnemyType.Quadtroid)
                && !ThermalPalette.HasSkeleton(EnemyType.FireSpawn) && !ThermalPalette.HasSkeleton(EnemyType.CrashPillar));
            Check("only bodies are looked into", ThermalPalette.IsBody(EnemyType.AlimbicTurret) && !ThermalPalette.IsBody(EnemyType.ForceFieldLock)
                && !ThermalPalette.IsBody((Entities.EntityBase?)null));
            Check("every hunter's skull has a size and a place near the head joint", Enum.GetValues<Hunter>().Select(XrayBones.HeadOf)
                .All(h => h.Size is > 0.05f and < 0.2f && MathF.Abs(h.Up) < 0.25f && MathF.Abs(h.Forward) < 0.25f));
            Check("nothing has no weak spot", ThermalPalette.WeakSpot(null) == OpenTK.Mathematics.Vector4.Zero);
            Check("a shell is thinner where it faces you", ThermalPalette.ShellFacing < ThermalPalette.ShellEdge && ThermalPalette.ShellEdge < 1);
            Check("no skeletons are noted while the visor is off", XrayBones.Active == null);
            foreach (string name in new[] { "rock", "rock noclip", "glass", "tex12 nobeams", "ice invisible" })
            {
                var plain = MeshImport.Material(name, null);
                var marked = MeshImport.Material(name + " (xray)", null);
                Check($"map maker: \"{name}\" stays what it was, (xray) only adds the mark", (plain.Flags & MeshImport.FlagXray) == 0
                    && marked == (plain.Tex, plain.Surf, plain.Flags | MeshImport.FlagXray));
            }
            Check("a long material name keeps the mark", ThermalPalette.Marked(new string('a', 80)) is { Length: 63 } longName
                && longName.EndsWith(ThermalPalette.SurfaceMark, StringComparison.Ordinal) && ThermalPalette.Marked("rock") == "rock" + ThermalPalette.SurfaceMark);
            Check("the mark leaves the friction alone", Enumerable.Range(0, 4).All(g => new[] { Terrain.Metal, Terrain.Ice }.All(t =>
                BlockWorld.Slipperiness((byte)(g | BlockWorld.GripXray), t) == BlockWorld.Slipperiness((byte)g, t))));
            Check("every heat is 0 to 1", Enum.GetValues<EnemyType>().Select(ThermalPalette.HeatOf)
                .Concat(Enum.GetValues<EntityType>().Select(ThermalPalette.HeatOf)).All(h => h is >= 0 and <= 1));

            // the scene shader's own output must be untouched while the visor is off
            foreach ((string name, string source) in new[] { ("desktop", SceneShaderSource.DesktopFragment), ("es", SceneShaderSource.EsFragment) })
            {
                int calls = source.Split("thermalColor(").Length - 1;
                Check($"{name} shader: the visor's colours only behind u_thermal", calls == 2 && source.Contains("if (u_thermal != 0 && !u_colorOverrideOn)")
                    && source.Split("xrayAlpha(").Length - 1 == 2 && source.Contains("if (u_thermal == 5 || u_thermal == 7)"));
            }

            string? key = Array.Find(ControlBinds.KeyFunctions, f => f.Id == ControlBinds.ThermalVisor)?.Defaults.SingleOrDefault();
            Check("bound to a key of its own", key != null && ControlBinds.KeyFunctions.Count(f => f.Defaults.Contains(key)) == 1);
            Check("in the controller's list, without a default", Array.Find(ControlBinds.PadFunctions, f => f.Id == ControlBinds.ThermalVisor)?.Defaults.Length == 0);
            Console.WriteLine(_pass ? "PASS thermaltest" : "FAIL thermaltest");
            Environment.ExitCode = _pass ? 0 : 1;
        }
    }
}
