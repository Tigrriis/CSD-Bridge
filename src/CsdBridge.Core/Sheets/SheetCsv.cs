using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace CsdBridge.Core.Sheets
{
    /// <summary>One sheet's row in a title block register CSV.</summary>
    public sealed class CsvSheetRow
    {
        public CsvSheetRow(string drawing, string layout, Dictionary<string, string> values)
        {
            Drawing = drawing;
            Layout = layout;
            Values = values;
        }

        public string Drawing { get; }
        public string Layout { get; }

        /// <summary>Tag → text, as the title block attributes would get it.</summary>
        public Dictionary<string, string> Values { get; }
    }

    public sealed class CsvImportReport
    {
        public int Updated { get; set; }
        public List<string> NotFound { get; } = new List<string>();
        public bool ProjectUpdated { get; set; }

        /// <summary>The CSV listed other drawings too; only this drawing's rows were used.</summary>
        public bool FilteredByDrawing { get; set; }

        public string Describe()
        {
            var sb = new StringBuilder();
            sb.Append(Updated).Append(Updated == 1 ? " sheet" : " sheets").Append(" updated from the CSV");
            if (ProjectUpdated)
            {
                sb.Append(", and the project details");
            }

            sb.Append('.');
            if (NotFound.Count > 0)
            {
                sb.Append(' ').Append(NotFound.Count).Append(" row(s) matched no layout: ")
                  .Append(string.Join(", ", NotFound.Take(8))).Append(NotFound.Count > 8 ? ", ..." : "").Append('.');
            }

            return sb.ToString();
        }
    }

    /// <summary>
    /// "Title Block Register.csv", the file the office spreadsheet exported for
    /// UpdateTitleblock.lsp: first row the attribute tags (column 1 the drawing, column 2 the
    /// layout), then a row per sheet. Import brings a project across from the spreadsheet;
    /// export writes the same layout so the old LISP and anything else reading the CSV keep working.
    /// </summary>
    public static class SheetCsv
    {
        /// <summary>
        /// The sheet rows of a register CSV. The header row is the first with the drawing number
        /// tag; label and empty rows after it (the spreadsheet's "Layout Names" row, unused
        /// "#VALUE!" rows) are skipped.
        /// </summary>
        public static List<CsvSheetRow> Read(string text, SheetRegisterSettings settings)
        {
            List<List<string>> table = ParseCsv(text);
            string numberTag = settings.Tags.Number.Trim();
            int header = table.FindIndex(r => r.Any(c => string.Equals(c.Trim(), numberTag, StringComparison.OrdinalIgnoreCase)));
            if (header < 0)
            {
                throw new InvalidDataException($"No header row: no column is headed {numberTag}. Is this a title block register CSV?");
            }

            List<string> tags = table[header].Select(c => c.Trim().ToUpperInvariant()).ToList();
            int numberColumn = tags.IndexOf(numberTag.ToUpperInvariant());
            var rows = new List<CsvSheetRow>();
            for (int r = header + 1; r < table.Count; r++)
            {
                List<string> cells = table[r];
                string Cell(int c) => c >= 0 && c < cells.Count ? cells[c].Trim() : "";
                string layout = Cell(1);
                if (layout.Length == 0)
                {
                    continue;
                }

                var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (int c = 2; c < tags.Count; c++)
                {
                    if (tags[c].Length > 0 && !values.ContainsKey(tags[c]))
                    {
                        string value = Cell(c);
                        values[tags[c]] = value.StartsWith("#", StringComparison.Ordinal) && value.EndsWith("!", StringComparison.Ordinal) ? "" : value; // #VALUE!, #REF!
                    }
                }

                // Skip label rows ("Layout Names" / "Sheet Number") and footers ("Total Number of
                // Drawings, 12"): a sheet row has a sheet number, and something besides its layout.
                SheetNaming.ParseLayoutName(layout, settings.SheetNumberPattern, out string parsed, out _);
                bool numbered = parsed.Length > 0 || SheetNaming.IsSheetNumber(Cell(numberColumn), settings.SheetNumberPattern);
                bool hasContent = Cell(numberColumn).Length > 0
                    || (values.TryGetValue(settings.Tags.Title1.Trim(), out string? title1) && title1.Length > 0)
                    || TitleBlockFields.ReadRevisions(values, settings.Tags).Count > 0;
                if (!numbered || !hasContent)
                {
                    continue;
                }

                rows.Add(new CsvSheetRow(Cell(0), layout, values));
            }

            return rows;
        }

        /// <summary>
        /// Update the register from CSV rows. Each row is matched to a sheet by layout name, then
        /// by sheet number; its titles, people, status and revision history replace the sheet's.
        /// Rows for other drawings are skipped when the CSV names this one.
        /// </summary>
        public static CsvImportReport Apply(IList<CsvSheetRow> csv, SheetRegister register, IList<SheetRow> rows, string drawingName, SheetRegisterSettings settings)
        {
            var report = new CsvImportReport();
            string drawing = DrawingKey(drawingName);
            List<CsvSheetRow> mine = csv.Where(r => DrawingKey(r.Drawing) == drawing).ToList();
            if (mine.Count > 0 && mine.Count < csv.Count)
            {
                report.FilteredByDrawing = true;
            }

            List<CsvSheetRow> use = mine.Count > 0 ? mine : csv.ToList();
            if (use.Count == 0)
            {
                return report;
            }

            register.Project = SheetSync.ProjectFromTitleBlocks(use.Select(r => (IDictionary<string, string>)r.Values), settings.Tags, register.Project);
            report.ProjectUpdated = true;
            SheetSync.ApplySeries(register, settings); // the CSV's revisions are its status's series

            var title2FromCsv = new Dictionary<SheetRecord, string>();
            foreach (CsvSheetRow row in use)
            {
                SheetRow? target = rows.FirstOrDefault(r => r.HasLayout && string.Equals(r.Layout!.Name, row.Layout, StringComparison.OrdinalIgnoreCase));
                if (target == null)
                {
                    SheetNaming.ParseLayoutName(row.Layout, settings.SheetNumberPattern, out string number, out _);
                    if (number.Length == 0 && row.Values.TryGetValue(settings.Tags.Number, out string? n))
                    {
                        number = n.Trim();
                    }

                    target = number.Length == 0 ? null
                        : rows.FirstOrDefault(r => r.HasLayout && string.Equals(r.Sheet.Number.Trim(), number, StringComparison.OrdinalIgnoreCase));
                }

                if (target == null)
                {
                    report.NotFound.Add(row.Layout);
                    continue;
                }

                SheetRecord read = TitleBlockFields.ReadSheet(row.Values, register.Project, settings.Tags, out string title2);
                SheetRecord sheet = target.Sheet;
                if (read.Number.Length > 0)
                {
                    sheet.Number = read.Number;
                }

                if (read.Title.Length > 0)
                {
                    sheet.Title = read.Title;
                }

                foreach (SheetField field in TitleBlockFields.Fields)
                {
                    sheet.SetOverride(field, read.Override(field));
                }

                sheet.Revisions = read.Revisions;
                sheet.Included = true;
                sheet.Title2 = null;
                title2FromCsv[sheet] = title2.Trim();
                report.Updated++;
            }

            // Keep a second title line from the CSV only where it isn't the worked-out one.
            Dictionary<string, string> auto = SheetNaming.Title2s(rows, settings);
            foreach (KeyValuePair<SheetRecord, string> t in title2FromCsv)
            {
                if (t.Value.Length > 0 && auto.TryGetValue(t.Key.Id, out string? a) && !string.Equals(a, t.Value, StringComparison.OrdinalIgnoreCase))
                {
                    t.Key.Title2 = t.Value;
                }
            }

            return report;
        }

        /// <summary>
        /// The register as a CSV that UpdateTitleblock.lsp reads: tags in the first row, column 1
        /// the drawing name, column 2 the layout name, a row per included sheet that has a layout.
        /// </summary>
        public static string Write(string drawingName, SheetRegister register, IList<SheetRow> rows, SheetRegisterSettings settings, int revisionRows)
        {
            TitleBlockTags t = settings.Tags;
            var tags = new List<string>
            {
                t.Title1, t.Title2, t.Number, t.Client, t.ProjectNo, t.ProjectTitle, t.Address1, t.Address2,
                t.Status, t.CurrentRev, t.CurrentDate, t.Designed, t.DesignCheck, t.Drawn, t.DrawCheck,
            };
            for (int n = 0; n < revisionRows; n++)
            {
                tags.Add(TitleBlockFields.RowTag(t.Rev, n));
                tags.Add(TitleBlockFields.RowTag(t.RevDescription, n));
                tags.Add(TitleBlockFields.RowTag(t.RevDate, n));
            }

            tags = tags.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim().ToUpperInvariant()).ToList();

            var sb = new StringBuilder();
            sb.AppendLine(Line(new[] { "Drawing", "Layout" }.Concat(tags)));
            string drawing = DrawingBaseName(drawingName);
            Dictionary<string, string> title2s = SheetNaming.Title2s(rows, settings);
            foreach (SheetRow row in rows)
            {
                if (!row.HasLayout || !row.Sheet.Included)
                {
                    continue;
                }

                Dictionary<string, string> values = TitleBlockFields.Values(register.Project, row.Sheet, title2s[row.Sheet.Id], revisionRows, t);
                sb.AppendLine(Line(new[] { drawing, row.Layout!.Name }.Concat(tags.Select(tag => values.TryGetValue(tag, out string? v) ? v : ""))));
            }

            return sb.ToString();
        }

        /// <summary>RFC 4180 CSV: quoted fields, doubled quotes, line breaks inside quotes.</summary>
        public static List<List<string>> ParseCsv(string text)
        {
            var rows = new List<List<string>>();
            var row = new List<string>();
            var cell = new StringBuilder();
            bool quoted = false;
            string s = text ?? "";
            if (s.Length > 0 && s[0] == '﻿')
            {
                s = s.Substring(1);
            }

            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (quoted)
                {
                    if (c == '"')
                    {
                        if (i + 1 < s.Length && s[i + 1] == '"')
                        {
                            cell.Append('"');
                            i++;
                        }
                        else
                        {
                            quoted = false;
                        }
                    }
                    else
                    {
                        cell.Append(c);
                    }

                    continue;
                }

                switch (c)
                {
                    case '"':
                        quoted = true;
                        break;
                    case ',':
                        row.Add(cell.ToString());
                        cell.Clear();
                        break;
                    case '\r':
                        break;
                    case '\n':
                        row.Add(cell.ToString());
                        cell.Clear();
                        rows.Add(row);
                        row = new List<string>();
                        break;
                    default:
                        cell.Append(c);
                        break;
                }
            }

            if (cell.Length > 0 || row.Count > 0)
            {
                row.Add(cell.ToString());
                rows.Add(row);
            }

            return rows;
        }

        private static string Line(IEnumerable<string> cells) => string.Join(",", cells.Select(Quote));

        private static string Quote(string? value)
        {
            string v = value ?? "";
            bool needs = v.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 || (v.Length > 0 && (char.IsWhiteSpace(v[0]) || char.IsWhiteSpace(v[v.Length - 1])));
            return needs ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
        }

        private static string DrawingKey(string? name) => DrawingBaseName(name).ToUpper(CultureInfo.InvariantCulture);

        /// <summary>
        /// "C:\Jobs\2026-X01 CIV.dwg" → "2026-X01 CIV", as UpdateTitleblock.lsp matches it. Either
        /// slash separates folders, and only a drawing extension is dropped (names often hold dots).
        /// </summary>
        public static string DrawingBaseName(string? name)
        {
            string n = (name ?? "").Trim();
            int slash = n.LastIndexOfAny(new[] { '\\', '/' });
            if (slash >= 0)
            {
                n = n.Substring(slash + 1);
            }

            foreach (string ext in new[] { ".dwg", ".dxf", ".dwt", ".dws" })
            {
                if (n.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                {
                    return n.Substring(0, n.Length - ext.Length);
                }
            }

            return n;
        }
    }
}
