// Day / Night, set before the page paints: every page loads this in <head>, not deferred, so there is no flash.
// Night unless the pilot picked Day with the header's sun/moon button (header.js remembers it). The <html> tags also
// say data-theme="night", so a page whose script is slow still starts dark.
// One file for the site (/theme.js) and the plugin's pages (Dare.Arenas embeds it: /arena/theme.js, /account/theme.js).
try { document.documentElement.dataset.theme = localStorage.getItem("foundation.theme") === "day" ? "day" : "night"; }
catch { document.documentElement.dataset.theme = "night"; }
