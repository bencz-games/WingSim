using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.Environment.Atmosphere;
using WingSim.FlightDynamics.Executive;
using WingSim.FlightDynamics.Initialization;
using WingSim.Physics.RigidBody;
using WingSim.Sdk.Variables;

namespace WingSim.FlightDynamics.Propulsion;

/// <summary>
/// Supercharged spark-ignition piston engine (R-4360 class) driving a <see cref="PropellerComponent"/>.
/// <para>
/// Air path: ram-recovered inlet → carburettor (heat raises the charge temperature) → throttle valve →
/// engine-driven centrifugal supercharger, two gear ratios (Euler work σU², adiabatic efficiency) → manifold.
/// The manifold pressure (MAP) is what the throttle, the blower gear, rpm and altitude produce. Air mass flow =
/// η_v·ρ_manifold·V_d·rpm/120 (four-stroke); indicated power = air flow × FAR_st × LHV × η_i × mixture factor
/// (power versus equivalence ratio φ, peak at best power φ ≈ 1.15 — Taylor, <i>The Internal-Combustion Engine in
/// Theory and Practice</i>, vol. 1, ch. 2; the same correlation JSBSim's <c>FGPiston</c> tabulates against
/// air/fuel ratio); brake power = indicated − friction (FMEP) − supercharger drive. The indicated efficiency is
/// calibrated at load so the rated power comes out at the rated rpm, MAP and mixture (SL, ISA). An optional
/// exhaust turbosupercharger with intercooler regulates the carburettor deck pressure up to its critical altitude.
/// Fuel flow = air flow × φ × FAR_st, so BSFC follows the mixture lever. Magnetos, starter and a cylinder-head
/// temperature lag complete the cockpit picture.
/// </para>
/// </summary>
public sealed class PistonComponent : FlightComponent, ITrimmablePropulsion, IStartableEngine
{
    private const double CpAir = 1005, KAir = 0.4 / 1.4, Gas = StandardAtmosphere.GasConstant;
    private const double CelsiusOffset = 273.15;

    private readonly PistonDefinition _def;
    private readonly Vec3d _position, _direction;
    private readonly LookupTable1D _mixture, _mixturePower;
    private readonly double _displacement;   // m³
    private readonly double _propRatedRpm;
    private double _indicatedEfficiency = 0.4;

    private VariableBus _bus = null!;
    private PropellerShaft.DriverHandles _shaft;
    private VarHandle _throttle, _mixtureLever, _propLever, _blower, _carbHeat, _magnetos, _starter, _feather, _feed;
    private VarHandle _outState, _outRunning, _outRpm, _outRpmPct, _outMap, _outPower, _outTorque, _outFf, _outBsfc,
        _outCht, _outThrust, _outPhi, _outBlower, _outCarbTemp;

    private bool _running = true;
    private double _map, _power, _fuelFlow, _torque, _phi, _cht = double.NaN, _carbTemp, _exhaustThrust;
    private int _blowerGear;

    public PistonComponent(PistonDefinition def) : base(def.Name)
    {
        ArgumentNullException.ThrowIfNull(def);
        _def = def;
        _position = Vec(def.Position);
        _direction = Vec(def.Direction).Normalized();
        _mixture = Table(def.MixtureSchedule, "mixtureSchedule");
        _mixturePower = Table(def.MixturePower, "mixturePower");
        _displacement = def.Displacement / 1000;
        _propRatedRpm = def.RatedRpm * def.GearRatio;
        Calibrate();
    }

    private LookupTable1D Table(List<double[]> rows, string what) => rows is { Count: >= 2 }
        ? new LookupTable1D(rows.Select(r => r[0]).ToArray(), rows.Select(r => r[1]).ToArray())
        : throw new Packages.PackageException($"propulsion.piston '{Name}': {what} needs at least two points.");

    public PistonDefinition Definition => _def;
    public bool Running => _running;

    /// <summary>Brake power, hp.</summary>
    public double Horsepower => _power * Units.WattsToHorsepower;

    /// <summary>Manifold pressure, inHg.</summary>
    public double ManifoldPressure => _map * Units.PascalToInHg;

    public override double FuelFlow => _fuelFlow;

    /// <inheritdoc/>
    public bool HoldSteadyState { get; set; }

    /// <inheritdoc/>
    public VarHandle ThrottleHandle => _throttle;

    public override void Bind(VariableBus bus)
    {
        _bus = bus;
        int n = _def.Index;
        _shaft = PropellerShaft.RegisterDriver(bus, n, Name, _propRatedRpm, ReflectedInertia);
        _throttle = bus.Register(_def.ThrottleVar, "ratio");
        _mixtureLever = Optional(_def.MixtureVar, "ratio", 1);
        _propLever = Optional(_def.PropLeverVar, "ratio", 1);
        _blower = Optional(_def.BlowerVar, "enum", 0);
        _carbHeat = Optional(_def.CarbHeatVar, "bool", 0);
        _magnetos = Optional(_def.MagnetoVar, "enum", 3);
        _starter = Optional(_def.StarterVar, "bool", 0);
        _feather = Optional(_def.FeatherVar, "bool", 0);

        string p = $"engines.{n}.";
        _feed = bus.Register(p + "fuel_feed", "bool", 1);
        _outState = bus.Register(p + "state", "enum", 3, Name, "0 off, 1 cranking, 3 running, 4 shutdown, 6 windmilling");
        _outRunning = bus.Register(p + "running", "bool", 1, Name);
        _outRpm = bus.Register(p + "rpm", "rpm", _def.RatedRpm, Name, "Crankshaft speed");
        _outRpmPct = bus.Register(p + "rpm_pct", "%", 100, Name);
        _outMap = bus.Register(p + "map_inhg", "inHg", 29.92, Name, "Manifold pressure");
        _outPower = bus.Register(p + "bhp", "hp", 0, Name, "Brake horsepower");
        _outTorque = bus.Register(p + "torque_nm", "N·m", 0, Name, "Torque at the propeller shaft");
        _outFf = bus.Register(p + "ff_kgph", "kg/h", 0, Name);
        _outBsfc = bus.Register(p + "bsfc", "lb/hp/h", 0, Name);
        _outCht = bus.Register(p + "cht_c", "°C", 15, Name, "Cylinder head temperature");
        _outThrust = bus.Register(p + "thrust_n", "N", 0, Name, "Propeller + exhaust thrust");
        _outPhi = bus.Register(p + "equivalence_ratio", "", 0, Name, "Fuel/air ratio over stoichiometric");
        _outBlower = bus.Register(p + "blower", "enum", 0, Name, "Supercharger gear in use: 0 low, 1 high");
        _outCarbTemp = bus.Register(p + "carb_temp_c", "°C", 15, Name, "Carburettor air temperature");
    }

    private double ReflectedInertia => _def.RotorInertia / (_def.GearRatio * _def.GearRatio);

    private VarHandle Optional(string name, string unit, double initial) =>
        string.IsNullOrEmpty(name) ? VarHandle.Invalid : _bus.Register(name, unit, initial);

    /// <inheritdoc/>
    public override void Reset()
    {
        _running = true;
        _map = _power = _fuelFlow = _torque = _phi = _carbTemp = _exhaustThrust = 0;
        _cht = double.NaN;
        _blowerGear = 0;
    }

    /// <inheritdoc/>
    public void StartRunning()
    {
        _running = true;
        if (_bus is null)
            return;
        if (_magnetos.IsValid) _bus[_magnetos] = 3;
        if (_mixtureLever.IsValid && _bus[_mixtureLever] < 0.05) _bus[_mixtureLever] = 1;
    }

    /// <inheritdoc/>
    public void SetColdAndDark()
    {
        _running = false;
        _power = _fuelFlow = _torque = 0;
        _cht = double.NaN;
        if (_bus is null)
            return;
        if (_magnetos.IsValid) _bus[_magnetos] = 0;
        if (_mixtureLever.IsValid) _bus[_mixtureLever] = 0;
        if (_throttle.IsValid) _bus[_throttle] = 0;
        _bus[_shaft.Torque] = 0;
    }

    public override void PreStep(StepContext env, in RigidBodyState state)
    {
        var air = env.Air;
        bool hold = HoldSteadyState;
        _bus[_shaft.HoldSteady] = hold ? 1 : 0;
        double propLever = _propLever.IsValid ? Math.Clamp(_bus[_propLever], 0, 1) : 1;
        double rpmSet = _def.MinGovernedRpm + (_def.MaxGovernedRpm - _def.MinGovernedRpm) * propLever;
        double rpm = hold && _running ? rpmSet : _bus[_shaft.PropRpm] / _def.GearRatio;

        int magnetos = _magnetos.IsValid ? (int)Math.Round(Math.Clamp(_bus[_magnetos], 0, 3)) : 3;
        double lever = _mixtureLever.IsValid ? Math.Clamp(_bus[_mixtureLever], 0, 1) : 1;
        _phi = _mixture.Evaluate(lever);
        bool fed = env.FuelAvailable && _bus[_feed] >= 0.5;
        bool cranking = _starter.IsValid && _bus[_starter] >= 0.5;
        double factor = _mixturePower.Evaluate(_phi);
        bool canFire = magnetos > 0 && fed && factor > 0;
        _running = canFire && (rpm >= _def.FiringRpm || (cranking && rpm > 0.3 * _def.FiringRpm));
        _blowerGear = _blower.IsValid && _bus[_blower] >= 0.5 ? 1 : 0;
        bool carbHeat = _carbHeat.IsValid && _bus[_carbHeat] >= 0.5;

        double throttle = Math.Clamp(_bus[_throttle], 0, 1);
        Performance(air, env.TrueAirspeed, rpm, throttle, _blowerGear, carbHeat, _phi, _running, magnetos,
            out _map, out _power, out double airFlow, out _carbTemp);
        _fuelFlow = _running ? airFlow * _phi * _def.StoichiometricFuelAir : 0;

        double omega = Math.Max(rpm, 0.02 * _def.RatedRpm) * Units.RpmToRadPerSec;
        double starter = cranking ? _def.StarterTorque * Math.Max(0, 1 - rpm / _def.StarterFreeRpm) : 0;
        _torque = (_power / omega + starter) / _def.GearRatio;
        _bus[_shaft.Torque] = _torque;
        _bus[_shaft.Inertia] = ReflectedInertia;
        bool feather = _feather.IsValid && _bus[_feather] >= 0.5;
        _bus[_shaft.Mode] = (double)(feather ? PropellerMode.Feather : PropellerMode.Governing);
        _bus[_shaft.RpmCommand] = rpmSet * _def.GearRatio;
        _exhaustThrust = _running ? Math.Max(0, _power) * Units.WattsToHorsepower * _def.ExhaustThrustPerHp : 0;

        // Cylinder head temperature: rises with power, falls with cooling air (∝ √q̄ through the cowl) [est].
        double oat = air.Temperature - CelsiusOffset;
        double rated = _def.RatedPower * Units.HorsepowerToWatts;
        double cooling = 0.7 + 0.3 * Math.Min(1.5, env.TrueAirspeed / 80);
        double chtTarget = oat + (_def.ChtRated - 15) * Math.Max(0, _power) / rated / cooling * (_running ? 1 : 0)
                           * (_phi > 1.0 ? 1 - 0.4 * (_phi - 1.0) : 1); // rich mixture cools the cylinders
        _cht = double.IsNaN(_cht) || hold ? chtTarget : MathUtil.FirstOrderLag(_cht, chtTarget, _def.ChtTau, env.Dt);
        _bus[_outFf] = _fuelFlow * 3600;
    }

    /// <summary>Induction, air flow and brake power at a given rpm and lever setting.</summary>
    private void Performance(in AtmosphereSample air, double tas, double rpm, double throttle, int gear, bool carbHeat,
        double phi, bool firing, int magnetos, out double map, out double brake, out double airFlow, out double carbTemp)
    {
        rpm = Math.Max(rpm, 0);
        double ram = air.Pressure + _def.RamRecovery * 0.5 * air.Density * tas * tas;
        double t1 = air.Temperature + 0.5 * tas * tas / CpAir * _def.RamRecovery;
        if (_def.TurboMaxPressureRatio > 1)
        {
            // Exhaust-driven turbosupercharger: the regulator holds the carburettor deck pressure up to the critical
            // altitude (turbine at its limit); the intercooler removes most of the compression heat.
            double deck = Math.Min(ram * _def.TurboMaxPressureRatio, Math.Max(ram, _def.TurboDeckPressure * Units.InHgToPascal));
            double turboRise = t1 * (Math.Pow(deck / ram, KAir) - 1) / _def.BlowerEfficiency;
            t1 += turboRise * (1 - _def.IntercoolerEffectiveness);
            ram = deck;
        }
        t1 += carbHeat ? _def.CarbHeatRise : 0;
        carbTemp = t1 - CelsiusOffset;
        double valve = _def.ThrottleMinimum + (1 - _def.ThrottleMinimum) * Math.Sin(0.5 * Math.PI * throttle);
        double p1 = ram * valve;
        double ratio = _def.BlowerRatios[Math.Min(gear, _def.BlowerRatios.Length - 1)];
        double tip = Math.PI * _def.ImpellerDiameter * rpm * ratio / 60;
        double work = _def.SlipFactor * tip * tip;                      // J/kg, Euler work
        double rise = work / CpAir;
        double pr = Math.Pow(1 + _def.BlowerEfficiency * rise / t1, 1 / KAir);
        map = p1 * pr;
        double tm = t1 + rise;
        double rho = map / (Gas * tm);
        airFlow = _def.VolumetricEfficiency * rho * _displacement * rpm / 120;
        double indicated = firing ? airFlow * _def.StoichiometricFuelAir * _def.FuelHeatingValue * _indicatedEfficiency
                                    * _mixturePower.Evaluate(phi) * (magnetos == 3 ? 1 : _def.SingleMagnetoFactor) : 0;
        double k = rpm / 1000;
        var f = _def.FrictionMep;
        double fmep = (f[0] + f[1] * k + f[2] * k * k) * 1000 * (rpm > 0 ? 1 : 0);
        double friction = fmep * _displacement * rpm / 120;
        double blower = airFlow * work;
        brake = indicated - friction - blower;
    }

    /// <summary>Indicated efficiency so the rated power comes out at the rated rpm, MAP and mixture (SL ISA).</summary>
    private void Calibrate()
    {
        var sl = new AtmosphereSample(StandardAtmosphere.SeaLevelTemperature, StandardAtmosphere.SeaLevelPressure,
            StandardAtmosphere.SeaLevelDensity, AirDataRelations.SeaLevelSpeedOfSound, 1.7894e-5);
        double target = _def.RatedManifoldPressure * Units.InHgToPascal;
        double phi = _mixture.Evaluate(_def.RatedMixture);
        // Throttle that gives the rated MAP in low blower.
        double lo = 0, hi = 1;
        for (int i = 0; i < 50; i++)
        {
            double mid = 0.5 * (lo + hi);
            Performance(sl, 0, _def.RatedRpm, mid, 0, false, phi, false, 3, out double map, out _, out _, out _);
            if (map < target) lo = mid; else hi = mid;
        }
        _indicatedEfficiency = 1;
        Performance(sl, 0, _def.RatedRpm, 0.5 * (lo + hi), 0, false, phi, true, 3, out _, out double brakeAtUnity, out double flow, out _);
        double friction = flow * _def.StoichiometricFuelAir * _def.FuelHeatingValue * _mixturePower.Evaluate(phi) - brakeAtUnity;
        double needed = _def.RatedPower * Units.HorsepowerToWatts + friction;
        _indicatedEfficiency = needed / (flow * _def.StoichiometricFuelAir * _def.FuelHeatingValue * _mixturePower.Evaluate(phi));
        if (!(_indicatedEfficiency > 0.1 && _indicatedEfficiency < 0.6))
            throw new Packages.PackageException($"propulsion.piston '{Name}': rated power needs an indicated efficiency of {_indicatedEfficiency:0.00} (check displacement, MAP and rpm).");
    }

    /// <summary>Indicated thermal efficiency the calibration found.</summary>
    public double IndicatedEfficiency => _indicatedEfficiency;

    /// <summary>
    /// Brake power (hp), manifold pressure (inHg) and fuel flow (kg/h) at a steady condition without running the
    /// simulation (performance charts and tests).
    /// </summary>
    public (double Horsepower, double ManifoldPressure, double FuelFlowKgph) Evaluate(in AtmosphereSample air, double tas, double rpm,
        double throttle, int blowerGear, bool carbHeat, double mixtureLever)
    {
        double phi = _mixture.Evaluate(Math.Clamp(mixtureLever, 0, 1));
        bool firing = _mixturePower.Evaluate(phi) > 0;
        Performance(air, tas, rpm, throttle, blowerGear, carbHeat, phi, firing, 3, out double map, out double brake, out double flow, out _);
        return (brake * Units.WattsToHorsepower, map * Units.PascalToInHg, firing ? flow * phi * _def.StoichiometricFuelAir * 3600 : 0);
    }

    public override void AddLoads(in LoadContext ctx, ref Wrench loads, bool isFirstStage) =>
        loads.AddForceAtPoint(_direction * _exhaustThrust, ctx.FromCg(_position));

    public override void PostStep(StepContext env, in RigidBodyState state)
    {
        double rpm = _bus[_shaft.PropRpm] / _def.GearRatio;
        double hp = _power * Units.WattsToHorsepower;
        bool cranking = _starter.IsValid && _bus[_starter] >= 0.5;
        _bus[_outState] = _running ? 3 : cranking ? 1 : rpm > 10 ? (env.HeightAboveGround > 5 ? 6 : 4) : 0;
        _bus[_outRunning] = _running ? 1 : 0;
        _bus[_outRpm] = rpm;
        _bus[_outRpmPct] = rpm / _def.RatedRpm * 100;
        _bus[_outMap] = _map * Units.PascalToInHg;
        _bus[_outPower] = hp;
        _bus[_outTorque] = _torque;
        _bus[_outFf] = _fuelFlow * 3600;
        _bus[_outBsfc] = hp > 10 ? _fuelFlow * 3600 * Units.KgToPounds / hp : 0;
        _bus[_outCht] = _cht;
        _bus[_outThrust] = _bus[_shaft.PropThrust] + _exhaustThrust;
        _bus[_outPhi] = _phi;
        _bus[_outBlower] = _blowerGear;
        _bus[_outCarbTemp] = _carbTemp;
    }
}
