"""只更新正式服奥兹玛赤红乐园祭坛提示。先校验输入，再单独写入新目录。"""
import argparse
import hashlib
import json
from pathlib import Path

from build import restore
from wardrobe import files, require

SOURCE = 'ddb85fcdc6794add0fbda29b158ac1bce1a3d5578da85e58518f2a48667095bb'
TABLE = 'string/etc.chn.str'
KEY = 'raid_ozma_info_012>'
OLD = KEY + r'通关后 : 卡赞的不死状态解除\n效果持续时间 - 30秒\n重新生成时间 - 90秒'
NEW = OLD.replace('30秒', '180秒').replace('90秒', '180秒')


def build(args):
    require(not args.out.exists(), '请指定全新输出目录')
    source = args.source.read_bytes()
    require(hashlib.sha256(source).hexdigest() == SOURCE, '仅用于 DDB85FCD 正式版')
    env = restore.pvf.Client100Envelope(args.key.read_bytes(), args.profile)
    archive = restore.pvf.Archive(source, env)
    del source
    idx = files(archive, {'string'})[TABLE]
    raw = archive.raw(idx)
    old, new = (s.encode('utf-16le') for s in (OLD, NEW))
    require(raw.count(KEY.encode('utf-16le')) == 1 and raw.count(old) == 1, '祭坛原始说明不匹配')
    changes = {idx: raw.replace(old, new)}
    names = restore.encoded_names(archive)
    image = restore.assemble(archive, changes, env, names)
    result = restore.pvf.Archive(image, env)
    restore.verify(archive, result, changes, names)
    require(result.raw(idx).replace(new, old) == raw, '祭坛提示回读失败')
    report = dict(source=SOURCE, sha256=hashlib.sha256(image).hexdigest(), path=TABLE, before=OLD, after=NEW)
    args.out.mkdir(parents=True, exist_ok=False)
    (args.out / 'Script.pvf').write_bytes(image)
    (args.out / 'report.json').write_text(json.dumps(report, indent=2, ensure_ascii=False) + '\n', encoding='utf-8')
    print('verified', report['sha256'])


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    for opt in ('source', 'key', 'profile', 'out'):
        parser.add_argument('--' + opt, type=Path, required=True)
    build(parser.parse_args())
