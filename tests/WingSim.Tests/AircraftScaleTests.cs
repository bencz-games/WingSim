using Microsoft.Xna.Framework;
using SharpGLTF.Schema2;
using WingSim.Core.Mathematics;
using WingSim.Engine.Cameras;
using WingSim.Engine.Graphics.Models;
using WingSim.Engine.Graphics;
using Xunit.Abstractions;

namespace WingSim.Tests;

/// <summary>
/// Every package is drawn at its published size. The model is measured the way the renderer places it: the glb's
/// rest pose (<see cref="GltfRestPose"/>, the same node transforms and skinning the loader uses) mapped to body
/// axes by <see cref="Frames.ModelToBody"/>, with no scale anywhere in between; the height is measured with the
/// aircraft standing on its own gear after the physics settle, as manufacturers publish it. The published values
/// live in the package (<c>dimensions</c> in <c>package.json</c>), so a new package has to state them.
/// </summary>
public sealed class AircraftScaleTests(ITestOutputHelper output)
{
    /// <summary>Allowed deviation of a rendered dimension from the published one.</summary>
    private const double Tolerance = 0.01;

    /// <summary>Every installed package (folder under <c>data/aircraft</c> with a <c>package.json</c>).</summary>
    private static List<string> PackageIds() =>
        Directory.GetDirectories(Path.Combine(AppContext.BaseDirectory, "data", "aircraft"))
            .Where(dir => File.Exists(Path.Combine(dir, "package.json")))
            .Select(dir => Path.GetFileName(dir))
            .Order(StringComparer.Ordinal)
            .ToList();

    public static TheoryData<string> Packages() => new(PackageIds());

    /// <summary>The model's rest-pose vertices in body axes from the nose datum (X fwd, Y right, Z down).</summary>
    private static List<Vector3> BodyVertices(string modelPath)
    {
        var root = ModelRoot.Load(modelPath);
        var pose = GltfRestPose.From(root);
        var points = new List<Vector3>();
        pose.ForEachVertex(root, (_, p) => points.Add(Vector3.Transform(p, Frames.ModelToBody)));
        return points;
    }

    private static (Vector3 Min, Vector3 Max) Extents(List<Vector3> points)
    {
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var p in points)
        {
            min = Vector3.Min(min, p);
            max = Vector3.Max(max, p);
        }
        return (min, max);
    }

    private readonly List<string> _failures = [];

    /// <summary>Logs one comparison and records it as a failure beyond the tolerance (all are logged before asserting).</summary>
    private void Check(string id, string what, double rendered, double published)
    {
        double error = rendered / published - 1;
        output.WriteLine($"{id,-10} {what,-8} published {published,7:0.000} m  measured {rendered,7:0.000} m  {error * 100:+0.00;-0.00} %");
        if (Math.Abs(error) > Tolerance)
            _failures.Add($"{id}: {what} {rendered:0.000} m differs from the published {published:0.000} m by {error * 100:+0.00;-0.00} % (limit ±{Tolerance * 100} %).");
    }

    private void AssertChecks() => Assert.True(_failures.Count == 0, string.Join(System.Environment.NewLine, _failures));

    /// <summary>
    /// Measured deviations that are known, explained and tracked (docs/research/08-lacunas-e-backlog.md §6), as
    /// "package/dimension". A waiver expires by itself: once the dimension is within tolerance the test fails until
    /// the entry is removed, so a fixed model cannot hide a later regression.
    /// </summary>
    private static readonly HashSet<string> KnownDeviations = new(StringComparer.Ordinal)
    {
        // Rotodome top 0.19 m (+3.4 %) above the published 5.58 m at the default load: the source's vertical
        // proportions were never corrected (only length, span, rotodome and propellers were). No three-view with
        // the pylon or gear heights to decide which part is tall; see the E-2D README.
        "e2d/height",
    };

    [Theory]
    [MemberData(nameof(Packages))]
    public void RenderedModelHasThePublishedSpanLengthAndHeight(string id)
    {
        using var harness = new PackageHarness(id);
        var package = harness.Package;
        var dim = package.Manifest.Dimensions;
        Assert.True(dim is not null, $"{id}: package.json needs a 'dimensions' block (published span, length, height on the ground; see docs/AIRCRAFT_PACKAGES.md).");

        var points = BodyVertices(Path.Combine(package.Directory, package.Manifest.Model));
        var (min, max) = Extents(points);
        Check(id, "span", max.Y - min.Y, dim.Span);
        Check(id, "length", max.X - min.X, dim.Length);

        // A published height holds for some weight and CG the fact sheets rarely state, and the struts and tyres take
        // 0.2–0.4 m between the empty and the loaded aircraft. The rendered height must therefore reach the published
        // one (±1 %) somewhere between the default load (heaviest) and the operating empty weight (highest).
        double loaded = HeightOnGround(id, harness, points, null);
        double empty = HeightOnGround(id, harness, points, harness.Aircraft.FlightModel.Document.Mass.EmptyMass);
        double height = Math.Clamp(dim.Height, loaded, empty);
        output.WriteLine($"{id,-10} height on the ground {loaded:0.000} m (default load) .. {empty:0.000} m (empty)");
        Check(id, "height", height, dim.Height);

        foreach (string waived in KnownDeviations.Where(k => k.StartsWith(id + "/", StringComparison.Ordinal)))
        {
            string what = waived[(id.Length + 1)..];
            int index = _failures.FindIndex(f => f.StartsWith($"{id}: {what} ", StringComparison.Ordinal));
            Assert.True(index >= 0, $"{id}: the {what} is now within ±{Tolerance * 100} % of the published value; remove '{waived}' from KnownDeviations.");
            output.WriteLine($"{id,-10} known deviation (waived): {_failures[index]}");
            _failures.RemoveAt(index);
        }
        AssertChecks();
    }

    /// <summary>
    /// Height on the ground: settles on the package's own gear (at <paramref name="grossMass"/>, else the default load),
    /// then the highest model point above the flat ground. Fins, domes and fairings are rigid, so the rest pose is what
    /// is drawn there; the attitude and the strut and tyre compression are the physics'.
    /// </summary>
    private double HeightOnGround(string id, PackageHarness harness, List<Vector3> points, double? grossMass)
    {
        var aircraft = harness.Aircraft;
        if (grossMass is { } m)
            aircraft.FlightModel.Mass.SetGrossMass(m);
        aircraft.PlaceOnGround(PackageHarness.Airport, Math.PI / 2, settleSeconds: 6.0);
        var state = aircraft.State;
        var cg = aircraft.FlightModel.Mass.Cg;
        var frame = harness.World.Frame; // ENU on the flat ground (field elevation)
        double top = double.MinValue;
        var highest = Vector3.Zero;
        foreach (var p in points)
        {
            double h = frame.EcefToLocal(state.PositionEcef + state.BodyToEcef.Rotate(new Vec3d(p.X, p.Y, p.Z) - cg)).Z;
            if (h > top)
                (top, highest) = (h, p);
        }
        var nose = frame.EcefToEnu * state.BodyToEcef.Rotate(Vec3d.UnitX);
        output.WriteLine($"{id}: on the ground at {aircraft.FlightModel.Mass.Properties.Mass / 1000:0.0} t, pitch {Math.Asin(nose.Z) * 180 / Math.PI:+0.00;-0.00}°, "
                         + $"CG {frame.EcefToLocal(state.PositionEcef).Z:0.000} m up, top {top:0.000} m at body {highest}; strut+tyre "
                         + string.Join(", ", aircraft.FlightModel.Components.OfType<WingSim.FlightDynamics.GroundReactions.LandingGearComponent>()
                             .Select(g => $"{g.Name} {g.StrutCompression:0.000}+{g.TyreDeflection:0.000} m")));
        return top;
    }

    /// <summary>
    /// The physics stands on the wheels that are drawn and flies the wing that is drawn: the gear contact points (less
    /// the strut compression the model is drawn with) are at the model's lowest point, the aerodynamic reference span
    /// is the published one, and the CG and pilot's eye lie inside the airframe.
    /// </summary>
    [Theory]
    [MemberData(nameof(Packages))]
    public void PhysicsGeometryMatchesTheRenderedModel(string id)
    {
        using var harness = new PackageHarness(id);
        var package = harness.Package;
        var doc = harness.Aircraft.FlightModel.Document;
        var (min, max) = Extents(BodyVertices(Path.Combine(package.Directory, package.Manifest.Model)));

        if (package.Manifest.Dimensions is { } dim)
            Check(id, "ref.span", doc.Reference.Span, dim.Span);
        AssertChecks();

        double? lowestWheel = null;
        foreach (var e in doc.Components)
        {
            if (e.GetProperty("type").GetString() != "gear.strut")
                continue;
            double z = e.GetProperty("contact")[2].GetDouble();
            if (e.TryGetProperty("modelCompression", out var mc))
                z -= mc.GetDouble();
            lowestWheel = Math.Max(lowestWheel ?? double.MinValue, z);
        }
        if (lowestWheel is { } wheel)
        {
            output.WriteLine($"{id}: deepest gear contact as drawn z = {wheel:0.000} m, model bottom z = {max.Z:0.000} m");
            Assert.True(Math.Abs(wheel - max.Z) < 0.03,
                $"{id}: the gear stands {wheel - max.Z:+0.000;-0.000} m below the drawn wheels (contact z − modelCompression {wheel:0.000}, model bottom {max.Z:0.000}).");
        }

        var cg = harness.Aircraft.FlightModel.Mass.Cg;
        Assert.InRange(cg.X, min.X, max.X);
        Assert.InRange(cg.Z, min.Z, max.Z);
        Assert.True(Math.Abs(cg.Y) < 0.5, $"{id}: CG {cg.Y:0.00} m off the centre line.");

        var view = AircraftViewGeometry.From(package.Manifest.Cameras, Bounds(min, max));
        var eye = view.CockpitEye;
        double length = max.X - min.X;
        Assert.True(eye.X < 0 && eye.X > -0.2 * length, $"{id}: cockpit eye x {eye.X:0.00} m is not on the flight deck (length {length:0.0} m).");
        Assert.True(Math.Abs(eye.Y) < 1.5 && eye.Z > min.Z && eye.Z < 0.5 * max.Z, $"{id}: cockpit eye {eye} outside the fuselage section.");
    }

    /// <summary>A body-axis box expressed as the model-space box <see cref="AircraftViewGeometry.From"/> expects.</summary>
    private static BoundingBox Bounds(Vector3 bodyMin, Vector3 bodyMax)
    {
        var a = Frames.BodyToModel(bodyMin.X, bodyMin.Y, bodyMin.Z);
        var b = Frames.BodyToModel(bodyMax.X, bodyMax.Y, bodyMax.Z);
        return new BoundingBox(Vector3.Min(a, b), Vector3.Max(a, b));
    }

    /// <summary>The view distances keep relative size: a bigger aircraft is never framed smaller than a smaller one.</summary>
    [Fact]
    public void ExternalViewsDoNotNormaliseAircraftSize()
    {
        var sizes = new List<(string Id, float Radius, float Chase, float Orbit)>();
        foreach (string id in PackageIds())
        {
            var package = WingSim.Packages.AircraftPackage.Load(Path.Combine(AppContext.BaseDirectory, "data", "aircraft", id));
            var (min, max) = Extents(BodyVertices(Path.Combine(package.Directory, package.Manifest.Model)));
            var view = AircraftViewGeometry.From(package.Manifest.Cameras, Bounds(min, max));
            sizes.Add((id, view.Radius, view.ChaseDistance, view.OrbitDistance));
            output.WriteLine($"{id,-10} radius {view.Radius,5:0.0} m  chase {view.ChaseDistance,5:0.0} m  orbit {view.OrbitDistance,5:0.0} m  "
                             + $"chase angle {view.Radius / view.ChaseDistance:0.000}");
        }
        foreach (var a in sizes)
        {
            foreach (var b in sizes)
            {
                if (a.Radius > b.Radius * 1.02f)
                {
                    Assert.True(a.Radius / a.Chase >= b.Radius / b.Chase * 0.999f,
                        $"{a.Id} (radius {a.Radius:0.0} m) is framed smaller in the chase view than {b.Id} (radius {b.Radius:0.0} m).");
                    Assert.True(a.Radius / a.Orbit >= b.Radius / b.Orbit * 0.999f,
                        $"{a.Id} (radius {a.Radius:0.0} m) is framed smaller in the orbit view than {b.Id} (radius {b.Radius:0.0} m).");
                }
            }
        }
    }
}
