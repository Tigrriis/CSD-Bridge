using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace CsdBridge.Core.Sheets
{
    /// <summary>One attribute on a title block whose text isn't what the register says.</summary>
    public sealed class TitleBlockDifference
    {
        public TitleBlockDifference(string tag, string inDrawing, string inRegister)
        {
            Tag = tag;
            InDrawing = inDrawing;
            InRegister = inRegister;
        }

        public string Tag { get; }
        public string InDrawing { get; }
        public string InRegister { get; }

        public override string ToString() => $"{Tag}: \"{InDrawing}\" on the sheet, \"{InRegister}\" in the register";
    }

    /// <summary>
    /// Between the register and title block attributes: the text each tag gets, how many
    /// revision rows a block has, and reading a title block back into a sheet (for drawings
    /// set up by the old spreadsheet and LISP, and for attributes edited by hand).
    /// </summary>
    public static class TitleBlockFields
    {
        /// <summary>
        /// Rows in the block's revision table: one more than the highest {n} of the rev tag
        /// among <paramref name="tags"/> (ISSUE_0..ISSUE_4 → 5). 0 when there are none.
        /// </summary>
        public static int RevisionRows(IEnumerable<string> tags, TitleBlockTags names)
        {
            Regex? rev = RowPattern(names.Rev);
            if (rev == null)
            {
                return 0;
            }

            int rows = 0;
            foreach (string tag in tags)
            {
                Match m = rev.Match(tag.Trim());
                if (m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int n))
                {
                    rows = Math.Max(rows, n + 1);
                }
            }

            return rows;
        }

        /// <summary>Is this tag one the register fills in?</summary>
        public static bool IsRegisterTag(string tag, TitleBlockTags names)
        {
            string t = tag.Trim().ToUpperInvariant();
            if (names.FixedTags().Contains(t))
            {
                return true;
            }

            return new[] { names.Rev, names.RevDescription, names.RevDate }
                .Select(RowPattern)
                .Any(p => p != null && p.IsMatch(t));
        }

        /// <summary>
        /// Every tag's text for a sheet, upper-case tags. The revision table shows the latest
        /// <paramref name="rows"/> revisions, oldest at row 0; rows past the history are blank.
        /// </summary>
        public static Dictionary<string, string> Values(ProjectInfo project, SheetRecord sheet, string title2, int rows, TitleBlockTags names)
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            void Put(string tag, string? value)
            {
                if (!string.IsNullOrWhiteSpace(tag))
                {
                    values[tag.Trim().ToUpperInvariant()] = value ?? "";
                }
            }

            Put(names.Title1, sheet.Title);
            Put(names.Title2, title2);
            Put(names.Number, sheet.Number);
            Put(names.Client, project.Client);
            Put(names.ProjectNo, project.ProjectNo);
            Put(names.ProjectTitle, project.ProjectTitle);
            Put(names.Address1, project.Address1);
            Put(names.Address2, project.Address2);
            Put(names.Status, project.Status); // the same on every sheet
            foreach (SheetField field in Fields)
            {
                Put(names.Field(field), sheet.Effective(field, project));
            }

            Put(names.CurrentRev, sheet.CurrentRev);
            Put(names.CurrentDate, sheet.CurrentDate);

            List<RevisionEntry> history = sheet.Revisions.Where(r => !r.IsBlank).ToList();
            List<RevisionEntry> shown = history.Skip(Math.Max(0, history.Count - rows)).ToList();
            for (int n = 0; n < rows; n++)
            {
                RevisionEntry? entry = n < shown.Count ? shown[n] : null;
                Put(RowTag(names.Rev, n), entry?.Rev);
                Put(RowTag(names.RevDescription, n), entry?.Description);
                Put(RowTag(names.RevDate, n), entry?.Date);
            }

            return values;
        }

        /// <summary>
        /// The attributes a title block has whose text differs from <paramref name="expected"/>.
        /// Tags the block doesn't have are ignored; spaces at the ends don't count.
        /// </summary>
        public static List<TitleBlockDifference> Differences(IDictionary<string, string> expected, IDictionary<string, string> actual)
        {
            var result = new List<TitleBlockDifference>();
            foreach (KeyValuePair<string, string> a in actual)
            {
                if (expected.TryGetValue(a.Key, out string? want) && !string.Equals((a.Value ?? "").Trim(), (want ?? "").Trim(), StringComparison.Ordinal))
                {
                    result.Add(new TitleBlockDifference(a.Key, a.Value ?? "", want ?? ""));
                }
            }

            return result.OrderBy(d => d.Tag, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>
        /// A sheet read from title block attributes (tags in any case): number, titles, people
        /// and the revision rows that have something in them. People are overrides only where
        /// they differ from <paramref name="project"/>; status is the project's, so it isn't read. A second title line
        /// is kept only when it isn't what would be worked out anyway (caller decides; here it is
        /// returned in <paramref name="title2"/>).
        /// </summary>
        public static SheetRecord ReadSheet(IDictionary<string, string> attributes, ProjectInfo project, TitleBlockTags names, out string title2)
        {
            var attrs = new Dictionary<string, string>(attributes, StringComparer.OrdinalIgnoreCase);
            string Get(string tag) => !string.IsNullOrWhiteSpace(tag) && attrs.TryGetValue(tag.Trim(), out string? v) ? (v ?? "").Trim() : "";
            bool Has(string tag) => !string.IsNullOrWhiteSpace(tag) && attrs.ContainsKey(tag.Trim());

            var sheet = new SheetRecord
            {
                Number = Get(names.Number),
                Title = Get(names.Title1),
            };
            title2 = Get(names.Title2);

            foreach (SheetField field in Fields)
            {
                string tag = names.Field(field);
                if (Has(tag))
                {
                    string value = Get(tag);
                    if (!string.Equals(value, SheetRecord.ProjectValue(field, project), StringComparison.Ordinal))
                    {
                        sheet.SetOverride(field, value);
                    }
                }
            }

            sheet.Revisions = ReadRevisions(attrs, names);

            // A block with no revision table but a current revision: keep that as the history.
            if (sheet.Revisions.Count == 0 && Get(names.CurrentRev).Length > 0)
            {
                sheet.Revisions.Add(new RevisionEntry(Get(names.CurrentRev), "", Get(names.CurrentDate)));
            }

            return sheet;
        }

        /// <summary>The filled-in revision rows, in row order.</summary>
        public static List<RevisionEntry> ReadRevisions(IDictionary<string, string> attributes, TitleBlockTags names)
        {
            var attrs = new Dictionary<string, string>(attributes, StringComparer.OrdinalIgnoreCase);
            string Get(string tag) => attrs.TryGetValue(tag, out string? v) ? (v ?? "").Trim() : "";

            var list = new List<RevisionEntry>();
            int rows = RevisionRows(attrs.Keys, names);
            for (int n = 0; n < rows; n++)
            {
                var entry = new RevisionEntry(Get(RowTag(names.Rev, n)), Get(RowTag(names.RevDescription, n)), Get(RowTag(names.RevDate, n)));
                if (!entry.IsBlank)
                {
                    list.Add(entry);
                }
            }

            return list;
        }

        /// <summary>Project values read from a title block (blank tags give blank values).</summary>
        public static ProjectInfo ReadProject(IDictionary<string, string> attributes, TitleBlockTags names)
        {
            var attrs = new Dictionary<string, string>(attributes, StringComparer.OrdinalIgnoreCase);
            string Get(string tag) => !string.IsNullOrWhiteSpace(tag) && attrs.TryGetValue(tag.Trim(), out string? v) ? (v ?? "").Trim() : "";
            return new ProjectInfo
            {
                Client = Get(names.Client),
                ProjectNo = Get(names.ProjectNo),
                ProjectTitle = Get(names.ProjectTitle),
                Address1 = Get(names.Address1),
                Address2 = Get(names.Address2),
                Status = Get(names.Status),
                Designed = Get(names.Designed),
                DesignCheck = Get(names.DesignCheck),
                Drawn = Get(names.Drawn),
                DrawCheck = Get(names.DrawCheck),
            };
        }

        /// <summary>
        /// Revisions after reading a title block's table back: the history older than the table
        /// can show is kept, the rest is what the table now says.
        /// </summary>
        public static List<RevisionEntry> MergeRevisionRows(IList<RevisionEntry> history, IList<RevisionEntry> rowsNow, int rows)
        {
            List<RevisionEntry> filled = history.Where(r => !r.IsBlank).ToList();
            int hidden = Math.Max(0, filled.Count - rows);
            return filled.Take(hidden).Select(r => r.Clone()).Concat(rowsNow.Select(r => r.Clone())).ToList();
        }

        /// <summary>The fields a sheet can set for itself (status is the project's alone).</summary>
        public static readonly SheetField[] Fields =
        {
            SheetField.Designed, SheetField.DesignCheck, SheetField.Drawn, SheetField.DrawCheck,
        };

        public static string RowTag(string pattern, int n) =>
            (pattern ?? "").Replace("{n}", n.ToString(CultureInfo.InvariantCulture)).Trim().ToUpperInvariant();

        private static Regex? RowPattern(string pattern)
        {
            if (string.IsNullOrWhiteSpace(pattern) || pattern.IndexOf("{n}", StringComparison.Ordinal) < 0)
            {
                return null;
            }

            string[] parts = pattern.Trim().Split(new[] { "{n}" }, StringSplitOptions.None);
            return new Regex("^" + Regex.Escape(parts[0]) + @"(\d+)" + Regex.Escape(parts.Length > 1 ? parts[1] : "") + "$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }
    }
}
