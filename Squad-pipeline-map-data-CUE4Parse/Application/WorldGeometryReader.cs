using System.Globalization;
using System.IO;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Objects;
using Squad_pipeline_map_data_CUE4Parse.Domain;
using Squad_pipeline_map_data_CUE4Parse.Infrastructure;

namespace Squad_pipeline_map_data_CUE4Parse.Application;

internal sealed record WorldGeometry(
    MapCameraActor? Camera,
    IReadOnlyList<BorderPoint> Border,
    string MapSize,
    IReadOnlyList<MapTextureCorner> TextureCorners);

internal sealed class WorldGeometryReader(IGameAssetProvider assets)
{
    private readonly UnrealPropertyReader _properties = new(assets);

    private static readonly IReadOnlyDictionary<string, int> CornerIndexes =
        new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["Zero"] = 0,
            ["One"] = 1,
            ["Two"] = 2,
            ["Three"] = 3
        };

    public WorldGeometry Read(LayerReadContext context)
    {
        var worldSettings = context.WorldSettings
                            ?? throw new InvalidDataException($"World '{context.World.Name}' does not contain SQWorldSettings.");

        var camera = ReadCamera(worldSettings);
        var textureCorners = ReadTextureCorners(worldSettings);
        var boundaries = context.FindExact("SQMapBoundary");
        if (boundaries.Count == 0) boundaries = ReadStreamingBoundaries(context.World).Take(2).ToArray();
        var boundary = boundaries.Count switch
        {
            0 => throw new InvalidDataException($"World '{context.World.Name}' has no SQMapBoundary."),
            1 => boundaries[0],
            _ => throw new InvalidDataException($"World '{context.World.Name}' has multiple SQMapBoundary actors.")
        };
        var border = ReadBorder(boundary, context.Transforms);
        return new WorldGeometry(camera, border, FormatMapSize(border), textureCorners);
    }

    // Not every layer sets MapCameraLocation on its SQWorldSettings — the frontend falls
    // back to a default camera position when it's absent, so treat it as optional instead
    // of aborting the whole layer read over one missing cosmetic property.
    private MapCameraActor? ReadCamera(IPropertyHolder worldSettings)
    {
        var actor = _properties.Object(worldSettings, "MapCameraLocation");
        if (actor is null) return null;
        var component = _properties.Object(actor, "SceneComponent", "RootComponent");
        if (component is null) return null;
        var location = _properties.Vector(component, "RelativeLocation");
        var rotation = _properties.Rotation(component, "RelativeRotation");

        return new MapCameraActor(
            actor.Name,
            location.X,
            location.Y,
            location.Z,
            rotation.Roll,
            rotation.Pitch,
            rotation.Yaw);
    }

    private IReadOnlyList<MapTextureCorner> ReadTextureCorners(IPropertyHolder worldSettings)
    {
        var corners = new SortedDictionary<int, MapTextureCorner>();
        foreach (var property in worldSettings.Properties)
        {
            var propertyName = property.Name.Text;
            if (!propertyName.StartsWith("MapTextureCorner", StringComparison.OrdinalIgnoreCase)) continue;

            var actor = _properties.ResolveObject(property.Tag?.GenericValue);
            var component = _properties.Object(actor, "RootComponent", "SceneComponent");
            if (actor is null || component is null) continue;

            var index = ResolveCornerIndex(propertyName, actor.Name);
            var location = _properties.Vector(component, "RelativeLocation");
            corners[index] = new MapTextureCorner(index, location.X, location.Y, location.Z);
        }
        return corners.Values.ToArray();
    }

    private IReadOnlyList<BorderPoint> ReadBorder(UObject boundary, SceneTransformResolver transforms)
    {
        var mask = _properties.ByteArray(boundary, "BoundaryMaskData");
        if (mask.Length == 0)
            throw new InvalidDataException($"Missing or empty BoundaryMaskData on '{boundary.GetPathName()}'.");

        var width = _properties.Int(boundary, 2048, "BoundaryMaskSizeX");
        var height = _properties.Int(boundary, 2048, "BoundaryMaskSizeY");
        var contour = BoundaryMaskContour.Extract(mask, width, height);
        var bounds = BoundaryMaskBounds.Read(boundary, _properties, transforms);
        return contour.Select((point, index) => new BorderPoint(index,
            Math.Round(bounds.MinX + point.X / width * bounds.Width),
            Math.Round(bounds.MinY + point.Y / height * bounds.Height),
            Math.Round(bounds.Z), Type: "Linear")).ToArray();
    }

    private IEnumerable<UObject> ReadStreamingBoundaries(UObject world)
    {
        var visitedPackages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return ReadStreamingLevels(world);

        IEnumerable<UObject> ReadStreamingLevels(UObject currentWorld)
        {
            foreach (var reference in _properties.Array(currentWorld, "StreamingLevels"))
            {
                var streamingLevel = _properties.ResolveObject(reference);
                var worldAssetPath = UnrealPropertyReader.ToStringValue(_properties.Raw(streamingLevel, "WorldAsset"));
                var packagePath = worldAssetPath is null ? null : assets.ResolvePackagePath(worldAssetPath);
                if (packagePath is null || !visitedPackages.Add(packagePath)) continue;

                var streamedWorld = assets.LoadPackageExports(packagePath).FirstOrDefault(export =>
                    export.ExportType.Equals("World", StringComparison.OrdinalIgnoreCase));
                if (streamedWorld is null) continue;

                var context = new LayerReadContext(streamedWorld, _properties);
                foreach (var actor in context.FindExact("SQMapBoundary")) yield return actor;
                foreach (var border in ReadStreamingLevels(streamedWorld)) yield return border;
            }
        }
    }

    private static int ResolveCornerIndex(string propertyName, string actorName)
    {
        foreach (var (suffix, index) in CornerIndexes)
        {
            if (propertyName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return index;
        }

        var firstDigit = actorName.Length;
        while (firstDigit > 0 && char.IsDigit(actorName[firstDigit - 1])) firstDigit--;
        if (firstDigit < actorName.Length)
            return int.Parse(actorName.AsSpan(firstDigit), CultureInfo.InvariantCulture);

        throw new InvalidDataException($"Cannot determine the index of '{propertyName}'.");
    }

    private static string FormatMapSize(IReadOnlyList<BorderPoint> points)
    {
        var width = (points.Max(point => point.LocationX) - points.Min(point => point.LocationX)) / 100_000d;
        var height = (points.Max(point => point.LocationY) - points.Min(point => point.LocationY)) / 100_000d;
        return $"{width.ToString("0.0", CultureInfo.InvariantCulture)}x{height.ToString("0.0", CultureInfo.InvariantCulture)} km";
    }
}
