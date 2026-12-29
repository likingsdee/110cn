#!/usr/bin/env bash
set -euo pipefail
if [[ $# -lt 2 || $# -gt 3 ]]; then
  echo "用法: bash publish-client-update.sh <版本号,如 1.0.1> <待发布文件目录> [输出目录,默认 ./client-updates]" >&2
  echo "可选环境变量: PVF_BASE_FILES=基线1:基线2  DELTA_BUILDER_BIN=/path/to/DeltaBuilder" >&2
  exit 2
fi
command -v python3 >/dev/null || { echo '需要 Python 3。' >&2; exit 1; }
base=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
version="$1"
source_dir="$2"
target_dir="${3:-$base/client-updates}"

python3 - "$version" "$source_dir" "$target_dir" "$base" <<'PY'
import hashlib, json, os, re, shutil, subprocess, sys, tempfile

version, src_root, dst_root, script_base = (
    sys.argv[1],
    os.path.abspath(sys.argv[2]),
    os.path.abspath(sys.argv[3]),
    os.path.abspath(sys.argv[4]),
)
if not re.fullmatch(r'[A-Za-z0-9][A-Za-z0-9._-]{0,79}', version):
    raise SystemExit('版本号仅允许字母、数字、点、横线或下划线。')
if not os.path.isdir(src_root):
    raise SystemExit('源目录不存在: ' + src_root)

def allowed(rel):
    low = rel.lower()
    ext = os.path.splitext(low)[1]
    return (
        low in ('script.pvf', 'dnf.exe', 'sk.dat', 'dstr.dat', 'audio.xml',
                'soundpacks/sounds_char_wizard.npk', 'soundpacks/sounds_char_wizard_effect.npk')
        or ('/' not in low and ext == '.dll')
        or (low.startswith('imagepacks2/') and ext == '.npk')
    )

def hash_file(path):
    h = hashlib.sha256()
    size = 0
    with open(path, 'rb') as f:
        while chunk := f.read(1024 * 1024):
            h.update(chunk)
            size += len(chunk)
    return size, h.hexdigest().upper()

def resolve_delta_builder():
    candidates = []
    env_bin = os.environ.get('DELTA_BUILDER_BIN', '').strip()
    if env_bin:
        candidates.append(env_bin)
    candidates.extend([
        os.path.join(script_base, 'tools', 'delta-builder', 'DeltaBuilder'),
        os.path.join(script_base, 'tools', 'delta-builder', 'DeltaBuilder.exe'),
        os.path.join(script_base, 'tools', 'delta-builder', 'DeltaBuilder.dll'),
        os.path.join(script_base, 'DeltaBuilder', 'DeltaBuilder'),
    ])
    for cand in candidates:
        if not os.path.isfile(cand):
            continue
        if cand.lower().endswith('.dll'):
            if shutil.which('dotnet'):
                return ['dotnet', cand]
        elif os.access(cand, os.X_OK) or cand.lower().endswith('.exe'):
            return [cand]
    return None

def collect_pvf_bases(files_dir, current_manifest_path, target_sha):
    ordered = []
    seen = {target_sha.upper()}

    def add_base(path, known_sha=None):
        if len(ordered) >= 8 or not os.path.isfile(path):
            return
        sha = known_sha.upper() if known_sha else hash_file(path)[1]
        if sha in seen:
            return
        seen.add(sha)
        ordered.append((sha, path))

    if os.path.isfile(current_manifest_path):
        try:
            with open(current_manifest_path, 'r', encoding='utf-8') as f:
                prev = json.load(f)
            for item in prev.get('files', []):
                if str(item.get('path', '')).lower() == 'script.pvf':
                    prev_sha = str(item.get('sha256', '')).upper()
                    if re.fullmatch(r'[A-F0-9]{64}', prev_sha):
                        add_base(os.path.join(files_dir, prev_sha), prev_sha)
                    for d in item.get('deltas') or []:
                        base_sha = str(d.get('baseSha256', '')).upper()
                        if re.fullmatch(r'[A-F0-9]{64}', base_sha):
                            add_base(os.path.join(files_dir, base_sha), base_sha)
        except Exception as err:
            print('警告: 读取现有 manifest.json 历史基线失败，已跳过自动继承:', err, file=sys.stderr)

    extra_raw = os.environ.get('PVF_BASE_FILES', '').strip()
    if extra_raw:
        for raw_path in extra_raw.split(os.pathsep):
            raw_path = raw_path.strip()
            if raw_path:
                add_base(os.path.abspath(raw_path))
    return ordered

files_dir = os.path.join(dst_root, 'files')
os.makedirs(files_dir, exist_ok=True)
entries = []
for cur, _, names in os.walk(src_root):
    for name in sorted(names):
        full = os.path.join(cur, name)
        if not os.path.isfile(full):
            continue
        rel = os.path.relpath(full, src_root).replace('\\', '/')
        if not allowed(rel):
            print('跳过不在白名单内的文件:', rel)
            continue
        size, digest = hash_file(full)
        blob = os.path.join(files_dir, digest)
        if not os.path.exists(blob):
            tmp = blob + '.tmp'
            shutil.copy2(full, tmp)
            os.replace(tmp, blob)
        entries.append({'path': rel, 'size': size, 'sha256': digest})

if not entries:
    raise SystemExit('未在源目录找到可发布的客户端资源文件（如 Script.pvf / DNF.exe / ImagePacks2/*.npk）。')

pvf_entry = next((e for e in entries if e['path'].lower() == 'script.pvf'), None)
delta_count = 0
if pvf_entry is not None:
    bases = collect_pvf_bases(files_dir, os.path.join(dst_root, 'manifest.json'), pvf_entry['sha256'])
    builder_cmd = resolve_delta_builder()
    if bases and builder_cmd is None:
        print('提示: 未找到 DeltaBuilder，本次跳过 PVF 差分补丁生成（仅发布全量）。', file=sys.stderr)
    elif bases and builder_cmd is not None:
        target_blob = os.path.join(files_dir, pvf_entry['sha256'])
        deltas = []
        with tempfile.TemporaryDirectory(prefix='.delta-stage-', dir=dst_root) as stage:
            for idx, (base_sha, base_path) in enumerate(bases):
                patch_path = os.path.join(stage, f'delta-{idx}.bin')
                meta_path = os.path.join(stage, f'delta-{idx}.json')
                proc = subprocess.run(
                    builder_cmd + [base_path, target_blob, patch_path, meta_path],
                    capture_output=True,
                    text=True,
                )
                if proc.returncode == 3:
                    print(f'跳过基线 {base_sha[:12]}: 差分不小于全量文件')
                    continue
                if proc.returncode != 0:
                    raise SystemExit(
                        f'PVF 差分生成或校验失败 (基线 {base_sha[:12]}, rc={proc.returncode}): '
                        f'{proc.stdout.strip()} {proc.stderr.strip()}'
                    )
                with open(meta_path, 'r', encoding='utf-8') as mf:
                    delta_meta = json.load(mf)
                delta_sha = delta_meta['sha256'].upper()
                delta_blob = os.path.join(files_dir, delta_sha)
                if not os.path.exists(delta_blob):
                    tmp = delta_blob + '.tmp'
                    shutil.copy2(patch_path, tmp)
                    os.replace(tmp, delta_blob)
                deltas.append(delta_meta)
                print(f'已生成并校验 PVF 差分: {base_sha[:12]} -> {pvf_entry["sha256"][:12]} ({delta_meta["size"]} B)')
        if deltas:
            pvf_entry['deltas'] = deltas
            delta_count = len(deltas)

manifest = {
    'schema': 1,
    'profile': 's9a1-110cn-v1',
    'version': version,
    'files': sorted(entries, key=lambda item: item['path'].lower()),
}
tmp_manifest = os.path.join(dst_root, 'manifest.json.tmp')
with open(tmp_manifest, 'w', encoding='utf-8') as f:
    json.dump(manifest, f, ensure_ascii=False, indent=2)
os.replace(tmp_manifest, os.path.join(dst_root, 'manifest.json'))
print(f'已发布 110CN 更新版本 {version}，共 {len(entries)} 个文件（含 {delta_count} 个 PVF 差分补丁） -> {dst_root}')
PY
