using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using CsdBridge.Core.Drawing;

namespace CsdBridge.Core.Geotech
{
    /// <summary>
    /// The section AISLOPE draws: the soil profile (strata hatched, boundaries, water), the boreholes,
    /// the existing and design surfaces, the critical slip circle, a chainage and level frame, and a
    /// note of the result. Drawn true scale (1:1 horizontal and vertical, as a slope must be) with its
    /// datum corner at the picked point. Worked out here so it can be tested without BricsCAD.
    /// </summary>
    public static class SlopeSectionDrawing
    {
        public const string SectionLayer = "GEO-SECTION";
        public const string ExistingLayer = "GEO-SECTION-EXISTING";
        public const string StrataLayer = "GEO-STRATA";
        public const string HatchLayer = "GEO-STRATA-HATCH";
        public const string WaterLayer = "GEO-WATER";
        public const string BoreholeLayer = "GEO-BOREHOLE";
        public const string SlipLayer = "GEO-SLIP";
        public const string TextLayer = "GEO-TEXT";

        private static readonly short[] Palette = { 42, 32, 52, 62, 142, 152, 192, 212, 252, 22 };

        public static List<LayerSpec> Layers() => new List<LayerSpec>
        {
            new LayerSpec { Name = SectionLayer, ColorIndex = 7, LineweightMm = 0.35, Description = "Slope section: design surface" },
            new LayerSpec { Name = ExistingLayer, ColorIndex = 8, Description = "Slope section: existing surface" },
            new LayerSpec { Name = StrataLayer, ColorIndex = 33, Description = "Slope section: stratum boundaries" },
            new LayerSpec { Name = HatchLayer, ColorIndex = 254, Description = "Slope section: strata" },
            new LayerSpec { Name = WaterLayer, ColorIndex = 5, Description = "Slope section: groundwater" },
            new LayerSpec { Name = BoreholeLayer, ColorIndex = 6, Description = "Boreholes" },
            new LayerSpec { Name = SlipLayer, ColorIndex = 1, LineweightMm = 0.3, Description = "Slope section: critical slip circle" },
            new LayerSpec { Name = TextLayer, ColorIndex = 7, Description = "Slope section: text" },
        };

        public static List<EntitySpec> Build(SoilSection sec, SlopeResult? result, Point2 at, string title)
        {
            var e = new List<EntitySpec>();
            List<Point2> ground = sec.Ground;
            double ch0 = ground[0].X, ch1 = ground[ground.Count - 1].X;
            double len = ch1 - ch0;
            double top = ground.Concat(sec.Existing).Max(p => p.Y);
            double low = ground.Concat(sec.Existing).Min(p => p.Y);
            double h = Math.Max(top - low, 1);

            // The section goes down past the deepest of: half its height, the boreholes, the slip circle.
            double bottom = low - Math.Max(2, 0.5 * h);
            foreach (SectionBorehole b in sec.Boreholes)
            {
                bottom = Math.Min(bottom, LevelAt(sec.Existing, b.Chainage) - b.Log.Layers[b.Log.Layers.Count - 1].Bottom - 1);
            }

            if (result != null && result.Error == null)
            {
                bottom = Math.Min(bottom, result.Circle.Yc - result.Circle.R - 1);
            }

            double datum = Math.Floor(bottom);
            double th = Math.Max(0.25, Math.Round(len / 120, 2));
            Point2 P(double ch, double lvl) => new Point2(at.X + ch - ch0, at.Y + lvl - datum);

            // Strata: each stratum lies below every boundary above it and the ground (as the analysis reads them).
            var xs = ground.Select(p => p.X).ToList();
            var above = xs.Select(x => LevelAt(ground, x)).ToArray();
            for (int i = 0; i < sec.Strata.Count; i++)
            {
                SectionStratum s = sec.Strata[i];
                double[] under = s.Bottom == null
                    ? xs.Select(_ => datum).ToArray()
                    : xs.Select((x, k) => Math.Min(above[k], LevelAt(s.Bottom, x))).ToArray();
                if (xs.Select((_, k) => above[k] - under[k]).Max() > 0.01)
                {
                    var loop = xs.Select((x, k) => P(x, above[k])).Concat(xs.Select((x, k) => P(x, under[k])).Reverse()).ToList();
                    e.Add(new HatchSpec
                    {
                        Layer = HatchLayer,
                        ColorIndex = s.IsFill ? (short)9 : Palette[i % Palette.Length],
                        Loops = { new PolylineSpec { Points = loop, Closed = true } },
                    });
                    // Labelled where it is thickest, away from the frame at the ends.
                    int km = Enumerable.Range(xs.Count / 10, Math.Max(1, xs.Count * 8 / 10)).OrderByDescending(k => above[k] - under[k]).First();
                    if (above[km] - under[km] > 1.5 * th)
                    {
                        e.Add(new TextSpec
                        {
                            Layer = TextLayer, Height = 0.8 * th, Align = TextAlign.MiddleCenter,
                            Position = P(xs[km], 0.5 * (above[km] + under[km])), Text = s.Unit.Name,
                        });
                    }
                }

                if (s.Bottom != null)
                {
                    e.Add(new PolylineSpec { Layer = StrataLayer, Points = xs.Select((x, k) => P(x, under[k])).ToList() });
                }

                above = under;
            }

            e.Add(new PolylineSpec { Layer = ExistingLayer, Points = sec.Existing.Select(p => P(p.X, p.Y)).ToList() });
            if (sec.Design != null)
            {
                e.Add(new PolylineSpec { Layer = SectionLayer, Points = sec.Design.Select(p => P(p.X, p.Y)).ToList() });
            }

            if (sec.Water != null)
            {
                e.Add(new PolylineSpec { Layer = WaterLayer, Points = sec.Water.Select(p => P(p.X, p.Y)).ToList() });
            }

            foreach (SectionBorehole b in sec.Boreholes)
            {
                double g = LevelAt(sec.Existing, b.Chainage);
                BoreholeLog log = b.Log;
                e.Add(new LineSpec { Layer = BoreholeLayer, Start = P(b.Chainage, g), End = P(b.Chainage, g - log.Layers[log.Layers.Count - 1].Bottom) });
                e.Add(new TextSpec
                {
                    Layer = BoreholeLayer, Height = th, Align = TextAlign.Center, Position = P(b.Chainage, g + 0.8 * th),
                    Text = b.Offset >= 0.5 ? $"{log.Id} ({F(b.Offset, 1)} m off)" : log.Id,
                });
                double from = 0;
                foreach (BoreholeLayer l in log.Layers)
                {
                    e.Add(new LineSpec { Layer = BoreholeLayer, Start = P(b.Chainage - 0.4 * th, g - l.Bottom), End = P(b.Chainage + 0.4 * th, g - l.Bottom) });
                    e.Add(new TextSpec
                    {
                        Layer = BoreholeLayer, Height = 0.5 * th, Position = P(b.Chainage + 0.6 * th, g - 0.5 * (from + l.Bottom) - 0.25 * th),
                        Text = $"{l.Unit} {F(from, 1)}-{F(l.Bottom, 1)}",
                    });
                    from = l.Bottom;
                }

                if (log.WaterDepth is double wd)
                {
                    Point2 w = P(b.Chainage, g - wd);
                    e.Add(new PolylineSpec
                    {
                        Layer = WaterLayer, Closed = true,
                        Points = { new Point2(w.X, w.Y), new Point2(w.X - 0.4 * th, w.Y + 0.6 * th), new Point2(w.X + 0.4 * th, w.Y + 0.6 * th) },
                    });
                }
            }

            if (result != null && result.Error == null)
            {
                AddSlip(e, result, P, th);
            }

            AddFrame(e, ch0, ch1, datum, Math.Ceiling(top + 2 * th), P, th);
            e.Add(new MTextSpec
            {
                Layer = TextLayer, Height = th, Width = Math.Max(len, 40 * th), Position = P(ch0, datum - 3 * th),
                Text = Note(sec, result, title),
            });
            return e;
        }

        private static void AddSlip(List<EntitySpec> e, SlopeResult r, Func<double, double, Point2> P, double th)
        {
            short colour = r.Pass ? (short)3 : (short)1;
            SlipCircle c = r.Circle;
            double a0 = Math.Atan2(r.EntryY - c.Yc, r.EntryX - c.Xc) * 180 / Math.PI;
            double a1 = Math.Atan2(r.ExitY - c.Yc, r.ExitX - c.Xc) * 180 / Math.PI;
            Point2 centre = P(c.Xc, c.Yc);
            e.Add(new ArcSpec { Layer = SlipLayer, ColorIndex = colour, Center = centre, Radius = c.R, StartAngleDeg = Norm(a0), EndAngleDeg = Norm(a1) });
            e.Add(new LineSpec { Layer = SlipLayer, ColorIndex = colour, Start = centre, End = P(r.EntryX, r.EntryY) });
            e.Add(new LineSpec { Layer = SlipLayer, ColorIndex = colour, Start = centre, End = P(r.ExitX, r.ExitY) });
            e.Add(new CircleSpec { Layer = SlipLayer, ColorIndex = colour, Center = centre, Radius = 0.3 * th });
            e.Add(new TextSpec
            {
                Layer = SlipLayer, ColorIndex = colour, Height = 1.2 * th, Align = TextAlign.Center,
                Position = new Point2(centre.X, centre.Y + 0.8 * th),
                Text = $"FoS {F(r.Fos, 2)}",
            });
        }

        private static void AddFrame(List<EntitySpec> e, double ch0, double ch1, double datum, double topLevel, Func<double, double, Point2> P, double th)
        {
            double step = NiceStep(ch1 - ch0);
            e.Add(new LineSpec { Layer = TextLayer, Start = P(ch0, datum), End = P(ch1, datum) });
            e.Add(new LineSpec { Layer = TextLayer, Start = P(ch0, datum), End = P(ch0, topLevel) });
            for (double ch = Math.Ceiling(ch0 / step - 1e-9) * step; ch <= ch1 + 1e-9; ch += step)
            {
                e.Add(new LineSpec { Layer = TextLayer, Start = P(ch, datum), End = P(ch, datum - 0.5 * th) });
                e.Add(new TextSpec { Layer = TextLayer, Height = 0.7 * th, Align = TextAlign.Center, Position = P(ch, datum - 1.5 * th), Text = F(ch, 0) });
            }

            double lstep = NiceStep(topLevel - datum);
            for (double lv = Math.Ceiling(datum / lstep - 1e-9) * lstep; lv <= topLevel + 1e-9; lv += lstep)
            {
                e.Add(new LineSpec { Layer = TextLayer, Start = P(ch0, lv), End = P(ch0 - 0.5 * th, lv) });
                e.Add(new TextSpec { Layer = TextLayer, Height = 0.7 * th, Align = TextAlign.Right, Position = P(ch0 - 0.8 * th, lv - 0.35 * th), Text = F(lv, 1) });
            }
        }

        /// <summary>A round step that gives about 10 divisions: 1, 2, 5, 10, 20, 50 ...</summary>
        internal static double NiceStep(double span)
        {
            double raw = Math.Max(span, 1) / 10;
            double p = Math.Pow(10, Math.Floor(Math.Log10(raw)));
            foreach (double m in new[] { 1.0, 2, 5, 10 })
            {
                if (m * p >= raw)
                {
                    return m * p;
                }
            }

            return 10 * p;
        }

        internal static string Note(SoilSection sec, SlopeResult? r, string title)
        {
            var sb = new StringBuilder();
            sb.Append(@"{\fArial|b1;").Append(Escape(title)).Append("}");
            if (r == null || r.Error != null)
            {
                sb.Append(@"\PNo slope result: ").Append(Escape(r?.Error ?? "the analysis was not run."));
            }
            else
            {
                string method = r.Method == SlopeMethod.Fellenius ? "Fellenius (ordinary method of slices)" : "Bishop's simplified";
                sb.Append(@"\PCritical slip circle: FoS ").Append(F(r.Fos, 2)).Append(" by ").Append(method)
                  .Append(", target ").Append(F(r.TargetFos, 2)).Append(r.Pass ? ": PASS" : ": FAILS")
                  .Append(@"\PBishop ").Append(F(r.FosBishop, 3)).Append(", Fellenius ").Append(F(r.FosFellenius, 3))
                  .Append(". Centre ch ").Append(F(r.Circle.Xc, 2)).Append(" RL ").Append(F(r.Circle.Yc, 2))
                  .Append(", radius ").Append(F(r.Circle.R, 2)).Append(" m; ").Append(r.Tried).Append(" circles tried.");
                foreach (string w in r.Warnings)
                {
                    sb.Append(@"\P").Append(Escape(w));
                }
            }

            sb.Append(@"\PStrata (top to bottom):");
            foreach (SectionStratum s in sec.Strata)
            {
                SoilUnit u = s.Unit;
                sb.Append(@"\P  ").Append(Escape(u.Name)).Append(": γ ").Append(F(u.Gamma, 1));
                if (u.GammaSat.HasValue)
                {
                    sb.Append(" (sat ").Append(F(u.GammaSat.Value, 1)).Append(')');
                }

                sb.Append(" kN/m³, c' ").Append(F(u.C, 1)).Append(" kPa, φ' ").Append(F(u.Phi, 1)).Append("°");
                if (u.Rock)
                {
                    sb.Append(", rock (no slip through it)");
                }

                if (s.IsFill)
                {
                    sb.Append(", fill between the existing and design surfaces");
                }
            }

            sb.Append(@"\PBoreholes: ").Append(string.Join(", ", sec.Boreholes.Select(b => $"{Escape(b.Log.Id)} at ch {F(b.Chainage, 1)}")))
              .Append(". Boundaries interpolated between them as depths below the existing surface; not a substitute for a geotechnical engineer's section.");
            foreach (string w in sec.Warnings)
            {
                sb.Append(@"\P").Append(Escape(w));
            }

            return sb.ToString();
        }

        private static string Escape(string s) => s.Replace("\\", "\\\\").Replace("{", "\\{").Replace("}", "\\}");

        private static double Norm(double deg) => (deg % 360 + 360) % 360;

        private static string F(double v, int decimals) =>
            (Math.Round(v, decimals) == 0 ? 0 : v).ToString("F" + decimals, CultureInfo.InvariantCulture);

        /// <summary>Level of a polyline y(x), held level past its ends.</summary>
        internal static double LevelAt(List<Point2> line, double x)
        {
            if (x <= line[0].X)
            {
                return line[0].Y;
            }

            for (int i = 1; i < line.Count; i++)
            {
                if (x <= line[i].X)
                {
                    Point2 a = line[i - 1], b = line[i];
                    return b.X - a.X <= 1e-12 ? b.Y : a.Y + (b.Y - a.Y) * (x - a.X) / (b.X - a.X);
                }
            }

            return line[line.Count - 1].Y;
        }
    }
}
