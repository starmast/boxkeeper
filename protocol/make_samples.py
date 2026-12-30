"""Regenerates protocol/samples. Run it after changing the protocol: python protocol/make_samples.py"""
import gzip, hashlib, json, pathlib

OUT = pathlib.Path(__file__).parent / "samples"
NOW = 1798400000  # the "current time" that tests use
OWNER, ADMIN, MOD, PLAYER = (f"7656119796026572{n}" for n in (1, 2, 3, 4))


def frame(body: bytes, kind: str = "json") -> bytes:
    stored = gzip.compress(body, mtime=0) if kind == "gzip" else body
    return b"BOXKEEPER1 " + kind.encode() + b" " + hashlib.sha256(stored).hexdigest().encode() + b"\n" + stored


def command(id="sample0001", type="ban", actor=None, issued=NOW, expires=NOW + 60, **args) -> bytes:
    actor = actor or {"kind": "user", "steamId": OWNER, "name": "Owner"}
    body = {"id": id, "issued": issued, "expires": expires, "actor": actor, "type": type, "args": args}
    return json.dumps(body, ensure_ascii=False, separators=(",", ":")).encode()


good = frame(command(steamId=PLAYER, name="Zoë 日本 🎮", minutes=2880, reason='Said "hi"\nthen left \\ rejoined'))
long = command(id="sample0008", type="rank.save", newRank={
    "id": "helper", "name": "Hélper 日本 🎮", "immunity": 20, "inherits": "player", "permissions": [f"boxkeeper.example{n}" for n in range(200)]})
packed = frame(long, "gzip")
samples = [
    ("ban.msg", good, "accept", "a normal ban with awkward text"),
    ("kick.msg", frame(command(id="sample0002", type="kick", steamId=PLAYER, reason="")), "accept", "an empty reason is allowed"),
    ("close-report.msg", frame(command(id="sample0006", type="report.close", number=12, text="Thanks, they were warned.")), "accept", "a command without a player"),
    ("unknown-type.msg", frame(command(id="sample0007", type="teapot.boil", cups=2)), "accept", "well formed; refusing it is the command's job"),
    ("packed.msg", packed, "accept", "compressed, because it is long"),
    ("long-but-plain.msg", frame(long), "accept", "compressing is up to the writer"),
    ("cut-short.msg", good[:-20], "retry", "still being written"),
    ("header-only.msg", good[: good.index(b"\n") + 1], "retry", "body hasn't arrived"),
    ("empty.msg", b"", "retry", "nothing written yet"),
    ("changed.msg", good.replace(b"2880", b"2881"), "retry", "body doesn't match its checksum"),
    ("windows-newline.msg", good.replace(b"\n", b"\r\n", 1), "retry", "header must end in a single newline"),
    ("packed-cut-short.msg", packed[:-20], "retry", "compressed and still being written"),
    ("not-packed.msg", frame(long).replace(b" json ", b" gzip "), "retry", "says it is compressed, but it isn't"),
    ("unpacks-too-large.msg", frame(b"{" + b" " * (33 * 1024 * 1024) + b"}", "gzip"), "retry", "a small file with more than 32 MB in it"),
    ("unknown-kind.msg", good.replace(b" json ", b" lzma "), "retry", "this version only has json and gzip"),
    ("newer.msg", good.replace(b"BOXKEEPER1", b"BOXKEEPER2"), "newer", "from a later version, so not damaged"),
    ("newer-and-different.msg", b"BOXKEEPER12 something else entirely", "newer", "only the first word is sure to stay the same"),
    ("older.msg", good.replace(b"BOXKEEPER1", b"BOXKEEPER0"), "older", "from an earlier version"),
    ("version-cut-short.msg", b"BOXKEEPER1", "retry", "this could still become 1 or 12"),
    ("not-json.msg", frame(b"hello"), "reject", "good checksum, but not a command"),
    ("expired.msg", frame(command(id="sample0003", steamId=PLAYER, issued=NOW - 120, expires=NOW - 60)), "expired", "too old"),
    ("too-long.msg", frame(command(id="sample0004", steamId=PLAYER, expires=NOW + 8 * 86400)), "reject", "expiry more than 7 days away"),
    ("bad-id.msg", frame(command(id="../../evil", steamId=PLAYER)), "reject", "id has characters that aren't allowed"),
    ("no-actor.msg", frame(b'{"id":"sample0005","issued":%d,"expires":%d,"type":"kick","args":{}}' % (NOW, NOW + 60)), "reject", "nobody sent it"),
]

OUT.mkdir(exist_ok=True)
for old in OUT.glob("*.msg"):
    old.unlink()
for name, data, _, _ in samples:
    (OUT / name).write_bytes(data)
index = {"now": NOW, "samples": [{"file": n, "expect": e, "why": w} for n, _, e, w in samples]}
(OUT / "index.json").write_text(json.dumps(index, indent=2, ensure_ascii=False) + "\n", encoding="utf-8", newline="\n")
print(f"{len(samples)} samples written")
