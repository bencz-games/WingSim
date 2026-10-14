using System.Globalization;
using System.Text;
using WingSim.Engine.Input;
using WingSim.Packages;
using WingSim.Sdk.Variables;

namespace WingSim.Engine.UI;

/// <summary>
/// Text flight data readout (until the glass cockpit exists). Reads the standard variables and the package's
/// <see cref="CockpitLayout"/> (engine instruments, flap detent names), so it works for any aircraft package:
/// whatever a package does not publish (slats, speedbrake, trim, a stall warning) is simply left out.
/// Composing allocates nothing.
/// </summary>
public sealed class FlightDataHud
{
    private const int ValueWidth = 5;

    private readonly VariableBus _bus;
    private readonly CockpitLayout _cockpit;
    private readonly (string Name, VarHandle Handle)[] _damage;
    private readonly EngineItem[] _engineItems;
    private readonly VarHandle[] _n1, _throttles, _reversers, _fire;
    private readonly VarHandle _engineSelect;
    private readonly VarHandle _ias, _mach, _gs, _alt, _vs, _agl, _hdg, _pitch, _roll, _alpha, _alphaValid, _nz;
    private readonly VarHandle _flapLever, _flap, _slat, _gearPos, _sb, _trim;
    private readonly VarHandle _parking, _brake, _fuel, _mass, _crash, _wowL, _wowR, _wowN, _stall, _toConfig, _toReason;
    private readonly VarHandle _v1, _vr, _v2, _rudderTrim, _sbDeg, _columnInput;

    /// <summary>One HUD item resolved for every engine (invalid handles where an engine lacks the variable).</summary>
    private sealed record EngineItem(HudItem Item, VarHandle[] Handles);

    public FlightDataHud(VariableBus bus, CockpitLayout cockpit)
    {
        ArgumentNullException.ThrowIfNull(bus);
        ArgumentNullException.ThrowIfNull(cockpit);
        _bus = bus;
        _cockpit = cockpit;
        VarHandle R(string n) => bus.Resolve(n);
        // Optional: packages without e.g. slats, a speedbrake or a stall warning system simply don't publish them.
        VarHandle O(string n) => bus.TryResolve(n, out var h) ? h : VarHandle.Invalid;
        _ias = R("airdata.ias_kt"); _mach = R("airdata.mach"); _gs = R("motion.groundspeed_kt");
        _alt = R("airdata.altitude_ft"); _vs = R("airdata.vs_fpm"); _agl = R("airdata.height_agl_m");
        _hdg = R("attitude.heading_deg"); _pitch = R("attitude.pitch_deg"); _roll = R("attitude.roll_deg");
        _alpha = R("airdata.alpha_deg"); _alphaValid = O("airdata.alpha_valid"); _nz = R("motion.load_factor");
        _fuel = R("fuel.total_kg"); _mass = R("mass.total_kg");
        _flapLever = O("controls.flaps.lever"); _flap = O("surfaces.flap.L.deg"); _slat = O("surfaces.slat.L.pct");
        _gearPos = O("gear.position"); _sb = cockpit.HasSpeedbrake ? O("controls.speedbrake.lever") : VarHandle.Invalid;
        _trim = O("controls.stab_trim");
        _columnInput = O("controls.pitch");
        _parking = O("controls.parking_brake"); _brake = O("controls.brakes.left"); _crash = O("damage.crashed");
        _wowL = O("gear.main.L.wow"); _wowR = O("gear.main.R.wow"); _wowN = O("gear.nose.wow");
        _stall = O("warnings.stall");
        _toConfig = O("warnings.takeoff_config");
        _toReason = O("warnings.takeoff_config_reason");
        // Take-off speed bugs set by the flight setup's performance calculation (packages with take-off data).
        _rudderTrim = cockpit.RudderTrimRange > 0 ? O("controls.rudder_trim") : VarHandle.Invalid;
        _sbDeg = cockpit.HasSpeedbrake ? O("surfaces.speedbrake.deg") : VarHandle.Invalid;
        _v1 = O("fmc.takeoff.v1_kt"); _vr = O("fmc.takeoff.vr_kt"); _v2 = O("fmc.takeoff.v2_kt");

        var items = new List<EngineItem>();
        foreach (var item in cockpit.Hud)
        {
            var handles = Engines(item.Var);
            if (Array.Exists(handles, h => h.IsValid))
                items.Add(new EngineItem(item, handles));
        }
        _engineItems = [.. items];
        _n1 = Engines("engines.{n}.n1_pct");
        _throttles = Engines("controls.throttle.{n}");
        _reversers = Engines("controls.reverser.{n}");
        _fire = Engines("warnings.engine.{n}.fire");
        _engineSelect = O(Simulation.AircraftInstance.EngineSelectVariable);
        _damage = bus.Variables.Where(v => v.Name.StartsWith("damage.", StringComparison.Ordinal) && v.Name != "damage.crashed" && v.Unit == "bool")
            .Select(v => (v.Name["damage.".Length..].ToUpperInvariant(), bus.Resolve(v.Name))).ToArray();

        VarHandle[] Engines(string template)
        {
            var handles = new VarHandle[cockpit.Engines];
            for (int n = 0; n < handles.Length; n++)
                handles[n] = O(CockpitLayout.EngineVariable(template, n + 1));
            return handles;
        }
    }

    /// <summary>Rounds for display and removes negative zero ("-0.0" → "0.0").</summary>
    private static double Clean(double value, int decimals) => Math.Round(value, decimals) + 0.0;

    public void Compose(StringBuilder t)
    {
        ArgumentNullException.ThrowIfNull(t);
        // Every number goes through AppendNumber (TryFormat into a stack buffer). The interpolated StringBuilder
        // handler allocates depending on the JIT tier (boxing in Tier0/PGO-instrumented code, ToString when the
        // chunk is short), which made the zero-allocation test fail only inside the full suite.
        AppendNumber(t.Append("IAS "), _bus[_ias], "0", 5).Append(" kt   M ");
        AppendNumber(t, _bus[_mach], "0.000").Append("   GS ");
        AppendNumber(t, _bus[_gs], "0", 4).Append(" kt      ");
        AppendNumber(t.Append("ALT "), _bus[_alt], "0", 6).Append(" ft   VS ");
        AppendNumber(t, Clean(_bus[_vs], 0), "+0;-0;0", 6).Append(" fpm   RA ");
        AppendNumber(t, _bus[_agl] * 3.28084, "0", 5).Append(" ft\n");
        AppendNumber(t.Append("HDG "), _bus[_hdg], "000", 3).Append("    PITCH ");
        AppendNumber(t, Clean(_bus[_pitch], 1), "+0.0;-0.0;0.0", 5).Append("   ROLL ");
        AppendNumber(t, Clean(_bus[_roll], 1), "+0.0;-0.0;0.0", 6).Append("   AOA ");
        // The AoA as the air data computers give it: not computed below their airspeed threshold (vanes need airflow).
        if (_alphaValid.IsValid && _bus[_alphaValid] < 0.5)
            t.Append("  ---   G ");
        else
            AppendNumber(t, _bus[_alpha], "0.0", 5).Append("   G ");
        AppendNumber(t, _bus[_nz], "0.00").Append('\n');
        ComposeEngines(t);
        AppendNumber(t.Append("FUEL "), _bus[_fuel], "0", 6).Append(" kg   GW ");
        AppendNumber(t, _bus[_mass] / 1000, "0.0").Append(" t");
        if (_v1.IsValid && _vr.IsValid && _v2.IsValid && _bus[_v1] > 0)
        {
            AppendNumber(t.Append("   V1 "), _bus[_v1], "0");
            AppendNumber(t.Append("  VR "), _bus[_vr], "0");
            AppendNumber(t.Append("  V2 "), _bus[_v2], "0");
        }
        t.Append('\n');
        ComposeConfiguration(t);
        ComposeLevers(t);
        ComposeWarnings(t);
    }

    /// <summary>Engine instruments: one value per engine, or the sum, for every item of the package's HUD list.</summary>
    private void ComposeEngines(StringBuilder t)
    {
        foreach (var (item, handles) in _engineItems)
        {
            t.Append(item.Label);
            if (item.Total)
            {
                double sum = 0;
                foreach (var h in handles)
                {
                    if (h.IsValid)
                        sum += _bus[h];
                }
                AppendValue(t, sum * item.Scale, item.Format);
            }
            else
            {
                foreach (var h in handles)
                {
                    if (h.IsValid)
                        AppendValue(t, _bus[h] * item.Scale, item.Format);
                    else
                        t.Append(' ', ValueWidth - 1).Append("--"); // " " + "   --": this engine lacks the variable
                }
            }
            if (item.Unit.Length > 0)
                t.Append(' ').Append(item.Unit);
            t.Append("   ");
        }
    }

    /// <summary>" value", right-aligned in <see cref="ValueWidth"/> characters.</summary>
    private static void AppendValue(StringBuilder t, double value, string format) =>
        AppendNumber(t.Append(' '), value, format, ValueWidth);

    /// <summary>A number in a package-given (or fixed) format, right-aligned in <paramref name="width"/>, without allocating.</summary>
    private static StringBuilder AppendNumber(StringBuilder t, double value, string format, int width = 0)
    {
        Span<char> buffer = stackalloc char[32];
        if (!value.TryFormat(buffer, out int written, format, CultureInfo.InvariantCulture))
            return t.Append('#', Math.Max(width, 1));
        if (written < width)
            t.Append(' ', width - written);
        return t.Append(buffer[..written]);
    }

    /// <summary>Flaps, gear, speedbrake, trim and brakes: only what the package has.</summary>
    private void ComposeConfiguration(StringBuilder t)
    {
        bool first = true;
        void Separator(StringBuilder sb)
        {
            if (!first)
                sb.Append("   ");
            first = false;
        }

        if (_flapLever.IsValid)
        {
            Separator(t);
            t.Append("FLAP LEVER ").Append(_cockpit.FlapName(_bus[_flapLever]));
            if (_flap.IsValid)
                AppendNumber(t.Append(" -> flaps "), _bus[_flap], "0.0").Append('°');
            if (_slat.IsValid)
                AppendNumber(t.Append("  slats "), _bus[_slat], "0").Append('%');
        }
        if (_gearPos.IsValid)
        {
            Separator(t);
            double gear = _bus[_gearPos];
            t.Append("GEAR ").Append(gear >= 0.999 ? "DOWN" : gear <= 0.001 ? "UP" : "TRANSIT");
        }
        if (_wowL.IsValid || _wowN.IsValid || _wowR.IsValid)
        {
            if (_gearPos.IsValid)
                t.Append("  ");
            else
                Separator(t);
            t.Append('[').Append(Wow(_wowL, 'L')).Append(Wow(_wowN, 'N')).Append(Wow(_wowR, 'R')).Append(']');
        }
        if (_sb.IsValid)
        {
            Separator(t);
            t.Append("SPDBRK ").Append(_bus[_sb] > 1.05 ? "UP" : _bus[_sb] > 0.5 ? "FLT DET" : _bus[_sb] < -0.5 ? "ARM" : "DN");
            if (_sbDeg.IsValid && _bus[_sbDeg] >= 0.5)
                AppendNumber(t.Append(' '), _bus[_sbDeg], "0").Append('°');
        }
        if (_columnInput.IsValid)
        {
            // The pilot's held column input (pull +, push −): with the keyboard in hold mode it stays where the keys
            // left it, so it has to be visible.
            Separator(t);
            double col = Math.Round(_bus[_columnInput] * 100);
            t.Append("COL ");
            if (col != 0)
                t.Append(col > 0 ? '+' : '-');
            AppendNumber(t, Math.Abs(col), "0").Append(" %");
        }
        if (_trim.IsValid)
        {
            Separator(t);
            AppendNumber(t.Append("TRIM "), _bus[_trim], "0.0").Append(_cockpit.TrimUnit);
        }
        if (_rudderTrim.IsValid && Math.Abs(_bus[_rudderTrim]) >= 0.05)
        {
            Separator(t);
            double rt = _bus[_rudderTrim];
            AppendNumber(t.Append("RUD TRIM "), Math.Abs(rt), "0.0").Append(rt < 0 ? 'L' : 'R');
        }
        if (_parking.IsValid && _bus[_parking] >= 0.5) t.Append("   PARK BRK");
        else if (_brake.IsValid && _bus[_brake] > 0.5) t.Append("   BRAKES");
        t.Append('\n');
    }

    /// <summary>
    /// Thrust levers (research 14 A1 §2.4): each lever's position, its detent name where the package has detents and
    /// the lever sits in one, REV with the reverse lever up, and the engine selection of the keys when it is not "all".
    /// </summary>
    private void ComposeLevers(StringBuilder t)
    {
        bool any = false;
        foreach (var h in _throttles)
            any |= h.IsValid;
        if (!any)
            return;
        var levers = _cockpit.ThrustLevers;
        t.Append("THR LVR");
        for (int i = 0; i < _throttles.Length; i++)
        {
            var h = _throttles[i];
            if (!h.IsValid)
            {
                t.Append("   --");
                continue;
            }
            if (_reversers[i].IsValid && _bus[_reversers[i]] > 0.01)
            {
                AppendNumber(t.Append(" REV"), _bus[_reversers[i]] * 100, "0", 3);
                continue;
            }
            int detent = levers.DetentAt(_bus[h]);
            if (detent >= 0)
                t.Append(' ').Append(levers.DetentNames[detent]);
            else
                AppendNumber(t.Append(' '), _bus[h] * 100, "0", 4);
        }
        if (levers.DetentCount == 0)
            t.Append(" %");
        int mask = _engineSelect.IsValid ? (int)_bus[_engineSelect] : 0;
        if (mask != 0)
        {
            t.Append("   SEL ENG ");
            bool first = true;
            for (int i = 0; i < _throttles.Length; i++)
            {
                if ((mask & (1 << i)) == 0)
                    continue;
                if (!first)
                    t.Append('+');
                AppendNumber(t, i + 1, "0");
                first = false;
            }
        }
        t.Append('\n');
    }

    private char Wow(VarHandle h, char name) => h.IsValid && _bus[h] > 0.5 ? name : '-';

    private void ComposeWarnings(StringBuilder t)
    {
        if (_toConfig.IsValid && _bus[_toConfig] >= 0.5)
        {
            int reason = _toReason.IsValid ? (int)_bus[_toReason] : 0;
            t.Append(">> TAKEOFF CONFIG").Append(reason switch
            {
                1 => ": FLAPS (set take-off flaps with the 1/2 or F6/F7 keys)",
                2 => ": STAB TRIM (Home/End)",
                3 => ": SPEEDBRAKE not DOWN (Shift+B)",
                4 => ": PARKING BRAKE (.)",
                _ => "",
            }).Append(" <<\n");
        }
        if (_stall.IsValid && _bus[_stall] >= 0.5)
            t.Append(">> STALL - STICK SHAKER - release back pressure <<\n");
        for (int i = 0; i < _fire.Length; i++)
        {
            if (_fire[i].IsValid && _bus[_fire[i]] >= 0.5)
                AppendNumber(t.Append(">> FIRE ENG "), i + 1, "0").Append(" - fire switch: pause menu > Engines <<\n");
        }
        if (_parking.IsValid && _bus[_parking] >= 0.5 && ThrustSet())
            t.Append(">> PARKING BRAKE SET - press . (period) to release <<\n");
        // 737 SPEEDBRAKES EXTENDED light: the lever beyond ARMED in flight.
        bool airborne = (!_wowL.IsValid || _bus[_wowL] < 0.5) && (!_wowR.IsValid || _bus[_wowR] < 0.5);
        if (_sb.IsValid && _bus[_sb] > 0.5 && airborne)
            t.Append(">> SPEEDBRAKES EXTENDED - idle thrust for full effect; Shift+B to retract <<\n");

        bool any = false;
        foreach (var (name, handle) in _damage)
        {
            if (_bus[handle] < 0.5)
                continue;
            t.Append(any ? ", " : "!! DAMAGE: ").Append(name);
            any = true;
        }
        bool crashed = _crash.IsValid && _bus[_crash] >= 0.5;
        if (crashed)
            t.Append(any ? "  " : "").Append("!! CRASHED - simulation frozen, press R (runway) or Shift+R (approach) to restart");
        if (any || crashed)
            t.Append('\n');
    }

    /// <summary>
    /// Take-off thrust against the parking brake: any engine above 40 % N1, or (engines without an N1, e.g.
    /// turboprops) any thrust lever beyond 20 % of its travel.
    /// </summary>
    private bool ThrustSet()
    {
        bool hasN1 = false;
        foreach (var h in _n1)
        {
            if (!h.IsValid)
                continue;
            hasN1 = true;
            if (_bus[h] > 40)
                return true;
        }
        if (hasN1)
            return false;
        foreach (var h in _throttles)
        {
            if (h.IsValid && _bus[h] > 0.2)
                return true;
        }
        return false;
    }
}
