using WingSim.Sdk.Scripting;

namespace B737Max8;

/// <summary>
/// Engine fire protection (737 FCOM 8.20): a detection loop per engine, the engine fire warning (light in the fire
/// switch, master FIRE WARN lights and the fire bell), the engine fire switches and two extinguisher bottles that either
/// switch can discharge into its nacelle.
/// <list type="bullet">
/// <item>The fire itself is the failure <c>failures.engine.N.fire</c>, owned by the engine component (research 14 A1
/// §3.1); this script is what the airplane does about it: detect, warn, shut the fuel off, put it out.</item>
/// <item>Pulling the fire switch (<c>controls.engine.N.fire_handle</c> = 1) closes the engine fuel shutoff valve (the
/// engine reads it through <c>fuelShutoffVar</c>), so the engine runs down whatever the start lever says.</item>
/// <item>Rotating a pulled switch (<c>controls.engine.N.fire_discharge</c> 1 = left bottle, 2 = right bottle; the switch
/// springs back) discharges that bottle into the nacelle if it is still full. When the agent has spread (discharge
/// time), the fire goes out with a probability per bottle that is higher with the fuel shut off [est]; a fire that
/// survives the first bottle needs the second (the FCOM's "if the warning persists after 30 s, discharge the other
/// bottle").</item>
/// <item>The bell sounds with any new fire warning; <c>controls.fire.bell_cutout</c> (momentary) silences it until the
/// next one.</item>
/// </list>
/// The chance of success is drawn from a hash of the step count and the engine, so the same flight repeats bit for bit.
/// </summary>
public sealed class EngineFire : AircraftScript
{
    private const int Engines = 2;
    private const double DetectionDelay = 1.0;      // s, loop response time to a nacelle fire [est]
    private const double DischargeTime = 2.0;       // s, bottle emptied and the agent spread in the nacelle [est]
    private const double SuccessFuelOff = 0.9;      // per bottle, fuel shut off [est]
    private const double SuccessFuelOn = 0.25;      // per bottle, fuel still burning [est]

    private readonly VarRef[] _fire = new VarRef[Engines], _warning = new VarRef[Engines], _handle = new VarRef[Engines];
    private readonly VarRef[] _discharge = new VarRef[Engines], _fuelControl = new VarRef[Engines];
    private readonly double[] _detected = new double[Engines], _agentTimer = new double[Engines];
    private readonly bool[] _warned = new bool[Engines];
    private VarRef _bottleL, _bottleR, _bell, _bellCutout;
    private bool _bellSilenced;
    private ulong _steps;

    public override void OnLoad()
    {
        for (int i = 0; i < Engines; i++)
        {
            int n = i + 1;
            _fire[i] = Context.GetVar($"failures.engine.{n}.fire");
            _fuelControl[i] = Context.GetVar($"controls.engine.{n}.fuel_control");
            _warning[i] = Context.DefineVar($"warnings.engine.{n}.fire", "bool", 0, $"Engine {n} fire warning (fire switch light, FIRE WARN)");
            _handle[i] = Context.DefineVar($"controls.engine.{n}.fire_handle", "bool", 0, $"Engine {n} fire switch: 0 in, 1 pulled (fuel shutoff closed)");
            _discharge[i] = Context.DefineVar($"controls.engine.{n}.fire_discharge", "enum", 0,
                $"Engine {n} fire switch rotation: 0 centre, 1 left (discharge bottle L), 2 right (bottle R); springs back to 0");
        }
        _bottleL = Context.DefineVar("fire.bottle.L.discharged", "bool", 0, "Left engine fire bottle discharged (BOTTLE DISCHARGE light)");
        _bottleR = Context.DefineVar("fire.bottle.R.discharged", "bool", 0, "Right engine fire bottle discharged (BOTTLE DISCHARGE light)");
        _bell = Context.DefineVar("warnings.fire_bell", "bool", 0, "Fire bell and master FIRE WARN lights");
        _bellCutout = Context.DefineVar("controls.fire.bell_cutout", "bool", 0, "FIRE WARN light / bell cutout (momentary)");
    }

    public override void OnReset()
    {
        for (int i = 0; i < Engines; i++)
        {
            _detected[i] = 0;
            _agentTimer[i] = 0;
            _warned[i] = false;
            _warning[i].Value = 0;
            _handle[i].Value = 0;
            _discharge[i].Value = 0;
        }
        _bottleL.Value = 0;
        _bottleR.Value = 0;
        _bell.Value = 0;
        _bellCutout.Value = 0;
        _bellSilenced = false;
        _steps = 0;
    }

    public override void OnSimulate(double dt)
    {
        _steps++;
        if (_bellCutout.AsBool)
        {
            _bellSilenced = true;
            _bellCutout.Value = 0;
        }
        bool anyWarning = false, newWarning = false;
        for (int i = 0; i < Engines; i++)
        {
            bool burning = _fire[i].AsBool;
            _detected[i] = burning ? _detected[i] + dt : 0;
            bool warning = _detected[i] >= DetectionDelay;
            newWarning |= warning && !_warned[i];
            _warned[i] = warning;
            _warning[i].Value = warning ? 1 : 0;
            anyWarning |= warning;

            // Rotating a pulled switch fires the selected bottle (if it is still full); the switch springs back.
            int rotation = (int)Math.Round(_discharge[i].Value);
            if (rotation != 0)
            {
                var bottle = rotation == 1 ? _bottleL : _bottleR;
                if (_handle[i].AsBool && !bottle.AsBool && rotation is 1 or 2)
                {
                    bottle.Value = 1;
                    _agentTimer[i] = DischargeTime;
                }
                _discharge[i].Value = 0;
            }
            if (_agentTimer[i] > 0)
            {
                _agentTimer[i] -= dt;
                if (_agentTimer[i] <= 0 && burning)
                {
                    bool fuelOff = _handle[i].AsBool || !_fuelControl[i].AsBool;
                    if (Uniform(_steps, (ulong)i) < (fuelOff ? SuccessFuelOff : SuccessFuelOn))
                        _fire[i].Value = 0; // the agent put the fire out
                }
            }
        }
        if (newWarning)
            _bellSilenced = false;
        _bell.Value = anyWarning && !_bellSilenced ? 1 : 0;
    }

    /// <summary>Uniform (0, 1) from the step count and the engine (SplitMix64 finaliser): repeatable, allocation free.</summary>
    private static double Uniform(ulong step, ulong engine)
    {
        ulong z = step * 0x9E3779B97F4A7C15UL ^ (engine + 1) * 0xD1B54A32D192ED03UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        z ^= z >> 31;
        return ((z >> 11) + 0.5) * (1.0 / 9007199254740992.0);
    }
}
