using WingSim.Sdk.Scripting;

namespace B737Max8;

/// <summary>
/// Fuel quantity alerts of the 737 MAX upper display (FCOM 12, Fuel: EICAS-style fuel indications):
/// <list type="bullet">
/// <item>IMBAL (<c>warnings.fuel_imbal</c>): main tanks 1 and 2 differ by more than 453 kg (1 000 lb, the FCOM
/// limitation the package declares as <c>mass.imbalance</c> "main"); it stays until the imbalance is back under 91 kg
/// (200 lb) [FCOM; hysteresis as published for the 737NG].</item>
/// <item>LOW (<c>warnings.fuel_low.1</c>, <c>.2</c>): a main tank below 453 kg; it stays until the tank holds more than
/// 907 kg [FCOM, 737NG figures].</item>
/// </list>
/// The imbalance itself (right minus left) and its limit come from the mass model (<c>fuel.imbalance.main.*</c>);
/// the rolling moment of a heavy wing is physical (the tanks are point masses in the CG).
/// </summary>
public sealed class FuelIndication : AircraftScript
{
    private const double ImbalanceClearKg = 91;   // 200 lb
    private const double LowSetKg = 453;          // 1 000 lb
    private const double LowClearKg = 907;        // 2 000 lb

    private VarRef _imbalance, _limit, _left, _right;
    private VarRef _imbal, _low1, _low2;

    public override void OnLoad()
    {
        _imbalance = Context.GetVar("fuel.imbalance.main.kg");
        _limit = Context.GetVar("fuel.imbalance.main.limit_kg");
        _left = Context.GetVar("fuel.left.kg");
        _right = Context.GetVar("fuel.right.kg");
        _imbal = Context.DefineVar("warnings.fuel_imbal", "bool", 0, "IMBAL: main tank imbalance over 453 kg (until under 91 kg)");
        _low1 = Context.DefineVar("warnings.fuel_low.1", "bool", 0, "LOW: main tank 1 under 453 kg (until over 907 kg)");
        _low2 = Context.DefineVar("warnings.fuel_low.2", "bool", 0, "LOW: main tank 2 under 453 kg (until over 907 kg)");
    }

    public override void OnReset()
    {
        _imbal.AsBool = false;
        _low1.AsBool = _low2.AsBool = false;
    }

    public override void OnSimulate(double dt)
    {
        double imbalance = Math.Abs(_imbalance.Value);
        _imbal.AsBool = imbalance > _limit.Value || (_imbal.AsBool && imbalance > ImbalanceClearKg);
        _low1.AsBool = _left.Value < LowSetKg || (_low1.AsBool && _left.Value <= LowClearKg);
        _low2.AsBool = _right.Value < LowSetKg || (_low2.AsBool && _right.Value <= LowClearKg);
    }
}
