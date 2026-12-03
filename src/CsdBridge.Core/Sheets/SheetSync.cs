using System;
using System.Collections.Generic;
using System.Linq;

namespace CsdBridge.Core.Sheets
{
    /// <summary>A paper space layout as found in the drawing.</summary>
    public sealed class LayoutInfo
    {
        public LayoutInfo(string handle, string name, int tabOrder, IDictionary<string, string>? titleBlock)
        {
            Handle = handle;
            Name = name;
            TabOrder = tabOrder;
            TitleBlock = titleBlock == null ? null : new Dictionary<string, string>(titleBlock, StringComparer.OrdinalIgnoreCase);
        }

        public string Handle { get; }
        public string Name { get; }
        public int TabOrder { get; }

        /// <summary>The title block's attributes (tag → text). Null when the layout has no title block.</summary>
        public Dictionary<string, string>? TitleBlock { get; }
    }

    /// <summary>A sheet with the layout it is linked to now.</summary>
    public sealed class SheetRow
    {
        public SheetRow(SheetRecord sheet, LayoutInfo? layout)
        {
            Sheet = sheet;
            Layout = layout;
        }

        public SheetRecord Sheet { get; }

        /// <summary>Null when the sheet's layout has been deleted (its details and history are kept).</summary>
        public LayoutInfo? Layout { get; }

        public bool HasLayout => Layout != null;

        /// <summary>Found just now: a layout the register didn't have.</summary>
        public bool IsNew { get; set; }

        /// <summary>Its tab was renamed outside the register and the number/title were read from the new name.</summary>
        public bool RenamedOutside { get; set; }
    }

    public sealed class SyncResult
    {
        public SyncResult(SheetRegister register, List<SheetRow> rows)
        {
            Register = register;
            Rows = rows;
        }

        /// <summary>The register brought up to date with the drawing's layouts (sheets in row order).</summary>
        public SheetRegister Register { get; }

        public List<SheetRow> Rows { get; }

        public int Added { get; set; }
        public int RenamedOutside { get; set; }
        public int Relinked { get; set; }
        public int Missing { get; set; }

        /// <summary>Sheets whose revision list was changed to the project status's series.</summary>
        public int SeriesSwitched { get; set; }

        /// <summary>The register differs from what was stored and should be saved.</summary>
        public bool Changed => Added > 0 || RenamedOutside > 0 || Relinked > 0 || SeriesSwitched > 0 || !Register.Stored;
    }

    /// <summary>
    /// The two-way link between the register and the drawing's layouts. Each sheet is tied to a
    /// layout by handle, so renaming and reordering tabs never loses a sheet's history:
    /// <list type="bullet">
    /// <item>A layout the register doesn't know becomes a new sheet, filled in from its title
    /// block if it has one (a copied layout keeps what its title block shows; a drawing set up
    /// with the old spreadsheet and LISP comes in complete).</item>
    /// <item>A tab renamed by hand gives the sheet its new number and title.</item>
    /// <item>A sheet whose layout was deleted is kept, marked missing, and is linked again if a
    /// layout of the same name appears.</item>
    /// <item>Sheets follow the tab order.</item>
    /// </list>
    /// </summary>
    public static class SheetSync
    {
        public static SyncResult Sync(SheetRegister stored, IList<LayoutInfo> layouts, SheetRegisterSettings settings)
        {
            SheetRegister register = stored.Clone();
            List<LayoutInfo> ordered = layouts.OrderBy(l => l.TabOrder).ToList();
            var byHandle = new Dictionary<string, LayoutInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (LayoutInfo layout in ordered)
            {
                if (!string.IsNullOrEmpty(layout.Handle) && !byHandle.ContainsKey(layout.Handle))
                {
                    byHandle[layout.Handle] = layout;
                }
            }

            if (!register.Stored)
            {
                register.Project = ProjectFromTitleBlocks(ordered.Where(l => l.TitleBlock != null).Select(l => l.TitleBlock!), settings.Tags, register.Project);
            }

            // Link sheets to layouts by handle (the first sheet wins if two claim one layout).
            var linked = new Dictionary<string, SheetRecord>(StringComparer.OrdinalIgnoreCase);
            var orphans = new List<SheetRecord>();
            foreach (SheetRecord sheet in register.Sheets)
            {
                if (!string.IsNullOrEmpty(sheet.LayoutHandle) && byHandle.ContainsKey(sheet.LayoutHandle) && !linked.ContainsKey(sheet.LayoutHandle))
                {
                    linked[sheet.LayoutHandle] = sheet;
                }
                else
                {
                    orphans.Add(sheet);
                }
            }

            var result = new SyncResult(register, new List<SheetRow>());
            var newSheets = new Dictionary<SheetRecord, string>(); // new sheet → second title line read from its title block
            var rows = new List<SheetRow>();

            foreach (LayoutInfo layout in ordered)
            {
                if (linked.TryGetValue(layout.Handle, out SheetRecord? sheet))
                {
                    var row = new SheetRow(sheet, layout);
                    if (!string.Equals(sheet.LayoutName, layout.Name, StringComparison.Ordinal))
                    {
                        // Renamed outside the register: the tab name is the truth for number and title.
                        SheetNaming.ParseLayoutName(layout.Name, settings.SheetNumberPattern, out string number, out string title);
                        if (number.Length > 0
                            && !(string.Equals(number, sheet.Number, StringComparison.Ordinal) && string.Equals(title, sheet.Title, StringComparison.Ordinal)))
                        {
                            sheet.Number = number;
                            sheet.Title = title;
                            row.RenamedOutside = true;
                            result.RenamedOutside++;
                        }

                        sheet.LayoutName = layout.Name;
                    }

                    rows.Add(row);
                    continue;
                }

                // A sheet whose layout was deleted and has come back under the same name (or the
                // handles changed): link it again rather than starting a new history.
                SheetRecord? again = orphans.FirstOrDefault(o => string.Equals(o.LayoutName, layout.Name, StringComparison.OrdinalIgnoreCase));
                if (again != null)
                {
                    orphans.Remove(again);
                    again.LayoutHandle = layout.Handle;
                    again.LayoutName = layout.Name;
                    rows.Add(new SheetRow(again, layout));
                    result.Relinked++;
                    continue;
                }

                SheetRecord added = NewSheet(layout, register.Project, settings, out string title2);
                newSheets[added] = title2;
                rows.Add(new SheetRow(added, layout) { IsNew = true });
                result.Added++;
            }

            foreach (SheetRecord orphan in orphans)
            {
                rows.Add(new SheetRow(orphan, null));
                result.Missing++;
            }

            // A new sheet keeps the second title line its title block shows only if it isn't the
            // one that would be worked out anyway ("SHEET 1 OF 2" follows the sheets around).
            if (newSheets.Count > 0)
            {
                Dictionary<string, string> auto = SheetNaming.Title2s(rows, settings);
                foreach (KeyValuePair<SheetRecord, string> n in newSheets)
                {
                    string shown = n.Value.Trim();
                    if (shown.Length > 0 && !string.Equals(shown, auto[n.Key.Id], StringComparison.OrdinalIgnoreCase) && !LooksLikeSheetOf(shown))
                    {
                        n.Key.Title2 = shown;
                    }
                }
            }

            register.Sheets = rows.Select(r => r.Sheet).ToList();
            result.SeriesSwitched = ApplySeries(register, settings);
            result.Rows.AddRange(rows);
            return result;
        }

        /// <summary>A layout the register didn't have, as a sheet.</summary>
        public static SheetRecord NewSheet(LayoutInfo layout, ProjectInfo project, SheetRegisterSettings settings, out string title2)
        {
            SheetNaming.ParseLayoutName(layout.Name, settings.SheetNumberPattern, out string number, out string title);
            title2 = "";
            SheetRecord sheet;
            if (layout.TitleBlock != null)
            {
                sheet = TitleBlockFields.ReadSheet(layout.TitleBlock, project, settings.Tags, out title2);
                if (number.Length > 0)
                {
                    // The tab name wins: it is what the register keeps in step from now on.
                    sheet.Number = number;
                    sheet.Title = title.Length > 0 ? title : sheet.Title;
                }
                else if (sheet.Number.Length == 0 && sheet.Title.Length == 0)
                {
                    sheet.Title = title;
                }
            }
            else
            {
                sheet = new SheetRecord { Number = number, Title = number.Length > 0 ? title : "" };
            }

            sheet.Id = SheetRecord.NewId();
            sheet.LayoutHandle = layout.Handle;
            sheet.LayoutName = layout.Name;
            sheet.Included = layout.TitleBlock != null || number.Length > 0;
            return sheet;
        }

        /// <summary>
        /// Project values from title blocks: for each field, the value most sheets show (so a few
        /// odd sheets become overrides rather than changing every other sheet). Fields no title
        /// block fills keep <paramref name="fallback"/>'s value.
        /// </summary>
        public static ProjectInfo ProjectFromTitleBlocks(IEnumerable<IDictionary<string, string>> titleBlocks, TitleBlockTags tags, ProjectInfo fallback)
        {
            List<ProjectInfo> read = titleBlocks.Select(t => TitleBlockFields.ReadProject(t, tags)).ToList();
            ProjectInfo project = fallback.Clone();
            if (read.Count == 0)
            {
                return project;
            }

            string Most(Func<ProjectInfo, string> get, string current)
            {
                string? best = read.Select(get).Where(v => v.Length > 0)
                    .GroupBy(v => v, StringComparer.Ordinal)
                    .OrderByDescending(g => g.Count())
                    .Select(g => g.Key)
                    .FirstOrDefault();
                return best ?? current;
            }

            project.Client = Most(p => p.Client, project.Client);
            project.ProjectNo = Most(p => p.ProjectNo, project.ProjectNo);
            project.ProjectTitle = Most(p => p.ProjectTitle, project.ProjectTitle);
            project.Address1 = Most(p => p.Address1, project.Address1);
            project.Address2 = Most(p => p.Address2, project.Address2);
            project.Status = Most(p => p.Status, project.Status);
            project.Designed = Most(p => p.Designed, project.Designed);
            project.DesignCheck = Most(p => p.DesignCheck, project.DesignCheck);
            project.Drawn = Most(p => p.Drawn, project.Drawn);
            project.DrawCheck = Most(p => p.DrawCheck, project.DrawCheck);
            return project;
        }

        /// <summary>
        /// Show each sheet the revision history of the series the project status uses (see
        /// <see cref="SheetRegisterSettings.RevisionSeries"/>). When the status moves to another
        /// series (DEVELOPMENT APPROVAL to BUILDING APPROVAL: D to C), every sheet's current list
        /// is put away under its series and the new series' list comes back, empty the first time.
        /// Statuses that share a series share the list; a status with no series keeps the list
        /// showing. A register not yet sorted into series (from before series, or read from title
        /// blocks) is sorted by revision code: revisions of another configured series are put
        /// away under it, the rest stay. Returns how many sheets' lists changed.
        /// </summary>
        public static int ApplySeries(SheetRegister register, SheetRegisterSettings settings)
        {
            ProjectInfo project = register.Project;
            string? want = settings.SeriesFor(project.Status)?.ToUpperInvariant();
            string have = (project.ActiveSeries ?? "").Trim();
            if (want == null || string.Equals(have, want, StringComparison.OrdinalIgnoreCase))
            {
                return 0;
            }

            List<string> series = (settings.RevisionSeries ?? new Dictionary<string, string>()).Values
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .Select(v => v.Trim().ToUpperInvariant())
                .Distinct()
                .ToList();

            int changed = 0;
            foreach (SheetRecord sheet in register.Sheets)
            {
                List<RevisionEntry> current = sheet.Revisions.Where(r => !r.IsBlank).ToList();
                List<RevisionEntry> show;
                if (have.Length == 0)
                {
                    show = new List<RevisionEntry>();
                    foreach (RevisionEntry r in current)
                    {
                        string? other = series.FirstOrDefault(k => k != want && SheetNaming.InSeries(r.Rev, k));
                        if (other != null)
                        {
                            Stash(sheet, other, new[] { r });
                        }
                        else
                        {
                            show.Add(r);
                        }
                    }
                }
                else
                {
                    sheet.OtherSeries.Remove(have);
                    Stash(sheet, have, current);
                    show = new List<RevisionEntry>();
                }

                if (sheet.OtherSeries.TryGetValue(want, out List<RevisionEntry>? back))
                {
                    show = back.Concat(show).ToList();
                    sheet.OtherSeries.Remove(want);
                }

                if (!show.Select(r => r.ToString()).SequenceEqual(current.Select(r => r.ToString())))
                {
                    changed++;
                }

                sheet.Revisions = show;
            }

            project.ActiveSeries = want;
            return changed;
        }

        private static void Stash(SheetRecord sheet, string series, IEnumerable<RevisionEntry> revisions)
        {
            List<RevisionEntry> add = revisions.Where(r => !r.IsBlank).ToList();
            if (add.Count == 0)
            {
                return;
            }

            if (sheet.OtherSeries.TryGetValue(series, out List<RevisionEntry>? list))
            {
                list.AddRange(add);
            }
            else
            {
                sheet.OtherSeries[series] = add;
            }
        }

        /// <summary>Sheets whose number is used by another sheet with a layout (number → how many).</summary>
        public static Dictionary<string, int> DuplicateNumbers(IEnumerable<SheetRow> rows)
        {
            return rows.Where(r => r.HasLayout && r.Sheet.Number.Trim().Length > 0)
                .GroupBy(r => r.Sheet.Number.Trim(), StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>The sheet index (drawing list): included sheets that have a layout and a number, in order.</summary>
        public static List<SheetIndexRow> IndexRows(IEnumerable<SheetRow> rows, IDictionary<string, string> title2s, SheetRegisterSettings settings)
        {
            var list = new List<SheetIndexRow>();
            foreach (SheetRow row in rows)
            {
                SheetRecord s = row.Sheet;
                if (!row.HasLayout || !s.Included || s.Number.Trim().Length == 0)
                {
                    continue;
                }

                string title2 = title2s.TryGetValue(s.Id, out string? t2) ? t2.Trim() : "";
                string title = s.Title.Trim();
                string full = title.Length > 0 && title2.Length > 0 ? title + settings.SheetIndex.TitleSeparator + title2 : title + title2;
                list.Add(new SheetIndexRow(s.Number.Trim(), full, s.CurrentRev, s.CurrentDate));
            }

            return list;
        }

        private static bool LooksLikeSheetOf(string text) =>
            System.Text.RegularExpressions.Regex.IsMatch(text, @"^\s*SHEET\s+\d+\s+OF\s+\d+\s*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    /// <summary>One line of the sheet index on the cover sheet.</summary>
    public sealed class SheetIndexRow
    {
        public SheetIndexRow(string number, string title, string rev, string date)
        {
            Number = number;
            Title = title;
            Rev = rev;
            Date = date;
        }

        public string Number { get; }
        public string Title { get; }
        public string Rev { get; }
        public string Date { get; }
    }
}
