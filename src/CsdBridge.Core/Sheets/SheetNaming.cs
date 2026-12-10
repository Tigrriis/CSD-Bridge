using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace CsdBridge.Core.Sheets
{
    /// <summary>
    /// Sheet numbers and titles from layout names and back, revision codes, and the automatic
    /// second title line. The rules the office spreadsheet used, kept free of BricsCAD.
    /// </summary>
    public static class SheetNaming
    {
        /// <summary>
        /// Up to four letters, then digits, then any "-01" style parts: C00-01, C20-01, SK01,
        /// 101, C-101, E1.2. Not "Layout1" (too many letters), so new layouts aren't mistaken for sheets.
        /// </summary>
        public const string DefaultNumberPattern = @"^[A-Za-z]{0,4}[-_.]?\d+(?:[-_.][A-Za-z0-9]+)*$";

        /// <summary>Characters a layout name can't hold.</summary>
        private static readonly char[] BadLayoutChars = { '<', '>', '/', '\\', '"', ':', ';', '?', '*', '|', ',', '=', '`' };

        public const int MaxLayoutName = 255;

        /// <summary>
        /// "C20-01 LAYOUT AND GRADING PLAN" → C20-01, LAYOUT AND GRADING PLAN. A name whose first
        /// word isn't a sheet number gives no number and the whole name as the title.
        /// </summary>
        public static void ParseLayoutName(string? name, string? numberPattern, out string number, out string title)
        {
            string text = (name ?? "").Trim();
            int space = IndexOfSpace(text);
            string first = space < 0 ? text : text.Substring(0, space);
            if (first.Length > 0 && IsSheetNumber(first, numberPattern))
            {
                number = first;
                title = space < 0 ? "" : text.Substring(space + 1).Trim().TrimStart('-', '–', '_', ':').Trim();
                return;
            }

            number = "";
            title = text;
        }

        public static bool IsSheetNumber(string text, string? numberPattern)
        {
            string pattern = string.IsNullOrWhiteSpace(numberPattern) ? DefaultNumberPattern : numberPattern!;
            try
            {
                return Regex.IsMatch(text.Trim(), pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
            }
            catch (ArgumentException)
            {
                return Regex.IsMatch(text.Trim(), DefaultNumberPattern, RegexOptions.CultureInvariant);
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }

        /// <summary>
        /// The layout name for a sheet: "C20-01 LAYOUT AND GRADING PLAN", with characters a layout
        /// can't have replaced ("SEWER / WATER" → "SEWER - WATER"). Empty when both are blank.
        /// </summary>
        public static string LayoutNameFor(string? number, string? title)
        {
            string name = ((number ?? "").Trim() + " " + (title ?? "").Trim()).Trim();
            var sb = new StringBuilder(name.Length);
            foreach (char c in name)
            {
                sb.Append(Array.IndexOf(BadLayoutChars, c) >= 0 ? '-' : char.IsControl(c) ? ' ' : c);
            }

            string clean = Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
            return clean.Length > MaxLayoutName ? clean.Substring(0, MaxLayoutName).TrimEnd() : clean;
        }

        /// <summary>
        /// The revision after <paramref name="current"/>: P4 → P5, P9 → P10, P09 → P10, A → B,
        /// Z → AA, 0 → 1, 2A → 2B. Null when there's nothing to count on (blank, or ends in
        /// neither a digit nor a letter).
        /// </summary>
        public static string? NextRevision(string? current)
        {
            string rev = (current ?? "").Trim();
            if (rev.Length == 0)
            {
                return null;
            }

            int end = rev.Length;
            if (char.IsDigit(rev[end - 1]))
            {
                int start = end;
                while (start > 0 && char.IsDigit(rev[start - 1]))
                {
                    start--;
                }

                string digits = rev.Substring(start, end - start);
                if (!long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out long value))
                {
                    return null;
                }

                string next = (value + 1).ToString(CultureInfo.InvariantCulture).PadLeft(digits.Length, '0');
                return rev.Substring(0, start) + next;
            }

            if (IsAsciiLetter(rev[end - 1]))
            {
                int start = end;
                while (start > 0 && IsAsciiLetter(rev[start - 1]))
                {
                    start--;
                }

                // Only the letters after the last digit count ("P" in "P" alone is a series
                // name with no number yet, so it counts like A → B: P → Q).
                return rev.Substring(0, start) + NextLetters(rev.Substring(start, end - start));
            }

            return null;
        }

        /// <summary>A → B, Z → AA, AZ → BA; keeps the case of the last letter.</summary>
        private static string NextLetters(string letters)
        {
            char[] chars = letters.ToCharArray();
            int i = chars.Length - 1;
            while (i >= 0)
            {
                bool upper = char.IsUpper(chars[i]);
                char z = upper ? 'Z' : 'z';
                char a = upper ? 'A' : 'a';
                if (chars[i] != z)
                {
                    chars[i]++;
                    return new string(chars);
                }

                chars[i] = a;
                i--;
            }

            bool firstUpper = letters.Length == 0 || char.IsUpper(letters[0]);
            return (firstUpper ? "A" : "a") + new string(chars);
        }

        private static bool IsAsciiLetter(char c) => (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');

        /// <summary>
        /// The revision to suggest for a sheet issued at <paramref name="status"/>. When the
        /// settings give that status a series (TENDER → T1): the next after the sheet's latest
        /// revision in that series, or the series' first (P5 → T1, T1 → T2, and back at
        /// PRELIMINARY, P5 → P6). Otherwise the next after its current revision, or the first
        /// of <see cref="SheetRegisterSettings.FirstRevisions"/> for a sheet with none.
        /// </summary>
        public static string SuggestRevision(SheetRecord sheet, SheetRegisterSettings settings, string? status = null, string? activeSeries = null)
        {
            string? first = settings.SeriesFor(status);
            if (first != null)
            {
                // Another series than the sheets show now: its history is put away.
                IEnumerable<RevisionEntry> history =
                    !string.IsNullOrWhiteSpace(activeSeries) && !string.Equals(activeSeries!.Trim(), first, StringComparison.OrdinalIgnoreCase)
                        ? (sheet.OtherSeries.TryGetValue(first, out List<RevisionEntry>? put) ? put : new List<RevisionEntry>())
                        : sheet.Revisions;
                RevisionEntry? last = history.LastOrDefault(r => InSeries(r.Rev, first));
                return last != null ? NextRevision(last.Rev) ?? first : first;
            }

            return NextRevision(sheet.CurrentRev)
                ?? settings.FirstRevisions?.FirstOrDefault(r => !string.IsNullOrWhiteSpace(r))?.Trim()
                ?? "P1";
        }

        /// <summary>
        /// Whether <paramref name="rev"/> belongs to the series that starts at
        /// <paramref name="first"/>: the same prefix, then a count of the same kind. In the
        /// series of T1 are T1, T2, T10 (not TA or P1); of A are A, B, AA; of 0 are 0, 1, 12.
        /// </summary>
        public static bool InSeries(string? rev, string first)
        {
            string r = (rev ?? "").Trim(), f = (first ?? "").Trim();
            if (r.Length == 0 || f.Length == 0)
            {
                return false;
            }

            Func<char, bool> counts;
            if (char.IsDigit(f[f.Length - 1]))
            {
                counts = char.IsDigit;
            }
            else if (IsAsciiLetter(f[f.Length - 1]))
            {
                counts = IsAsciiLetter;
            }
            else
            {
                return string.Equals(r, f, StringComparison.OrdinalIgnoreCase);
            }

            int prefix = f.Length;
            while (prefix > 0 && counts(f[prefix - 1]))
            {
                prefix--;
            }

            return r.Length > prefix
                && string.Equals(r.Substring(0, prefix), f.Substring(0, prefix), StringComparison.OrdinalIgnoreCase)
                && r.Substring(prefix).All(counts);
        }

        /// <summary>
        /// The worked-out second title line for every sheet, by Id, as the spreadsheet did it:
        /// "OVERALL" for a sheet numbered ...00; "SHEET 2 OF 3" when several included sheets
        /// (other than overall ones) share a title, counted in register order; otherwise blank.
        /// A sheet with its own second line keeps it.
        /// </summary>
        public static Dictionary<string, string> Title2s(IEnumerable<SheetRecord> sheets, SheetRegisterSettings settings) =>
            Title2s(sheets, settings, s => true);

        /// <summary>
        /// As above for the register's rows: a sheet whose layout was deleted gets its value but
        /// isn't counted in another sheet's "SHEET n OF m".
        /// </summary>
        public static Dictionary<string, string> Title2s(IEnumerable<SheetRow> rows, SheetRegisterSettings settings)
        {
            List<SheetRow> list = rows.ToList();
            var linked = new HashSet<SheetRecord>(list.Where(r => r.HasLayout).Select(r => r.Sheet));
            return Title2s(list.Select(r => r.Sheet), settings, linked.Contains);
        }

        private static Dictionary<string, string> Title2s(IEnumerable<SheetRecord> sheets, SheetRegisterSettings settings, Func<SheetRecord, bool> counts)
        {
            List<SheetRecord> list = sheets.ToList();
            var result = new Dictionary<string, string>(StringComparer.Ordinal);

            bool IsOverall(SheetRecord s) =>
                !string.IsNullOrEmpty(settings.OverallSuffix)
                && s.Number.Trim().EndsWith(settings.OverallSuffix, StringComparison.OrdinalIgnoreCase);

            var groups = list
                .Where(s => s.Included && counts(s) && s.Title.Trim().Length > 0 && !IsOverall(s))
                .GroupBy(s => s.Title.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

            foreach (SheetRecord sheet in list)
            {
                if (sheet.Title2 != null)
                {
                    result[sheet.Id] = sheet.Title2;
                    continue;
                }

                string auto = "";
                if (IsOverall(sheet))
                {
                    auto = settings.OverallText ?? "";
                }
                else if (!string.IsNullOrEmpty(settings.SheetOfFormat)
                    && groups.TryGetValue(sheet.Title.Trim(), out List<SheetRecord>? same)
                    && same.Count > 1)
                {
                    int index = same.IndexOf(sheet);
                    if (index >= 0)
                    {
                        try
                        {
                            auto = string.Format(CultureInfo.InvariantCulture, settings.SheetOfFormat, index + 1, same.Count);
                        }
                        catch (FormatException)
                        {
                            // A typo in the office file, e.g. "{1" or "{2}", must not take the sheet register down.
                            auto = string.Format(CultureInfo.InvariantCulture, new SheetRegisterSettings().SheetOfFormat, index + 1, same.Count);
                        }
                    }
                }

                result[sheet.Id] = auto;
            }

            return result;
        }

        /// <summary>Today in the office date format.</summary>
        public static string FormatDate(DateTime date, string? format)
        {
            try
            {
                return date.ToString(string.IsNullOrWhiteSpace(format) ? "dd/MM/yyyy" : format, CultureInfo.InvariantCulture);
            }
            catch (FormatException)
            {
                return date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
            }
        }

        /// <summary>
        /// Sort key for sheet numbers that orders C2-01 before C10-01: runs of digits compare as numbers.
        /// </summary>
        public static int CompareNumbers(string? a, string? b)
        {
            string x = (a ?? "").Trim(), y = (b ?? "").Trim();
            if (x.Length == 0 || y.Length == 0)
            {
                return x.Length == 0 ? (y.Length == 0 ? 0 : 1) : -1; // blanks last
            }

            int i = 0, j = 0;
            while (i < x.Length && j < y.Length)
            {
                if (char.IsDigit(x[i]) && char.IsDigit(y[j]))
                {
                    int si = i, sj = j;
                    while (i < x.Length && char.IsDigit(x[i])) i++;
                    while (j < y.Length && char.IsDigit(y[j])) j++;
                    string dx = x.Substring(si, i - si).TrimStart('0'), dy = y.Substring(sj, j - sj).TrimStart('0');
                    int c = dx.Length != dy.Length ? dx.Length.CompareTo(dy.Length) : string.CompareOrdinal(dx, dy);
                    if (c != 0)
                    {
                        return c;
                    }
                }
                else
                {
                    int c = char.ToUpperInvariant(x[i]).CompareTo(char.ToUpperInvariant(y[j]));
                    if (c != 0)
                    {
                        return c;
                    }

                    i++;
                    j++;
                }
            }

            return (x.Length - i).CompareTo(y.Length - j);
        }

        private static int IndexOfSpace(string text)
        {
            for (int i = 0; i < text.Length; i++)
            {
                if (char.IsWhiteSpace(text[i]))
                {
                    return i;
                }
            }

            return -1;
        }
    }
}
