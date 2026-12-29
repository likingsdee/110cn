"""为四小龙版客户端更新次元回廊提示及头像分母。幽暗岛直接读资源，无需改动。"""
from ispins_counts import build, render_version

BASE = '1dccd5b9c866bcefd8a1db855d02d57eb8ebe34d06bdb4353421806d0534dfeb'
EDITS = (
    *((rva, 'bb01000000', 'bb02000000') for rva in (0xE2D88B, 0xE2D991, 0xE2DA90)),
    *((rva, '41b901000000', '41b902000000') for rva in (0xE2D89C, 0xE2D9A2, 0xE2DAA1)),
    # 头像三个领主共用 r12d。最后一行格式化后恢复为 1，保留临时对象清理标志。
    (0xE2D0AF, '41bc01000000', '41bc02000000'),
    (0xE2D258, '0f1f840000000000', '41bc010000006690'),
)


def render(data, rollback=False):
    return render_version(data, rollback, BASE, EDITS)


if __name__ == '__main__':
    build(__doc__, render)
