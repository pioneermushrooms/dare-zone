using System.Net;
using Dare.Arenas.Core;

namespace Dare.Arenas;

public sealed partial class ArenaOwnership
{
    // POST /arena/api/tutorial/done: a person marks themselves done once; a few calls an hour is plenty.
    internal readonly RateLimiter TutorialDonePerPilot = new(10, TimeSpan.FromHours(1), Clock);
}

// ---------------------------------------------------------------------------------------------
// The offline browser tutorial's record: a signed-in pilot who finishes (or skips) it in the page
// is done, so the zone never sends them through its own tutorial. Guests keep this in the browser.
// ---------------------------------------------------------------------------------------------
internal sealed partial class WebServer
{
    /// <summary>
    /// <c>POST /arena/api/tutorial/done</c> (no body needed): signed in (cookie session), same-origin and the anti-CSRF
    /// header like every web write. Records outcome <c>offline</c> for the pilot's person unless they already have an
    /// outcome. 200 <c>{ok:true}</c>; 401 not signed in; 403 missing header or foreign origin; 429 too many.
    /// </summary>
    private Reply TutorialDone(HttpListenerRequest req)
    {
        if (Gate(req, write: true, out var player) is { } denied) return denied;
        if (!_m.TutorialDonePerPilot.TryTake("tutorial:done:" + player.ToLowerInvariant()))
            return JsonReply(429, new { ok = false, message = "Too many requests. Try again later." });
        _m.Accounts.MarkTutorialOffline(player);
        return JsonReply(200, new { ok = true });
    }
}
