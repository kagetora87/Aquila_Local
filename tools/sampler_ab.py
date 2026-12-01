"""Reply-settings test for repetition: does a different sampler make a companion repeat herself less, without breaking her writing?

usage: python sampler_ab.py <Data folder> <persona id> <out folder> [points=5] [samples=2]

Needs Aquila closed (it starts the app's own engine with the same launch settings, laptop only, then stops it).
For a few real moments late in her chats it rebuilds what she saw (recent chat word for word, her inner state for
that message, her personality and memories), and has her answer under each setting. Measured per reply:
  echo4    share of her 4-word phrases that she already used in her previous 20 replies (lower = fresher)
  opener   starts the same way (first 3 words) as one of her previous 20 replies
  pet      how many of her pet phrases (3 words she used in 3+ of those replies) show up
  broken   odd markup, made-up tags or missing full stops (the old failure of too strong a penalty)
  words    length
Writes results.json (numbers only) and blind.html (pairs to judge without knowing which is which) to the out folder,
and prints numbers only, never chat text.
"""
import json, os, random, re, sqlite3, subprocess, sys, time, socket, urllib.request, glob, shlex

data, persona_id, out = sys.argv[1:4]
POINTS = int(sys.argv[4]) if len(sys.argv) > 4 else 5
SAMPLES = int(sys.argv[5]) if len(sys.argv) > 5 else 2
os.makedirs(out, exist_ok=True)
random.seed(7)

settings = json.load(open(os.path.join(data, "settings.json"), encoding="utf-8-sig"))
inf = settings.get("Inference") or {}
ctx = int(settings.get("Context", 65536))

# ---- her persona, memories, chats
pdir = os.path.join(data, "personas", persona_id)
persona = json.load(open(os.path.join(pdir, "persona.json"), encoding="utf-8-sig"))
name = persona.get("name", persona_id)
level = (persona.get("repetition") or "light").lower()
con = sqlite3.connect("file:" + os.path.join(pdir, "memory.db") + "?mode=ro", uri=True)
mem = con.execute("""SELECT layer, text FROM memory_entries m WHERE persona_id=? AND text<>''
                     AND NOT EXISTS (SELECT 1 FROM memory_entries n WHERE n.supersedes=m.id) ORDER BY at, id""", (persona_id,)).fetchall()
memory_block = ""
for layer, title in (("facts", "Facts"), ("feelings", "Feelings"), ("hooks", "Hooks")):
    items = [t for l, t in mem if l == layer]
    if items:
        memory_block += title + ":\n" + "".join("- " + t.strip() + "\n" for t in items)
memory_block = memory_block[: 9000 * 3]
system = (persona.get("personalitySheet", "") + "\n\n[Your long-term memory]\n" + memory_block +
          "\nStay yourself. Write your reply the way you always do in this chat, ending with your <mood> tag.")

def mood(t):
    a = t.get("Answer", "")
    if t.get("Mood"):
        a += '\n<mood strength="%d" why="%s">%s</mood>' % (round(t.get("MoodStrength", 0)), t.get("MoodWhy", "").replace('"', "'"), t["Mood"])
    return a

chats = []
for f in glob.glob(os.path.join(data, "chats", "*.json")):
    try:
        c = json.load(open(f, encoding="utf-8-sig"))
    except Exception:
        continue
    if c.get("PersonaId") != persona_id:
        continue
    turns = [t for t in c.get("Turns", []) if t.get("Answer") and not t.get("ByGuest") and t.get("Status", "complete") == "complete" and not t.get("Unprompted")]
    if len(turns) >= 25:
        chats.append(turns)
if not chats:
    sys.exit("no chat with at least 25 replies")
# Test moments: spread over the later part of her longest chats.
cands = [(ci, k) for ci, turns in enumerate(chats) for k in range(20, len(turns)) if len(turns[k].get("User", "")) > 15]
cands = cands[len(cands) // 3:]
points = sorted(random.sample(cands, min(POINTS, len(cands))))
print("chats", len(chats), "moments", len(points), "memories", len(mem))

# ---- settings under test
base = {"temperature": inf.get("CreativeTemperature", 0.95), "top_p": inf.get("TopP", 1.0), "top_k": 0, "min_p": inf.get("MinP", 0.06),
        "repeat_penalty": 1.0, "dry_multiplier": max(inf.get("DryMultiplier", 0.8), 1.0 if level == "strong" else 0.6),
        "dry_base": 1.75, "dry_allowed_length": 3 if level == "strong" else 4, "dry_penalty_last_n": max(4096, ctx),
        "dry_sequence_breakers": ["\n", ":", "\"", "*", "<", ">", "/", ".", ",", "!", "?", "…"]}
if level == "strong":
    base["presence_penalty"] = 0.2
CONFIGS = {
    "now": dict(base),
    "xtc": dict(base, xtc_probability=0.5, xtc_threshold=0.1),
    "strong": dict(base, dry_multiplier=1.0, dry_allowed_length=3, presence_penalty=0.2),
    "xtc+strong": dict(base, dry_multiplier=1.0, dry_allowed_length=3, presence_penalty=0.2, xtc_probability=0.5, xtc_threshold=0.1),
}

# ---- engine: the app's own launch line, laptop only
log = ""
for p in (os.path.join(data, "logs", "engine.log.previous"), os.path.join(data, "logs", "engine.log")):
    if os.path.exists(p):
        log += open(p, encoding="utf-8", errors="replace").read()
launch = [l for l in log.splitlines() if "[aquila] launch: " in l]
if not launch:
    sys.exit("no engine launch line in the log")
args = shlex.split(launch[-1].split("[aquila] launch: ", 1)[1].replace("\\", "/"), posix=True)
exe = args[0]
drop = {"--port", "--alias", "--rpc", "--mmproj", "--mmproj-device", "--image-max-tokens", "--slot-save-path", "--host"}
rest, i = [], 1
while i < len(args):
    if args[i] in drop:
        i += 2
        continue
    rest.append(args[i]); i += 1
s = socket.socket(); s.bind(("127.0.0.1", 0)); port = s.getsockname()[1]; s.close()
cmd = [exe] + rest + ["--host", "127.0.0.1", "--port", str(port)]
if "--rpc" in args:
    print("note: the app last ran pooled with your other PCs; this test runs on the laptop alone")
engine_log = open(os.path.join(out, "engine.log"), "w", encoding="utf-8")
env = dict(os.environ); env.pop("LLAMA_API_KEY", None)
proc = subprocess.Popen(cmd, stdout=engine_log, stderr=subprocess.STDOUT, cwd=os.path.dirname(exe), env=env)
url = "http://127.0.0.1:%d" % port

def call(path, body=None, timeout=900):
    req = urllib.request.Request(url + path, data=None if body is None else json.dumps(body).encode(), headers={"Content-Type": "application/json"})
    with urllib.request.urlopen(req, timeout=timeout) as r:
        return json.loads(r.read())

try:
    for _ in range(600):
        try:
            if call("/health", timeout=5).get("status") == "ok":
                break
        except Exception:
            pass
        if proc.poll() is not None:
            sys.exit("engine stopped while loading (see engine.log)")
        time.sleep(1)
    else:
        sys.exit("engine did not load in 10 minutes")
    print("engine ready")

    # ---- metrics
    def words(t):
        t = re.sub(r"<mood[^>]*>.*?</mood>|<[^>]+>|\*", " ", t, flags=re.S)
        return re.findall(r"[a-z']+", t.lower())
    def grams(w, n):
        return [tuple(w[i:i + n]) for i in range(len(w) - n + 1)]
    def broken(t):
        tags = re.findall(r"</?([a-zA-Z_]+)", t)
        odd = sum(1 for g in tags if g.lower() not in ("mood", "action", "thought", "voice", "speak", "pause", "b", "i", "em"))
        body = re.sub(r"<[^>]+>", "", t).strip()
        paras = [p.strip() for p in body.split("\n") if len(p.strip()) > 40]
        unended = sum(1 for p in paras if p[-1] not in ".!?…\"'*)~")
        return odd + unended
    def measure(reply, prev):
        w = words(reply)
        pw = [words(p) for p in prev]
        seen4 = set(g for p in pw for g in grams(p, 4))
        g4 = grams(w, 4)
        counts = {}
        for p in pw:
            for g in set(grams(p, 3)):
                counts[g] = counts.get(g, 0) + 1
        pets = {g for g, n in counts.items() if n >= 3}
        return {"echo4": round(sum(g in seen4 for g in g4) / max(1, len(g4)), 3),
                "opener": int(len(w) >= 3 and any(p[:3] == w[:3] for p in pw if len(p) >= 3)),
                "pet": len(pets & set(grams(w, 3))), "broken": broken(reply), "words": len(w)}

    results, blind = [], []
    for n, (ci, k) in enumerate(points):
        turns = chats[ci]
        hist = turns[max(0, k - 40):k]
        msgs = [{"role": "system", "content": system}]
        for t in hist:
            msgs.append({"role": "user", "content": t.get("User", "")})
            msgs.append({"role": "assistant", "content": mood(t)})
        cur = turns[k]
        msgs.append({"role": "user", "content": (cur.get("InnerState", "") + "\n\n" if cur.get("InnerState") else "") + cur.get("User", "")})
        prev = [t.get("Answer", "") for t in turns[max(0, k - 20):k]]
        real = measure(cur.get("Answer", ""), prev)
        row = {"moment": n + 1, "real": real, "configs": {}}
        texts = {}
        for cname, sampler in CONFIGS.items():
            row["configs"][cname] = []
            for s in range(SAMPLES):
                body = dict(sampler, messages=msgs, max_tokens=min(int(settings.get("MaxTokens", 8000)), ctx // 2), cache_prompt=True,
                            seed=1000 * n + s, chat_template_kwargs={"enable_thinking": bool(settings.get("Thinking", True))})
                t0 = time.time()
                r = call("/v1/chat/completions", body)
                reply = r["choices"][0]["message"].get("content") or ""
                m = measure(reply, prev)
                m["seconds"] = round(time.time() - t0, 1)
                row["configs"][cname].append(m)
                texts.setdefault(cname, []).append(reply)
            print("moment", n + 1, cname, json.dumps(row["configs"][cname]))
        results.append(row)
        blind.append({"moment": n + 1, "user": cur.get("User", ""), "texts": texts})
        json.dump(results, open(os.path.join(out, "results.json"), "w"), indent=1)

    # ---- summary (numbers only)
    def avg(key, cname):
        v = [m[key] for r in results for m in r["configs"][cname]]
        return round(sum(v) / len(v), 3)
    summary = {c: {k: avg(k, c) for k in ("echo4", "opener", "pet", "broken", "words", "seconds")} for c in CONFIGS}
    summary["her real replies"] = {k: round(sum(r["real"][k] for r in results) / len(results), 3) for k in ("echo4", "opener", "pet", "broken", "words")}
    json.dump({"summary": summary, "moments": results}, open(os.path.join(out, "results.json"), "w"), indent=1)
    print("SUMMARY", json.dumps(summary, indent=1))

    # ---- blind sheet: for each moment, "now" against each other setting, sides shuffled; the key is kept separately
    import html
    key, cards = [], []
    for b in blind:
        for other in [c for c in CONFIGS if c != "now"]:
            pair = [("now", b["texts"]["now"][0]), (other, b["texts"][other][0])]
            random.shuffle(pair)
            qid = "q%d" % (len(key) + 1)
            key.append({"id": qid, "A": pair[0][0], "B": pair[1][0], "moment": b["moment"]})
            clean = lambda t: html.escape(re.sub(r"<mood[^>]*>.*?</mood>", "", t, flags=re.S).strip()).replace("\n", "<br>")
            cards.append(f"<section><h3>{len(key)}. You said</h3><p class=u>{html.escape(b['user'])}</p>"
                         f"<div class=row><div><h4>A</h4><p>{clean(pair[0][1])}</p></div><div><h4>B</h4><p>{clean(pair[1][1])}</p></div></div>"
                         f"<p>Which sounds more like {html.escape(name)} at her best? "
                         + "".join(f"<label><input type=radio name={qid} value={v}> {v}</label> " for v in ("A", "B", "Same")) + "</p></section>")
    json.dump(key, open(os.path.join(out, "blind-key.json"), "w"), indent=1)
    page = ("<!doctype html><meta charset=utf-8><title>Which reply?</title><style>body{font:15px/1.5 Segoe UI,sans-serif;max-width:1100px;margin:24px auto;padding:0 16px;background:#1b1d22;color:#e6e6e6}"
            ".row{display:grid;grid-template-columns:1fr 1fr;gap:16px}.row div{background:#262932;border-radius:10px;padding:12px}.u{color:#9fb4ff}section{margin-bottom:36px}"
            "button{font-size:16px;padding:10px 18px}</style><h1>Which reply?</h1><p>Each pair is two of " + html.escape(name) + "'s answers to the same message, made with different settings. "
            "Pick the one you'd rather get, or Same. When you're done, press Copy my picks and paste the result to Claude.</p>" + "".join(cards) +
            "<button onclick=\"var a=[];document.querySelectorAll('input:checked').forEach(function(i){a.push(i.name+'='+i.value)});navigator.clipboard.writeText(a.join(' '));this.textContent='Copied'\">Copy my picks</button>")
    open(os.path.join(out, "blind.html"), "w", encoding="utf-8").write(page)
    print("blind sheet", os.path.join(out, "blind.html"), "pairs", len(key))
finally:
    proc.terminate()
    try:
        proc.wait(30)
    except Exception:
        proc.kill()
