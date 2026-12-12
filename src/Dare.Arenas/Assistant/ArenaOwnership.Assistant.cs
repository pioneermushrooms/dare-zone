using System.Globalization;
using Dare.Arenas.Core;
using Dare.Arenas.Core.Assistant;
using SS.Core;
using SS.Core.ComponentInterfaces;

namespace Dare.Arenas;

// The arena settings assistant's core (dare-zone#131): the catalogue from the server's config help,
// the hosted provider, and the ledger and caps. Nothing here talks to players: the Assistant bot
// (dare-zone#132) calls Assistant.Ask, shows the proposal and applies it only on the owner's yes.
//
// The key is read from conf/assistant-secrets.conf ([Assistant] ApiKey, Model), placed on the server
// by hand at deploy. It is never logged. The caps are [Assistant] keys of global config, read on each
// request; their defaults are the ones the maintainer delegated (AssistantCaps).
public sealed partial class ArenaOwnership
{
    private const string AssistantSecretsPath = "conf/assistant-secrets.conf";
    internal const string AssistantLedgerPath = "data/assistant-ledger.jsonl";
    private const string AssistantDefaultModel = "gpt-4.1-mini";

    private AssistantService? _assistant;
    private string? _assistantModel;

    /// <summary>The assistant, or null before load. Check <see cref="AssistantService.IsOn"/> before offering it.</summary>
    internal AssistantService? Assistant => _assistant;

    private void LoadAssistant()
    {
        IAssistantProvider? provider = null;
        try
        {
            if (File.Exists(AssistantSecretsPath))
            {
                var secrets = File.ReadAllText(AssistantSecretsPath);
                var key = SecretsFile.Get(secrets, "Assistant", "ApiKey");
                var model = SecretsFile.Get(secrets, "Assistant", "Model") ?? AssistantDefaultModel;
                if (!string.IsNullOrWhiteSpace(key))
                    provider = new HostedProvider(key, model, message => Log(LogLevel.Warn, message));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log(LogLevel.Warn, $"Could not read the assistant's configuration ({ex.GetType().Name}).");
        }

        AssistantLedger ledger;
        try
        {
            ledger = new AssistantLedger(AssistantLedgerPath, () => DateTimeOffset.UtcNow);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log(LogLevel.Warn, $"Could not open the assistant's ledger ({ex.GetType().Name}); the assistant is off.");
            provider?.Dispose();
            return;
        }

        _assistantModel = provider?.Model;
        _assistant = new AssistantService(AssistantCatalogueNow, provider, ledger, AssistantCapsNow);
        Log(LogLevel.Info,
            _assistant.IsOn ? $"Assistant on (model {provider!.Model})."
            : provider is not null && !AssistantCapsNow().PricesKnown
                ? $"Assistant off: the price of model {provider.Model} is unknown. Set [Assistant] InputUsdPerMTok and OutputUsdPerMTok."
            : "Assistant off (no key, or a cap is 0).");
    }

    private void UnloadAssistant()
    {
        _assistant?.Dispose();
        _assistant = null;
    }

    private AssistantCaps AssistantCapsNow() =>
        AssistantCaps.From(key => _configManager.GetStr(_configManager.Global, "Assistant", key), _assistantModel);

    /// <summary>The settings owners may change, from the config help as it is now (it fills in as modules load).</summary>
    private AssistantCatalogue AssistantCatalogueNow()
    {
        var policy = new SettingsPolicy(DocumentedArenaSettings().Values);
        var records = new List<HelpRecord>();
        _configHelp.Lock();
        try
        {
            foreach (var section in _configHelp.Sections)
            {
                if (!_configHelp.TryGetSectionKeys(section, out var keys)) continue;
                foreach (var key in keys)
                {
                    if (!_configHelp.TryGetSettingHelp(section, key, out var help)) continue;
                    foreach (var record in help)
                    {
                        if (record.Attribute.Scope != ConfigScope.Arena) continue;
                        if (ToHelpRecord(record.Attribute) is { } r) records.Add(r);
                        break;
                    }
                }
            }
        }
        finally
        {
            _configHelp.Unlock();
        }
        return AssistantCatalogue.Build(records, policy.IsEditable, IsUploadOnly);
    }

    /// <summary>A help attribute as the catalogue reads it; null for a type it can't range-check.</summary>
    internal static HelpRecord? ToHelpRecord(IConfigHelpAttribute a)
    {
        var type = Nullable.GetUnderlyingType(a.Type) ?? a.Type;
        if (type == typeof(string))
            return new HelpRecord(a.Section, a.Key, CatalogueKind.Text, 0, 0, a.DefaultValue, a.Description);
        if (type == typeof(bool))
            return new HelpRecord(a.Section, a.Key, CatalogueKind.Bool, 0, 1,
                a.DefaultValue is { } d && ProposalValidator.ParseBool(d) is { } on ? (on ? "1" : "0") : null, a.Description);
        if (type.IsEnum)
            return new HelpRecord(a.Section, a.Key, CatalogueKind.Enum, 0, 0, a.DefaultValue, a.Description, Enum.GetNames(type));

        (long lo, long hi)? bounds =
            type == typeof(byte) ? (byte.MinValue, byte.MaxValue) :
            type == typeof(sbyte) ? (sbyte.MinValue, sbyte.MaxValue) :
            type == typeof(short) ? (short.MinValue, short.MaxValue) :
            type == typeof(ushort) ? (ushort.MinValue, ushort.MaxValue) :
            type == typeof(int) ? (int.MinValue, int.MaxValue) :
            type == typeof(uint) ? (uint.MinValue, uint.MaxValue) :
            null;
        if (bounds is not { } b) return null;
        var min = long.TryParse(a.Min, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var mn) ? Math.Max(mn, b.lo) : b.lo;
        var max = long.TryParse(a.Max, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var mx) ? Math.Min(mx, b.hi) : b.hi;
        return new HelpRecord(a.Section, a.Key, CatalogueKind.Int, min, max, a.DefaultValue, a.Description);
    }
}
