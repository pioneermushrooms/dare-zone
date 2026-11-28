using System.Reflection;
using Dare.Arenas.Core;
using SS.Core;
using SS.Core.ComponentInterfaces;

namespace Dare.Arenas;

// The voice menu (Tribes-style quick voice lines). The Dare client's V menu sends ?v <code>; the
// line goes out as the sender's public (global phrases) or team (team phrases) chat carrying the
// phrase's sound id in the sender's voice (128 + slot, or 192 + slot for voice 2), so every client
// shows "Name> text" and Dare clients play the clip.
// Specs: docs/superpowers/specs/2026-11-25-voice-menu-design.md, 2026-11-27-voice-packs-design.md
public sealed partial class ArenaOwnership
{
    private VoicePhrases? _voicePhrases;
    private VoiceLimiter? _voiceLimiter;

    private void LoadVoice()
    {
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("voice.phrases.json")
                ?? throw new FormatException("voice.phrases.json is not embedded");
            using var reader = new StreamReader(stream);
            _voicePhrases = VoicePhrases.Parse(reader.ReadToEnd());
        }
        catch (Exception ex)
        {
            Log(LogLevel.Error, $"Voice menu off: {ex.Message}");
            _voicePhrases = null;
        }
        _voiceLimiter = new VoiceLimiter(() => DateTimeOffset.UtcNow);
    }

    [ConfigHelp<bool>("Voice", "Enabled", ConfigScope.Arena, Default = true,
        Description = "Whether players can use the voice menu (?v) in this arena.")]
    [ConfigHelp<int>("Voice", "Burst", ConfigScope.Arena, Default = 3, Min = 1, Max = 20,
        Description = "Voice lines a player may send within Voice:Window seconds before being silenced.")]
    [ConfigHelp<int>("Voice", "Window", ConfigScope.Arena, Default = 6, Min = 1, Max = 60,
        Description = "Seconds over which Voice:Burst is counted.")]
    [ConfigHelp<int>("Voice", "Silence", ConfigScope.Arena, Default = 10, Min = 0, Max = 300,
        Description = "Seconds a player's voice lines are dropped after going over the limit.")]
    private VoiceLimits ArenaVoiceLimits(Arena arena) => arena.Cfg is not { } cfg
        ? VoiceLimits.Default
        : new VoiceLimits(
            Math.Clamp(_configManager.GetInt(cfg, "Voice", "Burst", 3), 1, 20),
            TimeSpan.FromSeconds(Math.Clamp(_configManager.GetInt(cfg, "Voice", "Window", 6), 1, 60)),
            TimeSpan.FromSeconds(Math.Clamp(_configManager.GetInt(cfg, "Voice", "Silence", 10), 0, 300)));

    [CommandHelp(
        Targets = CommandTarget.None,
        Args = "<code> [voice]",
        Description = """
            Says a voice-menu line (the Dare client's V menu sends these). Global lines go to the
            arena, team lines to your team. Voice 2 is the second voice pack (the client sends it);
            anything else is voice 1. Too many in a row silences your voice lines for a bit.
            """)]
    private void Command_v(ReadOnlySpan<char> commandName, ReadOnlySpan<char> parameters, Player player, ITarget target)
    {
        if (player.Arena is not { } arena || player.Name is null) return;

        if (_voicePhrases is null || _voiceLimiter is null
            || (arena.Cfg is { } cfg && _configManager.GetInt(cfg, "Voice", "Enabled", 1) == 0))
        {
            Reply(player, "Voice is off in this arena.");
            return;
        }

        var (code, voice) = VoicePhrases.ParseCommand(parameters.ToString());
        if (!_voicePhrases.TryGet(code, out var phrase))
        {
            Reply(player, "Unknown voice command.");
            return;
        }

        var type = phrase.Scope == VoiceScope.Global ? ChatMessageType.Pub : ChatMessageType.Freq;
        // The player's own mask (?shutup) and the arena's (Chat:RestrictChat, ?setcm), as typed chat.
        if ((_chat.GetPlayerChatMask(player) | _chat.GetArenaChatMask(arena)).IsRestricted(type))
        {
            Reply(player, "You can't talk right now.");
            return;
        }

        var limits = ArenaVoiceLimits(arena);
        var verdict = _voiceLimiter.Try(player.Name, limits);
        if (verdict.Kind == VoiceVerdictKind.SilencedNow)
        {
            Reply(player, $"Voice silenced for {(int)limits.Silence.TotalSeconds} s - too many voice lines.");
            return;
        }
        if (verdict.Kind == VoiceVerdictKind.Silenced) return;

        var sound = (ChatSound)phrase.SoundFor(voice);
        var text = phrase.ChatText(player.Position.X, player.Position.Y);

        // Continuum gets the text without the sound: ids 128-255 mean nothing to it, and what it
        // would do with one is unverified. Every other client (the Dare client) hears the clip.
        var withSound = new HashSet<Player>();
        var textOnly = new HashSet<Player>();
        _playerData.Lock();
        try
        {
            foreach (var p in _playerData.Players)
                if (p.Status == PlayerState.Playing && p.Arena == arena
                    && (phrase.Scope == VoiceScope.Global || p.Freq == player.Freq))
                    (p.Type == ClientType.Continuum ? textOnly : withSound).Add(p);
        }
        finally { _playerData.Unlock(); }

        if (withSound.Count > 0) _chat.SendAnyMessage(withSound, type, sound, player, text);
        if (textOnly.Count > 0) _chat.SendAnyMessage(textOnly, type, ChatSound.None, player, text);
        // The website's chat panel listens to chat callbacks; this line didn't come through Chat, so
        // other ChatMessageCallback listeners (none today besides the web panel) don't see it either.
        Callback_Chat(arena, player, type, sound, null, player.Freq, text);
    }
}
