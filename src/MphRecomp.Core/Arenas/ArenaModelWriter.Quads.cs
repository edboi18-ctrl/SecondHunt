using System;
using System.Collections.Generic;
using System.Linq;
using OpenTK.Mathematics;

namespace MphRecomp.Arenas
{
    // The DS draws quads as one polygon each, and MPH's own rooms are mostly quads, but imported meshes arrive as
    // triangles. Two triangles that share an edge and make a flat, convex quad with matching corners are written as one
    // quad here, so a room keeps its polygon count through Blender and back. Neighbouring polygons then go into strips,
    // which send (and keep in the DS's 6,144-vertex memory) the corners they share once.
    public static partial class ArenaModelWriter
    {
        const float FlatNormals = 0.9998f;      // the two triangles' normals at most about 1 degree apart
        const int TexelsMax = 2047;             // a texture coordinate's range (12.4 fixed point)

        // a BEGIN_VTXS type and the corners sent for it: 0 one triangle, 1 one quad, 2 a triangle strip, 3 a quad strip
        internal readonly record struct Primitive(uint Type, int[] Corners);

        // The triangles of one mesh group as polygons: 3 or 4 corner indices each. A quad starts at its shared edge, so
        // the renderer's split (0,1,2) (0,2,3) gives back the two triangles and the picture doesn't change.
        static List<int[]> QuadPairs(IReadOnlyList<Corner> corners, List<int> tris, int width, int height, int scale, out Dictionary<int, int> sameCorner)
        {
            // what the DS would read for a corner: two corners are the same only when all of it is
            (uint, uint, uint, uint, int, int) Key(int i)
            {
                Corner c = corners[i];
                return (Fx(c.Position.X / scale), Fx(c.Position.Y / scale), Fx(c.Position.Z / scale),
                    Channel(c.Color.X) | Channel(c.Color.Y) << 5 | Channel(c.Color.Z) << 10,
                    c.Material < 0 ? 0 : (int)MathF.Round(c.Uv.X * width * 16), c.Material < 0 ? 0 : (int)MathF.Round(c.Uv.Y * height * 16));
            }
            sameCorner = new Dictionary<int, int>();      // corner index -> the same number for matching corners
            var ids = new Dictionary<(uint, uint, uint, uint, int, int), int>();
            var id = new int[tris.Count * 3];
            var normals = new Vector3[tris.Count];
            for (int n = 0; n < tris.Count; n++)
            {
                int t = tris[n] * 3;
                for (int k = 0; k < 3; k++)
                {
                    var key = Key(t + k);
                    if (!ids.TryGetValue(key, out int v)) ids[key] = v = ids.Count;
                    id[n * 3 + k] = v;
                    sameCorner[t + k] = v;
                }
                Vector3 cross = Vector3.Cross(corners[t + 1].Position - corners[t].Position, corners[t + 2].Position - corners[t].Position);
                normals[n] = cross.LengthSquared > 1e-12f ? cross.Normalized() : Vector3.Zero;
            }

            // each triangle's possible partners, over the edge they share (it runs the other way round in the partner)
            var edges = new Dictionary<(int, int), List<(int Tri, int Side)>>();
            for (int n = 0; n < tris.Count; n++)
            {
                for (int k = 0; k < 3; k++)
                {
                    var edge = (id[n * 3 + k], id[n * 3 + (k + 1) % 3]);
                    if (!edges.TryGetValue(edge, out var list)) edges[edge] = list = new();
                    list.Add((n, k));
                }
            }
            var partners = new List<(int Tri, int[] Quad)>[tris.Count];
            for (int n = 0; n < tris.Count; n++)
            {
                partners[n] = new();
                for (int k = 0; k < 3; k++)
                {
                    if (!edges.TryGetValue((id[n * 3 + (k + 1) % 3], id[n * 3 + k]), out var others)) continue;
                    foreach ((int o, int side) in others)
                    {
                        if (o == n || partners[n].Any(p => p.Tri == o)) continue;
                        // n = (s1, s0, x) and o = (s0, s1, y): the quad s0 x s1 y
                        int a = tris[n] * 3, b = tris[o] * 3;
                        int[] quad = { a + (k + 1) % 3, a + (k + 2) % 3, a + k, b + (side + 2) % 3 };
                        if (Joins(corners, quad, normals[n], normals[o], width, height)) partners[n].Add((o, quad));
                    }
                }
            }

            // the triangle with the fewest partners left picks first, and takes the partner with the fewest: few are left
            // over that way
            var left = partners.Select(p => p.Count).ToArray();
            var done = new bool[tris.Count];
            var quadOf = new int[tris.Count][];
            var queue = new PriorityQueue<int, (int, int)>();
            for (int n = 0; n < tris.Count; n++) if (left[n] > 0) queue.Enqueue(n, (left[n], n));
            void Take(int n)
            {
                done[n] = true;
                foreach ((int o, _) in partners[n])
                {
                    if (!done[o] && --left[o] > 0) queue.Enqueue(o, (left[o], o));
                }
            }
            while (queue.TryDequeue(out int n, out (int Left, int) at))
            {
                if (done[n] || at.Left != left[n]) continue;
                (int o, int[] quad) = partners[n].Where(p => !done[p.Tri]).OrderBy(p => left[p.Tri]).ThenBy(p => p.Tri).First();
                Take(n);
                Take(o);
                quadOf[n] = quad;
            }

            var polys = new List<int[]>();
            for (int n = 0; n < tris.Count; n++) if (quadOf[n] != null) polys.Add(quadOf[n]);
            for (int n = 0; n < tris.Count; n++) if (!done[n]) polys.Add(new[] { tris[n] * 3, tris[n] * 3 + 1, tris[n] * 3 + 2 });
            return polys;
        }

        // flat, convex, and its texture coordinates within a quad's range
        static bool Joins(IReadOnlyList<Corner> corners, int[] quad, Vector3 n0, Vector3 n1, int width, int height)
        {
            if (Vector3.Dot(n0, n1) < FlatNormals) return false;   // (a sliver's normal is zero, so it never joins)
            for (int i = 0; i < 4; i++)
            {
                Vector3 a = corners[quad[i]].Position, b = corners[quad[(i + 1) % 4]].Position, c = corners[quad[(i + 2) % 4]].Position;
                Vector3 e = b - a, f = c - b;
                // a corner that is straight or turns back: a triangle with a point on its side, or a dart
                if (Vector3.Dot(Vector3.Cross(e, f), n0) <= 1e-3f * e.Length * f.Length) return false;
            }
            if (corners[quad[0]].Material < 0) return true;
            float u0 = MathF.Floor(quad.Min(i => corners[i].Uv.X)), v0 = MathF.Floor(quad.Min(i => corners[i].Uv.Y));
            return quad.All(i => (corners[i].Uv.X - u0) * width <= TexelsMax && (corners[i].Uv.Y - v0) * height <= TexelsMax);
        }
    }
}
