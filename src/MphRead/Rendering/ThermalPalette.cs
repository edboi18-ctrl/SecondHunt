using System;
using System.Collections.Generic;
using MphRead.Entities;
using MphRead.Entities.Enemies;
using OpenTK.Mathematics;

namespace MphRead.Rendering
{
    // recomp: the x-ray visor's look, heat and x-ray in one (the host draws it: CampaignRenderer.Thermal.cs,
    // SceneShaderSource's u_thermal; its bones: XrayBones.cs).
    // It stays inside what the DS's 3D hardware does: a warm model is toon shaded, its lit vertex colour's red (0-31)
    // picking one of 32 table colours, as MPH's own toon table; the room is its own textures with a cold palette swapped
    // in. Draw only: nothing here is read by the simulation.
    public static class ThermalPalette
    {
        // what u_thermal says about the item being drawn (0 = the visor is off: the scene shader's usual output)
        public const int Off = 0, Cold = 1, WarmLit = 2, WarmFlat = 3, Effect = 4;
        // the x-ray half: a body's see-through shell, a bone inside it, a room surface marked (xray)
        public const int Shell = 5, Bone = 6, SeeThrough = 7;

        public const int Steps = 32;

        // the end of a room material's name that marks it see-through to the visor (the map maker's "xray", MapCompiler)
        public const string SurfaceMark = "_mmxray";

        // a material's name with the mark, inside the 63 characters a DS model keeps of it
        public static string Marked(string name) => name[..Math.Min(name.Length, 63 - SurfaceMark.Length)] + SurfaceMark;

        // evenly spaced along the 32 steps, cold to hot
        private static readonly int[] _heatStops =
        {
            0x020818, 0x161E4A, 0x442A4A, 0x8A3A2A, 0xD0601E, 0xF28A22, 0xFBB23C, 0xFDE07A, 0xFFFBE8
        };
        // the room's, by its temperature: icy (-1), cool (0) and hot (1); the hot one stops well below a body's colours
        private static readonly int[] _icyStops = { 0x061420, 0x103A5C, 0x3A7CA4, 0xB4E2F2 };
        private static readonly int[] _coolStops = { 0x020818, 0x06184A, 0x0E3A8C, 0x3F7FD0 };
        private static readonly int[] _hotStops = { 0x0E0410, 0x3A1020, 0x702420, 0xA84A24 };

        // r, g, b per step (u_heatRamp)
        public static readonly float[] HeatRamp = Ramp(_heatStops);

        // u_coldRamp for a room of this temperature, r, g, b per step
        public static float[] RoomRamp(float temperature)
        {
            int[] far = temperature < 0 ? _icyStops : _hotStops;
            float share = Math.Clamp(MathF.Abs(temperature), 0, 1);
            var stops = new int[_coolStops.Length];
            for (int i = 0; i < stops.Length; i++)
            {
                for (int shift = 0; shift <= 16; shift += 8)
                {
                    int cool = (_coolStops[i] >> shift) & 0xFF;
                    stops[i] |= (int)MathF.Round(cool + (((far[i] >> shift) & 0xFF) - cool) * share) << shift;
                }
            }
            return Ramp(stops);
        }

        // the sky and the fog while the visor is on
        public static Vector3 Background(float temperature) => Vector3.Lerp(new Vector3(0.01f, 0.035f, 0.12f),
            temperature < 0 ? new Vector3(0.05f, 0.14f, 0.21f) : new Vector3(0.13f, 0.035f, 0.05f), Math.Clamp(MathF.Abs(temperature), 0, 1));

        // how warm a room is, -1 (Arcterra's ice) to 1 (Alinos's lava caves): by its planet, else (the multiplayer arenas,
        // the corridors, the map maker's rooms) by its main light, which the game colours the same way
        public static float TemperatureOf(RoomMetadata? room)
        {
            if (room == null)
            {
                return 0;
            }
            ColorRgb light = room.Light1Color;
            float brightest = Math.Max(light.Red, Math.Max(light.Green, light.Blue));
            float warmth = brightest > 0 ? (light.Red - light.Blue) / brightest : 0;
            float byLight = Math.Clamp(warmth * (warmth > 0 ? 1.8f : 2.2f), -1, 1);
            return Metadata.GetAreaInfo(room.Id) switch
            {
                0 or 1 => Math.Max(byLight, 0.75f), // Alinos (its Processor Core and Piston Cave are the hottest)
                2 or 3 => 0, // Celestial Archives
                4 or 5 => -0.5f, // Vesper Defense Outpost
                6 or 7 => -1, // Arcterra
                _ => room.Name.StartsWith("AD1 TRANSFER LOCK", StringComparison.Ordinal) ? 0 : byLight // (orange lamps, not heat)
            };
        }

        // what a warm thing is hotter by in a hot room, so that it still stands out there
        public static float HeatBoost(float temperature) => 0.15f * Math.Clamp(temperature, 0, 1);

        // a bone, pale and cold against the heat around it
        public static readonly Vector3 BoneColor = new Vector3(24 / 31f, 29 / 31f, 1);
        // how dense a shell is where it faces the camera and along its outline, and a marked room surface all over
        // (owner 2026-12-30: 0.4 let too much of the room through; not const, so that a dev build can try others)
        public static float ShellFacing = 0.65f;
        public const float ShellEdge = 0.95f, SurfaceAlpha = 0.2f;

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

        // a body the visor looks into: a hunter or an enemy, not what they shoot or stand on
        public static bool IsBody(EntityBase? owner) => owner is EnemyInstanceEntity enemy ? IsBody(enemy.EnemyType)
            : owner?.Type is EntityType.Player or EntityType.Halfturret;

        public static bool IsBody(EnemyType type) => type is not (EnemyType.FireSpawn or EnemyType.GoreaMeteor or EnemyType.ForceFieldLock
            or EnemyType.CrashPillar or EnemyType.Spawner or EnemyType.SlenchShield);

        // the living have bones, machines and the Alimbic guards don't
        public static bool HasSkeleton(EntityBase owner) => owner is EnemyInstanceEntity enemy ? HasSkeleton(enemy.EnemyType)
            : owner.Type == EntityType.Player;

        public static bool HasSkeleton(EnemyType type) => IsBody(type) && HeatOf(type) >= 0.8f;

        // where the game itself has a weaker spot, for the shader's u_weak: a sphere (w = its radius), an upright
        // cylinder (its bottom's middle, w = its radius below 0; HeadHeight high), or nothing (w = 0)
        public static Vector4 WeakSpot(EntityBase? owner)
        {
            if (owner is PlayerEntity player)
            {
                // the head: where the game counts a headshot (BeamProjectileEntity.ProcessCollision), the top 0.3 of the
                // cylinder a shot hits a hunter by, and the width of the shot around it
                return player.IsAltForm || player.Health == 0 ? Vector4.Zero
                    : new Vector4(player.Position.AddY(Fixed.ToFloat(player.Values.MaxPickupHeight) - 0.3f), -(player.Volume.SphereRadius + 0.05f));
            }
            EnemyInstanceEntity? part = owner switch
            {
                Enemy19Entity cretaphid => cretaphid.HostWeakPart,
                Enemy46Entity ithrak => ithrak.HostWeakPart, // (and the Greater Ithrak)
                Enemy20Entity or Enemy41Entity or Enemy44Entity => (EnemyInstanceEntity)owner,
                _ => null
            };
            if (part == null || part.Health == 0 || part.Flags.TestFlag(EnemyFlags.Invincible))
            {
                return Vector4.Zero;
            }
            return new Vector4(part.HurtVolume.SpherePosition, part.HurtVolume.SphereRadius);
        }

        public const float HeadHeight = 0.35f;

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
