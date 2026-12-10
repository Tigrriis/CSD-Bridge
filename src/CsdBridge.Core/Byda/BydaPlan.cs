using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace CsdBridge.Core.Byda
{
    public enum BydaPlanMethod
    {
        /// <summary>The PDF page carries its own coordinates (a GeoPDF viewport).</summary>
        Georeferenced,

        /// <summary>A grid sheet whose number gives the coordinates of its corner.</summary>
        SheetGrid,

        /// <summary>No coordinates of its own: its property boundaries were fitted to those of a plan that has them.</summary>
        Matched,
    }

    /// <summary>Where a PDF page goes in a drawing: where its lower-left corner sits, how big a point is, and how far it is turned.</summary>
    public sealed class BydaPlacement
    {
        public double X { get; set; }
        public double Y { get; set; }

        /// <summary>Drawing units per PDF point (a point is 1/72 inch).</summary>
        public double UnitsPerPoint { get; set; }

        /// <summary>Anticlockwise, in radians.</summary>
        public double Rotation { get; set; }
    }

    /// <summary>
    /// A plan page among the responses whose position on the ground is known: the page, and the
    /// grid coordinates of its lower-left corner, its scale and its rotation.
    /// </summary>
    public sealed class BydaPlan
    {
        /// <summary>Metres per PDF point at 1:1.</summary>
        public const double PointMetres = 0.0254 / 72;

        /// <summary>The PDF the page is in.</summary>
        public string PdfPath { get; set; } = "";

        /// <summary>The page, counting from 1.</summary>
        public int Page { get; set; }

        public string Authority { get; set; } = "";
        public string? ReferralId { get; set; }

        /// <summary>The asset owner's own name for the file ("ASSET 261100001.pdf").</summary>
        public string FileName { get; set; } = "";

        public double WidthPoints { get; set; }
        public double HeightPoints { get; set; }

        public BydaPlanMethod Method { get; set; }

        /// <summary>The datum <see cref="Easting"/> and <see cref="Northing"/> are in.</summary>
        public MgaDatum Datum { get; set; } = MgaDatum.Gda94;

        public int Zone { get; set; }

        /// <summary>Grid coordinates of the page's lower-left corner.</summary>
        public double Easting { get; set; }

        public double Northing { get; set; }

        /// <summary>Ground metres per PDF point.</summary>
        public double MetresPerPoint { get; set; }

        /// <summary>How far the page's bottom edge is turned anticlockwise from grid east.</summary>
        public double RotationDegrees { get; set; }

        /// <summary>The plan's scale as printed: 1000 for 1:1,000.</summary>
        public double Scale => MetresPerPoint / PointMetres;

        /// <summary>
        /// The part of the page the map is in (left, bottom, right, top, in points from the
        /// page's lower-left corner), when the PDF says.
        /// </summary>
        public double[]? Frame { get; set; }

        /// <summary>How the position was worked out, for the user.</summary>
        public string How { get; set; } = "";

        /// <summary>How close the position is expected to be, for the user.</summary>
        public string Accuracy { get; set; } = "";

        /// <summary>Grid coordinates, in the plan's own datum, of a point on the page (points from the lower-left corner).</summary>
        public void ToGrid(double x, double y, out double easting, out double northing)
        {
            double r = RotationDegrees * Math.PI / 180;
            easting = Easting + MetresPerPoint * (Math.Cos(r) * x - Math.Sin(r) * y);
            northing = Northing + MetresPerPoint * (Math.Sin(r) * x + Math.Cos(r) * y);
        }

        /// <summary>
        /// Where the page goes in a drawing that is in MGA coordinates of the given datum, with
        /// this many drawing units to the metre (1 for metres, 1000 for millimetres).
        /// </summary>
        public BydaPlacement PlacementFor(MgaDatum drawingDatum, double unitsPerMetre)
        {
            double e = Easting, n = Northing;
            if (drawingDatum != Datum)
            {
                // The shift is worked out at the middle of the page and applied to the whole of it.
                ToGrid(WidthPoints / 2, HeightPoints / 2, out double ce, out double cn);
                Mga.Gda94ToGda2020Shift(ce, cn, Zone, out double de, out double dn);
                double sign = drawingDatum == MgaDatum.Gda2020 ? 1 : -1;
                e += sign * de;
                n += sign * dn;
            }

            return new BydaPlacement
            {
                X = e * unitsPerMetre,
                Y = n * unitsPerMetre,
                UnitsPerPoint = MetresPerPoint * unitsPerMetre,
                Rotation = RotationDegrees * Math.PI / 180,
            };
        }
    }

    /// <summary>Works out where a plan page is on the ground from what the PDF says about itself.</summary>
    public static class BydaGeoref
    {
        /// <summary>Scales a plan is likely to be printed at; a fitted scale within 1.2% of one is taken to be it.</summary>
        private static readonly double[] RoundScales =
        {
            100, 200, 250, 500, 750, 1000, 1250, 1500, 2000, 2500, 3000, 4000, 5000, 7500, 10000, 20000, 25000, 50000,
        };

        private const double ScaleSnap = 0.012;
        private const double RotationSnapDegrees = 0.5;

        /// <summary>
        /// A plan's position from a GeoPDF viewport: the part of the page the map is in
        /// (<paramref name="bbox"/>, PDF points), the latitude and longitude of its corners
        /// (<paramref name="gpts"/>, pairs), where those corners are in the box
        /// (<paramref name="lpts"/>, pairs from 0 to 1; the box's own corners when null), and
        /// the coordinate system's description (<paramref name="wkt"/>).
        ///
        /// The corner coordinates are usually rounded (ArcGIS writes five decimal places, about
        /// a metre), so the fit is tidied: a scale within 1.2% of a round one or of one printed
        /// on the page (<paramref name="statedScales"/>) becomes that scale, and a rotation
        /// under half a degree becomes none. The middle of the map is kept where the corners
        /// put it, which averages their rounding out.
        ///
        /// Null when the viewport doesn't describe a plan drawn to scale.
        /// </summary>
        public static BydaPlan? FromViewport(
            IReadOnlyList<double> bbox, IReadOnlyList<double> gpts, IReadOnlyList<double>? lpts, string? wkt,
            double widthPoints, double heightPoints, IEnumerable<double>? statedScales = null)
        {
            if (bbox == null || bbox.Count != 4 || gpts == null || gpts.Count < 6 || gpts.Count % 2 != 0)
            {
                return null;
            }

            int count = gpts.Count / 2;
            lpts ??= new double[] { 0, 0, 0, 1, 1, 1, 1, 0 };
            if (lpts.Count != gpts.Count)
            {
                return null;
            }

            double x0 = Math.Min(bbox[0], bbox[2]), x1 = Math.Max(bbox[0], bbox[2]);
            double y0 = Math.Min(bbox[1], bbox[3]), y1 = Math.Max(bbox[1], bbox[3]);
            if (x1 - x0 < 1 || y1 - y0 < 1)
            {
                return null;
            }

            double meanLon = 0;
            for (int i = 0; i < count; i++)
            {
                double lat = gpts[2 * i], lon = gpts[2 * i + 1];
                if (double.IsNaN(lat) || double.IsNaN(lon) || Math.Abs(lat) > 89 || Math.Abs(lon) > 180)
                {
                    return null;
                }

                meanLon += lon / count;
            }

            int zone = ZoneFrom(wkt) ?? Mga.ZoneFor(meanLon);
            var px = new double[count];
            var py = new double[count];
            var ge = new double[count];
            var gn = new double[count];
            for (int i = 0; i < count; i++)
            {
                px[i] = x0 + lpts[2 * i] * (x1 - x0);
                py[i] = y0 + lpts[2 * i + 1] * (y1 - y0);
                Mga.FromGeographic(gpts[2 * i], gpts[2 * i + 1], zone, out ge[i], out gn[i]);
            }

            // Least-squares similarity (scale, rotation, shift) from page points to grid metres.
            double cx = px.Average(), cy = py.Average(), ce = ge.Average(), cn = gn.Average();
            double sxx = 0, a = 0, b = 0;
            for (int i = 0; i < count; i++)
            {
                double dx = px[i] - cx, dy = py[i] - cy, de = ge[i] - ce, dn = gn[i] - cn;
                sxx += dx * dx + dy * dy;
                a += dx * de + dy * dn;
                b += dx * dn - dy * de;
            }

            if (sxx <= 0)
            {
                return null;
            }

            a /= sxx;
            b /= sxx;
            double metresPerPoint = Math.Sqrt(a * a + b * b);
            if (metresPerPoint <= 0)
            {
                return null;
            }

            // A map that isn't drawn to one scale (or whose corners are in the wrong order)
            // leaves the corners well off the fit.
            double worst = 0, extent = 0;
            for (int i = 0; i < count; i++)
            {
                double dx = px[i] - cx, dy = py[i] - cy;
                double fe = ce + a * dx - b * dy, fn = cn + b * dx + a * dy;
                worst = Math.Max(worst, Math.Sqrt((fe - ge[i]) * (fe - ge[i]) + (fn - gn[i]) * (fn - gn[i])));
                extent = Math.Max(extent, metresPerPoint * Math.Sqrt(dx * dx + dy * dy));
            }

            if (worst > Math.Max(3, 0.02 * extent))
            {
                return null;
            }

            double rotation = Math.Atan2(b, a) * 180 / Math.PI;
            double scale = metresPerPoint / BydaPlan.PointMetres;
            double? snapped = null;
            foreach (double candidate in (statedScales ?? Enumerable.Empty<double>()).Concat(RoundScales))
            {
                if (candidate > 0 && Math.Abs(scale / candidate - 1) <= ScaleSnap
                    && (snapped == null || Math.Abs(scale - candidate) < Math.Abs(scale - snapped.Value)))
                {
                    snapped = candidate;
                }
            }

            if (snapped != null)
            {
                metresPerPoint = snapped.Value * BydaPlan.PointMetres;
            }

            if (Math.Abs(rotation) < RotationSnapDegrees)
            {
                rotation = 0;
            }

            double r = rotation * Math.PI / 180;
            return new BydaPlan
            {
                WidthPoints = widthPoints,
                HeightPoints = heightPoints,
                Method = BydaPlanMethod.Georeferenced,
                Datum = DatumFrom(wkt),
                Zone = zone,
                Easting = ce - metresPerPoint * (Math.Cos(r) * cx - Math.Sin(r) * cy),
                Northing = cn - metresPerPoint * (Math.Sin(r) * cx + Math.Cos(r) * cy),
                MetresPerPoint = metresPerPoint,
                RotationDegrees = rotation,
                Frame = new[] { x0, y0, x1, y1 },
                How = "Coordinates in the PDF",
                Accuracy = "about 1 m",
            };
        }

        // "5-51-23404560": zone digit, then the first digits of the northing, then easting and
        // northing in tens of metres with the easting's first digit being the zone digit.
        private static readonly Regex SheetNumber = new Regex(@"(?<![\d\-])(\d)-(\d{2})-(\d{4})(\d{4})(?![\d\-])");

        // The sheet as TasNetworks issues it: A2 landscape, with the map frame a fixed part of it.
        private const double SheetWidth = 1683.78, SheetHeight = 1190.55;
        private const double FrameLeft = 0.37, FrameRight = 1683.72, FrameBottom = SheetHeight - 980.35;
        private const double FrameMetres = 500;

        // The sheet grid is the old AMG66 grid. This takes it to MGA94; measured on the sheets'
        // own property boundaries at two sites 150 km apart, and within a metre of the
        // published AGD66 to GDA94 transformations for Tasmania.
        private const double Amg66ToMga94East = 113.1, Amg66ToMga94North = 182.3;

        /// <summary>
        /// A TasNetworks "Distribution Detail Sheet" from its sheet number, which is also its
        /// file name: the number gives the grid coordinates of the map frame's lower-left corner
        /// in the old AMG66 grid, and every sheet's frame covers 500 m by 250 m.
        ///
        /// Null when the name isn't a sheet number or the page isn't the size of a sheet.
        /// </summary>
        public static BydaPlan? FromTasNetworksSheet(string? fileName, double widthPoints, double heightPoints)
        {
            if (!TryParseSheetNumber(fileName, out string sheet, out double easting, out double northing)
                || Math.Abs(widthPoints - SheetWidth) > 3 || Math.Abs(heightPoints - SheetHeight) > 3)
            {
                return null;
            }

            double metresPerPoint = FrameMetres / (FrameRight - FrameLeft);
            return new BydaPlan
            {
                WidthPoints = widthPoints,
                HeightPoints = heightPoints,
                Method = BydaPlanMethod.SheetGrid,
                Datum = MgaDatum.Gda94,
                Zone = 55,
                Easting = easting + Amg66ToMga94East - FrameLeft * metresPerPoint,
                Northing = northing + Amg66ToMga94North - FrameBottom * metresPerPoint,
                MetresPerPoint = metresPerPoint,
                RotationDegrees = 0,
                How = "TasNetworks sheet number " + sheet,
                Accuracy = "about 3 m (an older grid, and older property boundaries)",
            };
        }

        /// <summary>The AMG66 coordinates of the lower-left corner of the sheet a name like "5-51-23404560.pdf" is for.</summary>
        public static bool TryParseSheetNumber(string? text, out string sheet, out double easting, out double northing)
        {
            sheet = "";
            easting = northing = 0;
            Match m = SheetNumber.Match(text ?? "");
            if (!m.Success)
            {
                return false;
            }

            sheet = m.Value;
            easting = 10 * double.Parse(m.Groups[1].Value + m.Groups[3].Value, CultureInfo.InvariantCulture);
            northing = 10 * double.Parse(m.Groups[2].Value + m.Groups[4].Value, CultureInfo.InvariantCulture);
            return true;
        }

        /// <summary>Scales printed on a page: 1000 for "1:1,000" or "1 : 1000".</summary>
        public static List<double> StatedScales(string? text)
        {
            var scales = new List<double>();
            foreach (Match m in Regex.Matches(text ?? "", @"(?<!\d)1\s*:\s*(\d{1,3}(?:[ ,]\d{3})+|\d{2,6})(?!\d)"))
            {
                if (double.TryParse(m.Groups[1].Value.Replace(",", "").Replace(" ", ""), NumberStyles.None, CultureInfo.InvariantCulture, out double scale)
                    && scale >= 50 && !scales.Contains(scale))
                {
                    scales.Add(scale);
                }
            }

            return scales;
        }

        private static int? ZoneFrom(string? wkt)
        {
            if (string.IsNullOrEmpty(wkt))
            {
                return null;
            }

            Match zone = Regex.Match(wkt, @"MGA[_ ]?(?:Zone[_ ]?)?(\d{2})", RegexOptions.IgnoreCase);
            if (zone.Success)
            {
                return int.Parse(zone.Groups[1].Value, CultureInfo.InvariantCulture);
            }

            Match meridian = Regex.Match(wkt, @"Central_Meridian""?\s*,\s*(-?\d+(?:\.\d+)?)", RegexOptions.IgnoreCase);
            if (meridian.Success && double.TryParse(meridian.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double cm))
            {
                double z = (cm + 183) / 6;
                if (Math.Abs(z - Math.Round(z)) < 1e-6 && z >= 1 && z <= 60)
                {
                    return (int)Math.Round(z);
                }
            }

            return null;
        }

        /// <summary>GDA2020 when the description says so (WGS84 is counted with it: they are within a metre); otherwise GDA94. A GDA94 WKT's TOWGS84[0,0,0,...] is not WGS84.</summary>
        private static MgaDatum DatumFrom(string? wkt) =>
            wkt != null && Regex.IsMatch(wkt, @"GDA[_ ]?2020|(?<!TO)WGS[_ ]?(19)?84", RegexOptions.IgnoreCase) ? MgaDatum.Gda2020 : MgaDatum.Gda94;
    }
}
