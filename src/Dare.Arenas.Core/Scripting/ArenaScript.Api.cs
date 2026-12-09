using MoonSharp.Interpreter;

namespace Dare.Arenas.Core.Scripting;

/// <summary>The actions and reads a script can call. Each one checks its arguments, applies the per-arena limits, then asks the host.</summary>
public sealed partial class ArenaScript
{
    /// <summary>Calls the host. A host exception is logged and swallowed: it must not escape into the main loop or damage the script's state.</summary>
    private void Host(string what, Action call)
    {
        try { call(); }
        catch (Exception e) when (e is not ScriptBudgetException) { AddLog($"{what} failed ({e.GetType().Name})"); }
    }

    /// <summary>A HUD call: while the script's top level is loading it waits (PendingHud) and is drawn only if the load succeeds.</summary>
    private void Hud(State st, string what, Action call)
    {
        if (st.PendingHud is { } pending) pending.Add((what, call));
        else Host(what, call);
    }

    private T Host<T>(string what, Func<T> call, T fallback)
    {
        try { return call(); }
        catch (Exception e) when (e is not ScriptBudgetException)
        {
            AddLog($"{what} failed ({e.GetType().Name})");
            return fallback;
        }
    }

    private bool Allow(PerSecond w, int max, string dropped)
    {
        if (w.Take(Second(_clock()), max)) return true;
        if (w.FirstRefusal()) AddLog(dropped);
        return false;
    }

    /// <summary>At most 10 (3 in a public arena) announces, messages and banners a second per arena (all its scripts together); the rest are dropped with one log line a second.</summary>
    private bool AllowMessage() => Allow(_shared.Messages, Limits.MessagesPerSecond,
        $"too many messages: only {Limits.MessagesPerSecond} a second are sent in this arena, the rest are dropped");

    /// <summary>
    /// At most 20 HUD updates (text lines, timer start/stop/restart) a second per arena (all its scripts together): each one goes to
    /// every pilot. The rest are not drawn; a script timer still runs and still raises timer.ended.
    /// </summary>
    private bool AllowHud() => Allow(_shared.Hud, ScriptApi.MaxHudPerSecond,
        $"too many HUD updates: only {ScriptApi.MaxHudPerSecond} a second are drawn in this arena, the rest are dropped (timers still run)");

    /// <summary>pay(): at most 10 calls a second and 100,000 (25,000 in a public arena) points in any minute per arena, all its scripts together; a payment over either is refused with a log line.</summary>
    private bool AllowPay(int points)
    {
        if (!Allow(_shared.Pays, ScriptApi.MaxPayPerSecond, $"too many pay() calls: only {ScriptApi.MaxPayPerSecond} a second are paid in this arena, the rest are dropped"))
            return false;
        var now = _clock();
        if (_shared.TakePay(now, points)) return true;
        if (_payRefusedLogged != Second(now))
        {
            _payRefusedLogged = Second(now);
            AddLog($"pay of {points} refused: at most {Limits.PayPerMinute} points a minute in this arena");
        }
        return false;
    }

    private long _payRefusedLogged = long.MinValue;

    // ---- argument checks (errors are Lua errors, so the script's pcall can catch them) ----

    private static string Text(CallbackArguments a, int i, string fn, int max)
    {
        var v = a[i];
        if (v.Type is not (DataType.String or DataType.Number))
            throw new ScriptRuntimeException($"{fn}: expects text for argument {i + 1}");
        var text = v.CastToString() ?? "";
        return text.Length > max ? text[..max] : text;
    }

    private static string OptText(CallbackArguments a, int i, string fn, int max) => i < a.Count && !a[i].IsNil() ? Text(a, i, fn, max) : "";

    private static long Whole(CallbackArguments a, int i, string fn, string what, long min, long max)
    {
        var v = a[i];
        if (v.Type != DataType.Number || double.IsNaN(v.Number))
            throw new ScriptRuntimeException($"{fn}: {what} must be a number");
        var n = Math.Truncate(v.Number);
        if (n < min || n > max) throw new ScriptRuntimeException($"{fn}: {what} must be from {min} to {max}");
        return (long)n;
    }

    private static short Team(CallbackArguments a, int i, string fn) => (short)Whole(a, i, fn, "team", 0, ScriptApi.MaxTeam);

    /// <summary>The id of a pilot view (or any table with an id).</summary>
    private static int? PilotId(DynValue v)
    {
        if (v.Type != DataType.Table) return null;
        var id = v.Table.Get("id");
        if (id.IsNil() && v.Table.MetaTable?.Get("__index") is { Type: DataType.Table } index) id = index.Table.Get("id");
        return id.Type == DataType.Number && id.Number is >= int.MinValue and <= int.MaxValue ? (int)id.Number : null;
    }

    private static int PilotArg(CallbackArguments a, int i, string fn) =>
        PilotId(a[i]) ?? throw new ScriptRuntimeException($"{fn}: argument {i + 1} should be a pilot (a table with an id)");

    /// <summary>True when the pilot is still in the arena. A pilot who left is not an error: the action does nothing.</summary>
    private bool Here(int pilotId) => Host("Pilot", () => _host.Pilot(pilotId) != null, false);

    private static DynValue Fn(Func<CallbackArguments, DynValue> body) => DynValue.NewCallback((_, a) => body(a));

    /// <summary>An action: does nothing once its script was replaced or unloaded (the host may do that in the middle of a handler).</summary>
    private static DynValue Act(State st, Action<CallbackArguments> body) =>
        DynValue.NewCallback((_, a) => { if (!st.Dead) body(a); return DynValue.Nil; });

    private void InstallApi(State st)
    {
        var g = st.Script.Globals;

        g["announce"] = Act(st, a =>
        {
            var text = Text(a, 0, "announce", ScriptApi.MaxMessage);
            if (AllowMessage()) Host("Announce", () => _host.Announce(text));
        });

        g["message"] = Act(st, a =>
        {
            if (a.Count >= 2 && a[0].Type == DataType.Table)
            {
                var id = PilotArg(a, 0, "message");
                var text = Text(a, 1, "message", ScriptApi.MaxMessage);
                if (Here(id) && AllowMessage()) Host("MessageTo", () => _host.MessageTo(id, text));
            }
            else if (a.Count >= 2 && a[0].Type == DataType.Number)
            {
                var team = Team(a, 0, "message");
                var text = Text(a, 1, "message", ScriptApi.MaxMessage);
                if (AllowMessage()) Host("MessageTeam", () => _host.MessageTeam(team, text));
            }
            else if (a.Count >= 1)
            {
                var text = Text(a, 0, "message", ScriptApi.MaxMessage);
                if (AllowMessage()) Host("Message", () => _host.Message(text));
            }
            else throw new ScriptRuntimeException("message: expects text, like message(\"hello\"), message(pilot, \"hi\") or message(team, \"hi\")");
        });

        g["banner"] = Act(st, a =>
        {
            int? pilot = null;
            var at = 0;
            if (a.Count >= 1 && a[0].Type == DataType.Table) { pilot = PilotArg(a, 0, "banner"); at = 1; }
            if (a.Count <= at) throw new ScriptRuntimeException("banner: expects text, like banner(\"hello\")");
            var text = Text(a, at, "banner", ScriptApi.MaxShort);
            var colour = ScriptApi.DefaultBannerColour;
            if (a.Count > at + 1 && !a[at + 1].IsNil()) colour = (uint)Whole(a, at + 1, "banner", "colour", 0, uint.MaxValue);
            if (pilot is { } id && !Here(id)) return;
            if (AllowMessage()) Host("Banner", () => _host.Banner(pilot, text, colour));
        });

        g["text"] = Act(st, a =>
        {
            if (a.Count < 1 || a[0].Type != DataType.String) throw new ScriptRuntimeException("text: expects a name and a line, like text(\"jackpot\", \"Jackpot 50\")");
            var name = HudName(a[0].String, "text");
            var clear = a.Count < 2 || a[1].IsNil();
            var line = clear ? null : Text(a, 1, "text", ScriptApi.MaxShort);
            int? pilot = a.Count > 2 && !a[2].IsNil() ? PilotArg(a, 2, "text") : null;
            if (clear && !st.HudIds.ContainsKey("t:" + name)) return; // nothing was ever shown under this name
            if (pilot is { } p && !Here(p)) return;
            var id = HudId(st, "t:" + name);
            if (AllowHud()) Hud(st, "Text", () => _host.Text(id, line, pilot));
        });

        g["timer"] = Fn(a =>
        {
            if (a.Count < 1 || a[0].Type != DataType.String) throw new ScriptRuntimeException("timer: expects a name, like timer(\"bonus\"):start(30)");
            var name = HudName(a[0].String, "timer");
            var t = new Table(st.Script);
            t["start"] = Fn(b => { if (!st.Dead) StartTimer(st, name, b); return DynValue.Nil; });
            t["stop"] = Fn(b =>
            {
                if (!st.Dead && st.HudTimers.TryGetValue(name, out var ht) && ht.Running)
                {
                    ht.Running = false;
                    if (AllowHud()) Hud(st, "TimerClear", () => _host.TimerClear(ht.Id));
                }
                return DynValue.Nil;
            });
            t["restart"] = Fn(b =>
            {
                if (st.Dead) return DynValue.Nil;
                if (!st.HudTimers.TryGetValue(name, out var ht)) throw new ScriptRuntimeException($"restart: timer \"{name}\" was never started");
                ShowTimer(st, ht, ht.Seconds, ht.Label);
                return DynValue.Nil;
            });
            return DynValue.NewTable(t);
        });

        g["score"] = Act(st, a =>
        {
            var team = Team(a, 0, "score");
            var n = (int)Whole(a, 1, "score", "points", -ScriptApi.MaxScore, ScriptApi.MaxScore);
            var why = OptText(a, 2, "score", ScriptApi.MaxMessage);
            Host("Score", () => _host.Score(team, n, why));
        });

        g["win"] = Act(st, a =>
        {
            short? team = a.Count > 0 && !a[0].IsNil() ? Team(a, 0, "win") : null;
            if (a.Count < 2) throw new ScriptRuntimeException("win: expects a team (or nil) and text, like win(1, \"Blue wins!\")");
            var text = Text(a, 1, "win", ScriptApi.MaxMessage);
            Host("Win", () => _host.Win(team, text));
        });

        g["end_round"] = Act(st, _ => Host("EndRound", () => _host.EndRound()));

        g["pay"] = Act(st, a =>
        {
            if (a.Count < 2) throw new ScriptRuntimeException("pay: expects a team or pilot and points, like pay(1, 50)");
            if (a[0].Type == DataType.Table)
            {
                var id = PilotArg(a, 0, "pay");
                var points = (int)Whole(a, 1, "pay", "points", 1, ScriptApi.MaxPay);
                if (Here(id) && AllowPay(points)) Host("PayPilot", () => _host.PayPilot(id, points));
            }
            else
            {
                var team = Team(a, 0, "pay");
                var points = (int)Whole(a, 1, "pay", "points", 1, ScriptApi.MaxPay);
                if (AllowPay(points)) Host("PayTeam", () => _host.PayTeam(team, points));
            }
        });

        g["players"] = Fn(_ => ToLua(st, Host<IReadOnlyList<ScriptPilot>?>("Players", () => _host.Players(), null) ?? []));

        g["pilot_named"] = Fn(a =>
        {
            if (a.Count < 1 || a[0].Type != DataType.String) throw new ScriptRuntimeException("pilot_named: expects a name, like pilot_named(\"Ann\")");
            var name = a[0].String;
            var found = (Host<IReadOnlyList<ScriptPilot>?>("Players", () => _host.Players(), null) ?? (IReadOnlyList<ScriptPilot>)[])
                .FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            return found == null ? DynValue.Nil : Pilot(st, found);
        });

        g["team_score"] = Fn(a =>
        {
            var team = Team(a, 0, "team_score");
            return DynValue.NewNumber(Host("TeamScore", () => _host.TeamScore(team), 0));
        });

        g["points"] = Fn(a =>
        {
            if (a.Count < 1 || a[0].Type != DataType.String) throw new ScriptRuntimeException("points: expects a label name, like points(\"route\")");
            var name = a[0].String;
            var found = Host<IReadOnlyList<ScriptPoint>?>("Points", () => _host.Points(name), null) ?? [];
            return List(st.Script, found.Select(p =>
            {
                var t = new Table(st.Script) { ["x"] = p.X, ["y"] = p.Y };
                if (p.Index is { } i) t["index"] = i;
                if (p.Team is { } team) t["team"] = (int)team;
                return ReadOnly(st.Script, t);
            }));
        });

        g["move_object"] = Act(st, a =>
        {
            if (a.Count < 3) throw new ScriptRuntimeException("move_object: expects an object id and a position, like move_object(100, 8192, 8192)");
            var id = (short)Whole(a, 0, "move_object", "the object id", 0, short.MaxValue);
            var x = (int)Whole(a, 1, "move_object", "x", 0, ScriptApi.MapPixels - 1);
            var y = (int)Whole(a, 2, "move_object", "y", 0, ScriptApi.MapPixels - 1);
            var seconds = 0.0;
            if (a.Count > 3 && !a[3].IsNil())
            {
                if (a[3].Type != DataType.Number || double.IsNaN(a[3].Number) || a[3].Number < 0 || a[3].Number > ScriptApi.MaxGlideSeconds)
                    throw new ScriptRuntimeException($"move_object: seconds must be from 0 to {ScriptApi.MaxGlideSeconds}");
                seconds = a[3].Number;
            }
            if (Allow(_shared.Moves, ScriptApi.MaxMovesPerSecond,
                    $"too many move_object() calls: only {ScriptApi.MaxMovesPerSecond} a second in this arena, the rest are dropped"))
                Host("MoveObject", () => _host.MoveObject(id, x, y, seconds));
        });

        g["warp"] = Act(st, a =>
        {
            if (a.Count < 3) throw new ScriptRuntimeException("warp: expects a pilot and a position, like warp(p, 8192, 8192)");
            var pilot = PilotArg(a, 0, "warp");
            var x = (int)Whole(a, 1, "warp", "x", 0, ScriptApi.MapPixels - 1);
            var y = (int)Whole(a, 2, "warp", "y", 0, ScriptApi.MapPixels - 1);
            if (Here(pilot) && Allow(_shared.Warps, ScriptApi.MaxWarpsPerSecond,
                    $"too many warps: only {ScriptApi.MaxWarpsPerSecond} a second in this arena, the rest are dropped"))
                Host("Warp", () => _host.Warp(pilot, x, y));
        });

        g["labels"] = Fn(_ =>
            List(st.Script, (Host<IReadOnlyList<string>?>("Labels", () => _host.Labels(), null) ?? []).Select(l => DynValue.NewString(l))));

        g["setting"] = Fn(a =>
        {
            if (a.Count < 2 || a[0].Type != DataType.String || a[1].Type != DataType.String)
                throw new ScriptRuntimeException("setting: expects a section and a key, like setting(\"GameMode\", \"Lives\")");
            var section = a[0].String;
            var key = a[1].String;
            var value = Host("Setting", () => _host.Setting(section, key), null);
            return value == null ? DynValue.Nil : DynValue.NewString(value);
        });
    }

    private static string HudName(string name, string fn)
    {
        if (name.Length is 0 or > ScriptApi.MaxHudName)
            throw new ScriptRuntimeException($"{fn}: the name must be 1 to {ScriptApi.MaxHudName} characters");
        return name;
    }

    /// <summary>
    /// The HUD id for a name: the lowest free id from 64 up, in order of first use; at most 64 names (texts and timers together).
    /// While loading over a running script, a name it used keeps its id, and a new name avoids the ids it used while any are free.
    /// </summary>
    private static byte HudId(State st, string key)
    {
        if (st.HudIds.TryGetValue(key, out var id)) return id;
        if (st.HudIds.Count >= ScriptApi.HudLast - ScriptApi.HudFirst + 1) throw new ScriptRuntimeException("too many HUD lines (at most 64 names for texts and timers)");
        var used = st.HudIds.Values.ToHashSet();
        var previous = st.PreviousHudIds;
        if (previous != null && previous.TryGetValue(key, out var prev) && !used.Contains(prev)) id = prev;
        else
        {
            var free = Enumerable.Range(ScriptApi.HudFirst, ScriptApi.HudLast - ScriptApi.HudFirst + 1).Select(i => (byte)i).Where(i => !used.Contains(i)).ToList();
            id = previous == null ? free[0] : free.FirstOrDefault(i => !previous.ContainsValue(i), free[0]);
        }
        st.HudIds[key] = id;
        return id;
    }

    private void StartTimer(State st, string name, CallbackArguments b)
    {
        // timer("x"):start(5) passes the timer table first; timer("x").start(5) does not.
        var at = b.Count > 0 && b[0].Type == DataType.Table ? 1 : 0;
        if (b.Count <= at) throw new ScriptRuntimeException("start: expects seconds, like timer(\"bonus\"):start(30)");
        var seconds = (int)Whole(b, at, "start", "seconds", ScriptApi.MinTimerSeconds, ScriptApi.MaxTimerSeconds);
        var label = b.Count > at + 1 && !b[at + 1].IsNil() ? Text(b, at + 1, "start", ScriptApi.MaxShort) : name;
        if (label.Length > ScriptApi.MaxShort) label = label[..ScriptApi.MaxShort];
        if (!st.HudTimers.TryGetValue(name, out var t)) st.HudTimers[name] = t = new HudTimer(name, HudId(st, "b:" + name));
        ShowTimer(st, t, seconds, label);
    }

    private void ShowTimer(State st, HudTimer t, int seconds, string label)
    {
        t.Seconds = seconds;
        t.Label = label;
        t.End = _clock().AddSeconds(seconds);
        t.Running = true;
        if (AllowHud()) Hud(st, "TimerShow", () => _host.TimerShow(t.Id, label, seconds));
    }
}
