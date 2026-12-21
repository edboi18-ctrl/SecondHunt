using System;
using System.Collections.Generic;
using MphRead;
using MphRead.Formats;

namespace MphRecomp.Render
{
    // What a model costs the DS's 3D engine, read from its display lists: polygons (each triangle or quad is one
    // polygon) and vertices, plus the texture and palette bytes its first recolor holds. Used by the -budget tool
    // (MphRead.Tools/BudgetTool.cs) to measure the vanilla rooms and to check new rooms against the hardware ceiling.
    //
    // The ceiling (BlocksDS, "3D graphics": https://blocksds.skylyrac.net/tutorial/intermediate/3d_graphics/):
    // 6,144 vertices per frame, which is 2,048 triangles or 1,536 quads; past that the hardware drops what is sent.
    // Textures live in VRAM banks A to D, 128 KiB each (512 KiB).
    //
    // Two vertex counts, because strips share vertices: Sent is the vertices the display list sends (a strip's shared
    // vertices sent once), Unshared is three per triangle and four per quad (2,048 x 3 = 6,144 = 1,536 x 4, the
    // BlocksDS figures). The true per-frame cost sits between them, and only polygons the camera sees are drawn, so a
    // whole room's numbers are an upper bound for one frame.
    public readonly record struct DsCost(int Triangles, int Quads, int Sent, int Unshared)
    {
        public int Polygons => Triangles + Quads;

        public static DsCost operator +(DsCost a, DsCost b)
            => new DsCost(a.Triangles + b.Triangles, a.Quads + b.Quads, a.Sent + b.Sent, a.Unshared + b.Unshared);
    }

    public static class DsBudget
    {
        public const int MaxPolygons = 2048;
        public const int MaxVertices = 6144;
        public const int TextureVramBytes = 4 * 128 * 1024;

        // the vertex commands MphRead's display list decoder turns into a vertex (DsDisplayList.Decode)
        public static bool IsVertex(InstructionCode code) => code is InstructionCode.VTX_16 or InstructionCode.VTX_10
            or InstructionCode.VTX_XY or InstructionCode.VTX_XZ or InstructionCode.VTX_YZ or InstructionCode.VTX_DIFF;

        // Counts one display list given as (code, first argument) pairs. Primitive types are the GX BEGIN_VTXS values,
        // as DsDisplayList.Decode reads them: 0 triangles, 1 quads, 2 triangle strip, 3 quad strip. A primitive ends at
        // END_VTXS, at the next BEGIN_VTXS, or at the end of the list; leftover vertices that make no whole polygon
        // are counted as sent but draw nothing.
        public static DsCost Count(IEnumerable<(InstructionCode Code, uint Arg)> list)
        {
            int tris = 0, quads = 0, sent = 0;
            int type = -1, n = 0;

            void End()
            {
                switch (type)
                {
                case 0: tris += n / 3; break;
                case 1: quads += n / 4; break;
                case 2: tris += Math.Max(0, n - 2); break;
                case 3: quads += Math.Max(0, (n - 2) / 2); break;
                }
                type = -1;
                n = 0;
            }

            foreach ((InstructionCode code, uint arg) in list)
            {
                if (code == InstructionCode.BEGIN_VTXS)
                {
                    End();
                    type = (int)arg;
                }
                else if (code == InstructionCode.END_VTXS)
                {
                    End();
                }
                else if (IsVertex(code))
                {
                    sent++;
                    if (type != -1)
                    {
                        n++;
                    }
                }
            }
            End();
            return new DsCost(tris, quads, sent, tris * 3 + quads * 4);
        }

        public static DsCost MeshCost(Model model, Mesh mesh)
        {
            IReadOnlyList<RenderInstruction> list = model.RenderInstructionLists[mesh.DlistId];
            var pairs = new (InstructionCode, uint)[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                RenderInstruction ins = list[i];
                pairs[i] = (ins.Code, ins.Arguments.Count > 0 ? ins.Arguments[0] : 0);
            }
            return Count(pairs);
        }

        // a node's own meshes (not its children), indexed the way the room code does (HolidayGroundTool, SceneSetup)
        public static DsCost NodeCost(Model model, Node node)
        {
            var cost = new DsCost();
            for (int k = 0; k < node.MeshCount; k++)
            {
                int index = node.MeshId / 2 + k;
                if (index >= 0 && index < model.Meshes.Count)
                {
                    cost += MeshCost(model, model.Meshes[index]);
                }
            }
            return cost;
        }

        public static DsCost ModelCost(Model model)
        {
            var cost = new DsCost();
            foreach (Mesh mesh in model.Meshes)
            {
                cost += MeshCost(model, mesh);
            }
            return cost;
        }

        // bits per texel for MPH's texture formats (Formats/Enums.cs TextureFormat; MPH uses no 4x4 compressed format)
        public static int BitsPerTexel(TextureFormat format) => format switch
        {
            TextureFormat.Palette2Bit => 2,
            TextureFormat.Palette4Bit => 4,
            TextureFormat.Palette8Bit => 8,
            TextureFormat.PaletteA5I3 => 8,
            TextureFormat.PaletteA3I5 => 8,
            TextureFormat.DirectRgb => 16,
            _ => 0
        };

        public static int TextureBytes(int width, int height, TextureFormat format)
            => width * height * BitsPerTexel(format) / 8;

        // texture and palette bytes in the model's first recolor (the one a room draws); palette entries are 16-bit
        public static (int Texture, int Palette) TextureMemory(Model model)
        {
            if (model.Recolors.Count == 0)
            {
                return (0, 0);
            }
            Recolor recolor = model.Recolors[0];
            int tex = 0, pal = 0;
            foreach (Texture texture in recolor.Textures)
            {
                tex += TextureBytes(texture.Width, texture.Height, texture.Format);
            }
            foreach (IReadOnlyList<PaletteData> palette in recolor.PaletteData)
            {
                pal += palette.Count * 2;
            }
            return (tex, pal);
        }
    }
}
