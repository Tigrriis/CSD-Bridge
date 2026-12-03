using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokens;

namespace CsdBridge.Core.Byda
{
    /// <summary>One of an asset owner's files inside the combined responses PDF.</summary>
    public sealed class BydaPdfFile
    {
        /// <summary>The owner's name for it ("ASSET 261100001.pdf"), or "Response Body" for their email.</summary>
        public string Name { get; set; } = "";

        public int FirstPage { get; set; }
        public int LastPage { get; set; }
    }

    /// <summary>A page among the responses that isn't (yet) a plan with a position.</summary>
    public sealed class BydaPdfPage
    {
        public string PdfPath { get; set; } = "";

        /// <summary>The page, counting from 1.</summary>
        public int Page { get; set; }

        public string Authority { get; set; } = "";
        public string? ReferralId { get; set; }
        public string FileName { get; set; } = "";
        public double WidthPoints { get; set; }
        public double HeightPoints { get; set; }
    }

    /// <summary>One asset owner's part of the combined responses PDF.</summary>
    public sealed class BydaPdfSection
    {
        public string Authority { get; set; } = "";
        public string ReferralId { get; set; } = "";
        public string? Phone { get; set; }

        /// <summary>The status on the PDF's first page ("Received").</summary>
        public string? Status { get; set; }

        /// <summary>When BYDA got the response, as the PDF words it; null when there is none yet.</summary>
        public string? Received { get; set; }

        /// <summary>The page the owner's part starts on.</summary>
        public int Page { get; set; }

        public List<BydaPdfFile> Files { get; } = new List<BydaPdfFile>();
    }

    /// <summary>
    /// What a Before You Dig responses PDF holds. BYDA's "download as PDF" puts every asset
    /// owner's response into one file: a first page listing the owners and whether each has
    /// answered, then for each owner a page naming its files, followed by the files themselves
    /// with their coordinates and layers intact. So the one PDF answers both questions: who has
    /// responded, and where each plan goes.
    ///
    /// Any other PDF (an owner's plan on its own) reads too: no owners, but its plans are found.
    /// </summary>
    public sealed class BydaResponsePdf
    {
        private BydaResponsePdf(string path)
        {
            Path = path;
        }

        public string Path { get; }
        public int PageCount { get; private set; }

        public string? JobNumber { get; private set; }

        /// <summary>The site's address as lodged.</summary>
        public string? Address { get; private set; }

        public DateTime? EnquiryDate { get; private set; }

        /// <summary>The day the plans stop being current, as BYDA states it.</summary>
        public DateTime? ExpiryDate { get; private set; }

        /// <summary>When BYDA made the PDF: responses that arrived later are not in it.</summary>
        public DateTime? Created { get; private set; }

        /// <summary>The asset owners, in the PDF's order. Empty when this isn't BYDA's combined PDF.</summary>
        public List<BydaPdfSection> Sections { get; } = new List<BydaPdfSection>();

        /// <summary>The plan pages whose position on the ground could be worked out.</summary>
        public List<BydaPlan> Plans { get; } = new List<BydaPlan>();

        /// <summary>
        /// The asset owners' other pages: no position could be read from them, but a plan among
        /// them may still be placed by its property boundaries (<see cref="BydaPlanMatching"/>).
        /// </summary>
        public List<BydaPdfPage> Unplaced { get; } = new List<BydaPdfPage>();

        /// <summary>True for BYDA's combined PDF; false for some other PDF.</summary>
        public bool IsCombined => Sections.Count > 0;

        public static bool IsPdf(string? path) => path != null && path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);

        private static readonly object CacheLock = new object();
        private static readonly Dictionary<string, KeyValuePair<string, BydaResponsePdf>> Cache =
            new Dictionary<string, KeyValuePair<string, BydaResponsePdf>>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Reads the PDF, or returns the last reading when the file hasn't changed since.</summary>
        public static BydaResponsePdf ReadCached(string path)
        {
            var info = new FileInfo(path);
            string stamp = info.Length.ToString(CultureInfo.InvariantCulture) + "/" + info.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture);
            lock (CacheLock)
            {
                if (Cache.TryGetValue(info.FullName, out KeyValuePair<string, BydaResponsePdf> hit) && hit.Key == stamp)
                {
                    return hit.Value;
                }
            }

            BydaResponsePdf pdf = Read(info.FullName);
            lock (CacheLock)
            {
                if (Cache.Count > 20)
                {
                    Cache.Clear();
                }

                Cache[info.FullName] = new KeyValuePair<string, BydaResponsePdf>(stamp, pdf);
            }

            return pdf;
        }

        public static BydaResponsePdf Read(string path)
        {
            var result = new BydaResponsePdf(path);
            using (PdfDocument document = PdfDocument.Open(path))
            {
                result.PageCount = document.NumberOfPages;
                var pages = new List<PageFacts>();
                int endPage = result.PageCount + 1;
                Dictionary<int, string>? statusByPage = null;

                for (int number = 1; number <= result.PageCount; number++)
                {
                    Page page = document.GetPage(number);
                    PdfRectangle box = page.CropBox.Bounds;
                    List<PdfWord> words = page.GetWords()
                        .Select(w => new PdfWord(w.Text, w.BoundingBox.Left, w.BoundingBox.Right, w.BoundingBox.Bottom, w.BoundingBox.Height))
                        .ToList();
                    List<List<string>> lines = Lines(words);
                    var facts = new PageFacts
                    {
                        Number = number,
                        Width = box.Width,
                        Height = box.Height,
                        Left = box.Left,
                        Bottom = box.Bottom,
                        Rotation = page.Rotation.Value,
                        Viewport = Viewport(document, page),
                        Text = string.Join(" ", words.Select(w => w.Text)),
                    };
                    pages.Add(facts);

                    bool ours = lines.Count > 0 && lines[0].Count > 0 && lines[0][0].StartsWith("Job ID", StringComparison.OrdinalIgnoreCase);
                    if (ours && result.JobNumber == null)
                    {
                        Match job = Regex.Match(string.Join(" ", lines[0]), @"Job ID\s*(\d{6,10})", RegexOptions.IgnoreCase);
                        if (job.Success)
                        {
                            result.JobNumber = job.Groups[1].Value;
                        }
                    }

                    if (ours && statusByPage == null && number <= 2 && IsCover(lines))
                    {
                        statusByPage = result.ParseCover(lines);
                    }
                    else if (ours && ParseDivider(lines, number) is BydaPdfSection section)
                    {
                        result.Sections.Add(section);
                    }
                    else if (ours && lines.Any(l => l.Any(c => c.Equals("End of document", StringComparison.OrdinalIgnoreCase))))
                    {
                        endPage = Math.Min(endPage, number);
                    }
                    else if (number <= 4 && result.EnquiryDate == null && facts.Text.IndexOf("Enquiry date", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        // The confirmation sheet, which BYDA puts near the front.
                        BydaConfirmation confirmation = BydaConfirmation.Parse(string.Join("\n", lines.Select(l => string.Join("\t", l))));
                        result.EnquiryDate = confirmation.EnquiryDate;
                        result.JobNumber ??= confirmation.JobNumber;
                    }
                }

                result.Finish(statusByPage, endPage);
                result.Locate(pages);
            }

            return result;
        }

        /// <summary>The asset owners as the checklist's referrals.</summary>
        public List<BydaReferral> Referrals() =>
            Sections.Select(s => new BydaReferral
            {
                Sequence = s.ReferralId,
                Authority = s.Authority,
                Phone = s.Phone,
                Status = s.Status ?? (s.Files.Count > 0 ? "Received" : null),
            }).ToList();

        /// <summary>
        /// The owners' files as the checklist's response files, each under a folder named as
        /// BYDA's zip names it ("261100001 TasWater"), so both kinds of download tie files to
        /// owners the same way.
        /// </summary>
        public List<BydaResponseFile> Files(DateTime modified)
        {
            var files = new List<BydaResponseFile>();
            foreach (BydaPdfSection section in Sections)
            {
                string folder = (section.ReferralId + " " + section.Authority).Replace('/', '-').Replace('\\', '-').Trim();
                foreach (BydaPdfFile file in section.Files)
                {
                    files.Add(new BydaResponseFile(folder + "/" + file.Name.Replace('/', '-').Replace('\\', '-'), 0, modified)
                    {
                        FirstPage = file.FirstPage,
                        LastPage = file.LastPage,
                    });
                }
            }

            return files;
        }

        // ------------------------------------------------------------------ text

        internal readonly struct PdfWord
        {
            public PdfWord(string text, double left, double right, double bottom, double height)
            {
                Text = text;
                Left = left;
                Right = right;
                Bottom = bottom;
                Height = height;
            }

            public string Text { get; }
            public double Left { get; }
            public double Right { get; }
            public double Bottom { get; }
            public double Height { get; }
        }

        /// <summary>
        /// The page's words as lines, top to bottom, each line split into cells where there is a
        /// wide gap (a table's columns). Words are on one line when their bottoms are level.
        /// </summary>
        internal static List<List<string>> Lines(IEnumerable<PdfWord> words)
        {
            var rows = new List<List<PdfWord>>();
            foreach (PdfWord word in words.Where(w => !string.IsNullOrWhiteSpace(w.Text)).OrderByDescending(w => w.Bottom))
            {
                List<PdfWord>? row = rows.Count > 0 ? rows[rows.Count - 1] : null;
                if (row != null && Math.Abs(row[0].Bottom - word.Bottom) <= Math.Max(2, 0.35 * Math.Max(row[0].Height, word.Height)))
                {
                    row.Add(word);
                }
                else
                {
                    rows.Add(new List<PdfWord> { word });
                }
            }

            var lines = new List<List<string>>();
            foreach (List<PdfWord> row in rows)
            {
                row.Sort((a, b) => a.Left.CompareTo(b.Left));
                double height = Math.Max(4, row.Max(w => w.Height));
                var cells = new List<string>();
                var cell = new List<string>();
                double right = double.NaN;
                foreach (PdfWord word in row)
                {
                    if (cell.Count > 0 && word.Left - right > 1.5 * height)
                    {
                        cells.Add(string.Join(" ", cell));
                        cell.Clear();
                    }

                    cell.Add(word.Text.Trim());
                    right = word.Right;
                }

                cells.Add(string.Join(" ", cell));
                lines.Add(cells);
            }

            return lines;
        }

        internal static bool IsCover(IReadOnlyList<IReadOnlyList<string>> lines) =>
            lines.Any(l => l.Any(c => c.Equals("Authority", StringComparison.OrdinalIgnoreCase)) && l.Any(c => c.Equals("Page", StringComparison.OrdinalIgnoreCase)));

        private static readonly string[] DateFormats = { "d MMM yyyy", "d MMMM yyyy", "d/M/yyyy", "d-M-yyyy" };

        /// <summary>
        /// Reads the first page: the address, the expiry date, and each owner's status. The
        /// statuses come back by the page each owner's part starts on, which is how they are
        /// tied to the owners (a long name can wrap, a page number can't).
        /// </summary>
        internal Dictionary<int, string> ParseCover(IReadOnlyList<IReadOnlyList<string>> lines)
        {
            var statusByPage = new Dictionary<int, string>();
            bool table = false;
            for (int i = 0; i < lines.Count; i++)
            {
                IReadOnlyList<string> cells = lines[i];
                string first = cells.Count > 0 ? cells[0] : "";
                if (first.StartsWith("Created for", StringComparison.OrdinalIgnoreCase))
                {
                    Created ??= CreatedDate(string.Join(" ", cells));
                    continue;
                }

                if (!table)
                {
                    if (cells.Any(c => c.Equals("Authority", StringComparison.OrdinalIgnoreCase)) && cells.Any(c => c.Equals("Page", StringComparison.OrdinalIgnoreCase)))
                    {
                        table = true;
                    }
                    else if (first.StartsWith("Job dates", StringComparison.OrdinalIgnoreCase) && i > 0 && Address == null)
                    {
                        string above = string.Join(" ", lines[i - 1]);
                        if (above.Any(char.IsLetter) && !Regex.IsMatch(above, "responses? received|received \\d+ of", RegexOptions.IgnoreCase))
                        {
                            Address = above;
                        }
                    }
                    else if (first.StartsWith("These plans expire", StringComparison.OrdinalIgnoreCase) && i + 1 < lines.Count && ExpiryDate == null)
                    {
                        // The date is under the label, or after it on the same line.
                        string value = cells.Count > 1 ? cells[1] : string.Join(" ", lines[i + 1]);
                        if (DateTime.TryParseExact(value.Trim(), DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime expiry))
                        {
                            ExpiryDate = expiry;
                        }
                    }

                    continue;
                }

                if (cells.Count >= 3 && int.TryParse(cells[cells.Count - 1], NumberStyles.None, CultureInfo.InvariantCulture, out int page))
                {
                    statusByPage[page] = cells[cells.Count - 2];
                }
            }

            return statusByPage;
        }

        private static DateTime? CreatedDate(string line)
        {
            Match m = Regex.Match(line, @"(\d{1,2}) ([A-Za-z]+) (\d{4})");
            return m.Success && DateTime.TryParseExact(m.Value, new[] { "d MMMM yyyy", "d MMM yyyy" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime date)
                ? date
                : (DateTime?)null;
        }

        private static readonly Regex ReferralId = new Regex(@"^\d{6,12}$");

        /// <summary>
        /// Reads the page that starts an owner's part: its name, referral ID and phone, when its
        /// response arrived, and its files with the page each starts on. Null when the page isn't one.
        /// </summary>
        internal static BydaPdfSection? ParseDivider(IReadOnlyList<IReadOnlyList<string>> lines, int pageNumber)
        {
            int label = -1;
            for (int i = 1; i < lines.Count && label < 0; i++)
            {
                if (lines[i].Any(c => c.Equals("Referral", StringComparison.OrdinalIgnoreCase)))
                {
                    label = i;
                }
            }

            if (label < 0 || !lines.Any(l => l.Count > 0 && l[0].StartsWith("Responses from this member", StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }

            var section = new BydaPdfSection
            {
                Page = pageNumber,
                Authority = string.Join(" ", lines.Skip(1).Take(label - 1).Select(l => string.Join(" ", l))).Trim(),
            };

            bool table = false;
            for (int i = label + 1; i < lines.Count; i++)
            {
                IReadOnlyList<string> cells = lines[i];
                string first = cells[0];
                if (first.StartsWith("Created for", StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }

                if (section.ReferralId.Length == 0)
                {
                    int at = -1;
                    for (int c = 0; c < cells.Count && at < 0; c++)
                    {
                        if (ReferralId.IsMatch(cells[c].Replace(" ", "")))
                        {
                            at = c;
                        }
                    }

                    if (at >= 0)
                    {
                        section.ReferralId = cells[at].Replace(" ", "");
                        section.Phone = cells.Where((c, index) => index != at && c.Any(char.IsDigit)).FirstOrDefault();
                    }

                    continue;
                }

                if (first.StartsWith("Response received", StringComparison.OrdinalIgnoreCase))
                {
                    string when = string.Join(" ", cells).Substring("Response received".Length).Trim();
                    section.Received = when.Length > 0 ? when : "yes";
                }
                else if (first.Equals("File name", StringComparison.OrdinalIgnoreCase))
                {
                    table = true;
                }
                else if (table)
                {
                    string name;
                    string number;
                    if (cells.Count >= 2)
                    {
                        name = string.Join(" ", cells.Take(cells.Count - 1));
                        number = cells[cells.Count - 1];
                    }
                    else
                    {
                        Match m = Regex.Match(first, @"^(.*\S)\s+(\d+)$");
                        name = m.Success ? m.Groups[1].Value : first;
                        number = m.Success ? m.Groups[2].Value : "";
                    }

                    if (int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out int page) && page > pageNumber)
                    {
                        section.Files.Add(new BydaPdfFile { Name = name, FirstPage = page, LastPage = page });
                    }
                    else if (section.Files.Count > 0 && cells.Count == 1)
                    {
                        // A long file name that wrapped onto a second line.
                        section.Files[section.Files.Count - 1].Name += " " + first;
                    }
                }
            }

            return section.ReferralId.Length > 0 && section.Authority.Length > 0 ? section : null;
        }

        /// <summary>Gives each owner its status and each file its last page.</summary>
        private void Finish(Dictionary<int, string>? statusByPage, int endPage)
        {
            List<int> starts = Sections.Select(s => s.Page).Concat(new[] { endPage }).OrderBy(p => p).ToList();
            foreach (BydaPdfSection section in Sections)
            {
                if (statusByPage != null && statusByPage.TryGetValue(section.Page, out string? status))
                {
                    section.Status = status;
                }

                int sectionEnd = starts.First(p => p > section.Page) - 1;
                List<BydaPdfFile> files = section.Files.OrderBy(f => f.FirstPage).ToList();
                for (int i = 0; i < files.Count; i++)
                {
                    int last = i + 1 < files.Count ? files[i + 1].FirstPage - 1 : sectionEnd;
                    files[i].LastPage = Math.Max(files[i].FirstPage, Math.Min(last, PageCount));
                }
            }
        }

        // ------------------------------------------------------------------ plans

        private sealed class PageFacts
        {
            public int Number;
            public double Width, Height, Left, Bottom;
            public int Rotation;
            public string Text = "";
            public ViewportFacts? Viewport;
        }

        private sealed class ViewportFacts
        {
            public double[] BBox = new double[0];
            public double[] Gpts = new double[0];
            public double[]? Lpts;
            public string? Wkt;
        }

        private void Locate(List<PageFacts> pages)
        {
            string ownName = System.IO.Path.GetFileName(Path);
            foreach (PageFacts page in pages)
            {
                BydaPdfSection? section = Sections.LastOrDefault(s => s.Page < page.Number && s.Files.Any(f => f.FirstPage <= page.Number && page.Number <= f.LastPage));
                BydaPdfFile? file = section?.Files.LastOrDefault(f => f.FirstPage <= page.Number && page.Number <= f.LastPage);
                string fileName = file?.Name ?? (IsCombined ? "" : ownName);

                // A page BYDA turned is left alone: nothing seen so far is, and guessing which
                // way the coordinates then run would put a plan in the wrong place.
                if (page.Rotation != 0)
                {
                    continue;
                }

                BydaPlan? plan = null;
                if (page.Viewport is ViewportFacts vp)
                {
                    double[] bbox = { vp.BBox[0] - page.Left, vp.BBox[1] - page.Bottom, vp.BBox[2] - page.Left, vp.BBox[3] - page.Bottom };
                    plan = BydaGeoref.FromViewport(bbox, vp.Gpts, vp.Lpts, vp.Wkt, page.Width, page.Height, BydaGeoref.StatedScales(page.Text));
                }

                plan ??= BydaGeoref.FromTasNetworksSheet(fileName, page.Width, page.Height);
                if (plan == null)
                {
                    // BYDA's own pages (the index, the dividers) and the owners' emails aren't plans.
                    if (!IsCombined || (file != null && !file.Name.Equals("Response Body", StringComparison.OrdinalIgnoreCase)))
                    {
                        Unplaced.Add(new BydaPdfPage
                        {
                            PdfPath = Path,
                            Page = page.Number,
                            Authority = section?.Authority ?? "",
                            ReferralId = section?.ReferralId,
                            FileName = fileName,
                            WidthPoints = page.Width,
                            HeightPoints = page.Height,
                        });
                    }

                    continue;
                }

                plan.PdfPath = Path;
                plan.Page = page.Number;
                plan.Authority = section?.Authority ?? "";
                plan.ReferralId = section?.ReferralId;
                plan.FileName = fileName;
                Plans.Add(plan);
            }
        }

        /// <summary>The page's largest map viewport that carries coordinates, or null.</summary>
        private static ViewportFacts? Viewport(PdfDocument document, Page page)
        {
            try
            {
                if (!page.Dictionary.TryGet(NameToken.Create("VP"), out IToken? token) || !(Resolve(document, token) is ArrayToken viewports))
                {
                    return null;
                }

                ViewportFacts? best = null;
                double bestArea = 0;
                foreach (IToken item in viewports.Data)
                {
                    if (!(Resolve(document, item) is DictionaryToken viewport)
                        || !(Get(document, viewport, "Measure") is DictionaryToken measure)
                        || !(Get(document, measure, "Subtype") is NameToken subtype) || subtype.Data != "GEO")
                    {
                        continue;
                    }

                    double[]? bbox = Numbers(document, Get(document, viewport, "BBox"));
                    double[]? gpts = Numbers(document, Get(document, measure, "GPTS"));
                    if (bbox == null || bbox.Length != 4 || gpts == null)
                    {
                        continue;
                    }

                    double area = Math.Abs((bbox[2] - bbox[0]) * (bbox[3] - bbox[1]));
                    if (area > bestArea)
                    {
                        bestArea = area;
                        best = new ViewportFacts
                        {
                            BBox = bbox,
                            Gpts = gpts,
                            Lpts = Numbers(document, Get(document, measure, "LPTS")),
                            Wkt = Get(document, measure, "GCS") is DictionaryToken gcs ? Text(Get(document, gcs, "WKT")) : null,
                        };
                    }
                }

                return best;
            }
            catch (Exception)
            {
                // A viewport this can't read is the same as none: the page just isn't placed.
                return null;
            }
        }

        private static IToken? Get(PdfDocument document, DictionaryToken dictionary, string key) =>
            dictionary.TryGet(NameToken.Create(key), out IToken? value) ? Resolve(document, value) : null;

        private static IToken Resolve(PdfDocument document, IToken token)
        {
            for (int i = 0; i < 10 && token is IndirectReferenceToken reference; i++)
            {
                token = document.Structure.GetObject(reference.Data).Data;
            }

            return token;
        }

        private static double[]? Numbers(PdfDocument document, IToken? token)
        {
            if (!(token is ArrayToken array))
            {
                return null;
            }

            var numbers = new double[array.Data.Count];
            for (int i = 0; i < numbers.Length; i++)
            {
                if (!(Resolve(document, array.Data[i]) is NumericToken number))
                {
                    return null;
                }

                numbers[i] = number.Double;
            }

            return numbers;
        }

        private static string? Text(IToken? token) =>
            token is StringToken s ? s.Data : token is HexToken h ? h.Data : null;
    }
}
