using System;
using System.Collections.Generic;
using MphRead.Entities;
using OpenTK.Mathematics;

namespace MphRead.Rendering
{
    // recomp: the thermal visor's look (the host draws it: CampaignRenderer.Thermal.cs, SceneShaderSource's u_thermal).
    // It stays inside what the DS's 3D hardware does: a warm model is toon shaded, its lit vertex colour's red (0-31)
    // picking one of 32 table colours, as MPH's own toon table; the room is its own textures with a cold palette swapped
    // in. Draw only: nothing here is read by the simulation.
    public static class ThermalPalette
    {
        // what u_thermal says about the item being drawn (0 = the visor is off: the scene shader's usual output)
        public const int Off = 0, Cold = 1, WarmLit = 2, WarmFlat = 3, Effect = 4;

        public const int Steps = 32;

        // evenly spaced along the 32 steps, cold to hot
        private static readonly int[] _heatStops =
        {
            0x07031C, 0x22105A, 0x4E1A8C, 0x8E1F8A, 0xCF2F5A, 0xF2622A, 0xFBA52C, 0xFDE46A, 0xFFFBE6
        };
        private static readonly int[] _coldStops = { 0x07031C, 0x1E1054, 0x3C2290, 0x6A48C4 };

        // r, g, b per step (u_heatRamp, u_coldRamp)
        public static readonly float[] HeatRamp = Ramp(_heatStops);
        public static readonly float[] ColdRamp = Ramp(_coldStops);

        // the sky and the fog while the visor is on
        public static readonly Vector3 Background = new Vector3(0.03f, 0.012f, 0.11f);

        // particles and trails
        public const float EffectHeat = 0.95f;
        // the first-person gun: warm enough to read, not enough to glare
        public const float GunHeat = 0.52f;
        // the share of a warm model's heat that its edges, turned away from the camera, keep
        public const float EdgeShare = 0.55f;

        private static float[] Ramp(IReadOnlyList<int> stops)
        {
            var ramp = new float[Steps * 3];
            for (int i = 0; i < Steps; i++)
            {
                float at = i * (stops.Count - 1) / (float)(Steps - 1);
                int lower = Math.Min((int)at, stops.Count - 2);
                float blend = at - lower;
                for (int c = 0; c < 3; c++)
                {
                    int shift = 16 - c * 8;
                    float from = ((stops[lower] >> shift) & 0xFF) / 255f;
                    float to = ((stops[lower + 1] >> shift) & 0xFF) / 255f;
                    // the DS's 5 bits a channel
                    ramp[i * 3 + c] = MathF.Round((from + (to - from) * blend) * 31) / 31;
                }
            }
            return ramp;
        }

        // how hot what this entity draws is, 0 to 1; 0 = as cold as the room (null: the room itself)
        public static float HeatOf(EntityBase? owner)
        {
            if (owner is EnemyInstanceEntity enemy)
            {
                return HeatOf(enemy.EnemyType);
            }
            return owner == null ? 0 : HeatOf(owner.Type);
        }

        public static float HeatOf(EntityType type) => type switch
        {
            EntityType.Player => 0.95f,
            EntityType.EnemyInstance => 0.95f,
            EntityType.Halfturret => 0.5f,
            EntityType.BeamProjectile or EntityType.BeamEffect => 0.95f,
            EntityType.Bomb or EntityType.FhBomb => 0.9f,
            EntityType.Artifact or EntityType.OctolithFlag => 0.5f,
            EntityType.ItemSpawn or EntityType.ItemInstance or EntityType.FhItemSpawn or EntityType.FhItemInstance => 0.45f,
            EntityType.JumpPad or EntityType.FhJumpPad or EntityType.Teleporter => 0.4f,
            EntityType.ForceField => 0.35f,
            EntityType.NodeDefense => 0.3f,
            EntityType.Door or EntityType.FhDoor => 0.25f,
            _ => 0
        };

        public static float HeatOf(EnemyType type) => type switch
        {
            EnemyType.FireSpawn or EnemyType.GoreaMeteor => 1,
            // machines and Alimbic guards run cooler than the living
            EnemyType.AlimbicTurret or EnemyType.SlenchTurret or EnemyType.PsychoBit1 or EnemyType.PsychoBit2
                or EnemyType.Voldrum1 or EnemyType.Voldrum2 or EnemyType.Quadtroid => 0.5f,
            EnemyType.Cretaphid or EnemyType.CretaphidEye or EnemyType.CretaphidCrystal or EnemyType.Slench
                or EnemyType.SlenchShield or EnemyType.SlenchNest or EnemyType.SlenchSynapse => 0.65f,
            EnemyType.ForceFieldLock => 0.5f,
            EnemyType.CrashPillar or EnemyType.Spawner => 0.3f,
            _ => 0.95f
        };
    }
}
