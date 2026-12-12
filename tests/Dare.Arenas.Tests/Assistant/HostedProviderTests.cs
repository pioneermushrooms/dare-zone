using System.Net;
using System.Text;
using System.Text.Json;
using Dare.Arenas.Core.Assistant;

namespace Dare.Arenas.Tests.Assistant;

public class HostedProviderTests
{
    private const string FakeKey = "sk-test-FAKE-KEY-0123456789abcdef";

    /// <summary>Answers each request with the next of <paramref name="answers"/> (or throws it), and keeps what was sent.</summary>
    private sealed class FakeHandler(params Func<HttpResponseMessage>[] answers) : HttpMessageHandler
    {
        public readonly List<string> Bodies = [];
        public readonly List<string?> Auth = [];
        private int _next;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            Bodies.Add(await request.Content!.ReadAsStringAsync(cancel));
            Auth.Add(request.Headers.Authorization?.ToString());
            return answers[Math.Min(_next++, answers.Length - 1)]();
        }
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static string Answer(string proposalJson) => JsonSerializer.Serialize(new
    {
        output = new object[]
        {
            new { type = "reasoning" },
            new { type = "message", content = new object[] { new { type = "output_text", text = proposalJson } } },
        },
        usage = new { input_tokens = 1200, output_tokens = 80 },
    });

    private static readonly AssistantRequest Request = new("rules", "catalogue", "make bombs bounce twice");

    [Fact]
    public async Task Reads_the_proposal_and_usage()
    {
        var handler = new FakeHandler(() => Json(Answer("""{"say":"ok","changes":[{"section":"AllShips","key":"BombBounceCount","value":"2","why":"w"}]}""")));
        using var p = new HostedProvider(FakeKey, "small-model", _ => { }, handler);
        var r = await p.Propose(Request, 500);
        Assert.Equal("ok", r.Proposal!.Say);
        Assert.Single(r.Proposal.Changes);
        Assert.Equal((1200L, 80L), (r.InputTokens!.Value, r.OutputTokens!.Value));
        Assert.Equal("Bearer " + FakeKey, handler.Auth[0]);
    }

    [Fact]
    public async Task Sends_strict_structured_output_with_the_cached_part_first()
    {
        var handler = new FakeHandler(() => Json(Answer("""{"say":"","changes":[]}""")));
        using var p = new HostedProvider(FakeKey, "small-model", _ => { }, handler);
        await p.Propose(Request, 321);
        using var body = JsonDocument.Parse(handler.Bodies[0]);
        var root = body.RootElement;
        Assert.Equal("small-model", root.GetProperty("model").GetString());
        Assert.False(root.GetProperty("store").GetBoolean());
        Assert.Equal(321, root.GetProperty("max_output_tokens").GetInt32());
        Assert.Equal("rules\n\ncatalogue", root.GetProperty("instructions").GetString());
        Assert.Equal("make bombs bounce twice", root.GetProperty("input").GetString());
        var format = root.GetProperty("text").GetProperty("format");
        Assert.Equal("json_schema", format.GetProperty("type").GetString());
        Assert.True(format.GetProperty("strict").GetBoolean());
    }

    [Fact]
    public async Task A_refused_call_logs_only_its_status_never_the_key_or_body()
    {
        var logs = new List<string>();
        var handler = new FakeHandler(() => Json("{\"error\":\"bad key " + FakeKey + "\"}", HttpStatusCode.Unauthorized));
        using var p = new HostedProvider(FakeKey, "m", logs.Add, handler);
        var r = await p.Propose(Request, 500);
        Assert.Null(r.Proposal);
        Assert.Null(r.InputTokens);
        Assert.Equal("Assistant request failed (HTTP 401).", Assert.Single(logs));
        Assert.All(logs, l => { Assert.DoesNotContain(FakeKey, l); Assert.DoesNotContain("bounce", l); });
    }

    [Fact]
    public async Task A_network_failure_logs_its_type_only()
    {
        var logs = new List<string>();
        var handler = new FakeHandler(() => throw new HttpRequestException("connection to api with key " + FakeKey + " failed"));
        using var p = new HostedProvider(FakeKey, "m", logs.Add, handler);
        Assert.Null((await p.Propose(Request, 500)).Proposal);
        Assert.Equal("Assistant request failed (HttpRequestException).", Assert.Single(logs));
        Assert.DoesNotContain(FakeKey, string.Join("\n", logs));
    }

    [Fact]
    public async Task A_timeout_is_retried_once()
    {
        var handler = new FakeHandler(
            () => throw new TaskCanceledException("timed out"),
            () => Json(Answer("""{"say":"second time","changes":[]}""")));
        using var p = new HostedProvider(FakeKey, "m", _ => { }, handler);
        var r = await p.Propose(Request, 500);
        Assert.Equal("second time", r.Proposal!.Say);
        Assert.Equal(2, r.Calls);
        Assert.Equal(2, handler.Bodies.Count);
    }

    [Fact]
    public async Task A_second_timeout_gives_up()
    {
        var logs = new List<string>();
        var handler = new FakeHandler(() => throw new TaskCanceledException("timed out"));
        using var p = new HostedProvider(FakeKey, "m", logs.Add, handler);
        var r = await p.Propose(Request, 500);
        Assert.Null(r.Proposal);
        Assert.Equal(2, r.Calls);
        Assert.Equal(2, handler.Bodies.Count);
        Assert.Equal("Assistant request failed (TaskCanceledException).", Assert.Single(logs));
    }

    [Fact]
    public async Task An_answer_of_the_wrong_shape_keeps_its_usage()
    {
        var logs = new List<string>();
        var handler = new FakeHandler(() => Json(Answer("I'd love to help!")));
        using var p = new HostedProvider(FakeKey, "m", logs.Add, handler);
        var r = await p.Propose(Request, 500);
        Assert.Null(r.Proposal);
        Assert.Equal(1200L, r.InputTokens);
        Assert.Equal("Assistant answer was not a proposal.", Assert.Single(logs));
    }

    [Fact]
    public async Task Negative_token_counts_read_as_zero()
    {
        var body = JsonSerializer.Serialize(new
        {
            output = new object[] { new { type = "message", content = new object[] { new { type = "output_text", text = """{"say":"ok","changes":[]}""" } } } },
            usage = new { input_tokens = -900, output_tokens = -1 },
        });
        using var p = new HostedProvider(FakeKey, "m", _ => { }, new FakeHandler(() => Json(body)));
        var r = await p.Propose(Request, 500);
        Assert.Equal(0L, r.InputTokens);
        Assert.Equal(0L, r.OutputTokens);
        Assert.Equal(1, r.Calls);
    }
}
