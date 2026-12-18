"""Build the quest 6422 Weapon Master mirror cinematic on the reviewed 100CN resource."""
import argparse
import base64
import json
import struct
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "Festival2021"))
import patch_pvf as pvf


MOVIE = "Cinematic/Dungeon/KContents1/Room_For_Memory2/Room_For_Memory2_WeaponMaster.cmt"
ORIGINAL = "076230bde9e799b22f48d79587da287ead10b7cd0a462056cfd00fcb87f2c4c5"
# The preceding scene starts at 3600, 300, 380 or 680 ms within its group.
RECOVERY_MS = {9: 4800, 14: 1000, 17: 1050, 28: 1450}


def prepare(source, sidecar, profile):
    archive = pvf.Archive(source.read_bytes(), pvf.Client100Envelope(sidecar.read_bytes(), profile))
    index = archive.find_targets({MOVIE: MOVIE})[MOVIE.casefold()]
    raw = archive.raw(index)
    if pvf.sha256(raw).lower() != ORIGINAL or archive.row(index)[5] != 1:
        raise ValueError("Unexpected Weapon Master cinematic revision")
    tokens = list(struct.iter_unpack("<Bi", raw))
    tags = [archive.string(v) if k == 3 else None for k, v in tokens]
    starts = [i for i, t in enumerate(tags) if t == "[SCENE]"]
    ends = [i + 1 for i, t in enumerate(tags) if t == "[/SCENE]"]
    if len(starts) != 38 or len(ends) != 38:
        raise ValueError("Unexpected scene count")

    # Reuse the movie's own two-actor STAND/NOW scene. It does not move either
    # actor, wait for a skill callback, spawn actors or affect the quest.
    first, last = starts[10], ends[10]
    pose = tags[first:last]
    if (pose.count("[STAND]"), pose.count("[NOW]"), pose.count("[PASSIVE OBJECT]")) != (2, 2, 2):
        raise ValueError("Missing native mirror pose reset")
    if "[BEFORE SCENE WITH]" not in pose:
        raise ValueError("Pose reset must run on the cinematic clock")
    delay = pose.index("[DELAY]") + 1
    pieces = []
    cursor = 0
    for number, milliseconds in RECOVERY_MS.items():
        at = ends[number - 1]
        reset = bytearray(raw[first * 5:last * 5])
        struct.pack_into("<Bi", reset, delay * 5, 0, milliseconds)
        pieces.extend((raw[cursor * 5:at * 5], reset))
        cursor = at
    # A timed DIALOG is also used by the following shared movie, 13806.
    dialog = tags.index("[DIALOG]", starts[31], ends[31])
    timer = tags.index("[TIME]", dialog, ends[31]) + 1
    if tokens[timer] != (0, 0):
        raise ValueError("Unexpected dialogue timer")
    pieces.extend((raw[cursor * 5:timer * 5], struct.pack("<Bi", 0, 3500), raw[(timer + 1) * 5:]))
    return {"format": pvf.FORMAT, "sourceSha256": pvf.file_sha256(source),
            "replacements": [{"path": MOVIE, "expectedRawSha256": ORIGINAL,
                              "rawBase64": base64.b64encode(b"".join(pieces)).decode("ascii")}]}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("source", "sidecar", "profile", "output", "receipt"):
        parser.add_argument("--" + name, required=True, type=Path)
    args = parser.parse_args()
    manifest = prepare(args.source, args.sidecar, args.profile)
    report = pvf.patch_archive(args.source, args.sidecar, args.profile, manifest, args.output, args.receipt)
    print(json.dumps({key: report[key] for key in ("status", "sourceSha256", "candidateSha256")}))
