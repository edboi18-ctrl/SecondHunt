using System;
using System.Collections.Generic;
using MphRead;
using MphRead.Entities;
using MphRead.Rendering;
using MphRecomp.App.Gl;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// The x-ray half of the x-ray visor (CampaignRenderer.Thermal.cs is the heat half and its button): hunters and enemies are
// see-through shells, dense along the outline and thin where they face you, with their skeletons inside, a hunter's skull
// bright and clear of its shell, and the bosses' own weak spots white; a room surface marked (xray) is a faint pane. All of them are kept out of the solid layers (so what's
// behind shows) and drawn here between the decals and the translucent layers, farthest body first: its bones, cut off at its
// outline, then its nearest surface once a pixel, blended. A cloaked body stays in the layers, as faint as without this.
internal sealed partial class CampaignRenderer
{
    readonly XrayBones _bones = new(); // noted with the scene's draws while the visor is on (XrayBones.Active)
    readonly List<(EntityBase Owner, float Far, int First, int Count)> _shells = new();
    readonly List<RenderItem> _shellItems = new();
    static readonly float[] BoneIdentity = { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 };
    int _boneVao, _boneVbo;
    bool _xrayHold; // the solid layers: DrawItem leaves out what DrawXrayBodies draws
    bool _xrayPanes; // the depth rebuild: DrawItem leaves out the marked surfaces only
    bool _xrayShell; // DrawItem: this item as a shell

    void XrayGlInit()
    {
        var ids = new int[1];
        GLES30.GlGenVertexArrays(1, ids, 0); _boneVao = ids[0];
        GLES30.GlGenBuffers(1, ids, 0); _boneVbo = ids[0];
        GLES30.GlBindVertexArray(_boneVao);
        GLES30.GlBindBuffer(GLES30.GlArrayBuffer, _boneVbo);
        SetAttribs();
        GLES30.GlBindVertexArray(0);
    }

    // DrawItem, in the solid layers
    bool XrayHolds(RenderItem item) => item.HostXray ? _xrayHold || _xrayPanes : _xrayHold && IsShell(item);

    // a body's own solid surface; what's cloaked, an effect or the first-person gun isn't
    static bool IsShell(RenderItem item) => item.Type == RenderItemType.Mesh && item.Alpha >= 0.99f && !item.HostEffect
        && !item.HostViewmodel && !item.HostOneLayer && !item.Wireframe && item.OverrideColor == null
        && (item.Lighting || item.RenderMode != RenderMode.Translucent) && ThermalPalette.IsBody(item.HostOwner);

    // Render, once the depth buffer holds the solids and before the translucent layers (the depth rebuild then has the shells,
    // as solid bodies). The stencil is 0 all over here, as the solids left it, and is 0 again afterwards.
    void DrawXrayBodies(Scene scene, IReadOnlyList<RenderItem> solids)
    {
        if (!_xrayHold) return;
        _xrayHold = false;
        _shells.Clear();
        _shellItems.Clear();
        bool panes = false;
        // a body adds its items one after another
        foreach (RenderItem item in solids)
        {
            if (item.HostXray) panes = true;
            if (item.HostXray || !IsShell(item)) continue;
            int at = _shells.Count - 1;
            if (at < 0 || _shells[at].Owner != item.HostOwner)
            {
                _shells.Add((item.HostOwner!, (item.HostOwner!.Position - scene.CameraPosition).LengthSquared, _shellItems.Count, 0));
                at++;
            }
            _shellItems.Add(item);
            _shells[at] = _shells[at] with { Count = _shells[at].Count + 1 };
        }
        if (_shells.Count == 0 && !panes) return;
        ILayerGl gl = _layerGl;
        gl.SetBlending(true);
        GLES30.GlBlendFunc(GLES30.GlSrcAlpha, GLES30.GlOneMinusSrcAlpha);
        if (_shells.Count > 0)
        {
            _shells.Sort(static (a, b) => b.Far.CompareTo(a.Far));
            UploadBones();
            foreach ((EntityBase owner, _, int first, int count) in _shells)
            {
                GLES30.GlDepthFunc(GLES30.GlLequal);
                XrayBones.Body bones = _bones.Of(owner);
                gl.SetColorWrites(false);
                gl.SetAlphaFilter(LayerAlphaFilter.SolidOnly);
                if (bones.Count > 0)
                {
                    // the pixels the body shows at, then its bones there only: a joint can lie outside a bent limb. Without
                    // depth writes, so the shell goes over every bone
                    gl.SetDepthWrites(false);
                    gl.SetStencilFunc(LayerStencilFunc.Always, 1, 0xFF);
                    gl.SetStencilOp(LayerStencilOp.Keep, LayerStencilOp.Keep, LayerStencilOp.Replace);
                    for (int i = first; i < first + count; i++) DrawItem(_shellItems[i], scene);
                    gl.SetStencilFunc(LayerStencilFunc.Equal, 1, 0xFF);
                    gl.SetStencilOp(LayerStencilOp.Keep, LayerStencilOp.Keep, LayerStencilOp.Keep);
                    gl.SetColorWrites(true);
                    DrawBones(scene, _shellItems[first], bones.First, bones.Bones, ThermalPalette.BoneColor);
                    if (bones.Skull > 0)
                    {
                        // whole, also where it reaches past the outline; 3 in the stencil, which keeps the shell off it and
                        // its eyes on it; with its depth, for its far side
                        gl.SetStencilFunc(LayerStencilFunc.Always, 3, 0xFF);
                        gl.SetStencilOp(LayerStencilOp.Keep, LayerStencilOp.Keep, LayerStencilOp.Replace);
                        gl.SetDepthWrites(true);
                        DrawBones(scene, _shellItems[first], bones.First + bones.Bones, bones.Skull, ThermalPalette.SkullColor);
                        gl.SetStencilFunc(LayerStencilFunc.Equal, 3, 0xFF);
                        DrawBones(scene, _shellItems[first], bones.First + bones.Bones + bones.Skull, bones.Holes, ThermalPalette.SkullHoleColor);
                    }
                    gl.SetColorWrites(false);
                    gl.SetAlphaFilter(LayerAlphaFilter.SolidOnly);
                }
                // its depth, and 1 in the stencil wherever it shows (3 stays 3)
                gl.SetStencilWriteMask(1);
                gl.SetStencilFunc(LayerStencilFunc.Always, 1, 0xFF);
                gl.SetStencilOp(LayerStencilOp.Keep, LayerStencilOp.Keep, LayerStencilOp.Replace);
                gl.SetDepthWrites(true);
                for (int i = first; i < first + count; i++) DrawItem(_shellItems[i], scene);
                gl.SetStencilWriteMask(0xFF);
                gl.SetColorWrites(true);
                gl.SetDepthWrites(false);
                GLES30.GlDepthFunc(GLES30.GlEqual);
                // the first fragment at a pixel takes it back to 0, so two faces in one place aren't blended twice
                gl.SetStencilFunc(LayerStencilFunc.Equal, 1, 0xFF);
                gl.SetStencilOp(LayerStencilOp.Keep, LayerStencilOp.Keep, LayerStencilOp.Zero);
                Vector4 weak = ThermalPalette.WeakSpot(owner);
                GlNative.Uniform4f(U("u_weak"), weak.X, weak.Y, weak.Z, weak.W);
                GLES30.GlUniform2f(U("u_xrayAlpha"), ThermalPalette.ShellFacing, ThermalPalette.ShellEdge);
                _xrayShell = true;
                for (int i = first; i < first + count; i++) DrawItem(_shellItems[i], scene);
                _xrayShell = false;
                if (bones.Skull > 0)
                {
                    // and the skull's pixels back to 0
                    GLES30.GlDepthFunc(GLES30.GlAlways);
                    gl.SetColorWrites(false);
                    gl.SetStencilFunc(LayerStencilFunc.Always, 0, 0xFF);
                    DrawBones(scene, _shellItems[first], bones.First + bones.Bones, bones.Skull, ThermalPalette.SkullColor);
                }
            }
        }
        gl.SetStencilFunc(LayerStencilFunc.Always, 0, 0xFF);
        gl.SetStencilOp(LayerStencilOp.Keep, LayerStencilOp.Keep, LayerStencilOp.Keep);
        if (panes)
        {
            gl.SetAlphaFilter(LayerAlphaFilter.SolidOnly);
            gl.SetColorWrites(true);
            gl.SetDepthWrites(false);
            GLES30.GlDepthFunc(GLES30.GlLequal);
            GLES30.GlUniform2f(U("u_xrayAlpha"), ThermalPalette.SurfaceAlpha, ThermalPalette.SurfaceAlpha);
            foreach (RenderItem item in solids)
            {
                if (item.HostXray) DrawItem(item, scene);
            }
        }
        // as the decals left it (the marking phase sets only the rest)
        GLES30.GlDepthFunc(GLES30.GlLequal);
        gl.SetColorWrites(true);
        gl.SetDepthWrites(true);
    }

    void UploadBones()
    {
        if (_bones.VertexCount == 0) return;
        GlNative.BindBuffer(GLES30.GlArrayBuffer, _boneVbo);
        GLES30.GlBufferData(GLES30.GlArrayBuffer, _bones.Vertices.Length * 4, null, GLES30.GlDynamicDraw);
        GlNative.BufferSubData(GLES30.GlArrayBuffer, _bones.Vertices, _bones.VertexCount * XrayBones.Stride);
    }

    // `body`: one of its items, for the view its entity is carried on with (SmoothItemView)
    void DrawBones(Scene scene, RenderItem body, int first, int count, Vector3 color)
    {
        GlNative.Uniform3f(U("u_boneColor"), color.X, color.Y, color.Z);
        SmoothItemView(body, scene);
        _layerGl.SetAlphaFilter(LayerAlphaFilter.Off);
        GlNative.UniformMatrix4(U("u_bones"), 1, BoneIdentity);
        SetMatrix(U("u_billboard"), Matrix4.Identity);
        GlNative.Uniform1i(U("u_textured"), 0);
        GlNative.Uniform1i(U("u_colorOverrideOn"), 0);
        GlNative.Uniform1i(U("u_paletteOverrideOn"), 0);
        GlNative.Uniform1i(U("u_polyMode"), 0);
        GlNative.Uniform1f(U("u_matAlpha"), 1);
        GlNative.Uniform1i(U("u_thermal"), ThermalPalette.Bone);
        ThermalLight(scene, 1, 0);
        GlNative.Disable(CullFaceCap);
        GlNative.BindVertexArray(_boneVao);
        GlNative.DrawArrays(GLES30.GlTriangles, first, count);
    }
}
