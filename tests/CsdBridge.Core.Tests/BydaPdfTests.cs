using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using CsdBridge.Core.Byda;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using Xunit;

namespace CsdBridge.Core.Tests
{
    /// <summary>
    /// Reading Before You Dig's PDF of the responses: who answered, and where each plan goes.
    /// The sites and owners here are made up; the layouts copy BYDA's.
    /// </summary>
    public class BydaPdfTests : IDisposable
    {
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "csd-byda-pdf-" + Guid.NewGuid().ToString("N"));

        public BydaPdfTests()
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

        // ------------------------------------------------------------------ the grid

        [Theory]
        [InlineData(-42.50808, 147.91709, 575344.3213, 5293402.2732)]
        [InlineData(-41.41477, 147.17176, 514354.3477, 5415183.6377)]
        [InlineData(-37.0, 144.0, 233037.8798, 5900919.3067)]
        public void LatitudeAndLongitudeToMga(double lat, double lon, double easting, double northing)
        {
            Mga.FromGeographic(lat, lon, 55, out double e, out double n);
            Assert.Equal(easting, e, 3);
            Assert.Equal(northing, n, 3);

            Mga.ToGeographic(e, n, 55, out double lat2, out double lon2);
            Assert.Equal(lat, lat2, 8);
            Assert.Equal(lon, lon2, 8);
        }

        [Fact]
        public void ZoneFromLongitude()
        {
            Assert.Equal(55, Mga.ZoneFor(147.3));
            Assert.Equal(56, Mga.ZoneFor(151.2));
            Assert.Equal(50, Mga.ZoneFor(115.9));
        }

        [Theory]
        [InlineData(575344.6, 5293403.4, 0.4087, 1.4298)]
        [InlineData(514354.8, 5415183.0, 0.4282, 1.4402)]
        [InlineData(320000.0, 5800000.0, 0.4888, 1.4721)]
        public void Gda2020IsAboutAMetreAndAHalfFromGda94(double easting, double northing, double dEast, double dNorth)
        {
            Mga.Gda94ToGda2020Shift(easting, northing, 55, out double de, out double dn);
            Assert.InRange(de, dEast - 0.002, dEast + 0.002);
            Assert.InRange(dn, dNorth - 0.002, dNorth + 0.002);
        }

        // ------------------------------------------------------------------ a plan's position

        private const double PageWidth = 842, PageHeight = 595;
        private static readonly double[] Frame = { 25.5, 32.6, 661.1, 526.7 };

        /// <summary>The corner coordinates a GeoPDF would give for a map frame: lower-left, upper-left, upper-right, lower-right.</summary>
        private static double[] Corners(double centreE, double centreN, double scale, double rotationDegrees, int decimals)
        {
            double metresPerPoint = scale * BydaPlan.PointMetres;
            double hw = (Frame[2] - Frame[0]) / 2 * metresPerPoint, hh = (Frame[3] - Frame[1]) / 2 * metresPerPoint;
            double r = rotationDegrees * Math.PI / 180;
            var gpts = new List<double>();
            foreach ((double x, double y) in new[] { (-hw, -hh), (-hw, hh), (hw, hh), (hw, -hh) })
            {
                double e = centreE + Math.Cos(r) * x - Math.Sin(r) * y;
                double n = centreN + Math.Sin(r) * x + Math.Cos(r) * y;
                Mga.ToGeographic(e, n, 55, out double lat, out double lon);
                gpts.Add(Math.Round(lat, decimals));
                gpts.Add(Math.Round(lon, decimals));
            }

            return gpts.ToArray();
        }

        private const string Wkt = "PROJCS[\"GDA_1994_MGA_Zone_55\",GEOGCS[\"GCS_GDA_1994\",DATUM[\"D_GDA_1994\"]],PARAMETER[\"Central_Meridian\",147.0]]";

        [Fact]
        public void GeoPdfCornersRoundedToAMetreStillGiveTheExactScale()
        {
            // ArcGIS writes five decimal places: about a metre on the ground.
            double[] gpts = Corners(520000, 5250000, 1000, 0, 5);
            BydaPlan? plan = BydaGeoref.FromViewport(Frame, gpts, null, Wkt, PageWidth, PageHeight);

            Assert.NotNull(plan);
            Assert.Equal(BydaPlanMethod.Georeferenced, plan!.Method);
            Assert.Equal(MgaDatum.Gda94, plan.Datum);
            Assert.Equal(55, plan.Zone);
            Assert.Equal(1000, plan.Scale, 6);
            Assert.Equal(0, plan.RotationDegrees);

            plan.ToGrid((Frame[0] + Frame[2]) / 2, (Frame[1] + Frame[3]) / 2, out double e, out double n);
            Assert.InRange(e, 520000 - 1, 520000 + 1);
            Assert.InRange(n, 5250000 - 1, 5250000 + 1);

            // The page's lower-left corner is where an underlay is inserted.
            Assert.InRange(plan.Easting, 520000 - 343.3 * 0.352778 - 1, 520000 - 343.3 * 0.352778 + 1);
        }

        [Fact]
        public void AnOddScaleOrARotatedMapIsKeptAsFitted()
        {
            double[] gpts = Corners(520000, 5250000, 1128, 12, 9);
            BydaPlan? plan = BydaGeoref.FromViewport(Frame, gpts, null, Wkt, PageWidth, PageHeight);

            Assert.NotNull(plan);
            Assert.InRange(plan!.Scale, 1127.5, 1128.5);
            Assert.InRange(plan.RotationDegrees, 11.99, 12.01);
            plan.ToGrid((Frame[0] + Frame[2]) / 2, (Frame[1] + Frame[3]) / 2, out double e, out double n);
            Assert.InRange(e, 520000 - 0.05, 520000 + 0.05);
            Assert.InRange(n, 5250000 - 0.05, 5250000 + 0.05);
        }

        [Fact]
        public void AScalePrintedOnThePageIsTakenWhenTheFitIsCloseToIt()
        {
            double[] gpts = Corners(520000, 5250000, 1128, 0, 5);
            BydaPlan? plan = BydaGeoref.FromViewport(Frame, gpts, null, Wkt, PageWidth, PageHeight, BydaGeoref.StatedScales("Scale 1 : 1,128 at A4"));
            Assert.Equal(1128, plan!.Scale, 6);

            Assert.Equal(new[] { 1000.0, 2500.0 }, BydaGeoref.StatedScales("1:1000 on A3, 1:2,500 on A4, ratio 3:2"));
        }

        [Fact]
        public void CornersThatDoNotMakeAMapToScaleAreRefused()
        {
            double[] gpts = Corners(520000, 5250000, 1000, 0, 5);
            (gpts[0], gpts[4]) = (gpts[4], gpts[0]);   // lower-left and upper-right latitudes swapped
            Assert.Null(BydaGeoref.FromViewport(Frame, gpts, null, Wkt, PageWidth, PageHeight));
            Assert.Null(BydaGeoref.FromViewport(Frame, new double[] { -42, 147 }, null, Wkt, PageWidth, PageHeight));
        }

        [Fact]
        public void Gda2020InTheDescriptionIsNoticed()
        {
            double[] gpts = Corners(520000, 5250000, 500, 0, 6);
            BydaPlan? plan = BydaGeoref.FromViewport(Frame, gpts, null, "PROJCS[\"GDA2020_MGA_Zone_55\"]", PageWidth, PageHeight);
            Assert.Equal(MgaDatum.Gda2020, plan!.Datum);
            Assert.Equal(500, plan.Scale, 6);
        }

        [Fact]
        public void TheTowgs84OfAGda94DescriptionIsNotWgs84()
        {
            double[] gpts = Corners(520000, 5250000, 500, 0, 6);
            const string gdal = "PROJCS[\"GDA94 / MGA zone 55\",GEOGCS[\"GDA94\",DATUM[\"Geocentric_Datum_of_Australia_1994\",SPHEROID[\"GRS 1980\",6378137,298.257222101],TOWGS84[0,0,0,0,0,0,0]]],PARAMETER[\"central_meridian\",147]]";
            Assert.Equal(MgaDatum.Gda94, BydaGeoref.FromViewport(Frame, gpts, null, gdal, PageWidth, PageHeight)!.Datum);
            Assert.Equal(MgaDatum.Gda2020, BydaGeoref.FromViewport(Frame, gpts, null, "GEOGCS[\"GCS_WGS_1984\"]", PageWidth, PageHeight)!.Datum);
        }

        [Fact]
        public void PlacementShiftsToTheDrawingsDatumAndUnits()
        {
            BydaPlan plan = BydaGeoref.FromViewport(Frame, Corners(520000, 5250000, 1000, 0, 7), null, Wkt, PageWidth, PageHeight)!;

            BydaPlacement same = plan.PlacementFor(MgaDatum.Gda94, 1);
            Assert.Equal(plan.Easting, same.X, 6);
            Assert.Equal(plan.Northing, same.Y, 6);
            Assert.Equal(1000 * BydaPlan.PointMetres, same.UnitsPerPoint, 9);

            BydaPlacement moved = plan.PlacementFor(MgaDatum.Gda2020, 1);
            Assert.InRange(moved.X - same.X, 0.35, 0.50);
            Assert.InRange(moved.Y - same.Y, 1.35, 1.50);

            BydaPlacement millimetres = plan.PlacementFor(MgaDatum.Gda94, 1000);
            Assert.Equal(plan.Easting * 1000, millimetres.X, 3);
            Assert.Equal(1000 * 1000 * BydaPlan.PointMetres, millimetres.UnitsPerPoint, 6);
        }

        // ------------------------------------------------------------------ TasNetworks sheets

        [Fact]
        public void ATasNetworksSheetNumberGivesItsCorner()
        {
            Assert.True(BydaGeoref.TryParseSheetNumber("5-51-23404560.pdf", out string sheet, out double e, out double n));
            Assert.Equal("5-51-23404560", sheet);
            Assert.Equal(523400, e);
            Assert.Equal(5145600, n);

            Assert.False(BydaGeoref.TryParseSheetNumber("ASSET 261100001.pdf", out _, out _, out _));
            Assert.False(BydaGeoref.TryParseSheetNumber("15-51-23404560", out _, out _, out _));
        }

        [Fact]
        public void ATasNetworksSheetIsPlacedFromItsNumber()
        {
            BydaPlan? plan = BydaGeoref.FromTasNetworksSheet("5-51-23404560.pdf", 1683.78, 1190.55);

            Assert.NotNull(plan);
            Assert.Equal(BydaPlanMethod.SheetGrid, plan!.Method);
            Assert.InRange(plan.Scale, 841, 843);

            // The frame's lower-left corner is the sheet number, moved from the old grid to MGA94.
            plan.ToGrid(0.37, 1190.55 - 980.35, out double e, out double n);
            Assert.Equal(523400 + 113.1, e, 2);
            Assert.Equal(5145600 + 182.3, n, 2);

            // And the frame is 500 m by 250 m.
            plan.ToGrid(1683.72, 1190.55 - 138.67, out double e2, out double n2);
            Assert.Equal(500, e2 - e, 1);
            Assert.Equal(250, n2 - n, 1);

            // Not a sheet-sized page: the number alone isn't trusted.
            Assert.Null(BydaGeoref.FromTasNetworksSheet("5-51-23404560.pdf", 842, 595));
        }

        // ------------------------------------------------------------------ reading text

        private static BydaResponsePdf.PdfWord W(string text, double left, double bottom, double size = 9) =>
            new BydaResponsePdf.PdfWord(text, left, left + text.Length * size * 0.5, bottom, size * 0.7);

        [Fact]
        public void WordsBecomeLinesAndTableCells()
        {
            List<List<string>> lines = BydaResponsePdf.Lines(new[]
            {
                W("Page", 538, 528), W("Authority", 34, 528), W("Status", 454, 528),
                W("Sample", 55, 463), W("Water", 88, 463.4), W("Received", 454, 463), W("3", 538, 463),
                W("Job", 22, 801), W("ID", 37, 801), W("51234567", 47, 801),
            });

            Assert.Equal(3, lines.Count);
            Assert.Equal(new[] { "Job ID 51234567" }, lines[0]);
            Assert.Equal(new[] { "Authority", "Status", "Page" }, lines[1]);
            Assert.Equal(new[] { "Sample Water", "Received", "3" }, lines[2]);
        }

        [Fact]
        public void AnOwnersPageGivesItsReferralAndFiles()
        {
            BydaPdfSection? section = BydaResponsePdf.ParseDivider(new[]
            {
                new[] { "Job ID 51234567" },
                new[] { "Sample Power Pty Ltd (Distribution and" },
                new[] { "Transmission)" },
                new[] { "Referral", "Member Phone" },
                new[] { "261100002", "1300 000 000" },
                new[] { "Responses from this member" },
                new[] { "Response received Thu 3 Dec 2026 1.24pm" },
                new[] { "File name", "Page" },
                new[] { "Response Body", "22" },
                new[] { "261100002.pdf", "23" },
                new[] { "5-51-23404560.pdf", "27" },
                new[] { "Created for A Person at Thu 03 December 2026 1.51 pm", "Page 21" },
            }, 21);

            Assert.NotNull(section);
            Assert.Equal("Sample Power Pty Ltd (Distribution and Transmission)", section!.Authority);
            Assert.Equal("261100002", section.ReferralId);
            Assert.Equal("1300 000 000", section.Phone);
            Assert.Equal("Thu 3 Dec 2026 1.24pm", section.Received);
            Assert.Equal(new[] { "Response Body", "261100002.pdf", "5-51-23404560.pdf" }, section.Files.Select(f => f.Name));
            Assert.Equal(new[] { 22, 23, 27 }, section.Files.Select(f => f.FirstPage));

            // A page of an owner's own document is not one of BYDA's.
            Assert.Null(BydaResponsePdf.ParseDivider(new[] { new[] { "Job ID 51234567" }, new[] { "Referral", "261100002" } }, 3));
        }

        // ------------------------------------------------------------------ whole PDFs

        private sealed class Sheet
        {
            public double Width = 595.28, Height = 841.89;
            public readonly List<(string text, double x, double y)> Text = new List<(string, double, double)>();

            public Sheet Add(double x, double y, string text)
            {
                Text.Add((text, x, y));
                return this;
            }
        }

        private static Sheet Divider(string owner, string referral, string phone, string? received, params (string name, int page)[] files)
        {
            Sheet sheet = new Sheet()
                .Add(22, 801, "Job ID 51234567").Add(22, 787, owner)
                .Add(33, 747, "Referral").Add(160, 747, "Member Phone")
                .Add(33, 731, referral).Add(160, 731, phone)
                .Add(33, 688, "Responses from this member");
            if (received != null)
            {
                sheet.Add(33, 650, "Response received " + received);
            }

            sheet.Add(33, 614, "File name").Add(518, 614, "Page");
            double y = 583;
            foreach ((string name, int page) in files)
            {
                sheet.Add(33, y, name).Add(518, y, page.ToString(CultureInfo.InvariantCulture));
                y -= 21;
            }

            return sheet.Add(22, 22, "Created for A Person at Thu 03 December 2026 1.51 pm").Add(545, 22, "Page");
        }

        /// <summary>A PDF laid out as BYDA lays out its PDF of the responses: three owners, one yet to answer.</summary>
        private string CombinedPdf(string name = "BYDA Responses - Enquiry 51234567.pdf")
        {
            var sheets = new List<Sheet>
            {
                new Sheet()
                    .Add(22, 801, "Job ID 51234567").Add(22, 787, "12 Example St")
                    .Add(214, 724, "Received 2 of 3 responses")
                    .Add(214, 692, "12 Example St, Sampletown TAS 7000")
                    .Add(214, 673, "Job dates").Add(214, 662, "14/12/2026 - 21/12/2026")
                    .Add(214, 640, "These plans expire on").Add(214, 629, "31 Dec 2026")
                    .Add(214, 607, "Lodged by").Add(214, 597, "A Person")
                    .Add(34, 528, "Authority").Add(454, 528, "Status").Add(538, 528, "Page")
                    .Add(55, 499, "BYDA Confirmation").Add(538, 499, "2")
                    .Add(55, 463, "Sample Water").Add(454, 463, "Received").Add(538, 463, "3")
                    .Add(55, 445, "Sample Power Pty Ltd (Distribution)").Add(454, 445, "Received").Add(538, 445, "5")
                    .Add(55, 427, "Sample Telco").Add(454, 427, "Pending").Add(538, 427, "7")
                    .Add(22, 22, "Created for A Person at Thu 03 December 2026 1.51 pm").Add(545, 22, "Page 1"),
                new Sheet()
                    .Add(16, 800, "Job No 51234567")
                    .Add(16, 620, "Enquiry date").Add(110, 620, "Start date").Add(200, 620, "End date")
                    .Add(16, 608, "03/12/2026").Add(110, 608, "14/12/2026").Add(200, 608, "21/12/2026"),
                Divider("Sample Water", "261100001", "13 00 00", "Thu 3 Dec 2026 1.23pm", ("Response Body", 4), ("ASSET 261100001.pdf", 4)),
                new Sheet { Width = 842, Height = 595 }.Add(40, 40, "Scale 1:1,000"),
                Divider("Sample Power Pty Ltd (Distribution)", "261100002", "1300 000 000", "Thu 3 Dec 2026 1.24pm", ("5-51-23404560.pdf", 6)),
                new Sheet { Width = 1683.78, Height = 1190.55 }.Add(40, 40, "INDEX TO ADJOINING SHEETS"),
                Divider("Sample Telco", "261100003", "1800 000 000", null),
                new Sheet().Add(22, 801, "Job ID 51234567").Add(22, 787, "12 Example St").Add(22, 700, "End of document"),
            };

            var builder = new PdfDocumentBuilder();
            PdfDocumentBuilder.AddedFont font = builder.AddStandard14Font(Standard14Font.Helvetica);
            foreach (Sheet sheet in sheets)
            {
                PdfPageBuilder page = builder.AddPage(sheet.Width, sheet.Height);
                foreach ((string text, double x, double y) in sheet.Text)
                {
                    page.AddText(text, 9, new PdfPoint(x, y), font);
                }
            }

            string path = Path.Combine(_folder, name);
            File.WriteAllBytes(path, builder.Build());
            return path;
        }

        [Fact]
        public void TheCombinedPdfNamesEveryOwnerItsStatusAndItsFiles()
        {
            BydaResponsePdf pdf = BydaResponsePdf.Read(CombinedPdf());

            Assert.True(pdf.IsCombined);
            Assert.Equal(8, pdf.PageCount);
            Assert.Equal("51234567", pdf.JobNumber);
            Assert.Equal("12 Example St, Sampletown TAS 7000", pdf.Address);
            Assert.Equal(new DateTime(2026, 12, 3), pdf.EnquiryDate);
            Assert.Equal(new DateTime(2026, 12, 31), pdf.ExpiryDate);
            Assert.Equal(new DateTime(2026, 12, 3), pdf.Created);

            Assert.Equal(new[] { "Sample Water", "Sample Power Pty Ltd (Distribution)", "Sample Telco" }, pdf.Sections.Select(s => s.Authority));
            Assert.Equal(new[] { "261100001", "261100002", "261100003" }, pdf.Sections.Select(s => s.ReferralId));
            Assert.Equal(new[] { "Received", "Received", "Pending" }, pdf.Sections.Select(s => s.Status));
            Assert.Equal(new[] { 3, 5, 7 }, pdf.Sections.Select(s => s.Page));
            Assert.Equal("13 00 00", pdf.Sections[0].Phone);
            Assert.Equal("Thu 3 Dec 2026 1.23pm", pdf.Sections[0].Received);
            Assert.Null(pdf.Sections[2].Received);
            Assert.Empty(pdf.Sections[2].Files);

            BydaPdfFile sheet = Assert.Single(pdf.Sections[1].Files);
            Assert.Equal("5-51-23404560.pdf", sheet.Name);
            Assert.Equal(6, sheet.FirstPage);
            Assert.Equal(6, sheet.LastPage);
        }

        [Fact]
        public void TheCombinedPdfsSheetPlanIsLocatedAndNamedForItsOwner()
        {
            BydaResponsePdf pdf = BydaResponsePdf.Read(CombinedPdf());

            BydaPlan plan = Assert.Single(pdf.Plans);
            Assert.Equal(6, plan.Page);
            Assert.Equal("Sample Power Pty Ltd (Distribution)", plan.Authority);
            Assert.Equal("261100002", plan.ReferralId);
            Assert.Equal("5-51-23404560.pdf", plan.FileName);
            Assert.Equal(BydaPlanMethod.SheetGrid, plan.Method);
            Assert.Equal(pdf.Path, plan.PdfPath);
            Assert.Equal("BYDA-Sample Power", BydaPlans.LayerFor(plan.Authority));
        }

        [Fact]
        public void TheCombinedPdfFillsInTheChecklist()
        {
            string path = CombinedPdf();
            var record = new BydaChecklistFile();
            record.SetFromPdf(BydaResponsePdf.ReadCached(path));
            List<BydaResponseFile> files = BydaResponses.List(path, out bool truncated);

            Assert.False(truncated);
            Assert.Equal(3, files.Count);
            Assert.Equal("261100001 Sample Water/ASSET 261100001.pdf", files[1].RelativePath);
            Assert.Equal(4, files[1].FirstPage);

            var settings = new BydaSettings { ValidDays = 30, Authorities = { new BydaAuthority { Name = "Sample Water", Assets = "Water" } } };
            BydaChecklist list = BydaChecklist.Build(settings, record, files, new DateTime(2026, 12, 10));

            Assert.Equal(BydaOverall.Incomplete, list.Overall);
            Assert.Equal(new[] { BydaRowState.Received, BydaRowState.Received, BydaRowState.Waiting }, list.Rows.Select(r => r.State));
            Assert.Equal("Water", list.Rows[0].Assets);
            Assert.Equal("Pending", list.Rows[2].BydaStatus);
            Assert.Equal("51234567", list.JobNumber);
            Assert.False(list.Stale);
            Assert.Contains("plans expire on 31 Dec 2026", list.Detail);

            // BYDA's expiry date decides staleness, not the office's 30 days.
            BydaChecklist later = BydaChecklist.Build(settings, record, files, new DateTime(2027, 1, 1));
            Assert.True(later.Stale);
            Assert.Contains("plans expired on 31 Dec 2026", later.Detail);
            BydaChecklist lastDay = BydaChecklist.Build(new BydaSettings { ValidDays = 7 }, record, files, new DateTime(2026, 12, 31));
            Assert.False(lastDay.Stale);
        }

        [Fact]
        public void TheRecordKeepsTheExpiryDateAndTheDrawingsDatum()
        {
            var record = new BydaChecklistFile { DrawingDatum = "GDA94" };
            record.SetFromPdf(BydaResponsePdf.Read(CombinedPdf()));
            record.Save(_folder);

            BydaChecklistFile again = BydaChecklistFile.Load(Path.Combine(_folder, BydaChecklistFile.FileName));
            Assert.Equal(new DateTime(2026, 12, 31), again.ExpiryDateValue);
            Assert.Equal(new DateTime(2026, 12, 3), again.EnquiryDateValue);
            Assert.Equal("GDA94", again.DrawingDatum);
            Assert.Equal(3, again.Referrals.Count);
        }

        /// <summary>A one-page PDF whose page carries a GeoPDF viewport, written by hand (no library writes one).</summary>
        private string GeoPdf(string relativePath, double[] gpts, bool indirect)
        {
            string numbers = string.Join(" ", gpts.Select(g => g.ToString("0.#####", CultureInfo.InvariantCulture)));
            string measure = "<< /Type /Measure /Subtype /GEO /Bounds [0 0 0 1 1 1 1 0] /GPTS [" + numbers + "] /LPTS [0 0 0 1 1 1 1 0] " +
                "/GCS << /Type /PROJCS /WKT (PROJCS[\"GDA_1994_MGA_Zone_55\"]) >> >>";
            string frame = string.Join(" ", Frame.Select(f => f.ToString("0.###", CultureInfo.InvariantCulture)));
            var objects = new List<string>
            {
                "<< /Type /Catalog /Pages 2 0 R >>",
                "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 842 595] /Resources << >> /Contents 4 0 R /VP [ << /Type /Viewport /BBox [" + frame + "] /Measure " + (indirect ? "5 0 R" : measure) + " >> ] >>",
                "<< /Length 0 >>\nstream\n\nendstream",
            };
            if (indirect)
            {
                objects.Add(measure);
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

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AGeoPdfPageIsLocatedFromItsViewport(bool indirect)
        {
            string path = GeoPdf("plan.pdf", Corners(520000, 5250000, 1000, 0, 5), indirect);
            BydaResponsePdf pdf = BydaResponsePdf.Read(path);

            Assert.False(pdf.IsCombined);
            BydaPlan plan = Assert.Single(pdf.Plans);
            Assert.Equal(1, plan.Page);
            Assert.Equal("plan.pdf", plan.FileName);
            Assert.Equal(BydaPlanMethod.Georeferenced, plan.Method);
            Assert.Equal(1000, plan.Scale, 6);
            Assert.Equal(842, plan.WidthPoints, 3);
            plan.ToGrid((Frame[0] + Frame[2]) / 2, (Frame[1] + Frame[3]) / 2, out double e, out double n);
            Assert.InRange(e, 520000 - 1, 520000 + 1);
            Assert.InRange(n, 5250000 - 1, 5250000 + 1);
        }

        [Fact]
        public void PlansInAFolderOfResponsesAreNamedForTheFolderTheyAreIn()
        {
            string responses = Path.Combine(_folder, "extracted");
            GeoPdf(Path.Combine("extracted", "Referrals", "261100001 Sample Water", "ASSET 261100001.pdf"), Corners(520000, 5250000, 1000, 0, 5), false);
            File.WriteAllText(Path.Combine(responses, "Referrals", "261100001 Sample Water", "Mail Body.html"), "<p>hello</p>");
            File.WriteAllText(Path.Combine(responses, "broken.pdf"), "not a pdf");

            List<BydaPlan> plans = BydaPlans.Locate(responses, out List<string> problems);

            BydaPlan plan = Assert.Single(plans);
            Assert.Equal("Sample Water", plan.Authority);
            Assert.Equal("261100001", plan.ReferralId);
            Assert.Equal("ASSET 261100001.pdf", plan.FileName);
            Assert.Contains(problems, p => p.Contains("broken.pdf"));

            Assert.Empty(BydaPlans.Locate(Path.Combine(_folder, "responses.zip"), out problems));
            Assert.Contains("zip", Assert.Single(problems));
        }

        [Theory]
        [InlineData("TasWater", "BYDA-TasWater")]
        [InlineData("Sample Power Pty Ltd (Distribution and Transmission)", "BYDA-Sample Power")]
        [InlineData("Telco VIC/TAS", "BYDA-Telco VIC TAS")]
        [InlineData("", "BYDA-Plans")]
        public void LayerNamesComeFromTheOwner(string owner, string layer)
        {
            Assert.Equal(layer, BydaPlans.LayerFor(owner));
        }

        [Fact]
        public void APdfThatIsNotBydasIsOneResponseFile()
        {
            string path = GeoPdf("ASSET 261100001.pdf", Corners(520000, 5250000, 1000, 0, 5), false);
            List<BydaResponseFile> files = BydaResponses.List(path, out _);
            Assert.Equal("ASSET 261100001.pdf", Assert.Single(files).RelativePath);
        }
    }
}
