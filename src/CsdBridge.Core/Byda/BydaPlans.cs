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
        /// PDF in a folder of responses (the extracted zip). Anything that couldn't be read is
        /// named in <paramref name="problems"/> and otherwise skipped.
        /// </summary>
        public static List<BydaPlan> Locate(string responses, out List<string> problems)
        {
            problems = new List<string>();
            var plans = new List<BydaPlan>();
            if (BydaResponsePdf.IsPdf(responses))
            {
                plans.AddRange(BydaResponsePdf.ReadCached(responses).Plans);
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
            }

            // The combined PDF beside its own extracted files would give every plan twice.
            foreach (BydaPlan plan in combined.SelectMany(c => c.Plans))
            {
                if (!plans.Any(p => string.Equals(p.FileName, plan.FileName, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(p.ReferralId ?? "", plan.ReferralId ?? "", StringComparison.Ordinal)))
                {
                    plans.Add(plan);
                }
            }

            return plans;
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
