using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace CsdBridge.Core.Byda
{
    /// <summary>An asset owner the office expects to hear from at every site.</summary>
    public sealed class BydaAuthority
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = "";

        /// <summary>What they own, for the checklist: "Water, sewer".</summary>
        [JsonPropertyName("assets")]
        public string? Assets { get; set; }

        /// <summary>
        /// Other words that identify this owner in the name BYDA uses for it, or in the name of
        /// a response file or folder ("aurora" for TasNetworks). The name itself always counts.
        /// </summary>
        [JsonPropertyName("match")]
        public List<string> Match { get; set; } = new List<string>();
    }

    /// <summary>The office's Before You Dig settings (byda-authorities.json).</summary>
    public sealed class BydaSettings
    {
        /// <summary>How long an enquiry's plans are treated as current, in days.</summary>
        [JsonPropertyName("valid_days")]
        public int ValidDays { get; set; } = 30;

        /// <summary>The asset owners expected at every site, whether or not BYDA refers the enquiry to them.</summary>
        [JsonPropertyName("authorities")]
        public List<BydaAuthority> Authorities { get; set; } = new List<BydaAuthority>();

        internal static JsonSerializerOptions JsonOptions { get; } = new JsonSerializerOptions
        {
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = true,
        };

        public static BydaSettings Load(string path) =>
            JsonSerializer.Deserialize<BydaSettings>(File.ReadAllText(path), JsonOptions)
            ?? throw new InvalidDataException($"{path} is empty.");
    }

    /// <summary>One asset owner BYDA sent the enquiry to.</summary>
    public sealed class BydaReferral
    {
        /// <summary>BYDA's referral ID for this owner (the "Seq. no").</summary>
        [JsonPropertyName("sequence")]
        public string Sequence { get; set; } = "";

        [JsonPropertyName("authority")]
        public string Authority { get; set; } = "";

        [JsonPropertyName("phone")]
        public string? Phone { get; set; }

        /// <summary>The status BYDA showed when the confirmation was copied ("Notified", "Received", "Waiting").</summary>
        [JsonPropertyName("status")]
        public string? Status { get; set; }
    }

    /// <summary>
    /// What a BYDA enquiry confirmation says: the job number, the date, and the asset owners
    /// the enquiry was referred to. Read from the text of the confirmation email or sheet.
    /// </summary>
    public sealed class BydaConfirmation
    {
        public string? JobNumber { get; set; }
        public DateTime? EnquiryDate { get; set; }
        public List<BydaReferral> Referrals { get; } = new List<BydaReferral>();

        private static readonly Regex Sequence = new Regex(@"^\d{6,12}$");
        private static readonly Regex Phone = new Regex(@"^\(?\+?\d[\d\s()\-]{4,16}\d$");
        private static readonly Regex StatusWord = new Regex(
            @"^(notified|received|waiting|pending|responded|response sent|complete|completed|sent|overdue|no response|not affected)$",
            RegexOptions.IgnoreCase);

        // "123456789 Telstra VICTAS 1800 653 935 NOTIFIED": one row copied with single spaces.
        private static readonly Regex Row = new Regex(
            @"^\s*(?<seq>\d{6,12})\s+(?<name>.+?)" +
            @"(?:\s+(?<phone>\(?\+?\d[\d()\-]*(?:\s[\d()\-]+)*(?<=\d)))?" +   // no nested optional repeats: they backtrack forever on a long digit run
            @"(?:\s+(?<status>notified|received|waiting|pending|responded|response sent|completed?|sent|overdue|no response|not affected))?\s*$",
            RegexOptions.IgnoreCase);

        private static readonly Regex Job = new Regex(
            @"\b(?:job|enquiry)\s*(?:no\.?|number|id|#)?\s*[:#]?\s*(\d{6,10})\b", RegexOptions.IgnoreCase);

        private static readonly Regex Date = new Regex(@"\b(\d{1,2})[/.\-](\d{1,2})[/.\-](\d{4})\b");
        private static readonly Regex DateLabel = new Regex(@"\b(enquiry date|date of enquiry|lodged|issue date|date)\b", RegexOptions.IgnoreCase);

        /// <summary>
        /// Reads the table of asset owners out of copied confirmation text. A row is a referral ID
        /// (6 to 12 digits), the owner's name, and usually a phone number and a status. The cells
        /// may be separated by tabs, by runs of spaces, by single spaces, or sit one per line,
        /// depending on where the text was copied from.
        /// </summary>
        public static BydaConfirmation Parse(string? text)
        {
            var result = new BydaConfirmation();
            if (string.IsNullOrWhiteSpace(text))
            {
                return result;
            }

            string[] lines = text!.Replace("\r", "").Split('\n');
            Match job = Job.Match(text);
            if (job.Success)
            {
                result.JobNumber = job.Groups[1].Value;
            }

            result.EnquiryDate = FindDate(lines);

            // Cells in reading order; a line with no tabs or wide gaps is one cell.
            var cells = new List<string>();
            foreach (string line in lines)
            {
                foreach (string cell in Regex.Split(line, @"\t|\s{2,}"))
                {
                    string c = cell.Trim();
                    if (c.Length > 0)
                    {
                        cells.Add(c);
                    }
                }
            }

            var seen = new HashSet<string>();
            for (int i = 0; i < cells.Count; i++)
            {
                BydaReferral? referral = null;
                if (Sequence.IsMatch(cells[i]) && i + 1 < cells.Count && IsName(cells[i + 1]))
                {
                    referral = new BydaReferral { Sequence = cells[i], Authority = cells[i + 1] };
                    int next = i + 2;

                    // A phone number can look like a referral ID (136992): it is one only when a
                    // name follows it.
                    if (next < cells.Count && Phone.IsMatch(cells[next]) && !(next + 1 < cells.Count && IsName(cells[next + 1])))
                    {
                        referral.Phone = cells[next++];
                    }

                    if (next < cells.Count && StatusWord.IsMatch(cells[next]))
                    {
                        referral.Status = cells[next++];
                    }

                    i = next - 1;
                }
                else
                {
                    Match row = Row.Match(cells[i]);
                    if (row.Success && row.Groups["name"].Value.Any(char.IsLetter))
                    {
                        referral = new BydaReferral
                        {
                            Sequence = row.Groups["seq"].Value,
                            Authority = row.Groups["name"].Value.Trim(),
                            Phone = row.Groups["phone"].Success ? row.Groups["phone"].Value.Trim() : null,
                            Status = row.Groups["status"].Success ? row.Groups["status"].Value.Trim() : null,
                        };
                    }
                }

                // The job number can look like a row ("12345678 Job number"): it is not a referral.
                if (referral != null && referral.Sequence != result.JobNumber && seen.Add(referral.Sequence))
                {
                    result.Referrals.Add(referral);
                }
            }

            return result;
        }

        private static bool IsName(string cell) =>
            cell.Any(char.IsLetter) && !Phone.IsMatch(cell) && !StatusWord.IsMatch(cell);

        /// <summary>The date on a line that names it as the enquiry's date, else the first date in the text. Day first.</summary>
        private static DateTime? FindDate(string[] lines)
        {
            DateTime? first = null;
            for (int i = 0; i < lines.Length; i++)
            {
                foreach (Match m in Date.Matches(lines[i]))
                {
                    if (!DateTime.TryParseExact(
                        $"{m.Groups[1].Value}/{m.Groups[2].Value}/{m.Groups[3].Value}", "d/M/yyyy",
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime date))
                    {
                        continue;
                    }

                    // The label is on the same line, or on the line above when cells are one per line.
                    if (DateLabel.IsMatch(lines[i]) || (i > 0 && DateLabel.IsMatch(lines[i - 1]) && !Date.IsMatch(lines[i - 1])))
                    {
                        return date;
                    }

                    first ??= date;
                }
            }

            return first;
        }
    }
}
