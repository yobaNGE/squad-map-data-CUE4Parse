using System.IO;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Objects;
using Squad_pipeline_map_data_CUE4Parse.Infrastructure;

namespace Squad_pipeline_map_data_CUE4Parse.Application;

// ASQBoundary::BoundaryMaskPtToWorld maps the raster to XYBoundary's world-space box.
internal readonly record struct BoundaryMaskBounds(double MinX, double MinY, double Width, double Height, double Z)
{
    public static BoundaryMaskBounds Read(UObject boundary, UnrealPropertyReader properties, SceneTransformResolver transforms)
    {
        var component = properties.Object(boundary, "XYBoundary");
        var position = properties.Struct(properties.Struct(component, "SplineCurves"), "Position");
        var keys = properties.Array(position, "Points").OfType<IPropertyHolder>().ToArray();
        if (keys.Length < 2)
            throw new InvalidDataException($"Missing XYBoundary bounds on '{boundary.GetPathName()}'.");

        var x = new AxisBounds();
        var y = new AxisBounds();
        var z = new AxisBounds();
        var loop = properties.Bool(position, false, "bIsLooped");
        for (var i = 0; i < keys.Length; i++)
        {
            var key = keys[i];
            var p = properties.Vector(key, "OutVal");
            x.Include(p.X);
            y.Include(p.Y);
            z.Include(p.Z);
            var last = i == keys.Length - 1;
            if (last && !loop) break;
            if (UnrealPropertyReader.ToStringValue(properties.Raw(key, "InterpMode")) is "CIM_Linear" or "CIM_Constant")
                continue;

            var next = keys[(i + 1) % keys.Length];
            var span = last ? properties.Double(position, 1, "LoopKeyOffset")
                : properties.Double(next, 0, "InVal") - properties.Double(key, 0, "InVal");
            var q = properties.Vector(next, "OutVal");
            var leave = properties.Vector(key, "LeaveTangent");
            var arrive = properties.Vector(next, "ArriveTangent");
            x.IncludeExtrema(p.X, q.X, span * leave.X, span * arrive.X);
            y.IncludeExtrema(p.Y, q.Y, span * leave.Y, span * arrive.Y);
            z.IncludeExtrema(p.Z, q.Z, span * leave.Z, span * arrive.Z);
        }

        var transform = transforms.ResolveComponent(component);
        var worldX = new AxisBounds();
        var worldY = new AxisBounds();
        for (var i = 0; i < 8; i++)
        {
            var corner = new Vec3((i & 1) == 0 ? x.Min : x.Max, (i & 2) == 0 ? y.Min : y.Max,
                (i & 4) == 0 ? z.Min : z.Max);
            var world = transforms.TransformPosition(transform, corner);
            worldX.Include(world.X);
            worldY.Include(world.Y);
        }
        return new(worldX.Min, worldY.Min, worldX.Max - worldX.Min, worldY.Max - worldY.Min, transform.Location.Z);
    }

    private sealed class AxisBounds
    {
        public double Min { get; private set; } = double.PositiveInfinity;
        public double Max { get; private set; } = double.NegativeInfinity;

        public void Include(double value)
        {
            Min = Math.Min(Min, value);
            Max = Math.Max(Max, value);
        }

        // Interior extrema of the cubic Hermite segment occur at roots of its derivative.
        public void IncludeExtrema(double p, double q, double leave, double arrive)
        {
            var a = 2 * (p - q) + leave + arrive;
            var b = 3 * (q - p) - 2 * leave - arrive;
            if (a == 0)
            {
                if (b != 0) Evaluate(-leave / (2 * b));
                return;
            }

            var discriminant = b * b - 3 * a * leave;
            if (discriminant <= 0) return;
            var root = Math.Sqrt(discriminant);
            Evaluate((-b + root) / (3 * a));
            Evaluate((-b - root) / (3 * a));

            void Evaluate(double t)
            {
                if (t > 0 && t < 1) Include(((a * t + b) * t + leave) * t + p);
            }
        }
    }
}
