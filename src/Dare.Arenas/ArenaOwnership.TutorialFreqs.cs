using System.Collections.Concurrent;
using System.Text;
using Dare.Arenas.Core;
using SS.Core;
using SS.Core.ComponentAdvisors;
using SS.Core.ComponentInterfaces;

namespace Dare.Arenas;

/// <summary>
/// A tutorial bot comes out of spectator mode straight onto its cast team. A hosted bot asks for a ship and lets the
/// zone set its freq; the freq manager would put it on the arena's first team (freq 0, the player's) and the zone would
/// move it a moment later, so for that moment the player saw the swarm as teammates. This advisor lets a tutorial bot
/// with a known team change only to that team: coming out of spectator mode, the freq manager's search for an entry
/// freq skips freq 0 and finds the bot's own (Team:MaxFrequency 2 in the training arena: freq 1).
/// </summary>
public sealed partial class ArenaOwnership : IFreqManagerEnforcerAdvisor
{
    /// <summary>Each tutorial bot's team, from the lineup last written (any thread reads it).</summary>
    private readonly ConcurrentDictionary<string, int> _tutorialBotTeams = new(StringComparer.OrdinalIgnoreCase);
    private AdvisorRegistrationToken<IFreqManagerEnforcerAdvisor>? _tutorialFreqToken;

    private void LoadTutorialFreqs(IComponentBroker broker) =>
        _tutorialFreqToken = broker.RegisterAdvisor<IFreqManagerEnforcerAdvisor>(this);

    private void UnloadTutorialFreqs(IComponentBroker broker)
    {
        if (_tutorialFreqToken is not null) broker.UnregisterAdvisor(ref _tutorialFreqToken);
        _tutorialBotTeams.Clear();
    }

    /// <summary>A tutorial host's lineup (fixed placements): its bots' teams, for <see cref="CanChangeToFreq"/>.</summary>
    private void NoteTutorialTeams(IEnumerable<BotPlacement> placements)
    {
        foreach (var p in placements) _tutorialBotTeams[p.Label] = p.Team;
    }

    // The assistant bot (Assistant/AssistantBot.cs) is never in a ship or on a team.
    ShipMask IFreqManagerEnforcerAdvisor.GetAllowableShips(Player player, ShipType ship, short freq, StringBuilder? errorMessage) =>
        IsAssistantPlayer(player) ? ShipMask.None : ShipMask.All;

    bool IFreqManagerEnforcerAdvisor.CanChangeToFreq(Player player, short newFreq, StringBuilder? errorMessage) =>
        IsAssistantPlayer(player) ? false :
        !IsBot(player) || player.Name is not { } name || player.Arena is not { } arena || !TutorialCast.IsTutorialArena(arena.Name) ||
        !_tutorialBotTeams.TryGetValue(name, out var team) || newFreq == team;
}
