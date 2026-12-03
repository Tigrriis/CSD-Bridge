using System;
using System.Collections.Generic;
using System.Linq;

namespace CsdBridge.Core.Sheets
{
    /// <summary>One line of a sheet's revision history: "P4  EDA DRAFT  31/07/2026".</summary>
    public sealed class RevisionEntry
    {
        public RevisionEntry()
        {
        }

        public RevisionEntry(string rev, string description, string date)
        {
            Rev = rev ?? "";
            Description = description ?? "";
            Date = date ?? "";
        }

        public string Rev { get; set; } = "";

        public string Description { get; set; } = "";

        /// <summary>As shown on the title block (e.g. 31/07/2026). Kept as text so it never changes with the PC's locale.</summary>
        public string Date { get; set; } = "";

        public bool IsBlank => Rev.Trim().Length == 0 && Description.Trim().Length == 0 && Date.Trim().Length == 0;

        public RevisionEntry Clone() => new RevisionEntry(Rev, Description, Date);

        public override string ToString() => $"{Rev} {Description} {Date}".Trim();
    }

    /// <summary>
    /// What is the same on every sheet of the drawing: client, project, address, and the
    /// defaults for status and the designed / drawn / checked names (a sheet can override those).
    /// </summary>
    public sealed class ProjectInfo
    {
        public string Client { get; set; } = "";
        public string ProjectNo { get; set; } = "";
        public string ProjectTitle { get; set; } = "";
        public string Address1 { get; set; } = "";
        public string Address2 { get; set; } = "";
        public string Status { get; set; } = "";
        public string Designed { get; set; } = "";
        public string DesignCheck { get; set; } = "";
        public string Drawn { get; set; } = "";
        public string DrawCheck { get; set; } = "";

        /// <summary>The layout the sheet index (drawing list) is drawn on, by handle. Empty: none placed.</summary>
        public string IndexLayoutHandle { get; set; } = "";

        /// <summary>
        /// The revision series the sheets' <see cref="SheetRecord.Revisions"/> are, by its first
        /// revision ("D1"); the other series' histories are put away in
        /// <see cref="SheetRecord.OtherSeries"/>. Empty: not sorted into series yet.
        /// </summary>
        public string ActiveSeries { get; set; } = "";

        /// <summary>Top-left of the sheet index's static header, in paper units. Null: the office default.</summary>
        public double? IndexX { get; set; }
        public double? IndexY { get; set; }

        /// <summary>Values written by a newer version of the add-in, kept so saving doesn't lose them.</summary>
        public Dictionary<string, string> Extra { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);

        public ProjectInfo Clone()
        {
            var copy = (ProjectInfo)MemberwiseClone();
            copy.Extra = new Dictionary<string, string>(Extra, StringComparer.Ordinal);
            return copy;
        }
    }

    /// <summary>
    /// The status and people fields. Status is the project's alone (every sheet shows it, and it
    /// picks the revision series); the people can be set per sheet.
    /// </summary>
    public enum SheetField
    {
        Status,
        Designed,
        DesignCheck,
        Drawn,
        DrawCheck,
    }

    /// <summary>
    /// One sheet (one paper space layout) in the register. Linked to its layout by the layout's
    /// handle, which survives renaming and reordering tabs.
    /// </summary>
    public sealed class SheetRecord
    {
        /// <summary>Stable key of the record in the drawing; never shown.</summary>
        public string Id { get; set; } = NewId();

        /// <summary>Handle of the layout this sheet is. Empty or stale when the layout was deleted.</summary>
        public string LayoutHandle { get; set; } = "";

        /// <summary>The layout's name when the register last saw it, so a tab renamed by hand is noticed.</summary>
        public string LayoutName { get; set; } = "";

        /// <summary>Listed in the sheet index and exported. Off for layouts that aren't issued (sketches, working sheets).</summary>
        public bool Included { get; set; } = true;

        public string Number { get; set; } = "";
        public string Title { get; set; } = "";

        /// <summary>Second title line when set by hand. Null: worked out ("SHEET 1 OF 2", "OVERALL" or blank).</summary>
        public string? Title2 { get; set; }

        /// <summary>Null: the project's value. (Status has no per-sheet value: it is the project's.)</summary>
        public string? Designed { get; set; }
        public string? DesignCheck { get; set; }
        public string? Drawn { get; set; }
        public string? DrawCheck { get; set; }

        /// <summary>
        /// The revisions of the project's current series, oldest first; the last one is the
        /// sheet's current revision. These are what the title block and sheet index show.
        /// </summary>
        public List<RevisionEntry> Revisions { get; set; } = new List<RevisionEntry>();

        /// <summary>
        /// The other series' histories, by the series' first revision ("P1", "D1"), put away while
        /// the project is at a status of another series and brought back when it returns.
        /// </summary>
        public Dictionary<string, List<RevisionEntry>> OtherSeries { get; set; } = new Dictionary<string, List<RevisionEntry>>(StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, string> Extra { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);

        public RevisionEntry? Current => Revisions.LastOrDefault(r => !r.IsBlank);

        public string CurrentRev => Current?.Rev ?? "";

        public string CurrentDate => Current?.Date ?? "";

        public string? Override(SheetField field)
        {
            switch (field)
            {
                case SheetField.Status: return null; // always the project's
                case SheetField.Designed: return Designed;
                case SheetField.DesignCheck: return DesignCheck;
                case SheetField.Drawn: return Drawn;
                default: return DrawCheck;
            }
        }

        public void SetOverride(SheetField field, string? value)
        {
            switch (field)
            {
                case SheetField.Status: break; // always the project's
                case SheetField.Designed: Designed = value; break;
                case SheetField.DesignCheck: DesignCheck = value; break;
                case SheetField.Drawn: Drawn = value; break;
                default: DrawCheck = value; break;
            }
        }

        /// <summary>The value used on the title block: this sheet's own, else the project's.</summary>
        public string Effective(SheetField field, ProjectInfo project) => Override(field) ?? ProjectValue(field, project);

        public static string ProjectValue(SheetField field, ProjectInfo project)
        {
            switch (field)
            {
                case SheetField.Status: return project.Status;
                case SheetField.Designed: return project.Designed;
                case SheetField.DesignCheck: return project.DesignCheck;
                case SheetField.Drawn: return project.Drawn;
                default: return project.DrawCheck;
            }
        }

        public static void SetProjectValue(SheetField field, ProjectInfo project, string value)
        {
            switch (field)
            {
                case SheetField.Status: project.Status = value; break;
                case SheetField.Designed: project.Designed = value; break;
                case SheetField.DesignCheck: project.DesignCheck = value; break;
                case SheetField.Drawn: project.Drawn = value; break;
                default: project.DrawCheck = value; break;
            }
        }

        public SheetRecord Clone()
        {
            var copy = (SheetRecord)MemberwiseClone();
            copy.Revisions = Revisions.Select(r => r.Clone()).ToList();
            copy.OtherSeries = OtherSeries.ToDictionary(kv => kv.Key, kv => kv.Value.Select(r => r.Clone()).ToList(), StringComparer.OrdinalIgnoreCase);
            copy.Extra = new Dictionary<string, string>(Extra, StringComparer.Ordinal);
            return copy;
        }

        public static string NewId() => Guid.NewGuid().ToString("N").Substring(0, 16).ToUpperInvariant();

        public override string ToString() => $"{Number} {Title}".Trim();
    }

    /// <summary>Everything the register keeps in a drawing.</summary>
    public sealed class SheetRegister
    {
        public ProjectInfo Project { get; set; } = new ProjectInfo();

        /// <summary>In tab order; sheets whose layout is gone come last.</summary>
        public List<SheetRecord> Sheets { get; set; } = new List<SheetRecord>();

        /// <summary>False when the drawing had no register yet (it was made from the title blocks just now).</summary>
        public bool Stored { get; set; }

        public SheetRegister Clone() => new SheetRegister
        {
            Project = Project.Clone(),
            Sheets = Sheets.Select(s => s.Clone()).ToList(),
            Stored = Stored,
        };
    }
}
