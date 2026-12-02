"""Compares the bundled MiniLM with bge-small-en-v1.5 on a companion's own memory (numbers only, no text printed).

usage: python embed_eval.py <memory.db> <minilm_dir> <bge_model.onnx> <vocab.txt>
Recall proxy: each of your messages should find her actual reply to it among all her replies (recall@1/@5, MRR).
Calibration: the bge similarity at the same percentile as each MiniLM threshold the app uses.
"""
import sqlite3, sys, unicodedata, random
import numpy as np
import onnxruntime as ort

db, minilm_dir, bge_path, vocab_path = sys.argv[1:5]
vocab = {w.rstrip("\n"): i for i, w in enumerate(open(vocab_path, encoding="utf-8"))}

def basic(text):
    text = unicodedata.normalize("NFD", text.lower())
    text = "".join(c for c in text if unicodedata.category(c) != "Mn")
    out, cur = [], ""
    for ch in text:
        cp = ord(ch)
        if ch.isspace():
            if cur: out.append(cur); cur = ""
        elif (33 <= cp <= 47) or (58 <= cp <= 64) or (91 <= cp <= 96) or (123 <= cp <= 126) or unicodedata.category(ch).startswith("P") or 0x4E00 <= cp <= 0x9FFF:
            if cur: out.append(cur); cur = ""
            out.append(ch)
        else:
            cur += ch
    if cur: out.append(cur)
    return out

def wordpiece(word):
    if len(word) > 100: return [vocab["[UNK]"]]
    ids, start = [], 0
    while start < len(word):
        end, found = len(word), None
        while start < end:
            piece = ("##" if start > 0 else "") + word[start:end]
            if piece in vocab: found = vocab[piece]; break
            end -= 1
        if found is None: return [vocab["[UNK]"]]
        ids.append(found); start = end
    return ids

def ids_of(text, max_len=256):
    ids = [i for w in basic(text) for i in wordpiece(w)][: max_len - 2]
    return [101] + ids + [102]

def session(path):
    o = ort.SessionOptions(); o.intra_op_num_threads = 4
    return ort.InferenceSession(path, o, providers=["CPUExecutionProvider"])

def embed(sess, texts, pool):
    names = [i.name for i in sess.get_inputs()]
    out = []
    for t in texts:
        ids = np.array([ids_of(t)], dtype=np.int64)
        feed = {"input_ids": ids, "attention_mask": np.ones_like(ids)}
        if "token_type_ids" in names: feed["token_type_ids"] = np.zeros_like(ids)
        h = sess.run(None, feed)[0][0]
        v = h[0] if pool == "cls" else h.mean(axis=0)
        out.append(v / (np.linalg.norm(v) + 1e-12))
    return np.array(out, dtype=np.float32)

con = sqlite3.connect(db)
rows = con.execute("SELECT user_text, reply_text FROM exchanges WHERE withdrawn=0 AND length(user_text)>10 AND length(reply_text)>10 ORDER BY id").fetchall()
rows = rows[-400:]
users = [u for u, _ in rows]
docs = ["User: " + u.strip() + "\nReply: " + r.strip() for u, r in rows]
replies = [r for _, r in rows]
print("exchanges", len(rows))

mini = session(minilm_dir + "\\model.onnx")
bge = session(bge_path)
Q = "Represent this sentence for searching relevant passages: "
res = {}
for name, sess, pool, qp in [("minilm", mini, "mean", ""), ("bge", bge, "cls", ""), ("bge+instr", bge, "cls", Q)]:
    qv = embed(sess, [qp + u for u in users], pool)
    rv = embed(sess, replies, pool)
    sims = qv @ rv.T
    ranks = [(sims[i] > sims[i, i]).sum() + 1 for i in range(len(rows))]
    r1 = np.mean([r <= 1 for r in ranks]); r5 = np.mean([r <= 5 for r in ranks]); mrr = np.mean([1 / r for r in ranks])
    print(f"{name}: recall@1 {r1:.3f} recall@5 {r5:.3f} MRR {mrr:.3f}")
    if qp == "":
        dv = embed(sess, docs, pool)
        random.seed(1)
        pairs = [(random.randrange(len(rows)), random.randrange(len(rows))) for _ in range(20000)]
        res[name] = np.array([float(qv[a] @ dv[b]) for a, b in pairs if a != b])
for th in [0.25, 0.38, 0.45, 0.95]:
    pct = (res["minilm"] < th).mean() * 100
    print(f"minilm {th:.2f} is percentile {pct:.1f} -> bge {np.percentile(res['bge'], min(pct, 99.99)):.3f}")
print("minilm mean/std", res["minilm"].mean().round(3), res["minilm"].std().round(3), "bge mean/std", res["bge"].mean().round(3), res["bge"].std().round(3))
