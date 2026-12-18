using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Anthropic;
using CsdBridge.Core.Geotech;
using Xunit;

namespace CsdBridge.Core.Tests
{
    public class GeotechReportTests
    {
        private const string Extract = @"{
          ""coordinate_system"": ""MGA2020 Zone 55"",
          ""notes"": [""BH3 has no coordinates.""],
          ""boreholes"": [
            { ""id"": ""BH1"", ""easting"": 526100.5, ""northing"": 5250200.25, ""surface_rl"": 42.1, ""water_depth"": 2.4,
              ""layers"": [
                { ""bottom"": 0.2, ""unit"": ""Topsoil"" },
                { ""bottom"": 1.0, ""unit"": ""CLAY (CH)"", ""uscs"": ""CH"" },
                { ""bottom"": 2.5, ""unit"": ""clay (ch)"", ""uscs"": ""CH"" },
                { ""bottom"": 3.5, ""unit"": ""Siltstone XW-HW"", ""rock"": ""Siltstone"", ""weathering"": ""XW"" },
                { ""bottom"": 5.0, ""unit"": ""Siltstone MW-FR"", ""rock"": ""Siltstone"", ""weathering"": ""MW"" } ] },
            { ""id"": ""BH2"", ""latitude"": -42.88, ""longitude"": 147.32,
              ""layers"": [ { ""bottom"": ""0.3"", ""unit"": ""Topsoil"" }, { ""bottom"": 4, ""unit"": ""Sandy CLAY (CL)"", ""uscs"": ""CL-CI"" } ] },
            { ""id"": ""BH3"", ""layers"": [ { ""bottom"": 1.5, ""unit"": ""Fill"" } ] },
            { ""id"": ""BH4"", ""layers"": [ { ""bottom"": 2, ""unit"": ""Fill"" }, { ""bottom"": 1, ""unit"": ""Clay"" } ] }
          ]
        }";

        [Fact]
        public void TheExtractIsCheckedAndTidied()
        {
            ReportExtract r = GeotechReportReader.Parse(JsonDocument.Parse(Extract).RootElement);
            Assert.Equal(new[] { "BH1", "BH2", "BH3" }, r.Boreholes.Select(b => b.Id));
            Assert.Contains(r.Notes, n => n.Contains("BH4"));               // depths going up the hole

            ReportBorehole bh1 = r.Boreholes[0];
            Assert.Equal(4, bh1.Layers.Count);                              // the two clay intervals merged
            Assert.Equal(2.5, bh1.Layers[1].Bottom);
            Assert.True(bh1.TryGrid(out double e, out double n));
            Assert.Equal(526100.5, e);
            Assert.Equal(5250200.25, n);
            Assert.Contains("42.1", bh1.ToLog().Notes);
            Assert.Equal(2.4, bh1.ToLog().WaterDepth);

            Assert.True(r.Boreholes[1].TryGrid(out e, out n));             // from latitude and longitude, zone 55
            Assert.InRange(e, 520000, 530000);
            Assert.InRange(n, 5250000, 5260000);
            Assert.Equal(0.3, r.Boreholes[1].Layers[0].Bottom);             // a number sent as text
            Assert.False(r.Boreholes[2].TryGrid(out _, out _));
        }

        [Fact]
        public void UnitsGetDefaultsFromUscsAndRock()
        {
            ReportExtract r = GeotechReportReader.Parse(JsonDocument.Parse(Extract).RootElement);
            List<SoilUnit> units = r.Units();
            Assert.Equal(new[] { "Topsoil", "CLAY (CH)", "Siltstone XW-HW", "Siltstone MW-FR", "Sandy CLAY (CL)", "Fill" }, units.Select(u => u.Name));

            SoilUnit ch = units[1];
            Assert.Equal(20, ch.Phi);
            Assert.False(ch.Rock);
            Assert.Equal(23, units[4].Phi);                                  // CL-CI: the weaker, CI
            Assert.False(units[2].Rock);                                     // extremely weathered: soil-like
            Assert.True(units[3].Rock);
            Assert.Equal(23, units[3].Gamma);
            Assert.Equal(26, units[0].Phi);                                  // topsoil by name
            Assert.Equal(28, units[5].Phi);                                  // fill by name
        }

        [Fact]
        public async Task TheReportGoesToClaudeAsAPdfWithoutAForcedToolChoice()
        {
            string response = $@"{{""id"":""msg_1"",""type"":""message"",""role"":""assistant"",""model"":""claude-opus-5-5"",
                ""content"":[{{""type"":""tool_use"",""id"":""toolu_1"",""name"":""{GeotechReportReader.ToolName}"",""input"":{Extract},""caller"":{{""type"":""direct""}}}}],
                ""stop_reason"":""tool_use"",""stop_sequence"":null,""stop_details"":null,""container"":null,""context_management"":null,
                ""usage"":{{""input_tokens"":9000,""output_tokens"":900,""cache_read_input_tokens"":0,""cache_creation_input_tokens"":0}}}}";
            var http = new Canned(response);
            var client = new AnthropicClient { ApiKey = "test-key", HttpClient = new HttpClient(http), MaxRetries = 0 };
            byte[] pdf = Encoding.ASCII.GetBytes("%PDF-1.7 test");

            ReportExtract r = await GeotechReportReader.ReadAsync(client, "claude-opus-5-5", pdf, CancellationToken.None);
            Assert.Equal(3, r.Boreholes.Count);
            Assert.Equal("MGA2020 Zone 55", r.CoordinateSystem);

            JsonElement body = http.Body!.Value;
            // Forced tool_choice is a 400 on Opus/Sonnet 5.5, so the request must leave it at the default (auto).
            Assert.False(body.TryGetProperty("tool_choice", out _));
            Assert.Equal(GeotechReportReader.ToolName, body.GetProperty("tools")[0].GetProperty("name").GetString());
            JsonElement doc = body.GetProperty("messages")[0].GetProperty("content")[0];
            Assert.Equal("document", doc.GetProperty("type").GetString());
            Assert.Equal("application/pdf", doc.GetProperty("source").GetProperty("media_type").GetString());
            Assert.Equal(Convert.ToBase64String(pdf), doc.GetProperty("source").GetProperty("data").GetString());
        }

        [Fact]
        public async Task AnOversizedPdfIsRefusedBeforeSending()
        {
            var client = new AnthropicClient { ApiKey = "test-key", HttpClient = new HttpClient(new Canned("{}")), MaxRetries = 0 };
            await Assert.ThrowsAsync<GeotechException>(() =>
                GeotechReportReader.ReadAsync(client, "claude-opus-5-5", new byte[GeotechReportReader.MaxPdfBytes + 1], CancellationToken.None));
        }

        private sealed class Canned : HttpMessageHandler
        {
            private readonly string _response;

            public Canned(string response) => _response = response;

            public JsonElement? Body { get; private set; }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                Body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct)).RootElement.Clone();
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(_response, Encoding.UTF8, "application/json") };
            }
        }
    }
}
