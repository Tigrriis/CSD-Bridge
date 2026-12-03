using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace CsdBridge.Core.Sheets
{
    /// <summary>
    /// The register as plain key/value text, which is how it is kept in the drawing: one Xrecord
    /// per sheet and one for the project, in a dictionary of the drawing's named objects.
    ///
    /// Plain Xrecords of strings are ordinary DWG data. They need no add-in to load or save,
    /// never turn into proxy objects, and survive opening and saving in BricsCAD without the
    /// add-in, AutoCAD, TrueView, SAVEAS to older versions, RECOVER, AUDIT and eTransmit.
    /// Keys this version doesn't know are kept and written back, so an older add-in never
    /// drops what a newer one stored.
    /// </summary>
    public static class SheetRecordCodec
    {
        public const string FormatVersion = "1";

        // "status" was a per-sheet status in the first version; status is now the project's,
        // so an old one is read and dropped rather than carried along.
        private static readonly string[] KnownSheetKeys =
        {
            "v", "id", "layout", "layout_name", "included", "number", "title", "title2",
            "status", "designed", "design_check", "drawn", "draw_check", "revisions",
        };

        private static readonly string[] KnownProjectKeys =
        {
            "v", "client", "project_no", "project_title", "address_1", "address_2", "status", "series",
            "designed", "design_check", "drawn", "draw_check", "index_layout", "index_x", "index_y",
        };

        public static List<KeyValuePair<string, string>> ToFields(SheetRecord sheet)
        {
            var f = new List<KeyValuePair<string, string>>();
            void Add(string key, string? value)
            {
                if (value != null)
                {
                    f.Add(new KeyValuePair<string, string>(key, value));
                }
            }

            Add("v", FormatVersion);
            Add("id", sheet.Id);
            Add("layout", sheet.LayoutHandle);
            Add("layout_name", sheet.LayoutName);
            Add("included", sheet.Included ? "1" : "0");
            Add("number", sheet.Number);
            Add("title", sheet.Title);
            Add("title2", sheet.Title2);
            Add("designed", sheet.Designed);
            Add("design_check", sheet.DesignCheck);
            Add("drawn", sheet.Drawn);
            Add("draw_check", sheet.DrawCheck);

            List<RevisionEntry> revs = sheet.Revisions.Where(r => !r.IsBlank).ToList();
            Add("revisions", revs.Count.ToString(CultureInfo.InvariantCulture));
            for (int i = 0; i < revs.Count; i++)
            {
                string p = "rev." + i.ToString(CultureInfo.InvariantCulture) + ".";
                Add(p + "rev", revs[i].Rev);
                Add(p + "description", revs[i].Description);
                Add(p + "date", revs[i].Date);
            }

            // The other series' histories: series.{j} is the series, series.{j}.{i}.* its revisions.
            List<KeyValuePair<string, List<RevisionEntry>>> others = sheet.OtherSeries
                .Select(kv => new KeyValuePair<string, List<RevisionEntry>>(kv.Key, kv.Value.Where(r => !r.IsBlank).ToList()))
                .Where(kv => kv.Key.Trim().Length > 0 && kv.Value.Count > 0)
                .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (others.Count > 0)
            {
                Add("series_count", others.Count.ToString(CultureInfo.InvariantCulture));
                for (int j = 0; j < others.Count; j++)
                {
                    string s = "series." + j.ToString(CultureInfo.InvariantCulture);
                    Add(s, others[j].Key.Trim());
                    Add(s + ".revisions", others[j].Value.Count.ToString(CultureInfo.InvariantCulture));
                    for (int i = 0; i < others[j].Value.Count; i++)
                    {
                        string p = s + "." + i.ToString(CultureInfo.InvariantCulture) + ".";
                        Add(p + "rev", others[j].Value[i].Rev);
                        Add(p + "description", others[j].Value[i].Description);
                        Add(p + "date", others[j].Value[i].Date);
                    }
                }
            }

            foreach (KeyValuePair<string, string> e in sheet.Extra)
            {
                Add(e.Key, e.Value);
            }

            return f;
        }

        public static SheetRecord SheetFromFields(IEnumerable<KeyValuePair<string, string>> fields)
        {
            var map = ToMap(fields);
            string? Get(string key) => map.TryGetValue(key, out string? v) ? v : null;

            var sheet = new SheetRecord
            {
                Id = Get("id") is { Length: > 0 } id ? id : SheetRecord.NewId(),
                LayoutHandle = Get("layout") ?? "",
                LayoutName = Get("layout_name") ?? "",
                Included = Get("included") != "0",
                Number = Get("number") ?? "",
                Title = Get("title") ?? "",
                Title2 = Get("title2"),
                Designed = Get("designed"),
                DesignCheck = Get("design_check"),
                Drawn = Get("drawn"),
                DrawCheck = Get("draw_check"),
            };

            int count = int.TryParse(Get("revisions"), NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : 0;
            var revKeys = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < count; i++)
            {
                string p = "rev." + i.ToString(CultureInfo.InvariantCulture) + ".";
                revKeys.Add(p + "rev");
                revKeys.Add(p + "description");
                revKeys.Add(p + "date");
                var entry = new RevisionEntry(Get(p + "rev") ?? "", Get(p + "description") ?? "", Get(p + "date") ?? "");
                if (!entry.IsBlank)
                {
                    sheet.Revisions.Add(entry);
                }
            }

            int seriesCount = int.TryParse(Get("series_count"), NumberStyles.None, CultureInfo.InvariantCulture, out int sc) ? sc : 0;
            if (seriesCount > 0)
            {
                revKeys.Add("series_count");
            }

            for (int j = 0; j < seriesCount; j++)
            {
                string s = "series." + j.ToString(CultureInfo.InvariantCulture);
                revKeys.Add(s);
                revKeys.Add(s + ".revisions");
                string key = (Get(s) ?? "").Trim();
                int revCount = int.TryParse(Get(s + ".revisions"), NumberStyles.None, CultureInfo.InvariantCulture, out int rc) ? rc : 0;
                var list = new List<RevisionEntry>();
                for (int i = 0; i < revCount; i++)
                {
                    string p = s + "." + i.ToString(CultureInfo.InvariantCulture) + ".";
                    revKeys.Add(p + "rev");
                    revKeys.Add(p + "description");
                    revKeys.Add(p + "date");
                    var entry = new RevisionEntry(Get(p + "rev") ?? "", Get(p + "description") ?? "", Get(p + "date") ?? "");
                    if (!entry.IsBlank)
                    {
                        list.Add(entry);
                    }
                }

                if (key.Length > 0 && list.Count > 0)
                {
                    sheet.OtherSeries[key] = sheet.OtherSeries.TryGetValue(key, out List<RevisionEntry>? had) ? had.Concat(list).ToList() : list;
                }
            }

            foreach (KeyValuePair<string, string> e in map)
            {
                if (Array.IndexOf(KnownSheetKeys, e.Key) < 0 && !revKeys.Contains(e.Key))
                {
                    sheet.Extra[e.Key] = e.Value;
                }
            }

            return sheet;
        }

        public static List<KeyValuePair<string, string>> ToFields(ProjectInfo project)
        {
            var f = new List<KeyValuePair<string, string>>
            {
                Pair("v", FormatVersion),
                Pair("client", project.Client),
                Pair("project_no", project.ProjectNo),
                Pair("project_title", project.ProjectTitle),
                Pair("address_1", project.Address1),
                Pair("address_2", project.Address2),
                Pair("status", project.Status),
                Pair("series", project.ActiveSeries),
                Pair("designed", project.Designed),
                Pair("design_check", project.DesignCheck),
                Pair("drawn", project.Drawn),
                Pair("draw_check", project.DrawCheck),
                Pair("index_layout", project.IndexLayoutHandle),
            };

            if (project.IndexX.HasValue && project.IndexY.HasValue)
            {
                f.Add(Pair("index_x", project.IndexX.Value.ToString("R", CultureInfo.InvariantCulture)));
                f.Add(Pair("index_y", project.IndexY.Value.ToString("R", CultureInfo.InvariantCulture)));
            }

            f.AddRange(project.Extra.Select(e => Pair(e.Key, e.Value)));
            return f;
        }

        public static ProjectInfo ProjectFromFields(IEnumerable<KeyValuePair<string, string>> fields)
        {
            var map = ToMap(fields);
            string Get(string key) => map.TryGetValue(key, out string? v) ? v : "";
            double? Num(string key) =>
                double.TryParse(Get(key), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : (double?)null;

            var project = new ProjectInfo
            {
                Client = Get("client"),
                ProjectNo = Get("project_no"),
                ProjectTitle = Get("project_title"),
                Address1 = Get("address_1"),
                Address2 = Get("address_2"),
                Status = Get("status"),
                ActiveSeries = Get("series"),
                Designed = Get("designed"),
                DesignCheck = Get("design_check"),
                Drawn = Get("drawn"),
                DrawCheck = Get("draw_check"),
                IndexLayoutHandle = Get("index_layout"),
                IndexX = Num("index_x"),
                IndexY = Num("index_y"),
            };

            foreach (KeyValuePair<string, string> e in map)
            {
                if (Array.IndexOf(KnownProjectKeys, e.Key) < 0)
                {
                    project.Extra[e.Key] = e.Value;
                }
            }

            return project;
        }

        /// <summary>
        /// Long text split into pieces no longer than <paramref name="max"/> characters, as older
        /// DXF versions limit a string to 255. <see cref="Join"/> puts them back.
        /// </summary>
        public static List<string> Split(string value, int max = 250)
        {
            var parts = new List<string>();
            string text = value ?? "";
            int i = 0;
            while (i < text.Length)
            {
                int len = Math.Min(max, text.Length - i);
                // Don't cut a surrogate pair in half.
                if (len > 1 && i + len < text.Length && char.IsHighSurrogate(text[i + len - 1]))
                {
                    len--;
                }

                parts.Add(text.Substring(i, len));
                i += len;
            }

            if (parts.Count == 0)
            {
                parts.Add("");
            }

            return parts;
        }

        public static string Join(IEnumerable<string> parts) => string.Concat(parts);

        private static KeyValuePair<string, string> Pair(string key, string? value) => new KeyValuePair<string, string>(key, value ?? "");

        private static Dictionary<string, string> ToMap(IEnumerable<KeyValuePair<string, string>> fields)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, string> f in fields)
            {
                if (!string.IsNullOrEmpty(f.Key))
                {
                    map[f.Key] = f.Value ?? "";
                }
            }

            return map;
        }
    }
}
