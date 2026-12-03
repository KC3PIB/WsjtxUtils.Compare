"""Recompute report counts and paired SNR from an exported CSV."""

import argparse
import csv
import json
import re
from collections import Counter, defaultdict
from pathlib import Path
from statistics import median


def check_export(directory):
    html = (directory / "report.html").read_text(encoding="utf-8")
    payload = re.search(r'<script id="chart-payload" type="application/json">(.*?)</script>', html, re.S)
    counts = Counter()
    eligible = defaultdict(list)
    flagged = Counter()

    with (directory / "receptions-v1.csv").open(encoding="utf-8", newline="") as stream:
        for row in csv.DictReader(stream, strict=True):
            group = (row["Band"], row["Mode"])
            outcome = row["Outcome"]
            counts[group, outcome] += 1
            if outcome == "Both":
                delta = int(row["BSnrDb"]) - int(row["ASnrDb"])
                assert float(row["SnrDeltaDb"]) == delta, row["SlotUtc"]
                flagged[group] += row["ALowConfidence"] == "true" or row["BLowConfidence"] == "true"
                if row["UsedForPairedSnr"] == "true":
                    eligible[group].append(delta)
            else:
                assert outcome in ("AOnly", "BOnly"), outcome
                assert row["UsedForPairedSnr"] == "false", row["SlotUtc"]
                assert row["SnrDeltaDb"] == "", row["SlotUtc"]

    for series in json.loads(payload[1])["series"] if payload else []:
        group = (series["band"], series["mode"])
        for outcome, field in (("Both", "both"), ("AOnly", "onlyA"), ("BOnly", "onlyB")):
            assert counts.pop((group, outcome), 0) == sum(b[field] for b in series["time"]), (group, outcome)
        assert flagged[group] == sum(b["flaggedPairs"] for b in series["time"]), group
        samples = eligible[group]
        assert len(samples) == sum(series["outcomes"].values()), group
        assert (median(samples) if samples else None) == series["medianDelta"], group
    assert not counts, counts
    return sum(map(len, eligible.values()))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("session", type=Path)
    parser.add_argument("--expected-pairs", type=int)
    args = parser.parse_args()
    checked = check_export(args.session)
    if args.expected_pairs is not None:
        assert checked == args.expected_pairs, (checked, args.expected_pairs)
    print(f"Report and CSV agree for {checked:,} eligible paired SNR samples.")
