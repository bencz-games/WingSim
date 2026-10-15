using Microsoft.Xna.Framework;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;

namespace WingSim.Engine.Globe;

/// <summary>
/// The orbit camera of the flight setup's globe: it looks at a target point on the ellipsoid from a range, with a
/// heading (the azimuth the view faces) and a tilt from the vertical. Direct manipulation keeps the ground under the
/// cursor (a drag rotates the globe so the grabbed point follows the pointer, the wheel zooms about the point under it),
/// the keys and the sticks pan, turn, tilt and zoom at rates scaled by the range, a released drag coasts to a stop, and
/// <see cref="FlyTo"/> travels along the optimal zoom-and-pan path of van Wijk and Nuij ("Smooth and efficient zooming
/// and panning", IEEE InfoVis 2003): out, across and in again, at constant perceived speed. Tilt is allowed only near
/// the ground (none at the whole-globe view, up to 60° below 50 km). All state is double; no allocation per frame.
/// </summary>
public sealed class GlobeCamera
{
    /// <summary>Closest range, m.</summary>
    public const double MinimumRange = 600;

    /// <summary>Farthest range, m (the whole globe with a margin at a 40° field of view).</summary>
    public const double MaximumRange = 26_000_000;

    /// <summary>The van Wijk–Nuij curvature parameter ρ (their recommended value: √2 ≈ 1.42).</summary>
    public const double Rho = 1.42;

    private const double MaxTilt = 60 * Math.PI / 180;

    // Current state.
    private Vec3d _target = Wgs84.GeodeticToEcef(GeodeticPosition.FromDegrees(0, 0, 0)).Normalized();
    private double _range = 18_000_000, _heading, _tilt;
    private double _goalRange = 18_000_000;

    // Coasting after a drag: angular velocity of the globe about the Earth's centre, rad/s.
    private Vec3d _spin;

    // Fly-to animation.
    private bool _flying;
    private double _flyTime, _flyDuration, _flyS, _flyU1, _flyW0, _flyW1, _flyR0;
    private Vec3d _flyFrom, _flyTo;
    private double _flyHeading0, _flyHeading1, _flyTilt0, _flyTilt1, _flyHeight0, _flyHeight1;

    /// <summary>Vertical field of view, rad.</summary>
    public double FieldOfView { get; set; } = 40 * Math.PI / 180;

    /// <summary>Height of the target above the ellipsoid, m (the airport's elevation once one is selected).</summary>
    public double TargetHeight { get; set; }

    /// <summary>Latitude of the target, rad.</summary>
    public double TargetLatitude => Wgs84.EcefToGeodetic(TargetEcef).Latitude;

    /// <summary>Longitude of the target, rad.</summary>
    public double TargetLongitude => Math.Atan2(_target.Y, _target.X);

    /// <summary>The target on the ellipsoid (raised by <see cref="TargetHeight"/>), ECEF, m.</summary>
    public Vec3d TargetEcef => SurfacePoint(_target, TargetHeight);

    /// <summary>Distance from the camera to the target, m.</summary>
    public double Range => _range;

    /// <summary>Azimuth the view faces, rad from true north.</summary>
    public double Heading => _heading;

    /// <summary>Angle of the view from the vertical, rad (0 = looking straight down).</summary>
    public double Tilt => _tilt;

    /// <summary>A fly-to is running.</summary>
    public bool Flying => _flying;

    /// <summary>The largest tilt allowed at a range: none from 3 000 km up, 60° below 50 km, log-linear between.</summary>
    public static double MaximumTilt(double range)
    {
        double f = (Math.Log(3_000_000) - Math.Log(Math.Max(range, 1))) / (Math.Log(3_000_000) - Math.Log(50_000));
        return MaxTilt * Math.Clamp(f, 0, 1);
    }

    /// <summary>Jumps to a view (no animation).</summary>
    public void LookAt(double latitude, double longitude, double range, double heading = 0, double tilt = 0, double height = 0)
    {
        _flying = false;
        _spin = Vec3d.Zero;
        _target = Wgs84.GeodeticToEcef(new GeodeticPosition(latitude, longitude, 0)).Normalized();
        _range = _goalRange = Math.Clamp(range, MinimumRange, MaximumRange);
        _heading = heading;
        _tilt = Math.Clamp(tilt, 0, MaximumTilt(_range));
        TargetHeight = height;
    }

    /// <summary>
    /// Flies to a view along the optimal zoom-and-pan path (van Wijk and Nuij 2003, §3): the view width w (∝ range) and the
    /// ground distance u travelled follow u(s) = w₀/ρ² (cosh r₀ tanh(ρs + r₀) − sinh r₀), w(s) = w₀ cosh r₀ / cosh(ρs + r₀),
    /// which is the shortest path in their metric; the duration is proportional to its length S.
    /// </summary>
    public void FlyTo(double latitude, double longitude, double range, double heading, double tilt, double height = 0)
    {
        _spin = Vec3d.Zero;
        _flyFrom = _target;
        _flyTo = Wgs84.GeodeticToEcef(new GeodeticPosition(latitude, longitude, 0)).Normalized();
        double angle = Math.Acos(Math.Clamp(Vec3d.Dot(_flyFrom, _flyTo), -1, 1));
        double u1 = angle * Wgs84.SemiMajorAxis;
        double w0 = _range, w1 = Math.Clamp(range, MinimumRange, MaximumRange);
        const double rho2 = Rho * Rho, rho4 = rho2 * rho2;
        if (u1 < 1)
        {
            _flyS = Math.Abs(Math.Log(w1 / w0)) / Rho;
            _flyR0 = 0;
        }
        else
        {
            double b0 = (w1 * w1 - w0 * w0 + rho4 * u1 * u1) / (2 * w0 * rho2 * u1);
            double b1 = (w1 * w1 - w0 * w0 - rho4 * u1 * u1) / (2 * w1 * rho2 * u1);
            double r0 = Math.Log(Math.Sqrt(b0 * b0 + 1) - b0);
            double r1 = Math.Log(Math.Sqrt(b1 * b1 + 1) - b1);
            _flyR0 = r0;
            _flyS = (r1 - r0) / Rho;
        }
        _flyU1 = u1;
        _flyW0 = w0;
        _flyW1 = w1;
        _flyHeading0 = _heading;
        _flyHeading1 = _heading + WrapPi(heading - _heading);
        _flyTilt0 = _tilt;
        _flyTilt1 = tilt;
        _flyHeight0 = TargetHeight;
        _flyHeight1 = height;
        _flyTime = 0;
        _flyDuration = Math.Clamp(0.8 * Math.Abs(_flyS), 0.6, 4.5);
        _flying = true;
    }

    /// <summary>Advances the animation, the coasting and the zoom smoothing by <paramref name="dt"/> seconds.</summary>
    public void Update(double dt)
    {
        if (_flying)
        {
            _flyTime += dt;
            double t = Math.Clamp(_flyTime / _flyDuration, 0, 1);
            double e = t * t * (3 - 2 * t); // ease in and out along the path
            double s = e * _flyS;
            double u, w;
            if (_flyU1 < 1)
            {
                u = 0;
                w = _flyW0 * Math.Exp(Math.Sign(_flyW1 - _flyW0) * Rho * s);
            }
            else
            {
                double r0 = _flyR0;
                u = _flyW0 / (Rho * Rho) * (Math.Cosh(r0) * Math.Tanh(Rho * s + r0) - Math.Sinh(r0));
                w = _flyW0 * Math.Cosh(r0) / Math.Cosh(Rho * s + r0);
            }
            double f = _flyU1 < 1 ? 1 : Math.Clamp(u / _flyU1, 0, 1);
            _target = Slerp(_flyFrom, _flyTo, f);
            _range = _goalRange = Math.Clamp(t >= 1 ? _flyW1 : w, MinimumRange, MaximumRange);
            _heading = _flyHeading0 + (_flyHeading1 - _flyHeading0) * e;
            _tilt = Math.Min(_flyTilt0 + (_flyTilt1 - _flyTilt0) * e, MaximumTilt(_range));
            TargetHeight = _flyHeight0 + (_flyHeight1 - _flyHeight0) * e;
            if (t >= 1)
                _flying = false;
            return;
        }
        if (_spin.LengthSquared > 1e-14)
        {
            Rotate(_spin * dt);
            _spin *= Math.Exp(-dt / 0.35);
            if (_spin.Length < 1e-5)
                _spin = Vec3d.Zero;
        }
        // Zoom smoothing in log space (time constant 90 ms).
        double k = 1 - Math.Exp(-dt / 0.09);
        _range = Math.Exp(Math.Log(_range) + (Math.Log(_goalRange) - Math.Log(_range)) * k);
        _tilt = Math.Min(_tilt, MaximumTilt(_range));
    }

    /// <summary>
    /// The view of this frame for a viewport; <paramref name="shiftNdc"/> moves the optical axis (and the target) sideways,
    /// into the part of the screen a panel leaves free.
    /// </summary>
    public GlobeView View(int width, int height, double shiftNdc = 0)
    {
        var target = TargetEcef;
        // The geocentric vertical (within 0.2° of the geodetic one): the frame the drags turn rigidly (RotateTarget).
        var up = _target;
        var facing = Facing(up, _heading);
        // Direction from the camera to the target, and the camera's up.
        var forward = (-up * Math.Cos(_tilt) + facing * Math.Sin(_tilt)).Normalized();
        var cameraUp = (facing * Math.Cos(_tilt) + up * Math.Sin(_tilt)).Normalized();
        var camera = target - forward * _range;
        var right = Vec3d.Cross(forward, cameraUp).Normalized();
        var back = -forward;
        cameraUp = Vec3d.Cross(back, right);
        // Depth range: the horizon distance beyond the target bounds the far plane; the near plane keeps 24-bit depth
        // resolution useful at the ground (≈ 1/100 of the range).
        double altitude = Math.Max(camera.Length - Wgs84.SemiMajorAxis, 1);
        double horizon = Math.Sqrt(altitude * (2 * Wgs84.SemiMajorAxis + altitude));
        double far = horizon + 100_000;
        double near = Math.Max(1, Math.Min(_range, altitude) * 0.01);
        return new GlobeView(camera, right, cameraUp, back, FieldOfView, width, height, near, far, shiftNdc);
    }

    // ---- Direct manipulation -----------------------------------------------------------------------------------------

    /// <summary>
    /// A drag from <paramref name="from"/> to <paramref name="to"/> (pixels): the globe turns so that the ground point under
    /// <paramref name="from"/> moves under <paramref name="to"/>; off the globe, by the pixel distance at the range.
    /// <paramref name="dt"/> feeds the coasting speed.
    /// </summary>
    public void Drag(in GlobeView view, Vector2 from, Vector2 to, double dt)
    {
        _flying = false;
        Vec3d rotation;
        if (view.Pick(from, TargetHeight, out var a) && view.Pick(to, TargetHeight, out var b))
        {
            // The globe turns by the rotation taking the grabbed point a onto b, the point now under the pointer.
            var ua = a.Normalized();
            var ub = b.Normalized();
            var axis = Vec3d.Cross(ua, ub);
            double s = axis.Length;
            rotation = s < 1e-12 ? Vec3d.Zero : axis / s * Math.Atan2(s, Vec3d.Dot(ua, ub));
        }
        else
        {
            double perPixel = view.MetresPerPixel(_range) / Wgs84.SemiMajorAxis;
            var d = (to - from) * (float)perPixel;
            rotation = view.Up * d.X + view.Right * d.Y; // a rightward drag turns the globe eastwards under the pointer
        }
        Rotate(rotation);
        if (dt > 0)
            _spin = _spin * 0.5 + rotation / dt * 0.5;
    }

    /// <summary>Ends a drag: the globe coasts on (unless the pointer had stopped).</summary>
    public void Release(double idleSeconds)
    {
        if (idleSeconds > 0.08)
            _spin = Vec3d.Zero;
    }

    /// <summary>Stops any coasting or animation (a new grab).</summary>
    public void Hold()
    {
        _spin = Vec3d.Zero;
        _flying = false;
    }

    /// <summary>
    /// Zooms by <paramref name="factor"/> (&lt; 1 closer) about the ground point under <paramref name="cursor"/>, which
    /// stays under it.
    /// </summary>
    public void ZoomAt(in GlobeView view, Vector2 cursor, double factor)
    {
        _flying = false;
        double next = Math.Clamp(_goalRange * factor, MinimumRange, MaximumRange);
        if (view.Pick(cursor, TargetHeight, out var hit))
        {
            // Move the target towards (or away from) the point under the cursor by the same proportion as the range.
            var u = hit.Normalized();
            double fraction = 1 - next / _goalRange;
            var axis = Vec3d.Cross(_target, u);
            double s = axis.Length;
            if (s > 1e-12)
            {
                double angle = Math.Atan2(s, Vec3d.Dot(_target, u)) * fraction;
                RotateTarget(axis / s * angle);
            }
        }
        _goalRange = next;
    }

    /// <summary>Continuous controls (keys, sticks): pan (screen units per second, ±1), turn and tilt (rad/s), zoom (e-folds per second).</summary>
    public void Move(double panRight, double panUp, double turn, double tiltRate, double zoomRate, double dt)
    {
        if (panRight == 0 && panUp == 0 && turn == 0 && tiltRate == 0 && zoomRate == 0)
            return;
        _flying = false;
        _spin = Vec3d.Zero;
        // Pan by half the visible ground per second at full deflection.
        var target = _target;
        var up = target;
        var east = Vec3d.Cross(Vec3d.UnitZ, up);
        east = east.LengthSquared < 1e-12 ? Vec3d.UnitY : east.Normalized();
        var north = Vec3d.Cross(up, east);
        var facing = north * Math.Cos(_heading) + east * Math.Sin(_heading);
        var side = east * Math.Cos(_heading) - north * Math.Sin(_heading);
        double angular = Math.Min(_range, 6_000_000) * Math.Tan(0.5 * FieldOfView) / Wgs84.SemiMajorAxis * dt;
        var move = side * (panRight * angular) + facing * (panUp * angular);
        // A rotation about the axis up × move carries the target along move.
        RotateTarget(Vec3d.Cross(up, move));
        _heading += turn * dt;
        _tilt = Math.Clamp(_tilt + tiltRate * dt, 0, MaximumTilt(_range));
        _goalRange = Math.Clamp(_goalRange * Math.Exp(zoomRate * dt), MinimumRange, MaximumRange);
    }

    /// <summary>Turns the heading and the tilt (a right-button drag), rad.</summary>
    public void Orbit(double dHeading, double dTilt)
    {
        _flying = false;
        _heading += dHeading;
        _tilt = Math.Clamp(_tilt + dTilt, 0, MaximumTilt(_range));
    }

    /// <summary>Turns the globe under the camera by a rotation vector (axis × angle, rad) about the Earth's centre: the camera's target turns the other way.</summary>
    private void Rotate(Vec3d globeRotation) => RotateTarget(-globeRotation);

    /// <summary>Rotates the target point by a rotation vector (axis × angle, rad).</summary>
    private void RotateTarget(Vec3d rotation)
    {
        double angle = rotation.Length;
        if (angle < 1e-15)
            return;
        var axis = rotation / angle;
        // The camera turns rigidly with its target: the direction it faces turns too, and the heading is re-read against
        // the new local north (a drag then keeps the grabbed ground exactly under the pointer, even tilted).
        var facing = Facing(_target, _heading);
        _target = Rodrigues(_target, axis, angle).Normalized();
        var turned = Rodrigues(facing, axis, angle);
        var (east, north) = Horizontal(_target);
        double e = Vec3d.Dot(turned, east), n = Vec3d.Dot(turned, north);
        if (e * e + n * n > 1e-12)
            _heading = Math.Atan2(e, n);
    }

    private static Vec3d Rodrigues(Vec3d v, Vec3d axis, double angle) =>
        v * Math.Cos(angle) + Vec3d.Cross(axis, v) * Math.Sin(angle) + axis * (Vec3d.Dot(axis, v) * (1 - Math.Cos(angle)));

    /// <summary>East and north at a point of the sphere (unit vectors).</summary>
    private static (Vec3d East, Vec3d North) Horizontal(Vec3d up)
    {
        var east = Vec3d.Cross(Vec3d.UnitZ, up);
        east = east.LengthSquared < 1e-12 ? Vec3d.UnitY : east.Normalized();
        return (east, Vec3d.Cross(up, east));
    }

    /// <summary>The horizontal direction the camera faces at a target, ECEF.</summary>
    private static Vec3d Facing(Vec3d up, double heading)
    {
        var (east, north) = Horizontal(up);
        return north * Math.Cos(heading) + east * Math.Sin(heading);
    }

    private static Vec3d SurfacePoint(Vec3d unit, double height)
    {
        // The geodetic point whose geocentric direction is unit: close enough for the camera target (the ellipsoid's
        // flattening moves it by < 21 km in latitude, but the camera and every projection use this same point).
        double lat = Math.Atan2(unit.Z, Math.Sqrt(unit.X * unit.X + unit.Y * unit.Y));
        double geodeticLat = Math.Atan(Math.Tan(lat) / (1 - Wgs84.EccentricitySquared));
        return Wgs84.GeodeticToEcef(new GeodeticPosition(geodeticLat, Math.Atan2(unit.Y, unit.X), height));
    }

    private static Vec3d Slerp(Vec3d a, Vec3d b, double t)
    {
        double dot = Math.Clamp(Vec3d.Dot(a, b), -1, 1);
        double omega = Math.Acos(dot);
        if (omega < 1e-9)
            return a;
        double s = Math.Sin(omega);
        return (a * (Math.Sin((1 - t) * omega) / s) + b * (Math.Sin(t * omega) / s)).Normalized();
    }

    private static double WrapPi(double a) => Math.IEEERemainder(a, 2 * Math.PI);
}
