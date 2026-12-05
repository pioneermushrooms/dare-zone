using System.Reflection;
using Dare.Arenas.Core;
using SS.Core;
using SS.Core.ComponentInterfaces;

namespace Dare.Arenas;

/// <summary>
/// SubspaceServer's matchmaking (<c>?next</c>, team-versus and duel matches) keeps its stats through an
/// IGameStatsRepository (SS.Matchmaking); upstream that is a PostgreSQL database. This module is ours instead, over the
/// accounts db: every finished queued match is saved as a match record and rated (Glicko-2, like the ranked arenas),
/// and the matchmaker's team balancing reads our ratings. Load it in Modules.config BEFORE the matchmaking stats
/// modules (they look the repository up when they load), in place of PostgreSqlGameStats.
/// The playlist of a game: the arena's, when staff ranked it (?rankedarena); otherwise the queue's name from
/// conf/TeamVersusMatch.conf (GameTypeId → Queue), and "1v1" for duels (game type 1).
/// The server loads every plugin into its own assembly context, so SS.Matchmaking's interface type can't be named
/// here at compile time: Load finds the loaded SS.Matchmaking assembly and registers a <see cref="DispatchProxy"/>
/// that implements its IGameStatsRepository and calls <see cref="SaveGameAsync"/> and <see cref="GetPlayerRatingsAsync"/>.
/// Spec: docs/superpowers/specs/2026-11-29-match-records-rankings-design.md ("Step 4").
/// </summary>
public sealed class MatchmakingStats : IModule
{
    private const string MatchmakingAssembly = "SS.Matchmaking", RepositoryType = "SS.Matchmaking.Interfaces.IGameStatsRepository";

    private const string LogName = "Dare.Matchmaking";
    private const string TeamVersusConf = "TeamVersusMatch.conf";
    internal const long DuelGameType = 1;

    private readonly IMainloop _mainloop;
    private readonly ILogManager _logManager;
    private readonly IConfigManager _configManager;
    private readonly IPlayerData _playerData;
    private readonly IChat _chat;

    private AccountStore? _store;
    private Type? _repositoryType;
    private object? _token; // InterfaceRegistrationToken<IGameStatsRepository>
    private readonly Dictionary<long, string> _playlists = new() { [DuelGameType] = "1v1" };

    public MatchmakingStats(IMainloop mainloop, ILogManager logManager, IConfigManager configManager, IPlayerData playerData, IChat chat)
    {
        _mainloop = mainloop;
        _logManager = logManager;
        _configManager = configManager;
        _playerData = playerData;
        _chat = chat;
    }

    bool IModule.Load(IComponentBroker broker)
    {
        try { _store = new AccountStore(ArenaOwnership.DbPath, () => DateTimeOffset.UtcNow); }
        catch (Exception ex)
        {
            Log(LogLevel.Error, $"Could not open the account store: {ex.Message}");
            return false;
        }
        _repositoryType = AppDomain.CurrentDomain.GetAssemblies()
            .FirstOrDefault(a => a.GetName().Name == MatchmakingAssembly)?.GetType(RepositoryType);
        if (_repositoryType is null)
        {
            Log(LogLevel.Warn, $"{MatchmakingAssembly} isn't loaded yet: load this module after MatchmakingQueues and before the stats modules. Queued matches won't be recorded.");
            return true;
        }
        ReadPlaylists();
        var proxy = DispatchProxy.Create(_repositoryType, typeof(RepositoryProxy));
        ((RepositoryProxy)proxy).Target = this;
        _token = typeof(IComponentBroker).GetMethod(nameof(IComponentBroker.RegisterInterface))!
            .MakeGenericMethod(_repositoryType).Invoke(broker, [proxy, null]);
        Log(LogLevel.Info, $"Loaded: queued matches are recorded and rated ({string.Join(", ", _playlists.Select(kv => $"type {kv.Key} = {kv.Value}"))}).");
        return true;
    }

    bool IModule.Unload(IComponentBroker broker)
    {
        if (_token is not null && _repositoryType is not null)
        {
            object?[] args = [_token];
            var left = (int)typeof(IComponentBroker).GetMethod(nameof(IComponentBroker.UnregisterInterface))!
                .MakeGenericMethod(_repositoryType).Invoke(broker, args)!;
            if (left != 0) return false;
            _token = null;
        }
        _store?.Dispose();
        _store = null;
        return true;
    }

    /// <summary>GameTypeId → playlist from the team-versus config: [Matchmaking] MatchN = section, the section's GameTypeId and Queue.</summary>
    private void ReadPlaylists()
    {
        foreach (var (type, playlist) in ReadPlaylists(_configManager)) _playlists[type] = playlist;
    }

    /// <summary>GameTypeId → playlist (the queue's name) from conf/TeamVersusMatch.conf, plus 1 → "1v1" for duels.</summary>
    internal static Dictionary<long, string> ReadPlaylists(IConfigManager configManager)
    {
        var map = new Dictionary<long, string> { [DuelGameType] = "1v1" };
        foreach (var (type, queue, _) in ReadQueues(configManager))
            if (type > 0) map[type] = queue;
        return map;
    }

    /// <summary>A queue's arena base name (ArenaBaseName) → its playlist, from conf/TeamVersusMatch.conf: the arenas queued matches are rated in.</summary>
    internal static Dictionary<string, string> ReadArenaPlaylists(IConfigManager configManager)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, queue, arenaBase) in ReadQueues(configManager))
            if (arenaBase is { Length: > 0 }) map[RankedArenas.BaseName(arenaBase)] = queue;
        return map;
    }

    /// <summary>[Matchmaking] MatchN = section: each section's GameTypeId, Queue (its playlist) and ArenaBaseName.</summary>
    private static List<(long Type, string Queue, string? ArenaBase)> ReadQueues(IConfigManager configManager)
    {
        var list = new List<(long, string, string?)>();
        var ch = Task.Run(() => configManager.OpenConfigFileAsync(null, TeamVersusConf)).GetAwaiter().GetResult();
        if (ch is null) return list;
        try
        {
            for (var i = 1; i <= 64; i++)
            {
                if (configManager.GetStr(ch, "Matchmaking", $"Match{i}") is not { Length: > 0 } section) break;
                var type = configManager.GetInt(ch, section, "GameTypeId", 0);
                var queue = AccountStore.CleanPlaylist(configManager.GetStr(ch, section, "Queue") ?? section);
                if (queue is not null) list.Add((type, queue, configManager.GetStr(ch, section, "ArenaBaseName")));
            }
        }
        finally { configManager.CloseConfigFile(ch); }
        return list;
    }

    /// <summary>The playlist a match in <paramref name="arena"/> is rated in: shared with the scripts' ranked rule (RankedArenas).</summary>
    internal string? PlaylistOf(long gameType, string arena) =>
        RankedArenas.Playlist(arena, _store is { } store ? store.RankedPlaylist : _ => null, _playlists.GetValueOrDefault(gameType), arenaQueues: null);

    // ---- IGameStatsRepository --------------------------------------------------------------------------

    internal async Task<long?> SaveGameAsync(Stream jsonStream)
    {
        if (_store is not { } store) return null;
        string json;
        using (var reader = new StreamReader(jsonStream, leaveOpen: true)) json = await reader.ReadToEndAsync().ConfigureAwait(false);
        return await Task.Run(() =>
        {
            // the mode shown with the match is the queue's name (or 1v1); the arena's ranked playlist, if any, rates it
            var peek = MatchmakingGame.Parse(json, "");
            if (peek is not { } p) { Log(LogLevel.Warn, "A queued match came in that couldn't be read; not saved."); return (long?)null; }
            var mode = _playlists.GetValueOrDefault(p.GameTypeId) ?? $"type{p.GameTypeId}";
            var match = p.Match with { Mode = mode };
            var playlist = PlaylistOf(p.GameTypeId, match.Arena);
            var id = store.SaveMatch(match, playlist, out var changes);
            Log(LogLevel.Info, $"{{{match.Arena}}} Queued match #{id}: {mode}, {match.Seconds} s, {match.Pilots.Count} pilot(s), "
                + (changes.Count > 0 ? $"rated in {playlist}." : "not rated."));
            if (changes.Count > 0) _mainloop.QueueMainWorkItem(TellRatings, changes);
            return (long?)id;
        }).ConfigureAwait(false);
    }

    internal Task GetPlayerRatingsAsync(long gameTypeId, Dictionary<string, int> playerRatingDictionary)
    {
        if (_store is not { } store || _playlists.GetValueOrDefault(gameTypeId) is not { } playlist) return Task.CompletedTask;
        return Task.Run(() =>
        {
            foreach (var name in playerRatingDictionary.Keys.ToList())
                if (store.RatingsOf(name).FirstOrDefault(r => r.Playlist == playlist) is { } r)
                    playerRatingDictionary[name] = r.Rating;
                else
                    playerRatingDictionary[name] = (int)GlickoRating.Start.Rating;
        });
    }

    private void TellRatings(IReadOnlyList<RatingChange> changes)
    {
        foreach (var c in changes)
            if (_playerData.FindPlayer(c.Name) is { } p)
                _chat.SendMessage(p, $"Rating ({c.Playlist}): {c.After} ({(c.After >= c.Before ? "+" : "")}{c.After - c.Before}).");
    }

    private void Log(LogLevel level, string message) => _logManager.LogM(level, LogName, message);

    /// <summary>Implements SS.Matchmaking's IGameStatsRepository (named only at run time) by calling the module.</summary>
    public class RepositoryProxy : DispatchProxy
    {
        internal MatchmakingStats? Target;

        protected override object? Invoke(MethodInfo? method, object?[]? args) => (method?.Name, Target) switch
        {
            ("SaveGameAsync", { } t) => t.SaveGameAsync((Stream)args![0]!),
            ("GetPlayerRatingsAsync", { } t) => t.GetPlayerRatingsAsync(Convert.ToInt64(args![0]), (Dictionary<string, int>)args[1]!),
            ("SaveGameAsync", null) => Task.FromResult<long?>(null),
            _ => Task.CompletedTask,
        };
    }
}
