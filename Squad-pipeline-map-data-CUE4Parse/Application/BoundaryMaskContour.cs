using System.IO;
using System.Numerics;

namespace Squad_pipeline_map_data_CUE4Parse.Application;

internal static class BoundaryMaskContour
{
    private const float Tolerance = 1;

    public static IReadOnlyList<Vector2> Extract(ReadOnlySpan<byte> mask, int width, int height)
    {
        if (width <= 0 || height <= 0 || mask.Length != (long)width * height)
            throw new InvalidDataException($"Expected {width}x{height} boundary mask, got {mask.Length} bytes.");

        // Marching squares over pixel centres, with an exterior ring of zero samples.
        var next = new Dictionary<Vector2, Vector2>();
        for (var y = 0; y <= height; y++)
        {
            var upper = y == 0 ? default : mask.Slice((y - 1) * width, width);
            var lower = y == height ? default : mask.Slice(y * width, width);
            var cell = 0;
            for (var x = 0; x <= width; x++)
            {
                // Bits clockwise from top left. Reuse the previous right column.
                cell = ((cell & 2) >> 1) | ((cell & 4) << 1);
                if (x < upper.Length && upper[x] >= 128) cell |= 2;
                if (x < lower.Length && lower[x] >= 128) cell |= 4;
                if (cell is 0 or 15) continue;

                var top = new Vector2(x, y - .5f);
                var right = new Vector2(x + .5f, y);
                var bottom = new Vector2(x, y + .5f);
                var left = new Vector2(x - .5f, y);
                // Keep the interior on the right. Diagonal pixels are 4-disconnected.
                switch (cell)
                {
                    case 1: next.Add(top, left); break;
                    case 2: next.Add(right, top); break;
                    case 3: next.Add(right, left); break;
                    case 4: next.Add(bottom, right); break;
                    case 5: next.Add(top, left); next.Add(bottom, right); break;
                    case 6: next.Add(bottom, top); break;
                    case 7: next.Add(bottom, left); break;
                    case 8: next.Add(left, bottom); break;
                    case 9: next.Add(top, bottom); break;
                    case 10: next.Add(right, top); next.Add(left, bottom); break;
                    case 11: next.Add(right, bottom); break;
                    case 12: next.Add(left, right); break;
                    case 13: next.Add(top, right); break;
                    case 14: next.Add(left, top); break;
                }
            }
        }

        if (next.Count == 0) throw new InvalidDataException("Boundary mask has no interior.");
        var ring = new List<Vector2>(next.Count + 1);
        var start = next.Keys.First();
        var point = start;
        do
        {
            ring.Add(point);
            point = next[point];
        } while (point != start);
        if (ring.Count != next.Count)
            throw new InvalidDataException("Multiple boundary contours cannot be represented by one border.");

        ring.Add(start);
        var result = new List<Vector2>();
        Simplify(ring, 0, ring.Count - 1, result);
        ring.RemoveAt(ring.Count - 1);
        return result.Count >= 3 ? result : ring;
    }

    // Ramer-Douglas-Peucker. The first split of a closed ring uses the farthest vertex.
    private static void Simplify(List<Vector2> ring, int first, int last, List<Vector2> result)
    {
        var start = ring[first];
        var segment = ring[last] - start;
        var lengthSquared = segment.LengthSquared();
        var maxDistance = Tolerance * Tolerance;
        var split = -1;
        for (var i = first + 1; i < last; i++)
        {
            var delta = ring[i] - start;
            var t = lengthSquared == 0 ? 0 : Math.Clamp(Vector2.Dot(delta, segment) / lengthSquared, 0, 1);
            var distance = (delta - t * segment).LengthSquared();
            if (distance <= maxDistance) continue;
            maxDistance = distance;
            split = i;
        }

        if (split < 0)
        {
            result.Add(start);
            return;
        }
        Simplify(ring, first, split, result);
        Simplify(ring, split, last, result);
    }
}
