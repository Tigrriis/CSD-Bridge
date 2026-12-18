using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using CsdBridge.Core.Civil;

namespace CsdBridge.Core.Geotech
{
    /// <summary>A soil or rock unit and its strength, as logged in boreholes and used in the slope analysis.</summary>
    public sealed class SoilUnit
    {
        public string Name { get; set; } = "";

        /// <summary>Unit weight above the water table, kN/m3.</summary>
        public double Gamma { get; set; } = 18;

        /// <summary>Saturated unit weight, kN/m3; null means the same as Gamma.</summary>
        public double? GammaSat { get; set; }

        /// <summary>Effective cohesion c', kPa.</summary>
        public double C { get; set; }

        /// <summary>Effective friction angle phi', degrees.</summary>
        public double Phi { get; set; } = 30;

        /// <summary>A slip surface can't pass through it.</summary>
        public bool Rock { get; set; }
    }

    /// <summary>One logged layer: its unit, down to this depth below the ground at the borehole (m).</summary>
    public sealed class BoreholeLayer
    {
        public string Unit { get; set; } = "";
        public double Bottom { get; set; }
    }

    /// <summary>A borehole's log. Its position is the marker's in the drawing, not stored here.</summary>
    public sealed class BoreholeLog
    {
        public string Id { get; set; } = "";

        /// <summary>Top to bottom; the last bottom is the end of the hole.</summary>
        public List<BoreholeLayer> Layers { get; set; } = new List<BoreholeLayer>();

        /// <summary>Depth to groundwater (m), or null if none was met.</summary>
        public double? WaterDepth { get; set; }

        public string? Date { get; set; }
        public string? Notes { get; set; }

        /// <summary>Handle of the ID text drawn beside the marker, so an edit can update it.</summary>
        public string? LabelHandle { get; set; }

        /// <summary>What is wrong with the log, or null if it can be used.</summary>
        public string? Problem()
        {
            string name = string.IsNullOrWhiteSpace(Id) ? "A borehole" : $"Borehole {Id}";
            if (Layers.Count == 0)
            {
                return $"{name} has no layers logged.";
            }

            double last = 0;
            foreach (BoreholeLayer l in Layers)
            {
                if (string.IsNullOrWhiteSpace(l.Unit))
                {
                    return $"{name}: a layer has no soil unit.";
                }

                if (!(l.Bottom > last))
                {
                    return $"{name}: the layer depths must increase down the hole ({l.Unit} ends at {l.Bottom:0.###} m).";
                }

                last = l.Bottom;
            }

            return WaterDepth < 0 ? $"{name}: the water depth can't be negative." : null;
        }

        public string ToJson() => JsonSerializer.Serialize(this, RoadConventions.JsonOptions);

        public static BoreholeLog FromJson(string json) =>
            JsonSerializer.Deserialize<BoreholeLog>(json, RoadConventions.JsonOptions) ?? new BoreholeLog();
    }

    /// <summary>
    /// The slope tools' set-up for one drawing (AISLOPESETUP): which surfaces to cut, the soil units, and
    /// how to run the analysis. Kept in the drawing, so each job has its own and nobody is asked again.
    /// </summary>
    public sealed class GeotechSettings
    {
        /// <summary>The existing (natural) ground surface; the boreholes' depths are measured from it.</summary>
        public string? ExistingSurface { get; set; }

        /// <summary>The design (finished) surface the slope analysis runs on. Empty analyses the existing ground.</summary>
        public string? DesignSurface { get; set; }

        /// <summary>The unit placed between the existing and design surfaces where the design is above the ground.</summary>
        public string FillUnit { get; set; } = "Fill";

        /// <summary>Boreholes further than this from the section line (m) are left out.</summary>
        public double BoreholeCorridor { get; set; } = 30;

        /// <summary>Spacing of the levels taken along the section line (m).</summary>
        public double SampleInterval { get; set; } = 0.5;

        /// <summary>The layer borehole markers, points and labels go on.</summary>
        public string BoreholeLayer { get; set; } = SlopeSectionDrawing.BoreholeLayer;

        public string Method { get; set; } = "bishop";
        public double TargetFos { get; set; } = 1.5;

        /// <summary>Horizontal seismic coefficient kh; 0 for a static check.</summary>
        public double Kh { get; set; }

        public List<SoilUnit> Units { get; set; } = new List<SoilUnit>
        {
            new SoilUnit { Name = "Fill", Gamma = 19, C = 2, Phi = 30 },
        };

        public SoilUnit? Unit(string name) =>
            Units.FirstOrDefault(u => string.Equals(u.Name.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase));

        public string ToJson() => JsonSerializer.Serialize(this, RoadConventions.JsonOptions);

        public static GeotechSettings FromJson(string json) =>
            JsonSerializer.Deserialize<GeotechSettings>(json, RoadConventions.JsonOptions) ?? new GeotechSettings();
    }

    /// <summary>A borehole near the section line: its log and where it falls on the section.</summary>
    public sealed class SectionBorehole
    {
        public SectionBorehole(BoreholeLog log, double chainage, double offset)
        {
            Log = log;
            Chainage = chainage;
            Offset = offset;
        }

        public BoreholeLog Log { get; }
        public double Chainage { get; }

        /// <summary>Distance from the section line (m).</summary>
        public double Offset { get; }
    }
}
