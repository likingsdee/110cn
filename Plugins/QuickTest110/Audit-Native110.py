import argparse
import hashlib
import json
import mmap
import re
import struct
from pathlib import Path
import capstone

EXPECTED_SHA256 = "e33229fd15b3e331ac95d8add33f40bd8aaefa9392c4bfb5173e51de164de22b"
EXPECTED_IMAGE_BASE = 0x140000000

def main():
    p = argparse.ArgumentParser(description="Static PE audit for DNF110QuickTest hooks and offsets")
    p.add_argument("--image", required=True, help="Path to 110CN DNF.exe")
    p.add_argument("--out", required=True, help="Output JSON report path")
    p.add_argument("--source", default=None, help="Optional path to quicktest110.c to cross-check embedded signatures")
    a = p.parse_args()

    path = Path(a.image)
    with path.open("rb") as f:
        digest = hashlib.file_digest(f, "sha256").hexdigest()
    assert digest == EXPECTED_SHA256, f"Unexpected 110CN DNF.exe SHA256: {digest}"

    with path.open("rb") as f, mmap.mmap(f.fileno(), 0, access=mmap.ACCESS_READ) as data:
        pe = struct.unpack_from("<I", data, 0x3c)[0]
        assert data[pe:pe+4] == b"PE\0\0"
        nsec, opt = struct.unpack_from("<HH", data, pe + 6)[0], struct.unpack_from("<H", data, pe + 20)[0]
        base = struct.unpack_from("<Q", data, pe + 24 + 24)[0]
        size_img = struct.unpack_from("<I", data, pe + 24 + 56)[0]
        assert base == EXPECTED_IMAGE_BASE and size_img >= 0xde11000
        sections = []
        for i in range(nsec):
            off = pe + 24 + opt + i * 40
            vsize, rva, rsize, raw = struct.unpack_from("<IIII", data, off + 8)
            sections.append((rva, vsize, rsize, raw))

        def read(rva, size):
            for start, vsize, rsize, raw in sections:
                if start <= rva and rva + size <= start + rsize:
                    return data[raw + rva - start:raw + rva - start + size]
            raise ValueError(f"RVA has no disk bytes: 0x{rva:x}")

        u32 = lambda r: struct.unpack_from("<I", read(r, 4), 0)[0]
        u64 = lambda r: struct.unpack_from("<Q", read(r, 8), 0)[0]
        md = capstone.Cs(capstone.CS_ARCH_X86, capstone.CS_MODE_64)

        def check_call(at, target):
            b = read(at, 5)
            assert b[0] == 0xe8, f"Expected CALL at 0x{at:x}"
            actual = at + 5 + struct.unpack_from("<i", b, 1)[0]
            assert actual == target, f"Call at 0x{at:x} targets 0x{actual:x}, expected 0x{target:x}"

        # 1. Verify ordinary and isolated hook sites preserve complete non-relative instructions.
        hooks = [
            ("SceneMgr::Update", 0x45ce0f0, 6, "405556574154", ["push", "push", "push", "push"]),
            ("KeyboardUpdate", 0x5bca370, 6, "40574883EC30", ["push", "sub"]),
            ("KeyboardSample", 0x5bca470, 8, "BA00010000FF5048", ["mov", "call"]),
            ("Monster::SetHp", 0x493a440, 5, "4053555657", ["push", "push", "push", "push"]),
            ("Player::SetHp", 0x47fb4f0, 5, "48895C2408", ["mov"]),
            ("DungeonMoveSpeed", 0x5d4aef0, 8, "660F6E8164010000", ["movd"]),
            ("TownRefreshSpeed", 0x474de70, 5, "48895C2408", ["mov"]),
            ("Isolated Bakal N587 committed row", 0x39abf63, 5, "E8483EE6FF", ["call"]),
            ("Isolated Bakal final 0x290 timeline callback", 0x120ca30, 6, "40534883EC20", ["push", "sub"]),
        ]
        check_call(0x39abf63, 0x380fdb0)
        hook_report = []
        for name, rva, sz, hexbytes, expected_mnemonics in hooks:
            raw = read(rva, sz)
            assert raw == bytes.fromhex(hexbytes), f"Hook {name} mismatch at 0x{rva:x}: {raw.hex()}"
            insns = list(md.disasm(raw, base + rva))
            assert sum(i.size for i in insns) == sz, f"Hook {name} split instruction at 0x{rva:x}"
            assert [i.mnemonic for i in insns] == expected_mnemonics, f"Hook {name} mnemonics mismatch: {[i.mnemonic for i in insns]}"
            hook_report.append({"Name": name, "RVA": hex(rva), "Size": sz, "Bytes": hexbytes})

        # Verify the native SDK-free packet serializer and variant state setter calls.
        for at, target in [(0x2b67053, 0x591d3c0), (0x2b6705e, 0x591da00),
                           (0x2b6707e, 0x591e860), (0x2b67083, 0x591e6f0)]:
            check_call(at, target)
        for at, target in [(0x2b661bc, 0x2b671a0), (0x37ec03c, 0x37ecca0), (0x2408e3c, 0x2409f60),
                           (0x2b6525b, 0x2b671a0), (0x37eb7bb, 0x37ecca0), (0x240824b, 0x2409f60)]:
            raw = read(at, 5)
            assert raw[0] == 0xe9 and at + 5 + struct.unpack_from("<i", raw, 1)[0] == target

        # 2. Verify KeyboardSample surrounding register setup (RCX=[rdi+0x1140], R8=rdi+0xd38, EDX=0x100, vslot 0x48)
        assert read(0x5bca45f, 25) == bytes.fromhex("488B8F40110000488B014C8D87380D0000BA00010000FF5048")
        # Acquire + Poll right before GetDeviceState
        assert read(0x5bca43a, 17) == bytes.fromhex("488B8F40110000488B01FF503885C0782D")
        assert read(0x5bca44b, 20) == bytes.fromhex("488B8F40110000488B01FF90C800000085C07819")

        # 3. Verify WinMain per-frame call to SceneMgr::Update (0x45ce0f0 via vtable+0x10), Scene::GetMode (0x45d09c0) & SceneMgr global 0xb47b0f8
        assert read(0x45d09c0, 6) == bytes.fromhex("40534883EC20")
        assert read(0x59a371d, 18) == bytes.fromhex("488B0DD479AD05488B01488D542448FF5010")
        assert 0x59a3724 + struct.unpack_from("<i", read(0x59a3720, 4), 0)[0] == 0xb47b0f8
        assert u64(0x84b8290 + 0x10) == base + 0x45ce0f0
        assert 0x45c9712 + struct.unpack_from("<i", read(0x45c970e, 4), 0)[0] == 0xb47b0f8
        check_call(0x45c971c, 0x45d1420)
        check_call(0x45c9747, 0x49566b0)
        check_call(0x45c9765, 0x4956610)

        # 4. Verify LocalPlayer battlefield entity getter 0x4a3fc70 (weak_ptr 0xbd76828/0xbd76830, fallback 0xbd76810/0xbd76818)
        assert read(0x4a3fc70, 17) == bytes.fromhex("488B0DB16B33074533C9488B15AF6B3307")
        assert 0x4a3fc77 + struct.unpack_from("<i", read(0x4a3fc73, 4), 0)[0] == 0xbd76828
        assert 0x4a3fc81 + struct.unpack_from("<i", read(0x4a3fc7d, 4), 0)[0] == 0xbd76830
        assert 0x4a3fcc8 + struct.unpack_from("<i", read(0x4a3fcc4, 4), 0)[0] == 0xbd76810
        assert 0x4a3fcd4 + struct.unpack_from("<i", read(0x4a3fcd0, 4), 0)[0] == 0xbd76818

        # 5. Verify Enemy target team getter (vslot 0x9e8 -> 0x48e0140) & IsEnemy (vslot 0xa18 -> 0x48e18f0)
        assert read(0x48e0140, 7) == bytes.fromhex("8B81400E0000C3")
        assert read(0x48e196e, 12) == bytes.fromhex("498D429C4883F863770EB201")
        assert read(0x4723310, 14) == bytes.fromhex("8B813401000023C23BC20F94C0C3")
        assert read(0x20469e0, 7) == bytes.fromhex("8B8134010000C3")
        assert read(0x20c9a0, 7) == bytes.fromhex("8B813C010000C3")
        assert read(0x47aab90, 11) == bytes.fromhex("80B9B8410000010F94C0C3")
        assert read(0x47a59b0, 16) == bytes.fromhex("4883EC28488B01FF9098110000488B00")
        assert read(0x47a59f0, 16) == bytes.fromhex("4883EC28488B01BA03000000FF904811")

        # 6. Verify SetHp_B (0x50436c0) tail-jumps to Monster::SetHp (0x493a440)
        jmp_b = read(0x50437d4, 5)
        assert jmp_b[0] == 0xe9 and 0x50437d9 + struct.unpack_from("<i", jmp_b, 1)[0] == 0x493a440

        # 7. Verify actor vtables across .rdata (slot 0x9e8=TeamGetter, 0xa18=IsEnemy, 0x9f0=IsDead, 0xb60=GetHp, 0xb68=GetMaxHp)
        rdata_start, rdata_size = 0x07468000, 0x03b94368
        rdata = read(rdata_start, rdata_size)
        needle = struct.pack("<Q", base + 0x48e18f0)
        pos = -1
        ordinary_a = ordinary_b = custom_boss = player_proxy = 0
        while True:
            pos = rdata.find(needle, pos + 1)
            if pos < 0:
                break
            vt = rdata_start + pos - 0xa18
            if vt < rdata_start + 8:
                continue
            if u64(vt + 0x9e8) != base + 0x48e0140:
                continue
            if u64(vt + 0x80) != base + 0x4723310 or u64(vt + 0x88) != base + 0x20469e0:
                continue
            if u64(vt + 0x9f0) != base + 0x47aab90:
                continue
            if u64(vt + 0xb60) != base + 0x47a59b0 or u64(vt + 0xb68) != base + 0x47a59f0:
                continue
            sethp = u64(vt + 0xb58) - base
            keyfn = u64(vt + 0xf8) - base
            if sethp == 0x493a440 and keyfn == 0x20c9a0:
                ordinary_a += 1
            elif sethp == 0x50436c0 and keyfn == 0x20c9a0:
                ordinary_b += 1
            elif sethp == 0x47fb4f0 and keyfn == 0x485aa70:
                player_proxy += 1
            elif keyfn == 0x20c9a0:
                custom_boss += 1
        assert ordinary_a == 249, f"Expected 249 ordinary_a vtables, got {ordinary_a}"
        assert ordinary_b == 183, f"Expected 183 ordinary_b vtables, got {ordinary_b}"
        assert player_proxy == 15, f"Expected 15 player/proxy vtables, got {player_proxy}"
        assert custom_boss >= 15, f"Expected >=15 custom boss vtables, got {custom_boss}"

        # 8. Verify TownActor local weak_ptr globals (0xbd76840 / 0xbd76848) & +0xf24 speed scalar
        assert 0x4750726 + struct.unpack_from("<i", read(0x4750722, 4), 0)[0] == 0xbd76840
        assert 0x4750745 + struct.unpack_from("<i", read(0x4750741, 4), 0)[0] == 0xbd76848
        assert read(0x474de93, 8) == bytes.fromhex("F30F108B240F0000")

        # 9. Verify Chat manager global 0xb498eb8, offset +0x90, pages +0x480, color 0x8e67240 = 0xff9bc8e6, entry 0x4b0d5f0
        assert 0x3cbbb3e + struct.unpack_from("<i", read(0x3cbbb3a, 4), 0)[0] == 0xb498eb8
        check_call(0x3cbbb3e, 0x522f790)
        assert read(0x522f790, 8) == bytes.fromhex("488B8190000000C3")
        check_call(0x3cbbb70, 0x4b0d5f0)
        assert u32(0x8e67240) == 0xff9bc8e6
        assert read(0x4b0d49b, 7) == bytes.fromhex("488B8F80040000")

        # 10. Optional cross-check of embedded signatures in quicktest110.c
        src_sigs = []
        if a.source:
            src = Path(a.source).read_text(encoding="utf-8")
            for rva_s, hex_s in re.findall(r'\{0x([0-9a-fA-F]+),"([0-9A-Fa-f]+)"\}', src):
                rva = int(rva_s, 16)
                exp = bytes.fromhex(hex_s)
                act = read(rva, len(exp))
                assert act == exp, f"Source signature mismatch at 0x{rva:x}: got {act.hex()}, expected {hex_s}"
                src_sigs.append({"RVA": hex(rva), "Bytes": hex_s.upper()})

    report = {
        "StaticAudit": "PASS",
        "ImageSHA256": digest,
        "Hooks": hook_report,
        "ActorVtables": {
            "OrdinaryMonsterA_493a440": ordinary_a,
            "OrdinaryMonsterB_50436c0": ordinary_b,
            "CustomBossOverrides": custom_boss,
            "PlayerAndProxy_47fb4f0": player_proxy,
        },
        "SourceSignaturesVerified": len(src_sigs),
    }
    Path(a.out).parent.mkdir(parents=True, exist_ok=True)
    Path(a.out).write_text(json.dumps(report, indent=2), encoding="utf-8")
    print(json.dumps(report, indent=2))

if __name__ == "__main__":
    main()
