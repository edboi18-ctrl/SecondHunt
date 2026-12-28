using System;
using System.Collections.Generic;
using MphRead.Entities;
using OpenTK.Mathematics;

namespace MphRead.Rendering
{
    // recomp: the x-ray visor's skeletons (the host draws them inside a body's see-through shell: CampaignRenderer.Thermal.cs).
    // A body's bones are its own model's node tree: a thin stick of 8 triangles from each joint to the next, a
    // skull at the head. The joints are copied when the body adds its draws, since a model is shared by every entity that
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

        private readonly Dictionary<EntityBase, (int First, int Count)> _bodies = new(ReferenceEqualityComparer.Instance);

        public void Clear()
        {
            _bodies.Clear();
            VertexCount = 0;
        }

        // a body's bones among the vertices; Count 0 = it has none
        public (int First, int Count) Of(EntityBase owner) => _bodies.TryGetValue(owner, out (int, int) range) ? range : (0, 0);

        // an entity adds this model's draws, posed: the first model with a skeleton is its body
        public void Add(EntityBase owner, Model model)
        {
            if (_bodies.ContainsKey(owner) || !ThermalPalette.HasSkeleton(owner))
            {
                return;
            }
            int first = VertexCount, bones = 0;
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
                if (node.Name.StartsWith("Head", StringComparison.OrdinalIgnoreCase))
                {
                    Skull(joint, node.Animation);
                }
            }
            if (bones < LeastBones)
            {
                VertexCount = first;
                return;
            }
            _bodies.Add(owner, (first, VertexCount - first));
        }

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
            while ((VertexCount + VerticesPerBone) * Stride > Vertices.Length)
            {
                float[] more = Vertices;
                Array.Resize(ref more, more.Length * 2);
                Vertices = more;
            }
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
