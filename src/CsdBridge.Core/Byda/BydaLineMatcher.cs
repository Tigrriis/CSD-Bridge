using System;
using System.Collections.Generic;
using System.Linq;

namespace CsdBridge.Core.Byda
{
    /// <summary>A straight piece of linework.</summary>
    public readonly struct BydaSegment
    {
        public BydaSegment(double x1, double y1, double x2, double y2)
        {
            X1 = x1;
            Y1 = y1;
            X2 = x2;
            Y2 = y2;
        }

        public double X1 { get; }
        public double Y1 { get; }
        public double X2 { get; }
        public double Y2 { get; }

        public double Length => Math.Sqrt((X2 - X1) * (X2 - X1) + (Y2 - Y1) * (Y2 - Y1));
    }

    /// <summary>A scale and rotation to try a plan at: one way the plan may have been drawn.</summary>
    public readonly struct BydaMatchGuess
    {
        public BydaMatchGuess(double scale, double rotationDegrees)
        {
            Scale = scale;
            RotationDegrees = rotationDegrees;
        }

        /// <summary>Ground metres per plan metre: 1000 for 1:1,000.</summary>
        public double Scale { get; }

        /// <summary>How far the plan is turned anticlockwise on the grid.</summary>
        public double RotationDegrees { get; }
    }

    /// <summary>Where a plan's linework fits the reference linework, and how well.</summary>
    public sealed class BydaLineMatch
    {
        public double MetresPerPoint { get; set; }
        public double RotationDegrees { get; set; }

        /// <summary>Grid coordinates of the plan page's origin (its lower-left corner).</summary>
        public double Easting { get; set; }

        public double Northing { get; set; }

        /// <summary>The share of the plan's lines, where they cross the reference's area, that lie on a reference line.</summary>
        public double Precision { get; set; }

        /// <summary>The share of the reference's lines that have one of the plan's lines on them.</summary>
        public double Recall { get; set; }

        /// <summary>Precision and recall as one figure (their harmonic mean).</summary>
        public double Score => Precision + Recall > 0 ? 2 * Precision * Recall / (Precision + Recall) : 0;

        /// <summary>The score of the best fit somewhere else: the further below <see cref="Score"/>, the surer the match.</summary>
        public double RunnerUp { get; set; }

        /// <summary>
        /// Good enough to place a plan by: most of the plan's lines are on reference lines, a
        /// fair part of the reference is covered, and no other position does nearly as well.
        ///
        /// Along a street of similar lots a plan fits passably one lot along as well: about half
        /// its lines land on a boundary there. The figures are set between that and what the
        /// right position gives on the plans this was worked out on (two thirds or more).
        /// </summary>
        public bool Convincing => Precision >= 0.6 && Recall >= 0.25 && Score >= 1.15 * RunnerUp;
    }

    /// <summary>
    /// Fits one plan's property boundaries to another's. An asset owner's plan with no
    /// coordinates of its own (Telstra's) still draws the property boundaries, and so does a
    /// plan that has been placed (TasWater's): sliding one over the other until the boundaries
    /// coincide places the first.
    ///
    /// The scale and rotation aren't searched blind, which finds false fits among the parallel
    /// lines of a street's lots. They are tried from a short list of ways a plan is likely to
    /// have been drawn (<see cref="Guesses"/>), each then adjusted a little; only the position
    /// is searched freely.
    /// </summary>
    public static class BydaLineMatcher
    {
        /// <summary>How close two lines must be, in metres, to count as the same boundary.</summary>
        public const double Tolerance = 0.75;

        private const double CoarseTolerance = 1.5;         // while the scale and rotation are only guessed
        private const double FineStep = 0.75;
        private const int Contenders = 3;
        private const double Cell = 0.5;                    // metres: the grid closeness is judged on
        private const int OrientationBins = 30;             // 6 degrees each
        private static readonly double[] PrintScales = { 500, 1000, 2000, 2500, 5000 };

        /// <summary>
        /// The ways a plan around this place is likely to have been drawn: north up on the MGA
        /// grid at a round scale, or north up at a round scale in the national Lambert
        /// projection (GDA94 / Geoscience Australia Lambert), which is how Telstra's plans come.
        /// In Tasmania that projection is turned about 6 degrees from the MGA grid and stretched
        /// about 2.5%, so a Telstra "1:1,000" plan measures 1:975.
        /// </summary>
        public static List<BydaMatchGuess> Guesses(double easting, double northing, int zone)
        {
            Mga.ToGeographic(easting, northing, zone, out double lat0, out double lon0);
            Mga.ToGeographic(easting + 100, northing, zone, out double lat1, out double lon1);
            GaLambert.FromGeographic(lat0, lon0, out double x0, out double y0);
            GaLambert.FromGeographic(lat1, lon1, out double x1, out double y1);
            double stretch = Math.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0)) / 100;
            double turn = -Math.Atan2(y1 - y0, x1 - x0) * 180 / Math.PI;

            var guesses = new List<BydaMatchGuess>();
            foreach (double scale in PrintScales)
            {
                guesses.Add(new BydaMatchGuess(scale / stretch, turn));
            }

            foreach (double scale in PrintScales)
            {
                guesses.Add(new BydaMatchGuess(scale, 0));
            }

            return guesses;
        }

        /// <summary>
        /// The best fit of the plan's lines (<paramref name="candidate"/>, in PDF points from
        /// the page's lower-left corner) to the reference lines (<paramref name="reference"/>,
        /// in grid metres), judged only inside the reference's own area
        /// (<paramref name="window"/>: min easting, min northing, max easting, max northing).
        /// Null when there is too little linework to judge by. The caller decides whether the
        /// fit is <see cref="BydaLineMatch.Convincing"/>.
        /// </summary>
        public static BydaLineMatch? Match(
            IReadOnlyList<BydaSegment> reference, IReadOnlyList<double> window,
            IReadOnlyList<BydaSegment> candidate, IEnumerable<BydaMatchGuess> guesses)
        {
            if (window == null || window.Count != 4 || window[2] - window[0] < 20 || window[3] - window[1] < 20)
            {
                return null;
            }

            var area = new Area(window[0], window[1], window[2], window[3]);
            List<Sample> referenceFine = Samples(reference, Cell, area);
            List<Sample> referenceCoarse = Samples(reference, 1.5, area);
            double candidateLength = candidate.Sum(s => s.Length);
            if (referenceFine.Count * Cell < 100 || candidate.Count < 8 || candidateLength <= 0)
            {
                return null;   // under 100 m of boundary to go by
            }

            List<Sample>[] byOrientation = Bucket(referenceCoarse);
            var byPlace = new Places(area, referenceCoarse);
            bool[] nearCoarse = area.Mask(referenceFine, CoarseTolerance);
            bool[] nearFine = area.Mask(referenceFine, Tolerance);

            // --- every guess, each at its few best positions
            var tried = new List<Fit>();
            foreach (BydaMatchGuess guess in guesses)
            {
                double metresPerPoint = guess.Scale * BydaPlan.PointMetres;
                double rotation = guess.RotationDegrees * Math.PI / 180;
                List<BydaSegment> turned = Transform(candidate, metresPerPoint, rotation);


                // The votes need the reference's points close together but not the plan's: a
                // big plan's are spread out, so that the work doesn't grow with it.
                List<Sample> coarse = Samples(turned, Math.Max(1.5, candidateLength * metresPerPoint / 3000), null);
                List<Sample> fine = Samples(turned, Cell, null);
                foreach ((double tx, double ty) in Positions(coarse, byOrientation, area, Bounds(turned), 1.0, 4))
                {
                    Fit fit = Judge(fine, Cell, tx, ty, area, nearCoarse, referenceFine, CoarseTolerance);
                    fit.MetresPerPoint = metresPerPoint;
                    fit.Rotation = rotation;
                    tried.Add(fit);
                }
            }

            // --- the few best, each somewhere different, adjusted: a little either way in scale
            // and rotation, the position with them
            double cx = candidate.Average(s => (s.X1 + s.X2) / 2), cy = candidate.Average(s => (s.Y1 + s.Y2) / 2);
            var contenders = new List<Fit>();
            foreach (Fit fit in tried.Where(f => f.Enough && f.Score > 0).OrderByDescending(f => f.Score))
            {
                if (contenders.All(c => Elsewhere(c, fit, cx, cy)))
                {
                    contenders.Add(fit);
                    if (contenders.Count == Contenders)
                    {
                        break;
                    }
                }
            }

            var adjusted = new List<Fit>();
            foreach (Fit contender in contenders)
            {
                Fit fit = Adjust(contender, candidate, cx, cy, byPlace, area, nearFine, referenceFine);
                if (fit.Enough)
                {
                    adjusted.Add(fit);
                }
            }

            Fit? best = adjusted.OrderByDescending(f => f.Score).FirstOrDefault();
            if (best == null || best.Score <= 0)
            {
                return null;
            }

            return new BydaLineMatch
            {
                MetresPerPoint = best.MetresPerPoint,
                RotationDegrees = best.Rotation * 180 / Math.PI,
                Easting = best.Tx,
                Northing = best.Ty,
                Precision = best.Precision,
                Recall = best.Recall,
                RunnerUp = adjusted.Where(f => Elsewhere(best, f, cx, cy)).Select(f => f.Score).DefaultIfEmpty(0).Max(),
            };
        }

        /// <summary>Whether two fits put the plan in different places, or at different scales: (x, y) is the middle of the plan's linework.</summary>
        private static bool Elsewhere(Fit a, Fit b, double x, double y)
        {
            a.Centre(x, y, out double ae, out double an);
            b.Centre(x, y, out double be, out double bn);
            return Math.Sqrt((ae - be) * (ae - be) + (an - bn) * (an - bn)) > 8 || Math.Abs(a.MetresPerPoint / b.MetresPerPoint - 1) > 0.03;
        }

        private const double Reach = 6;   // metres: how far an adjustment may move the plan

        /// <summary>
        /// The best fit near a given one: up to 0.8 degrees and 1.2% either way, and 6 m around.
        /// </summary>
        private static Fit Adjust(
            Fit start, IReadOnlyList<BydaSegment> candidate, double cx, double cy,
            Places byPlace, Area area, bool[] near, List<Sample> reference)
        {
            start.Centre(cx, cy, out double centreE, out double centreN);
            Fit best = At(start.MetresPerPoint, start.Rotation);
            for (int r = -4; r <= 4; r++)
            {
                for (int s = -3; s <= 3; s++)
                {
                    if (r != 0 || s != 0)
                    {
                        Fit fit = At(start.MetresPerPoint * (1 + 0.004 * s), start.Rotation + r * 0.2 * Math.PI / 180);
                        if (fit.Score > best.Score)
                        {
                            best = fit;
                        }
                    }
                }
            }

            return best;

            Fit At(double scale, double angle)
            {
                // Keep the plan's middle where the fit put it, and look around that.
                double gx = centreE - scale * (Math.Cos(angle) * cx - Math.Sin(angle) * cy);
                double gy = centreN - scale * (Math.Sin(angle) * cx + Math.Cos(angle) * cy);

                // Only the lines that can come into the reference's area count: the rest are left out of the work.
                const double Slack = Reach + 6;
                var points = new List<Sample>();
                foreach (Sample p in Samples(Transform(candidate, scale, angle), FineStep, null))
                {
                    double x = p.X + gx, y = p.Y + gy;
                    if (x >= area.MinX - Slack && x <= area.MaxX + Slack && y >= area.MinY - Slack && y <= area.MaxY + Slack)
                    {
                        points.Add(p);
                    }
                }

                (double dx, double dy) = byPlace.Shift(points, gx, gy, Reach, 0.5);
                Fit fit = Settle(points, FineStep, gx + dx, gy + dy, area, near, reference, Tolerance);
                fit.MetresPerPoint = scale;
                fit.Rotation = angle;
                return fit;
            }
        }

        // ------------------------------------------------------------------ the pieces

        private struct Sample
        {
            public double X, Y;
            public int Bin;   // which way the line it is on runs
        }

        private sealed class Fit
        {
            public double MetresPerPoint, Rotation, Tx, Ty, Precision, Recall;
            public bool Enough;   // enough of the plan lies in the reference's area to judge by

            public double Score => Precision + Recall > 0 ? 2 * Precision * Recall / (Precision + Recall) : 0;

            public void Centre(double x, double y, out double e, out double n)
            {
                e = Tx + MetresPerPoint * (Math.Cos(Rotation) * x - Math.Sin(Rotation) * y);
                n = Ty + MetresPerPoint * (Math.Sin(Rotation) * x + Math.Cos(Rotation) * y);
            }
        }

        /// <summary>The reference's area as a grid of half-metre cells, with a margin.</summary>
        private sealed class Area
        {
            private const double Margin = 3;
            public readonly double MinX, MinY, MaxX, MaxY;
            private readonly int _columns, _rows;

            public Area(double minX, double minY, double maxX, double maxY)
            {
                MinX = minX;
                MinY = minY;
                MaxX = maxX;
                MaxY = maxY;
                _columns = (int)Math.Ceiling((maxX - minX + 2 * Margin) / Cell) + 1;
                _rows = (int)Math.Ceiling((maxY - minY + 2 * Margin) / Cell) + 1;
            }

            public bool Contains(double x, double y) => x >= MinX && x <= MaxX && y >= MinY && y <= MaxY;

            public int CellOf(double x, double y) =>
                (int)((y - MinY + Margin) / Cell) * _columns + (int)((x - MinX + Margin) / Cell);

            // Marks that needn't be cleared: a cell is marked when it holds the current number.
            private int[]? _marks;
            private int _marking;

            public void StartMarking()
            {
                _marks ??= new int[_columns * _rows];
                _marking++;
            }

            /// <summary>Marks the cells within a distance of a point.</summary>
            public void Mark(double px, double py, double distance)
            {
                int reach = (int)Math.Ceiling(distance / Cell);
                int column = (int)((px - MinX + Margin) / Cell), row = (int)((py - MinY + Margin) / Cell);
                double limit = distance * distance / (Cell * Cell);
                for (int dy = -reach; dy <= reach; dy++)
                {
                    int y = row + dy;
                    if (y < 0 || y >= _rows)
                    {
                        continue;
                    }

                    for (int dx = -reach; dx <= reach; dx++)
                    {
                        int x = column + dx;
                        if (x >= 0 && x < _columns && dx * dx + dy * dy <= limit)
                        {
                            _marks![y * _columns + x] = _marking;
                        }
                    }
                }
            }

            public bool Marked(double x, double y) => _marks![CellOf(x, y)] == _marking;

            /// <summary>The cells within a distance of any of the points.</summary>
            public bool[] Mask(List<Sample> points, double distance)
            {
                var mask = new bool[_columns * _rows];
                int reach = (int)Math.Ceiling(distance / Cell);
                foreach (Sample p in points)
                {
                    if (!Contains(p.X, p.Y))
                    {
                        continue;
                    }

                    int column = (int)((p.X - MinX + Margin) / Cell), row = (int)((p.Y - MinY + Margin) / Cell);
                    for (int dy = -reach; dy <= reach; dy++)
                    {
                        int y = row + dy;
                        if (y < 0 || y >= _rows)
                        {
                            continue;
                        }

                        for (int dx = -reach; dx <= reach; dx++)
                        {
                            int x = column + dx;
                            if (x >= 0 && x < _columns && (dx * dx + dy * dy) * Cell * Cell <= distance * distance)
                            {
                                mask[y * _columns + x] = true;
                            }
                        }
                    }
                }

                return mask;
            }
        }

        /// <summary>The reference's points by where they are, to find the ones near a place without looking at them all.</summary>
        private sealed class Places
        {
            private const double Size = 8;   // metres to a cell
            private readonly Area _area;
            private readonly int _columns, _rows;
            private readonly List<Sample>?[] _cells;

            public Places(Area area, List<Sample> points)
            {
                _area = area;
                _columns = (int)((area.MaxX - area.MinX) / Size) + 1;
                _rows = (int)((area.MaxY - area.MinY) / Size) + 1;
                _cells = new List<Sample>?[_columns * _rows];
                foreach (Sample p in points)
                {
                    int cell = (int)((p.Y - area.MinY) / Size) * _columns + (int)((p.X - area.MinX) / Size);
                    (_cells[cell] ??= new List<Sample>()).Add(p);
                }
            }

            /// <summary>
            /// The shift, no further than <paramref name="reach"/> either way from
            /// (<paramref name="gx"/>, <paramref name="gy"/>), that puts the most of the points
            /// onto reference points on lines running the same way; as an offset from there.
            /// </summary>
            public (double, double) Shift(List<Sample> points, double gx, double gy, double reach, double bin)
            {
                int side = (int)Math.Ceiling(2 * reach / bin) + 1;
                var votes = new int[side * side];
                foreach (Sample p in points)
                {
                    double x = p.X + gx, y = p.Y + gy;
                    int c0 = Math.Max(0, (int)Math.Floor((x - reach - _area.MinX) / Size)), c1 = Math.Min(_columns - 1, (int)Math.Floor((x + reach - _area.MinX) / Size));
                    int r0 = Math.Max(0, (int)Math.Floor((y - reach - _area.MinY) / Size)), r1 = Math.Min(_rows - 1, (int)Math.Floor((y + reach - _area.MinY) / Size));
                    for (int row = r0; row <= r1; row++)
                    {
                        for (int column = c0; column <= c1; column++)
                        {
                            List<Sample>? cell = _cells[row * _columns + column];
                            if (cell == null)
                            {
                                continue;
                            }

                            foreach (Sample q in cell)
                            {
                                int apart = Math.Abs(q.Bin - p.Bin);
                                double dx = q.X - x + reach, dy = q.Y - y + reach;
                                if ((apart <= 1 || apart == OrientationBins - 1) && dx >= 0 && dy >= 0)
                                {
                                    int vx = (int)(dx / bin), vy = (int)(dy / bin);
                                    if (vx < side && vy < side)
                                    {
                                        votes[vy * side + vx]++;
                                    }
                                }
                            }
                        }
                    }
                }

                // A fit's votes fall across neighbouring bins: each bin is counted with its neighbours.
                int bestVotes = 0, bestX = side / 2, bestY = side / 2;
                for (int vy = 0; vy < side; vy++)
                {
                    for (int vx = 0; vx < side; vx++)
                    {
                        int sum = 0;
                        for (int ny = Math.Max(0, vy - 1); ny <= Math.Min(side - 1, vy + 1); ny++)
                        {
                            for (int nx = Math.Max(0, vx - 1); nx <= Math.Min(side - 1, vx + 1); nx++)
                            {
                                sum += votes[ny * side + nx];
                            }
                        }

                        if (sum > bestVotes)
                        {
                            bestVotes = sum;
                            bestX = vx;
                            bestY = vy;
                        }
                    }
                }

                return ((bestX + 0.5) * bin - reach, (bestY + 0.5) * bin - reach);
            }
        }

        /// <summary>Points along the lines, a step apart; only those in the area when one is given.</summary>
        private static List<Sample> Samples(IEnumerable<BydaSegment> segments, double step, Area? area)
        {
            // A boundary is often drawn twice, once for each lot it divides: one sample to a
            // cell of the step's size, so that it counts once.
            var samples = new List<Sample>();
            var taken = new HashSet<long>();
            foreach (BydaSegment s in segments)
            {
                double length = s.Length;
                if (length < 1e-6)
                {
                    continue;
                }

                double angle = Math.Atan2(s.Y2 - s.Y1, s.X2 - s.X1);
                angle -= Math.Floor(angle / Math.PI) * Math.PI;   // a line runs both ways: 0 to 180 degrees
                int bin = Math.Min(OrientationBins - 1, (int)(angle / Math.PI * OrientationBins));
                int count = Math.Max(1, (int)Math.Ceiling(length / step));
                for (int i = 0; i < count; i++)
                {
                    double t = (i + 0.5) / count;
                    double x = s.X1 + t * (s.X2 - s.X1), y = s.Y1 + t * (s.Y2 - s.Y1);
                    if ((area == null || area.Contains(x, y))
                        && taken.Add(((long)Math.Floor(x / step) << 32) ^ ((long)Math.Floor(y / step) & 0xffffffffL)))
                    {
                        samples.Add(new Sample { X = x, Y = y, Bin = bin });
                    }
                }
            }

            return samples;
        }

        private static List<Sample>[] Bucket(List<Sample> samples)
        {
            var buckets = new List<Sample>[OrientationBins];
            for (int i = 0; i < OrientationBins; i++)
            {
                buckets[i] = new List<Sample>();
            }

            foreach (Sample s in samples)
            {
                buckets[s.Bin].Add(s);
            }

            return buckets;
        }

        private static List<BydaSegment> Transform(IReadOnlyList<BydaSegment> segments, double metresPerPoint, double rotation)
        {
            double a = metresPerPoint * Math.Cos(rotation), b = metresPerPoint * Math.Sin(rotation);
            var result = new List<BydaSegment>(segments.Count);
            foreach (BydaSegment s in segments)
            {
                result.Add(new BydaSegment(a * s.X1 - b * s.Y1, b * s.X1 + a * s.Y1, a * s.X2 - b * s.Y2, b * s.X2 + a * s.Y2));
            }

            return result;
        }

        private static double[] Bounds(List<BydaSegment> segments) => new[]
        {
            segments.Min(s => Math.Min(s.X1, s.X2)), segments.Min(s => Math.Min(s.Y1, s.Y2)),
            segments.Max(s => Math.Max(s.X1, s.X2)), segments.Max(s => Math.Max(s.Y1, s.Y2)),
        };

        /// <summary>
        /// The shifts that put the most of the plan's points onto reference points on lines
        /// running the same way. Every such pair votes for the shift that would bring it
        /// together; the shifts with the most votes are the candidates. Every shift that
        /// overlaps the plan with the area is open.
        /// </summary>
        private static List<(double, double)> Positions(
            List<Sample> points, List<Sample>[] referenceByOrientation, Area area, double[] bounds, double bin, int howMany)
        {
            double minX = area.MinX - bounds[2], maxX = area.MaxX - bounds[0];
            double minY = area.MinY - bounds[3], maxY = area.MaxY - bounds[1];

            int columns = (int)Math.Ceiling((maxX - minX) / bin) + 1, rows = (int)Math.Ceiling((maxY - minY) / bin) + 1;
            var result = new List<(double, double)>();
            if (columns <= 0 || rows <= 0 || (long)columns * rows > 20_000_000)
            {
                return result;
            }

            var votes = new int[columns * rows];
            foreach (Sample p in points)
            {
                for (int d = -1; d <= 1; d++)
                {
                    foreach (Sample q in referenceByOrientation[(p.Bin + d + OrientationBins) % OrientationBins])
                    {
                        double x = q.X - p.X - minX, y = q.Y - p.Y - minY;
                        if (x >= 0 && y >= 0)
                        {
                            int column = (int)(x / bin), row = (int)(y / bin);
                            if (column < columns && row < rows)
                            {
                                votes[row * columns + column]++;
                            }
                        }
                    }
                }
            }

            // A fit's votes fall across neighbouring bins: add each bin's neighbours to it.
            var summed = new int[votes.Length];
            for (int row = 0; row < rows; row++)
            {
                for (int column = 0; column < columns; column++)
                {
                    int sum = 0;
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int y = row + dy, x = column + dx;
                            if (y >= 0 && y < rows && x >= 0 && x < columns)
                            {
                                sum += votes[y * columns + x];
                            }
                        }
                    }

                    summed[row * columns + column] = sum;
                }
            }

            int clear = (int)Math.Ceiling(5 / bin);   // one fit isn't counted twice: 5 m around a pick is cleared
            for (int pick = 0; pick < howMany; pick++)
            {
                int bestAt = -1, bestVotes = 0;
                for (int i = 0; i < summed.Length; i++)
                {
                    if (summed[i] > bestVotes)
                    {
                        bestVotes = summed[i];
                        bestAt = i;
                    }
                }

                if (bestAt < 0)
                {
                    break;
                }

                int bestRow = bestAt / columns, bestColumn = bestAt % columns;
                result.Add((minX + (bestColumn + 0.5) * bin, minY + (bestRow + 0.5) * bin));
                for (int y = Math.Max(0, bestRow - clear); y <= Math.Min(rows - 1, bestRow + clear); y++)
                {
                    for (int x = Math.Max(0, bestColumn - clear); x <= Math.Min(columns - 1, bestColumn + clear); x++)
                    {
                        summed[y * columns + x] = 0;
                    }
                }
            }

            return result;
        }

        /// <summary>
        /// The votes find where most lines coincide, to the half metre. This moves the plan
        /// from there, a quarter of a metre at a time, for as long as the fit improves.
        /// </summary>
        private static Fit Settle(List<Sample> points, double spacing, double tx, double ty, Area area, bool[] nearReference, List<Sample> reference, double tolerance)
        {
            Fit best = Judge(points, spacing, tx, ty, area, nearReference, reference, tolerance);
            for (int step = 0; step < 16; step++)
            {
                Fit? better = null;
                foreach ((int dx, int dy) in Sideways)
                {
                    Fit fit = Judge(points, spacing, best.Tx + 0.25 * dx, best.Ty + 0.25 * dy, area, nearReference, reference, tolerance);
                    if (fit.Score > (better ?? best).Score)
                    {
                        better = fit;
                    }
                }

                if (better == null)
                {
                    break;
                }

                best = better;
            }

            return best;
        }

        private static readonly (int, int)[] Sideways = { (1, 0), (-1, 0), (0, 1), (0, -1) };

        /// <summary>How well the plan's points, shifted, agree with the reference: both ways round.</summary>
        private static Fit Judge(List<Sample> points, double spacing, double tx, double ty, Area area, bool[] nearReference, List<Sample> reference, double tolerance)
        {
            int inside = 0, hits = 0;
            area.StartMarking();
            foreach (Sample p in points)
            {
                double x = p.X + tx, y = p.Y + ty;
                if (area.Contains(x, y))
                {
                    inside++;
                    area.Mark(x, y, tolerance + spacing / 2);
                    if (nearReference[area.CellOf(x, y)])
                    {
                        hits++;
                    }
                }
            }

            var fit = new Fit { Tx = tx, Ty = ty };
            if (inside == 0)
            {
                return fit;
            }

            // The plan's samples may be spaced differently from the reference's: compare lengths, not counts.
            fit.Enough = inside * spacing >= 0.35 * reference.Count * Cell;
            fit.Precision = (double)hits / inside;

            int covered = 0;
            foreach (Sample q in reference)
            {
                if (area.Marked(q.X, q.Y))
                {
                    covered++;
                }
            }

            fit.Recall = (double)covered / reference.Count;
            return fit;
        }
    }

    /// <summary>
    /// GDA94 / Geoscience Australia Lambert (EPSG:3112): the Lambert conformal conic projection
    /// that maps the whole country, with standard parallels at 18 and 36 degrees south and its
    /// central meridian at 134 degrees east.
    /// </summary>
    public static class GaLambert
    {
        private const double A = 6378137.0;
        private const double F = 1 / 298.257222101;

        public static void FromGeographic(double latitude, double longitude, out double x, out double y)
        {
            double e = Math.Sqrt(F * (2 - F));
            double phi1 = Radians(-18), phi2 = Radians(-36), phi0 = 0, lambda0 = Radians(134);
            double n = (Math.Log(M(phi1, e)) - Math.Log(M(phi2, e))) / (Math.Log(T(phi1, e)) - Math.Log(T(phi2, e)));
            double f = M(phi1, e) / (n * Math.Pow(T(phi1, e), n));
            double rho = A * f * Math.Pow(T(Radians(latitude), e), n);
            double rho0 = A * f * Math.Pow(T(phi0, e), n);
            double theta = n * (Radians(longitude) - lambda0);
            x = rho * Math.Sin(theta);
            y = rho0 - rho * Math.Cos(theta);
        }

        private static double M(double phi, double e) => Math.Cos(phi) / Math.Sqrt(1 - e * e * Math.Sin(phi) * Math.Sin(phi));

        private static double T(double phi, double e) =>
            Math.Tan(Math.PI / 4 - phi / 2) / Math.Pow((1 - e * Math.Sin(phi)) / (1 + e * Math.Sin(phi)), e / 2);

        private static double Radians(double degrees) => degrees * Math.PI / 180;
    }
}
