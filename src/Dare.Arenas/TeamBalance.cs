using System.Collections;
using System.Reflection;
using Dare.Arenas.Core;
using SS.Core;
using SS.Core.ComponentInterfaces;

namespace Dare.Arenas;

/// <summary>
/// Fairer teams for SS.Matchmaking's team-versus matches. The matchmaker asks its stats behaviour
/// (ITeamVersusStatsBehavior, the TeamVersusStats module) to balance each match's solo players; upstream that deals
/// them out in snake order by rating. This module wraps that behaviour: BalanceTeamsAsync is ours
/// (<see cref="TeamBalancer"/> on our Glicko ratings: the split with the smallest gap between the teams' averages),
/// and every other call goes on to TeamVersusStats unchanged. Each player is told the two teams' averages and the
/// chance of winning. Premade groups (?group) aren't touched: the matchmaker keeps them together.
/// Load it in Modules.config right AFTER TeamVersusStats and BEFORE TeamVersusMatch (the matchmaker looks the
/// behaviour up when it loads, and the latest registration wins). SS.Matchmaking's types load in their own
/// assembly context, so the wrapper is a DispatchProxy made at run time, like <see cref="MatchmakingStats"/>.
/// </summary>
public sealed class TeamBalance : IModule
{
    private const string LogName = "Dare.Matchmaking";
    private const string BehaviorType = "SS.Matchmaking.Interfaces.ITeamVersusStatsBehavior";

    private readonly ILogManager _logManager;
    private readonly IConfigManager _configManager;
    private readonly IPlayerData _playerData;
    private readonly IChat _chat;
    private readonly IMainloop _mainloop;

    private AccountStore? _store;
    private Type? _behaviorType;
    private object? _inner, _token;
    private Dictionary<long, string> _playlists = new();

    public TeamBalance(ILogManager logManager, IConfigManager configManager, IPlayerData playerData, IChat chat, IMainloop mainloop)
    {
        _logManager = logManager;
        _configManager = configManager;
        _playerData = playerData;
        _chat = chat;
        _mainloop = mainloop;
    }

    bool IModule.Load(IComponentBroker broker)
    {
        _behaviorType = AppDomain.CurrentDomain.GetAssemblies()
            .FirstOrDefault(a => a.GetName().Name == "SS.Matchmaking")?.GetType(BehaviorType);
        if (_behaviorType is null) { Log(LogLevel.Info, "No SS.Matchmaking: team balancing not installed."); return true; }
        _inner = Generic(nameof(IComponentBroker.GetInterface), 1).MakeGenericMethod(_behaviorType).Invoke(broker, [null]);
        if (_inner is null)
        {
            Log(LogLevel.Warn, "TeamVersusStats isn't loaded yet: load this module after it and before TeamVersusMatch. Teams stay in snake order.");
            return true;
        }
        try { _store = new AccountStore(ArenaOwnership.DbPath, () => DateTimeOffset.UtcNow); }
        catch (Exception ex) { Log(LogLevel.Error, $"Could not open the account store: {ex.Message}"); return false; }
        _playlists = MatchmakingStats.ReadPlaylists(_configManager);
        var proxy = DispatchProxy.Create(_behaviorType, typeof(BehaviorProxy));
        ((BehaviorProxy)proxy).Owner = this;
        _token = Generic(nameof(IComponentBroker.RegisterInterface), 2).MakeGenericMethod(_behaviorType).Invoke(broker, [proxy, null]);
        Log(LogLevel.Info, "Loaded: team-versus teams are balanced on our ratings (smallest gap between team averages).");
        return true;
    }

    bool IModule.Unload(IComponentBroker broker)
    {
        if (_behaviorType is null) return true;
        if (_token is not null)
        {
            object?[] args = [_token];
            if ((int)Generic(nameof(IComponentBroker.UnregisterInterface), 1).MakeGenericMethod(_behaviorType).Invoke(broker, args)! != 0) return false;
            _token = null;
        }
        if (_inner is not null)
        {
            object?[] args = [_inner, null];
            Generic(nameof(IComponentBroker.ReleaseInterface), 2).MakeGenericMethod(_behaviorType).Invoke(broker, args);
            _inner = null;
        }
        _store?.Dispose();
        _store = null;
        return true;
    }

    private static MethodInfo Generic(string name, int parameters) =>
        typeof(IComponentBroker).GetMethods().First(m => m.Name == name && m.IsGenericMethod && m.GetParameters().Length == parameters);

    /// <summary>
    /// The matchmaker's teams for one match (TeamLineup.Players: name → premade group or null), rebalanced in place.
    /// False (the matchmaker then randomizes) only when something is off; the game still starts.
    /// </summary>
    internal async Task<bool> BalanceAsync(object? configuration, IReadOnlyList<object> teams)
    {
        if (_store is not { } store || teams.Count < 2) return false;
        try
        {
            var gameTypeProp = configuration?.GetType().GetInterfaces().Append(configuration.GetType())
                .Select(t => t.GetProperty("GameTypeId")).FirstOrDefault(p => p is not null);
            var gameType = Convert.ToInt64(gameTypeProp?.GetValue(configuration) ?? 0L);
            var playlist = _playlists.GetValueOrDefault(gameType);
            // TeamLineup.Players is a public field: name → premade group id (null for solo players)
            var players = teams.Select(t => (IDictionary)(t.GetType().GetField("Players")?.GetValue(t) ?? t.GetType().GetProperty("Players")!.GetValue(t))!).ToList();
            var names = players.SelectMany(p => p.Keys.Cast<string>()).ToList();
            var sizes = players.Select(p => p.Count).ToList();
            var ratings = await Task.Run(() => names.Select(n =>
                (playlist is not null ? store.RatingsOf(n).FirstOrDefault(r => r.Playlist == playlist)?.Rating : null) ?? GlickoRating.Start.Rating).ToList()).ConfigureAwait(false);
            var split = TeamBalancer.Split(ratings, sizes, Random.Shared);
            for (var t = 0; t < players.Count; t++)
            {
                players[t].Clear();
                foreach (var i in split[t]) players[t].Add(names[i], null);
            }
            var avgs = split.Select(t => t.Length == 0 ? 0 : t.Average(i => ratings[i])).ToArray();
            Log(LogLevel.Info, $"Balanced a {playlist ?? $"type {gameType}"} match: "
                + string.Join(" vs ", split.Select((t, k) => $"{string.Join("+", t.Select(i => names[i]))} ({avgs[k]:0})")));
            if (split.Length == 2) _mainloop.QueueMainWorkItem(_ => TellTeams(split, names, avgs), 0);
            return true;
        }
        catch (Exception ex)
        {
            Log(LogLevel.Warn, $"Couldn't balance a match ({ex.Message}); the matchmaker picks the teams.");
            return false;
        }
    }

    private void TellTeams(int[][] split, List<string> names, double[] avgs)
    {
        for (var t = 0; t < 2; t++)
        {
            var chance = TeamBalancer.WinChance(avgs[t], avgs[1 - t]);
            foreach (var i in split[t])
                if (_playerData.FindPlayer(names[i]) is { } p)
                    _chat.SendMessage(p, $"Teams balanced by rating: your team {avgs[t]:0}, theirs {avgs[1 - t]:0} ({chance:P0} to win).");
        }
    }

    private void Log(LogLevel level, string message) => _logManager.LogM(level, LogName, message);

    /// <summary>Implements SS.Matchmaking's ITeamVersusStatsBehavior: balancing here, the rest on to TeamVersusStats.</summary>
    public class BehaviorProxy : DispatchProxy
    {
        internal TeamBalance? Owner;

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method is null || Owner is not { } o) return null;
            if (method.Name == "BalanceTeamsAsync")
                return o.BalanceAsync(args![0], ((IEnumerable)args[1]!).Cast<object>().ToList());
            try { return method.Invoke(o._inner, args); }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }
    }
}
