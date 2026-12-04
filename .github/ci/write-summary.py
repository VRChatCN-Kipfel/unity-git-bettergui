"""Write a CI summary and stage only test/coverage reports, never activation logs."""
import base64
import os
from pathlib import Path
import shutil
import xml.etree.ElementTree as ET

version = os.environ["UNITY_VERSION"]
stage = Path("ci-report")
stage.mkdir(exist_ok=True)
report = Path("CodeCoverage/Report")
if report.is_dir():
    shutil.copytree(report, stage / "coverage-report", dirs_exist_ok=True)

lines = []
badges = sorted(report.glob("**/*badge*.svg"))
if not badges:
    badges = sorted(report.glob("**/*.svg"))
if badges:
    badge = next((p for p in badges if "linecoverage" in p.name.lower()), badges[0])
    if badge.stat().st_size <= 24_000:
        data = base64.b64encode(badge.read_bytes()).decode("ascii")
        lines += [f'![覆盖率预览](data:image/svg+xml;base64,{data})', "",
                  "*SVG 预览可能被 GitHub 过滤；原始图形包含在下方报告附件中。*", ""]

lines += [f"## Unity {version}", "", "| 检查 | 结果 |", "| --- | --- |"]
results = sorted(Path("artifacts").glob("*-results.xml"))
if not results:
    lines.append("| 测试 | 没有测试结果文件，不能判定通过 |")
for path in results:
    root = ET.parse(path).getroot()
    shutil.copy2(path, stage / path.name)
    lines.append(f'| {path.stem} | {root.get("result", "未知")}：'
                 f'{root.get("passed", "?")}/{root.get("total", "?")} 通过，'
                 f'{root.get("failed", "?")} 失败，{root.get("skipped", "?")} 跳过 |')

coverage_files = sorted(Path("CodeCoverage").glob("**/TestCoverageResults_*.xml"))
if coverage_files:
    # Keep raw sessions for inspection. Do not sum overlapping coverage sessions.
    raw = stage / "coverage-data"
    raw.mkdir(exist_ok=True)
    for index, path in enumerate(coverage_files):
        shutil.copy2(path, raw / f"session-{index}.xml")
    if len(coverage_files) == 1:
        summary = ET.parse(coverage_files[0]).getroot().find("Summary")
        if summary is not None:
            for label, visited, total in (("序列点覆盖率", "visitedSequencePoints", "numSequencePoints"),
                                          ("分支覆盖率", "visitedBranchPoints", "numBranchPoints")):
                numerator = int(summary.get(visited, "0"))
                denominator = int(summary.get(total, "0"))
                percent = f"{100 * numerator / denominator:.2f}%" if denominator else "不适用"
                lines.append(f"| {label} | {percent}（{numerator}/{denominator}） |")
    else:
        lines.append("| 覆盖率 | 多个采集文件，见完整报告；不直接累加重叠数据 |")
else:
    lines.append("| 覆盖率 | 未找到采集文件 |")

lines += ["", "覆盖率统计范围沿用当前 GameCI 配置，不代表整个插件的验证完整度。", ""]
url = os.environ.get("REPORT_URL", "")
if url:
    lines += [f"[下载完整覆盖率报告、SVG 和测试结果]({url})", ""]
text = "\n".join(lines)
(stage / "summary.md").write_text(text, encoding="utf-8")
if os.environ.get("GITHUB_STEP_SUMMARY"):
    with open(os.environ["GITHUB_STEP_SUMMARY"], "a", encoding="utf-8") as output:
        output.write(text)
