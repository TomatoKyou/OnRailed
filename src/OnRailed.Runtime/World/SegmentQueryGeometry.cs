using System;
using System.Collections.Generic;
using OnRailed.Api.Content;

namespace OnRailed.Runtime.World
{
    /// <summary>
    /// Pure 2D (XY-plane) segment geometry utilities used by world ray/beam queries.
    /// </summary>
    public static class SegmentQueryGeometry
    {
        /// <summary>
        /// Computes the horizontal (XY) distance from <paramref name="point"/> to the line segment
        /// [<paramref name="start"/>, <paramref name="end"/>] and outputs the normalized projection parameter <paramref name="t"/> in [0, 1].
        /// </summary>
        public static float DistancePointToSegment2D(Float3 start, Float3 end, Float3 point, out float t)
        {
            float dx = end.X - start.X;
            float dy = end.Y - start.Y;
            float lenSq = dx * dx + dy * dy;
            if (lenSq <= 1e-8f)
            {
                t = 0f;
                float px = point.X - start.X;
                float py = point.Y - start.Y;
                return (float)Math.Sqrt(px * px + py * py);
            }

            float proj = ((point.X - start.X) * dx + (point.Y - start.Y) * dy) / lenSq;
            if (proj < 0f) proj = 0f;
            else if (proj > 1f) proj = 1f;
            t = proj;

            float cx = start.X + dx * proj;
            float cy = start.Y + dy * proj;
            float rx = point.X - cx;
            float ry = point.Y - cy;
            return (float)Math.Sqrt(rx * rx + ry * ry);
        }

        /// <summary>
        /// Enumerates integer tile coordinates intersected by the horizontal segment [<paramref name="start"/>, <paramref name="end"/>]
        /// with optional beam <paramref name="width"/> (&gt;= 0), ordered by projection distance along the segment.
        /// Assumes tile (x, y) is centered at (x, y) with half-extent 0.5 in X and Y (Unrailed grid convention).
        /// </summary>
        public static List<TileCoord> GetTilesAlongSegment(Float3 start, Float3 end, float width)
        {
            if (float.IsNaN(width) || float.IsInfinity(width) || width < 0f)
                throw new ArgumentOutOfRangeException(nameof(width), "width must be finite and >= 0.");
            if (float.IsNaN(start.X) || float.IsInfinity(start.X) || float.IsNaN(start.Y) || float.IsInfinity(start.Y))
                throw new ArgumentOutOfRangeException(nameof(start), "start XY coordinates must be finite.");
            if (float.IsNaN(end.X) || float.IsInfinity(end.X) || float.IsNaN(end.Y) || float.IsInfinity(end.Y))
                throw new ArgumentOutOfRangeException(nameof(end), "end XY coordinates must be finite.");

            float halfWidth = width * 0.5f;
            float boundExpand = halfWidth + 0.5f;

            float minX = Math.Min(start.X, end.X) - boundExpand;
            float maxX = Math.Max(start.X, end.X) + boundExpand;
            float minY = Math.Min(start.Y, end.Y) - boundExpand;
            float maxY = Math.Max(start.Y, end.Y) + boundExpand;

            int x0 = (int)Math.Floor(minX);
            int x1 = (int)Math.Ceiling(maxX);
            int y0 = (int)Math.Floor(minY);
            int y1 = (int)Math.Ceiling(maxY);

            var hits = new List<TileHit>();
            for (int tx = x0; tx <= x1; tx++)
            {
                float boxMinX = tx - 0.5f;
                float boxMaxX = tx + 0.5f;
                for (int ty = y0; ty <= y1; ty++)
                {
                    float boxMinY = ty - 0.5f;
                    float boxMaxY = ty + 0.5f;

                    float boxDist = DistanceSegmentToAabb2D(start, end, boxMinX, boxMinY, boxMaxX, boxMaxY);
                    if (boxDist <= halfWidth + 1e-6f)
                    {
                        float centerDist = DistancePointToSegment2D(start, end, new Float3(tx, ty, 0f), out float t);
                        hits.Add(new TileHit(new TileCoord(tx, ty), t, centerDist));
                    }
                }
            }

            hits.Sort((a, b) =>
            {
                int cmp = a.T.CompareTo(b.T);
                if (cmp != 0) return cmp;
                cmp = a.Dist.CompareTo(b.Dist);
                if (cmp != 0) return cmp;
                cmp = a.Coord.X.CompareTo(b.Coord.X);
                return cmp != 0 ? cmp : a.Coord.Y.CompareTo(b.Coord.Y);
            });

            var result = new List<TileCoord>(hits.Count);
            for (int i = 0; i < hits.Count; i++)
            {
                result.Add(hits[i].Coord);
            }
            return result;
        }

        private static float DistanceSegmentToAabb2D(
            Float3 start, Float3 end,
            float minX, float minY, float maxX, float maxY)
        {
            if (SegmentIntersectsTileAabb(start.X, start.Y, end.X, end.Y, minX, minY, maxX, maxY))
                return 0f;

            float best = DistancePointToAabb2D(start.X, start.Y, minX, minY, maxX, maxY);
            float dEnd = DistancePointToAabb2D(end.X, end.Y, minX, minY, maxX, maxY);
            if (dEnd < best) best = dEnd;

            float d00 = DistancePointToSegment2D(start, end, new Float3(minX, minY, 0f), out _);
            if (d00 < best) best = d00;
            float d10 = DistancePointToSegment2D(start, end, new Float3(maxX, minY, 0f), out _);
            if (d10 < best) best = d10;
            float d01 = DistancePointToSegment2D(start, end, new Float3(minX, maxY, 0f), out _);
            if (d01 < best) best = d01;
            float d11 = DistancePointToSegment2D(start, end, new Float3(maxX, maxY, 0f), out _);
            if (d11 < best) best = d11;

            return best;
        }

        private static float DistancePointToAabb2D(float px, float py, float minX, float minY, float maxX, float maxY)
        {
            float dx = px < minX ? minX - px : (px > maxX ? px - maxX : 0f);
            float dy = py < minY ? minY - py : (py > maxY ? py - maxY : 0f);
            return (float)Math.Sqrt(dx * dx + dy * dy);
        }

        private static bool SegmentIntersectsTileAabb(
            float x0, float y0, float x1, float y1,
            float minX, float minY, float maxX, float maxY)
        {
            float dx = x1 - x0;
            float dy = y1 - y0;
            float tMin = 0f;
            float tMax = 1f;

            if (!ClipAxis(dx, x0, minX, maxX, ref tMin, ref tMax)) return false;
            if (!ClipAxis(dy, y0, minY, maxY, ref tMin, ref tMax)) return false;
            return tMin <= tMax;
        }

        private static bool ClipAxis(float d, float origin, float minB, float maxB, ref float tMin, ref float tMax)
        {
            if (Math.Abs(d) < 1e-8f)
            {
                return origin >= minB && origin <= maxB;
            }

            float invD = 1f / d;
            float t1 = (minB - origin) * invD;
            float t2 = (maxB - origin) * invD;
            if (t1 > t2)
            {
                float tmp = t1;
                t1 = t2;
                t2 = tmp;
            }

            if (t1 > tMin) tMin = t1;
            if (t2 < tMax) tMax = t2;
            return tMin <= tMax;
        }

        private readonly struct TileHit
        {
            public readonly TileCoord Coord;
            public readonly float T;
            public readonly float Dist;

            public TileHit(TileCoord coord, float t, float dist)
            {
                Coord = coord;
                T = t;
                Dist = dist;
            }
        }
    }
}
