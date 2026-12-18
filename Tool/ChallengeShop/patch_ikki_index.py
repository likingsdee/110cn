"""Restore the existing CN challenge town registration without changing shop data."""
from pathlib import Path
import argparse
import json
import struct
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "Festival2021"))
import patch_pvf as pvf


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("source", "sidecar", "profile", "output", "manifest", "receipt"):
        parser.add_argument("--" + name, required=True, type=Path)
    args = parser.parse_args()
    index = "list/town.lst"
    town = "town/chn_theevildomwar_challenge.twn"
    archive = pvf.Archive(args.source.read_bytes(),
                          pvf.Client100Envelope(args.sidecar.read_bytes(), args.profile))
    found = archive.find_targets({index: index, town: town})
    raw = archive.raw(found[index])
    if archive.row(found[index])[5] != 1 or len(raw) % 10:
        raise ValueError("Town index is not a native integer/path pair script")
    tokens = list(struct.iter_unpack("<Bi", raw))
    for offset in range(0, len(tokens), 2):
        if tokens[offset][0] != 0 or tokens[offset + 1][0] not in (6, 8):
            raise ValueError("Unsupported town index grammar")
        if tokens[offset][1] == 124:
            raise ValueError("Town124 is already registered; inspect the current input")
    if archive.row(found[town])[5] != 1:
        raise ValueError("Existing challenge town is not a native script")
    manifest = {"format": pvf.FORMAT, "sourceSha256": pvf.file_sha256(args.source),
                "replacements": [{"path": index, "expectedRawSha256": pvf.sha256(raw),
                                  "tokenSplices": [{"at": len(tokens), "deleteCount": 0,
                                                    "insert": [{"type": 0, "int": 124},
                                                               {"type": tokens[1][0], "string": town}]}]}]}
    with args.manifest.open("x", encoding="utf-8") as stream:
        json.dump(manifest, stream, ensure_ascii=False, indent=2)
    report = pvf.patch_archive(args.source, args.sidecar, args.profile, manifest,
                               args.output, args.receipt)
    print(json.dumps({key: report[key] for key in
                      ("status", "sourceSha256", "candidateSha256")}))


if __name__ == "__main__":
    main()
