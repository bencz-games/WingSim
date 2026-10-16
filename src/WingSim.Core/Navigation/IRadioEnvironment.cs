using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;

namespace WingSim.Core.Navigation;

/// <summary>What a radio navigation station transmits.</summary>
public enum NavaidKind : byte
{
    /// <summary>VHF omnidirectional range (108–117.95 MHz): the magnetic radial from the station.</summary>
    Vor,

    /// <summary>Distance measuring equipment (UHF, paired with a VHF frequency): slant range to the station.</summary>
    Dme,

    /// <summary>Non-directional beacon (190–1750 kHz): bearing to the station by a loop antenna (ADF).</summary>
    Ndb,

    /// <summary>ILS localizer (108.10–111.95 MHz, odd tenths): lateral deviation from the runway course.</summary>
    Localizer,

    /// <summary>ILS glide slope (UHF, paired with the localizer frequency): vertical deviation from the glide path.</summary>
    GlideSlope,
}

/// <summary>The receiver band a tuned frequency belongs to.</summary>
public enum NavBand : byte
{
    /// <summary>VHF navigation (VOR and localizer; the paired DME and glide slope come with the same frequency).</summary>
    VhfNav,

    /// <summary>DME interrogation through its paired VHF frequency.</summary>
    Dme,

    /// <summary>Glide slope through its paired localizer frequency.</summary>
    GlideSlope,

    /// <summary>Low/medium frequency (ADF).</summary>
    Lf,
}

/// <summary>
/// One radio navigation station: where its antenna is and what it radiates. Positions are the antenna's (ellipsoidal
/// height). Angles in radians.
/// </summary>
/// <param name="Kind">What the station transmits.</param>
/// <param name="Ident">Morse identifier (VOR, NDB) or the localizer's I-XXX identifier.</param>
/// <param name="FrequencyHz">Tuned frequency: the VHF frequency for VOR, localizer, and for the DME and glide slope paired
/// with them; the LF frequency of an NDB.</param>
/// <param name="Position">Antenna position (latitude, longitude, ellipsoidal height).</param>
/// <param name="PositionEcef">Antenna position, ECEF, m.</param>
/// <param name="ServiceRange">Designed service range, m (FAA AIM 1-1-8 service volumes: VOR H 130 NM, L 40 NM,
/// T 25 NM; localizer 18 NM; glide slope 10 NM): the free-space range at which the receiver reaches its threshold.</param>
/// <param name="Variation">VOR: the station's magnetic alignment (declination it is slaved to, + east), rad.</param>
/// <param name="Course">Localizer/glide slope: true course of the runway the system serves, rad.</param>
/// <param name="CourseHalfWidth">Localizer: half-angle of the course sector (0.155 DDM at its edge), rad;
/// glide slope: the glide path angle θ, rad.</param>
/// <param name="Published">The frequency and alignment come from a published source; false for a synthesized ILS.</param>
public readonly record struct NavStation(
    NavaidKind Kind,
    string Ident,
    double FrequencyHz,
    GeodeticPosition Position,
    Vec3d PositionEcef,
    double ServiceRange,
    double Variation,
    double Course,
    double CourseHalfWidth,
    bool Published);

/// <summary>Propagation between a station and a receiver: geometry and terrain.</summary>
/// <param name="SlantRange">Straight-line distance between the antennas, m.</param>
/// <param name="LineOfSight">No terrain inside the first Fresnel zone's clearance (4/3 Earth radius refraction).</param>
/// <param name="DiffractionLoss">Knife-edge diffraction loss over the terrain (ITU-R P.526, Deygout), dB (0 = clear).</param>
public readonly record struct RadioPath(double SlantRange, bool LineOfSight, double DiffractionLoss);

/// <summary>
/// A receiver's cache of the terrain part of a <see cref="RadioPath"/> (the line-of-sight profile is costly: it is
/// recomputed only when the station changes or the receiver has moved by more than the environment's distance).
/// Owned by the receiver, so several aircraft never share or invalidate each other's cache.
/// </summary>
public struct RadioPathCache
{
    /// <summary>Station the cached profile belongs to (−1 = empty).</summary>
    public int Station { get; set; }

    /// <summary>Receiver position of the cached profile, ECEF, m.</summary>
    public Vec3d ReceiverEcef { get; set; }

    /// <summary>The cached result.</summary>
    public RadioPath Path { get; set; }

    /// <summary>An empty cache.</summary>
    public static RadioPathCache Empty => new() { Station = -1 };
}

/// <summary>
/// The radio environment the navigation receivers of the flight model tune into (research 14 A4 §6.1): the stations,
/// and the propagation path over the terrain. A contract here so the flight model (which must not reference the world)
/// can use it; the world implements it from the navaid databases and its terrain, scenarios can add emitters.
/// Calls are made from the physics step: they must not allocate.
/// </summary>
public interface IRadioEnvironment
{
    /// <summary>
    /// The stations on <paramref name="frequencyHz"/> in <paramref name="band"/> near a receiver (within twice their
    /// service range), nearest first.
    /// </summary>
    /// <param name="band">Receiver band.</param>
    /// <param name="frequencyHz">Tuned frequency, Hz.</param>
    /// <param name="receiverEcef">Receiver antenna position, ECEF, m.</param>
    /// <param name="stations">Receives the station ids.</param>
    /// <returns>Number of ids written.</returns>
    int Tune(NavBand band, double frequencyHz, Vec3d receiverEcef, Span<int> stations);

    /// <summary>The station with an id returned by <see cref="Tune"/>.</summary>
    /// <param name="id">Station id.</param>
    /// <returns>The station.</returns>
    NavStation Station(int id);

    /// <summary>Propagation from a station to a receiver, using and refreshing the receiver's cache.</summary>
    /// <param name="station">Station id.</param>
    /// <param name="receiverEcef">Receiver antenna position, ECEF, m.</param>
    /// <param name="cache">The receiver's cache.</param>
    /// <returns>The path.</returns>
    RadioPath Path(int station, Vec3d receiverEcef, ref RadioPathCache cache);
}
