using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Dare.Arenas.Core.Assistant;

/// <summary>
/// What a provider returns: the parsed proposal (null when the call failed or the answer was not of
/// the schema's shape) and the tokens it reported (null when it reported none: the ledger then keeps
/// the call at its worst case). <paramref name="Calls"/> is how many paid calls were made: a retry
/// after a timeout is a second one, and the first may still be billed.
/// </summary>
public sealed record ProviderResult(Proposal? Proposal, long? InputTokens, long? OutputTokens, int Calls = 1);

/// <summary>Turns a request into proposed setting changes. Validation, confirmation and applying are never the provider's job.</summary>
public interface IAssistantProvider : IDisposable
{
    /// <summary>The model's name, for the ledger.</summary>
    string Model { get; }

    Task<ProviderResult> Propose(AssistantRequest request, int maxOutputTokens, CancellationToken cancel = default);
}

/// <summary>
/// The hosted provider: the zone's own key, on an OpenAI-style Responses endpoint, with strict
/// structured output. The instructions and catalogue go first (the same in every request, so the
/// provider caches them). Limits: an 8 s timeout, a 64 KiB answer, and one retry, on a timeout only.
/// Failures are reported by exception type or HTTP status only: never the request, its headers or
/// the answer's body, so the key and the owner's text never reach a log.
/// </summary>
public sealed class HostedProvider : IAssistantProvider
{
    public static readonly Uri DefaultEndpoint = new("https://api.openai.com/v1/responses");
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(8);
    public const int MaxAnswerBytes = 64 * 1024;

    private readonly HttpClient _http;
    private readonly string _key;
    private readonly Uri _endpoint;
    private readonly Action<string> _warn;

    public string Model { get; }

    /// <param name="handler">For tests; null uses a handler that follows no redirects.</param>
    public HostedProvider(string key, string model, Action<string> warn, HttpMessageHandler? handler = null, Uri? endpoint = null)
    {
        _key = key;
        Model = model;
        _warn = warn;
        _endpoint = endpoint ?? DefaultEndpoint;
        _http = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = Timeout,
            MaxResponseContentBufferSize = MaxAnswerBytes,
        };
    }

    public async Task<ProviderResult> Propose(AssistantRequest request, int maxOutputTokens, CancellationToken cancel = default)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await Send(request, maxOutputTokens, cancel).ConfigureAwait(false) with { Calls = attempt + 1 };
            }
            catch (TaskCanceledException) when (!cancel.IsCancellationRequested && attempt == 0)
            {
                // a timeout: try once more
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException
                or InvalidOperationException or KeyNotFoundException or FormatException)
            {
                _warn($"Assistant request failed ({ex.GetType().Name}).");
                return new ProviderResult(null, null, null, attempt + 1);
            }
        }
    }

    private async Task<ProviderResult> Send(AssistantRequest request, int maxOutputTokens, CancellationToken cancel)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, _endpoint);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _key);
        req.Content = JsonContent.Create(new Dictionary<string, object>
        {
            ["model"] = Model,
            ["store"] = false,
            ["max_output_tokens"] = maxOutputTokens,
            ["instructions"] = request.Instructions + "\n\n" + request.Catalogue,
            ["input"] = request.Input,
            ["text"] = new Dictionary<string, object>
            {
                ["format"] = new Dictionary<string, object>
                {
                    ["type"] = "json_schema",
                    ["name"] = "settings_proposal",
                    ["strict"] = true,
                    ["schema"] = AssistantPrompt.Schema(),
                },
            },
        });
        using var response = await _http.SendAsync(req, cancel).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            _warn($"Assistant request failed (HTTP {(int)response.StatusCode}).");
            return new ProviderResult(null, null, null);
        }
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancel).ConfigureAwait(false));
        var root = json.RootElement;
        long? inTok = null, outTok = null;
        if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
        {
            if (usage.TryGetProperty("input_tokens", out var i) && i.TryGetInt64(out var iv)) inTok = Math.Max(0, iv);
            if (usage.TryGetProperty("output_tokens", out var o) && o.TryGetInt64(out var ov)) outTok = Math.Max(0, ov);
        }
        var text = string.Concat(root.GetProperty("output").EnumerateArray()
            .Where(item => item.TryGetProperty("type", out var t) && t.GetString() == "message")
            .SelectMany(item => item.GetProperty("content").EnumerateArray())
            .Where(part => part.TryGetProperty("type", out var t) && t.GetString() == "output_text")
            .Select(part => part.GetProperty("text").GetString() ?? ""));
        var proposal = AssistantPrompt.Parse(text);
        if (proposal is null) _warn("Assistant answer was not a proposal.");
        return new ProviderResult(proposal, inTok, outTok);
    }

    public void Dispose() => _http.Dispose();
}
