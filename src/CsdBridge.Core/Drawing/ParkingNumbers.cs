using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace CsdBridge.Core.Drawing
{
    /// <summary>AIPARKSETUP's choices, kept in the user's settings.json so every drawing uses them.</summary>
    public sealed class ParkingNumberSettings
    {
        /// <summary>The layer the parking spaces (closed polylines) are drawn on.</summary>
        [JsonPropertyName("space_layer")]
        public string SpaceLayer { get; set; } = "PARKING";

        /// <summary>The layer the numbers go on.</summary>
        [JsonPropertyName("text_layer")]
        public string TextLayer { get; set; } = "PARKING-NUMBERS";

        /// <summary>Text height on the printed sheet (mm).</summary>
        [JsonPropertyName("text_height")]
        public double TextHeight { get; set; } = 2.5;

        /// <summary>The drawing scale the height is for, as named in the drawing's scale list, e.g. "1:200".</summary>
        [JsonPropertyName("scale")]
        public string Scale { get; set; } = "1:200";

        /// <summary>Make the numbers annotative at <see cref="Scale"/>; otherwise plain text sized for it.</summary>
        [JsonPropertyName("annotative")]
        public bool Annotative { get; set; } = true;
    }

    /// <summary>The geometry AIPARKNUM needs: where a space's number goes and which old numbers it replaces.</summary>
    public static class ParkingNumbers
    {
        /// <summary>
        /// The middle of a closed outline: its area centroid, so an angled or odd-shaped space still gets its
        /// number in the middle. Falls back to the mean of the vertices for a degenerate (zero-area) outline.
        /// </summary>
        public static Point2 Centroid(IReadOnlyList<Point2> outline)
        {
            List<Point2> pts = Open(outline);
            if (pts.Count == 0)
            {
                throw new ArgumentException("An outline needs at least one point.", nameof(outline));
            }

            double a = 0, cx = 0, cy = 0;
            for (int i = 0; i < pts.Count; i++)
            {
                Point2 p = pts[i], q = pts[(i + 1) % pts.Count];
                double cross = (p.X * q.Y) - (q.X * p.Y);
                a += cross;
                cx += (p.X + q.X) * cross;
                cy += (p.Y + q.Y) * cross;
            }

            if (Math.Abs(a) < 1e-12)
            {
                return new Point2(pts.Average(p => p.X), pts.Average(p => p.Y));
            }

            return new Point2(cx / (3 * a), cy / (3 * a));
        }

        /// <summary>Whether a point is inside a closed outline (even-odd rule).</summary>
        public static bool Contains(IReadOnlyList<Point2> outline, Point2 point)
        {
            List<Point2> pts = Open(outline);
            bool inside = false;
            for (int i = 0, j = pts.Count - 1; i < pts.Count; j = i++)
            {
                Point2 a = pts[i], b = pts[j];
                if ((a.Y > point.Y) != (b.Y > point.Y)
                    && point.X < ((b.X - a.X) * (point.Y - a.Y) / (b.Y - a.Y)) + a.X)
                {
                    inside = !inside;
                }
            }

            return inside;
        }

        // A closed polyline may repeat its first vertex at the end.
        private static List<Point2> Open(IReadOnlyList<Point2> outline)
        {
            var pts = outline.ToList();
            if (pts.Count > 1 && pts[0].Equals(pts[pts.Count - 1]))
            {
                pts.RemoveAt(pts.Count - 1);
            }

            return pts;
        }
    }
}
