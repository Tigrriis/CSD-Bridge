using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace CsdBridge.Core.Byda
{
    public enum BydaRowState
    {
        /// <summary>At least one response file is in the folder.</summary>
        Received,

        /// <summary>BYDA referred the enquiry to this owner; no file from them yet.</summary>
        Waiting,

        /// <summary>The office expects this owner, but the enquiry confirmation doesn't list it.</summary>
        NotReferred,

        /// <summary>No confirmation is recorded and no file from this owner was found.</summary>
        NothingFound,

        /// <summary>Marked by the user as not applying to this site.</summary>
        NotApplicable,
    }

    public enum BydaOverall
    {
        /// <summary>No responses and no confirmation are recorded: nothing shows an enquiry was made.</summary>
        NoEnquiry,

        /// <summary>At least one expected owner is still outstanding.</summary>
        Incomplete,

        /// <summary>Every expected owner has a response or is marked not applicable.</summary>
        Complete,
    }

    /// <summary>One asset owner on the checklist.</summary>
    public sealed class BydaRow
    {
        public string Authority { get; set; } = "";
        public string? Assets { get; set; }
        public string? Sequence { get; set; }
        public string? Phone { get; set; }

        /// <summary>The status BYDA showed when the confirmation was copied.</summary>
        public string? BydaStatus { get; set; }

        public BydaRowState State { get; set; }

        /// <summary>On the office's list of owners expected at every site.</summary>
        public bool Expected { get; set; }

        /// <summary>Listed in the enquiry confirmation.</summary>
        public bool Referred { get; set; }

        public List<BydaResponseFile> Files { get; } = new List<BydaResponseFile>();

        /// <summary>How the files were tied to this owner, and anything the user should check.</summary>
        public string Note { get; set; } = "";

        internal BydaAuthority? Office;
        internal HashSet<string> MatchedBy = new HashSet<string>();
    }

    /// <summary>
    /// The Before You Dig checklist for a site: every asset owner that should have answered,
    /// from the office's standing list and from the enquiry confirmation, against the response
    /// files actually in the folder.
    /// </summary>
    public sealed class BydaChecklist
    {
        private BydaChecklist()
        {
        }

        public List<BydaRow> Rows { get; } = new List<BydaRow>();

        /// <summary>Response files that couldn't be tied to an owner.</summary>
        public List<BydaResponseFile> Unmatched { get; } = new List<BydaResponseFile>();

        public BydaOverall Overall { get; private set; }

        public string? JobNumber { get; private set; }

        /// <summary>The enquiry's date; when the confirmation gave none, the date of the oldest response file.</summary>
        public DateTime? Date { get; private set; }

        /// <summary>True when <see cref="Date"/> came from the files, not from the confirmation.</summary>
        public bool DateFromFiles { get; private set; }

        public int? AgeDays { get; private set; }

        /// <summary>Past the expiry date BYDA gave, or, when it gave none, older than the office's validity period.</summary>
        public bool Stale { get; private set; }

        /// <summary>The day BYDA says the plans stop being current; null when the record doesn't say.</summary>
        public DateTime? Expiry { get; private set; }

        public int ValidDays { get; private set; }

        public int Outstanding => Rows.Count(r => r.State != BydaRowState.Received && r.State != BydaRowState.NotApplicable);

        /// <summary>One line for the top of the window.</summary>
        public string Headline
        {
            get
            {
                switch (Overall)
                {
                    case BydaOverall.NoEnquiry:
                        return "No Before You Dig enquiry is recorded for this drawing";
                    case BydaOverall.Complete:
                        return !Stale ? $"All {Rows.Count(r => r.State == BydaRowState.Received)} responses received"
                            : Expiry is DateTime expired ? $"All responses received, but the plans expired on {Day(expired)}"
                            : $"All responses received, but the enquiry is {AgeDays} days old";
                    default:
                        int waiting = Rows.Count(r => r.State == BydaRowState.Waiting);
                        int other = Outstanding - waiting;
                        var parts = new List<string>();
                        if (waiting > 0)
                        {
                            parts.Add($"waiting on {waiting} of {Rows.Count(r => r.Referred)} authorities");
                        }

                        if (other > 0)
                        {
                            parts.Add($"{other} expected {(other == 1 ? "authority has" : "authorities have")} no response");
                        }

                        string text = string.Join("; ", parts);
                        return char.ToUpperInvariant(text[0]) + text.Substring(1);
                }
            }
        }

        /// <summary>The line under the headline: job, date and age.</summary>
        public string Detail
        {
            get
            {
                var parts = new List<string>();
                if (!string.IsNullOrEmpty(JobNumber))
                {
                    parts.Add("Job " + JobNumber);
                }

                if (Date is DateTime date)
                {
                    string label = DateFromFiles ? "oldest response file" : "enquiry";
                    parts.Add($"{label} {Day(date)} ({AgeDays} days ago)");
                }

                if (Expiry is DateTime expiry)
                {
                    parts.Add(Stale ? $"plans expired on {Day(expiry)}: lodge a new enquiry" : $"plans expire on {Day(expiry)}");
                }
                else if (Stale)
                {
                    parts.Add($"plans are treated as current for {ValidDays} days: lodge a new enquiry");
                }

                if (Unmatched.Count > 0)
                {
                    parts.Add($"{Unmatched.Count} {(Unmatched.Count == 1 ? "file isn't" : "files aren't")} matched to an authority");
                }

                return string.Join("  ·  ", parts);
            }
        }

        private static string Day(DateTime date) => date.ToString("d MMM yyyy", CultureInfo.InvariantCulture);

        public static BydaChecklist Build(BydaSettings settings, BydaChecklistFile? record, IReadOnlyList<BydaResponseFile>? files, DateTime today)
        {
            var list = new BydaChecklist { ValidDays = settings.ValidDays, JobNumber = record?.JobNumber };
            files ??= new List<BydaResponseFile>();
            List<BydaReferral> referrals = record?.Referrals ?? new List<BydaReferral>();
            bool hasConfirmation = referrals.Count > 0;

            // --- rows: one per referral, then the office's owners BYDA didn't refer to
            var officeUsed = new Dictionary<BydaAuthority, int>();
            foreach (BydaReferral referral in referrals)
            {
                BydaAuthority? office = OfficeFor(settings, referral.Authority);
                if (office != null)
                {
                    officeUsed[office] = officeUsed.TryGetValue(office, out int n) ? n + 1 : 1;
                }

                list.Rows.Add(new BydaRow
                {
                    Authority = referral.Authority,
                    Assets = office?.Assets,
                    Sequence = referral.Sequence,
                    Phone = referral.Phone,
                    BydaStatus = referral.Status,
                    Expected = office != null,
                    Referred = true,
                    Office = office,
                });
            }

            foreach (BydaAuthority office in settings.Authorities)
            {
                if (!officeUsed.ContainsKey(office) && !string.IsNullOrWhiteSpace(office.Name))
                {
                    list.Rows.Add(new BydaRow { Authority = office.Name, Assets = office.Assets, Expected = true, Office = office });
                }
            }

            // --- files to rows
            foreach (BydaResponseFile file in files)
            {
                bool matched = false;
                if (record != null && AssignedTo(record, file) is string assignee)
                {
                    BydaRow? row = list.Rows.FirstOrDefault(r => string.Equals(r.Authority, assignee, StringComparison.OrdinalIgnoreCase));
                    if (row == null)
                    {
                        // Assigned to an owner on neither list: it still belongs on the checklist.
                        row = new BydaRow { Authority = assignee };
                        list.Rows.Add(row);
                    }

                    row.Files.Add(file);
                    row.MatchedBy.Add("assigned by hand");
                    continue;
                }

                // A referral ID in the path settles it.
                var numbers = new HashSet<string>(Regex.Matches(file.RelativePath, @"\d{6,12}").Cast<Match>().Select(m => m.Value));
                foreach (BydaRow row in list.Rows.Where(r => r.Sequence != null && numbers.Contains(r.Sequence)))
                {
                    row.Files.Add(file);
                    row.MatchedBy.Add("matched by referral ID");
                    matched = true;
                }

                if (matched)
                {
                    continue;
                }

                string path = Squash(file.RelativePath);
                foreach (BydaRow row in list.Rows)
                {
                    // Two referrals for one office entry (two councils): the entry's own words
                    // ("council") can't tell them apart, so only each referral's name counts.
                    bool officeWords = row.Office != null && (!row.Referred || officeUsed[row.Office] == 1);
                    if (NameWords(row, officeWords).Any(w => path.Contains(w)))
                    {
                        row.Files.Add(file);
                        row.MatchedBy.Add("matched by name");
                        matched = true;
                    }
                }

                if (!matched)
                {
                    list.Unmatched.Add(file);
                }
            }

            // --- states
            foreach (BydaRow row in list.Rows)
            {
                string? reason = null;
                bool notApplicable = record != null && record.NotApplicable.TryGetValue(row.Authority, out reason);
                if (row.Files.Count > 0)
                {
                    row.State = BydaRowState.Received;
                    row.Note = string.Join(", ", row.MatchedBy.OrderBy(s => s));
                }
                else if (notApplicable)
                {
                    row.State = BydaRowState.NotApplicable;
                    row.Note = string.IsNullOrWhiteSpace(reason) ? "Marked not applicable" : "Not applicable: " + reason;
                }
                else if (row.Referred)
                {
                    row.State = BydaRowState.Waiting;
                    row.Note = IsReceivedStatus(row.BydaStatus)
                        ? $"BYDA showed \"{row.BydaStatus}\", but no file from them is in the responses"
                        : "No response file yet";
                }
                else if (hasConfirmation)
                {
                    row.State = BydaRowState.NotReferred;
                    row.Note = "Not on the BYDA confirmation: ask them directly, or mark not applicable";
                }
                else
                {
                    row.State = BydaRowState.NothingFound;
                    row.Note = files.Count > 0 ? "No response file found" : "";
                }
            }

            // --- overall
            bool anything = hasConfirmation || files.Count > 0;
            list.Overall = !anything ? BydaOverall.NoEnquiry
                : list.Outstanding > 0 ? BydaOverall.Incomplete
                : BydaOverall.Complete;

            list.Date = record?.EnquiryDateValue;
            if (list.Date == null && files.Count > 0)
            {
                list.Date = files.Min(f => f.Modified).Date;
                list.DateFromFiles = true;
            }

            if (list.Date is DateTime date)
            {
                list.AgeDays = Math.Max(0, (int)(today.Date - date.Date).TotalDays);
                list.Stale = settings.ValidDays > 0 && list.AgeDays > settings.ValidDays;
            }

            // BYDA's own expiry date, when the record has it, overrides the office's rule of thumb.
            list.Expiry = record?.ExpiryDateValue;
            if (list.Expiry is DateTime expiry)
            {
                list.Stale = today.Date > expiry.Date;
            }

            return list;
        }

        /// <summary>The authority a file was assigned to by hand: by its own path, or by a folder it is in.</summary>
        private static string? AssignedTo(BydaChecklistFile record, BydaResponseFile file)
        {
            if (record.Assigned.Count == 0)
            {
                return null;
            }

            string path = file.RelativePath;
            while (true)
            {
                if (record.Assigned.TryGetValue(path, out string? authority))
                {
                    return authority;
                }

                int slash = path.LastIndexOf('/');
                if (slash < 0)
                {
                    return null;
                }

                path = path.Substring(0, slash);
            }
        }

        /// <summary>The office entry for the name BYDA uses: the one whose longest identifying word is in it.</summary>
        private static BydaAuthority? OfficeFor(BydaSettings settings, string bydaName)
        {
            string name = Squash(bydaName);
            BydaAuthority? best = null;
            int bestLength = 0;
            foreach (BydaAuthority office in settings.Authorities)
            {
                foreach (string word in OfficeWords(office))
                {
                    if (word.Length > bestLength && name.Contains(word))
                    {
                        best = office;
                        bestLength = word.Length;
                    }
                }
            }

            return best;
        }

        private static IEnumerable<string> OfficeWords(BydaAuthority office) =>
            new[] { office.Name }.Concat(office.Match ?? new List<string>()).Select(Squash).Where(w => w.Length >= 3);

        private static readonly HashSet<string> Generic = new HashSet<string>
        {
            "the", "and", "of", "city", "council", "shire", "town", "municipality", "municipal", "regional",
            "pty", "ltd", "limited", "inc", "australia", "australian", "corporation", "corp", "group", "company",
            "services", "service", "department", "dept", "state", "government", "networks", "network", "assets",
            "tas", "tasmania", "vic", "victoria", "nsw", "qld", "queensland", "south", "north", "east", "west",
            "western", "northern", "southern", "eastern", "national", "water", "gas", "power", "energy", "electricity",
        };

        /// <summary>
        /// The strings that tie a file path to a row: the whole name, the first word of the name
        /// that isn't a general one ("Hobart" in "Hobart City Council"), and optionally the
        /// office entry's identifying words.
        /// </summary>
        private static IEnumerable<string> NameWords(BydaRow row, bool officeWords)
        {
            string whole = Squash(row.Authority);
            if (whole.Length >= 4)
            {
                yield return whole;
            }

            if (row.Referred)
            {
                string? first = Tokens(row.Authority).FirstOrDefault(t => t.Length >= 4 && !Generic.Contains(t));
                if (first != null)
                {
                    yield return first;
                }
            }

            if (officeWords && row.Office != null)
            {
                foreach (string word in OfficeWords(row.Office))
                {
                    yield return word;
                }
            }
        }

        private static bool IsReceivedStatus(string? status) =>
            status != null && Regex.IsMatch(status, "received|responded|response sent|complete", RegexOptions.IgnoreCase);

        private static IEnumerable<string> Tokens(string text) =>
            Regex.Split(text.ToLowerInvariant(), "[^a-z0-9]+").Where(t => t.Length > 0);

        /// <summary>Lower case letters and digits only, so "Tas Water", "TasWater" and "tas_water" compare equal.</summary>
        internal static string Squash(string text)
        {
            var sb = new StringBuilder(text.Length);
            foreach (char c in text)
            {
                if (char.IsLetterOrDigit(c))
                {
                    sb.Append(char.ToLowerInvariant(c));
                }
            }

            return sb.ToString();
        }
    }
}
