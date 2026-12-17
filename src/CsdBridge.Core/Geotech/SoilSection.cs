using System;
using System.Collections.Generic;
using System.Linq;
using CsdBridge.Core.Civil;
using CsdBridge.Core.Drawing;

namespace CsdBridge.Core.Geotech
{
    /// <summary>A section can't be built; the message says why, for the user.</summary>
    public sealed class GeotechException : Exception
    {
        public GeotechException(string message)
            : base(message)
        {
        }
    }

    /// <summary>The lower boundary of a stratum along the section; null Bottom for the last one, which runs on down.</summary>
    public sealed class SectionStratum
    {
        public SectionStratum(SoilUnit unit, List<Point2>? bottom, bool isFill)
        {
            Unit = unit;
            Bottom = bottom;
            IsFill = isFill;
        }

        public SoilUnit Unit { get; }
        public List<Point2>? Bottom { get; }
        public bool IsFill { get; }
    }

    /// <summary>
    /// A soil profile along a section line (x = chainage, y = level), interpolated between the boreholes
    /// near it, under the design surface: what AISLOPE draws and analyses.
    ///
    /// - The soil units are put in one order, top to bottom, that agrees with every borehole. A unit a
    ///   borehole didn't meet has no thickness there, so it wedges out towards that hole.
    /// - Below the end of a hole the last unit logged carries on: units under it are placed at the end
    ///   of the hole.
    /// - Each boundary is interpolated as a depth below the existing surface, straight between boreholes
    ///   and constant past the end ones, so thin layers like topsoil follow the ground between holes.
    /// - Where the design is above the existing surface, the fill unit fills the gap.
    /// - Groundwater, from the holes that met it, is interpolated the same way, and kept below the design
    ///   surface: in a cut it seeps out of the face rather than standing above it.
    /// </summary>
    public sealed class SoilSection
    {
        public List<Point2> Existing { get; private set; } = new List<Point2>();

        /// <summary>The design surface, or null if none was given.</summary>
        public List<Point2>? Design { get; private set; }

        /// <summary>The surface analysed: the design, or the existing ground without one.</summary>
        public List<Point2> Ground => Design ?? Existing;

        /// <summary>Top to bottom, fill (if any) first.</summary>
        public List<SectionStratum> Strata { get; } = new List<SectionStratum>();

        public List<Point2>? Water { get; private set; }

        public List<SectionBorehole> Boreholes { get; private set; } = new List<SectionBorehole>();

        public List<string> Warnings { get; } = new List<string>();

        public static SoilSection Build(GroundProfile existing, GroundProfile? design, IReadOnlyList<SectionBorehole> boreholes, GeotechSettings settings)
        {
            var bhs = boreholes.OrderBy(b => b.Chainage).ToList();
            if (bhs.Count == 0)
            {
                throw new GeotechException(
                    $"No borehole is within {settings.BoreholeCorridor:0.#} m of the section line. Log one with AIBOREHOLE, " +
                    "or widen the borehole corridor in AISLOPESETUP.");
            }

            foreach (SectionBorehole b in bhs)
            {
                string? problem = b.Log.Problem();
                if (problem != null)
                {
                    throw new GeotechException(problem);
                }
            }

            List<string> order = UnitOrder(bhs);
            var missing = order.Where(u => settings.Unit(u) == null).ToList();
            var sec = new SoilSection { Boreholes = bhs };
            sec.Existing = existing.Points.Select(p => new Point2(p.Chainage, p.Level)).ToList();
            sec.Design = design?.Points.Select(p => new Point2(p.Chainage, p.Level)).ToList();

            bool fill = design != null && design.Points.Any(p => p.Level > existing.LevelAt(p.Chainage) + 0.01);
            SoilUnit? fillUnit = fill ? settings.Unit(settings.FillUnit) : null;
            if (fill && fillUnit == null)
            {
                missing.Add(settings.FillUnit);
            }

            if (missing.Count > 0)
            {
                throw new GeotechException(
                    $"Give these soil units their strength in AISLOPESETUP first: {string.Join(", ", missing.Distinct(StringComparer.OrdinalIgnoreCase))}.");
            }

            if (design != null && (design.Start < existing.Start - 1 || design.End > existing.End + 1))
            {
                sec.Warnings.Add("The design surface runs past the existing surface along this line; the existing levels are held level beyond their ends.");
            }

            // Levels everywhere either surface has one, and at each borehole.
            double lo = sec.Ground[0].X, hi = sec.Ground[sec.Ground.Count - 1].X;
            var xs = sec.Existing.Select(p => p.X)
                .Concat(sec.Design?.Select(p => p.X) ?? Enumerable.Empty<double>())
                .Concat(bhs.Select(b => b.Chainage))
                .Where(x => x >= lo - 1e-9 && x <= hi + 1e-9)
                .Concat(new[] { lo, hi })
                .OrderBy(x => x)
                .ToList();
            xs = xs.Where((x, i) => i == 0 || x - xs[i - 1] > 1e-6).ToList();

            if (fillUnit != null)
            {
                sec.Strata.Add(new SectionStratum(fillUnit, xs.Select(x => new Point2(x, existing.LevelAt(x))).ToList(), true));
            }

            // Depth of each unit's bottom at each borehole, in the one order.
            var depths = bhs.Select(b => BottomDepths(b.Log, order)).ToList();
            for (int u = 0; u < order.Count; u++)
            {
                List<Point2>? bottom = null;
                if (u < order.Count - 1)
                {
                    var known = bhs.Select((b, i) => new GroundPoint(b.Chainage, depths[i][u])).ToList();
                    bottom = xs.Select(x => new Point2(x, existing.LevelAt(x) - Interpolate(known, x))).ToList();
                }

                sec.Strata.Add(new SectionStratum(settings.Unit(order[u])!, bottom, false));
            }

            var wet = bhs.Where(b => b.Log.WaterDepth.HasValue).Select(b => new GroundPoint(b.Chainage, b.Log.WaterDepth!.Value)).ToList();
            if (wet.Count > 0)
            {
                // Not above the analysed surface: water interpolated between holes would otherwise stand in a cut.
                GroundProfile analysed = design ?? existing;
                sec.Water = xs.Select(x => new Point2(x, Math.Min(analysed.LevelAt(x), existing.LevelAt(x) - Interpolate(wet, x)))).ToList();
            }

            return sec;
        }

        /// <summary>The section as APSoil's slope engine takes it.</summary>
        public SlopeSection ToSlopeSection(GeotechSettings settings) => new SlopeSection
        {
            Ground = Ground,
            Strata = Strata.Select(s => new SlopeStratum
            {
                Name = s.Unit.Name,
                Gamma = s.Unit.Gamma,
                GammaSat = s.Unit.GammaSat,
                C = s.Unit.C,
                Phi = s.Unit.Phi,
                Rock = s.Unit.Rock,
                Bottom = s.Bottom,
            }).ToList(),
            Water = Water,
            Kh = settings.Kh,
            Method = string.Equals(settings.Method, "fellenius", StringComparison.OrdinalIgnoreCase) ? SlopeMethod.Fellenius : SlopeMethod.Bishop,
            TargetFos = settings.TargetFos,
        };

        /// <summary>
        /// One top-to-bottom order of every unit logged that agrees with each borehole: units in the order
        /// they are first met, moved down only as far as some hole needs.
        /// </summary>
        internal static List<string> UnitOrder(IReadOnlyList<SectionBorehole> bhs)
        {
            var names = new List<string>();
            var key = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var below = new List<HashSet<int>>();
            var where = new List<string>();
            foreach (SectionBorehole b in bhs)
            {
                int prev = -1;
                foreach (BoreholeLayer l in b.Log.Layers)
                {
                    string name = l.Unit.Trim();
                    if (!key.TryGetValue(name, out int k))
                    {
                        k = names.Count;
                        key[name] = k;
                        names.Add(name);
                        below.Add(new HashSet<int>());
                        where.Add(b.Log.Id);
                    }

                    if (prev >= 0 && prev != k)
                    {
                        below[prev].Add(k);
                    }

                    prev = k;
                }
            }

            var into = new int[names.Count];
            foreach (HashSet<int> set in below)
            {
                foreach (int k in set)
                {
                    into[k]++;
                }
            }

            var order = new List<string>();
            var done = new bool[names.Count];
            while (order.Count < names.Count)
            {
                int next = Enumerable.Range(0, names.Count).Where(k => !done[k] && into[k] == 0).DefaultIfEmpty(-1).First();
                if (next < 0)
                {
                    var stuck = Enumerable.Range(0, names.Count).Where(k => !done[k]).Select(k => names[k]).ToList();
                    throw new GeotechException(
                        $"The boreholes log {string.Join(", ", stuck)} in different orders, so they can't be joined into one profile. " +
                        "A unit that appears at two levels needs two names (e.g. \"Clay\" and \"Clay 2\").");
                }

                done[next] = true;
                order.Add(names[next]);
                foreach (int k in below[next])
                {
                    into[k]--;
                }
            }

            return order;
        }

        /// <summary>Depth below ground of each unit's bottom at one hole; a unit not met has no thickness.</summary>
        internal static double[] BottomDepths(BoreholeLog log, List<string> order)
        {
            var result = new double[order.Count];
            double d = 0;
            for (int u = 0; u < order.Count; u++)
            {
                BoreholeLayer? last = log.Layers.LastOrDefault(l => string.Equals(l.Unit.Trim(), order[u], StringComparison.OrdinalIgnoreCase));
                if (last != null)
                {
                    d = last.Bottom;
                }

                result[u] = d;
            }

            return result;
        }

        /// <summary>Straight between the known points, constant past the ends (points sorted by chainage).</summary>
        internal static double Interpolate(List<GroundPoint> known, double x)
        {
            if (x <= known[0].Chainage)
            {
                return known[0].Level;
            }

            for (int i = 1; i < known.Count; i++)
            {
                if (x <= known[i].Chainage)
                {
                    GroundPoint a = known[i - 1], b = known[i];
                    double span = b.Chainage - a.Chainage;
                    return span <= 1e-9 ? b.Level : a.Level + (b.Level - a.Level) * (x - a.Chainage) / span;
                }
            }

            return known[known.Count - 1].Level;
        }
    }
}
