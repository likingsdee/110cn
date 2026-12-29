"""Battle mage C12 test copy, regular skill levels only, for PvE.

Use the user's existing UTPro text exports, not the whole late client. Strict
record identities keep a changed source layout from shifting the columns. The
caller merges changes into a single C10.1 archive before writing any output.
"""
from pathlib import Path
import re

from battle_ten import check, digest, encode, tokens

REFERENCE = Path(__file__).resolve().parents[3] / 'Lab' / 'BattleMage-UTPro34' / 'text'
# Skill id -> record id, basename, width, C10.1 record hash, late text hash.
SPECS = {
    69: (3551082, 'dragonspear', 9,
         '7fbaf93ebba1b8e9987d1d8cb54a5ad875be76d7010503eb01ddb7b8b7d280f9',
         '199ce9032d56838e4fc455cf0b3ba44da678fa8b04dccf518b0cbb14111c8e52'),
    398: (3551112, 'exticion', 5,
          '17102045d31865ebb4fb7c1ab09c60a5f71c2d4f99187c5094eb0a06d5aacde5',
          'e2e0952681b57055a12b3ed8a390eeca88897011c0ab276ad36bece11deaa463'),
    406: (3550998, 'avatarfinish', 2,
          '2d81e9280f118577eee5f9e8a9d4dc41b7e8fc111988f316f7c2016707ad2cf8',
          '27f64572aa5c386ecfae51778a6a0b5d9b3f14f2a6ba3cc4713121e67bb643b5'),
}
# Legacy counts follow the localised level-property indices and attack data.
# Late counts are inferred from the new single marker for each dummy, static
# repeats 5 and 15, and the cross-level ratio. Its damage-tool section still
# describes the legacy order. This does not change timing or hit counts.
OLD_HITS = (4, 5, 1, 15, 1)
ESTIMATED_HITS = (5, 1, 1, 1, 15)


def total(values, counts):
    return sum(power * hits for power, hits in zip(values, counts, strict=True))


def adapt(skill, old, late):
    if skill == 69:
        # Thrust speed and the two explosion sizes. Both sets of attack
        # coefficients stay intact, including the Dragon Dance variant.
        changed = {i for i, (x, y) in enumerate(zip(old, late, strict=True)) if x != y}
        check(changed == {2, 3, 5} and all(late[j] > old[j] for j in changed),
              'Unexpected 69 level columns')
        return late
    if skill == 406:
        # The former wound explosion still has a slot. Only the slash receives
        # attack power. No changes to recovery or crowd control in this module.
        check(late[1] == 0 and min(old) > 0 and
              abs(1000000 * late[0] - 1522500 * sum(old)) <= 4 * sum(old),
              'Unexpected 406 split')
        return late
    check(skill == 398 and min(old) > 0 and min(late) > 0, 'Invalid 398 row')
    before, goal = total(old, OLD_HITS), total(late, ESTIMATED_HITS)
    check(abs(100000 * goal - 111300 * before) <= 4 * before, 'Unexpected 398 ratio')
    # Preserve the five original damage shares. One hit of the final single
    # impact absorbs integer rounding, preserving the exact per-rank target.
    result = [(v * goal + before // 2) // before for v in old]
    result[4] += goal - total(result, OLD_HITS)
    check(total(result, OLD_HITS) == goal and
          all(abs(v * before - x * goal) <= 13 * before
              for v, x in zip(result, old, strict=True)), '398 redistribution failed')
    return result


def reference(base, filename, width, expected):
    raw = (base / (filename + '.txt')).read_bytes()
    check(digest(raw) == expected, 'Late skill text mismatch ' + filename)
    regular = raw.decode('utf-8').split('[pvp]', 1)[0]
    sections = re.findall(r'(?ms)^[ \t]*\[level info\]\s*(.*?)^[ \t]*\[/level info\]', regular)
    check(len(sections) == 1, 'Expected one regular level table ' + filename)
    data = [int(v) for v in sections[0].split()]
    check(len(data) == 70 * width + 1 and data[0] == width, 'Late skill layout ' + filename)
    return [data[j:j+width] for j in range(1, len(data), width)]


def changes(a, reference_root=REFERENCE):
    out = {}
    for skill, (record, name, width, old_hash, new_hash) in SPECS.items():
        filename = 'skill/mage/' + name + '.skl'
        file_id, dir_id, *_ = a.row(record)
        path = (a.string(dir_id) + '/' + a.string(file_id)).replace('\\', '/').lower()
        check(path == filename and digest(a.raw(record)) == old_hash, 'Expected C10.1 ' + filename)
        late = reference(reference_root, filename, width, new_hash)
        t = tokens(a, record)
        marks = {j: a.string(v) for j, (kind, v) in enumerate(t) if kind == 3}
        pvp = next((j for j, tag in marks.items() if tag == '[pvp]'), len(t))
        start, end = [j for j, k in marks.items() if j < pvp and k in ('[level info]', '[/level info]')]
        start += 2
        check(t[start-1] == (0, width) and end - start == width * 70 and
              all(kind == 0 for kind, _ in t[start:end]), 'C10.1 skill layout ' + filename)
        for rank, row in enumerate(late):
            offset = start + rank * width
            old = [v for _, v in t[offset:offset+width]]
            t[offset:offset+width] = [(0, v) for v in adapt(skill, old, row)]
        out[record] = encode(t)
    return out
