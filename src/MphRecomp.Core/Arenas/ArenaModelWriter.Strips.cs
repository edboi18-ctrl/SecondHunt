using System;
using System.Collections.Generic;
using System.Linq;
using OpenTK.Mathematics;

namespace MphRecomp.Arenas
{
    public static partial class ArenaModelWriter
    {
        const int StripMax = 1024;              // corners in one strip

        // Quads and triangles chained into strips where neighbours match all along their shared edge (same: QuadPairs'
        // numbers for matching corners). Corner order as DsDisplayList.Decode reads it: a quad strip's quad k is
        // v2k, v2k+1, v2k+3, v2k+2, split from v2k to v2k+3; a triangle strip turns every other triangle round.
        static List<Primitive> Strips(IReadOnlyList<Corner> corners, List<int[]> polys, Dictionary<int, int> same, int width, int height)
        {
            var edges = new Dictionary<(int, int), List<(int Poly, int Side)>>();
            for (int p = 0; p < polys.Count; p++)
            {
                int[] c = polys[p];
                for (int k = 0; k < c.Length; k++)
                {
                    var edge = (same[c[k]], same[c[(k + 1) % c.Length]]);
                    if (!edges.TryGetValue(edge, out var list)) edges[edge] = list = new();
                    list.Add((p, k));
                }
            }
            var done = new bool[polys.Count];
            // the free polygon of this size with an edge from -> to that isn't in the strip being built
            (int Poly, int Side) Next(int from, int to, int size, HashSet<int> strip, Func<int, int, bool>? fits = null)
            {
                if (edges.TryGetValue((same[from], same[to]), out var list))
                {
                    foreach ((int p, int side) in list)
                    {
                        if (!done[p] && polys[p].Length == size && !strip.Contains(p) && (fits == null || fits(p, side))) return (p, side);
                    }
                }
                return (-1, 0);
            }
            int Neighbours(int p)
            {
                int[] c = polys[p];
                return Enumerable.Range(0, c.Length).Count(k => edges.TryGetValue((same[c[(k + 1) % c.Length]], same[c[k]]), out var list)
                    && list.Any(o => o.Poly != p && polys[o.Poly].Length == c.Length));
            }
            // a strip has one texture offset, so all of it has to fit the texture coordinates' range
            bool InRange(List<int> strip, int a, int b)
            {
                if (corners[a].Material < 0) return true;
                IEnumerable<Vector2> uv = strip.Append(a).Append(b).Select(i => corners[i].Uv);
                float u0 = MathF.Floor(uv.Min(v => v.X)), v0 = MathF.Floor(uv.Min(v => v.Y));
                return (uv.Max(v => v.X) - u0) * width <= TexelsMax && (uv.Max(v => v.Y) - v0) * height <= TexelsMax;
            }

            // which way a quad is split shows only when its colours or picture bend across it
            bool[] even = polys.Select(c => c.Length == 4 && Even(corners, c, width, height)).ToArray();
            // a quad entered over side s is split from its corner s; QuadPairs splits it from corner 0 (or 2)
            bool Split(int p, int s) => even[p] || (s & 1) == 0;

            List<int> QuadStrip(int start, int side, out HashSet<int> used)
            {
                int[] c = polys[start];
                var strip = new List<int> { c[side], c[(side + 1) % 4], c[(side + 3) % 4], c[(side + 2) % 4] };
                used = new HashSet<int> { start };
                while (strip.Count < StripMax)
                {
                    (int p, int s) = Next(strip[^2], strip[^1], 4, used, Split);
                    if (p < 0) break;
                    int a = polys[p][(s + 3) % 4], b = polys[p][(s + 2) % 4];
                    if (!InRange(strip, a, b)) break;
                    strip.Add(a);
                    strip.Add(b);
                    used.Add(p);
                }
                while (strip.Count < StripMax)
                {
                    // the quad before: its way out (sides + 2) is this strip's way in
                    (int p, int s) = Next(strip[1], strip[0], 4, used, (q, k) => Split(q, k + 2));
                    if (p < 0) break;
                    int a = polys[p][(s + 2) % 4], b = polys[p][(s + 3) % 4];
                    if (!InRange(strip, a, b)) break;
                    strip.InsertRange(0, new[] { a, b });
                    used.Add(p);
                }
                return strip;
            }

            List<int> TriangleStrip(int start, int side, out HashSet<int> used)
            {
                int[] c = polys[start];
                var strip = new List<int> { c[side], c[(side + 1) % 3], c[(side + 2) % 3] };
                used = new HashSet<int> { start };
                while (strip.Count < StripMax)
                {
                    bool odd = (strip.Count & 1) != 0;
                    (int p, int s) = odd ? Next(strip[^1], strip[^2], 3, used) : Next(strip[^2], strip[^1], 3, used);
                    if (p < 0) break;
                    int a = polys[p][(s + 2) % 3];
                    if (!InRange(strip, a, a)) break;
                    strip.Add(a);
                    used.Add(p);
                }
                return strip;
            }

            // the polygons with the fewest neighbours start: a strip begun in the middle leaves more ends over
            var result = new List<Primitive>();
            var singles = new List<Primitive>();
            foreach (int p in Enumerable.Range(0, polys.Count).OrderByDescending(p => polys[p].Length).ThenBy(Neighbours).ThenBy(p => p))
            {
                if (done[p]) continue;
                bool quad = polys[p].Length == 4;
                List<int> best = new();
                HashSet<int> bestUsed = new();
                for (int side = 0; side < (quad ? 2 : 3); side++)
                {
                    if (quad && !Split(p, side)) continue;
                    List<int> strip = quad ? QuadStrip(p, side, out HashSet<int> used) : TriangleStrip(p, side, out used);
                    if (used.Count > bestUsed.Count) (best, bestUsed) = (strip, used);
                }
                foreach (int u in bestUsed) done[u] = true;
                if (bestUsed.Count == 1) singles.Add(new Primitive(quad ? 1u : 0u, polys[p]));
                else result.Add(new Primitive(quad ? 3u : 2u, best.ToArray()));
            }
            result.AddRange(singles);
            return result;
        }

        // a flat quad whose colours and texture coordinates run evenly over it: both ways of splitting it look the same
        static bool Even(IReadOnlyList<Corner> corners, int[] quad, int width, int height)
        {
            Corner a = corners[quad[0]], b = corners[quad[1]], c = corners[quad[2]], d = corners[quad[3]];
            // d = a + s (b - a) + t (c - a)
            Vector3 e = b.Position - a.Position, f = c.Position - a.Position, g = d.Position - a.Position, n = Vector3.Cross(e, f);
            float area = n.LengthSquared;
            if (area < 1e-12f) return false;
            float s = Vector3.Dot(Vector3.Cross(g, f), n) / area, t = Vector3.Dot(Vector3.Cross(e, g), n) / area;
            if ((a.Position + e * s + f * t - d.Position).Length > 0.002f) return false;
            // the written colours: 5 bits each
            static Vector3 Written(Vector3 v) => new(Channel(v.X), Channel(v.Y), Channel(v.Z));
            Vector3 ca = Written(a.Color), colour = ca + (Written(b.Color) - ca) * s + (Written(c.Color) - ca) * t - Written(d.Color);
            if (MathF.Max(MathF.Abs(colour.X), MathF.Max(MathF.Abs(colour.Y), MathF.Abs(colour.Z))) > 0.01f) return false;
            if (a.Material < 0) return true;
            Vector2 uv = a.Uv + (b.Uv - a.Uv) * s + (c.Uv - a.Uv) * t - d.Uv;
            return MathF.Abs(uv.X) * width <= 1 / 8f && MathF.Abs(uv.Y) * height <= 1 / 8f;     // an eighth of a texel
        }
    }
}
