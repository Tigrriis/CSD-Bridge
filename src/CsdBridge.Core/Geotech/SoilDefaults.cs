using System;
using System.Collections.Generic;
using System.Linq;

namespace CsdBridge.Core.Geotech
{
    /// <summary>
    /// Starting strengths for a soil unit from its USCS group symbol, or for rock from its name and weathering.
    /// Typical drained values for a first-pass check, deliberately on the low side; AISLOPESETUP shows them
    /// for the engineer to confirm against the report's own parameters.
    /// </summary>
    public static class SoilDefaults
    {
        // gamma, gamma_sat (kN/m3), c' (kPa), phi' (degrees)
        private static readonly Dictionary<string, double[]> Uscs = new Dictionary<string, double[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["GW"] = new[] { 20.0, 21, 0, 36 },
            ["GP"] = new[] { 19.0, 20, 0, 34 },
            ["GM"] = new[] { 19.0, 20, 0, 32 },
            ["GC"] = new[] { 19.0, 20, 2, 30 },
            ["SW"] = new[] { 19.0, 20, 0, 33 },
            ["SP"] = new[] { 18.0, 19.5, 0, 31 },
            ["SM"] = new[] { 18.0, 19.5, 0, 29 },
            ["SC"] = new[] { 18.5, 19.5, 2, 28 },
            ["ML"] = new[] { 17.5, 18.5, 2, 28 },
            ["CL"] = new[] { 18.0, 19, 5, 25 },
            ["CI"] = new[] { 17.5, 18.5, 5, 23 }, // AS 1726 medium plasticity clay
            ["OL"] = new[] { 15.0, 16, 2, 22 },
            ["MH"] = new[] { 16.0, 17, 3, 24 },
            ["CH"] = new[] { 17.0, 18, 5, 20 },
            ["OH"] = new[] { 14.0, 15, 3, 18 },
            ["PT"] = new[] { 11.0, 11, 2, 18 },
        };

        // Unit weight of fresh to moderately weathered rock (kN/m3).
        private static readonly Dictionary<string, double> RockWeight = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
        {
            ["sandstone"] = 23, ["siltstone"] = 23, ["mudstone"] = 22, ["claystone"] = 22, ["shale"] = 23,
            ["limestone"] = 25, ["dolerite"] = 27, ["basalt"] = 27, ["granite"] = 26, ["schist"] = 26,
            ["quartzite"] = 26, ["conglomerate"] = 24, ["tuff"] = 21, ["gneiss"] = 27, ["slate"] = 27,
        };

        /// <summary>
        /// A unit with default strengths. <paramref name="uscs"/> may be dual ("CL-CH", "SC/SM"): the weaker
        /// symbol is used. Rock that is extremely or highly weathered is treated as soil (a slip can pass through).
        /// </summary>
        public static SoilUnit For(string name, string? uscs, string? rock, string? weathering)
        {
            if (!string.IsNullOrWhiteSpace(rock))
            {
                return ForRock(name, rock!, weathering);
            }

            double[]? v = (uscs ?? "").Split(new[] { '-', '/', ' ', ',' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => Uscs.TryGetValue(s.Trim(), out double[]? p) ? p : null)
                .Where(p => p != null)
                .OrderBy(p => p![3])
                .FirstOrDefault();
            if (v == null)
            {
                string n = name.ToLowerInvariant();
                v = n.Contains("topsoil") ? new[] { 16.0, 17, 0, 26 }
                    : n.Contains("fill") ? new[] { 19.0, 20, 2, 28 }
                    : n.Contains("clay") ? Uscs["CH"]
                    : n.Contains("silt") ? Uscs["ML"]
                    : n.Contains("sand") ? Uscs["SM"]
                    : n.Contains("gravel") ? Uscs["GM"]
                    : new[] { 18.0, 19, 2, 26 };
            }

            return new SoilUnit { Name = name, Gamma = v[0], GammaSat = v[1], C = v[2], Phi = v[3] };
        }

        private static SoilUnit ForRock(string name, string rock, string? weathering)
        {
            string w = (weathering ?? "").Trim().ToUpperInvariant();
            double gamma = RockWeight.Where(r => rock.IndexOf(r.Key, StringComparison.OrdinalIgnoreCase) >= 0)
                .Select(r => r.Value).DefaultIfEmpty(24).First();
            if (w.StartsWith("EW") || w.StartsWith("XW") || w.StartsWith("RS") || w.Contains("EXTREME") || w.Contains("RESIDUAL"))
            {
                return new SoilUnit { Name = name, Gamma = 19, GammaSat = 20, C = 5, Phi = 30 };
            }

            if (w.StartsWith("HW") || w.Contains("HIGH") || w.StartsWith("DW") || w.Contains("DISTINCT"))
            {
                return new SoilUnit { Name = name, Gamma = gamma - 2, GammaSat = gamma - 1, C = 10, Phi = 32 };
            }

            return new SoilUnit { Name = name, Gamma = gamma, GammaSat = gamma, C = 100, Phi = 38, Rock = true };
        }
    }
}
