using WingSim.Sdk.Scripting;

namespace A320;

/// <summary>
/// A320 hydraulic power, ATA 29, first part (research 14 P1 §5.1): the overhead HYD panel, the reservoir fill and the
/// hydraulic failures, the inputs the imported circuits need to run. The three circuits (green and yellow engine-driven
/// pumps, blue and yellow electric pumps, PTU, RAT, accumulators, brakes) are still the imported FlightGear graph
/// <c>systems/a320-hydraulic.json</c>, the oracle until the C# chapter replaces it (P1 decision 1).
/// <para>
/// Before this script every HYD pushbutton read OFF and every reservoir empty (FlightGear's initial values, set by its
/// Nasal <c>Nasal/Systems/hydraulics.nas</c> <c>init</c>), so no circuit was ever pressurised, and the blue circuit the
/// RAT drives could not run the emergency generator after a dual AC loss.
/// </para>
/// <list type="bullet">
/// <item>HYD panel [FCOM DSC-29-20; FlightGear <c>hydraulics.nas</c> <c>init</c>]: ENG 1 PUMP (green) and ENG 2 PUMP
/// (yellow) 1 ON, PTU 1 AUTO, BLUE ELEC PUMP 1 AUTO, YELLOW ELEC PUMP 0 OFF, BLUE PUMP OVRD 0 (guarded, maintenance), RAT
/// MAN ON 0 (guarded: 1 extends the RAT).</item>
/// <item>Reservoirs: FlightGear's normal fill (blue 8, green 16, yellow 15, its quantity units).</item>
/// <item>Failures (research 14 A1 contract, <c>failures.hydraulic.&lt;circuit&gt;.&lt;item&gt;</c>, 1 failed), each feeding
/// the failure input of the imported circuits (<c>systems.failures.hydraulic.*</c>, FlightGear's names).</item>
/// </list>
/// </summary>
public sealed class HydraulicPower : AircraftScript
{
    private static readonly (string Name, double Normal, string Description)[] Panel =
    [
        ("green_edp", 1, "ENG 1 PUMP pushbutton (green engine-driven pump): 1 ON, 0 OFF"),
        ("yellow_edp", 1, "ENG 2 PUMP pushbutton (yellow engine-driven pump): 1 ON, 0 OFF"),
        ("ptu", 1, "PTU pushbutton: 1 AUTO, 0 OFF"),
        ("blue_elec", 1, "BLUE ELEC PUMP pushbutton: 1 AUTO, 0 OFF"),
        ("yellow_elec", 0, "YELLOW ELEC PUMP pushbutton: 1 ON, 0 OFF"),
        ("blue_elec_ovrd", 0, "BLUE PUMP OVRD pushbutton (guarded, maintenance): 1 ON on the ground"),
        ("rat_man", 0, "RAT MAN ON pushbutton (guarded): 1 extends the RAT"),
    ];

    private static readonly (string Circuit, double Fill)[] Reservoirs = [("blue", 8), ("green", 16), ("yellow", 15)];

    private static readonly (string Item, string Fg, string Description)[] Failures =
    [
        ("blue.elec_pump", "blue_elec", "Blue electric pump"),
        ("blue.elec_pump_overheat", "blue_elec_ovht", "Blue electric pump overheat"),
        ("blue.leak", "blue_leak", "Blue circuit leak"),
        ("blue.reservoir_air_pressure_low", "blue_reservoir_air_press_lo", "Blue reservoir air pressure low"),
        ("blue.reservoir_overheat", "blue_reservoir_ovht", "Blue reservoir overheat"),
        ("green.edp", "green_edp", "Green engine-driven pump"),
        ("green.leak", "green_leak", "Green circuit leak"),
        ("green.reservoir_air_pressure_low", "green_reservoir_air_press_lo", "Green reservoir air pressure low"),
        ("green.reservoir_overheat", "green_reservoir_ovht", "Green reservoir overheat"),
        ("ptu.fault", "ptu", "Power transfer unit"),
        ("yellow.edp", "yellow_edp", "Yellow engine-driven pump"),
        ("yellow.elec_pump", "yellow_elec", "Yellow electric pump"),
        ("yellow.elec_pump_overheat", "yellow_elec_ovht", "Yellow electric pump overheat"),
        ("yellow.leak", "yellow_leak", "Yellow circuit leak"),
        ("yellow.reservoir_air_pressure_low", "yellow_reservoir_air_press_lo", "Yellow reservoir air pressure low"),
        ("yellow.reservoir_overheat", "yellow_reservoir_ovht", "Yellow reservoir overheat"),
    ];

    private readonly VarRef[] _panel = new VarRef[Panel.Length];
    private readonly VarRef[] _reservoir = new VarRef[Reservoirs.Length];
    private readonly VarRef[] _failure = new VarRef[Failures.Length];
    private readonly VarRef[] _fgFailure = new VarRef[Failures.Length];

    public override void OnLoad()
    {
        for (int i = 0; i < Panel.Length; i++)
            _panel[i] = Context.DefineVar($"controls.hydraulic.switches.{Panel[i].Name}", "bool", Panel[i].Normal, Panel[i].Description);
        for (int i = 0; i < Reservoirs.Length; i++)
            _reservoir[i] = Context.DefineVar($"systems.hydraulic.{Reservoirs[i].Circuit}_qty_input", "", Reservoirs[i].Fill,
                $"{Reservoirs[i].Circuit} reservoir fill for the imported circuits (FlightGear's quantity units)");
        for (int i = 0; i < Failures.Length; i++)
        {
            var (item, fg, description) = Failures[i];
            _failure[i] = Context.DefineVar($"failures.hydraulic.{item}", "bool", 0, description);
            _fgFailure[i] = Context.DefineVar($"systems.failures.hydraulic.{fg}", "bool", 0, "Failure input of the imported circuits (FlightGear name)");
        }
    }

    /// <summary>A new flight: the panel in its normal state, the reservoirs filled.</summary>
    public override void OnReset()
    {
        for (int i = 0; i < Panel.Length; i++)
            _panel[i].Value = Panel[i].Normal;
        for (int i = 0; i < Reservoirs.Length; i++)
            _reservoir[i].Value = Reservoirs[i].Fill;
    }

    public override void OnSimulate(double dt)
    {
        for (int i = 0; i < _failure.Length; i++)
            _fgFailure[i].Value = _failure[i].AsBool ? 1 : 0;
    }
}
