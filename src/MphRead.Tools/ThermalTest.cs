using System;
using System.Linq;
using MphRead.Rendering;
using MphRecomp.Config;

namespace MphRead
{
    // -thermaltest: the thermal visor's colours, heats and bindings (Rendering/ThermalPalette.cs, App
    // CampaignRenderer.Thermal.cs). Needs no game files.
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
            foreach ((string name, float[] ramp) in new[] { ("heat", ThermalPalette.HeatRamp), ("cold", ThermalPalette.ColdRamp) })
            {
                float[] light = Enumerable.Range(0, ThermalPalette.Steps)
                    .Select(i => 0.299f * ramp[i * 3] + 0.587f * ramp[i * 3 + 1] + 0.114f * ramp[i * 3 + 2]).ToArray();
                Check($"{name} ramp: {ThermalPalette.Steps} colours", ramp.Length == ThermalPalette.Steps * 3);
                Check($"{name} ramp: every channel is a DS 5-bit value", ramp.All(c => c is >= 0 and <= 1 && MathF.Abs(c * 31 - MathF.Round(c * 31)) < 1e-4f));
                Check($"{name} ramp: brighter with every step", light.Zip(light.Skip(1)).All(p => p.Second >= p.First - 0.012f) && light[^1] > light[0]);
            }
            Check("the room is cold", ThermalPalette.HeatOf((Entities.EntityBase?)null) == 0
                && ThermalPalette.HeatOf(EntityType.Platform) == 0 && ThermalPalette.HeatOf(EntityType.Object) == 0);
            Check("hunters are hotter than any thing that isn't alive", new[] { EntityType.Halfturret, EntityType.ItemInstance, EntityType.Door,
                EntityType.JumpPad, EntityType.ForceField }.All(t => ThermalPalette.HeatOf(t) is > 0 and < 0.8f) && ThermalPalette.HeatOf(EntityType.Player) >= 0.8f);
            Check("a living enemy is hotter than a turret", ThermalPalette.HeatOf(EnemyType.Geemer) > ThermalPalette.HeatOf(EnemyType.AlimbicTurret));
            Check("every heat is 0 to 1", Enum.GetValues<EnemyType>().Select(ThermalPalette.HeatOf)
                .Concat(Enum.GetValues<EntityType>().Select(ThermalPalette.HeatOf)).All(h => h is >= 0 and <= 1));

            // the scene shader's own output must be untouched while the visor is off
            foreach ((string name, string source) in new[] { ("desktop", SceneShaderSource.DesktopFragment), ("es", SceneShaderSource.EsFragment) })
            {
                int calls = source.Split("thermalColor(").Length - 1;
                Check($"{name} shader: the visor's colours only behind u_thermal", calls == 2 && source.Contains("if (u_thermal != 0 && !u_colorOverrideOn)"));
            }

            string? key = Array.Find(ControlBinds.KeyFunctions, f => f.Id == ControlBinds.ThermalVisor)?.Defaults.SingleOrDefault();
            Check("bound to a key of its own", key != null && ControlBinds.KeyFunctions.Count(f => f.Defaults.Contains(key)) == 1);
            Check("in the controller's list, without a default", Array.Find(ControlBinds.PadFunctions, f => f.Id == ControlBinds.ThermalVisor)?.Defaults.Length == 0);
            Console.WriteLine(_pass ? "PASS thermaltest" : "FAIL thermaltest");
            Environment.ExitCode = _pass ? 0 : 1;
        }
    }
}
