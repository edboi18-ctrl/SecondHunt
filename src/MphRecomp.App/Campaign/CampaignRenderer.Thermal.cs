using MphRead;
using MphRead.Entities;
using MphRead.Formats;
using MphRead.Rendering;
using MphRecomp.Campaign;
using MphRecomp.Config;
using Vector3 = OpenTK.Mathematics.Vector3;

namespace MphRecomp.App;

// The x-ray visor, heat and x-ray in one ("thermal" in the code and the settings file, its first name): a third visor beside
// the combat and scan visors, on its own button. The room turns deep blue, living things and shots glow (ThermalPalette, and
// u_thermal in SceneShaderSource), and bodies are looked into (CampaignRenderer.ThermalXray.cs). It is only a way of drawing: the
// simulation never hears of it, nothing about it is saved, sent or recorded. It works in the campaign and in matches on
// this device alone; never online, where it would be an advantage, and never over a replay.
internal sealed partial class CampaignRenderer
{
    bool _thermalSetting; // SETTINGS > GAME > CAMPAIGN "x-ray visor"
    bool _thermal; // the player has it on
    bool _thermalFrame; // this frame is drawn with it
    bool _prevThermalKey;
    int _thermalTextStep = ThermalTextSteps; // the message's age in 60 Hz steps (at the end: none)
    string _thermalText = "";
    float _thermalRoom; // the room's temperature as drawn (ThermalPalette.TemperatureOf), gliding when the player goes to another
    bool _thermalRoomKnown; // it was drawn in the last frame too
    float _thermalRampFor = float.NaN; // what u_coldRamp holds

    // as the game's own visor messages: a second to write itself in, a character every 1/30 s, and a second out again
    const int ThermalTextSteps = 120;

    bool ThermalAllowed => _thermalSetting && _host != null && _netSession == null && _online == null
        && !ReplayPlaying && !_menuBackdrop;

    void ThermalGlInit()
    {
        GLES30.GlUniform3fv(U("u_heatRamp"), ThermalPalette.Steps, ThermalPalette.HeatRamp, 0);
        GLES30.GlUniform1i(U("u_thermal"), ThermalPalette.Off);
        _thermalRampFor = float.NaN; // (the room's ramp goes up with its first frame)
        XrayGlInit(); // CampaignRenderer.ThermalXray.cs
    }

    // each simulation step, after BuildInput
    void ThermalStep(ref CampaignInput input)
    {
        bool key = KeyboardMouse?.ThermalHeld == true;
        bool pressed = key && !_prevThermalKey || _padBinds.Pressed(ControlBinds.ThermalVisor);
        _prevThermalKey = key;
        PlayerEntity player = _host!.Player;
        // as the scan visor: morphing puts it away, it stays away afterwards, and its button does nothing in alt form
        bool ball = player.IsAltForm || player.IsMorphing;
        if (!ThermalAllowed || player.Health == 0)
        {
            _thermal = false;
            _thermalTextStep = ThermalTextSteps;
        }
        else if (ball ? _thermal : pressed && !_host.DialogPaused && !ThermalCutscene)
        {
            _thermal = !_thermal;
            PlayUiSound((int)(_thermal ? SfxId.SCAN_VISOR_ON2 : SfxId.SCAN_VISOR_OFF));
            _thermalText = _thermal ? "X-RAY VISOR" : "COMBAT VISOR";
            _thermalTextStep = 0;
            // one visor at a time: the scan visor goes off by its own button, so the game sees a normal press
            if (_thermal && player.ScanVisor) input.Buttons |= CampaignButtons.ScanVisor;
        }
        else if (_thermal && player.ScanVisor)
        {
            _thermal = false; // the scan visor came on
            _thermalTextStep = ThermalTextSteps;
        }
        XrayBones.Active = _thermal ? _bones : null; // (the scene notes skeletons with its next draws)
        if (_thermalTextStep < ThermalTextSteps) _thermalTextStep++;
        bool showing = _thermalTextStep < ThermalTextSteps;
        PlayerEntity.HostVisorText = showing ? _thermalText : null;
        PlayerEntity.HostVisorTextLength = Math.Min(_thermalTextStep, ThermalTextSteps - _thermalTextStep) / 2;
    }

    // a cutscene shows the room as it is
    static bool ThermalCutscene => CameraSequence.Current is CameraSequence sequence
        && (sequence.IsIntro || sequence.Flags.TestFlag(CamSeqFlags.BlockInput));

    // Render, before anything is drawn
    void ThermalFrameBegin()
    {
        _thermalFrame = _thermal && ThermalAllowed && !ShipOpen && !MovieShowing && !ThermalCutscene;
        _xrayHold = _thermalFrame;
        if (_thermalFrame)
        {
            float room = ThermalPalette.TemperatureOf(_host!.Scene.Room?.Meta);
            _thermalRoom = _thermalRoomKnown ? _thermalRoom + Math.Clamp(room - _thermalRoom, -0.02f, 0.02f) : room;
        }
        _thermalRoomKnown = _thermalFrame;
        if (!ThermalAllowed) XrayBones.Active = null; // (no step may come to do it)
    }

    // Render, with the scene's program in use and its fog set
    void ThermalSceneSetup(Scene scene)
    {
        if (!_thermalFrame) return;
        Vector3 fog = ThermalPalette.Background(_thermalRoom);
        GLES30.GlUniform4f(U("u_fogColor"), fog.X, fog.Y, fog.Z, scene.FogColor.W);
        if (_thermalRampFor != _thermalRoom)
        {
            _thermalRampFor = _thermalRoom;
            GLES30.GlUniform3fv(U("u_coldRamp"), ThermalPalette.Steps, ThermalPalette.RoomRamp(_thermalRoom), 0);
        }
    }

    // an imported body (CampaignSuit, CampaignRetroBody: their own shader, without the visor's rules, and no DS skeleton):
    // one solid warm shape, a hunter's heat as GxShader's tint -2
    static readonly OpenTK.Mathematics.Vector4 ThermalBodyTint = HeatTint(0.78f);

    static OpenTK.Mathematics.Vector4 HeatTint(float heat)
    {
        int step = (int)(heat * (ThermalPalette.Steps - 1)) * 3;
        return new(ThermalPalette.HeatRamp[step], ThermalPalette.HeatRamp[step + 1], ThermalPalette.HeatRamp[step + 2], -2);
    }

    // Render, at its end: whatever draws with the scene's program next starts from the usual look
    void ThermalFrameEnd()
    {
        if (!_thermalFrame) return;
        _thermalFrame = false;
        GLES30.GlUseProgram(_program);
        GLES30.GlUniform1i(U("u_thermal"), ThermalPalette.Off);
    }

    // DrawItem, over the material and lights it has just set
    void ThermalItem(RenderItem item, Scene scene)
    {
        if (!_thermalFrame) return;
        if (item.Type != RenderItemType.Mesh || item.HostEffect)
        {
            GlNative.Uniform1i(U("u_thermal"), ThermalPalette.Effect);
            GlNative.Uniform1f(U("u_heat"), ThermalPalette.EffectHeat);
            return;
        }
        if (item.HostXray)
        {
            GlNative.Uniform1i(U("u_thermal"), ThermalPalette.SeeThrough);
            return;
        }
        float heat = item.HostViewmodel ? ThermalPalette.GunHeat : ThermalPalette.HeatOf(item.HostOwner);
        if (heat <= 0)
        {
            GlNative.Uniform1i(U("u_thermal"), ThermalPalette.Cold);
            return;
        }
        heat += ThermalPalette.HeatBoost(_thermalRoom);
        GlNative.Uniform1f(U("u_heat"), heat);
        if (!item.Lighting && !_xrayShell) // (no normals to light it by)
        {
            GlNative.Uniform1i(U("u_thermal"), ThermalPalette.WarmFlat);
            return;
        }
        if (_xrayShell)
        {
            GlNative.Uniform1i(U("u_thermal"), ThermalPalette.Shell);
            if (item.Lighting) ThermalLight(scene, 1, 0); // (else no normals to light it by: its own vertex colours)
            return;
        }
        // one white light from the camera, so a thing is hottest where it faces you and cools toward its outline: the
        // DS's own lighting, with the heat in the material (emission + diffuse) and the toon table for the colour
        GlNative.Uniform1i(U("u_thermal"), ThermalPalette.WarmLit);
        ThermalLight(scene, heat * (1 - ThermalPalette.EdgeShare), heat * ThermalPalette.EdgeShare);
    }

    // one white light from the camera: `facing` more where a surface faces it, `edge` everywhere
    void ThermalLight(Scene scene, float facing, float edge)
    {
        GlNative.Uniform1i(U("u_lit"), 1);
        // the view's forward: the matrix's third column is the camera's backward axis (OpenTK's LookAt)
        GlNative.Uniform3f(U("u_light0Dir"), -scene.ViewMatrix.M13, -scene.ViewMatrix.M23, -scene.ViewMatrix.M33);
        GlNative.Uniform3f(U("u_light0Color"), 1, 1, 1);
        GlNative.Uniform3f(U("u_light1Color"), 0, 0, 0);
        GlNative.Uniform3f(U("u_matDiffuse"), facing, facing, facing);
        GlNative.Uniform3f(U("u_matAmbient"), 0, 0, 0);
        GlNative.Uniform3f(U("u_matSpecular"), 0, 0, 0);
        GlNative.Uniform3f(U("u_matEmission"), edge, edge, edge);
    }
}
