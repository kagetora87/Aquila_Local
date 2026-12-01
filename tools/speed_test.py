"""Speed test: does speculative decoding make a companion's replies come faster on this laptop?

usage: python speed_test.py <Data folder> <persona id> <out folder> [moments=3]

Needs Aquila closed. Starts the app's own engine (same launch settings, laptop only) once per option, has her answer
the same few real moments from her chats with the app's own reply settings, and records how fast she writes
(tokens per second, from the engine's own timings) and how much graphics memory each option takes.
Options: none (today), three "copy-ahead" options that guess the next words from text already in the chat (no extra
memory), "draft-mtp" (the model's own built-in guesser, if it has one), and a small draft model if one of the same
family is found in the models folder. Prints numbers only, never chat text; writes speed.json.
"""
import json, os, random, re, sqlite3, subprocess, sys, time, socket, urllib.request, glob, shlex

data, persona_id, out = sys.argv[1:4]
MOMENTS = int(sys.argv[4]) if len(sys.argv) > 4 else 3
os.makedirs(out, exist_ok=True)
random.seed(11)
settings = json.load(open(os.path.join(data, "settings.json"), encoding="utf-8-sig"))
inf = settings.get("Inference") or {}
ctx = int(settings.get("Context", 65536))
pdir = os.path.join(data, "personas", persona_id)
persona = json.load(open(os.path.join(pdir, "persona.json"), encoding="utf-8-sig"))
con = sqlite3.connect("file:" + os.path.join(pdir, "memory.db") + "?mode=ro", uri=True)
mem = con.execute("""SELECT layer, text FROM memory_entries m WHERE persona_id=? AND text<>''
                     AND NOT EXISTS (SELECT 1 FROM memory_entries n WHERE n.supersedes=m.id) ORDER BY at, id""", (persona_id,)).fetchall()
system = persona.get("personalitySheet", "") + "\n\n[Your long-term memory]\n" + "".join("- " + t.strip() + "\n" for _, t in mem)[:27000]

chats = []
for f in glob.glob(os.path.join(data, "chats", "*.json")):
    try:
        c = json.load(open(f, encoding="utf-8-sig"))
    except Exception:
        continue
    if c.get("PersonaId") == persona_id:
        turns = [t for t in c.get("Turns", []) if t.get("Answer") and not t.get("ByGuest") and t.get("Status", "complete") == "complete" and not t.get("Unprompted")]
        if len(turns) >= 25:
            chats.append(turns)
cands = [(ci, k) for ci, turns in enumerate(chats) for k in range(20, len(turns)) if len(turns[k].get("User", "")) > 15]
points = sorted(random.sample(cands[len(cands) // 3:], min(MOMENTS, len(cands))))

def mood(t):
    a = t.get("Answer", "")
    if t.get("Mood"):
        a += '\n<mood strength="%d" why="%s">%s</mood>' % (round(t.get("MoodStrength", 0)), t.get("MoodWhy", "").replace('"', "'"), t["Mood"])
    return a

prompts = []
for ci, k in points:
    turns = chats[ci]
    msgs = [{"role": "system", "content": system}]
    for t in turns[max(0, k - 60):k]:
        msgs += [{"role": "user", "content": t.get("User", "")}, {"role": "assistant", "content": mood(t)}]
    cur = turns[k]
    msgs.append({"role": "user", "content": (cur.get("InnerState", "") + "\n\n" if cur.get("InnerState") else "") + cur.get("User", "")})
    prompts.append(msgs)

# The app's companion reply settings ("light", as measured best on 2026-11-30).
sampler = {"temperature": inf.get("CreativeTemperature", 0.95), "top_p": inf.get("TopP", 1.0), "top_k": 0, "min_p": inf.get("MinP", 0.06),
           "repeat_penalty": 1.0, "dry_multiplier": 1.0, "dry_base": 1.75, "dry_allowed_length": 3, "dry_penalty_last_n": max(4096, ctx),
           "dry_sequence_breakers": ["\n", ":", "\"", "*", "<", ">", "/", ".", ",", "!", "?", "…"], "presence_penalty": 0.2}

log = ""
for p in (os.path.join(data, "logs", "engine.log.previous"), os.path.join(data, "logs", "engine.log")):
    if os.path.exists(p):
        log += open(p, encoding="utf-8", errors="replace").read()
launch = [l for l in log.splitlines() if "[aquila] launch: " in l][-1]
args = shlex.split(launch.split("[aquila] launch: ", 1)[1].replace("\\", "/"), posix=True)
exe, rest, i = args[0], [], 1
drop = {"--port", "--alias", "--rpc", "--mmproj", "--mmproj-device", "--image-max-tokens", "--slot-save-path", "--host"}
while i < len(args):
    if args[i] in drop:
        i += 2
        continue
    rest.append(args[i]); i += 1
model = rest[rest.index("--model") + 1]

options = [("none", []),
           ("ngram-simple", ["--spec-type", "ngram-simple"]),
           ("ngram-simple-short", ["--spec-type", "ngram-simple", "--spec-ngram-simple-size-n", "4", "--spec-ngram-simple-size-m", "16"]),
           ("ngram-mod", ["--spec-type", "ngram-mod"]),
           ("draft-mtp", ["--spec-type", "draft-mtp"])]
family = "gemma" if "gemma" in os.path.basename(model).lower() else os.path.basename(model).split("-")[0].lower()
drafts = [g for g in glob.glob(os.path.join(os.path.dirname(model), "**", "*.gguf"), recursive=True)
          if family in os.path.basename(g).lower() and "mmproj" not in g.lower() and os.path.getsize(g) < 5 * 1024 ** 3 and os.path.abspath(g) != os.path.abspath(model)]
if drafts:
    d = min(drafts, key=os.path.getsize)
    print("draft model found:", os.path.basename(d), round(os.path.getsize(d) / 1024 ** 3, 1), "GB")
    options.append(("draft-small", ["--spec-type", "draft-simple", "--model-draft", d, "--spec-draft-n-max", "8", "-ctkd", "q8_0", "-ctvd", "q8_0"]))
else:
    print("no small draft model of the same family in the models folder; skipping that option")

def vram():
    try:
        o = subprocess.run(["nvidia-smi", "--query-gpu=memory.used", "--format=csv,noheader,nounits"], capture_output=True, text=True, timeout=20).stdout
        return int(o.split()[0])
    except Exception:
        return None

results = {}
for name, extra in options:
    s = socket.socket(); s.bind(("127.0.0.1", 0)); port = s.getsockname()[1]; s.close()
    elog = open(os.path.join(out, "engine-" + name + ".log"), "w", encoding="utf-8")
    env = dict(os.environ); env.pop("LLAMA_API_KEY", None)
    proc = subprocess.Popen([exe] + rest + extra + ["--host", "127.0.0.1", "--port", str(port)], stdout=elog, stderr=subprocess.STDOUT, cwd=os.path.dirname(exe), env=env)
    url = "http://127.0.0.1:%d" % port
    def call(path, body=None, timeout=900):
        req = urllib.request.Request(url + path, data=None if body is None else json.dumps(body).encode(), headers={"Content-Type": "application/json"})
        with urllib.request.urlopen(req, timeout=timeout) as r:
            return json.loads(r.read())
    row = {"runs": []}
    try:
        ok = False
        for _ in range(600):
            if proc.poll() is not None:
                break
            try:
                if call("/health", timeout=5).get("status") == "ok":
                    ok = True
                    break
            except Exception:
                pass
            time.sleep(1)
        if not ok:
            row["error"] = "engine did not start with this option (see engine-%s.log)" % name
            print(name, row["error"])
            results[name] = row
            continue
        row["vram_mb"] = vram()
        for n, msgs in enumerate(prompts):
            body = dict(sampler, messages=msgs, max_tokens=min(int(settings.get("MaxTokens", 8000)), ctx // 2), cache_prompt=True, seed=500 + n,
                        chat_template_kwargs={"enable_thinking": bool(settings.get("Thinking", True))})
            call("/v1/chat/completions", dict(body, max_tokens=1))   # read the chat in first, so only writing is timed
            r = call("/v1/chat/completions", body)
            t = r.get("timings", {})
            run = {"tokens": t.get("predicted_n"), "tok_s": round(t.get("predicted_per_second", 0), 1),
                   "drafted": t.get("draft_n"), "accepted": t.get("draft_n_accepted")}
            row["runs"].append(run)
            print(name, "moment", n + 1, json.dumps(run))
        row["tok_s"] = round(sum(r["tok_s"] for r in row["runs"]) / len(row["runs"]), 1)
        results[name] = row
    finally:
        proc.terminate()
        try:
            proc.wait(30)
        except Exception:
            proc.kill()
        time.sleep(3)
    json.dump(results, open(os.path.join(out, "speed.json"), "w"), indent=1)

base = results.get("none", {}).get("tok_s") or 0
print("SUMMARY")
for name, row in results.items():
    if "error" in row:
        print(" ", name, "-", row["error"])
    else:
        print(" ", name, row["tok_s"], "tokens/s", ("(%+.0f%% vs today)" % (100 * (row["tok_s"] / base - 1))) if base else "", "graphics memory", row.get("vram_mb"), "MB")
