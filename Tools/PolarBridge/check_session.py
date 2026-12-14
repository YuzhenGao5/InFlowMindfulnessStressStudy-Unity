"""Read-only audit of completed InFlow Polar files, with no BLE or third-party dependencies."""
import argparse
from bisect import bisect_right
from collections import Counter
import csv
from datetime import datetime
from pathlib import Path
import re
import sys


def rows(path):
    with path.open(encoding="utf-8-sig", newline="") as source:
        for r in csv.DictReader(source):
            if None in r or None in r.values():
                raise ValueError(f"Incomplete CSV row in {path.name}")
            yield r


def audit(path):
    # All times are UTC in the same .NET round-trip representation. Compare the
    # strings to preserve the seventh fractional digit of the Unity event log.
    suffix = path.name[len("polar-"):]
    key = suffix[:-4].split("-segment-")[0]
    status = list(rows(path.with_name("polar-status-" + suffix)))
    start = status[0]["status_utc"]
    stop = status[-1]["status_utc"] if status[-1]["event"] == "recording_end" else None
    rest = next((s["status_utc"] for s in status if s["event"] == "inter_round_rest"), None)
    visit = list(rows(path.with_name("visit-" + key + ".csv")))
    expected = visit[0]
    events = [(r["utc"], r["stage"], r["details"]) for r in visit
              if r["event"] in ("stage", "rating") and start <= r["utc"] and
              (not stop or r["utc"] < stop) and (not rest or r["utc"] < rest)]
    if rest:
        events.append((rest, "inter_round_rest", ""))
    times = [e[0] for e in events]
    if times != sorted(times):
        raise ValueError("Check host clock changes in visit log")
    cue = ""
    markers = []
    for utc, stage, details in events:
        if stage == "cue_start":
            cue = re.match(r"cycle=(\d+)", details)[1]
        elif stage in ("meditation_start", "meditation_end", "cue_missed", "inter_round_rest", "phase_restored"):
            cue = ""
        markers.append((utc, stage, cue))

    counts, issues = Counter(), Counter()
    sessions, phases, cycles = set(), set(), set()
    prev, first, previous_device, previous_session = None, None, None, None
    longest = 0
    for r in rows(path):
        if any(r[k] != expected[k] for k in
               ("participant_code", "visit", "attempt_id", "stress_condition", "direction", "task_form")):
            issues["visit_mismatch"] += 1
        if r["segment"] != status[0]["segment"]:
            issues["segment_mismatch"] += 1
        t = r["sample_utc"]
        if t < start or (stop and t >= stop) or t > r["host_received_utc"]:
            issues["time_out_of_range"] += 1
        i = bisect_right(times, t)
        label = markers[i-1] if i else ("", "", "")
        if (r["event_utc"], r["event_stage"], r["cue_cycle"]) != label:
            issues["label_mismatch"] += 1
        counts[r["tag"]] += 1
        if r["tag"] == "HR":
            if not r["hr_bpm"] or r["ppg0"]:
                issues["hr_columns"] += 1
            continue
        if r["tag"] != "PPG" or r["hr_bpm"] or not all(r[k] for k in ("ppg0", "ppg1", "ppg2", "ambient")):
            issues["ppg_columns"] += 1
            continue
        sessions.add(r["ble_session"])
        phases.add(r["phase"])
        if r["cue_cycle"]:
            cycles.add(r["cue_cycle"])
        when = datetime.fromisoformat(t)
        device = int(r["device_sample_ns"])
        if prev is not None:
            if when <= prev:
                issues["host_time_not_increasing"] += 1
            if previous_session == r["ble_session"] and device <= previous_device:
                issues["device_time_not_increasing"] += 1
            longest = max(longest, (when-prev).total_seconds())
        else:
            first = when
        prev, previous_session, previous_device = when, r["ble_session"], device
        if int(r["missing_before"]):
            issues["frame_gap_or_reset"] += 1
    if not stop:
        issues["no_final_summary"] += 1
    else:
        longest = max(longest, ((first or datetime.fromisoformat(stop))-datetime.fromisoformat(start)).total_seconds())
        if prev:
            longest = max(longest, (datetime.fromisoformat(stop)-prev).total_seconds())
        if any(counts[k] != int(status[-1][col]) for k, col in (("PPG", "ppg_samples"), ("HR", "hr_readings"))):
            issues["count_mismatch"] += 1
    if longest > 1.5:
        issues["ppg_gap_over_1.5s"] += 1
    if not counts["PPG"]:
        issues["no_ppg"] += 1
    if not counts["HR"]:
        issues["no_hr"] += 1
    if len(sessions) > 1:
        issues["ble_reconnections"] = len(sessions) - 1
    if int(status[-1]["queue_drops"]):
        issues["queue_drops"] = int(status[-1]["queue_drops"])
    print(f"{path.name}  PPG={counts['PPG']}  HR={counts['HR']}  "
          f"phases={len(phases)}  cues_with_ppg={len(cycles)}  longest_gap_s={longest:.3f}  "
          f"review={dict(issues)}")
    return bool(issues)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path, help="One participant folder containing visit and polar CSVs")
    folder = parser.parse_args().folder
    files = sorted(folder.glob("polar-[0-9]*.csv"))
    if not files:
        parser.error("No Polar recording files")
    failed = False
    for path in files:
        try:
            failed |= audit(path)
        except (OSError, ValueError, IndexError, KeyError, TypeError, csv.Error) as error:
            print(f"{path.name}: {error}", file=sys.stderr)
            failed = True
    return int(failed)


if __name__ == "__main__":
    raise SystemExit(main())
