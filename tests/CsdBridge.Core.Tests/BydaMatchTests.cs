using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using CsdBridge.Core.Byda;
using Xunit;

namespace CsdBridge.Core.Tests
{
    /// <summary>
    /// Placing a plan that says nothing about where it is, by fitting its property boundaries to
    /// those of a plan that does. The streets here are made up.
    /// </summary>
    public class BydaMatchTests : IDisposable
    {
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "csd-byda-match-" + Guid.NewGuid().ToString("N"));

        public BydaMatchTests()
        {
            Directory.CreateDirectory(_folder);
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(_folder, true);
            }
            catch (IOException)
            {
            }
        }

        // ------------------------------------------------------------------ the national projection

        // Expected values from PROJ (EPSG:4283 to EPSG:3112).
        [Theory]
        [InlineData(-42.88, 147.33, 1117739.158, -4883251.700)]
        [InlineData(-41.44, 147.14, 1118968.063, -4718604.979)]
        [InlineData(-33.87, 151.21, 1579041.670, -3923069.569)]
        [InlineData(-12.46, 130.84, -350174.817, -1458111.334)]
        public void LatitudeAndLongitudeToTheNationalLambertGrid(double lat, double lon, double x, double y)
        {
            GaLambert.FromGeographic(lat, lon, out double gx, out double gy);

            Assert.InRange(gx, x - 0.01, x + 0.01);
            Assert.InRange(gy, y - 0.01, y + 0.01);
        }

        [Fact]
        public void APlanDrawnOnTheNationalGridIsTurnedAndStretchedOnTheMgaGrid()
        {
            List<BydaMatchGuess> guesses = BydaLineMatcher.Guesses(520000, 5250000, 55);

            // In southern Tasmania: 5.9 degrees, and "1:1,000" measures 1:972 (worked out with PROJ).
            Assert.Contains(guesses, g => Math.Abs(g.Scale - 972.01) < 0.05 && Math.Abs(g.RotationDegrees - 5.8717) < 0.001);
            Assert.Contains(guesses, g => g.Scale == 1000 && g.RotationDegrees == 0);
            Assert.Contains(guesses, g => g.Scale == 500 && g.RotationDegrees == 0);
        }

        // ------------------------------------------------------------------ made-up streets

        private const double CentreE = 520000, CentreN = 5250000;

        /// <summary>The area a reference plan covers: 224 m by 174 m around the middle.</summary>
        private static readonly double[] Window = { CentreE - 112, CentreN - 87, CentreE + 112, CentreN + 87 };

        /// <summary>
        /// Streets of lots, in metres about the origin, tilted 12 degrees: each block has a front
        /// and a back line and dividers between its lots. Lot widths, block depths and road
        /// widths vary unless <paramref name="regular"/>, when every lot is the same.
        /// </summary>
        private static List<BydaSegment> Streets(uint seed, double half, bool regular = false)
        {
            double Next()
            {
                seed = seed * 1664525 + 1013904223;
                return (seed >> 8) / (double)(1 << 24);
            }

            double cos = Math.Cos(12 * Math.PI / 180), sin = Math.Sin(12 * Math.PI / 180);
            BydaSegment Tilted(double x1, double y1, double x2, double y2) =>
                new BydaSegment(cos * x1 - sin * y1, sin * x1 + cos * y1, cos * x2 - sin * y2, sin * x2 + cos * y2);

            var lines = new List<BydaSegment>();
            double y = -half;
            while (y < half)
            {
                double depth = regular ? 40 : 32 + 16 * Next();
                lines.Add(Tilted(-half, y, half, y));
                lines.Add(Tilted(-half, y + depth, half, y + depth));
                double x = -half + (regular ? 0 : 20 * Next());
                while (x < half)
                {
                    lines.Add(Tilted(x, y, x, y + depth));
                    x += regular ? 20 : 12 + 20 * Next();
                }

                y += depth + (regular ? 16 : 14 + 6 * Next());
            }

            return lines;
        }

        private static List<BydaSegment> OnTheGrid(IEnumerable<BydaSegment> lines) =>
            lines.Select(s => new BydaSegment(CentreE + s.X1, CentreN + s.Y1, CentreE + s.X2, CentreN + s.Y2)).ToList();

        /// <summary>
        /// The lines as a plan would draw them: at a scale, turned, on a page whose lower-left
        /// corner is at (<paramref name="originE"/>, <paramref name="originN"/>) on the grid.
        /// </summary>
        private static List<BydaSegment> OnAPage(IEnumerable<BydaSegment> grid, double scale, double rotationDegrees, double originE, double originN)
        {
            double metresPerPoint = scale * BydaPlan.PointMetres, r = -rotationDegrees * Math.PI / 180;
            (double, double) Point(double e, double n)
            {
                double x = (e - originE) / metresPerPoint, y = (n - originN) / metresPerPoint;
                return (Math.Cos(r) * x - Math.Sin(r) * y, Math.Sin(r) * x + Math.Cos(r) * y);
            }

            var page = new List<BydaSegment>();
            foreach (BydaSegment s in grid)
            {
                (double x1, double y1) = Point(s.X1, s.Y1);
                (double x2, double y2) = Point(s.X2, s.Y2);
                page.Add(new BydaSegment(x1, y1, x2, y2));
            }

            return page;
        }

        /// <summary>Where a fit puts a page point.</summary>
        private static (double e, double n) Fitted(BydaLineMatch match, double x, double y)
        {
            double r = match.RotationDegrees * Math.PI / 180;
            return (match.Easting + match.MetresPerPoint * (Math.Cos(r) * x - Math.Sin(r) * y),
                match.Northing + match.MetresPerPoint * (Math.Sin(r) * x + Math.Cos(r) * y));
        }

        [Fact]
        public void APlanIsFittedByItsBoundariesAtAScaleAndRotationThatWereOnlyGuessed()
        {
            List<BydaSegment> streets = Streets(7, 220);
            List<BydaSegment> reference = OnTheGrid(streets);

            // The other plan shows two boundaries in three, at a slightly different scale and
            // rotation from the guess, and covers more ground than the reference does.
            double originE = CentreE - 160, originN = CentreN - 230;
            List<BydaSegment> plan = OnAPage(OnTheGrid(streets.Where((s, i) => i % 3 != 0)), 980, 5.4, originE, originN);

            BydaLineMatch? match = BydaLineMatcher.Match(reference, Window, plan, BydaLineMatcher.Guesses(CentreE, CentreN, 55));

            Assert.NotNull(match);
            Assert.True(match!.Convincing, $"precision {match.Precision:0.00}, recall {match.Recall:0.00}, runner-up {match.RunnerUp:0.00}");
            Assert.InRange(match.MetresPerPoint / BydaPlan.PointMetres, 980 * 0.995, 980 * 1.005);
            Assert.InRange(match.RotationDegrees, 5.4 - 0.25, 5.4 + 0.25);
            Assert.InRange(match.Precision, 0.9, 1);

            // The page point that is really at the middle of the reference lands there.
            List<BydaSegment> middle = OnAPage(new[] { new BydaSegment(CentreE, CentreN, CentreE, CentreN) }, 980, 5.4, originE, originN);
            (double e, double n) = Fitted(match, middle[0].X1, middle[0].Y1);
            Assert.InRange(e, CentreE - 0.75, CentreE + 0.75);
            Assert.InRange(n, CentreN - 0.75, CentreN + 0.75);
        }

        [Fact]
        public void APlanOfSomewhereElseIsNotFitted()
        {
            List<BydaSegment> reference = OnTheGrid(Streets(7, 220));
            List<BydaSegment> plan = OnAPage(OnTheGrid(Streets(1234, 220)), 974, 5.7, CentreE - 160, CentreN - 230);

            BydaLineMatch? match = BydaLineMatcher.Match(reference, Window, plan, BydaLineMatcher.Guesses(CentreE, CentreN, 55));

            Assert.True(match == null || !match.Convincing, match == null ? "" : $"precision {match.Precision:0.00}, recall {match.Recall:0.00}, runner-up {match.RunnerUp:0.00}");
        }

        [Fact]
        public void LotsThatAreAllAlikeFitEquallyWellOneLotAlongSoTheFitIsNotUsed()
        {
            List<BydaSegment> streets = Streets(7, 220, regular: true);
            List<BydaSegment> plan = OnAPage(OnTheGrid(streets), 974, 5.7, CentreE - 160, CentreN - 230);

            BydaLineMatch? match = BydaLineMatcher.Match(OnTheGrid(streets), Window, plan, BydaLineMatcher.Guesses(CentreE, CentreN, 55));

            Assert.NotNull(match);
            Assert.InRange(match!.RunnerUp, 0.9 * match.Score, 1.0);
            Assert.False(match.Convincing);
        }

        [Fact]
        public void TooLittleLineworkIsNotJudgedAtAll()
        {
            List<BydaSegment> reference = OnTheGrid(Streets(7, 220));
            List<BydaMatchGuess> guesses = BydaLineMatcher.Guesses(CentreE, CentreN, 55);

            Assert.Null(BydaLineMatcher.Match(reference, Window, OnAPage(reference.Take(5), 1000, 0, CentreE - 160, CentreN - 230), guesses));
            Assert.Null(BydaLineMatcher.Match(reference.Take(1).ToList(), Window, OnAPage(reference, 1000, 0, CentreE - 160, CentreN - 230), guesses));
            Assert.Null(BydaLineMatcher.Match(reference, new[] { CentreE, CentreN, CentreE + 5, CentreN + 5 }, OnAPage(reference, 1000, 0, CentreE - 160, CentreN - 230), guesses));
        }

        [Fact]
        public void LinesAreCutToTheMapFrame()
        {
            double[] box = { 0, 0, 10, 10 };

            Assert.True(BydaPlanMatching.Clip(new BydaSegment(-5, 5, 15, 5), box, out BydaSegment across));
            Assert.Equal(0, Math.Min(across.X1, across.X2), 9);
            Assert.Equal(10, Math.Max(across.X1, across.X2), 9);

            Assert.True(BydaPlanMatching.Clip(new BydaSegment(2, 2, 3, 3), box, out BydaSegment within));
            Assert.Equal(Math.Sqrt(2), within.Length, 9);

            Assert.True(BydaPlanMatching.Clip(new BydaSegment(-5, -5, 15, 15), box, out BydaSegment corner));
            Assert.Equal(Math.Sqrt(200), corner.Length, 9);

            Assert.False(BydaPlanMatching.Clip(new BydaSegment(-5, 12, 15, 12), box, out _));
            Assert.False(BydaPlanMatching.Clip(new BydaSegment(11, 0, 11, 10), box, out _));
        }

        // ------------------------------------------------------------------ in PDFs

        /// <summary>One page of a hand-written PDF: its size, what is drawn on it, and anything else its dictionary holds.</summary>
        private sealed class RawPage
        {
            public double Width, Height;
            public string Content = "";
            public string Extra = "";
        }

        private static string N(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

        private static string Strokes(IEnumerable<BydaSegment> lines, string colour, double width)
        {
            var content = new StringBuilder(colour).Append(" RG ").Append(N(width)).Append(" w\n");
            foreach (BydaSegment s in lines)
            {
                content.Append(N(s.X1)).Append(' ').Append(N(s.Y1)).Append(" m ").Append(N(s.X2)).Append(' ').Append(N(s.Y2)).Append(" l S\n");
            }

            return content.ToString();
        }

        /// <summary>
        /// A PDF written by hand (no library here writes layers or map coordinates). Every page
        /// can use the layers "Property Boundary" (/L1) and "Water Property Connection" (/L2).
        /// </summary>
        private string RawPdf(string relativePath, params RawPage[] pages)
        {
            int first = 5;   // 1 catalog, 2 pages, 3 and 4 the layers; then a page and its contents, in turn
            var objects = new List<string>
            {
                "<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [3 0 R 4 0 R] /D << /Order [3 0 R 4 0 R] >> >> >>",
                "<< /Type /Pages /Kids [" + string.Join(" ", pages.Select((p, i) => (first + 2 * i) + " 0 R")) + "] /Count " + pages.Length + " >>",
                "<< /Type /OCG /Name (Property Boundary) >>",
                "<< /Type /OCG /Name (Water Property Connection) >>",
            };
            for (int i = 0; i < pages.Length; i++)
            {
                objects.Add("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 " + N(pages[i].Width) + " " + N(pages[i].Height) + "] " +
                    "/Resources << /Properties << /L1 3 0 R /L2 4 0 R >> >> /Contents " + (first + 2 * i + 1) + " 0 R " + pages[i].Extra + " >>");
                objects.Add("<< /Length " + pages[i].Content.Length + " >>\nstream\n" + pages[i].Content + "\nendstream");
            }

            var pdf = new StringBuilder("%PDF-1.7\n");
            var offsets = new List<int>();
            for (int i = 0; i < objects.Count; i++)
            {
                offsets.Add(pdf.Length);
                pdf.Append(i + 1).Append(" 0 obj\n").Append(objects[i]).Append("\nendobj\n");
            }

            int xref = pdf.Length;
            pdf.Append("xref\n0 ").Append(objects.Count + 1).Append("\n0000000000 65535 f \n");
            foreach (int offset in offsets)
            {
                pdf.Append(offset.ToString("0000000000", CultureInfo.InvariantCulture)).Append(" 00000 n \n");
            }

            pdf.Append("trailer\n<< /Size ").Append(objects.Count + 1).Append(" /Root 1 0 R >>\nstartxref\n").Append(xref).Append("\n%%EOF\n");

            string path = Path.Combine(_folder, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, Encoding.ASCII.GetBytes(pdf.ToString()));
            return path;
        }

        private static readonly double[] Frame = { 25.5, 32.6, 661.1, 526.7 };

        /// <summary>
        /// A water authority's plan at 1:1,000 that says where it is, with the streets'
        /// boundaries on their own layer and its pipes (which run along other lines) on another.
        /// </summary>
        private RawPage WaterPlan(List<BydaSegment> streets)
        {
            double metresPerPoint = 1000 * BydaPlan.PointMetres;
            double cx = (Frame[0] + Frame[2]) / 2, cy = (Frame[1] + Frame[3]) / 2;
            List<BydaSegment> OnThePlan(IEnumerable<BydaSegment> lines) => lines
                .Select(s => new BydaSegment(cx + s.X1 / metresPerPoint, cy + s.Y1 / metresPerPoint, cx + s.X2 / metresPerPoint, cy + s.Y2 / metresPerPoint))
                .ToList();

            var gpts = new List<double>();
            foreach ((double x, double y) in new[] { (Window[0], Window[1]), (Window[0], Window[3]), (Window[2], Window[3]), (Window[2], Window[1]) })
            {
                Mga.ToGeographic(x, y, 55, out double lat, out double lon);
                gpts.Add(lat);
                gpts.Add(lon);
            }

            return new RawPage
            {
                Width = 842,
                Height = 595,
                Content = "/OC /L2 BDC\n" + Strokes(OnThePlan(Streets(99, 220)), "0 0 1", 1) + "EMC\n"
                    + "/OC /L1 BDC\n" + Strokes(OnThePlan(streets), "0.4 0.4 0.4", 0.5) + "EMC\n",
                Extra = "/VP [ << /Type /Viewport /BBox [" + string.Join(" ", Frame.Select(N)) + "] /Measure << /Type /Measure /Subtype /GEO " +
                    "/Bounds [0 0 0 1 1 1 1 0] /GPTS [" + string.Join(" ", gpts.Select(g => g.ToString("0.########", CultureInfo.InvariantCulture))) + "] " +
                    "/LPTS [0 0 0 1 1 1 1 0] /GCS << /Type /PROJCS /WKT (PROJCS[\"GDA_1994_MGA_Zone_55\"]) >> >> >> ]",
            };
        }

        [Fact]
        public void ATelecomPlanInAFolderOfResponsesIsPlacedByTheWaterPlansBoundaries()
        {
            List<BydaSegment> streets = Streets(7, 220);
            string responses = Path.Combine(_folder, "extracted");
            RawPdf(Path.Combine("extracted", "Referrals", "261100001 Sample Water", "ASSET 261100001.pdf"), WaterPlan(streets));

            // The telecom plan: boundaries in red, cables in green; and a second page with the
            // same cables and more, but no boundaries.
            double originE = CentreE - 160, originN = CentreN - 230;
            List<BydaSegment> boundaries = OnAPage(OnTheGrid(streets.Where((s, i) => i % 3 != 0)), 974, 5.7, originE, originN);
            List<BydaSegment> cables = OnAPage(OnTheGrid(Streets(55, 150)), 974, 5.7, originE, originN);
            List<BydaSegment> more = OnAPage(OnTheGrid(Streets(56, 100)), 974, 5.7, originE, originN);
            RawPdf(
                Path.Combine("extracted", "Referrals", "261100002 Sample Telecom", "261100002.pdf"),
                new RawPage { Width = 842, Height = 1191, Content = Strokes(cables, "0 0.4 0", 0.71) + Strokes(boundaries, "1 0 0", 0.71) },
                new RawPage { Width = 842, Height = 1191, Content = Strokes(cables, "0 0.4 0", 0.71) + Strokes(more, "0 0 0", 0.3) },
                new RawPage { Width = 595, Height = 842, Content = Strokes(more, "0 0 0", 0.3) });

            List<BydaPlan> plans = BydaPlans.Locate(responses, out List<string> problems);

            Assert.Empty(problems);
            Assert.Equal(3, plans.Count);
            BydaPlan water = plans[0];
            Assert.Equal(BydaPlanMethod.Georeferenced, water.Method);
            Assert.Equal("Sample Water", water.Authority);
            Assert.NotNull(water.Frame);

            BydaPlan telecom = plans[1];
            Assert.Equal(BydaPlanMethod.Matched, telecom.Method);
            Assert.Equal("Sample Telecom", telecom.Authority);
            Assert.Equal("261100002", telecom.ReferralId);
            Assert.Equal(1, telecom.Page);
            Assert.Equal(MgaDatum.Gda94, telecom.Datum);
            Assert.Equal(55, telecom.Zone);
            Assert.Contains("Sample Water", telecom.How);
            Assert.Contains("% of its boundaries", telecom.Accuracy);
            Assert.InRange(telecom.Scale, 974 * 0.995, 974 * 1.005);
            Assert.InRange(telecom.RotationDegrees, 5.7 - 0.25, 5.7 + 0.25);

            // The page point that is really at the middle of the water plan lands there.
            List<BydaSegment> middle = OnAPage(new[] { new BydaSegment(CentreE, CentreN, CentreE, CentreN) }, 974, 5.7, originE, originN);
            telecom.ToGrid(middle[0].X1, middle[0].Y1, out double e, out double n);
            Assert.InRange(e, CentreE - 1, CentreE + 1);
            Assert.InRange(n, CentreN - 1, CentreN + 1);

            // The second page has no boundaries of its own, but is drawn over the same cables.
            BydaPlan second = plans[2];
            Assert.Equal(2, second.Page);
            Assert.Equal(BydaPlanMethod.Matched, second.Method);
            Assert.Contains("page 1", second.How);
            Assert.Equal(telecom.Easting, second.Easting);
            Assert.Equal(telecom.Northing, second.Northing);
            Assert.Equal(telecom.MetresPerPoint, second.MetresPerPoint);
            Assert.Equal(telecom.RotationDegrees, second.RotationDegrees);

            // Asked again, the same answer comes back without the fitting being done again.
            var watch = System.Diagnostics.Stopwatch.StartNew();
            Assert.Equal(3, BydaPlans.Locate(responses, out _).Count);
            Assert.InRange(watch.ElapsedMilliseconds, 0, 1000);
        }

        [Fact]
        public void WithNoPlanThatSaysWhereItIsNothingIsFitted()
        {
            List<BydaSegment> boundaries = OnAPage(OnTheGrid(Streets(7, 220)), 974, 5.7, CentreE - 160, CentreN - 230);
            string path = RawPdf("telecom.pdf", new RawPage { Width = 842, Height = 1191, Content = Strokes(boundaries, "1 0 0", 0.71) });

            Assert.Empty(BydaPlans.Locate(path, out List<string> problems));
            Assert.Empty(problems);
            Assert.Single(BydaResponsePdf.Read(path).Unplaced);
        }
    }
}
