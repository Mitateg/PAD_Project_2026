#!/usr/bin/env python3
"""Rezumatul testelor pentru pagina rulării din GitHub Actions.

Citește toate fișierele .trx produse de `dotnet test --logger trx`, adună contoarele,
scrie un tabel în $GITHUB_STEP_SUMMARY și listează testele picate.

Iese cu cod 1 dacă:
  - nu există niciun .trx (testele nici n-au pornit), sau
  - s-au executat mai puține teste decât MIN_TESTS (un proiect de teste a ieșit din soluție).

NU decide el dacă testele au trecut: de asta se ocupă `dotnet test`, care iese cu cod != 0
la orice test picat. Scriptul doar raportează și păzește numărul de teste.

Utilizare: python3 test-summary.py <director-cu-trx>
"""

import os
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

NS = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}
COUNTERS = ("total", "executed", "passed", "failed", "error", "timeout", "notExecuted")


def read_trx(path: Path):
    root = ET.parse(path).getroot()
    counters = root.find("t:ResultSummary/t:Counters", NS)
    counts = {k: int(counters.get(k, 0)) if counters is not None else 0 for k in COUNTERS}
    failed = [
        r.get("testName", "?")
        for r in root.iterfind("t:Results/t:UnitTestResult", NS)
        if r.get("outcome") in ("Failed", "Error", "Timeout")
    ]
    return counts, failed


def main() -> int:
    if len(sys.argv) != 2:
        print(__doc__)
        return 2

    results_dir = Path(sys.argv[1])
    files = sorted(results_dir.rglob("*.trx")) if results_dir.is_dir() else []
    min_tests = int(os.environ.get("MIN_TESTS", "0"))

    lines = ["## Teste", ""]
    problems = []

    if not files:
        problems.append(f"Niciun fișier .trx în `{results_dir}`: testele nu au rulat.")
        totals = {k: 0 for k in COUNTERS}
        failed = []
    else:
        totals = {k: 0 for k in COUNTERS}
        failed = []
        lines += ["| Fișier | Executate | Trecute | Picate |", "|---|---:|---:|---:|"]
        for f in files:
            counts, names = read_trx(f)
            for k in COUNTERS:
                totals[k] += counts[k]
            failed += names
            lines.append(f"| `{f.name}` | {counts['executed']} | {counts['passed']} | {counts['failed']} |")
        lines.append(
            f"| **Total** | **{totals['executed']}** | **{totals['passed']}** | **{totals['failed']}** |"
        )
        lines.append("")

    if failed:
        lines += ["### Picate", ""] + [f"- `{n}`" for n in failed] + [""]

    if files and totals["executed"] < min_tests:
        problems.append(
            f"S-au executat {totals['executed']} teste, minimul este {min_tests} (MIN_TESTS în ci.yml). "
            "Verifică dacă un proiect de teste a ieșit din PAD.sln."
        )

    for p in problems:
        lines.append(f"> **Eroare:** {p}")
        print(f"::error::{p}")

    text = "\n".join(lines) + "\n"
    print(text)
    summary = os.environ.get("GITHUB_STEP_SUMMARY")
    if summary:
        with open(summary, "a", encoding="utf-8") as fh:
            fh.write(text)

    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
