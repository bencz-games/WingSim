namespace WingSim.FlightDynamics.Propulsion;

/// <summary>
/// An engine the host can put into a defined state when it places the aircraft (any engine type: turbofan,
/// turboshaft, piston). The simulation layer uses only this, so a new engine kind needs no host change.
/// </summary>
public interface IStartableEngine
{
    /// <summary>Running at its idle with the cockpit controls in the run position (default start: engines running).</summary>
    void StartRunning();

    /// <summary>Cold and dark: rotors stopped, fuel and start controls off, temperatures at ambient.</summary>
    void SetColdAndDark();
}
