"""Build the client-side quest 6422 mirror fix for the reviewed 100CN PVF."""
import argparse
import base64
import json
import struct
from pathlib import Path

from patch_weaponmaster_mirror import ORIGINAL, RECOVERY_MS, pvf

SOURCE = "5480b0c2985738a3923169b24b946d98f738d881c62f254b9d9124068a209542"
INDEX = "list/cinematic.lst"
DISPATCH, TRANSITION, SWORD = 13805, 13806, 13815
TOKEN = struct.Struct("<Bi")


def blocks(tags, name):
    """Yield half-open token intervals (including nested actor selectors)."""
    depth = 0
    for i, tag in enumerate(tags):
        if tag == "[" + name + "]":
            if depth == 0:
                first = i
            depth += 1
        elif tag == "[/" + name + "]":
            depth -= 1
            if depth < 0:
                raise ValueError("Unexpected closing " + name)
            if depth == 0:
                yield first, i + 1
    if depth:
        raise ValueError("Unclosed " + name)


def decode(archive, raw):
    tokens = list(TOKEN.iter_unpack(raw))
    return tokens, [archive.string(v) if k == 3 else None for k, v in tokens]


def word_after(tokens, tags, label):
    kind, value = tokens[tags.index(label) + 1]
    if kind != 0:
        raise ValueError("Expected integer after " + label)
    return value


def adjust_movie(archive, raw, movie_id, pose):
    tokens, tags = decode(archive, raw)
    scenes = list(blocks(tags, "SCENE"))
    header, pose_action, sword_scene = pose
    # Bind each edit to the reviewed client's original timing groups.
    inserts = {}
    latest = 0
    for n, (a, b) in enumerate(scenes):
        scene = tags[a:b]
        for start, stop in blocks(scene, "DIALOG"):
            timer = a + start + scene[start:stop].index("[TIME]") + 1
            if tokens[timer] == (0, 0):
                # The common narration contains seven different lines. Give
                # longer lines reading time. All profession endings share one line.
                text_index = a + start + scene[start:stop].index("[TEXT]") + 1
                text = archive.string(tokens[text_index][1]).split(">")[-1].strip()
                ms = min(7000, max(3500, 1000 + len(text) * 170)) if movie_id == DISPATCH else 3500
                tokens[timer] = (0, ms)
        if "[BEFORE SCENE END]" in scene:
            latest = 0
            offset = 0
        else:
            offset = word_after(tokens[a:b], scene, "[DELAY]")
        # Allow completed camera movements and finite holds on this clock.
        duration = max((tokens[a+j+1][1] for j,t in enumerate(scene)
                        if t in ("[TIME]", "[HOLD TIME]", "[FORCE HIT STUN TIME]", "[HIT DELAY]", "[RIGIDITY]")
                        and tokens[a+j+1][0] == 0), default=0)
        latest = max(latest, offset + duration)
        if n+1 == len(scenes) or "[BEFORE SCENE END]" not in tags[slice(*scenes[n+1])]:
            continue
        if movie_id == SWORD:
            if n+1 in RECOVERY_MS:
                reset = sword_scene.copy()
                reset[header.index("[DELAY]")+1] = (0, RECOVERY_MS[n+1])
                inserts[b] = reset
            continue
        actors = []
        grace = 0
        for first, last in blocks(scene, "BEHAVIOR"):
            behavior = scene[first:last]
            # An infinite sitting pose at an end gate can stay sitting during
            # the next dialogue. Finish its loop without replacing it by STAND.
            if "[SIT]" in behavior and "[INFINITE MODE]" in behavior:
                flag = a + first + behavior.index("[INFINITE MODE]") + 1
                if tokens[flag] == (0, 1):
                    tokens[flag] = (0, 0)
            if any(action in behavior for action in ("[USE SKILL]", "[USE APC ACTION]")):
                grace = max(grace, 2500)
            elif "[/DAMAGE]" in behavior:
                grace = max(grace, 1000)
            else:
                continue
            start, end = next(blocks(behavior, "ACTOR"))
            actor = tokens[a+first+start:a+first+end]
            if actor not in actors:
                actors.append(actor)
        if actors:
            # Copy this scene's presentation settings, changing only its clock.
            end = scene.index("[BEHAVIOR]")
            reset = tokens[a:a+end]
            reset[scene.index("[TYPE]")+1] = sword_scene[header.index("[BEFORE SCENE WITH]")]
            reset[scene.index("[DELAY]")+1] = (0, max(latest, offset + grace))
            for actor in actors:
                reset += [tokens[a+end], *actor, *pose_action]
            inserts[b] = reset + [tokens[b-1]]

    out = []
    cursor = 0
    for pos, reset in inserts.items():
        out.extend(tokens[cursor:pos])
        out.extend(reset)
        cursor = pos
    out.extend(tokens[cursor:])
    return b"".join(TOKEN.pack(*token) for token in out)


def prepare(source, sidecar, profile):
    if pvf.file_sha256(source) != SOURCE:
        raise ValueError("Expected reviewed 100CN baseline PVF")
    archive = pvf.Archive(source.read_bytes(), pvf.Client100Envelope(sidecar.read_bytes(), profile))
    index = archive.find_targets({INDEX: INDEX})[INDEX]
    listing = list(TOKEN.iter_unpack(archive.raw(index)))
    paths = {key: archive.string(value) for (kind,key),(typ,value) in zip(listing[::2], listing[1::2])
             if kind == 0 and typ == 6 and DISPATCH <= key <= 13869}
    rows = archive.find_targets({path.casefold():path for path in paths.values()})

    def read(movie_id):
        row = rows[paths[movie_id].casefold()]
        if archive.row(row)[5] != 1:
            raise ValueError("Expected a tokenized cinematic")
        return archive.raw(row)

    root, labels = decode(archive, read(DISPATCH))
    branches = [tuple(word[1] for word in root[i+1:i+4]) for i,t in enumerate(labels)
                if t == "[GROW CINEMATIC INDEX]"]
    if len(branches) != 62 or len({(job,grow) for job,grow,_ in branches}) != 62:
        raise ValueError("Unexpected mirror routing table")
    visited = {DISPATCH}
    for _, _, movie_id in branches:
        chain = set()
        while movie_id != TRANSITION:
            if movie_id in chain:
                raise ValueError("Cycle in mirror routing table")
            chain.add(movie_id)
            visited.add(movie_id)
            words, labels = decode(archive, read(movie_id))
            if labels.count("[CINEMATIC INDEX]") != 1:
                raise ValueError("Ambiguous mirror continuation")
            movie_id = word_after(words, labels, "[CINEMATIC INDEX]")

    sword = read(SWORD)
    if pvf.sha256(sword) != ORIGINAL:
        raise ValueError("Unknown sword mirror source")
    words, labels = decode(archive, sword)
    a,b = list(blocks(labels, "SCENE"))[10]
    template, tags = words[a:b], labels[a:b]
    first, end = next(blocks(tags, "BEHAVIOR"))
    action = template[tags.index("[SET ACTION]", first, end):end]
    pose = (tags[:first], action, template)
    replacements = []
    for movie_id in sorted(visited):
        raw = read(movie_id)
        new = adjust_movie(archive, raw, movie_id, pose)
        if new != raw:
            replacements.append({"path": paths[movie_id], "expectedRawSha256": pvf.sha256(raw),
                                 "rawBase64": base64.b64encode(new).decode("ascii")})
    return {"format": pvf.FORMAT, "sourceSha256": SOURCE, "replacements": replacements}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("source", "sidecar", "profile", "output", "receipt"):
        parser.add_argument("--" + name, required=True, type=Path)
    args = parser.parse_args()
    manifest = prepare(args.source, args.sidecar, args.profile)
    report = pvf.patch_archive(args.source, args.sidecar, args.profile, manifest, args.output, args.receipt)
    print(json.dumps({"changedMovies": len(manifest["replacements"]), "sha256": report["candidateSha256"]}))
