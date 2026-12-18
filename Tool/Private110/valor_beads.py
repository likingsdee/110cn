"""本服光迹商店专用宝珠。保留原生卡片、已售商品及其余货架。"""
import struct

# 商店编号、奖章、原宝珠尾段、新货架。每行指定独立商品、图标来源、卡片及所需的满级阶段。
SHOPS = [
    (100000704, 10336320, (10348642, 10348704, 10348635, 490028906), [
        (499911101, 10341696, 10341768, 0, '首饰宝珠 · 冰暗属强 +35'),
        (499911102, 10341699, 10341771, 0, '首饰宝珠 · 火光属强 +35'),
        (499911103, 10341698, 10341770, 0, '首饰宝珠 · 光暗属强 +35'),
        (499911104, 10341697, 10341769, 0, '首饰宝珠 · 火冰属强 +35'),
        (499911105, 10341700, 10341772, 0, '首饰宝珠 · 全属强 +33'),
        (499911106, 10338318, 10338317, 0, '首饰宝珠 · 四维 +90'),
    ]),
    (100000714, 10338518, (10348636, 10348711, 10348633, 490028905), [
        (499911107, 490031688, 490712401, 0, '辅助装备宝珠 · 学霸罗伊'),
        (499911108, 490031699, 490031698, 0, '辅助装备宝珠 · 记忆图书馆管理员'),
        (499911109, 10342967, 10342966, 2, '魔法石宝珠 · 大长老卢坦'),
        (499911110, 10342969, 10342968, 2, '魔法石宝珠 · 白云监视者拉尔戈'),
        (499911111, 10337694, 10337692, 0, '耳环宝珠 · 吐息火焰者'),
        (499911112, 10337695, 10337693, 0, '耳环宝珠 · 联合军司令伊列娜'),
    ]),
    (100000826, 10350728, (10350776, 10350773, 10350775, 10350774), [
        (499911113, 10342979, 10342978, 2, '上衣宝珠 · 无归者佑真'),
        (499911114, 10342977, 10342976, 2, '上衣宝珠 · 蓝鹰船长巴蒂'),
        (499911115, 10351546, 10351545, 2, '下装宝珠 · 无信妄妖拉尔戈'),
        (499911116, 10351544, 10351543, 2, '下装宝珠 · 迷雾监视者布里穆'),
        (499911117, 490705764, 490705784, 0, '武器宝珠 · 格陵布拉德'),
        (499911118, 10342961, 10342960, 2, '武器宝珠 · 追踪者泽侬'),
    ]),
]


def require(condition, reason):
    if not condition:
        raise ValueError(f'光迹宝珠资源不匹配 {reason}')


def apply(a, paths, changes):
    def read(path):
        i = paths[path]
        return list(struct.iter_unpack('<Bi', changes[i] if i in changes else a.raw(i)))

    def save(path, rows):
        changes[paths[path]] = b''.join(struct.pack('<Bi', *row) for row in rows)

    def labels(rows):
        return [a.string(n).lower() if k == 3 else '' for k, n in rows]

    def lookup(rows):
        return {n: a.string(v).replace('\\', '/').lower()
                for (_, n), (_, v) in zip(rows[::2], rows[1::2])}

    def text(s):
        return (6, a.append_string(s))

    def add(item, tokens):
        # 只复用本版未登记的脚本位置，不改现有物品对应关系。
        path = f'stackable/92001/{92001 + item - 499911101}.stk'
        require(item not in reserved and path not in used and path in paths
                and a.row(paths[path])[5] == 1 and paths[path] not in changes, (item, path))
        reserved.add(item)
        used.add(path)
        rows.extend([(0, item), text(path)])
        save(path, tokens)

    def max_card(card, stage):
        # 商店普通堆叠道具的附魔阶段固定为零。新 ID 只保留原卡满级效果，
        # 包括辅助职业单人模式。沿用原卡的部位、稀有度和名望条件。
        out = read(by_id[card])
        for section in ('enchant table', 'buff character single enchant table'):
            tags = labels(out)
            if section != 'enchant table' and f'[{section}]' not in tags:
                continue
            start = tags.index(f'[{section}]') + 1
            end = tags.index(f'[/{section}]', start)
            cursor, levels = start, []
            while cursor < end:
                require(tags[cursor] == '[enchant index]' and out[cursor+1] == (0, len(levels)), card)
                stop = tags.index('[/enchant index]', cursor+2) + 1
                require(cursor+3 < stop <= end, card)
                levels.append(out[cursor:stop])
                cursor = stop
            require(len(levels) == stage+1, card)
            chosen = levels[-1]
            chosen[1] = (0, 0)
            out[start:end] = chosen
        return out

    lst = 'list/stackable.lst'
    rows = read(lst)
    by_id = lookup(rows)
    used = set(by_id.values())
    reserved = set(by_id) | {n for _, n in read('list/equipment.lst')[::2]}
    shops = lookup(read('list/itemshop.lst'))
    # 沿用幽暗岛原本的账号绑定、无期限、无限购宝珠。只改新物品的名称、图标、卡片和兑换价。
    base = read(by_id[10350776])
    base_tags = labels(base)
    cost = base_tags.index('[need material]') + 1
    require(base[cost:cost+2] == [(0, 10350728), (0, 10)] and '[purchase limit]' not in base_tags, 'base')
    for shop, medal, old, products in SHOPS:
        path = shops[shop]
        page = read(path)
        end = labels(page).index('[/item list]')
        require(page[end-len(old):end] == [(0, j) for j in old], path)
        for item, original, card, stage, name in products:
            source = read(by_id[original])
            tags = labels(source)
            require(source[tags.index('[monster card id]')+1] == (0, card), original)
            full = max_card(card, stage)
            if stage:
                card = item + 100
                add(card, full)
            bead = base.copy()
            bead[base_tags.index('[name]')+1] = text(name)
            bead[base_tags.index('[monster card id]')+1] = (0, card)
            bead[cost:cost+2] = [(0, medal), (0, 2)]
            icon = tags.index('[icon]') + 1
            dest = base_tags.index('[icon]') + 1
            bead[dest:dest+2] = source[icon:icon+2]
            add(item, bead)
        page[end-len(old):end] = [(0, j) for j, *_ in products]
        save(path, page)
    save(lst, rows)
