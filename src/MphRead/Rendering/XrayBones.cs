using System;
using System.Collections.Generic;
using MphRead.Entities;
using OpenTK.Mathematics;

namespace MphRead.Rendering
{
    // recomp: the x-ray visor's skeletons (the host draws them inside a body's see-through shell: CampaignRenderer.Thermal.cs).
    // A body's bones are its own model's node tree: a thin stick of 8 triangles from each joint to the next, a
    // skull at the head (a hunter's is a shaped one, drawn bright: its Skull and Holes ranges). The joints are copied when the body adds its draws, since a model is shared by every entity that
    // wears it. Draw only: nothing here is read by the simulation.
    public sealed class XrayBones
    {
        // the host's, while its visor is on; null = no skeletons are noted (the usual game)
        public static XrayBones? Active { get; set; }

        // the scene shader's vertex: position 3, normal 3, colour 4, texture 2, matrix 1
        public const int Stride = 13;
        public const int VerticesPerBone = 24;
        // fewer bones than this is no skeleton (a ball, a shell)
        public const int LeastBones = 4;

        public float[] Vertices { get; private set; } = new float[Stride * VerticesPerBone * 128];
        public int VertexCount { get; private set; }

        // a body's vertices, one range after another: its bones, then a hunter's skull and that skull's eyes, nose and mouth
        public readonly record struct Body(int First, int Bones, int Skull, int Holes)
        {
            public int Count => Bones + Skull + Holes;
        }

        // where a hunter's skull sits, up and forward of the head joint, and its size (half its height): the middle of the head
        // that the model's own faces make there, read from each. In the joint's own units, which are smaller for Trace and Noxus
        public static (float Up, float Forward, float Size) HeadOf(Hunter hunter) => hunter switch
        {
            Hunter.Kanden => (0.103f, 0.031f, 0.172f),
            Hunter.Trace => (-0.01f, -0.22f, 0.13f),
            Hunter.Sylux => (0.096f, 0.095f, 0.092f),
            Hunter.Noxus => (-0.024f, -0.12f, 0.163f),
            Hunter.Spire => (-0.033f, -0.004f, 0.131f),
            Hunter.Weavel => (0.056f, 0.055f, 0.115f),
            _ => (0.006f, -0.015f, 0.138f)
        };

        private readonly Dictionary<EntityBase, Body> _bodies = new(ReferenceEqualityComparer.Instance);

        public void Clear()
        {
            _bodies.Clear();
            VertexCount = 0;
        }

        // a body's bones among the vertices; Count 0 = it has none
        public Body Of(EntityBase owner) => _bodies.TryGetValue(owner, out Body body) ? body : default;

        // an entity adds this model's draws, posed: the first model with a skeleton is its body
        public void Add(EntityBase owner, Model model)
        {
            if (_bodies.ContainsKey(owner) || !ThermalPalette.HasSkeleton(owner))
            {
                return;
            }
            int first = VertexCount, bones = 0;
            Node? head = null;
            IReadOnlyList<Node> nodes = model.Nodes;
            for (int i = 0; i < nodes.Count; i++)
            {
                Node node = nodes[i];
                if (!IsJoint(nodes, i))
                {
                    continue;
                }
                Vector3 joint = node.Animation.Row3.Xyz;
                if (IsJoint(nodes, node.ParentIndex) && Bone(nodes[node.ParentIndex].Animation.Row3.Xyz, joint))
                {
                    bones++;
                }
                if (IsHead(node))
                {
                    head = node;
                    if (owner.Type != EntityType.Player)
                    {
                        Skull(joint, node.Animation);
                    }
                }
            }
            if (bones < LeastBones)
            {
                VertexCount = first;
                return;
            }
            int afterBones = VertexCount, afterSkull = VertexCount;
            if (head != null && owner is PlayerEntity player)
            {
                (float above, float ahead, float size) = HeadOf(player.Hunter);
                Matrix4 pose = head.Animation;
                float scale = pose.Row1.Xyz.Length;
                // level sideways, and turned the way the hunter looks
                Vector3 facing = player.FacingVector;
                facing = facing.LengthSquared > 0.01f ? facing.Normalized() : Vector3.UnitZ;
                Vector3 side = Vector3.Cross(Vector3.UnitY, facing);
                side = side.LengthSquared > 0.0001f ? side.Normalized() : Vector3.UnitX;
                size *= scale;
                afterSkull = HunterSkull(Matrix.Vec3MultMtx4(new Vector3(0, above, ahead), pose), side * size,
                    Vector3.Cross(facing, side) * size, facing * size);
            }
            _bodies.Add(owner, new Body(first, afterBones - first, afterSkull - afterBones, VertexCount - afterSkull));
        }

        private static bool IsHead(Node node) => node.Name.StartsWith("Head", StringComparison.OrdinalIgnoreCase);

        // a node that is a joint of the body: not the model's root (it stands at the feet) and not a helper (the hunters'
        // "L_varias2_SDK", where an effect goes)
        public static bool IsJoint(IReadOnlyList<Node> nodes, int index)
        {
            return index >= 0 && nodes[index].ParentIndex >= 0 && nodes[index].Enabled
                && !nodes[index].Name.Contains("SDK", StringComparison.Ordinal);
        }

        private bool Bone(Vector3 from, Vector3 to)
        {
            Vector3 along = to - from;
            float length = along.Length;
            if (!(length > 0.03f && length < 20)) // (two joints in one place; a pose that isn't there yet)
            {
                return false;
            }
            along /= length;
            Vector3 side = Vector3.Cross(along, MathF.Abs(along.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX).Normalized();
            float width = Math.Clamp(length * 0.11f, 0.018f, 0.2f);
            Spindle(from, to, from + along * (length * 0.2f), side * width, Vector3.Cross(along, side) * width);
            return true;
        }

        // a skull about 2 high around `middle`, in a space of right, up and forward (whose lengths are its size). The return is
        // where its dark parts begin among the vertices
        private int HunterSkull(Vector3 middle, Vector3 right, Vector3 up, Vector3 forward)
        {
            Vector3 At(float x, float y, float z) => middle + right * x + up * y + forward * z;
            // the cranium, a ball of 6 by 10 faces, longer than wide; `out` of its surface for what lies on it
            Vector3 centre = new Vector3(0, 0.25f, -0.12f), radii = new Vector3(0.7f, 0.74f, 0.88f);
            Vector3 Cranium(int ring, int step)
            {
                float down = MathF.PI * ring / 6, around = MathF.Tau * step / 10;
                return At(centre.X + radii.X * MathF.Sin(down) * MathF.Sin(around), centre.Y + radii.Y * MathF.Cos(down),
                    centre.Z + radii.Z * MathF.Sin(down) * MathF.Cos(around));
            }
            Vector3 core = At(centre.X, centre.Y, centre.Z);
            for (int ring = 0; ring < 6; ring++)
            {
                for (int step = 0; step < 10; step++)
                {
                    Vector3 a = Cranium(ring, step), b = Cranium(ring, step + 1), c = Cranium(ring + 1, step), d = Cranium(ring + 1, step + 1);
                    if (ring > 0) Triangle(a, b, d, core);
                    if (ring < 5) Triangle(a, d, c, core);
                }
            }
            // the face under it, narrowing to the chin
            Span<Vector3> top = stackalloc Vector3[] { At(-0.5f, -0.1f, -0.05f), At(0.5f, -0.1f, -0.05f), At(0.42f, -0.1f, 0.7f), At(-0.42f, -0.1f, 0.7f) };
            Span<Vector3> chin = stackalloc Vector3[] { At(-0.36f, -0.95f, 0.1f), At(0.36f, -0.95f, 0.1f), At(0.24f, -1, 0.62f), At(-0.24f, -1, 0.62f) };
            Vector3 jaw = At(0, -0.5f, 0.3f);
            for (int i = 0; i < 4; i++)
            {
                int next = (i + 1) & 3;
                Triangle(top[i], top[next], chin[next], jaw);
                Triangle(top[i], chin[next], chin[i], jaw);
            }
            Triangle(chin[0], chin[1], chin[2], jaw);
            Triangle(chin[0], chin[2], chin[3], jaw);
            int holes = VertexCount;
            // on the cranium's front, just above its surface
            Vector3 Face(float x, float y)
            {
                float across = x / radii.X, high = (y - centre.Y) / radii.Y;
                return At(x, y, centre.Z + radii.Z * MathF.Sqrt(Math.Max(0, 1 - across * across - high * high)) + 0.06f);
            }
            for (int eye = -1; eye <= 1; eye += 2)
            {
                for (int step = 0; step < 6; step++)
                {
                    float from = MathF.Tau * step / 6, to = MathF.Tau * (step + 1) / 6;
                    Triangle(Face(eye * 0.29f, 0.14f), Face(eye * 0.29f + 0.2f * MathF.Cos(from), 0.14f + 0.19f * MathF.Sin(from)),
                        Face(eye * 0.29f + 0.2f * MathF.Cos(to), 0.14f + 0.19f * MathF.Sin(to)), core);
                }
            }
            Triangle(At(0, -0.12f, 0.8f), At(-0.09f, -0.32f, 0.76f), At(0.09f, -0.32f, 0.76f), core);
            Triangle(At(-0.24f, -0.6f, 0.72f), At(0.24f, -0.6f, 0.72f), At(0.23f, -0.68f, 0.71f), core);
            Triangle(At(-0.24f, -0.6f, 0.72f), At(0.23f, -0.68f, 0.71f), At(-0.23f, -0.68f, 0.71f), core);
            return holes;
        }

        // an enemy's
        private void Skull(Vector3 joint, Matrix4 pose)
        {
            // upright on the neck, whichever way the model's axes run
            float size = 0.12f * Math.Clamp(pose.Row0.Xyz.Length, 0.5f, 3);
            Spindle(joint - Vector3.UnitY * (size * 1.1f), joint + Vector3.UnitY * size, joint + Vector3.UnitY * (size * 0.2f),
                Vector3.UnitX * (size * 0.8f), Vector3.UnitZ * (size * 0.8f));
        }

        // two four-sided points, base to base at `middle`
        private void Spindle(Vector3 from, Vector3 to, Vector3 middle, Vector3 side, Vector3 other)
        {
            for (int i = 0; i < 4; i++)
            {
                Vector3 a = middle + Around(i, side, other), b = middle + Around(i + 1, side, other);
                Triangle(from, b, a, middle);
                Triangle(to, a, b, middle);
            }
        }

        private static Vector3 Around(int step, Vector3 side, Vector3 other) => (step & 3) switch
        {
            0 => side,
            1 => other,
            2 => -side,
            _ => -other
        };

        private void Triangle(Vector3 a, Vector3 b, Vector3 c, Vector3 inside)
        {
            Vector3 normal = Vector3.Cross(b - a, c - a).Normalized();
            if (Vector3.Dot(normal, a + b + c - 3 * inside) < 0)
            {
                normal = -normal;
            }
            Put(a, normal);
            Put(b, normal);
            Put(c, normal);
        }

        private void Put(Vector3 at, Vector3 normal)
        {
            int o = VertexCount++ * Stride;
            if (o + Stride > Vertices.Length)
            {
                float[] more = Vertices;
                Array.Resize(ref more, more.Length * 2);
                Vertices = more;
            }
            float[] v = Vertices;
            v[o] = at.X;
            v[o + 1] = at.Y;
            v[o + 2] = at.Z;
            v[o + 3] = normal.X;
            v[o + 4] = normal.Y;
            v[o + 5] = normal.Z;
            v[o + 6] = v[o + 7] = v[o + 8] = v[o + 9] = 1;
            v[o + 10] = v[o + 11] = v[o + 12] = 0;
        }
    }
}
