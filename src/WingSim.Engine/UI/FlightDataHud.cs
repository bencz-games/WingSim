using System.Globalization;
using System.Text;
using WingSim.Sdk.Variables;

namespace WingSim.Engine.UI;

/// <summary>
/// Text flight data readout (until the glass cockpit exists). Only reads the standard variables, so
/// it works for any aircraft package that provides them.
/// </summary>
public sealed class FlightDataHud
{
    private readonly VariableBus _bus;
    private readonly (string Name, VarHandle Handle)[] _damage;
    private readonly VarHandle _ias, _mach, _gs, _alt, _vs, _agl, _hdg, _pitch, _roll, _alpha, _nz;
    private readonly VarHandle _n1a, _n1b, _thrA, _thrB, _ffA, _ffB, _flapLever, _flap, _slat, _gearPos, _sb, _trim;
    private readonly VarHandle _parking, _brake, _fuel, _mass, _crash, _wowL, _wowR, _wowN, _stall, _toConfig, _toReason;

    private static readonly string[] FlapNames = ["UP", "1", "2", "5", "10", "15", "25", "30", "40"];

    public FlightDataHud(VariableBus bus)
    {
        _bus = bus;
        VarHandle R(string n) => bus.Resolve(n);
        _ias = R("airdata.ias_kt"); _mach = R("airdata.mach"); _gs = R("motion.groundspeed_kt");
        _alt = R("airdata.altitude_ft"); _vs = R("airdata.vs_fpm"); _agl = R("airdata.height_agl_m");
        _hdg = R("attitude.heading_deg"); _pitch = R("attitude.pitch_deg"); _roll = R("attitude.roll_deg");
        _alpha = R("airdata.alpha_deg"); _nz = R("motion.load_factor");
        _n1a = R("engines.1.n1_pct"); _n1b = R("engines.2.n1_pct");
        _thrA = R("engines.1.thrust_n"); _thrB = R("engines.2.thrust_n");
        _ffA = R("engines.1.ff_kgph"); _ffB = R("engines.2.ff_kgph");
        _flapLever = R("controls.flaps.lever"); _flap = R("surfaces.flap.L.deg"); _slat = R("surfaces.slat.L.pct");
        _gearPos = R("gear.position"); _sb = R("controls.speedbrake.lever"); _trim = R("controls.stab_trim");
        _parking = R("controls.parking_brake"); _brake = R("controls.brakes.left");
        _fuel = R("fuel.total_kg"); _mass = R("mass.total_kg"); _crash = R("damage.crashed");
        _wowL = R("gear.main.L.wow"); _wowR = R("gear.main.R.wow"); _wowN = R("gear.nose.wow");
        // Optional: packages without a stall warning system simply don't publish it.
        _stall = bus.TryResolve("warnings.stall", out var stall) ? stall : VarHandle.Invalid;
        _toConfig = bus.TryResolve("warnings.takeoff_config", out var toConfig) ? toConfig : VarHandle.Invalid;
        _toReason = bus.TryResolve("warnings.takeoff_config_reason", out var toReason) ? toReason : VarHandle.Invalid;
        _damage = bus.Variables.Where(v => v.Name.StartsWith("damage.", StringComparison.Ordinal) && v.Name != "damage.crashed" && v.Unit == "bool")
            .Select(v => (v.Name["damage.".Length..].ToUpperInvariant(), bus.Resolve(v.Name))).ToArray();
    }

    /// <summary>Rounds for display and removes negative zero ("-0.0" → "0.0").</summary>
    private static double Clean(double value, int decimals) => Math.Round(value, decimals) + 0.0;

    public void Compose(StringBuilder t)
    {
        var c = CultureInfo.InvariantCulture;
        double gear = _bus[_gearPos];
        string gearText = gear >= 0.999 ? "DOWN" : gear <= 0.001 ? "UP" : "TRANSIT";
        int detent = (int)Math.Clamp(Math.Round(_bus[_flapLever]), 0, 8);
        string wow = $"{(_bus[_wowL] > 0.5 ? "L" : "-")}{(_bus[_wowN] > 0.5 ? "N" : "-")}{(_bus[_wowR] > 0.5 ? "R" : "-")}";

        t.Append(c, $"IAS {_bus[_ias],5:0} kt   M {_bus[_mach]:0.000}   GS {_bus[_gs],4:0} kt      ");
        t.Append(c, $"ALT {_bus[_alt],6:0} ft   VS {Clean(_bus[_vs], 0),6:+0;-0;0} fpm   RA {_bus[_agl] * 3.28084,5:0} ft\n");
        t.Append(c, $"HDG {_bus[_hdg],3:000}    PITCH {Clean(_bus[_pitch], 1),5:+0.0;-0.0;0.0}   ROLL {Clean(_bus[_roll], 1),6:+0.0;-0.0;0.0}   AOA {_bus[_alpha],5:0.0}   G {_bus[_nz]:0.00}\n");
        t.Append(c, $"N1 {_bus[_n1a],5:0.0} {_bus[_n1b],5:0.0} %   THR {(_bus[_thrA] + _bus[_thrB]) / 1000,5:0.0} kN   FF {_bus[_ffA] + _bus[_ffB],5:0} kg/h   ");
        t.Append(c, $"FUEL {_bus[_fuel],6:0} kg   GW {_bus[_mass] / 1000:0.0} t\n");
        t.Append(c, $"FLAP LEVER {FlapNames[detent]} -> flaps {_bus[_flap]:0.0}°  slats {_bus[_slat]:0}%   GEAR {gearText}  [{wow}]   ");
        t.Append(c, $"SPDBRK {(_bus[_sb] > 1.05 ? "UP" : _bus[_sb] > 0.5 ? "FLT" : "DN")}   TRIM {_bus[_trim]:0.0}u");
        if (_bus[_parking] >= 0.5) t.Append("   PARK BRK");
        else if (_bus[_brake] > 0.5) t.Append("   BRAKES");
        t.Append('\n');

        if (_toConfig.IsValid && _bus[_toConfig] >= 0.5)
        {
            int reason = _toReason.IsValid ? (int)_bus[_toReason] : 0;
            t.Append(">> TAKEOFF CONFIG").Append(reason switch
            {
                1 => ": FLAPS (set take-off flaps, e.g. 5 with the 1/2 or F6/F7 keys)",
                2 => ": STAB TRIM (Home/End)",
                3 => ": SPEEDBRAKE (B)",
                4 => ": PARKING BRAKE (.)",
                _ => "",
            }).Append(" <<\n");
        }
        if (_stall.IsValid && _bus[_stall] >= 0.5)
            t.Append(">> STALL - STICK SHAKER - release back pressure <<\n");
        if (_bus[_parking] >= 0.5 && Math.Max(_bus[_n1a], _bus[_n1b]) > 40)
            t.Append(">> PARKING BRAKE SET - press . (period) to release <<\n");

        bool any = false;
        foreach (var (name, handle) in _damage)
        {
            if (_bus[handle] < 0.5)
                continue;
            t.Append(any ? ", " : "!! DAMAGE: ").Append(name);
            any = true;
        }
        if (_bus[_crash] >= 0.5)
            t.Append(any ? "  " : "").Append("!! CRASHED - simulation frozen, press R (runway) or Shift+R (approach) to restart");
        if (any || _bus[_crash] >= 0.5)
            t.Append('\n');
    }
}
