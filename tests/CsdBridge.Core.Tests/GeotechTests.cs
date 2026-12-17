using System;
using System.Collections.Generic;
using System.Linq;
using CsdBridge.Core.Civil;
using CsdBridge.Core.Drawing;
using CsdBridge.Core.Geotech;
using Xunit;

namespace CsdBridge.Core.Tests
{
    public class GeotechTests
    {
        private static List<Point2> Pts(params double[] xy) =>
            Enumerable.Range(0, xy.Length / 2).Select(i => new Point2(xy[2 * i], xy[2 * i + 1])).ToList();

        // ACADS benchmark 1(a), as in APSoil's own tests: published FoS 1.00.
        private static SlopeSection Acads() => new SlopeSection
        {
            Ground = Pts(20, 25, 30, 25, 50, 35, 70, 35),
            Strata =
            {
                new SlopeStratum { Name = "Soil", Gamma = 20, C = 3, Phi = 19.6, Bottom = Pts(0, 20, 100, 20) },
                new SlopeStratum { Name = "Rock", Gamma = 22, C = 100, Phi = 40, Rock = true },
            },
            Search = new SlopeSearch { X1 = 25, X2 = 45, Y1 = 36, Y2 = 55, Nx = 10, Ny = 10, Nr = 12, YBottom = 20 },
        };

        // Expected values are APSoil's (as3500design slope_engine.py) for the same sections, so the port
        // must give the same circle, not merely a similar factor.
        [Theory]
        [InlineData("bishop", 0.9850675694302584, 29.72222222222222, 53.25173611111111, 28.248480902777764, 1386)]
        [InlineData("fellenius", 0.9421676435786956, 32.04861111111111, 47.71006944444445, 22.80121527777778, 1314)]
        [InlineData("loaded", 0.5198633777237911, 32.77777777777777, 48.00694444444444, 23.17361111111111, 1266)]
        public void SearchMatchesApsoil(string variant, double fos, double xc, double yc, double r, int tried)
        {
            SlopeSection s = Acads();
            if (variant == "fellenius")
            {
                s.Method = SlopeMethod.Fellenius;
            }
            else if (variant == "loaded")
            {
                s.Water = Pts(20, 25, 30, 25, 50, 33, 70, 33);
                s.Kh = 0.1;
                s.Loads = new List<SlopeLoad>
                {
                    new SlopeLoad { X1 = 50, X2 = 56, Q = 20 },
                    new SlopeLoad { IsLine = true, X1 = 50.5, Q = 50 },
                };
            }

            SlopeResult res = SlopeStability.Calculate(s);
            Assert.Null(res.Error);
            Assert.Equal(fos, res.Fos, 6);
            Assert.Equal(xc, res.Circle.Xc, 6);
            Assert.Equal(yc, res.Circle.Yc, 6);
            Assert.Equal(r, res.Circle.R, 6);
            Assert.Equal(tried, res.Tried);
            Assert.True(res.FailsTowardsLeft);
        }

        [Fact]
        public void DefaultSearchAndLayeredWaterMatchApsoil()
        {
            var s = new SlopeSection
            {
                Ground = Pts(0, 0, 10, 0, 30, 10, 40, 10),
                Strata =
                {
                    new SlopeStratum { Gamma = 18, C = 5, Phi = 30, Bottom = Pts(0, 5, 20, 4, 40, 6) },
                    new SlopeStratum { Gamma = 19, GammaSat = 20, C = 2, Phi = 26 },
                },
                Water = Pts(0, 1, 40, 6),
            };
            SlopeResult res = SlopeStability.Calculate(s);
            Assert.Equal(0.2648190268380015, res.Fos, 6);
            Assert.Equal(8.002130681818182, res.Circle.Yc, 6);
            Assert.Equal(2244, res.Tried);
        }

        [Fact]
        public void OneCircleAndBadInput()
        {
            SlopeSection s = Acads();
            s.Circle = new SlipCircle(30.17, 51.8, 26.8);
            SlopeResult res = SlopeStability.Calculate(s);
            Assert.Equal(0.9857793720272273, res.Fos, 6);
            Assert.Equal(res.Fos, res.Resisting / res.Driving, 3);

            s.Circle = new SlipCircle(0, 100, 5);
            Assert.NotNull(SlopeStability.Calculate(s).Error);
            Assert.NotNull(SlopeStability.Calculate(new SlopeSection { Ground = Pts(0, 0, 5, 1) }).Error);
        }

        private static SectionBorehole Bh(string id, double ch, double? water, params (string Unit, double Bottom)[] layers) =>
            new SectionBorehole(new BoreholeLog
            {
                Id = id,
                WaterDepth = water,
                Layers = layers.Select(l => new BoreholeLayer { Unit = l.Unit, Bottom = l.Bottom }).ToList(),
            }, ch, 0);

        [Fact]
        public void UnitsAreMergedIntoOneOrder()
        {
            var bhs = new[]
            {
                Bh("BH1", 0, null, ("Topsoil", 0.3), ("Clay", 2), ("Rock", 4)),
                Bh("BH2", 10, null, ("Topsoil", 0.2), ("Sand", 1), ("Clay", 3)),
            };
            Assert.Equal(new[] { "Topsoil", "Sand", "Clay", "Rock" }, SoilSection.UnitOrder(bhs));

            // A unit BH2 didn't meet has no thickness there; below the end of a hole units sit at the end.
            List<string> order = SoilSection.UnitOrder(bhs);
            Assert.Equal(new[] { 0.3, 0.3, 2, 4 }, SoilSection.BottomDepths(bhs[0].Log, order));
            Assert.Equal(new[] { 0.2, 1, 3, 3 }, SoilSection.BottomDepths(bhs[1].Log, order));

            var crossed = new[] { Bh("A", 0, null, ("Clay", 1), ("Sand", 2)), Bh("B", 5, null, ("Sand", 1), ("Clay", 2)) };
            GeotechException ex = Assert.Throws<GeotechException>(() => SoilSection.UnitOrder(crossed));
            Assert.Contains("different orders", ex.Message);
        }

        private static GeotechSettings Settings() => new GeotechSettings
        {
            Units =
            {
                new SoilUnit { Name = "Clay", Gamma = 18, C = 5, Phi = 25 },
                new SoilUnit { Name = "Rock", Gamma = 22, C = 100, Phi = 40, Rock = true },
            },
        };

        private static GroundProfile Profile(Func<double, double> level, double end = 60, double step = 1) =>
            new GroundProfile(Enumerable.Range(0, (int)(end / step) + 1).Select(i => new GroundPoint(i * step, level(i * step))));

        [Fact]
        public void ProfileIsInterpolatedBelowTheExistingSurface()
        {
            GroundProfile existing = Profile(c => 20 - 0.1 * c);
            // A 1:1.5 cut batter from RL 18 down to RL 10, then level.
            GroundProfile design = Profile(c => c < 20 ? 18 : c > 32 ? 10 : 18 - (c - 20) / 1.5);
            var bhs = new[] { Bh("BH2", 40, 5, ("Clay", 6), ("Rock", 9)), Bh("BH1", 10, 3, ("Clay", 2), ("Rock", 5)) };

            SoilSection sec = SoilSection.Build(existing, design, bhs, Settings());
            Assert.Equal(new[] { "BH1", "BH2" }, sec.Boreholes.Select(b => b.Log.Id));
            Assert.Equal(2, sec.Strata.Count);       // the design is all in cut: no fill
            Assert.Null(sec.Strata[1].Bottom);        // rock runs on down
            List<Point2> clayBottom = sec.Strata[0].Bottom!;
            Assert.Equal(19 - 2, SlopeSectionDrawing.LevelAt(clayBottom, 10), 6);
            Assert.Equal(17.5 - 4, SlopeSectionDrawing.LevelAt(clayBottom, 25), 6);   // depth halfway, 2 to 6
            Assert.Equal(20 - 2, SlopeSectionDrawing.LevelAt(clayBottom, 0), 6);      // constant past the end hole
            Assert.Equal(17.5 - 4, SlopeSectionDrawing.LevelAt(sec.Water!, 25), 6);

            SlopeResult res = SlopeStability.Calculate(sec.ToSlopeSection(Settings()));
            Assert.Null(res.Error);
            Assert.True(res.Fos > 0.3 && res.Fos < 10);

            List<EntitySpec> drawn = SlopeSectionDrawing.Build(sec, res, new Point2(1000, 500), "SECTION A");
            Assert.Single(drawn.OfType<ArcSpec>());
            Assert.Equal(2, drawn.OfType<HatchSpec>().Count());
            Assert.Contains(drawn.OfType<MTextSpec>(), m => m.Text.Contains("SECTION A") && m.Text.Contains("Bishop"));
            Assert.All(drawn.OfType<PolylineSpec>().Where(p => p.Layer == SlopeSectionDrawing.StrataLayer), p => Assert.True(p.Points.All(q => q.Y > 500)));
        }

        [Fact]
        public void FillGoesBetweenTheSurfacesAndNeedsItsStrength()
        {
            GroundProfile existing = Profile(c => 10);
            GroundProfile design = Profile(c => c < 20 ? 14 : c > 26 ? 10 : 14 - (c - 20) / 1.5);
            var bhs = new[] { Bh("BH1", 30, null, ("Clay", 3), ("Rock", 5)) };
            GeotechSettings s = Settings();
            s.Units.Clear();
            s.Units.Add(new SoilUnit { Name = "Clay" });
            GeotechException ex = Assert.Throws<GeotechException>(() => SoilSection.Build(existing, design, bhs, s));
            Assert.Contains("Rock", ex.Message);
            Assert.Contains("Fill", ex.Message);

            s = Settings();
            s.Units.Add(new SoilUnit { Name = "fill", Gamma = 19, C = 2, Phi = 30 });
            SoilSection sec = SoilSection.Build(existing, design, bhs, s);
            Assert.True(sec.Strata[0].IsFill);
            Assert.Equal(10, sec.Strata[0].Bottom![0].Y, 6);
            Assert.Null(SlopeStability.Calculate(sec.ToSlopeSection(s)).Error);
        }

        [Fact]
        public void NoBoreholeOrABadLogIsExplained()
        {
            GroundProfile g = Profile(c => 10);
            Assert.Contains("AIBOREHOLE", Assert.Throws<GeotechException>(() => SoilSection.Build(g, null, Array.Empty<SectionBorehole>(), Settings())).Message);
            var bad = new[] { Bh("BH9", 5, null, ("Clay", 3), ("Rock", 2)) };
            Assert.Contains("BH9", Assert.Throws<GeotechException>(() => SoilSection.Build(g, null, bad, Settings())).Message);
        }

        [Fact]
        public void SettingsAndLogsRoundTrip()
        {
            GeotechSettings s = Settings();
            s.ExistingSurface = "EX";
            s.DesignSurface = "DES";
            GeotechSettings back = GeotechSettings.FromJson(s.ToJson());
            Assert.Equal("DES", back.DesignSurface);
            Assert.Equal(3, back.Units.Count);
            Assert.True(back.Unit("rock")!.Rock);

            BoreholeLog log = Bh("BH1", 0, 1.2, ("Clay", 2)).Log;
            Assert.Equal(1.2, BoreholeLog.FromJson(log.ToJson()).WaterDepth);
        }
    }
}
