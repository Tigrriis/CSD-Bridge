using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Graphics;
using UglyToad.PdfPig.Tokens;

namespace CsdBridge.Core.Byda
{
    /// <summary>
    /// Places the plans that say nothing about where they are, by their property boundaries.
    ///
    /// Telstra's cable plans carry no coordinates, but they draw the property boundaries (in
    /// red), and a plan that does carry coordinates draws them too, on a layer of its own
    /// (TasWater's "Property Boundary", a council's "Cadastre"). Fitting the one set of lines
    /// to the other (<see cref="BydaLineMatcher"/>) gives the Telstra plan's position.
    ///
    /// A fit is only used when it is convincing; a plan that can't be fitted is left for the
    /// user to place by hand.
    /// </summary>
    public static class BydaPlanMatching
    {
        /// <summary>
        /// Layers that hold property boundaries. ("Water Property Connection" is a pipe, not a
        /// boundary: a name has to say boundary, cadastre or parcel.)
        /// </summary>
        private static readonly Regex CadastreLayer = new Regex(
            @"cadast|parcel|(property|lot|title|land)[ _\-]*boundar", RegexOptions.IgnoreCase);

        private const int MinimumLines = 8;
        private const int MaximumReferences = 2;

        /// <summary>More pages than this without a position and the rest aren't looked at: a response that long is a manual, not plans.</summary>
        public const int MaxPages = 200;

        /// <summary>
        /// The pages among <paramref name="unplaced"/> that could be placed by fitting their
        /// property boundaries to those of a plan in <paramref name="located"/>. Pages that
        /// couldn't are simply not returned; a PDF that can't be read is named in
        /// <paramref name="problems"/>.
        /// </summary>
        public static List<BydaPlan> Place(IReadOnlyList<BydaPlan> located, IReadOnlyList<BydaPdfPage> unplaced, List<string> problems)
        {
            var placed = new List<BydaPlan>();
            if (located.Count == 0 || unplaced.Count == 0)
            {
                return placed;
            }

            var documents = new Dictionary<string, PdfDocument?>(StringComparer.OrdinalIgnoreCase);
            try
            {
                PdfDocument? Open(string path)
                {
                    if (!documents.TryGetValue(path, out PdfDocument? document))
                    {
                        try
                        {
                            document = PdfDocument.Open(path);
                        }
                        catch (Exception ex)
                        {
                            problems.Add($"{System.IO.Path.GetFileName(path)} couldn't be read for its linework ({ex.Message}).");
                        }

                        documents[path] = document;
                    }

                    return document;
                }

                // --- the boundaries to fit to, from the plans that carry coordinates
                var references = new List<Reference>();
                foreach (BydaPlan plan in located)
                {
                    if (plan.Method != BydaPlanMethod.Georeferenced || plan.Frame == null || plan.RotationDegrees != 0)
                    {
                        continue;
                    }

                    Reference? reference = Try(() => ReferenceFrom(Open(plan.PdfPath), plan));
                    if (reference != null)
                    {
                        references.Add(reference);
                    }
                }

                references = references.OrderByDescending(r => r.Length).Take(MaximumReferences).ToList();
                if (references.Count == 0)
                {
                    return placed;
                }

                // --- each page with boundaries of its own, fitted
                var strokes = new Dictionary<BydaPdfPage, Dictionary<string, List<BydaSegment>>>();
                if (unplaced.Count > MaxPages)
                {
                    problems.Add($"Only the first {MaxPages} pages that don't say where they are were looked at for property boundaries.");
                    unplaced = unplaced.Take(MaxPages).ToList();
                }

                foreach (BydaPdfPage page in unplaced)
                {
                    Dictionary<string, List<BydaSegment>>? groups = Try(() => Strokes(Open(page.PdfPath), page.Page));
                    if (groups == null)
                    {
                        continue;
                    }

                    strokes[page] = groups;
                    if (!groups.TryGetValue(Red, out List<BydaSegment>? boundaries) || boundaries.Count < MinimumLines)
                    {
                        continue;
                    }

                    foreach (Reference reference in references)
                    {
                        List<BydaMatchGuess> guesses = BydaLineMatcher.Guesses(
                            (reference.Window[0] + reference.Window[2]) / 2, (reference.Window[1] + reference.Window[3]) / 2, reference.Plan.Zone);
                        BydaLineMatch? match = BydaLineMatcher.Match(reference.Segments, reference.Window, boundaries, guesses);
                        if (match != null && match.Convincing)
                        {
                            placed.Add(PlanFor(page, reference.Plan, match));
                            break;
                        }
                    }
                }

                // --- a file's other pages on the same base: Telstra's "Mains Cable Plan" shows
                // other cables over the same background as its "Cable Plan", without the boundaries.
                foreach (BydaPdfPage page in unplaced)
                {
                    if (placed.Any(p => SamePage(p, page)) || !strokes.TryGetValue(page, out Dictionary<string, List<BydaSegment>>? groups))
                    {
                        continue;
                    }

                    foreach (BydaPlan sibling in placed.Where(p => p.Method == BydaPlanMethod.Matched && SameFile(p, page)).ToList())
                    {
                        BydaPdfPage other = unplaced.First(u => SamePage(sibling, u));
                        if (Math.Abs(other.WidthPoints - page.WidthPoints) < 0.5 && Math.Abs(other.HeightPoints - page.HeightPoints) < 0.5
                            && SameBase(groups, strokes[other]))
                        {
                            placed.Add(new BydaPlan
                            {
                                PdfPath = page.PdfPath,
                                Page = page.Page,
                                Authority = page.Authority,
                                ReferralId = page.ReferralId,
                                FileName = page.FileName,
                                WidthPoints = page.WidthPoints,
                                HeightPoints = page.HeightPoints,
                                Method = BydaPlanMethod.Matched,
                                Datum = sibling.Datum,
                                Zone = sibling.Zone,
                                Easting = sibling.Easting,
                                Northing = sibling.Northing,
                                MetresPerPoint = sibling.MetresPerPoint,
                                RotationDegrees = sibling.RotationDegrees,
                                How = $"Drawn over the same background as page {sibling.Page}",
                                Accuracy = sibling.Accuracy,
                            });
                            break;
                        }
                    }
                }
            }
            finally
            {
                foreach (PdfDocument? document in documents.Values)
                {
                    document?.Dispose();
                }
            }

            return placed.OrderBy(p => p.PdfPath, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Page).ToList();
        }

        private static BydaPlan PlanFor(BydaPdfPage page, BydaPlan reference, BydaLineMatch match)
        {
            string whose = string.IsNullOrWhiteSpace(reference.Authority) ? "another plan" : reference.Authority + "'s plan";
            return new BydaPlan
            {
                PdfPath = page.PdfPath,
                Page = page.Page,
                Authority = page.Authority,
                ReferralId = page.ReferralId,
                FileName = page.FileName,
                WidthPoints = page.WidthPoints,
                HeightPoints = page.HeightPoints,
                Method = BydaPlanMethod.Matched,
                Datum = reference.Datum,
                Zone = reference.Zone,
                Easting = match.Easting,
                Northing = match.Northing,
                MetresPerPoint = match.MetresPerPoint,
                RotationDegrees = match.RotationDegrees,
                How = "Property boundaries fitted to " + whose,
                Accuracy = string.Format(
                    CultureInfo.InvariantCulture,
                    "a few metres ({0:0}% of its boundaries fit within {1} m)",
                    100 * match.Precision, BydaLineMatcher.Tolerance),
            };
        }

        private static bool SamePage(BydaPlan plan, BydaPdfPage page) =>
            plan.Page == page.Page && string.Equals(plan.PdfPath, page.PdfPath, StringComparison.OrdinalIgnoreCase);

        private static bool SameFile(BydaPlan plan, BydaPdfPage page) =>
            string.Equals(plan.PdfPath, page.PdfPath, StringComparison.OrdinalIgnoreCase)
            && string.Equals(plan.FileName, page.FileName, StringComparison.OrdinalIgnoreCase)
            && string.Equals(plan.ReferralId ?? "", page.ReferralId ?? "", StringComparison.Ordinal);

        private static T? Try<T>(Func<T?> read) where T : class
        {
            try
            {
                return read();
            }
            catch (Exception)
            {
                // Linework this can't read is the same as none: the page just isn't used.
                return null;
            }
        }

        // ------------------------------------------------------------------ the linework

        private sealed class Reference
        {
            public BydaPlan Plan = null!;
            public List<BydaSegment> Segments = new List<BydaSegment>();
            public double[] Window = new double[4];
            public double Length;
        }

        /// <summary>The property boundaries on a plan that carries coordinates, in grid metres, within its map frame.</summary>
        private static Reference? ReferenceFrom(PdfDocument? document, BydaPlan plan)
        {
            if (document == null || plan.Frame == null)
            {
                return null;
            }

            Page page = document.GetPage(plan.Page);
            PdfRectangle box = page.CropBox.Bounds;
            var paths = new List<PdfPath>();
            foreach (MarkedContentElement element in page.GetMarkedContents())
            {
                Collect(element, false, paths, 0);
            }

            double[] frame = plan.Frame;
            var reference = new Reference { Plan = plan };
            foreach (BydaSegment s in Segments(paths, box.Left, box.Bottom))
            {
                if (Clip(s, frame, out BydaSegment inside))
                {
                    plan.ToGrid(inside.X1, inside.Y1, out double e1, out double n1);
                    plan.ToGrid(inside.X2, inside.Y2, out double e2, out double n2);
                    var segment = new BydaSegment(e1, n1, e2, n2);
                    reference.Segments.Add(segment);
                    reference.Length += segment.Length;
                }
            }

            if (reference.Segments.Count < MinimumLines)
            {
                return null;
            }

            plan.ToGrid(frame[0], frame[1], out reference.Window[0], out reference.Window[1]);
            plan.ToGrid(frame[2], frame[3], out reference.Window[2], out reference.Window[3]);
            return reference;
        }

        /// <summary>The paths on the layers that hold property boundaries, however deep the layers are nested.</summary>
        private static void Collect(MarkedContentElement element, bool inside, List<PdfPath> paths, int depth)
        {
            if (depth > 40)
            {
                return;
            }

            inside = inside || IsCadastre(element);
            if (inside && element.Paths != null)
            {
                paths.AddRange(element.Paths);
            }

            if (element.Children != null)
            {
                foreach (MarkedContentElement child in element.Children)
                {
                    Collect(child, inside, paths, depth + 1);
                }
            }
        }

        private static bool IsCadastre(MarkedContentElement element)
        {
            if (element.Tag != "OC" || element.Properties == null || !element.Properties.TryGet(NameToken.Create("Name"), out IToken? token))
            {
                return false;
            }

            string? name = token is StringToken s ? s.Data : token is HexToken h ? h.Data : null;
            return name != null && CadastreLayer.IsMatch(name);
        }

        private const string Red = "red";

        /// <summary>
        /// A page's straight strokes by colour, in points from the page's lower-left corner.
        /// Red ones are under <see cref="Red"/>; the rest under the colour's own numbers.
        /// </summary>
        private static Dictionary<string, List<BydaSegment>>? Strokes(PdfDocument? document, int pageNumber)
        {
            if (document == null)
            {
                return null;
            }

            Page page = document.GetPage(pageNumber);
            PdfRectangle box = page.CropBox.Bounds;
            var groups = new Dictionary<string, List<PdfPath>>();
            foreach (PdfPath path in page.Paths)
            {
                if (path.IsClipping || !path.IsStroked || path.StrokeColor == null)
                {
                    continue;
                }

                double r, g, b;
                try
                {
                    (r, g, b) = path.StrokeColor.ToRGBValues();
                }
                catch (Exception)
                {
                    continue;   // a pattern, or a colour space with no red, green and blue: not a boundary's colour
                }

                string key = r >= 0.8 && g <= 0.25 && b <= 0.25
                    ? Red
                    : string.Format(CultureInfo.InvariantCulture, "{0:0.00} {1:0.00} {2:0.00}", r, g, b);
                if (!groups.TryGetValue(key, out List<PdfPath>? list))
                {
                    groups[key] = list = new List<PdfPath>();
                }

                list.Add(path);
            }

            return groups.ToDictionary(g => g.Key, g => Segments(g.Value, box.Left, box.Bottom));
        }

        /// <summary>The straight pieces of the paths (curves are left out), moved so the page's corner is the origin.</summary>
        private static List<BydaSegment> Segments(IEnumerable<PdfPath> paths, double left, double bottom)
        {
            var segments = new List<BydaSegment>();
            foreach (PdfPath path in paths)
            {
                if (path.IsClipping)
                {
                    continue;
                }

                foreach (PdfSubpath subpath in path)
                {
                    PdfPoint? start = null;
                    PdfPoint? last = null;
                    foreach (PdfSubpath.IPathCommand command in subpath.Commands)
                    {
                        switch (command)
                        {
                            case PdfSubpath.Move move:
                                start = last = move.Location;
                                break;
                            case PdfSubpath.Line line:
                                Add(segments, line.From, line.To, left, bottom);
                                start ??= line.From;
                                last = line.To;
                                break;
                            case PdfSubpath.Close _:
                                if (start != null && last != null)
                                {
                                    Add(segments, last.Value, start.Value, left, bottom);
                                    last = start;
                                }

                                break;
                            case PdfSubpath.BezierCurve curve:
                                last = curve.EndPoint;
                                break;
                        }
                    }
                }
            }

            return segments;
        }

        private static void Add(List<BydaSegment> segments, PdfPoint from, PdfPoint to, double left, double bottom)
        {
            var segment = new BydaSegment(from.X - left, from.Y - bottom, to.X - left, to.Y - bottom);
            if (segment.Length > 0.01)
            {
                segments.Add(segment);
            }
        }

        /// <summary>The part of a segment inside a box (left, bottom, right, top); false when none of it is.</summary>
        internal static bool Clip(BydaSegment s, IReadOnlyList<double> box, out BydaSegment inside)
        {
            inside = s;
            double t0 = 0, t1 = 1, dx = s.X2 - s.X1, dy = s.Y2 - s.Y1;
            double[] p = { -dx, dx, -dy, dy };
            double[] q = { s.X1 - box[0], box[2] - s.X1, s.Y1 - box[1], box[3] - s.Y1 };
            for (int i = 0; i < 4; i++)
            {
                if (Math.Abs(p[i]) < 1e-12)
                {
                    if (q[i] < 0)
                    {
                        return false;
                    }
                }
                else
                {
                    double t = q[i] / p[i];
                    if (p[i] < 0)
                    {
                        t0 = Math.Max(t0, t);
                    }
                    else
                    {
                        t1 = Math.Min(t1, t);
                    }
                }
            }

            if (t0 >= t1)
            {
                return false;
            }

            inside = new BydaSegment(s.X1 + t0 * dx, s.Y1 + t0 * dy, s.X1 + t1 * dx, s.Y1 + t1 * dy);
            return true;
        }

        /// <summary>
        /// Whether two pages share a background: some colour's linework (20 lines or more) is
        /// the same on both, line for line.
        /// </summary>
        private static bool SameBase(Dictionary<string, List<BydaSegment>> a, Dictionary<string, List<BydaSegment>> b)
        {
            foreach (KeyValuePair<string, List<BydaSegment>> group in a)
            {
                if (group.Value.Count < 20 || !b.TryGetValue(group.Key, out List<BydaSegment>? other) || other.Count != group.Value.Count)
                {
                    continue;
                }

                var seen = new HashSet<string>(other.Select(Key));
                if (group.Value.All(s => seen.Contains(Key(s))))
                {
                    return true;
                }
            }

            return false;
        }

        private static string Key(BydaSegment s) =>
            string.Format(CultureInfo.InvariantCulture, "{0:0.0} {1:0.0} {2:0.0} {3:0.0}", s.X1, s.Y1, s.X2, s.Y2);
    }
}
