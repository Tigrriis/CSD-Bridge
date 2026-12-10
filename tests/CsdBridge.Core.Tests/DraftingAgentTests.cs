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
using CsdBridge.Core.Agent;
using CsdBridge.Core.Offline;
using CsdBridge.Core.Tools;
using Xunit;

namespace CsdBridge.Core.Tests
{
    /// <summary>
    /// Drives the real agent loop and the real Anthropic SDK against canned HTTP
    /// responses, then checks the JSON the SDK actually sent.
    /// </summary>
    public class DraftingAgentTests
    {
        private const string Rectangle =
            @"{""entities"":[{""kind"":""polyline"",""points"":[[0,0],[1200,0],[1200,600],[0,600]],""closed"":true,""layer"":""S-SLAB""}]}";

        [Fact]
        public async Task Tool_round_trip_echoes_thinking_and_returns_results()
        {
            var http = new FakeAnthropic(
                Response("tool_use",
                    @"{""type"":""thinking"",""thinking"":"""",""signature"":""sig-123""}",
                    @"{""type"":""text"",""text"":""Drawing the slab outline.""}",
                    ToolUse("toolu_1", ToolCatalog.DrawEntities, Rectangle)),
                Response("end_turn", @"{""type"":""text"",""text"":""Done - 1200 x 600 slab on S-SLAB.""}"));

            var host = new InMemoryDrawingHost();
            var agent = NewAgent(http, host);
            var events = new List<AgentEvent>();

            AgentRunResult result = await agent.RunAsync("Draw a 1200x600 slab", new SyncProgress(events));

            Assert.Equal(AgentRunStatus.Completed, result.Status);
            Assert.Equal("Done - 1200 x 600 slab on S-SLAB.", result.FinalText);
            Assert.Equal(1, result.ToolCalls);
            Assert.Single(host.Entities);
            Assert.Equal(2, result.Usage.Requests);
            Assert.Contains(events, e => e.Kind == AgentEventKind.ToolFinished && !e.IsError);

            // First request: settings that matter.
            JsonElement first = http.Bodies[0];
            Assert.Equal("claude-opus-5-5", first.GetProperty("model").GetString());
            Assert.Equal("default", first.GetProperty("fallbacks").GetString());
            Assert.Equal("adaptive", first.GetProperty("thinking").GetProperty("type").GetString());
            Assert.Equal("high", first.GetProperty("output_config").GetProperty("effort").GetString());
            Assert.Equal("ephemeral", first.GetProperty("cache_control").GetProperty("type").GetString());
            Assert.Equal("1h", first.GetProperty("cache_control").GetProperty("ttl").GetString());
            JsonElement clear = first.GetProperty("context_management").GetProperty("edits")[0];
            Assert.Equal("clear_tool_uses_20250919", clear.GetProperty("type").GetString());
            Assert.Equal(60000, clear.GetProperty("trigger").GetProperty("value").GetInt64());
            Assert.Equal(6, clear.GetProperty("keep").GetProperty("value").GetInt64());
            Assert.Contains("context-management-2025-06-27", http.BetaHeaders[0]);
            Assert.Equal(ToolCatalog.All.Count, first.GetProperty("tools").GetArrayLength());
            Assert.Contains("server-side-fallback-2026-07-01", http.BetaHeaders[0]);
            Assert.False(first.TryGetProperty("temperature", out _));

            // Second request: history is the first request plus the echoed assistant turn and tool results.
            JsonElement msgs = http.Bodies[1].GetProperty("messages");
            Assert.Equal(3, msgs.GetArrayLength());
            JsonElement assistant = msgs[1];
            Assert.Equal("assistant", assistant.GetProperty("role").GetString());
            JsonElement thinking = assistant.GetProperty("content")[0];
            Assert.Equal("thinking", thinking.GetProperty("type").GetString());
            Assert.Equal("sig-123", thinking.GetProperty("signature").GetString());
            Assert.Equal("tool_use", assistant.GetProperty("content")[2].GetProperty("type").GetString());

            JsonElement toolResult = msgs[2].GetProperty("content")[0];
            Assert.Equal("tool_result", toolResult.GetProperty("type").GetString());
            Assert.Equal("toolu_1", toolResult.GetProperty("tool_use_id").GetString());
            Assert.Contains("\"succeeded\":1", ContentText(toolResult));

            // System prompt and tools are byte-identical across requests (cache prefix).
            Assert.Equal(first.GetProperty("system").GetRawText(), http.Bodies[1].GetProperty("system").GetRawText());
            Assert.Equal(first.GetProperty("tools").GetRawText(), http.Bodies[1].GetProperty("tools").GetRawText());
        }

        [Fact]
        public async Task Follow_up_request_continues_the_same_conversation()
        {
            var http = new FakeAnthropic(
                Response("end_turn", @"{""type"":""text"",""text"":""Which size?""}"),
                Response("end_turn", @"{""type"":""text"",""text"":""OK.""}"));
            var agent = NewAgent(http, new InMemoryDrawingHost());

            await agent.RunAsync("Draw a slab");
            await agent.RunAsync("1200 x 600");

            JsonElement msgs = http.Bodies[1].GetProperty("messages");
            Assert.Equal(3, msgs.GetArrayLength());
            Assert.Equal("user", msgs[2].GetProperty("role").GetString());
            Assert.Equal(4, agent.MessageCount);
        }

        [Fact]
        public async Task Invalid_tool_input_goes_back_as_an_error_result()
        {
            var http = new FakeAnthropic(
                Response("tool_use", ToolUse("toolu_1", ToolCatalog.DrawEntities, @"{""entities"":[{""kind"":""circle"",""center"":[0,0]}]}")),
                Response("end_turn", @"{""type"":""text"",""text"":""Fixed.""}"));
            var host = new InMemoryDrawingHost();
            var agent = NewAgent(http, host);

            await agent.RunAsync("circle please");

            JsonElement toolResult = http.Bodies[1].GetProperty("messages")[2].GetProperty("content")[0];
            Assert.True(toolResult.GetProperty("is_error").GetBoolean());
            Assert.Contains("entities[0].radius is required", ContentText(toolResult));
            Assert.Empty(host.Entities);
        }

        [Fact]
        public async Task Cut_off_reply_does_not_run_tools()
        {
            var http = new FakeAnthropic(
                Response("max_tokens", ToolUse("toolu_1", ToolCatalog.DrawEntities, Rectangle)),
                Response("end_turn", @"{""type"":""text"",""text"":""Resent.""}"));
            var host = new InMemoryDrawingHost();
            var agent = NewAgent(http, host);

            AgentRunResult result = await agent.RunAsync("big job");

            Assert.Empty(host.Entities);
            Assert.Equal(0, result.ToolCalls);
            JsonElement toolResult = http.Bodies[1].GetProperty("messages")[2].GetProperty("content")[0];
            Assert.True(toolResult.GetProperty("is_error").GetBoolean());
            Assert.Contains("output token limit", ContentText(toolResult));
        }

        [Fact]
        public async Task A_request_cancelled_before_any_reply_is_not_sent_with_the_next_one()
        {
            var http = new FakeAnthropic(Response("end_turn", @"{""type"":""text"",""text"":""Layers: 0, TEMP.""}"));
            var agent = NewAgent(http, new InMemoryDrawingHost());
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            AgentRunResult cancelled = await agent.RunAsync("erase everything on TEMP", ct: cts.Token);
            Assert.Equal(AgentRunStatus.Cancelled, cancelled.Status);
            Assert.Equal(0, agent.MessageCount);

            await agent.RunAsync("what layers are there?");
            JsonElement msgs = http.Bodies[0].GetProperty("messages");
            Assert.Equal(1, msgs.GetArrayLength());
            Assert.DoesNotContain("erase", msgs[0].GetRawText());
        }

        [Fact]
        public async Task Refusal_is_reported_and_dropped_from_history()
        {
            var http = new FakeAnthropic(Response("refusal"));
            var agent = NewAgent(http, new InMemoryDrawingHost());

            AgentRunResult result = await agent.RunAsync("something declined");

            Assert.Equal(AgentRunStatus.Refused, result.Status);
            Assert.Equal(0, agent.MessageCount);
        }

        [Fact]
        public async Task Fallback_switch_drops_pre_boundary_tool_use()
        {
            var http = new FakeAnthropic(
                Response("end_turn",
                    @"{""type"":""thinking"",""thinking"":"""",""signature"":""sig-declined""}",
                    @"{""type"":""fallback"",""from"":{""model"":""claude-opus-5-5""},""to"":{""model"":""claude-opus-5""}}",
                    @"{""type"":""text"",""text"":""Answer from fallback.""}"),
                Response("end_turn", @"{""type"":""text"",""text"":""ok""}"));
            var agent = NewAgent(http, new InMemoryDrawingHost());

            AgentRunResult result = await agent.RunAsync("q1");
            await agent.RunAsync("q2");

            Assert.Equal("Answer from fallback.", result.FinalText);
            JsonElement assistant = http.Bodies[1].GetProperty("messages")[1];
            var types = assistant.GetProperty("content").EnumerateArray().Select(b => b.GetProperty("type").GetString()).ToList();
            Assert.Equal(new[] { "text" }, types);
        }

        [Fact]
        public async Task Cancellation_before_tools_still_leaves_valid_history()
        {
            using var cts = new CancellationTokenSource();
            var http = new FakeAnthropic(
                Response("tool_use",
                    ToolUse("toolu_1", ToolCatalog.GetDrawingInfo, "{}"),
                    ToolUse("toolu_2", ToolCatalog.DrawEntities, Rectangle)));
            var host = new InMemoryDrawingHost();
            var agent = NewAgent(http, host, new CancelAfterFirstTool(cts));

            AgentRunResult result = await agent.RunAsync("go", null, cts.Token);

            Assert.Equal(AgentRunStatus.Cancelled, result.Status);
            Assert.Empty(host.Entities); // second tool not run
            Assert.Equal(3, agent.MessageCount); // user, assistant(tool_use x2), user(tool_result x2)
        }

        [Fact]
        public async Task Per_request_effort_is_an_effort_only_system_message_and_the_prefix_never_changes()
        {
            var http = new FakeAnthropic(
                Response("end_turn", @"{""type"":""text"",""text"":""a""}"),
                Response("end_turn", @"{""type"":""text"",""text"":""b""}"),
                Response("end_turn", @"{""type"":""text"",""text"":""c""}"));
            var agent = NewAgent(http, new InMemoryDrawingHost());

            AgentRunResult first = await agent.RunAsync("move it left 100", null, default, "low");
            await agent.RunAsync("draw a slab");   // default (high): switch back
            await agent.RunAsync("draw another");  // still high: no new message

            Assert.Equal("low", first.Effort);
            Assert.All(http.Bodies, b => Assert.Equal("high", b.GetProperty("output_config").GetProperty("effort").GetString()));
            Assert.All(http.BetaHeaders, h => Assert.Contains("mid-conversation-output-config-2026-07-01", h));

            JsonElement m0 = http.Bodies[0].GetProperty("messages");
            Assert.Equal(2, m0.GetArrayLength());
            Assert.Equal("system", m0[1].GetProperty("role").GetString());
            Assert.Equal(0, m0[1].GetProperty("content").GetArrayLength());
            Assert.Equal("low", m0[1].GetProperty("output_config").GetProperty("effort").GetString());

            JsonElement m1 = http.Bodies[1].GetProperty("messages");
            Assert.Equal(5, m1.GetArrayLength()); // user, system(low), assistant, user, system(high)
            Assert.Equal("high", m1[4].GetProperty("output_config").GetProperty("effort").GetString());

            JsonElement m2 = http.Bodies[2].GetProperty("messages");
            Assert.Equal(7, m2.GetArrayLength());
            Assert.Equal("user", m2[6].GetProperty("role").GetString());

            // Append-only: every earlier message is byte-identical in later requests.
            for (int i = 0; i < m1.GetArrayLength(); i++)
            {
                Assert.Equal(m1[i].GetRawText(), m2[i].GetRawText());
            }

            Assert.Equal("high", agent.CurrentEffort);
        }

        [Fact]
        public async Task Older_models_set_the_top_level_effort_per_request_instead()
        {
            var http = new FakeAnthropic(Response("end_turn", @"{""type"":""text"",""text"":""a""}"));
            var agent = NewAgent(http, new InMemoryDrawingHost(), options: new AgentOptions { Model = "claude-opus-4-8" });

            await agent.RunAsync("move it", null, default, "low");

            Assert.False(agent.UsesPerMessageEffort);
            Assert.Equal("low", http.Bodies[0].GetProperty("output_config").GetProperty("effort").GetString());
            Assert.Equal(1, http.Bodies[0].GetProperty("messages").GetArrayLength());
            Assert.DoesNotContain("mid-conversation", http.BetaHeaders[0]);
        }

        [Fact]
        public async Task Haiku_requests_do_not_ask_for_a_server_side_fallback()
        {
            var http = new FakeAnthropic(Response("end_turn", @"{""type"":""text"",""text"":""a""}"));
            var agent = NewAgent(http, new InMemoryDrawingHost(), options: new AgentOptions { Model = ModelCatalog.Haiku });

            await agent.RunAsync("move it");

            JsonElement body = http.Bodies[0];
            Assert.Equal("claude-haiku-5-5", body.GetProperty("model").GetString());
            Assert.False(body.TryGetProperty("fallbacks", out _));
            Assert.DoesNotContain("server-side-fallback", http.BetaHeaders[0]);
            Assert.Equal("adaptive", body.GetProperty("thinking").GetProperty("type").GetString());
        }

        [Fact]
        public async Task Switching_model_carries_the_conversation_on_unchanged()
        {
            var http = new FakeAnthropic(
                Response("end_turn", @"{""type"":""thinking"",""thinking"":"""",""signature"":""sig-opus""}", @"{""type"":""text"",""text"":""a""}"),
                Response("end_turn", @"{""type"":""text"",""text"":""b""}"));
            var agent = NewAgent(http, new InMemoryDrawingHost());

            await agent.RunAsync("draw a slab", null, default, "low");
            Assert.True(agent.CanSwitchTo(ModelCatalog.Sonnet));
            agent.SwitchModel(ModelCatalog.Sonnet);
            await agent.RunAsync("make it wider");

            Assert.Equal(ModelCatalog.Sonnet, agent.Model);
            Assert.Equal("claude-opus-5-5", http.Bodies[0].GetProperty("model").GetString());
            Assert.Equal("claude-sonnet-5-5", http.Bodies[1].GetProperty("model").GetString());

            // The earlier turns, thinking block included, are sent to the new model byte for byte.
            JsonElement m0 = http.Bodies[0].GetProperty("messages");
            JsonElement m1 = http.Bodies[1].GetProperty("messages");
            for (int i = 0; i < m0.GetArrayLength(); i++)
            {
                Assert.Equal(m0[i].GetRawText(), m1[i].GetRawText());
            }

            Assert.Equal("sig-opus", m1[2].GetProperty("content")[0].GetProperty("signature").GetString());
        }

        [Fact]
        public async Task A_model_without_per_message_effort_cannot_take_over_a_conversation_that_used_it()
        {
            var http = new FakeAnthropic(
                Response("end_turn", @"{""type"":""text"",""text"":""a""}"),
                Response("end_turn", @"{""type"":""text"",""text"":""b""}"));
            var agent = NewAgent(http, new InMemoryDrawingHost());

            await agent.RunAsync("draw a slab");
            Assert.True(agent.CanSwitchTo("claude-opus-4-8")); // no effort messages yet

            await agent.RunAsync("move it", null, default, "low");
            Assert.False(agent.CanSwitchTo("claude-opus-4-8"));
            Assert.True(agent.CanSwitchTo(ModelCatalog.Haiku));
            Assert.Throws<InvalidOperationException>(() => agent.SwitchModel("claude-opus-4-8"));

            agent.Reset();
            Assert.True(agent.CanSwitchTo("claude-opus-4-8"));
        }

        [Fact]
        public async Task Each_request_is_priced_at_its_model_with_cache_writes_by_lifetime()
        {
            const string usage =
                @"{""input_tokens"":1000,""output_tokens"":2000,""cache_read_input_tokens"":50000,""cache_creation_input_tokens"":10000," +
                @"""cache_creation"":{""ephemeral_1h_input_tokens"":8000,""ephemeral_5m_input_tokens"":2000}}";
            var http = new FakeAnthropic(ResponseFrom(ModelCatalog.Sonnet, "end_turn", usage, @"{""type"":""text"",""text"":""a""}"));
            var agent = NewAgent(http, new InMemoryDrawingHost(), options: new AgentOptions { Model = ModelCatalog.Sonnet });

            AgentRunResult result = await agent.RunAsync("draw a slab");

            // 1000 x $2 + 2000 x $10 + 50000 x $0.10 + 8000 x $4 + 2000 x $2.50, per million tokens.
            Assert.Equal(0.064m, result.Usage.CostUsd);
            Assert.Equal(0, result.Usage.UnpricedRequests);
            Assert.EndsWith(", about US$0.064", result.Usage.ToString());
            Assert.Equal(0.064m, agent.ConversationUsage.CostUsd);
        }

        [Fact]
        public async Task A_fallback_answer_is_priced_at_the_model_that_gave_it()
        {
            const string usage = @"{""input_tokens"":1000000,""output_tokens"":0,""cache_read_input_tokens"":0,""cache_creation_input_tokens"":0}";
            var http = new FakeAnthropic(ResponseFrom("claude-opus-5", "end_turn", usage, @"{""type"":""text"",""text"":""a""}"));
            var agent = NewAgent(http, new InMemoryDrawingHost());

            AgentRunResult result = await agent.RunAsync("draw a slab");

            Assert.Equal(5m, result.Usage.CostUsd); // Opus 5 input price, not Opus 5.5's $4
        }

        [Fact]
        public async Task An_unknown_model_shows_no_cost()
        {
            var http = new FakeAnthropic(ResponseFrom("claude-future-9", "end_turn", @"{""input_tokens"":10,""output_tokens"":10}", @"{""type"":""text"",""text"":""a""}"));
            var agent = NewAgent(http, new InMemoryDrawingHost(), options: new AgentOptions { Model = "claude-future-9" });

            AgentRunResult result = await agent.RunAsync("draw a slab");

            Assert.Equal(1, result.Usage.UnpricedRequests);
            Assert.Null(result.Usage.DescribeCost());
            Assert.DoesNotContain("US$", result.Usage.ToString());
        }

        [Fact]
        public void Haiku_prompts_over_100k_tokens_pay_the_higher_prices()
        {
            // 90k prompt: 50,000 x $0.10 + 40,000 x $0.01 + 1,000 x $0.50
            Assert.Equal(0.0059m, ModelPricing.Cost(ModelCatalog.Haiku, 50_000, 40_000, 0, 0, 1_000));

            // Exactly 100k is still the lower price; cache reads count towards the length.
            Assert.Equal(0.006m, ModelPricing.Cost(ModelCatalog.Haiku, 50_000, 50_000, 0, 0, 1_000));

            // 110k prompt: 50,000 x $0.50 + 60,000 x $0.05 + 1,000 x $2.50
            Assert.Equal(0.0305m, ModelPricing.Cost(ModelCatalog.Haiku, 50_000, 60_000, 0, 0, 1_000));

            // Other models have one price at any length.
            Assert.Equal(4m, ModelPricing.Cost(ModelCatalog.Opus, 1_000_000, 0, 0, 0, 0));
            Assert.Null(ModelPricing.Cost("claude-future-9", 1, 1, 1, 1, 1));
        }

        [Fact]
        public void Costs_are_written_for_people()
        {
            Assert.Equal("US$1.23", ModelPricing.Format(1.2345m));
            Assert.Equal("US$0.12", ModelPricing.Format(0.1234m));
            Assert.Equal("US$0.064", ModelPricing.Format(0.064m));
            Assert.Equal("US$0.001", ModelPricing.Format(0.00128m));
            Assert.Equal("under US$0.001", ModelPricing.Format(0.0003m));
        }

        [Fact]
        public void Model_catalog_finds_models_by_id_or_name()
        {
            Assert.Equal(ModelCatalog.Sonnet, ModelCatalog.Find("sonnet")?.Id);
            Assert.Equal(ModelCatalog.Haiku, ModelCatalog.Find("Haiku 5.5")?.Id);
            Assert.Equal(ModelCatalog.Opus, ModelCatalog.Find("claude-opus-5-5")?.Id);
            Assert.Null(ModelCatalog.Find("claude-opus-4-8"));
            Assert.Equal("Sonnet 5.5", ModelCatalog.Label("claude-sonnet-5-5"));
            Assert.Equal("claude-opus-4-8", ModelCatalog.Label("claude-opus-4-8"));
        }

        [Fact]
        public async Task Refused_request_rolls_back_its_effort_change_too()
        {
            var http = new FakeAnthropic(Response("refusal"));
            var agent = NewAgent(http, new InMemoryDrawingHost());

            await agent.RunAsync("something", null, default, "xhigh");

            Assert.Equal(0, agent.MessageCount);
            Assert.Equal("high", agent.CurrentEffort);
        }

        // ------------------------------------------------------------------ helpers

        [Fact]
        public async Task A_picture_from_a_tool_goes_back_as_an_image_block()
        {
            var http = new FakeAnthropic(
                Response("tool_use",
                    ToolUse("toolu_1", ToolCatalog.DrawEntities, @"{""entities"":[{""kind"":""text"",""position"":[0,0],""text"":""PIT 1""}]}"),
                    ToolUse("toolu_2", ToolCatalog.ViewDrawing, "{}")),
                Response("end_turn", @"{""type"":""text"",""text"":""Looks clear.""}"));

            var agent = NewAgent(http, new InMemoryDrawingHost());
            AgentRunResult result = await agent.RunAsync("Label the pit and check it");

            Assert.Equal(AgentRunStatus.Completed, result.Status);
            JsonElement results = http.Bodies[1].GetProperty("messages")[2].GetProperty("content");
            Assert.Equal(JsonValueKind.String, results[0].GetProperty("content").ValueKind); // ordinary results stay plain text

            JsonElement view = results[1];
            Assert.Equal("toolu_2", view.GetProperty("tool_use_id").GetString());
            JsonElement blocks = view.GetProperty("content");
            Assert.Equal("text", blocks[0].GetProperty("type").GetString());
            Assert.Contains("\"overlap_count\":0", blocks[0].GetProperty("text").GetString());
            Assert.Equal("image", blocks[1].GetProperty("type").GetString());
            JsonElement source = blocks[1].GetProperty("source");
            Assert.Equal("base64", source.GetProperty("type").GetString());
            Assert.Equal("image/png", source.GetProperty("media_type").GetString());
            byte[] png = Convert.FromBase64String(source.GetProperty("data").GetString()!);
            Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, png.Take(4).ToArray());
        }

        private static DraftingAgent NewAgent(
            FakeAnthropic http,
            InMemoryDrawingHost host,
            IMainThreadInvoker? invoker = null,
            AgentOptions? options = null,
            IReadOnlyList<IToolExtension>? extensions = null)
        {
            var client = new AnthropicClient
            {
                ApiKey = "test-key",
                HttpClient = new HttpClient(http),
                MaxRetries = 0,
            };
            return new DraftingAgent(client, new ToolDispatcher(host), options ?? new AgentOptions(), invoker, extensions);
        }

        [Fact]
        public async Task Extension_tools_are_offered_and_dispatched()
        {
            const string design = @"{""ground"":[[0,10],[100,14],[200,12]],""max_grade_pct"":8}";
            var http = new FakeAnthropic(
                Response("tool_use", ToolUse("toolu_1", CsdBridge.Core.Civil.ProfileTools.Design, design)),
                Response("end_turn", @"{""type"":""text"",""text"":""Designed.""}"));

            var invoker = new CountingInvoker();
            var agent = NewAgent(http, new InMemoryDrawingHost(), invoker, extensions: new IToolExtension[] { new CsdBridge.Core.Civil.ProfileTools() });
            AgentRunResult result = await agent.RunAsync("Design the vertical");

            Assert.Equal(AgentRunStatus.Completed, result.Status);
            JsonElement first = http.Bodies[0];
            Assert.Equal(ToolCatalog.All.Count + 2, first.GetProperty("tools").GetArrayLength());
            Assert.Contains("## Vertical design", first.GetProperty("system").GetRawText());

            JsonElement toolResult = http.Bodies[1].GetProperty("messages")[2].GetProperty("content")[0];
            Assert.False(toolResult.TryGetProperty("is_error", out JsonElement err) && err.GetBoolean(), ContentText(toolResult));
            Assert.Contains("\"ips\"", ContentText(toolResult));

            // Pure tools don't go through the CAD main thread.
            Assert.Equal(0, invoker.Calls);
        }

        private sealed class CountingInvoker : IMainThreadInvoker
        {
            public int Calls;

            public Task<T> InvokeAsync<T>(Func<T> work)
            {
                Interlocked.Increment(ref Calls);
                return Task.FromResult(work());
            }
        }

        private static string ToolUse(string id, string name, string inputJson) =>
            $@"{{""type"":""tool_use"",""id"":""{id}"",""name"":""{name}"",""input"":{inputJson},""caller"":{{""type"":""direct""}}}}";

        private static string Response(string stopReason, params string[] blocks) =>
            $@"{{""id"":""msg_{Guid.NewGuid():N}"",""type"":""message"",""role"":""assistant"",""model"":""claude-opus-5-5"",
                ""content"":[{string.Join(",", blocks)}],""stop_reason"":""{stopReason}"",""stop_sequence"":null,
                ""stop_details"":{(stopReason == "refusal" ? @"{""type"":""refusal"",""category"":null,""explanation"":null}" : "null")},
                ""container"":null,""context_management"":null,
                ""usage"":{{""input_tokens"":120,""output_tokens"":40,""cache_read_input_tokens"":0,""cache_creation_input_tokens"":0}}}}";

        private static string ResponseFrom(string model, string stopReason, string usageJson, params string[] blocks) =>
            $@"{{""id"":""msg_{Guid.NewGuid():N}"",""type"":""message"",""role"":""assistant"",""model"":""{model}"",
                ""content"":[{string.Join(",", blocks)}],""stop_reason"":""{stopReason}"",""stop_sequence"":null,
                ""stop_details"":null,""container"":null,""context_management"":null,""usage"":{usageJson}}}";

        private static string ContentText(JsonElement toolResult)
        {
            JsonElement c = toolResult.GetProperty("content");
            return c.ValueKind == JsonValueKind.String ? c.GetString()! : c.GetRawText();
        }

        private sealed class SyncProgress : IProgress<AgentEvent>
        {
            private readonly List<AgentEvent> _events;
            public SyncProgress(List<AgentEvent> events) => _events = events;
            public void Report(AgentEvent value) => _events.Add(value);
        }

        private sealed class CancelAfterFirstTool : IMainThreadInvoker
        {
            private readonly CancellationTokenSource _cts;
            public CancelAfterFirstTool(CancellationTokenSource cts) => _cts = cts;

            public Task<T> InvokeAsync<T>(Func<T> work)
            {
                T result = work();
                _cts.Cancel();
                return Task.FromResult(result);
            }
        }

        private sealed class FakeAnthropic : HttpMessageHandler
        {
            private readonly Queue<string> _responses;

            public FakeAnthropic(params string[] responses) => _responses = new Queue<string>(responses);

            public List<JsonElement> Bodies { get; } = new List<JsonElement>();
            public List<string> BetaHeaders { get; } = new List<string>();

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                string body = request.Content == null ? "{}" : await request.Content.ReadAsStringAsync(cancellationToken);
                Bodies.Add(JsonDocument.Parse(body).RootElement.Clone());
                BetaHeaders.Add(request.Headers.TryGetValues("anthropic-beta", out var v) ? string.Join(",", v) : "");

                if (_responses.Count == 0)
                {
                    throw new InvalidOperationException("No more canned responses.");
                }

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(_responses.Dequeue(), Encoding.UTF8, "application/json"),
                };
            }
        }
    }
}
