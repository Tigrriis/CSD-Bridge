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

        /// <summary>Put before each number, e.g. "P" gives P1, P2...</summary>
        [JsonPropertyName("prefix")]
        public string Prefix { get; set; } = "";

        /// <summary>
        /// Numbers level on the sheet (square to the current view, so a twisted viewport or a rotated
        /// plan view is allowed for); otherwise each number runs along its space (<see cref="ParkingNumbers.AlongSpace"/>).
        /// </summary>
        [JsonPropertyName("match_layout")]
        public bool MatchLayout { get; set; } = true;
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

        /// <summary>
        /// The angle (radians) for a number that runs along its space: the space's longest side. Of its two
        /// directions, the one that reads from inside a loop drawn anticlockwise: for a bay across the line,
        /// the text runs away to the right of the line's travel; for a bay along the line (parallel parking),
        /// its tops face the right of travel. So a row drawn the other way round has its numbers turned 180°.
        /// </summary>
        /// <param name="travelX">Direction the picked line runs where it crosses the space.</param>
        public static double AlongSpace(IReadOnlyList<Point2> outline, double travelX, double travelY)
        {
            List<Point2> pts = Open(outline);
            double dx = 0, dy = 0, longest = -1;
            for (int i = 0; i < pts.Count; i++)
            {
                Point2 p = pts[i], q = pts[(i + 1) % pts.Count];
                double ex = q.X - p.X, ey = q.Y - p.Y, len = (ex * ex) + (ey * ey);
                if (len > longest + 1e-9)
                {
                    longest = len;
                    dx = ex;
                    dy = ey;
                }
            }

            double rightX = travelY, rightY = -travelX;
            double across = (dx * rightX) + (dy * rightY), along = (dx * travelX) + (dy * travelY);
            bool flip = Math.Abs(across) >= Math.Abs(along) ? across < 0 : along > 0;
            return flip ? Math.Atan2(-dy, -dx) : Math.Atan2(dy, dx);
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
