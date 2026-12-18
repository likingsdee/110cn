"""本服商城「暖暖」纯装扮礼盒。外部 PVF 只提供目录、标价和穿搭组合。"""
from collections import Counter
from functools import lru_cache
import hashlib
import re
import struct

SOURCE = 'fac294d6aea3570505279ed2671b5f8ccb024e7fb4dc30eeed35f36d17282cd3'
SHOP = 'etc/(r)cerashop.etc'
LIST = 'list/stackable.lst'
BASE = 499920000
JOBS = ('swordman', 'fighter', 'gunner', 'mage', 'priest', 'at gunner', 'thief', 'at fighter',
        'at mage', 'demonic swordman', 'creator mage', 'at swordman', 'knight', 'demonic lancer',
        'at priest', 'gun blader', 'archer')
TITLES = ('男鬼剑士', '女格斗家', '男神枪手', '女魔法师', '男圣职者', '女神枪手', '暗夜使者', '男格斗家',
          '男魔法师', '黑暗武士', '缔造者', '女鬼剑士', '守护者', '魔枪士', '女圣职者', '枪剑士', '弓箭手')
CLOTHING = {f'[{s} avatar]' for s in ('cap', 'hat', 'hair', 'face', 'breast', 'coat', 'waist',
                                    'pants', 'shoes', 'skin', 'weapon')}


def require(ok, msg):
    if not ok:
        raise ValueError(msg)


def files(a, roots):
    paths, dirs = {}, {}
    for idx, (name, folder, *_) in enumerate(struct.iter_unpack('<6i', a.table)):
        if folder < 0 or name < 0:
            continue
        if folder not in dirs:
            directory = a.string(folder).replace('\\', '/').lower().strip('/')
            dirs[folder] = directory + '/' if directory.split('/')[0] in roots else None
        if dirs[folder]:
            paths[dirs[folder] + a.string(name).lower()] = idx
    return paths


def values(archive, index):
    return [archive.string(n) if k in (3, 6, 7, 8) else n for k, n in struct.iter_unpack('<Bi', archive.raw(index))]


def field(seq, tag, default=None):
    key = '[' + tag + ']'
    return seq[seq.index(key) + 1] if key in seq else default


def block(seq, tag):
    start = '[' + tag + ']'
    if start not in seq:
        return []
    pos = seq.index(start) + 1
    return seq[pos:seq.index('[/' + tag + ']', pos)]


def groups(seq, width):
    require(len(seq) % width == 0, ('row width', width, len(seq)))
    return (seq[k:k+width] for k in range(0, len(seq), width))


def id_map(a, index):
    return {n: path.lower().replace('\\', '/') for n, path in groups(values(a, index), 2)}


def apply(a, paths, changes, donor, env):
    import restore
    raw = donor.read_bytes()
    require(hashlib.sha256(raw).hexdigest() == SOURCE, '暖暖来源 PVF 摘要不匹配')
    b = restore.pvf.Archive(raw, env)
    del raw
    src = files(b, {'stackable', 'list', 'etc', 'string'})
    equ = files(a, {'equipment'})
    boxes = id_map(b, src[LIST])
    equipment = id_map(a, paths['list/equipment.lst'])
    donor_eq = id_map(b, src['list/equipment.lst'])
    source_shop = values(b, src[SHOP])
    current = values(a, paths[SHOP])
    used = {r[0] for r in groups(block(current, 'package'), 11)}
    btn = {r[0] for r in groups(block(current, 'btn control'), 4)}
    offers = [r for r in groups(block(source_shop, 'package'), 11) if r[0] not in used]
    require(len(offers) == len({r[0] for r in offers}) == 967, 'unexpected source packages')
    name_keys = set()
    for row in offers:
        name_keys.add(field(values(b, src[boxes[row[1]]]), 'name').split('::')[-1].rstrip('>'))
    names = {}
    for line in b.raw(src['string/stackable.chn.str']).decode('utf-16-le').splitlines():
        key, _, text = line.partition('>')
        if key.strip() in name_keys:
            names[key.strip()] = text.strip().replace('光职者', '圣职者')

    @lru_cache(None)
    def stack(n):
        return values(b, src[boxes[n]]) if n in boxes and boxes[n] in src else []

    @lru_cache(None)
    def avatar(n):
        path = equipment.get(n)
        if not path or path not in equ or donor_eq.get(n) != path:
            return None
        data = values(a, equ[path])
        if field(data, 'equipment type') not in CLOTHING:
            return None
        jobs = block(data, 'usable job')
        allowed = {j for j, token in enumerate(JOBS) if '[all]' in jobs or '[' + token + ']' in jobs}
        periods = [x for x in block(data, 'avatar type select') if isinstance(x, int)][::7]
        model = next((j+1 for j, period in enumerate(periods[:4]) if not period), 4)
        if model > len(periods) or periods[model-1] == 0:
            return allowed, model
        return None

    def choices(n, depth=0):
        # 只抽取白名单中的本服装扮。绝不递归复制来源礼包、点券、随机奖池或附带道具。
        data = stack(n)
        kind = field(data, 'stackable type')
        if kind == '[usable cera package]':
            children = block(data, 'package data')[::2]
            direct = [(x, avatar(x)[1]) for x in children if avatar(x)]
            if direct:
                # 同捆的职业武器或自选配饰随原套装交付，不能把单件当成整套。
                for child in children:
                    if field(stack(child), 'stackable type') != '[booster selection]':
                        continue
                    variants = [g for g in choices(child, depth+1)
                                if set.intersection(*(avatar(x)[0] for x, _ in direct + g))]
                    if variants:
                        for extra in variants:
                            yield direct + extra
                        return
                yield direct
            elif depth < 3:
                for child in children:
                    if field(stack(child), 'stackable type') == '[booster selection]':
                        yield from choices(child, depth+1)
        elif kind == '[booster selection]':
            for j, word in enumerate(data):
                if word != '[booster select category]':
                    continue
                part = data[j:data.index('[/booster select category]', j)]
                group = []
                for x, amount, model, duration in groups(block(part, 'avatar'), 4):
                    if avatar(x) and amount == 1 and duration in (0, -1):
                        group.append((x, model or avatar(x)[1]))
                if group:
                    count = field(data, 'booster selection num')
                    require(count in (0, 1), (n, count))
                    if count == 1:
                        for piece in group:
                            yield [piece]
                    else:
                        yield group
                elif depth < 3:
                    for tag in ('stackable', 'etc'):
                        for x in block(part, tag)[::2]:
                            if field(stack(x), 'stackable type') == '[booster selection]':
                                yield from choices(x, depth+1)
        elif kind == '[booster]' and n in (490702914, 490702915):
            # 万圣节只有首个子盒是固定装扮奖励，另一个是随机道具池。
            child = n + 1
            require(block(data, 'etc') == [1, child, 10000, 1], n)
            yield from choices(child, depth+1)
        elif kind == '[booster]' and 63 <= n <= 73:
            outfit = [(data[k+2], avatar(data[k+2])[1]) for k, v in enumerate(data)
                      if v == '[special avatar]' and avatar(data[k+2])]
            if outfit:
                yield outfit

    def rows(path):
        index = paths[path]
        return list(struct.iter_unpack('<Bi', changes[index] if index in changes else a.raw(index)))

    def save(path, body):
        changes[paths[path]] = b''.join(struct.pack('<Bi', *row) for row in body)

    def tag(s):
        return (3, a.append_string('[' + s + ']'))

    def value(x):
        return (0, x) if isinstance(x, int) else (6, a.append_string(x))

    lst, shop = rows(LIST), rows(SHOP)
    reserved = set(equipment) | {n for _, n in lst[::2]}
    assigned = {a.string(v).lower().replace('\\', '/') for _, v in lst[1::2]}
    extra, buttons, products, excluded = [], [], [], []
    seen, duplicates = {}, []
    for ordinal, row in enumerate(offers, 1):
        sku, source_id, _, _, price, _, _, _, _, _, job = row
        require(price > 0 and sku not in btn and job in (*range(len(JOBS)), 255), row)
        item, path = BASE + ordinal, f'stackable/93001/{93000 + ordinal}.stk'
        require(item not in reserved and path not in assigned and path in paths and paths[path] not in changes
                and a.row(paths[path])[5] == 1, (item, path))
        data = stack(source_id)
        title = names[field(data, 'name').split('::')[-1].rstrip('>')]
        require(title and not re.fullmatch(r'(chn_)?name_\d+', title), (source_id, title))
        selections = []
        for group in choices(source_id):
            common = set(range(len(JOBS))) if job == 255 else {job}
            for x, _ in group:
                common &= avatar(x)[0]
            if common and group not in selections:
                selections.append(group)
        if not selections:
            excluded.append([sku, source_id, title])
            continue
        key = job, price, tuple(tuple(g) for g in selections)
        if key in seen:
            duplicates.append([sku, source_id, title, seen[key]])
            continue
        seen[key] = sku
        jobs = set()
        labels = []
        amounts = Counter()
        pages = {}
        for group in selections:
            allowed = set.intersection(*(avatar(x)[0] for x, _ in group))
            if job != 255:
                allowed &= {job}
            jobs |= allowed
            label = '/'.join(TITLES[k] for k in sorted(allowed)) if len(allowed) < 4 else '通用'
            amounts[label] += 1
            labels.append(f'{label} 款式{amounts[label]} ({len(group)}件)')
            pages.setdefault(label, []).append(group)
        coords = [(j, 0) for j in range(len(selections))]
        dims = [1, len(selections)]
        if len(selections) > 255:
            width = max(map(len, pages.values()))
            require(len(pages) <= 255 and width <= 255, (source_id, len(pages), width))
            dims = [2, len(pages), width]
            # 两级下拉框各有一个提示词，第二级在所有职业之间共用。
            labels = [*pages, '请选择装扮款式']
            coords, selections = [], []
            for page, choices_on_page in enumerate(pages.values()):
                for offset in range(width):
                    labels.append(f'款式{offset+1} ({len(choices_on_page[offset])}件)' if offset < len(choices_on_page) else '')
                    if offset < len(choices_on_page):
                        coords.append((page, offset))
                        selections.append(choices_on_page[offset])
        require(len(labels) == (dims[1] if dims[0] == 1 else dims[1] + 1 + dims[1]*dims[2]), source_id)
        icon = data.index('[icon]')
        description = '仅含装扮。' + ('选择一种款式后，获得该款式的全部装扮。' if len(selections)>1
                                else f'开启后，获得该款式的全部{len(selections[0])}件装扮。')
        description += '不含原礼包的其他道具。'
        result = [tag('name'), value('[暖暖] ' + title), tag('explain'), value(description),
                  tag('grade'), value(1), tag('rarity'), value(2), tag('usable job'),
                  *(value('[' + JOBS[k] + ']') for k in sorted(jobs)), tag('/usable job'),
                  tag('attach type'), value('[trade]'), tag('minimum level'), value(1),
                  tag('icon'), value(data[icon+1]), value(data[icon+2]),
                  tag('stackable type'), value('[booster selection]'), value(0),
                  tag('move wav'), value('BONE_TOUCH'), tag('booster category num'), *map(value, dims),
                  tag('booster selection num'), value(0)]
        for j, group in enumerate(selections):
            result.extend([tag('booster select category'), *map(value, coords[j]), tag('avatar')])
            for x, model in group:
                result.extend(map(value, (x, 1, model, 0)))
            result.extend([tag('/avatar'), tag('/booster select category')])
        result.extend([tag('booster category name'), value('请选择职业' if dims[0] == 2 else '请选择装扮款式'), *map(value, labels),
                       tag('/booster category name'), tag('stack limit'), value(1)])
        save(path, result)
        lst.extend([value(item), value(path)])
        # 每件沿用来源标价，禁用赠送。旧礼包和旧购买记录仍指向原模板。
        extra.extend(map(value, [sku, item, 0, 0, price, '', row[6], 0, -1, -1, job]))
        buttons.extend(map(value, [sku, 0, 1, 0]))
        products.append([sku, item, source_id, title, price, job, sorted(jobs), selections])
    for key, data in [('package', extra), ('btn control', buttons)]:
        end = next(j for j, (k,v) in enumerate(shop) if k == 3 and a.string(v) == '[/' + key + ']')
        shop[end:end] = data
    save(SHOP, shop)
    save(LIST, lst)
    return dict(products=products, excluded=excluded, duplicates=duplicates)
