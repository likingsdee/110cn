"""从文档模板同步 Forgejo 副本，并检查正文、元数据和相对链接漂移。"""

import argparse
import json
import os
from pathlib import Path
import re
import sys
from urllib.parse import quote, unquote, urlsplit, urlunsplit


TEMPLATES = (
    ("Docs/Templates/PullRequest.md", ".forgejo/PULL_REQUEST_TEMPLATE.md", ""),
    (
        "Docs/Templates/FeatureTask.md",
        ".forgejo/ISSUE_TEMPLATE/feature.md",
        "---\nname: 功能任务\nabout: 小功能、客户端已有功能补齐或新规则，明确依赖与实际验收\ntitle: '[模块] '\n---\n\n",
    ),
    (
        "Docs/Templates/BugReport.md",
        ".forgejo/ISSUE_TEMPLATE/bug.md",
        "---\nname: 缺陷报告\nabout: 现有功能异常或回归，提供具体复现和实际结果\ntitle: '[模块] '\n---\n\n",
    ),
)
# 当前模板使用行内 Markdown 链接；支持尖括号路径、标题及 URL 编码。
LINK = re.compile(r"(?<!!)(\[[^\]\n]*\]\()(<[^>\n]*>|[^\s)\n]+)((?:[ \t]+[\"'][^\n]*?[\"'])?\))")


def render_template(root, source, target, frontmatter):
    source_path = root / source
    target_path = root / target
    body = source_path.read_text(encoding="utf-8-sig")

    def rebase_link(match):
        raw = match[2]
        angled = raw.startswith("<")
        value = raw[1:-1] if angled else raw
        url = urlsplit(value)
        if url.scheme or url.netloc or not url.path or url.path.startswith("/"):
            return match[0]
        resolved = (source_path.parent / unquote(url.path)).resolve()
        if not resolved.is_relative_to(root) or not resolved.is_file():
            raise ValueError("文档模板含不存在或越出仓库的相对链接")
        relative = Path(os.path.relpath(resolved, target_path.parent)).as_posix()
        replacement = urlunsplit(("", "", quote(relative, safe="/._-"), url.query, url.fragment))
        if angled:
            replacement = "<" + replacement + ">"
        return match[1] + replacement + match[3]

    body = LINK.sub(rebase_link, body)
    canonical = Path(os.path.relpath(source_path, target_path.parent)).as_posix()
    marker = "<!-- 由 " + canonical + " 生成；修改文档模板后运行 python Tool/Check-Templates.py --write。 -->\n\n"
    return frontmatter + marker + body.rstrip() + "\n"


def check_templates(root, write=False):
    root = root.resolve()
    findings = []
    updated = []
    for source, target, frontmatter in TEMPLATES:
        try:
            expected = render_template(root, source, target, frontmatter)
        except (OSError, ValueError):
            findings.append({"Path": source, "Rule": "Missing canonical template or invalid relative link"})
            continue
        target_path = root / target
        actual = target_path.read_text(encoding="utf-8-sig") if target_path.is_file() else None
        if actual == expected:
            continue
        if write:
            target_path.parent.mkdir(parents=True, exist_ok=True)
            target_path.write_text(expected, encoding="utf-8", newline="\n")
            updated.append(target)
        else:
            findings.append({"Path": target, "Rule": "Forgejo template drift", "Canonical": source})
    return {"TemplatesChecked": len(TEMPLATES), "Passed": not findings, "Updated": updated, "Findings": findings}


def main():
    parser = argparse.ArgumentParser(description="校验 Forgejo 模板；--write 从 Docs/Templates 重新生成")
    parser.add_argument("--root", type=Path, default=Path(__file__).resolve().parents[1])
    parser.add_argument("--write", action="store_true", help="同步平台副本，保留文档模板为唯一来源")
    args = parser.parse_args()
    report = check_templates(args.root, args.write)
    print(json.dumps(report, ensure_ascii=False, indent=2))
    return 0 if report["Passed"] else 1


if __name__ == "__main__":
    sys.exit(main())
