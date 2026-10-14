using System.Text;

namespace WingSim.Engine.Input.Bindings;

/// <summary>The key reference of the debug overlay, written from the bindings in force (rebuilt when they change).</summary>
public static class InputHelp
{
    private static readonly (string Label, InputAction[] Actions)[][] Lines =
    [
        [
            ("pitch", [InputAction.PitchDown, InputAction.PitchUp]), ("roll", [InputAction.RollLeft, InputAction.RollRight]),
            ("rudder", [InputAction.YawLeft, InputAction.YawRight]), ("tiller", [InputAction.TillerLeft, InputAction.TillerRight]),
            ("thrust", [InputAction.ThrottleIncrease, InputAction.ThrottleDecrease]), ("idle", [InputAction.ThrottleIdle]),
            ("TOGA", [InputAction.ThrottleToga]), ("reverse", [InputAction.Reverse]), ("engine select (+1-4)", [InputAction.EngineSelect]),
        ],
        [
            ("flaps", [InputAction.FlapsRetractStep, InputAction.FlapsExtendStep]), ("flaps up", [InputAction.FlapsUp]),
            ("full", [InputAction.FlapsFull]), ("gear", [InputAction.GearToggle]), ("speedbrake out", [InputAction.Speedbrake]), ("speedbrake in", [InputAction.SpeedbrakeArm]),
            ("brakes", [InputAction.Brakes]), ("parking", [InputAction.ParkingBrake]), ("trim", [InputAction.TrimNoseDown, InputAction.TrimNoseUp]),
            ("rudder trim", [InputAction.RudderTrimLeft, InputAction.RudderTrimRight]),
        ],
        [
            ("landing", [InputAction.LandingLights]), ("all lights", [InputAction.AllExteriorLights]), ("nav", [InputAction.NavLights]),
            ("strobe", [InputAction.StrobeLights]), ("beacon", [InputAction.BeaconLight]), ("taxi", [InputAction.TaxiLight]),
            ("airport", [InputAction.AirportLights]), ("camera", [InputAction.NextCamera]), ("pause", [InputAction.Pause]),
            ("overlay", [InputAction.DebugOverlay]), ("menu", [InputAction.Menu]),
        ],
    ];

    /// <summary>Three lines of "keys action" pairs, e.g. <c>↑/↓ pitch  Z/X rudder</c>.</summary>
    public static string Compose(InputBindings bindings)
    {
        ArgumentNullException.ThrowIfNull(bindings);
        var sb = new StringBuilder();
        for (int l = 0; l < Lines.Length; l++)
        {
            if (l > 0)
                sb.Append('\n');
            bool first = true;
            foreach (var (label, actions) in Lines[l])
            {
                if (!first)
                    sb.Append("   ");
                first = false;
                for (int i = 0; i < actions.Length; i++)
                {
                    if (i > 0)
                        sb.Append('/');
                    var list = bindings.Of(actions[i]);
                    sb.Append(list.Count > 0 ? list[0].DisplayName : "-");
                }
                sb.Append(' ').Append(label);
            }
        }
        // The overlay's bitmap font is ASCII only.
        return sb.Replace("↑", "Up").Replace("↓", "Down").Replace("←", "Left").Replace("→", "Right").Replace('−', '-').ToString();
    }
}
