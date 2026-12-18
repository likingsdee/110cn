from pathlib import Path
import argparse
import hashlib
import json
import os
import re
import shutil
import subprocess
import sys

parser = argparse.ArgumentParser(description="Check candidate file boundaries without printing sensitive values")
parser.add_argument("--root", type=Path, default=Path(__file__).resolve().parents[1])
args = parser.parse_args()
root = args.root.resolve()
paths = None
if (root / ".git").exists() and shutil.which("git"):
    result = subprocess.run(["git", "-C", str(root), "-c", "core.quotepath=false", "ls-files", "--cached", "--others", "--exclude-standard", "-z"], capture_output=True)
    if result.returncode == 0:
        paths = sorted(set(result.stdout.decode("utf-8").strip("\0").split("\0")))
if paths is None:
    non_git_skip_dirs = {
        ".git", ".vs", "artifacts", "runtime", "Work", "bin", "obj", "dist", "__pycache__",
        "LegacyEntries", "private-inputs", "private-client", "private-launcher", "private-evidence",
        "Handoff", "client-start", "LocalTools", "logs",
    }
    non_git_skip_files = {"Server/Data/Pvf/Script.pvf", "Server/config/local.json"}
    collected = []
    for dirpath, dirnames, filenames in os.walk(root):
        dirnames[:] = [d for d in dirnames if d not in non_git_skip_dirs]
        for fname in filenames:
            if fname == "local.json" or fname.endswith(".local.json"):
                continue
            rel = (Path(dirpath) / fname).relative_to(root).as_posix()
            if rel in non_git_skip_files:
                continue
            collected.append(rel)
    paths = sorted(set(collected))
findings = []
approved_resources = {
    "Server/Data/channel_info.etc",
    "Server/Data/Pvf/sk.dat",
    "Server/Data/Pvf/Client100Profile.json",
}
external_resources = {"Server/Data/Pvf/Script.pvf"}
manifest = json.loads((root / "Server/Data/resource-manifest.json").read_text(encoding="utf-8"))
resource_rows = {"Server/Data/" + row["Path"]: row for row in manifest["Files"]}
if (manifest.get("Schema") != 1
        or manifest.get("Distribution") != "SourceRepositoryWithExternalPvf"
        or len(manifest["Files"]) != 4
        or set(resource_rows) != approved_resources | external_resources
        or any(row.get("IncludedInGit") is not (relative in approved_resources)
               for relative, row in resource_rows.items())
        or any(type(row.get("Bytes")) is not int or row["Bytes"] <= 0
               or not isinstance(row.get("SHA256"), str)
               or re.fullmatch(r"[A-Fa-f0-9]{64}", row["SHA256"]) is None
               for row in resource_rows.values())):
    raise SystemExit("Invalid resource distribution manifest")
for relative, row in resource_rows.items():
    if relative in external_resources:
        continue  # Local PVF is user-editable and is never a public input.
    path = root / relative
    if relative not in paths or not path.is_file():
        findings.append({"Path": relative, "Rule": "Required bundled resource missing or not included by Git"})
        continue
    with path.open("rb") as stream:
        actual_hash = hashlib.file_digest(stream, "sha256").hexdigest().upper()
    if path.stat().st_size != row["Bytes"] or actual_hash != row["SHA256"]:
        findings.append({"Path": relative, "Rule": "Bundled resource size/SHA256 mismatch"})
blocked_suffixes = {".exe", ".dll", ".pvf", ".npk", ".pcap", ".pcapng", ".dmp", ".dump", ".etl", ".db", ".sqlite", ".sqlite3", ".bundle", ".zip", ".7z", ".pem", ".key"}
blocked_segments = {".git", "artifacts", "runtime", "Work", "LegacyEntries", "private-inputs", "private-client", "private-launcher", "private-evidence", "Handoff"}
blocked_names = {"Client100Profile.json", "local.json", "PRIVATE_HANDOFF.md"}
for relative in paths:
    if not relative:
        continue
    if relative in external_resources:
        findings.append({"Path": relative, "Rule": "External PVF must not be included by Git"})
        continue
    path = root / relative
    if not path.is_file():
        findings.append({"Path": relative, "Rule": "Tracked file is missing"})
        continue
    if relative in approved_resources:
        continue  # Only the maintainer-designated three files; never print profile contents.
    if relative.startswith("Server/Data/") and relative not in {
        "Server/Data/README.md", "Server/Data/resource-manifest.json"
    }:
        findings.append({"Path": relative, "Rule": "Unapproved Data resource"})
    if path.suffix.lower() in blocked_suffixes or any(part in blocked_segments for part in Path(relative).parts) or path.name in blocked_names:
        findings.append({"Path": relative, "Rule": "Forbidden publication path"})
    text = path.read_bytes().decode("utf-8", errors="replace")
    rules = {
        "Actual private key block": r"-----BEGIN (?:RSA |EC |OPENSSH |ENCRYPTED )?PRIVATE KEY-----[\s\S]{30,}?-----END",
        "Machine user path": r"[A-Z]:[\\/]Users[\\/][^\s\"']+",
        "Private resource masterKey value": r'"masterKey"\s*:\s*"[A-Za-z0-9+/=]{16,}"',
        "Credential token": r"(?:gh[pousr]_[A-Za-z0-9]{30,}|sk-[A-Za-z0-9]{30,})",
    }
    for name, pattern in rules.items():
        if re.search(pattern, text):
            findings.append({"Path": relative, "Rule": name})
    if path.suffix == ".md":
        for target in re.findall(r"(?<!!)\[[^\]]+\]\(([^)]+)\)", text):
            if target.startswith(("http:", "https:", "#", "mailto:")):
                continue
            target = target.split("#", 1)[0]
            if target and not (path.parent / target).is_file():
                findings.append({"Path": relative, "Rule": "Missing Markdown target", "Target": target})
samples = json.loads((root / "Server/tests/Serve100.Tests/Fixtures/PublicSamples.json").read_text(encoding="utf-8"))
if samples.get("SchemaVersion") != 2 or samples.get("Captures") != [] or any(row.get("Origin") != "Synthetic" for row in samples["Samples"]):
    findings.append({"Path": "PublicSamples.json", "Rule": "Public sample provenance must remain independently synthetic"})
template_result = subprocess.run([sys.executable, str(root / "Tool/Check-Templates.py"), "--root", str(root)], capture_output=True, text=True, encoding="utf-8")
templates_checked = 0
try:
    template_report = json.loads(template_result.stdout)
    templates_checked = template_report["TemplatesChecked"]
    findings.extend(template_report["Findings"])
    if template_result.returncode != (0 if template_report["Passed"] else 1):
        raise ValueError("Unexpected template checker exit status")
except (ValueError, KeyError, TypeError):
    findings.append({"Path": "Tool/Check-Templates.py", "Rule": "Template checker could not complete"})
print(json.dumps({"FilesChecked": len(paths), "TemplatesChecked": templates_checked, "Passed": not findings, "Findings": findings}, ensure_ascii=False, indent=2))
sys.exit(1 if findings else 0)
