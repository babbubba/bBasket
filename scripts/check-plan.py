"""Verify the Slice 01 task graph and requirement mappings using Python stdlib."""

from graphlib import TopologicalSorter
from pathlib import Path
import re


DOCS = Path(__file__).resolve().parents[1] / "docs"
EXECUTION = DOCS / "execution"


def rows(file, prefix):
    for line in file.read_text(encoding="utf-8").splitlines():
        if line.startswith(prefix):
            yield [cell.strip() for cell in line.strip("|").split("|")]


def require(condition, message):
    if not condition:
        raise ValueError(message)


def main():
    graph = {}
    requirements = {}
    for link, milestone, _, _, dependencies, *_ in rows(EXECUTION / "TASKBOARD.md", "| [T"):
        task, path, anchor = re.fullmatch(r"\[(T\d+)\]\(([^#]+)#(\w+)\)", link).groups()
        require(task not in graph and path == f"tasks/{milestone}.md", link)
        detail = (EXECUTION / path).read_text(encoding="utf-8")
        section = detail.split(f'<a id="{anchor}"></a>')[1].split('<a id="')[0]
        metadata = next(line for line in section.splitlines() if "dipendenze:" in line)
        graph[task] = set(re.findall(r"T\d+", dependencies))
        declared = metadata.split("dipendenze:")[1].split(";")[0]
        require(graph[task] == set(re.findall(r"T\d+", declared)), task + " dependencies")
        requirements[task] = set(re.findall(r"R-\d+", metadata))
    expected = {f"T{i:02}" for i in range(1, 37)}
    require(set(graph) == expected, "Task inventory")
    require(set(TopologicalSorter(graph).static_order()) == expected, "Unknown dependency")
    trace = list(rows(EXECUTION / "TRACEABILITY.md", "| R-"))
    req_ids = {f"R-{i:02}" for i in range(1, 15)}
    require(len(trace) == len(req_ids) and {r[0] for r in trace} == req_ids, "Requirements")
    require(set.union(*requirements.values()) == req_ids, "Task requirement IDs")
    for req, tasks, *_ in trace:
        require(set(tasks.split(",")) == {t for t in graph if req in requirements[t]}, req)
    board_gates = [row[0] for row in rows(EXECUTION / "TASKBOARD.md", "| G") if row[0] != "Gate"]
    canonical = [row[0].split()[0] for row in rows(DOCS / "spec/08-quality-release.md", "| G") if re.match(r"G\d", row[0])]
    require(board_gates == canonical and len(canonical) == 8, "Gate inventory")
    print("36 tasks, acyclic dependencies, 14 bidirectional requirements, 8 gates")


if __name__ == "__main__":
    main()
