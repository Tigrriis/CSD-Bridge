using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Anthropic;
using Anthropic.Models.Beta.Messages;
using CsdBridge.Core.Byda;

namespace CsdBridge.Core.Geotech
{
    /// <summary>One layer as the report logs it.</summary>
    public sealed class ReportLayer
    {
        public double Bottom { get; set; }
        public string Unit { get; set; } = "";
        public string? Description { get; set; }
        public string? Uscs { get; set; }
        public string? Rock { get; set; }
        public string? Weathering { get; set; }
    }

    /// <summary>A borehole or test pit as the report gives it. Position: grid, or latitude and longitude, or neither.</summary>
    public sealed class ReportBorehole
    {
        public string Id { get; set; } = "";
        public double? Easting { get; set; }
        public double? Northing { get; set; }
        public double? Latitude { get; set; }
        public double? Longitude { get; set; }
        public double? SurfaceRl { get; set; }
        public double? WaterDepth { get; set; }
        public string? Date { get; set; }
        public List<ReportLayer> Layers { get; set; } = new List<ReportLayer>();

        /// <summary>Grid position (MGA) from the report: given, or worked out from latitude and longitude.</summary>
        public bool TryGrid(out double easting, out double northing)
        {
            if (Easting is double e && Northing is double n && e > 100000 && n > 1000000)
            {
                easting = e;
                northing = n;
                return true;
            }

            if (Latitude is double lat && Longitude is double lon && Math.Abs(lat) <= 90 && Math.Abs(lon) <= 180 && lat != 0)
            {
                Mga.FromGeographic(lat, lon, Mga.ZoneFor(lon), out easting, out northing);
                return true;
            }

            easting = northing = 0;
            return false;
        }

        public BoreholeLog ToLog() => new BoreholeLog
        {
            Id = Id,
            WaterDepth = WaterDepth,
            Date = Date,
            Notes = SurfaceRl.HasValue ? "Surface RL " + SurfaceRl.Value.ToString("0.###", CultureInfo.InvariantCulture) + " (report)" : null,
            Layers = Layers.Select(l => new BoreholeLayer { Unit = l.Unit, Bottom = l.Bottom }).ToList(),
        };
    }

    public sealed class ReportExtract
    {
        public List<ReportBorehole> Boreholes { get; } = new List<ReportBorehole>();

        /// <summary>The grid the report states for its coordinates (e.g. "MGA2020 Zone 55"), if any.</summary>
        public string? CoordinateSystem { get; set; }

        /// <summary>What the reader couldn't do or was unsure of, for the user.</summary>
        public List<string> Notes { get; } = new List<string>();

        /// <summary>Default strengths for every unit named, from the first layer that names it.</summary>
        public List<SoilUnit> Units() => Boreholes.SelectMany(b => b.Layers)
            .GroupBy(l => l.Unit.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g => SoilDefaults.For(g.First().Unit.Trim(), g.First().Uscs, g.First().Rock, g.First().Weathering))
            .ToList();
    }

    /// <summary>
    /// Reads boreholes out of a geotechnical report PDF with Claude: their IDs and positions, every logged layer
    /// with its USCS group or rock type and weathering, and groundwater. Claude names the soil units so the same
    /// material has the same name in every hole. One request; the answer is a forced tool call, checked here.
    /// </summary>
    public static class GeotechReportReader
    {
        public const string ToolName = "record_boreholes";
        public const int MaxPdfBytes = 30 * 1024 * 1024;

        internal const string Instructions =
            "This is a geotechnical investigation report. Record every borehole and test pit in it with one call to the record_boreholes tool; reply only with that call.\n" +
            "- Take the IDs, positions, surface levels, groundwater and layers from the logs and the location table or plan. " +
            "Give positions as the report gives them: easting/northing (say which grid and zone in coordinate_system) or latitude/longitude. " +
            "Leave a position out if the report has none for that hole; never estimate one from a figure.\n" +
            "- Layers top to bottom, each with the depth (m below the ground at the hole) where it ends; the last ends at the end of the hole. " +
            "Merge consecutive log intervals of the same material. Include topsoil and fill.\n" +
            "- unit: a short name for the material that is the SAME in every hole it appears in (e.g. \"Topsoil\", \"Fill\", \"CLAY (CH)\", " +
            "\"Sandy CLAY (CL)\", \"Siltstone XW-HW\", \"Siltstone MW-FR\"). Units must lie in the same order top to bottom in every hole; " +
            "a material that appears at two levels gets two names (\"CLAY (CH)\" and \"CLAY (CH) lower\"). " +
            "Split rock by weathering where its strength differs (extremely/highly weathered from moderately weathered to fresh).\n" +
            "- uscs: the USCS / AS 1726 group symbol for soil (CH, CL, CI, SM, SC, GW, ...; dual symbols like CL-CH allowed). " +
            "rock and weathering (EW, HW, MW, SW, FR) for rock; leave uscs empty for rock.\n" +
            "- notes: anything the user should check, such as holes with no position, unclear logs or a grid you're unsure of.";

        internal const string SchemaJson = @"{
  ""type"": ""object"",
  ""properties"": {
    ""coordinate_system"": { ""type"": ""string"", ""description"": ""The grid of the eastings/northings, e.g. MGA2020 Zone 55"" },
    ""notes"": { ""type"": ""array"", ""items"": { ""type"": ""string"" } },
    ""boreholes"": {
      ""type"": ""array"",
      ""items"": {
        ""type"": ""object"",
        ""properties"": {
          ""id"": { ""type"": ""string"" },
          ""easting"": { ""type"": ""number"" },
          ""northing"": { ""type"": ""number"" },
          ""latitude"": { ""type"": ""number"" },
          ""longitude"": { ""type"": ""number"" },
          ""surface_rl"": { ""type"": ""number"" },
          ""water_depth"": { ""type"": ""number"", ""description"": ""m below ground; omit if none met"" },
          ""date"": { ""type"": ""string"" },
          ""layers"": {
            ""type"": ""array"",
            ""items"": {
              ""type"": ""object"",
              ""properties"": {
                ""bottom"": { ""type"": ""number"", ""description"": ""m below ground"" },
                ""unit"": { ""type"": ""string"" },
                ""description"": { ""type"": ""string"" },
                ""uscs"": { ""type"": ""string"" },
                ""rock"": { ""type"": ""string"", ""description"": ""rock type, e.g. Siltstone; empty for soil"" },
                ""weathering"": { ""type"": ""string"" }
              },
              ""required"": [""bottom"", ""unit""]
            }
          }
        },
        ""required"": [""id"", ""layers""]
      }
    }
  },
  ""required"": [""boreholes""]
}";

        public static async Task<ReportExtract> ReadAsync(AnthropicClient client, string model, byte[] pdf, CancellationToken ct)
        {
            if (pdf.Length > MaxPdfBytes)
            {
                throw new GeotechException($"The PDF is {pdf.Length / 1048576} MB; the limit is 30 MB. Save the borehole logs and location plan as a smaller PDF and import that.");
            }

            using JsonDocument schema = JsonDocument.Parse(SchemaJson);
            var properties = schema.RootElement.GetProperty("properties").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());
            var tool = new BetaTool
            {
                Name = ToolName,
                Description = "Record the boreholes read from the report.",
                InputSchema = new() { Properties = properties, Required = new List<string> { "boreholes" } },
            };
            var request = new MessageCreateParams
            {
                Model = model,
                MaxTokens = 16000,
                Tools = new List<BetaToolUnion> { tool },
                // No forced tool_choice: the 5.5 models reject "tool"/"any" with a 400, so the instructions name the tool.
                Messages = new List<BetaMessageParam>
                {
                    new BetaUserMessageParam
                    {
                        Content = new List<BetaContentBlockParam>
                        {
                            new BetaRequestDocumentBlock { Source = new BetaBase64PdfSource { Data = Convert.ToBase64String(pdf) } },
                            new BetaTextBlockParam { Text = Instructions },
                        },
                    },
                },
            };

            BetaMessage response = await client.Beta.Messages.Create(request, ct).ConfigureAwait(false);
            foreach (BetaContentBlock block in response.Content)
            {
                if (block.TryPickToolUse(out BetaToolUseBlock? use) && use.Name == ToolName)
                {
                    ReportExtract extract = Parse(JsonSerializer.SerializeToElement(use.Input));
                    if (response.StopReason == "max_tokens")
                    {
                        extract.Notes.Add("The report was too long to read in one go, so the last boreholes may be missing. Import the rest from a PDF of just those logs.");
                    }

                    return extract;
                }
            }

            if (response.StopReason == "refusal")
            {
                throw new GeotechException("Claude declined to read this report. Try another model in the settings, or place the boreholes with AIBOREHOLE.");
            }

            throw new GeotechException("Claude didn't return any boreholes from the report.");
        }

        /// <summary>The tool call's input, checked: holes with no usable layers are dropped with a note.</summary>
        internal static ReportExtract Parse(JsonElement input)
        {
            var r = new ReportExtract { CoordinateSystem = Str(input, "coordinate_system") };
            if (input.TryGetProperty("notes", out JsonElement notes) && notes.ValueKind == JsonValueKind.Array)
            {
                r.Notes.AddRange(notes.EnumerateArray().Where(n => n.ValueKind == JsonValueKind.String).Select(n => n.GetString()!));
            }

            if (!input.TryGetProperty("boreholes", out JsonElement holes) || holes.ValueKind != JsonValueKind.Array)
            {
                return r;
            }

            foreach (JsonElement h in holes.EnumerateArray())
            {
                var bh = new ReportBorehole
                {
                    Id = Str(h, "id")?.Trim() ?? "",
                    Easting = Num(h, "easting"),
                    Northing = Num(h, "northing"),
                    Latitude = Num(h, "latitude"),
                    Longitude = Num(h, "longitude"),
                    SurfaceRl = Num(h, "surface_rl"),
                    WaterDepth = Num(h, "water_depth"),
                    Date = Str(h, "date"),
                };
                if (h.TryGetProperty("layers", out JsonElement layers) && layers.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement l in layers.EnumerateArray())
                    {
                        string unit = Str(l, "unit")?.Trim() ?? "";
                        double? bottom = Num(l, "bottom");
                        if (unit.Length == 0 || bottom == null)
                        {
                            continue;
                        }

                        // Consecutive intervals of one unit become one layer.
                        ReportLayer? last = bh.Layers.LastOrDefault();
                        if (last != null && string.Equals(last.Unit, unit, StringComparison.OrdinalIgnoreCase))
                        {
                            last.Bottom = Math.Max(last.Bottom, bottom.Value);
                            continue;
                        }

                        bh.Layers.Add(new ReportLayer
                        {
                            Bottom = bottom.Value, Unit = unit, Description = Str(l, "description"),
                            Uscs = Str(l, "uscs"), Rock = Str(l, "rock"), Weathering = Str(l, "weathering"),
                        });
                    }
                }

                string? problem = bh.ToLog().Problem();
                if (bh.Id.Length == 0 || problem != null)
                {
                    r.Notes.Add($"Left out {(bh.Id.Length == 0 ? "a hole with no ID" : bh.Id)}: {problem ?? "no ID"}");
                    continue;
                }

                r.Boreholes.Add(bh);
            }

            return r;
        }

        private static string? Str(JsonElement e, string name) =>
            e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString() : null;

        private static double? Num(JsonElement e, string name)
        {
            if (!e.TryGetProperty(name, out JsonElement v))
            {
                return null;
            }

            if (v.ValueKind == JsonValueKind.Number)
            {
                return v.GetDouble();
            }

            return v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : (double?)null;
        }
    }
}
