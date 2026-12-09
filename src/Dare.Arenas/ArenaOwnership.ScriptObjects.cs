using Dare.Arenas.Core.Scripting;
using SS.Core;
using SS.Core.ComponentInterfaces;
using SS.Packets.Game;

namespace Dare.Arenas;

// ---------------------------------------------------------------------------------------------
// Scripts moving the arena's map objects (move_object) and warping pilots (warp): the plugin
// side. Glides (ObjectGlides) are stepped here every 100 ms on the main loop and sent to the
// arena, so players who come in later see objects where they are now.
// ---------------------------------------------------------------------------------------------
public sealed partial class ArenaOwnership
{
    private readonly Dictionary<Arena, ObjectGlides> _scriptGlides = new();
    private ILvzObjects? _scriptLvz;
    private bool _scriptLvzWarned;

    private void StartScriptObjects() => _mainloopTimer.SetTimer(TickScriptObjects, ObjectGlides.StepMs, ObjectGlides.StepMs, null);

    private void StopScriptObjects()
    {
        _mainloopTimer.ClearTimer(TickScriptObjects, null);
        _scriptGlides.Clear();
        if (_scriptLvz is not null) _broker.ReleaseInterface(ref _scriptLvz);
    }

    /// <summary>The arena's script stopped: its glides stop where they are.</summary>
    private void ForgetScriptObjects(Arena arena) => _scriptGlides.Remove(arena);

    private ILvzObjects? ScriptLvz()
    {
        if (_scriptLvz is null) _scriptLvz = _broker.GetInterface<ILvzObjects>();
        if (_scriptLvz is null && !_scriptLvzWarned)
        {
            _scriptLvzWarned = true;
            Log(LogLevel.Warn, "Script: the LvzObjects module is not loaded; move_object() does nothing.");
        }
        return _scriptLvz;
    }

    private void ScriptMoveObject(Arena arena, short id, int x, int y, double seconds)
    {
        if (ScriptLvz() is not { } lvz) return;
        if (!_scriptGlides.TryGetValue(arena, out var glides)) _scriptGlides[arena] = glides = new ObjectGlides();
        (int, int)? from = lvz.TryGetCurrentInfo(arena, id, out _, out var data) && data.IsMapObject ? (data.MapX, data.MapY) : null;
        if (glides.Move(id, x, y, seconds, DateTime.UtcNow, from) is { } now)
            lvz.SetPosition(arena, id, (short)now.X, (short)now.Y, ScreenOffset.Normal, ScreenOffset.Normal);
    }

    private bool TickScriptObjects()
    {
        if (_scriptGlides.Count == 0 || _scriptLvz is not { } lvz) return true;
        var now = DateTime.UtcNow;
        foreach (var (arena, glides) in _scriptGlides)
            foreach (var (id, x, y) in glides.Due(now))
                lvz.SetPosition(arena, id, (short)x, (short)y, ScreenOffset.Normal, ScreenOffset.Normal);
        return true;
    }

    /// <summary>warp(): pixels to the game's tiles, kept on the map.</summary>
    private void ScriptWarp(Player p, int x, int y) =>
        _game.WarpTo(p, (short)Math.Clamp(x / 16, 0, 1023), (short)Math.Clamp(y / 16, 0, 1023));
}
