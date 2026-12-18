"""110CN 本服普通强化、增幅失败提示和可堆叠券。输入为未编码的 PVF 令牌。"""

from functools import lru_cache
from struct import Struct


_TOKEN = Struct("<Bi")
_VOUCHERS = {"[equipment reinforcement ticket]", "[equipment amplify reinforcement ticket]"}


def _penalties(raw, string, table):
    tokens = list(_TOKEN.iter_unpack(raw))
    out = bytearray(raw)
    tags = [n for n, (kind, _) in enumerate(tokens) if kind == 3] + [len(tokens)]
    found = False
    for begin, end in zip(tags, tags[1:]):
        tag = string(tokens[begin][1])
        if tag == "[table type]":
            if begin + 1 >= end or tokens[begin + 1][0] != 6:
                raise ValueError(f"Missing upgrade table name in {table}")
            if string(tokens[begin + 1][1]) != table:
                continue
            start = begin + 2
            if found or end - start < 31 * 24 or (end - start) % 24:
                raise ValueError(f"Invalid upgrade table layout for {table}")
            found = True
            for level in range(31):
                # 按当前等级索引。仅改武器与其他装备的失败类型、掉级数，保留两列失败权重。
                penalty = (1, 0) if level < 10 else (2, 1) if level < 13 else (3, 0)
                for column, value in enumerate(penalty * 2, 10):
                    pos = start + level * 24 + column
                    if tokens[pos][0] != 0:
                        raise ValueError(f"Invalid {table} penalty at +{level}")
                    _TOKEN.pack_into(out, pos * 5, 0, value)
        elif tag == "[destroy level by rarity]":
            if (end - begin - 1) % 2:
                raise ValueError(f"Invalid {table} destruction thresholds")
            for pos in range(begin + 1, end, 2):
                if tokens[pos][0] != 6 or tokens[pos + 1][0] != 0:
                    raise ValueError(f"Invalid {table} destruction threshold")
                _TOKEN.pack_into(out, (pos + 1) * 5, 0, 13)
    if not found:
        raise ValueError(f"Missing upgrade table {table}")
    return bytes(out)


def apply(archive, paths, replacements):
    def read(index):
        return replacements[index] if index in replacements else archive.raw(index)

    string = lru_cache(maxsize=4096)(archive.string)
    changed = {}
    counts = {"tables": 0, "reinforce": 0, "amplify": 0}
    for name, table in (("upgrade", "normal"), ("amplifyupgrade", "amplify")):
        idx = paths[f"etc/{name}.etc"]
        raw = read(idx)
        patched = _penalties(raw, string, table)
        if raw != patched:
            changed[idx] = patched
            counts["tables"] += 1

    # 仅处理当前列表登记的卷轴，不以文件名猜模板 ID。没有显式上限的物品保持原样。
    indices = set()
    for kind, value in _TOKEN.iter_unpack(read(paths["list/stackable.lst"])):
        if kind == 6:
            path = archive.string(value).replace("\\", "/").strip("/").lower()
            if not path.startswith("stackable/"):
                path = "stackable/" + path
            if path.endswith(".stk") and path in paths:
                indices.add(paths[path])
    for idx in sorted(indices):
        raw = read(idx)
        if len(raw) % 5:
            continue
        voucher = limit = None
        for pos, (kind, value) in enumerate(_TOKEN.iter_unpack(raw)):
            if kind != 3:
                continue
            tag = string(value)
            if tag in _VOUCHERS:
                voucher = tag
            elif tag == "[stack limit]":
                limit = (pos + 1) * 5
        if voucher is None or limit is None:
            continue
        kind, value = _TOKEN.unpack_from(raw, limit)
        if kind != 0:
            raise ValueError(f"Invalid stack limit in voucher {idx}")
        if 0 < value < 1000:
            changed[idx] = raw[:limit] + _TOKEN.pack(0, 1000) + raw[limit + 5:]
            counts["amplify" if "amplify" in voucher else "reinforce"] += 1
    replacements.update(changed)
    return counts
