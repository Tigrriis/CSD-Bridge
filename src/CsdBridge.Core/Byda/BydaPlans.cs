using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace CsdBridge.Core.Byda
{
    /// <summary>Finds the plans that can be placed among a site's Before You Dig responses.</summary>
    public static class BydaPlans
    {
        /// <summary>More PDFs than this in a folder and the rest are left unread: the wrong folder was probably chosen.</summary>
        public const int MaxPdfs = 300;

        // BYDA's zip keeps each owner's files in a folder named "261100001 TasWater".
        private static readonly Regex OwnerFolder = new Regex(@"^(\d{6,12})\s+(.+)$");

        /// <summary>
        /// Every plan whose position could be worked out, from BYDA's combined PDF or from every
        /// PDF in a folder of responses (the extracted zip): first the plans that say where they
        /// are, then the ones that could be fitted to those by their property boundaries
        /// (<see cref="BydaPlanMatching"/>, which takes a few seconds the first time). Anything
        /// that couldn't be read is named in <paramref name="problems"/> and otherwise skipped.
        /// </summary>
        public static List<BydaPlan> Locate(string responses, out List<string> problems)
        {
            problems = new List<string>();
            var plans = new List<BydaPlan>();
            var unplaced = new List<BydaPdfPage>();
            if (BydaResponsePdf.IsPdf(responses))
            {
                BydaResponsePdf only = BydaResponsePdf.ReadCached(responses);
                plans.AddRange(only.Plans);
                plans.AddRange(Matched(plans, only.Unplaced, problems));
                return plans;
            }

            if (!Directory.Exists(responses))
            {
                problems.Add(BydaResponses.IsZip(responses)
                    ? "Plans can't be placed from inside a zip: extract it, or use BYDA's PDF of the responses."
                    : $"{responses} can't be found.");
                return plans;
            }

            string root = Path.GetFullPath(responses).TrimEnd(Path.DirectorySeparatorChar);
            var combined = new List<BydaResponsePdf>();
            int read = 0;
            foreach (string file in Directory.EnumerateFiles(root, "*.pdf", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                if (++read > MaxPdfs)
                {
                    problems.Add($"Only the first {MaxPdfs} PDFs were read: is this the right folder?");
                    break;
                }

                BydaResponsePdf pdf;
                try
                {
                    pdf = BydaResponsePdf.ReadCached(file);
                }
                catch (Exception ex)
                {
                    problems.Add($"{file.Substring(root.Length + 1)} couldn't be read ({ex.Message}).");
                    continue;
                }

                if (pdf.IsCombined)
                {
                    combined.Add(pdf);
                    continue;
                }

                // The owner is the folder BYDA put the file in.
                string? owner = null, referral = null;
                foreach (string part in file.Substring(root.Length + 1).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                {
                    Match m = OwnerFolder.Match(part);
                    if (m.Success && !part.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
                    {
                        referral = m.Groups[1].Value;
                        owner = m.Groups[2].Value.Trim();
                    }
                }

                foreach (BydaPlan plan in pdf.Plans)
                {
                    plan.Authority = owner ?? plan.Authority;
                    plan.ReferralId = referral ?? plan.ReferralId;
                    plans.Add(plan);
                }

                foreach (BydaPdfPage page in pdf.Unplaced)
                {
                    page.Authority = owner ?? page.Authority;
                    page.ReferralId = referral ?? page.ReferralId;
                    unplaced.Add(page);
                }
            }

            // The combined PDF beside its own extracted files would give every plan twice.
            var extracted = new HashSet<string>(
                plans.Select(p => FileKey(p.FileName, p.ReferralId)).Concat(unplaced.Select(p => FileKey(p.FileName, p.ReferralId))));
            plans.AddRange(combined.SelectMany(c => c.Plans).Where(p => !extracted.Contains(FileKey(p.FileName, p.ReferralId))));
            unplaced.AddRange(combined.SelectMany(c => c.Unplaced).Where(p => !extracted.Contains(FileKey(p.FileName, p.ReferralId))));

            plans.AddRange(Matched(plans, unplaced, problems));
            return plans;
        }

        private static string FileKey(string fileName, string? referral) => (referral ?? "") + "/" + fileName.ToLowerInvariant();

        private static readonly object MatchLock = new object();
        private static string? _matchedFor;
        private static List<BydaPlan> _matched = new List<BydaPlan>();
        private static List<string> _matchProblems = new List<string>();

        /// <summary>
        /// The pages placed by their property boundaries. The last answer is kept, and given
        /// again for as long as the same pages of the same unchanged files are asked about.
        /// </summary>
        private static List<BydaPlan> Matched(List<BydaPlan> located, List<BydaPdfPage> unplaced, List<string> problems)
        {
            var key = new System.Text.StringBuilder();
            foreach (string path in located.Select(p => p.PdfPath).Concat(unplaced.Select(p => p.PdfPath)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var info = new FileInfo(path);
                key.Append(path).Append('|').Append(info.Exists ? info.Length : -1).Append('|').Append(info.Exists ? info.LastWriteTimeUtc.Ticks : 0).Append('\n');
            }

            key.Append(string.Join(",", located.Select(p => p.PdfPath.Length + ":" + p.Page))).Append('\n');
            key.Append(string.Join(",", unplaced.Select(p => p.PdfPath.Length + ":" + p.Page)));

            lock (MatchLock)
            {
                if (_matchedFor != key.ToString())
                {
                    var found = new List<string>();
                    _matched = BydaPlanMatching.Place(located.ToList(), unplaced, found);
                    _matchProblems = found;
                    _matchedFor = key.ToString();
                }

                problems.AddRange(_matchProblems);
                return _matched.ToList();
            }
        }

        /// <summary>A layer name for an owner's plans: "BYDA-TasWater". Characters a layer name can't hold are dropped.</summary>
        public static string LayerFor(string? authority)
        {
            string name = Regex.Replace(authority ?? "", @"[<>/\\"":;?*|=,`']", " ");
            name = Regex.Replace(name, @"\s*\(.*?\)\s*", " ");           // "(Distribution and Transmission)"
            name = Regex.Replace(name, @"\b(Pty|Ltd|Limited)\b\.?", " ", RegexOptions.IgnoreCase);
            name = Regex.Replace(name, @"\s+", " ").Trim();
            if (name.Length > 40)
            {
                name = name.Substring(0, 40).Trim();
            }

            return name.Length == 0 ? "BYDA-Plans" : "BYDA-" + name;
        }
    }
}
