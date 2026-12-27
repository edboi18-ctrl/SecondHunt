using MphRead.Hud;

namespace MphRead.Entities
{
    // recomp: the message a visor of the host's own shows (the thermal visor, CampaignRenderer.Thermal.cs), where the
    // game writes SCAN VISOR and COMBAT VISOR and in their place while it's up. The host owns the text and its timing
    public partial class PlayerEntity
    {
        public static string? HostVisorText { get; set; } // null = none
        public static int HostVisorTextLength { get; set; } // how many of its characters show

        private void DrawHostVisorText()
        {
            if (HostVisorText == null || HostVisorTextLength <= 0)
            {
                return;
            }
            _scene.HostHudTag(null);
            DrawText2D(128 + _objShiftX, 157 + _objShiftY, Align.PadCenter, 0, HostVisorText, maxLength: HostVisorTextLength);
        }
    }
}
