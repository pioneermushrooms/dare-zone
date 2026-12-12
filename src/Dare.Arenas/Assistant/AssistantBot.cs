using System.Collections.Concurrent;
using Dare.Arenas.Core;
using Dare.Arenas.Core.Assistant;
using SS.Core;
using SS.Core.ComponentCallbacks;
using SS.Core.ComponentInterfaces;

namespace Dare.Arenas;

// The arena settings assistant as a player (dare-zone#132). Each owned arena with the assistant on has
// a spectator named [Assistant] BotName ("Assistant") while real players are in it. It is a server-side
// fake player: no process and no login. Owners private-message it; the conversation is
// Core's AssistantDesk, and this file wires it to the server: who may ask, reading and writing the
// arena's own arena.conf, the arena log, and sending the replies.
//
// The bot never counts as activity: the server's population and idle checks skip fake players, the
// arena's entry time is set only for real players (Callback_PlayerAction), and the zone's own counts
// leave it out. It is never in a ship: the freq-manager advisor refuses it a ship or team, and a ship
// change that gets through anyway is put back to spectator.
public sealed partial class ArenaOwnership
{
    private const string AssistantSection = "Assistant";
    private const string AssistantDefaultBotName = "Assistant";
    private const int AssistantJoinDelayMs = 2000;

    private IFake? _fake;
    private AssistantDesk? _desk;
    private string _assistantBotName = AssistantDefaultBotName;
    private bool _assistantNameTaken;

    // arena name -> its bot; the mainloop changes it, the freq advisor reads it from any thread
    private readonly ConcurrentDictionary<string, Player> _assistantBots = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<Player, string> _assistantPlayers = new();

    private bool IsAssistantPlayer(Player player) => _assistantPlayers.ContainsKey(player);

    private int AssistantSetting(string key, int fallback) =>
        _configManager.GetInt(_configManager.Global, AssistantSection, key, fallback);

    private void StartAssistantBot(IComponentBroker broker)
    {
        _fake = broker.GetInterface<IFake>();
        _desk = new AssistantDesk(() => _assistant, new AssistantHost(this), () => DateTimeOffset.UtcNow);

        var configured = _configManager.GetStr(_configManager.Global, AssistantSection, "BotName");
        if (!string.IsNullOrWhiteSpace(configured) && AccountRules.TryName(configured, out var name, out _))
            _assistantBotName = name;
        else
        {
            if (!string.IsNullOrWhiteSpace(configured))
                Log(LogLevel.Warn, $"[Assistant] BotName '{configured}' is not a valid name; using '{AssistantDefaultBotName}'.");
            _assistantBotName = AssistantDefaultBotName;
        }

        // An account that already holds the name keeps it: no bot then (?ai still works).
        _assistantNameTaken = _accounts?.Find(_assistantBotName) is not null;
        if (_assistantNameTaken)
            Log(LogLevel.Warn, $"An account holds the name '{_assistantBotName}', so the assistant bot is not created. Set [Assistant] BotName to a free name; ?ai still works.");
        else
            AccountStore.Reserve(_assistantBotName);

        ChatMessageCallback.Register(broker, Assistant_Chat);
        ShipFreqChangeCallback.Register(broker, Assistant_ShipFreq);
        ArenaActionCallback.Register(broker, Assistant_ArenaAction);
    }

    private void StopAssistantBot(IComponentBroker broker)
    {
        ArenaActionCallback.Unregister(broker, Assistant_ArenaAction);
        ShipFreqChangeCallback.Unregister(broker, Assistant_ShipFreq);
        ChatMessageCallback.Unregister(broker, Assistant_Chat);
        foreach (var bot in _assistantBots.Values.ToList()) RemoveAssistantBot(bot);
        if (!_assistantNameTaken) AccountStore.Release(_assistantBotName);
        if (_fake is not null) broker.ReleaseInterface(ref _fake);
        _desk = null;
    }

    // ---- presence ----------------------------------------------------------------------

    /// <summary>The store's name of the owned arena (or draft) <paramref name="arena"/> is, when it is active; else null.</summary>
    private string? OwnedArenaName(Arena arena) =>
        _store?.OwnedOrDraft(arena.BaseName.ToLowerInvariant()) is { Status: ArenaStatus.Active } owned ? owned.Name : null;

    /// <summary>The arena owner's switch (Assistant:Enabled in the arena's settings, default on).</summary>
    private static bool AssistantOnIn(Arena arena, IConfigManager config) =>
        arena.Cfg is null || config.GetInt(arena.Cfg, AssistantSection, "Enabled", 1) != 0;

    private bool ShouldHaveAssistantBot(Arena arena) =>
        _fake is not null && _desk is not null && !_assistantNameTaken
        && _assistant is { IsOn: true }
        && AssistantSetting("ShowBot", 1) != 0
        && arena.Status == ArenaState.Running
        && OwnedArenaName(arena) is not null
        && AssistantOnIn(arena, _configManager);

    private bool IsRealPlayer(Player p) => AssistantPresence.IsPilot(p.Type == ClientType.Fake, IsBot(p));

    /// <summary>Real players (not bots, not fake players) in <paramref name="arena"/>, other than <paramref name="except"/>.</summary>
    private List<Player> RealPlayersIn(Arena arena, Player? except = null)
    {
        var list = new List<Player>();
        _playerData.Lock();
        try
        {
            foreach (var p in _playerData.Players)
                if (p != except && p.Arena == arena && p.Status == PlayerState.Playing && IsRealPlayer(p)) list.Add(p);
        }
        finally { _playerData.Unlock(); }
        return list;
    }

    /// <summary>Everyone in <paramref name="arena"/> other than <paramref name="except"/>, as <see cref="AssistantPresence"/> reads them.</summary>
    private List<(bool IsFake, bool IsBot)> Present(Arena arena, Player? except)
    {
        var list = new List<(bool, bool)>();
        _playerData.Lock();
        try
        {
            foreach (var p in _playerData.Players)
                if (p != except && p.Arena == arena && p.Status == PlayerState.Playing) list.Add((p.Type == ClientType.Fake, IsBot(p)));
        }
        finally { _playerData.Unlock(); }
        return list;
    }

    /// <summary>Mainloop, from <see cref="Callback_PlayerAction"/>: the bot comes with the first real player and goes with the last.</summary>
    private void AssistantPlayerAction(Player player, PlayerAction action, Arena? arena)
    {
        if (arena is null || _desk is null || !IsRealPlayer(player)) return;
        if (action == PlayerAction.EnterArena)
        {
            if (_assistantBots.TryGetValue(arena.Name, out var bot)) GreetAssistant(player, arena, bot);
            else if (ShouldHaveAssistantBot(arena))
                _mainloopTimer.SetTimer(() => { EnsureAssistantBot(arena); return false; }, AssistantJoinDelayMs, AssistantJoinDelayMs, arena);
        }
        else if (action is PlayerAction.LeaveArena or PlayerAction.Disconnect)
        {
            if (_assistantBots.TryGetValue(arena.Name, out var bot) && AssistantPresence.IsEmpty(Present(arena, except: player)))
                RemoveAssistantBot(bot);
        }
    }

    private void EnsureAssistantBot(Arena arena)
    {
        if (_fake is null || _assistantBots.ContainsKey(arena.Name) || !ShouldHaveAssistantBot(arena)) return;
        var present = RealPlayersIn(arena);
        if (present.Count == 0) return;
        if (_playerData.FindPlayer(_assistantBotName) is { } holder && !IsAssistantPlayer(holder))
        {
            Log(LogLevel.Warn, $"'{_assistantBotName}' is online as a player, so the assistant bot is not created in {arena.Name}.");
            return;
        }
        var bot = _fake.CreateFakePlayer(_assistantBotName, arena, ShipType.Spec, arena.SpecFreq);
        if (bot is null)
        {
            Log(LogLevel.Warn, $"Could not create the assistant bot in {arena.Name}.");
            return;
        }
        _assistantBots[arena.Name] = bot;
        _assistantPlayers[bot] = arena.Name;
        foreach (var p in present) GreetAssistant(p, arena, bot);
    }

    private void RemoveAssistantBot(Player bot)
    {
        if (!_assistantPlayers.TryRemove(bot, out var arenaName)) return;
        _assistantBots.TryRemove(new KeyValuePair<string, Player>(arenaName, bot));
        _fake?.EndFaked(bot);
    }

    private void Assistant_ArenaAction(Arena arena, ArenaAction action)
    {
        if (action == ArenaAction.Destroy && _assistantBots.TryGetValue(arena.Name, out var bot) && bot.Arena == arena)
            RemoveAssistantBot(bot);
    }

    /// <summary>A ship or team change for the bot that got past the advisor: back to spectator.</summary>
    private void Assistant_ShipFreq(Player player, ShipType newShip, ShipType oldShip, short newFreq, short oldFreq)
    {
        if (!IsAssistantPlayer(player) || player.Arena is not { } arena) return;
        if (newShip != ShipType.Spec || newFreq != arena.SpecFreq)
            _game.SetShipAndFreq(player, ShipType.Spec, arena.SpecFreq);
    }

    private void GreetAssistant(Player player, Arena arena, Player bot)
    {
        if (_desk is null || player.Name is null || OwnedArenaName(arena) is not { } name) return;
        if (_desk.Greeting(player.Name, name, AssistantMayChange(player, name)) is { } line)
            SendAssistant(player, bot, [line]);
    }

    // ---- private messages --------------------------------------------------------------

    /// <summary>Who may ask: checked on the sending player as the server knows them, never a typed name.</summary>
    private bool AssistantMayChange(Player player, string arenaName)
    {
        if (player.Name is null || _store is null) return false;
        return AssistantRights.MayAsk(CanChangeAllSettings(player), player.Flags.Authenticated,
            _store.RoleIn(arenaName, player.Name), AssistantSetting("CoModsMayAsk", 0) != 0);
    }

    /// <summary>Private messages to the bot (in the arena, or <c>:Assistant:</c> from elsewhere).</summary>
    private void Assistant_Chat(Arena? arena, Player? player, ChatMessageType type, ChatSound sound, Player? toPlayer, short freq, ReadOnlySpan<char> message)
    {
        if (type is not (ChatMessageType.Private or ChatMessageType.RemotePrivate)) return;
        if (player is null || toPlayer is null || !IsAssistantPlayer(toPlayer)) return;
        if (!IsRealPlayer(player)) return; // never answer other bots
        var text = message.ToString();
        // every bot has the same name, so the arena is the sender's own
        if (player.Arena is not { } here || !_assistantBots.TryGetValue(here.Name, out var bot))
        {
            _chat.SendMessage(player, $"{_assistantBotName}> PM me from inside the arena you'd like changed.");
            return;
        }
        AskAssistant(player, here, bot, text);
    }

    /// <summary>Mainloop: one message to the assistant, from a PM or <c>?ai</c>. <paramref name="bot"/> is null when there is none in the arena.</summary>
    private async void AskAssistant(Player player, Arena arena, Player? bot, string text)
    {
        if (_desk is not { } desk || player.Name is not { } playerName) return;
        if (OwnedArenaName(arena) is not { } arenaName)
        {
            SendAssistant(player, bot, ["I only work in player-owned arenas."]);
            return;
        }
        if (!AssistantOnIn(arena, _configManager))
        {
            SendAssistant(player, bot, ["The assistant is off in this arena."]);
            return;
        }
        try
        {
            var pm = new AssistantPm(playerName, arenaName, AssistantMayChange(player, arenaName), text, _assistantBotName,
                () => ReferenceEquals(_playerData.FindPlayer(playerName), player) && AssistantMayChange(player, arenaName));
            var lines = await desk.Handle(pm).ConfigureAwait(true);
            if (lines.Count > 0 && ReferenceEquals(_playerData.FindPlayer(playerName), player))
                SendAssistant(player, bot is not null && IsAssistantPlayer(bot) ? bot : null, lines);
        }
        catch (Exception ex)
        {
            Log(LogLevel.Error, $"Assistant request by {playerName} in [{arenaName}] failed ({ex.GetType().Name}).");
            if (ReferenceEquals(_playerData.FindPlayer(playerName), player))
                SendAssistant(player, null, ["That failed; staff can see the details in the log."]);
        }
    }

    /// <summary>Private messages from the bot when it shares the player's arena; otherwise arena messages "Assistant> ...".</summary>
    private void SendAssistant(Player to, Player? bot, IReadOnlyList<string> lines)
    {
        if (bot is not null && bot.Arena is not null && bot.Arena == to.Arena)
        {
            var set = new HashSet<Player> { to };
            foreach (var line in lines) _chat.SendAnyMessage(set, ChatMessageType.Private, ChatSound.None, bot, line);
            return;
        }
        foreach (var line in lines) _chat.SendMessage(to, $"{_assistantBotName}> {line}");
    }

    // ---- the server side of the desk ---------------------------------------------------

    private sealed class AssistantHost(ArenaOwnership m) : IAssistantHost
    {
        public IReadOnlyCollection<string> NamesToScrub(string arena)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            m._playerData.Lock();
            try
            {
                foreach (var p in m._playerData.Players)
                {
                    if (p.Name is { Length: > 0 } n) names.Add(n);
                    if (p.Squad is { Length: > 0 } s) names.Add(s);
                }
            }
            finally { m._playerData.Unlock(); }
            if (m._store?.OwnedOrDraft(arena) is { } owned)
            {
                names.Add(owned.Owner);
                foreach (var c in owned.CoMods) names.Add(c);
            }
            return names;
        }

        public async Task<Func<string, string, string?>?> ReadValues(string arena)
        {
            var cfg = await m.OpenArenaConfigAsync(arena).ConfigureAwait(true);
            if (cfg is null) return null;
            try
            {
                // a snapshot: the validator may read it off the mainloop
                var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
                foreach (var e in m.AssistantCatalogueNow().Entries)
                    values[$"{e.Section}:{e.Key}"] = m._configManager.GetStr(cfg, e.Section, e.Key);
                return (section, key) => values.TryGetValue($"{section}:{key}", out var v) ? v : null;
            }
            finally
            {
                m.CloseArenaConfig(cfg);
            }
        }

        public string? LockRefusal(string arena) => m.LiveEditRefusal(arena);

        public string? RestartNote(string arena, IReadOnlyList<AcceptedChange> changes)
        {
            var running = m._arenaManager.FindArena(arena);
            if (running?.Cfg is null) return null;
            // the running arena reads another file when its value differs from the arena's own
            return changes.Any(c => !ArenaConfigFile.IsLive(m._configManager.GetStr(running.Cfg, c.Section, c.Key), c.Old ?? ""))
                ? "Some of this takes effect after ?recyclearena (the running arena isn't using its own settings file yet)."
                : null;
        }

        public async Task<ApplyOutcome> Apply(string arena, string actor, IReadOnlyList<SettingWrite> writes)
        {
            var cfg = await m.OpenArenaConfigAsync(arena).ConfigureAwait(true);
            if (cfg is null) return new ApplyOutcome(false, ConfigMissingMessage);
            try
            {
                return m.ApplyAssistantWrites(cfg, arena, actor, writes);
            }
            finally
            {
                m.CloseArenaConfig(cfg);
            }
        }

        public string? UndoPath(string arena) =>
            ArenaConfigFile.OwnPath(ArenasDir, arena) is { } conf && Path.GetDirectoryName(conf) is { } dir
                ? Path.Combine(dir, UndoStore.FileName)
                : null;

        public void PublicLog(string arena, string actor, string detail) => m.Store.RecordEvent(arena, actor, "settings", detail);

        public void PrivateLog(string arena, string actor, string text) =>
            m.Log(LogLevel.Info, $"Assistant: {actor} in [{arena}]: {text}");
    }

    /// <summary>
    /// The assistant's change set through the same checks as <c>?arenaset</c> (live-edit lock,
    /// allow-list, value checks, the per-minute limits; the set counts as one batch). If a write
    /// fails, the ones already written are put back.
    /// </summary>
    private ApplyOutcome ApplyAssistantWrites(ConfigHandle cfg, string arenaName, string actor, IReadOnlyList<SettingWrite> writes)
    {
        if (LiveEditRefusal(arenaName) is { } locked) return new ApplyOutcome(false, locked);
        var documented = DocumentedArenaSettings();
        var policy = new SettingsPolicy(documented.Values);
        var resolved = new List<(string Section, string Key, string Value)>();
        foreach (var w in writes)
        {
            if (!TryResolveSetting(documented, policy, $"{w.Section}:{w.Key}", w.Value, out var section, out var key, out var value, out var error))
                return new ApplyOutcome(false, $"Nothing changed: {error}");
            resolved.Add((section, key, value));
        }
        // every old value first: a setting with no value can't be put back exactly, so nothing is written (AssistantWrites)
        var (plan, refusal) = AssistantWrites.WithOldValues(
            resolved.Select(r => new SettingWrite(r.Section, r.Key, r.Value)).ToList(),
            (s, k) => _configManager.GetStr(cfg, s, k));
        if (plan is null) return new ApplyOutcome(false, refusal!);

        if (!_settingBatchLimiter.TryTake(arenaName) || !_settingLimiter.TryTake(arenaName))
            return new ApplyOutcome(false, $"Too many setting changes for '{arenaName}' just now. Try again shortly.");

        var written = new List<(string Section, string Key, string Old)>();
        var notLive = false;
        foreach (var (w, old) in plan)
        {
            var (section, key, value) = (w.Section, w.Key, w.Value);
            try
            {
                WriteArenaSetting(cfg, arenaName, section, key, value, $"{actor} (assistant) with Dare.Arenas");
            }
            catch (Exception ex)
            {
                Log(LogLevel.Error, $"Assistant write {section}:{key} in [{arenaName}] failed ({ex.GetType().Name}); putting back {written.Count}.");
                foreach (var (s, k, o) in Enumerable.Reverse(written))
                {
                    try { WriteArenaSetting(cfg, arenaName, s, k, o, $"{actor} (assistant, put back) with Dare.Arenas"); }
                    catch (Exception again) { Log(LogLevel.Error, $"Putting back {s}:{k} in [{arenaName}] failed ({again.GetType().Name})."); }
                }
                return new ApplyOutcome(false, "A write failed, so I put back what I had written. Nothing changed.");
            }
            written.Add((section, key, old));
            Log(LogLevel.Info, $"{actor} (assistant) set {section}:{key} in [{arenaName}]: '{old}' -> '{value}'.");
            if (LiveNote(arenaName, section, key, value).Length > 0) notLive = true;
        }
        return new ApplyOutcome(true, notLive ? "The running arena isn't using its own settings file yet, so this takes effect after ?recyclearena." : "");
    }
}
