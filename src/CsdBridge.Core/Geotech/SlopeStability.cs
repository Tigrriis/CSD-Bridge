using System;
using System.Collections.Generic;
using System.Linq;
using CsdBridge.Core.Drawing;

namespace CsdBridge.Core.Geotech
{
    /// <summary>
    /// Slope stability by slip circles: limit equilibrium, method of slices (Bishop's simplified
    /// and Fellenius). A line-for-line port of APSoil's engine (as3500design slope_engine.py), so a
    /// section gives the same factor of safety in BricsCAD as on pointer.tools/slope.
    ///
    /// A 2D section in metres, x across and y up. Strata are listed top to bottom; each lies between
    /// the boundary above it (the ground for the first) and its own bottom, extended level past its
    /// ends. A stratum whose bottom is above the ground is simply absent. The last stratum's bottom
    /// may be empty: it runs on downward. Pore pressure is hydrostatic below the water line.
    ///
    /// Not modelled (as in APSoil): non-circular surfaces, tension cracks, reinforcement, side thrust
    /// of ponded water, partial factors.
    /// </summary>
    public static class SlopeStability
    {
        public const double GammaW = 9.81;
        private const double MinMAlpha = 0.2;
        public const int DefaultSlices = 30;

        public static SlopeResult Calculate(SlopeSection section)
        {
            Model m;
            try
            {
                m = new Model(section);
            }
            catch (ArgumentException e)
            {
                return new SlopeResult { Error = e.Message };
            }

            bool fel = section.Method == SlopeMethod.Fellenius;
            int n = Math.Max(5, Math.Min(100, section.Slices));
            SlopeResult? res;
            if (section.Circle is SlipCircle c)
            {
                res = Analyse(m, c.Xc, c.Yc, c.R, fel, n, true)?.Detail;
                if (res == null)
                {
                    return new SlopeResult
                    {
                        Error = "That circle does not cut a valid slip mass from the section " +
                                "(it misses the ground, leaves through a model side, or enters rock).",
                    };
                }

                res.Tried = 1;
            }
            else
            {
                Found? found = Search(m, section.Search ?? new SlopeSearch(), fel, n);
                if (found == null)
                {
                    return new SlopeResult { Error = "No valid slip circle found. Move the centre grid above the slope or lower the search depth." };
                }

                res = Analyse(m, found.Xc, found.Yc, found.R, fel, n, true)!.Detail!;
                res.Grid = found.Grid;
                res.Others = Distinct(found.All, 12);
                res.Tried = found.Tried;
                res.SearchUsed = found.Range;
            }

            res.TargetFos = section.TargetFos;
            res.Pass = res.Fos >= section.TargetFos;
            return res;
        }

        // ── geometry ──────────────────────────────────────────────────────

        /// <summary>A polyline y(x), extended level past its ends.</summary>
        internal sealed class Line
        {
            public readonly double[] Xs;
            public readonly double[] Ys;

            public Line(IEnumerable<Point2> pts)
            {
                Point2[] p = pts.OrderBy(q => q.X).ThenBy(q => q.Y).ToArray();
                if (p.Length == 0)
                {
                    throw new ArgumentException("empty line");
                }

                Xs = p.Select(q => q.X).ToArray();
                Ys = p.Select(q => q.Y).ToArray();
            }

            public double At(double x)
            {
                if (x <= Xs[0])
                {
                    return Ys[0];
                }

                int last = Xs.Length - 1;
                if (x >= Xs[last])
                {
                    return Ys[last];
                }

                // bisect_right(xs, x) - 1
                int lo = 0, hi = Xs.Length;
                while (lo < hi)
                {
                    int mid = (lo + hi) / 2;
                    if (x < Xs[mid])
                    {
                        hi = mid;
                    }
                    else
                    {
                        lo = mid + 1;
                    }
                }

                int i = lo - 1;
                double x0 = Xs[i], x1 = Xs[i + 1];
                if (x1 == x0)
                {
                    return Ys[i + 1];
                }

                return Ys[i] + (Ys[i + 1] - Ys[i]) * (x - x0) / (x1 - x0);
            }
        }

        private sealed class Layer
        {
            public double Gamma, GammaSat, C, TanPhi, Phi;
            public bool Rock;
            public Line? Bottom;
        }

        private sealed class Model
        {
            public readonly Line Ground;
            public readonly double X0, X1, YTop, YLow, GammaW, Kh;
            public readonly List<Layer> Layers = new List<Layer>();
            public readonly Line? Water;
            public readonly List<(double A, double B, double Q)> Strips = new List<(double, double, double)>();
            public readonly List<(double X, double P)> Points = new List<(double, double)>();

            public Model(SlopeSection s)
            {
                if (s.Ground == null || s.Ground.Count < 2)
                {
                    throw new ArgumentException("The ground surface needs at least two points.");
                }

                Ground = new Line(s.Ground);
                X0 = Ground.Xs[0];
                X1 = Ground.Xs[Ground.Xs.Length - 1];
                if (X1 - X0 <= 0)
                {
                    throw new ArgumentException("The ground surface needs some width.");
                }

                if (s.Strata == null || s.Strata.Count == 0)
                {
                    throw new ArgumentException("Add at least one soil stratum.");
                }

                foreach (SlopeStratum st in s.Strata)
                {
                    List<Point2> bottom = st.Bottom ?? new List<Point2>();
                    if (bottom.Count == 1)
                    {
                        bottom = new List<Point2> { bottom[0], bottom[0] };
                    }

                    Layers.Add(new Layer
                    {
                        Gamma = st.Gamma,
                        GammaSat = st.GammaSat ?? st.Gamma,
                        C = Math.Max(0, st.C),
                        TanPhi = Math.Tan(Math.Max(0, Math.Min(89, st.Phi)) * Math.PI / 180),
                        Phi = st.Phi,
                        Rock = st.Rock,
                        Bottom = bottom.Count > 0 ? new Line(bottom) : null,
                    });
                }

                Water = s.Water != null && s.Water.Count >= 1 ? new Line(s.Water) : null;
                GammaW = s.GammaW;
                Kh = s.Kh;
                foreach (SlopeLoad ld in s.Loads ?? new List<SlopeLoad>())
                {
                    if (ld.IsLine)
                    {
                        Points.Add((ld.X1, ld.Q));
                    }
                    else
                    {
                        double a = Math.Min(ld.X1, ld.X2), b = Math.Max(ld.X1, ld.X2);
                        if (b > a)
                        {
                            Strips.Add((a, b, ld.Q));
                        }
                    }
                }

                YTop = Ground.Ys.Max();
                YLow = Ground.Ys.Min();
            }

            public int LayerAt(double x, double y)
            {
                for (int i = 0; i < Layers.Count; i++)
                {
                    if (Layers[i].Bottom == null || y >= Layers[i].Bottom!.At(x))
                    {
                        return i;
                    }
                }

                return Layers.Count - 1;
            }

            /// <summary>Soil weight per unit area of a vertical column from base to top (kN/m2).</summary>
            public double Column(double x, double bas, double top)
            {
                var cuts = Layers.Where(l => l.Bottom != null).Select(l => l.Bottom!.At(x)).ToList();
                double? hw = Water?.At(x);
                if (hw.HasValue)
                {
                    cuts.Add(hw.Value);
                }

                var levels = new SortedSet<double> { bas, top };
                foreach (double c in cuts)
                {
                    if (bas < c && c < top)
                    {
                        levels.Add(c);
                    }
                }

                double w = 0;
                double? prev = null;
                foreach (double b in levels)
                {
                    if (prev is double a)
                    {
                        double mid = 0.5 * (a + b);
                        Layer l = Layers[LayerAt(x, mid)];
                        bool sat = hw.HasValue && mid < hw.Value;
                        w += (sat ? l.GammaSat : l.Gamma) * (b - a);
                    }

                    prev = b;
                }

                return w;
            }

            public double Surcharge(double a, double b)
            {
                double q = Strips.Sum(s => s.Q * Math.Max(0, Math.Min(b, s.B) - Math.Max(a, s.A)));
                q += Points.Where(p => a <= p.X && p.X < b).Sum(p => p.P);
                return q;
            }
        }

        // ── one circle ────────────────────────────────────────────────────

        private static double Arc(double xc, double yc, double r, double x)
        {
            double d = r * r - (x - xc) * (x - xc);
            return d > 0 ? yc - Math.Sqrt(d) : yc;
        }

        private static (double L, double R)? Ends(Model m, double xc, double yc, double r)
        {
            double lo = Math.Max(xc - r, m.X0), hi = Math.Min(xc + r, m.X1);
            if (hi - lo <= 1e-6)
            {
                return null;
            }

            double F(double x) => m.Ground.At(x) - Arc(xc, yc, r, x);
            const int n = 120;
            var xs = new double[n + 1];
            var fs = new double[n + 1];
            for (int i = 0; i <= n; i++)
            {
                xs[i] = lo + (hi - lo) * i / n;
                fs[i] = F(xs[i]);
            }

            if ((fs[0] > 1e-6 && lo == m.X0 && xc - r < m.X0) || (fs[n] > 1e-6 && hi == m.X1 && xc + r > m.X1))
            {
                return null;
            }

            int i0 = -1, i1 = -1;
            for (int i = 0; i <= n; i++)
            {
                if (fs[i] > 0)
                {
                    if (i0 < 0)
                    {
                        i0 = i;
                    }

                    i1 = i;
                }
            }

            if (i0 < 0)
            {
                return null;
            }

            double Root(int i, int j)
            {
                double a = xs[i], b = xs[j], fa = fs[i];
                for (int k = 0; k < 40; k++)
                {
                    double mid = 0.5 * (a + b);
                    double fm = F(mid);
                    if ((fm > 0) == (fa > 0))
                    {
                        a = mid;
                        fa = fm;
                    }
                    else
                    {
                        b = mid;
                    }
                }

                return 0.5 * (a + b);
            }

            double xl = i0 > 0 ? Root(i0 - 1, i0) : xs[0];
            double xr = i1 < n ? Root(i1, i1 + 1) : xs[n];
            return (xl, xr);
        }

        private static List<double> Breaks(Model m, double xc, double yc, double r, double xl, double xr, int n)
        {
            var xs = new HashSet<double>();
            for (int k = 0; k <= n; k++)
            {
                xs.Add(xl + (xr - xl) * k / n);
            }

            var lines = m.Layers.Where(l => l.Bottom != null).Select(l => l.Bottom!).ToList();
            if (m.Water != null)
            {
                lines.Add(m.Water);
            }

            foreach (Line g in new[] { m.Ground }.Concat(lines))
            {
                foreach (double x in g.Xs)
                {
                    if (xl < x && x < xr)
                    {
                        xs.Add(x);
                    }
                }
            }

            foreach (var s in m.Strips)
            {
                foreach (double x in new[] { s.A, s.B })
                {
                    if (xl < x && x < xr)
                    {
                        xs.Add(x);
                    }
                }
            }

            int kk = 4 * n;
            var grid = new double[kk + 1];
            for (int i = 0; i <= kk; i++)
            {
                grid[i] = xl + (xr - xl) * i / kk;
            }

            foreach (Line g in lines)
            {
                double F(double x) => g.At(x) - Arc(xc, yc, r, x);
                for (int i = 0; i < kk; i++)
                {
                    double a = grid[i], b = grid[i + 1];
                    double fa = F(a);
                    if ((fa > 0) == (F(b) > 0))
                    {
                        continue;
                    }

                    for (int it = 0; it < 40; it++)
                    {
                        double mid = 0.5 * (a + b);
                        if ((F(mid) > 0) == (fa > 0))
                        {
                            a = mid;
                        }
                        else
                        {
                            b = mid;
                        }
                    }

                    xs.Add(0.5 * (a + b));
                }
            }

            double tol = 1e-4 * (xr - xl);
            var outList = new List<double>();
            foreach (double x in xs.OrderBy(v => v))
            {
                if (outList.Count == 0 || x - outList[outList.Count - 1] > tol)
                {
                    outList.Add(x);
                }
            }

            outList[outList.Count - 1] = xr;
            return outList;
        }

        private sealed class Slice
        {
            public double X, B, Top, Base, H, Sin, Cos, W, Q, U, C, TanPhi, Phi, SinS, N, T;
            public int Layer;
            public bool MaFloor;
        }

        private sealed class Analysis
        {
            public double Fos;
            public SlopeResult? Detail;
        }

        private static Analysis? Analyse(Model m, double xc, double yc, double r, bool fellenius, int nSlices, bool detail)
        {
            if (r <= 0)
            {
                return null;
            }

            var ends = Ends(m, xc, yc, r);
            if (ends == null)
            {
                return null;
            }

            double xl = ends.Value.L, xr = ends.Value.R;
            if (m.Ground.At(xl) > yc || m.Ground.At(xr) > yc)
            {
                return null;
            }

            var slices = new List<Slice>();
            double depth = 0;
            List<double> xb = Breaks(m, xc, yc, r, xl, xr, nSlices);
            for (int i = 0; i + 1 < xb.Count; i++)
            {
                double xa = xb[i], xz = xb[i + 1];
                double xm = 0.5 * (xa + xz), b = xz - xa;
                double top = m.Ground.At(xm);
                double bas = Arc(xc, yc, r, xm);
                double h = top - bas;
                if (h <= 0)
                {
                    continue;
                }

                depth = Math.Max(depth, h);
                int li = m.LayerAt(xm, bas);
                Layer l = m.Layers[li];
                if (l.Rock)
                {
                    return null;
                }

                double sin = (xm - xc) / r;
                double cos = Math.Sqrt(Math.Max(1e-12, 1 - sin * sin));
                double w = m.Column(xm, bas, top) * b;
                double? hw = m.Water?.At(xm);
                double pond = hw.HasValue ? m.GammaW * Math.Max(0, hw.Value - top) * b : 0;
                double q = m.Surcharge(xm - b / 2, xm + b / 2) + pond;
                double u = hw.HasValue ? m.GammaW * Math.Max(0, hw.Value - bas) : 0;
                slices.Add(new Slice
                {
                    X = xm, B = b, Top = top, Base = bas, H = h, Sin = sin, Cos = cos, W = w, Q = q, U = u,
                    C = l.C, TanPhi = l.TanPhi, Phi = l.Phi, Layer = li,
                });
            }

            if (slices.Count == 0 || depth < 0.05)
            {
                return null;
            }

            double s = slices.Sum(sl => (sl.W + sl.Q) * sl.Sin) >= 0 ? 1.0 : -1.0;
            double drive = 0;
            foreach (Slice sl in slices)
            {
                sl.SinS = s * sl.Sin;
                double yg = 0.5 * (sl.Top + sl.Base);
                drive += (sl.W + sl.Q) * sl.SinS + m.Kh * sl.W * (yc - yg) / r;
            }

            if (drive <= 1e-9)
            {
                return null;
            }

            double Fellenius()
            {
                double res = 0;
                foreach (Slice sl in slices)
                {
                    double len = sl.B / sl.Cos;
                    double nn = (sl.W + sl.Q) * sl.Cos - m.Kh * sl.W * sl.SinS - sl.U * len;
                    sl.N = Math.Max(0, nn);
                    sl.T = sl.C * len + sl.N * sl.TanPhi;
                    res += sl.T;
                }

                return res / drive;
            }

            double Bishop(double f)
            {
                for (int it = 0; it < 200; it++)
                {
                    double res = 0;
                    foreach (Slice sl in slices)
                    {
                        double ma = sl.Cos + sl.SinS * sl.TanPhi / f;
                        sl.MaFloor = ma < MinMAlpha;
                        ma = Math.Max(ma, MinMAlpha);
                        double eff = Math.Max(0, sl.W + sl.Q - sl.U * sl.B);
                        sl.T = (sl.C * sl.B + eff * sl.TanPhi) / ma;
                        res += sl.T;
                    }

                    double f2 = res / drive;
                    if (Math.Abs(f2 - f) < 1e-5)
                    {
                        return f2;
                    }

                    f = f2;
                }

                return f;
            }

            double fFel = Fellenius();
            double fos = fellenius ? fFel : Bishop(Math.Max(fFel, 0.05));
            if (!detail)
            {
                return new Analysis { Fos = fos };
            }

            var outRes = new SlopeResult
            {
                Fos = fos,
                Method = fellenius ? SlopeMethod.Fellenius : SlopeMethod.Bishop,
                Circle = new SlipCircle(xc, yc, r),
                EntryX = xl,
                EntryY = m.Ground.At(xl),
                ExitX = xr,
                ExitY = m.Ground.At(xr),
                FosBishop = fellenius ? Bishop(Math.Max(fFel, 0.05)) : fos,
                FosFellenius = fFel,
                Driving = drive,
                FailsTowardsLeft = s > 0,
            };
            if (fellenius)
            {
                Fellenius(); // the slice forces of the method reported
            }
            else if (slices.Any(sl => sl.MaFloor))
            {
                outRes.Warnings.Add("Bishop's m-alpha fell below 0.2 at the toe of this circle; check it with Fellenius.");
            }

            foreach (Slice sl in slices)
            {
                outRes.Slices.Add(new SlopeSlice
                {
                    X = sl.X, Width = sl.B, Top = sl.Top, Base = sl.Base,
                    Alpha = Math.Asin(Math.Max(-1, Math.Min(1, sl.SinS))) * 180 / Math.PI,
                    W = sl.W, Q = sl.Q, U = sl.U, C = sl.C, Phi = sl.Phi, Layer = sl.Layer, T = sl.T,
                });
            }

            outRes.Resisting = slices.Sum(sl => sl.T);
            return new Analysis { Fos = fos, Detail = outRes };
        }

        // ── search ────────────────────────────────────────────────────────

        private sealed class Found
        {
            public double Xc, Yc, R;
            public int Tried;
            public List<GridCentre> Grid = new List<GridCentre>();
            public List<(double F, double Xc, double Yc, double R)> All = new List<(double, double, double, double)>();
            public SlopeSearch Range = new SlopeSearch();
        }

        /// <summary>The search APSoil uses when none is given: centres above the middle half of the section.</summary>
        public static SlopeSearch DefaultSearch(IReadOnlyList<Point2> ground)
        {
            double x0 = ground.Min(p => p.X), x1 = ground.Max(p => p.X);
            double top = ground.Max(p => p.Y), low = ground.Min(p => p.Y);
            double h = Math.Max(top - low, 1.0), l = x1 - x0;
            return new SlopeSearch
            {
                X1 = x0 + 0.25 * l, X2 = x1 - 0.25 * l, Y1 = top + 0.2 * h, Y2 = top + 1.5 * h,
                Nx = 12, Ny = 12, Nr = 15, YBottom = low - 0.5 * h, Refine = true,
            };
        }

        private static Found? Search(Model m, SlopeSearch cfg, bool fellenius, int n)
        {
            SlopeSearch d = DefaultSearch(Enumerable.Range(0, m.Ground.Xs.Length).Select(i => new Point2(m.Ground.Xs[i], m.Ground.Ys[i])).ToList());
            double x1 = Math.Min(cfg.X1 ?? d.X1!.Value, cfg.X2 ?? d.X2!.Value), x2 = Math.Max(cfg.X1 ?? d.X1!.Value, cfg.X2 ?? d.X2!.Value);
            double y1 = Math.Min(cfg.Y1 ?? d.Y1!.Value, cfg.Y2 ?? d.Y2!.Value), y2 = Math.Max(cfg.Y1 ?? d.Y1!.Value, cfg.Y2 ?? d.Y2!.Value);
            int nx = Math.Max(1, Math.Min(40, cfg.Nx ?? 12));
            int ny = Math.Max(1, Math.Min(40, cfg.Ny ?? 12));
            int nr = Math.Max(1, Math.Min(60, cfg.Nr ?? 15));
            double yBot = cfg.YBottom ?? d.YBottom!.Value;
            double tTop = m.YTop - 0.05 * Math.Max(m.YTop - m.YLow, 1.0);
            var found = new Found();
            for (int i = 0; i < nx; i++)
            {
                double xc = x1 + (x2 - x1) * (nx > 1 ? (double)i / (nx - 1) : 0.5);
                for (int j = 0; j < ny; j++)
                {
                    double yc = y1 + (y2 - y1) * (ny > 1 ? (double)j / (ny - 1) : 0.5);
                    double? best = null;
                    for (int k = 0; k < nr; k++)
                    {
                        double yt = tTop + (yBot - tTop) * ((k + 1.0) / nr);
                        double r = yc - yt;
                        found.Tried++;
                        Analysis? a = Analyse(m, xc, yc, r, fellenius, n, false);
                        if (a == null)
                        {
                            continue;
                        }

                        found.All.Add((a.Fos, xc, yc, r));
                        if (best == null || a.Fos < best)
                        {
                            best = a.Fos;
                        }
                    }

                    found.Grid.Add(new GridCentre(xc, yc, best));
                }
            }

            if (found.All.Count == 0)
            {
                return null;
            }

            found.All.Sort((p, q) => p.CompareTo(q));
            (double fBest, double bx, double by, double br) = found.All[0];
            if (cfg.Refine ?? true)
            {
                var steps = new[]
                {
                    Math.Max((x2 - x1) / Math.Max(nx - 1, 1), 0.1),
                    Math.Max((y2 - y1) / Math.Max(ny - 1, 1), 0.1),
                    Math.Max((tTop - yBot) / nr, 0.1),
                };
                for (int pass = 0; pass < 8; pass++)
                {
                    bool improved = true;
                    while (improved)
                    {
                        improved = false;
                        for (int dim = 0; dim < 3; dim++)
                        {
                            foreach (int sgn in new[] { 1, -1 })
                            {
                                var c = new[] { bx, by, br };
                                c[dim] += sgn * steps[dim];
                                if (dim == 1)
                                {
                                    c[2] += sgn * steps[dim]; // move the centre, keep the tangent level
                                }

                                if (c[1] - c[2] < yBot - 1e-9)
                                {
                                    continue;
                                }

                                found.Tried++;
                                Analysis? a = Analyse(m, c[0], c[1], c[2], fellenius, n, false);
                                if (a != null && a.Fos < fBest - 1e-6)
                                {
                                    fBest = a.Fos;
                                    bx = c[0];
                                    by = c[1];
                                    br = c[2];
                                    improved = true;
                                }
                            }
                        }
                    }

                    for (int k = 0; k < 3; k++)
                    {
                        steps[k] /= 2;
                    }
                }
            }

            found.Xc = bx;
            found.Yc = by;
            found.R = br;
            if (found.All.Count > 400)
            {
                found.All.RemoveRange(400, found.All.Count - 400);
            }

            found.Range = new SlopeSearch { X1 = x1, X2 = x2, Y1 = y1, Y2 = y2, Nx = nx, Ny = ny, Nr = nr, YBottom = yBot, Refine = cfg.Refine ?? true };
            return found;
        }

        private static List<SlipCircleResult> Distinct(List<(double F, double Xc, double Yc, double R)> circles, int n)
        {
            var outList = new List<SlipCircleResult>();
            foreach (var c in circles)
            {
                if (outList.All(o => Math.Abs(c.Xc - o.Circle.Xc) + Math.Abs(c.Yc - o.Circle.Yc) + Math.Abs(c.R - o.Circle.R) > 0.5))
                {
                    outList.Add(new SlipCircleResult(new SlipCircle(c.Xc, c.Yc, c.R), c.F));
                }

                if (outList.Count >= n)
                {
                    break;
                }
            }

            return outList;
        }
    }

    public enum SlopeMethod
    {
        Bishop,
        Fellenius,
    }

    public sealed class SlopeStratum
    {
        public string Name { get; set; } = "";
        public double Gamma { get; set; } = 18;
        public double? GammaSat { get; set; }
        public double C { get; set; }
        public double Phi { get; set; }
        public bool Rock { get; set; }

        /// <summary>The stratum's lower boundary; null or empty for the last one, which runs on down.</summary>
        public List<Point2>? Bottom { get; set; }
    }

    /// <summary>A vertical load on the surface: a strip (kPa, X1 to X2) or a line load (kN/m at X1).</summary>
    public sealed class SlopeLoad
    {
        public bool IsLine { get; set; }
        public double X1 { get; set; }
        public double X2 { get; set; }
        public double Q { get; set; }
    }

    /// <summary>The grid of centres and the radii tried. Any value left null takes APSoil's default.</summary>
    public sealed class SlopeSearch
    {
        public double? X1 { get; set; }
        public double? X2 { get; set; }
        public double? Y1 { get; set; }
        public double? Y2 { get; set; }
        public int? Nx { get; set; }
        public int? Ny { get; set; }
        public int? Nr { get; set; }
        public double? YBottom { get; set; }
        public bool? Refine { get; set; }
    }

    public sealed class SlopeSection
    {
        public List<Point2> Ground { get; set; } = new List<Point2>();
        public List<SlopeStratum> Strata { get; set; } = new List<SlopeStratum>();
        public List<Point2>? Water { get; set; }
        public List<SlopeLoad>? Loads { get; set; }
        public double Kh { get; set; }
        public double GammaW { get; set; } = SlopeStability.GammaW;
        public SlopeMethod Method { get; set; } = SlopeMethod.Bishop;
        public int Slices { get; set; } = SlopeStability.DefaultSlices;
        public double TargetFos { get; set; } = 1.5;

        /// <summary>Check this one circle instead of searching.</summary>
        public SlipCircle? Circle { get; set; }

        public SlopeSearch? Search { get; set; }
    }

    public readonly struct SlipCircle
    {
        public SlipCircle(double xc, double yc, double r)
        {
            Xc = xc;
            Yc = yc;
            R = r;
        }

        public double Xc { get; }
        public double Yc { get; }
        public double R { get; }
    }

    public readonly struct SlipCircleResult
    {
        public SlipCircleResult(SlipCircle circle, double fos)
        {
            Circle = circle;
            Fos = fos;
        }

        public SlipCircle Circle { get; }
        public double Fos { get; }
    }

    public readonly struct GridCentre
    {
        public GridCentre(double xc, double yc, double? fos)
        {
            Xc = xc;
            Yc = yc;
            Fos = fos;
        }

        public double Xc { get; }
        public double Yc { get; }

        /// <summary>The lowest factor of the circles from this centre, or null if none was valid.</summary>
        public double? Fos { get; }
    }

    public sealed class SlopeSlice
    {
        public double X { get; set; }
        public double Width { get; set; }
        public double Top { get; set; }
        public double Base { get; set; }
        public double Alpha { get; set; }
        public double W { get; set; }
        public double Q { get; set; }
        public double U { get; set; }
        public double C { get; set; }
        public double Phi { get; set; }
        public int Layer { get; set; }
        public double T { get; set; }
    }

    public sealed class SlopeResult
    {
        /// <summary>Set when there is no result; nothing else is then.</summary>
        public string? Error { get; set; }

        public double Fos { get; set; }
        public SlopeMethod Method { get; set; }
        public SlipCircle Circle { get; set; }
        public double EntryX { get; set; }
        public double EntryY { get; set; }
        public double ExitX { get; set; }
        public double ExitY { get; set; }
        public double FosBishop { get; set; }
        public double FosFellenius { get; set; }
        public double Driving { get; set; }
        public double Resisting { get; set; }

        /// <summary>The slip mass moves towards smaller x (the slope faces left).</summary>
        public bool FailsTowardsLeft { get; set; }

        public List<string> Warnings { get; } = new List<string>();
        public List<SlopeSlice> Slices { get; } = new List<SlopeSlice>();
        public List<GridCentre> Grid { get; set; } = new List<GridCentre>();
        public List<SlipCircleResult> Others { get; set; } = new List<SlipCircleResult>();
        public int Tried { get; set; }
        public SlopeSearch? SearchUsed { get; set; }
        public double TargetFos { get; set; }
        public bool Pass { get; set; }
    }
}
