"""仅将本服幽暗岛任务 22544 改为服务端按周重置，生成独立候选包。"""
import argparse
import hashlib
import json
from pathlib import Path

from build import restore
from wardrobe import files, require, values

SOURCE = '7b1587f6801969a1b40d245deb41d0bc73e88db357d6027aa369bcea8c718a82'
QUEST = 'contents/2023/duskyisland/quest/proof/duskyislandproof.qst'
TEXT = 'string/quest.chn.str'
MONTHLY = ['[attribute]', 'reset monthly', '[/attribute]']
CONDITION = 'DuskyIslandProof_condition>击败因果毁灭之拉尔戈。'
WEEKLY = CONDITION + r'\n每个角色每周可领取1次奖励，每周四早上6点重置。'


def build(args):
    require(not args.out.exists(), '请指定全新输出目录')
    data = args.source.read_bytes()
    require(hashlib.sha256(data).hexdigest() == SOURCE, '仅适用 7B1587F6 版资源')
    env = restore.pvf.Client100Envelope(args.key.read_bytes(), args.profile)
    original = restore.pvf.Archive(data, env)
    del data
    paths = files(original, {'contents', 'string'})
    quest, text = paths[QUEST], paths[TEXT]
    script = values(original, quest)
    require(script[:2] == ['[grade]', '[proof]'] and script.count('reset monthly') == 1, QUEST)
    pos = script.index('reset monthly') - 1
    require(script[pos:pos+3] == MONTHLY and script[pos+3:pos+10] == [
        '[type]', '[legion operation clear]', '[int data]', 103, 17, 1, '[/int data]'], '任务标记或目标不匹配')
    require('<11::DuskyIslandProof_condition>' in script, '任务说明引用不匹配')
    # 本版没有已验证的按周 qst 属性。移除本任务的月标记，周期与防重由角色周回执负责。
    raw = original.raw(quest)
    strings = original.raw(text)
    old, new = (s.encode('utf-16le') for s in (CONDITION, WEEKLY))
    require(strings.count(old) == 1 and new not in strings, '任务说明不匹配')
    changes = {quest: raw[:5*pos] + raw[5*(pos+3):], text: strings.replace(old, new)}
    names = restore.encoded_names(original)
    image = restore.assemble(original, changes, env, names)
    result = restore.pvf.Archive(image, env)
    restore.verify(original, result, changes, names)
    require(values(result, quest) == script[:pos] + script[pos+3:], '任务其余字段有变化')
    require(result.raw(text).replace(new, old) == strings, '其他任务说明有变化')
    report = dict(source=SOURCE, sha256=hashlib.sha256(image).hexdigest(), quest=22544,
                  paths=[QUEST, TEXT], removed=MONTHLY, condition=WEEKLY, reset='Thursday 06:00 UTC+8 (server)')
    args.out.mkdir(parents=True, exist_ok=False)
    (args.out / 'Script.pvf').write_bytes(image)
    (args.out / 'report.json').write_text(json.dumps(report, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    print('verified', report['sha256'])


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    for flag in ('source', 'key', 'profile', 'out'):
        parser.add_argument('--' + flag, type=Path, required=True)
    build(parser.parse_args())
