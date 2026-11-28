"""Pick one voice-2 take per phrase, heard through the radio filter, at http://127.0.0.1:8766/.

    .venv/bin/python audition2.py              serve the page; Save writes picks2.json
    .venv/bin/python audition2.py --promote    copy the picked takes into voice2/ (then export.py)

"redo" marks a line for eleven.py to make again.
"""
import argparse
import html
import json
import shutil
import subprocess
from http.server import HTTPServer, SimpleHTTPRequestHandler

from eleven import TAKES2
from voicetool import HERE, RADIO, VOICE2, ffmpeg, load_phrases

PICKS2 = HERE / "picks2.json"


def radio(mp3):
    """The take with the radio filter (cached beside it)."""
    wav = mp3.with_suffix(".wav")
    if not wav.exists():
        ffmpeg(mp3, wav, RADIO, "-ar", "22050")
    return wav


def page() -> str:
    picks = json.loads(PICKS2.read_text()) if PICKS2.exists() else {}
    rows = []
    for p in load_phrases()["phrases"]:
        c = p["code"]
        takes = sorted(TAKES2.glob(f"{c}_*.mp3"), key=lambda f: int(f.stem.split("_")[1]))
        cells = "".join(
            f'<label><input type="radio" name="{c}" value="{n}"{" checked" if picks.get(c) == n else ""}>{n}'
            f'<audio controls preload="none" src="/takes2/{radio(f).name}"></audio></label>'
            for f in takes for n in [int(f.stem.split("_")[1])])
        rows.append(f'<section><h2>{html.escape(p["text"])} <small>{c}</small></h2>'
                    f'<label><input type="radio" name="{c}" value="-1"{" checked" if picks.get(c) == -1 else ""}>redo</label>'
                    f'{cells or "<em>no takes: eleven.py --only " + c + "</em>"}</section>')
    return f"""<!doctype html><meta charset="utf-8"><title>Voice 2 picks</title>
<style>body{{font:14px system-ui;background:#111;color:#eee;margin:20px 20px 80px}}
h2{{font-size:16px;margin:14px 0 4px;width:100%}}small{{color:#888;font-weight:400}}
section{{display:flex;flex-wrap:wrap;gap:14px;align-items:center}}label{{display:flex;gap:6px;align-items:center}}
audio{{height:28px;width:220px}}#bar{{position:fixed;bottom:0;left:0;right:0;background:#222;padding:10px 20px}}</style>
<h1>Voice 2 &mdash; one take per phrase (radio)</h1>{''.join(rows)}
<div id="bar"><button id="save">Save picks</button> <span id="msg"></span></div>
<script>
document.getElementById('save').onclick = async () => {{
  const picks = {{}};
  document.querySelectorAll('input[type=radio]:checked').forEach(r => picks[r.name] = +r.value);
  const res = await fetch('/picks', {{method: 'POST', body: JSON.stringify(picks)}});
  document.getElementById('msg').textContent = res.ok ? 'Saved ' + Object.keys(picks).length + ' picks.' : 'Save failed';
}};
</script>"""


class Handler(SimpleHTTPRequestHandler):
    def __init__(self, *a, **kw):
        super().__init__(*a, directory=str(HERE), **kw)

    def do_GET(self):
        if self.path != "/":
            return super().do_GET()
        body = page().encode()
        self.send_response(200)
        self.send_header("Content-Type", "text/html; charset=utf-8")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def do_POST(self):
        if self.path != "/picks":
            return self.send_error(404)
        codes = {p["code"] for p in load_phrases()["phrases"]}
        picks = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        PICKS2.write_text(json.dumps({c: int(n) for c, n in sorted(picks.items()) if c in codes}, indent=1) + "\n")
        self.send_response(204)
        self.end_headers()


def promote() -> None:
    picks = json.loads(PICKS2.read_text())
    VOICE2.mkdir(exist_ok=True)
    done = [c for c, n in picks.items() if n >= 0 and (TAKES2 / f"{c}_{n}.mp3").exists()]
    for c in done:
        shutil.copy(TAKES2 / f"{c}_{picks[c]}.mp3", VOICE2 / f"{c}.mp3")
    print(f"promoted {len(done)} takes into {VOICE2}")


if __name__ == "__main__":
    ap = argparse.ArgumentParser()
    ap.add_argument("--promote", action="store_true")
    if ap.parse_args().promote:
        promote()
    else:
        HTTPServer(("127.0.0.1", 8766), Handler).serve_forever()
