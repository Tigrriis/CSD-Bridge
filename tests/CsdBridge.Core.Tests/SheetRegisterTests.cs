using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CsdBridge.Core.Sheets;
using Xunit;

namespace CsdBridge.Core.Tests
{
    /// <summary>The sheet register behind AISHEETS: naming, revisions, title blocks, the layout link, storage and the CSV.</summary>
    public class SheetRegisterTests
    {
        private static readonly SheetRegisterSettings Settings = new SheetRegisterSettings();

        // ------------------------------------------------------------------ layout names

        [Theory]
        [InlineData("C00-01 COVER SHEET", "C00-01", "COVER SHEET")]
        [InlineData("C20-01 LAYOUT AND GRADING PLAN", "C20-01", "LAYOUT AND GRADING PLAN")]
        [InlineData("  C23-02   ROAD CROSS SECTIONS ", "C23-02", "ROAD CROSS SECTIONS")]
        [InlineData("C10-01 - EXISTING SITE PLAN", "C10-01", "EXISTING SITE PLAN")]
        [InlineData("SK01 SKETCH", "SK01", "SKETCH")]
        [InlineData("101 SITE PLAN", "101", "SITE PLAN")]
        [InlineData("C-101", "C-101", "")]
        [InlineData("Layout1", "", "Layout1")]
        [InlineData("WORKING SHEET", "", "WORKING SHEET")]
        [InlineData("", "", "")]
        public void SheetNumberAndTitleComeFromTheLayoutName(string name, string number, string title)
        {
            SheetNaming.ParseLayoutName(name, null, out string n, out string t);
            Assert.Equal(number, n);
            Assert.Equal(title, t);
        }

        [Fact]
        public void LayoutNamesAvoidCharactersLayoutsCantHave()
        {
            Assert.Equal("C40-01 SEWER - WATER PLAN", SheetNaming.LayoutNameFor("C40-01", "SEWER / WATER PLAN"));
            Assert.Equal("C40-01 SEWER AND WATER PLAN", SheetNaming.LayoutNameFor(" C40-01 ", "  SEWER   AND WATER PLAN "));
            Assert.Equal("TITLE ONLY", SheetNaming.LayoutNameFor("", "TITLE ONLY"));
            Assert.Equal(255, SheetNaming.LayoutNameFor("C1", new string('X', 400)).Length);
        }

        [Fact]
        public void ABadNumberPatternFallsBackToTheDefault()
        {
            SheetNaming.ParseLayoutName("C00-01 COVER", "([unclosed", out string n, out _);
            Assert.Equal("C00-01", n);
        }

        // ------------------------------------------------------------------ revisions

        [Theory]
        [InlineData("P4", "P5")]
        [InlineData("P9", "P10")]
        [InlineData("P09", "P10")]
        [InlineData("A", "B")]
        [InlineData("Z", "AA")]
        [InlineData("AZ", "BA")]
        [InlineData("0", "1")]
        [InlineData("2A", "2B")]
        [InlineData("rev c", "rev d")]
        [InlineData("", null)]
        [InlineData("P4-", null)]
        public void NextRevision(string current, string? next)
        {
            Assert.Equal(next, SheetNaming.NextRevision(current));
        }

        [Fact]
        public void ASheetWithNoRevisionsIsOfferedTheFirstOfTheSeries()
        {
            Assert.Equal("P1", SheetNaming.SuggestRevision(new SheetRecord(), Settings));
            var sheet = new SheetRecord { Revisions = { new RevisionEntry("P3", "X", "01/01/2026"), new RevisionEntry("P4", "Y", "02/01/2026") } };
            Assert.Equal("P5", SheetNaming.SuggestRevision(sheet, Settings));
            Assert.Equal("P4", sheet.CurrentRev);
            Assert.Equal("02/01/2026", sheet.CurrentDate);
        }

        [Theory]
        [InlineData("T1", "T1", true)]
        [InlineData("T12", "T1", true)]
        [InlineData("t3", "T1", true)]
        [InlineData("TA", "T1", false)]
        [InlineData("P1", "T1", false)]
        [InlineData("T", "T1", false)]
        [InlineData("B", "A", true)]
        [InlineData("P1", "A", false)]
        [InlineData("12", "0", true)]
        [InlineData("P3", "0", false)]
        public void RevisionSeries(string rev, string first, bool inSeries)
        {
            Assert.Equal(inSeries, SheetNaming.InSeries(rev, first));
        }

        [Fact]
        public void TheStatusOfAnIssuePicksTheRevisionSeries()
        {
            RevisionEntry R(string rev) => new RevisionEntry(rev, "", "");
            var fresh = new SheetRecord();
            var prelim = new SheetRecord { Revisions = { R("P1"), R("P2"), R("P5") } };
            var tender = new SheetRecord { Revisions = { R("P1"), R("P5"), R("D1"), R("T1") } };

            Assert.Equal("T1", SheetNaming.SuggestRevision(fresh, Settings, "TENDER"));     // a sheet added at tender
            Assert.Equal("P6", SheetNaming.SuggestRevision(prelim, Settings, "PRELIMINARY"));
            Assert.Equal("D1", SheetNaming.SuggestRevision(prelim, Settings, "DEVELOPMENT APPROVAL"));  // series change
            Assert.Equal("T2", SheetNaming.SuggestRevision(tender, Settings, "tender"));    // case ignored
            Assert.Equal("C1", SheetNaming.SuggestRevision(tender, Settings, "FOR CONSTRUCTION"));
            Assert.Equal("P6", SheetNaming.SuggestRevision(tender, Settings, "PRELIMINARY"));   // back to preliminary
            Assert.Equal("C1", SheetNaming.SuggestRevision(tender, Settings, "BUILDING APPROVAL"));
            var approved = new SheetRecord { Revisions = { R("T2"), R("C1") } };
            Assert.Equal("C2", SheetNaming.SuggestRevision(approved, Settings, "FOR CONSTRUCTION")); // shares the C series
            Assert.Equal("T2", SheetNaming.SuggestRevision(tender, Settings, "AS CONSTRUCTED")); // no series: count on
            Assert.Equal("T2", SheetNaming.SuggestRevision(tender, Settings));

            var none = new SheetRegisterSettings { RevisionSeries = new Dictionary<string, string>() };
            Assert.Equal("P6", SheetNaming.SuggestRevision(prelim, none, "TENDER"));
            Assert.Equal("P1", SheetNaming.SuggestRevision(fresh, none, "TENDER"));
        }

        // ------------------------------------------------------------------ a history per series

        private static RevisionEntry Rev(string rev, string description = "") => new RevisionEntry(rev, description, "01/01/2026");

        private static string Revs(SheetRecord sheet) => string.Join(",", sheet.Revisions.Select(r => r.Rev));

        [Fact]
        public void EachSeriesKeepsItsOwnHistory()
        {
            var sheet = new SheetRecord { Number = "C10-01", Revisions = { Rev("D1"), Rev("D2") } };
            var register = new SheetRegister { Project = { Status = "DEVELOPMENT APPROVAL", ActiveSeries = "D1" }, Sheets = { sheet } };

            register.Project.Status = "BUILDING APPROVAL";              // D to C: the list starts empty
            Assert.Equal(1, SheetSync.ApplySeries(register, Settings));
            Assert.Equal("", Revs(sheet));
            Assert.Equal("C1", register.Project.ActiveSeries);
            Assert.Equal(new[] { "D1", "D2" }, sheet.OtherSeries["D1"].Select(r => r.Rev));
            Assert.Equal("C1", SheetNaming.SuggestRevision(sheet, Settings, register.Project.Status, register.Project.ActiveSeries));

            sheet.Revisions.Add(Rev("C1"));
            register.Project.Status = "FOR CONSTRUCTION";               // same C series: nothing moves
            Assert.Equal(0, SheetSync.ApplySeries(register, Settings));
            Assert.Equal("C1", Revs(sheet));
            Assert.Equal("C2", SheetNaming.SuggestRevision(sheet, Settings, "FOR CONSTRUCTION", "C1"));

            register.Project.Status = "DEVELOPMENT APPROVAL";           // back to D: its history returns
            SheetSync.ApplySeries(register, Settings);
            Assert.Equal("D1,D2", Revs(sheet));
            Assert.Equal("C1", Assert.Single(sheet.OtherSeries["C1"]).Rev);
            Assert.False(sheet.OtherSeries.ContainsKey("D1"));

            // Previewing an issue at another series looks at that series' history.
            Assert.Equal("C2", SheetNaming.SuggestRevision(sheet, Settings, "BUILDING APPROVAL", "D1"));
            Assert.Equal("T1", SheetNaming.SuggestRevision(sheet, Settings, "TENDER", "D1"));

            register.Project.Status = "SOMETHING ELSE";                 // no series: the list stays
            Assert.Equal(0, SheetSync.ApplySeries(register, Settings));
            Assert.Equal("D1,D2", Revs(sheet));
        }

        [Fact]
        public void ARegisterFromBeforeSeriesIsSortedByRevisionCode()
        {
            var sheet = new SheetRecord { Revisions = { Rev("P1"), Rev("P2"), Rev("A"), Rev("D1") } };
            var register = new SheetRegister { Project = { Status = "DEVELOPMENT APPROVAL" }, Sheets = { sheet } };

            SheetSync.ApplySeries(register, Settings);

            Assert.Equal("D1", register.Project.ActiveSeries);
            Assert.Equal("A,D1", Revs(sheet));                          // no series of its own: stays
            Assert.Equal(new[] { "P1", "P2" }, sheet.OtherSeries["P1"].Select(r => r.Rev));
        }

        [Fact]
        public void PutAwayHistoriesAndTheSeriesAreStoredInTheDrawing()
        {
            var sheet = new SheetRecord { Revisions = { Rev("C1", "BUILDING APPROVAL") } };
            sheet.OtherSeries["D1"] = new List<RevisionEntry> { Rev("D1", "DA"), Rev("D2", "DA") };
            sheet.OtherSeries["P1"] = new List<RevisionEntry> { Rev("P1", "PRELIM") };

            SheetRecord back = SheetRecordCodec.SheetFromFields(SheetRecordCodec.ToFields(sheet));
            Assert.Equal("C1", Revs(back));
            Assert.Equal(new[] { "D1", "D2" }, back.OtherSeries["D1"].Select(r => r.Rev));
            Assert.Equal("PRELIM", Assert.Single(back.OtherSeries["P1"]).Description);
            Assert.Empty(back.Extra);

            var project = new ProjectInfo { Status = "BUILDING APPROVAL", ActiveSeries = "C1" };
            Assert.Equal("C1", SheetRecordCodec.ProjectFromFields(SheetRecordCodec.ToFields(project)).ActiveSeries);
        }

        [Fact]
        public void ACsvAtAnotherStatusPutsTheCurrentListAway()
        {
            var settings = Settings;
            var rows = SheetSync.Sync(Stored(("H1", "C10-01 SITE PLAN")), new[] { new LayoutInfo("H1", "C10-01 SITE PLAN", 1, null) }, settings);
            rows.Register.Project.Status = "DEVELOPMENT APPROVAL";
            rows.Register.Project.ActiveSeries = "D1";
            rows.Rows[0].Sheet.Revisions.Add(Rev("D1"));

            var csv = new List<CsvSheetRow>
            {
                new CsvSheetRow("", "C10-01 SITE PLAN", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["DRAWING_NO"] = "C10-01", ["DRAWING_TITLE_1"] = "SITE PLAN", ["DRAWING_STATUS"] = "TENDER",
                    ["ISSUE_0"] = "T1", ["DESCRIPTION_0"] = "ISSUED FOR TENDER", ["DATE_0"] = "02/02/2026",
                }),
            };
            SheetCsv.Apply(csv, rows.Register, rows.Rows, "x.dwg", settings);

            Assert.Equal("T1", rows.Register.Project.ActiveSeries);
            Assert.Equal("T1", Revs(rows.Rows[0].Sheet));
            Assert.Equal("D1", Assert.Single(rows.Rows[0].Sheet.OtherSeries["D1"]).Rev);
        }

        [Fact]
        public void SheetNumbersSortWithNumbersInOrder()
        {
            var numbers = new List<string> { "C10-01", "C2-01", "C00-02", "", "C00-01", "C10-00" };
            numbers.Sort(SheetNaming.CompareNumbers);
            Assert.Equal(new[] { "C00-01", "C00-02", "C2-01", "C10-00", "C10-01", "" }, numbers);
        }

        // ------------------------------------------------------------------ second title line

        [Fact]
        public void SecondTitleLineWorksLikeTheSpreadsheet()
        {
            var sheets = new List<SheetRecord>
            {
                Sheet("C10-00", "SITE PLAN"),
                Sheet("C10-01", "SITE PLAN"),
                Sheet("C10-02", "SITE PLAN"),
                Sheet("C23-01", "ROAD CROSS SECTIONS"),
                Sheet("C23-02", "ROAD CROSS SECTIONS"),
                Sheet("C23-03", "ROAD CROSS SECTIONS", included: false),
                Sheet("C30-01", "STORMWATER PLAN"),
            };
            sheets[6].Title2 = "STAGE 1";

            Dictionary<string, string> t2 = SheetNaming.Title2s(sheets, Settings);

            Assert.Equal("OVERALL", t2[sheets[0].Id]);
            Assert.Equal("SHEET 1 OF 2", t2[sheets[1].Id]); // the overall sheet doesn't count
            Assert.Equal("SHEET 2 OF 2", t2[sheets[2].Id]);
            Assert.Equal("SHEET 1 OF 2", t2[sheets[3].Id]);
            Assert.Equal("SHEET 2 OF 2", t2[sheets[4].Id]); // the excluded sheet doesn't count
            Assert.Equal("", t2[sheets[5].Id]);
            Assert.Equal("STAGE 1", t2[sheets[6].Id]);      // set by hand
        }

        [Fact]
        public void ATypoInTheSheetOfFormatFallsBackToTheDefault()
        {
            var sheets = new List<SheetRecord> { Sheet("C23-01", "ROAD CROSS SECTIONS"), Sheet("C23-02", "ROAD CROSS SECTIONS") };
            var settings = new SheetRegisterSettings { SheetOfFormat = "SHEET {0} OF {1" };
            Assert.Equal("SHEET 2 OF 2", SheetNaming.Title2s(sheets, settings)[sheets[1].Id]);
        }

        // ------------------------------------------------------------------ title block values

        [Fact]
        public void RevisionRowsComeFromTheBlocksTags()
        {
            var tags = new[] { "DRAWING_NO", "ISSUE_0", "ISSUE_1", "issue_4", "DESCRIPTION_4", "ISSUE_X" };
            Assert.Equal(5, TitleBlockFields.RevisionRows(tags, Settings.Tags));
            Assert.Equal(0, TitleBlockFields.RevisionRows(new[] { "DRAWING_NO" }, Settings.Tags));
            Assert.True(TitleBlockFields.IsRegisterTag("date_3", Settings.Tags));
            Assert.True(TitleBlockFields.IsRegisterTag("SHEET_REV", Settings.Tags));
            Assert.False(TitleBlockFields.IsRegisterTag("SCALE", Settings.Tags));
        }

        [Fact]
        public void TitleBlockShowsTheLatestRevisionsOldestFirst()
        {
            var project = new ProjectInfo { Client = "CLIENT CO", ProjectNo = "2026-X01", Status = "PRELIMINARY", Drawn = "A. B", Designed = "C. D" };
            var sheet = Sheet("C20-01", "LAYOUT PLAN");
            sheet.Drawn = "E. F";
            for (int i = 1; i <= 7; i++)
            {
                sheet.Revisions.Add(new RevisionEntry("P" + i, "ISSUE " + i, $"0{i}/01/2026"));
            }

            Dictionary<string, string> v = TitleBlockFields.Values(project, sheet, "SHEET 1 OF 2", 5, Settings.Tags);

            Assert.Equal("C20-01", v["DRAWING_NO"]);
            Assert.Equal("LAYOUT PLAN", v["DRAWING_TITLE_1"]);
            Assert.Equal("SHEET 1 OF 2", v["DRAWING_TITLE_2"]);
            Assert.Equal("CLIENT CO", v["CLIENT"]);
            Assert.Equal("PRELIMINARY", v["DRAWING_STATUS"]);
            Assert.Equal("E. F", v["DRAWN"]);        // the sheet's own
            Assert.Equal("C. D", v["DESIGNED"]);     // the project's
            Assert.Equal("P7", v["SHEET_REV"]);
            Assert.Equal("07/01/2026", v["SHEET_DATE"]);
            Assert.Equal("P3", v["ISSUE_0"]);        // P1, P2 have scrolled off
            Assert.Equal("P7", v["ISSUE_4"]);
            Assert.Equal("ISSUE 7", v["DESCRIPTION_4"]);

            sheet.Revisions.RemoveRange(2, 5);
            v = TitleBlockFields.Values(project, sheet, "", 5, Settings.Tags);
            Assert.Equal("P1", v["ISSUE_0"]);
            Assert.Equal("P2", v["ISSUE_1"]);
            Assert.Equal("", v["ISSUE_2"]);           // blank rows are cleared
            Assert.Equal("", v["DATE_4"]);
        }

        [Fact]
        public void DifferencesOnlyCountTagsTheBlockHas()
        {
            var expected = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["DRAWING_NO"] = "C1", ["SHEET_REV"] = "P2", ["CLIENT"] = "X" };
            var actual = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["DRAWING_NO"] = "C1 ", ["SHEET_REV"] = "P1", ["SCALE"] = "1:500" };
            TitleBlockDifference d = Assert.Single(TitleBlockFields.Differences(expected, actual));
            Assert.Equal("SHEET_REV", d.Tag);
            Assert.Equal("P1", d.InDrawing);
            Assert.Equal("P2", d.InRegister);
        }

        [Fact]
        public void ReadingATitleBlockGivesOverridesOnlyWhereItDiffersFromTheProjectAndStatusStaysTheProjects()
        {
            var project = new ProjectInfo { Drawn = "R. M", Status = "PRELIMINARY" };
            var attrs = new Dictionary<string, string>
            {
                ["drawing_no"] = "C10-01", ["DRAWING_TITLE_1"] = "SITE PLAN", ["DRAWING_TITLE_2"] = "",
                ["DRAWN"] = "R. M", ["DRAWING_STATUS"] = "FOR CONSTRUCTION",
                ["ISSUE_0"] = "P1", ["DESCRIPTION_0"] = "DRAFT", ["DATE_0"] = "01/01/2026",
                ["ISSUE_1"] = "", ["DESCRIPTION_1"] = "", ["DATE_1"] = "",
                ["ISSUE_2"] = "A", ["DESCRIPTION_2"] = "FOR CONSTRUCTION", ["DATE_2"] = "01/03/2026",
            };

            SheetRecord s = TitleBlockFields.ReadSheet(attrs, project, Settings.Tags, out string title2);

            Assert.Equal("C10-01", s.Number);
            Assert.Equal("SITE PLAN", s.Title);
            Assert.Equal("", title2);
            Assert.Null(s.Drawn);
            Assert.Null(s.Override(SheetField.Status));
            Assert.Equal("PRELIMINARY", s.Effective(SheetField.Status, project));
            Assert.Equal("PRELIMINARY", TitleBlockFields.Values(project, s, "", 3, Settings.Tags)["DRAWING_STATUS"]);
            Assert.Equal(new[] { "P1", "A" }, s.Revisions.Select(r => r.Rev));
        }

        [Fact]
        public void ReadingRevisionRowsBackKeepsHistoryTheTableCantShow()
        {
            var history = Enumerable.Range(1, 7).Select(i => new RevisionEntry("P" + i, "", "")).ToList();
            var rowsNow = new[] { "P3", "P4", "P5", "P6", "P7X" }.Select(r => new RevisionEntry(r, "", "")).ToList();
            List<RevisionEntry> merged = TitleBlockFields.MergeRevisionRows(history, rowsNow, 5);
            Assert.Equal(new[] { "P1", "P2", "P3", "P4", "P5", "P6", "P7X" }, merged.Select(r => r.Rev));
        }

        // ------------------------------------------------------------------ storage in the drawing

        [Fact]
        public void SheetsRoundTripThroughTheDrawingRecordFormat()
        {
            var sheet = new SheetRecord
            {
                LayoutHandle = "2A3F", LayoutName = "C10-01 SITE PLAN", Included = false, Number = "C10-01", Title = "SITE PLAN – ÉTAGE",
                Title2 = "", Drawn = "R. M", Revisions = { new RevisionEntry("P1", "DRAFT, \"FIRST\"", "01/01/2026"), new RevisionEntry("", "", "") },
            };
            sheet.Extra["future_key"] = "kept";

            List<KeyValuePair<string, string>> fields = SheetRecordCodec.ToFields(sheet);
            SheetRecord back = SheetRecordCodec.SheetFromFields(fields);

            Assert.Equal(sheet.Id, back.Id);
            Assert.Equal("2A3F", back.LayoutHandle);
            Assert.False(back.Included);
            Assert.Equal("SITE PLAN – ÉTAGE", back.Title);
            Assert.Equal("", back.Title2);   // set by hand to blank: not the same as worked out (null)
            Assert.Null(back.Designed);
            Assert.Equal("R. M", back.Drawn);
            RevisionEntry rev = Assert.Single(back.Revisions); // the blank one isn't stored
            Assert.Equal("DRAFT, \"FIRST\"", rev.Description);
            Assert.Equal("kept", back.Extra["future_key"]);
            Assert.DoesNotContain("rev.0.rev", back.Extra.Keys);
        }

        [Fact]
        public void AnOldPerSheetStatusIsDroppedNotCarried()
        {
            var fields = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("v", "1"),
                new KeyValuePair<string, string>("number", "C10-01"),
                new KeyValuePair<string, string>("status", "BUILDING APPROVAL"),
            };
            SheetRecord sheet = SheetRecordCodec.SheetFromFields(fields);
            Assert.Null(sheet.Override(SheetField.Status));
            Assert.DoesNotContain("status", sheet.Extra.Keys);
            Assert.DoesNotContain(SheetRecordCodec.ToFields(sheet), f => f.Key == "status");
        }

        [Fact]
        public void ProjectRoundTripsWithTheIndexPosition()
        {
            var project = new ProjectInfo { Client = "C", Address2 = "TOWN 7000", IndexLayoutHandle = "1F", IndexX = 315.5, IndexY = 412.125 };
            project.Extra["later"] = "x";
            ProjectInfo back = SheetRecordCodec.ProjectFromFields(SheetRecordCodec.ToFields(project));
            Assert.Equal("TOWN 7000", back.Address2);
            Assert.Equal("1F", back.IndexLayoutHandle);
            Assert.Equal(412.125, back.IndexY);
            Assert.Equal("x", back.Extra["later"]);
            Assert.Null(SheetRecordCodec.ProjectFromFields(SheetRecordCodec.ToFields(new ProjectInfo())).IndexX);
        }

        [Fact]
        public void LongTextIsSplitForOlderDxfAndJoinedBack()
        {
            string text = new string('a', 249) + "😀" + new string('b', 300);
            List<string> parts = SheetRecordCodec.Split(text);
            Assert.All(parts, p => Assert.True(p.Length <= 250));
            Assert.Equal(text, SheetRecordCodec.Join(parts));
            Assert.Equal(new[] { "" }, SheetRecordCodec.Split(""));
        }

        // ------------------------------------------------------------------ the layout link

        [Fact]
        public void ADrawingWithNoRegisterIsReadFromItsTitleBlocks()
        {
            var layouts = new List<LayoutInfo>
            {
                new LayoutInfo("A1", "C00-01 COVER SHEET", 1, TitleBlock("C00-01", "COVER SHEET", drawn: "R. M", revs: new[] { "P4" })),
                new LayoutInfo("A2", "C20-01 LAYOUT PLAN", 2, TitleBlock("C20-01", "LAYOUT PLAN", drawn: "R. M", revs: new[] { "P3", "P4" })),
                new LayoutInfo("A3", "C21-01 DETAILS", 3, TitleBlock("C21-01", "DETAILS", drawn: "J. K", revs: new[] { "P4" })),
                new LayoutInfo("A4", "Layout1", 4, null),
            };

            SyncResult r = SheetSync.Sync(new SheetRegister(), layouts, Settings);

            Assert.True(r.Changed);
            Assert.Equal(4, r.Added);
            Assert.Equal("CLIENT CO", r.Register.Project.Client);
            Assert.Equal("R. M", r.Register.Project.Drawn);          // what most sheets say
            Assert.Null(r.Rows[0].Sheet.Drawn);
            Assert.Equal("J. K", r.Rows[2].Sheet.Drawn);              // the odd one out is an override
            Assert.Equal(new[] { "P3", "P4" }, r.Rows[1].Sheet.Revisions.Select(x => x.Rev));
            Assert.True(r.Rows[0].Sheet.Included);
            Assert.False(r.Rows[3].Sheet.Included);                    // a plain new layout isn't a sheet yet
            Assert.Equal("A2", r.Rows[1].Sheet.LayoutHandle);
        }

        [Fact]
        public void SheetsFollowTabOrderAndRenamedTabs()
        {
            SheetRegister stored = Stored(("H1", "C00-01 COVER"), ("H2", "C10-01 SITE PLAN"));
            stored.Sheets[1].Revisions.Add(new RevisionEntry("P1", "DRAFT", "01/01/2026"));
            var layouts = new List<LayoutInfo>
            {
                new LayoutInfo("H2", "C11-01 PROPOSED SITE PLAN", 1, null), // renamed by hand and moved first
                new LayoutInfo("H1", "C00-01 COVER", 2, null),
            };

            SyncResult r = SheetSync.Sync(stored, layouts, Settings);

            Assert.Equal(new[] { "C11-01", "C00-01" }, r.Rows.Select(x => x.Sheet.Number));
            Assert.Equal("PROPOSED SITE PLAN", r.Rows[0].Sheet.Title);
            Assert.True(r.Rows[0].RenamedOutside);
            Assert.Equal("P1", r.Rows[0].Sheet.CurrentRev);           // history kept
            Assert.Equal(1, r.RenamedOutside);
            Assert.Equal("C11-01 PROPOSED SITE PLAN", r.Register.Sheets[0].LayoutName);
        }

        [Fact]
        public void RenamingATabToSomethingWithoutANumberKeepsTheSheetNumber()
        {
            SheetRegister stored = Stored(("H1", "C10-01 SITE PLAN"));
            SyncResult r = SheetSync.Sync(stored, new[] { new LayoutInfo("H1", "Working copy", 1, null) }, Settings);
            Assert.Equal("C10-01", r.Rows[0].Sheet.Number);
            Assert.Equal("SITE PLAN", r.Rows[0].Sheet.Title);
            Assert.False(r.Rows[0].RenamedOutside);
        }

        [Fact]
        public void ASheetWhoseLayoutWasDeletedIsNotCountedInSheetNOfM()
        {
            SheetRegister stored = Stored(("H1", "C20-01 GRADING PLAN"), ("H2", "C20-02 GRADING PLAN"));
            SyncResult r = SheetSync.Sync(stored, new[] { new LayoutInfo("H1", "C20-01 GRADING PLAN", 1, null) }, Settings);
            Assert.Equal("", SheetNaming.Title2s(r.Rows, Settings)[r.Rows[0].Sheet.Id]);
            Assert.Equal("SHEET 1 OF 2", SheetNaming.Title2s(r.Register.Sheets, Settings)[r.Rows[0].Sheet.Id]);
        }

        [Fact]
        public void ADeletedLayoutKeepsItsSheetUntilALayoutOfThatNameComesBack()
        {
            SheetRegister stored = Stored(("H1", "C00-01 COVER"), ("H2", "C10-01 SITE PLAN"));
            stored.Sheets[1].Revisions.Add(new RevisionEntry("P2", "", ""));

            SyncResult gone = SheetSync.Sync(stored, new[] { new LayoutInfo("H1", "C00-01 COVER", 1, null) }, Settings);
            Assert.Equal(1, gone.Missing);
            Assert.False(gone.Rows[1].HasLayout);
            Assert.Equal("P2", gone.Rows[1].Sheet.CurrentRev);
            Assert.DoesNotContain(SheetSync.IndexRows(gone.Rows, SheetNaming.Title2s(gone.Register.Sheets, Settings), Settings), i => i.Number == "C10-01");

            gone.Register.Stored = true;
            SyncResult back = SheetSync.Sync(gone.Register, new[]
            {
                new LayoutInfo("H1", "C00-01 COVER", 1, null),
                new LayoutInfo("H9", "c10-01 site plan", 2, null),
            }, Settings);
            Assert.Equal(1, back.Relinked);
            Assert.Equal(0, back.Added);
            Assert.Equal("H9", back.Rows[1].Sheet.LayoutHandle);
            Assert.Equal("P2", back.Rows[1].Sheet.CurrentRev);
        }

        [Fact]
        public void ACopiedLayoutStartsAsANewSheetFromItsTitleBlockAndIsFlaggedAsADuplicate()
        {
            SheetRegister stored = Stored(("H1", "C23-01 ROAD CROSS SECTIONS"));
            stored.Project.Client = "CLIENT CO";
            var layouts = new[]
            {
                new LayoutInfo("H1", "C23-01 ROAD CROSS SECTIONS", 1, TitleBlock("C23-01", "ROAD CROSS SECTIONS", revs: new[] { "P4" })),
                new LayoutInfo("H2", "C23-01 ROAD CROSS SECTIONS (2)", 2, TitleBlock("C23-01", "ROAD CROSS SECTIONS", title2: "SHEET 1 OF 2", revs: new[] { "P4" })),
            };

            SyncResult r = SheetSync.Sync(stored, layouts, Settings);

            Assert.Equal(1, r.Added);
            SheetRecord copy = r.Rows[1].Sheet;
            Assert.True(r.Rows[1].IsNew);
            Assert.Equal("ROAD CROSS SECTIONS (2)", copy.Title);
            Assert.Equal("P4", copy.CurrentRev);  // what its title block showed
            Assert.Null(copy.Title2);             // "SHEET 1 OF 2" is worked out, not copied
            Assert.Equal(2, SheetSync.DuplicateNumbers(r.Rows)["C23-01"]);
        }

        [Fact]
        public void TwoSheetsClaimingOneLayoutLeaveTheSecondUnlinked()
        {
            SheetRegister stored = Stored(("H1", "C00-01 COVER"), ("H1", "C00-01 COVER"));
            SyncResult r = SheetSync.Sync(stored, new[] { new LayoutInfo("H1", "C00-01 COVER", 1, null) }, Settings);
            Assert.Single(r.Rows, x => x.HasLayout);
        }

        [Fact]
        public void TheSheetIndexListsIncludedSheetsWithTheirSecondTitleLine()
        {
            SheetRegister stored = Stored(("H1", "C00-01 COVER SHEET"), ("H2", "C23-01 ROAD CROSS SECTIONS"), ("H3", "C23-02 ROAD CROSS SECTIONS"), ("H4", "SK01 SKETCH"));
            stored.Sheets[3].Included = false;
            stored.Sheets[1].Revisions.Add(new RevisionEntry("P4", "EDA DRAFT", "31/07/2026"));
            var layouts = stored.Sheets.Select((s, i) => new LayoutInfo(s.LayoutHandle, s.LayoutName, i, null)).ToList();
            SyncResult r = SheetSync.Sync(stored, layouts, Settings);

            List<SheetIndexRow> index = SheetSync.IndexRows(r.Rows, SheetNaming.Title2s(r.Register.Sheets, Settings), Settings);

            Assert.Equal(new[] { "C00-01", "C23-01", "C23-02" }, index.Select(i => i.Number));
            Assert.Equal("ROAD CROSS SECTIONS - SHEET 1 OF 2", index[1].Title);
            Assert.Equal("P4", index[1].Rev);
            Assert.Equal("31/07/2026", index[1].Date);
            Assert.Equal("COVER SHEET", index[0].Title);
        }

        // ------------------------------------------------------------------ CSV from the spreadsheet

        /// <summary>The layout of the office's "Title Block Register.csv" (names made up).</summary>
        private const string SpreadsheetCsv =
            "Drawing,Layout,,DRAWING_TITLE_1,DRAWING_TITLE_2,DRAWING_NO,CLIENT,PROJECT_NO,PROJECT_TITLE,ADDRESS_LINE_1,ADDRESS_LINE_2,DRAWING_STATUS,SHEET_REV,SHEET_DATE,,DESIGNED,DESIGN_CHECK,DRAWN,DRAW_CHECK,,ISSUE_0,DESCRIPTION_0,DATE_0,,ISSUE_1,DESCRIPTION_1,DATE_1,,ISSUE_2,DESCRIPTION_2,DATE_2,,ISSUE_3,DESCRIPTION_3,DATE_3,,ISSUE_4,DESCRIPTION_4,DATE_4,,,,,\r\n" +
            ",,,,,,,I,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,\r\n" +
            "Project File Name,Layout Names,,Drawing Title 1,Drawing Title 2,Sheet Number,Client,Project Number,Project Title,Street Name & Number,Suburb,Current Issue,Current Revision,Current Date,,Drawn By,Designed By,Drawing Check,Design Check,,Rev 0,Rev 0 Description,Rev 0 Date,,Rev 1 ,Rev 1 Description,Rev 1 Date,,Rev 2,Rev 2 Description,Rev 2 Date,,Rev 3,Rev 3 Description,Rev 3 Date,,Rev 4 ,Rev 4 Description,Rev 4 Date,,,,,\r\n" +
            ",,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,\r\n" +
            "2026-X01 CIV,C00-01 COVER SHEET,,COVER SHEET,,C00-01,CLIENT CO,2026-X01,NEW ROAD,1 MAIN ROAD,TOWN 7000,PRELIMINARY,P4,31/07/2026,,A. B,C. D,A. B,C. D,,P4,EDA DRAFT,31/07/2026,,,,,,,,,,,,,,,,,,,C00-01,COVER SHEET,P4,31/07/2026\r\n" +
            "2026-X01 CIV,C23-01 ROAD CROSS SECTIONS,,ROAD CROSS SECTIONS,SHEET 1 OF 2,C23-01,CLIENT CO,2026-X01,NEW ROAD,1 MAIN ROAD,TOWN 7000,PRELIMINARY,P4,31/07/2026,,A. B,C. D,A. B,C. D,,P3,\"DRAFT, FOR REVIEW\",01/07/2026,,P4,EDA DRAFT,31/07/2026,,,,,,,,,,,,,,,\r\n" +
            "2026-X01 CIV,C23-02 ROAD CROSS SECTIONS,,ROAD CROSS SECTIONS,SHEET 2 OF 2,C23-02,CLIENT CO,2026-X01,NEW ROAD,1 MAIN ROAD,TOWN 7000,PRELIMINARY,P4,31/07/2026,,A. B,C. D,E. F,C. D,,P4,EDA DRAFT,31/07/2026,,,,,,,,,,,,,,,,,,\r\n" +
            "2026-X01 CIV,C99-01 NOT IN DRAWING,,NOT IN DRAWING,,C99-01,CLIENT CO,2026-X01,NEW ROAD,1 MAIN ROAD,TOWN 7000,PRELIMINARY,P4,31/07/2026,,A. B,C. D,A. B,C. D,,P4,EDA DRAFT,31/07/2026\r\n" +
            "2026-X01 CIV,,,#VALUE!,,,CLIENT CO,2026-X01,NEW ROAD,1 MAIN ROAD,TOWN 7000,PRELIMINARY,P4,31/07/2026,,A. B,C. D,A. B,C. D,,P4,EDA DRAFT,31/07/2026\r\n" +
            ",,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,\r\n" +
            "Total Number of Drawings,12,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,\r\n";

        [Fact]
        public void TheSpreadsheetsCsvIsReadSkippingLabelAndEmptyRows()
        {
            List<CsvSheetRow> rows = SheetCsv.Read(SpreadsheetCsv, Settings);
            Assert.Equal(new[] { "C00-01 COVER SHEET", "C23-01 ROAD CROSS SECTIONS", "C23-02 ROAD CROSS SECTIONS", "C99-01 NOT IN DRAWING" }, rows.Select(r => r.Layout));
            Assert.Equal("DRAFT, FOR REVIEW", rows[1].Values["DESCRIPTION_0"]);
            Assert.Equal("2026-X01 CIV", rows[0].Drawing);
        }

        [Fact]
        public void ImportingTheCsvFillsTheRegister()
        {
            SheetRegister stored = Stored(("H1", "C00-01 COVER SHEET"), ("H2", "C23-01 ROAD CROSS SECTIONS"), ("H3", "C23-02 ROAD CROSS SECTIONS"));
            stored.Sheets[0].Included = false;
            SyncResult sync = SheetSync.Sync(stored, stored.Sheets.Select((s, i) => new LayoutInfo(s.LayoutHandle, s.LayoutName, i, null)).ToList(), Settings);

            CsvImportReport report = SheetCsv.Apply(SheetCsv.Read(SpreadsheetCsv, Settings), sync.Register, sync.Rows, @"C:\Jobs\2026-X01 CIV.dwg", Settings);

            Assert.Equal(3, report.Updated);
            Assert.Equal(new[] { "C99-01 NOT IN DRAWING" }, report.NotFound);
            ProjectInfo p = sync.Register.Project;
            Assert.Equal("CLIENT CO", p.Client);
            Assert.Equal("TOWN 7000", p.Address2);
            Assert.Equal("A. B", p.Drawn);
            SheetRecord c2301 = sync.Rows[1].Sheet;
            Assert.Equal(new[] { "P3", "P4" }, c2301.Revisions.Select(x => x.Rev));
            Assert.Null(c2301.Title2);                    // SHEET 1 OF 2 is worked out
            Assert.Equal("E. F", sync.Rows[2].Sheet.Drawn); // differs from the project: an override
            Assert.True(sync.Rows[0].Sheet.Included);
        }

        [Fact]
        public void ExportedCsvReadsBackAndSuitsTheOldLisp()
        {
            SheetRegister stored = Stored(("H1", "C00-01 COVER SHEET"), ("H2", "C23-01 ROAD, CROSS SECTIONS"), ("H3", "SK01 SKETCH"));
            stored.Project.Client = "CLIENT CO";
            stored.Sheets[1].Revisions.Add(new RevisionEntry("P4", "EDA DRAFT", "31/07/2026"));
            stored.Sheets[2].Included = false;
            SyncResult sync = SheetSync.Sync(stored, stored.Sheets.Select((s, i) => new LayoutInfo(s.LayoutHandle, s.LayoutName, i, null)).ToList(), Settings);

            string csv = SheetCsv.Write(@"C:\Jobs\2026-X01 CIV.dwg", sync.Register, sync.Rows, Settings, 5);
            List<List<string>> table = SheetCsv.ParseCsv(csv);

            Assert.Equal(new[] { "Drawing", "Layout", "DRAWING_TITLE_1" }, table[0].Take(3)); // tags from column 3, as the LISP reads them
            Assert.Equal(3, table.Count);                                                  // header + 2 included sheets
            Assert.Equal("2026-X01 CIV", table[1][0]);
            Assert.Equal("C23-01 ROAD, CROSS SECTIONS", table[2][1]);

            List<CsvSheetRow> back = SheetCsv.Read(csv, Settings);
            Assert.Equal("P4", back[1].Values["ISSUE_0"]);
            Assert.Equal("CLIENT CO", back[0].Values["CLIENT"]);
        }

        [Fact]
        public void ACsvWithoutTheNumberTagIsRefused()
        {
            Assert.Throws<InvalidDataException>(() => SheetCsv.Read("a,b,c\r\n1,2,3\r\n", Settings));
        }

        // ------------------------------------------------------------------ office settings file

        [Fact]
        public void TheShippedSettingsFileLoadsAndMatchesTheDefaults()
        {
            SheetRegisterSettings s = SheetRegisterSettings.Load("sheet-register.json");
            var d = new SheetRegisterSettings();
            Assert.Equal(d.Tags.Number, s.Tags.Number);
            Assert.Equal(d.Tags.RevDate, s.Tags.RevDate);
            Assert.Equal(d.SheetNumberPattern, s.SheetNumberPattern);
            Assert.Equal(d.SheetIndex.RowBlock, s.SheetIndex.RowBlock);
            Assert.Equal(d.SheetIndex.ColumnWidths, s.SheetIndex.ColumnWidths);
            Assert.Equal(d.FirstRevisions, s.FirstRevisions);
            Assert.Equal(d.RevisionSeries, s.RevisionSeries);
            Assert.Equal(d.Statuses, s.Statuses);
            Assert.Equal(6.6667, s.SheetIndex.RowHeight, 3);
        }

        // ------------------------------------------------------------------ helpers

        private static SheetRecord Sheet(string number, string title, bool included = true) =>
            new SheetRecord { Number = number, Title = title, Included = included, LayoutName = number + " " + title };

        private static SheetRegister Stored(params (string Handle, string Name)[] layouts)
        {
            var register = new SheetRegister { Stored = true };
            foreach ((string handle, string name) in layouts)
            {
                SheetNaming.ParseLayoutName(name, null, out string number, out string title);
                register.Sheets.Add(new SheetRecord { LayoutHandle = handle, LayoutName = name, Number = number, Title = title });
            }

            return register;
        }

        private static Dictionary<string, string> TitleBlock(string number, string title, string drawn = "A. B", string title2 = "", string[]? revs = null)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["DRAWING_NO"] = number, ["DRAWING_TITLE_1"] = title, ["DRAWING_TITLE_2"] = title2,
                ["CLIENT"] = "CLIENT CO", ["PROJECT_NO"] = "2026-X01", ["DRAWN"] = drawn, ["DRAWING_STATUS"] = "PRELIMINARY",
            };
            for (int i = 0; i < 5; i++)
            {
                d["ISSUE_" + i] = revs != null && i < revs.Length ? revs[i] : "";
                d["DESCRIPTION_" + i] = revs != null && i < revs.Length ? "DESC" : "";
                d["DATE_" + i] = revs != null && i < revs.Length ? "01/01/2026" : "";
            }

            return d;
        }
    }
}
