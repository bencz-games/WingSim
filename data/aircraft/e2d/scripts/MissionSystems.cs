using WingSim.Sdk.Scripting;

namespace E2D;

/// <summary>
/// Carrier and mission systems of the E-2D:
/// <list type="bullet">
/// <item>Wing fold (Grumman Sto-Wing): each outer panel turns 113.4° about one skewed hinge (model) to lie along the
/// fuselage, leading edge down. Folding is a ground operation: inhibited with weight off wheels; spreading is
/// always allowed. Transit ≈ 25 s [est].</item>
/// <item>Arresting hook: free-falls to the trail position (≈65°, model) in ≈1.5 s, hydraulically raised in ≈4 s [est].</item>
/// <item>Rotodome: turns at about 6 rpm with the radar operating (published 5–6 rpm); with the radar off it is
/// driven at ≈1 rpm (bearing lubrication) [est]; drive acceleration [est].</item>
/// </list>
/// </summary>
public sealed class MissionSystems : AircraftScript
{
    private const double FoldAngle = 113.39, FoldRate = FoldAngle / 25;  // deg, deg/s
    private const double HookDown = 65, HookDownRate = HookDown / 1.5, HookUpRate = HookDown / 4.0;
    private const double RotodomeRpm = 6, RotodomeIdleRpm = 1, RotodomeAccel = 0.5;  // rpm, rpm/s

    private VarRef _foldSwitch, _hookHandle, _radar, _wowL, _wowR, _fold, _folded, _hook, _rotodome;

    public override void OnLoad()
    {
        _foldSwitch = Context.GetVar("controls.wing_fold");
        _hookHandle = Context.GetVar("controls.tailhook");
        _radar = Context.GetVar("controls.radar");
        _wowL = Context.GetVar("gear.main.L.wow");
        _wowR = Context.GetVar("gear.main.R.wow");
        _fold = Context.DefineVar("surfaces.wing_fold.deg", "deg", 0, "Outer wing fold angle about the skewed hinge (0 spread)");
        _folded = Context.DefineVar("surfaces.wing_fold.locked_spread", "bool", 1, "Wings spread and locked");
        _hook = Context.DefineVar("gear.tailhook.deg", "deg", 0, "Arresting hook angle (0 stowed)");
        _rotodome = Context.DefineVar("radar.rotodome_rpm", "rpm", RotodomeRpm, "Rotodome speed");
    }

    public override void OnSimulate(double dt)
    {
        bool onGround = _wowL.AsBool && _wowR.AsBool;
        double fold = _fold.Value;
        double foldTarget = _foldSwitch.AsBool && onGround ? FoldAngle : 0;
        if (_foldSwitch.AsBool && !onGround)
            foldTarget = fold;                       // a fold started on the deck stops (interlock), never continues in the air
        fold += Math.Clamp(foldTarget - fold, -FoldRate * dt, FoldRate * dt);
        _fold.Value = fold;
        _folded.Value = fold < 0.01 ? 1 : 0;

        double hook = _hook.Value;
        double hookTarget = _hookHandle.AsBool ? HookDown : 0;
        hook += Math.Clamp(hookTarget - hook, -HookUpRate * dt, HookDownRate * dt);
        _hook.Value = hook;

        double rpm = _rotodome.Value;
        double rpmTarget = _radar.AsBool ? RotodomeRpm : RotodomeIdleRpm;
        rpm += Math.Clamp(rpmTarget - rpm, -RotodomeAccel * dt, RotodomeAccel * dt);
        _rotodome.Value = rpm;
    }
}
