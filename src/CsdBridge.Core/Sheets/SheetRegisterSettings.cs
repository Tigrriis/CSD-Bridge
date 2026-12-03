using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using CsdBridge.Core.Civil;

namespace CsdBridge.Core.Sheets
{
    /// <summary>The attribute tags on the office title block, one per register field.</summary>
    public sealed class TitleBlockTags
    {
        [JsonPropertyName("title_1")] public string Title1 { get; set; } = "DRAWING_TITLE_1";
        [JsonPropertyName("title_2")] public string Title2 { get; set; } = "DRAWING_TITLE_2";
        [JsonPropertyName("number")] public string Number { get; set; } = "DRAWING_NO";
        [JsonPropertyName("client")] public string Client { get; set; } = "CLIENT";
        [JsonPropertyName("project_no")] public string ProjectNo { get; set; } = "PROJECT_NO";
        [JsonPropertyName("project_title")] public string ProjectTitle { get; set; } = "PROJECT_TITLE";
        [JsonPropertyName("address_1")] public string Address1 { get; set; } = "ADDRESS_LINE_1";
        [JsonPropertyName("address_2")] public string Address2 { get; set; } = "ADDRESS_LINE_2";
        [JsonPropertyName("status")] public string Status { get; set; } = "DRAWING_STATUS";
        [JsonPropertyName("current_rev")] public string CurrentRev { get; set; } = "SHEET_REV";
        [JsonPropertyName("current_date")] public string CurrentDate { get; set; } = "SHEET_DATE";
        [JsonPropertyName("designed")] public string Designed { get; set; } = "DESIGNED";
        [JsonPropertyName("design_check")] public string DesignCheck { get; set; } = "DESIGN_CHECK";
        [JsonPropertyName("drawn")] public string Drawn { get; set; } = "DRAWN";
        [JsonPropertyName("draw_check")] public string DrawCheck { get; set; } = "DRAW_CHECK";

        /// <summary>Revision table rows; {n} is the row, from 0. The block's highest {n} sets how many rows it has.</summary>
        [JsonPropertyName("rev")] public string Rev { get; set; } = "ISSUE_{n}";
        [JsonPropertyName("rev_description")] public string RevDescription { get; set; } = "DESCRIPTION_{n}";
        [JsonPropertyName("rev_date")] public string RevDate { get; set; } = "DATE_{n}";

        public string Field(SheetField field)
        {
            switch (field)
            {
                case SheetField.Status: return Status;
                case SheetField.Designed: return Designed;
                case SheetField.DesignCheck: return DesignCheck;
                case SheetField.Drawn: return Drawn;
                default: return DrawCheck;
            }
        }

        /// <summary>Every fixed tag (not the revision rows), upper case.</summary>
        public IEnumerable<string> FixedTags() => new[]
        {
            Title1, Title2, Number, Client, ProjectNo, ProjectTitle, Address1, Address2, Status,
            CurrentRev, CurrentDate, Designed, DesignCheck, Drawn, DrawCheck,
        }.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim().ToUpperInvariant());
    }

    /// <summary>The drawing list placed on the cover sheet: one block insert per sheet below a static header.</summary>
    public sealed class SheetIndexSettings
    {
        /// <summary>The row block. Made the first time it's needed; restyle it with BEDIT afterwards.</summary>
        [JsonPropertyName("row_block")] public string RowBlock { get; set; } = "ARETE-SHEETINDEX-ROW";
        [JsonPropertyName("layer")] public string Layer { get; set; } = "AE GEN TBL - TITLE BLOCK";

        /// <summary>Default top-left of the static header, in paper mm (the cover sheet's own point is kept in the drawing).</summary>
        [JsonPropertyName("x")] public double X { get; set; } = 315.5;
        [JsonPropertyName("y")] public double Y { get; set; } = 412.0;

        /// <summary>Height of the static header already drawn on the cover sheet; rows start this far below the point.</summary>
        [JsonPropertyName("header_height")] public double HeaderHeight { get; set; } = 17.0;
        [JsonPropertyName("row_height")] public double RowHeight { get; set; } = 20.0 / 3.0;
        [JsonPropertyName("text_height")] public double TextHeight { get; set; } = 3.5;

        /// <summary>Column widths for drawing no., title, revision and date, used only when the block is made.</summary>
        [JsonPropertyName("column_widths")] public List<double> ColumnWidths { get; set; } = new List<double> { 50, 110, 20, 30 };

        /// <summary>When a sheet has a second title line, the index shows "TITLE{separator}TITLE 2".</summary>
        [JsonPropertyName("title_separator")] public string TitleSeparator { get; set; } = " - ";
    }

    /// <summary>
    /// The office's sheet register settings (sheet-register.json): title block tags, revision
    /// codes and descriptions, how sheet numbers are read from layout names, and the sheet index.
    /// </summary>
    public sealed class SheetRegisterSettings
    {
        [JsonPropertyName("tags")] public TitleBlockTags Tags { get; set; } = new TitleBlockTags();

        [JsonPropertyName("sheet_index")] public SheetIndexSettings SheetIndex { get; set; } = new SheetIndexSettings();

        /// <summary>
        /// The sheet number at the start of a layout name ("C20-01 LAYOUT PLAN" is sheet C20-01,
        /// titled LAYOUT PLAN). A regular expression for the whole first word.
        /// </summary>
        [JsonPropertyName("sheet_number_pattern")] public string SheetNumberPattern { get; set; } = SheetNaming.DefaultNumberPattern;

        /// <summary>Keep layout tabs named "number title" when either is changed in the register.</summary>
        [JsonPropertyName("rename_layouts")] public bool RenameLayouts { get; set; } = true;

        [JsonPropertyName("date_format")] public string DateFormat { get; set; } = "dd/MM/yyyy";

        /// <summary>Second title line of a sheet whose number ends in overall_suffix (C10-00). Empty: no automatic text.</summary>
        [JsonPropertyName("overall_text")] public string OverallText { get; set; } = "OVERALL";
        [JsonPropertyName("overall_suffix")] public string OverallSuffix { get; set; } = "00";

        /// <summary>Second title line when several sheets share a title; {0} is this sheet, {1} how many. Empty: none.</summary>
        [JsonPropertyName("sheet_of_format")] public string SheetOfFormat { get; set; } = "SHEET {0} OF {1}";

        /// <summary>Offered in the Status lists.</summary>
        [JsonPropertyName("statuses")] public List<string> Statuses { get; set; } = new List<string>
        {
            "PRELIMINARY", "DEVELOPMENT APPROVAL", "BUILDING APPROVAL", "TENDER", "FOR CONSTRUCTION",
        };

        /// <summary>Offered when issuing a revision.</summary>
        [JsonPropertyName("revision_descriptions")] public List<string> RevisionDescriptions { get; set; } = new List<string>
        {
            "EDA DRAFT", "ISSUED FOR INFORMATION", "ISSUED FOR APPROVAL", "DEVELOPMENT APPROVAL", "BUILDING APPROVAL",
            "ISSUED FOR TENDER", "ISSUED FOR CONSTRUCTION", "AS CONSTRUCTED",
        };

        /// <summary>
        /// First revision of each series: offered when issuing the same revision on many sheets
        /// (D1 for the development approval issue, say). The first is a new sheet's first revision
        /// when its status has no series in <see cref="RevisionSeries"/>.
        /// </summary>
        [JsonPropertyName("first_revisions")] public List<string> FirstRevisions { get; set; } = new List<string> { "P1", "D1", "T1", "C1" };

        /// <summary>
        /// Status → the first revision of the series issues at that status use. Issuing a sheet
        /// at TENDER suggests T1, then T2, T3 (or the next after its latest T revision); a
        /// status not listed keeps counting on from the sheet's current revision. Empty: always
        /// count on from the current revision.
        /// </summary>
        [JsonPropertyName("revision_series")] public Dictionary<string, string> RevisionSeries { get; set; } = new Dictionary<string, string>
        {
            ["PRELIMINARY"] = "P1",
            ["DEVELOPMENT APPROVAL"] = "D1",
            ["BUILDING APPROVAL"] = "C1",
            ["TENDER"] = "T1",
            ["FOR CONSTRUCTION"] = "C1",
        };

        /// <summary>The first revision of the series for this status (case ignored), or null if it has none.</summary>
        public string? SeriesFor(string? status)
        {
            string key = (status ?? "").Trim();
            if (key.Length == 0 || RevisionSeries == null)
            {
                return null;
            }

            foreach (KeyValuePair<string, string> pair in RevisionSeries)
            {
                if (string.Equals(pair.Key?.Trim(), key, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(pair.Value))
                {
                    return pair.Value.Trim();
                }
            }

            return null;
        }

        public static SheetRegisterSettings Load(string path) =>
            JsonSerializer.Deserialize<SheetRegisterSettings>(File.ReadAllText(path), RoadConventions.JsonOptions)
            ?? throw new InvalidDataException($"{path} is empty.");

        public static SheetRegisterSettings Parse(string json) =>
            JsonSerializer.Deserialize<SheetRegisterSettings>(json, RoadConventions.JsonOptions) ?? new SheetRegisterSettings();
    }
}
