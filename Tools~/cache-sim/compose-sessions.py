#!/usr/bin/env python3
"""Builds multi-site sessions from real recordings, for tilesim.

Record several sites in one application run (see README.md), then:

  inspect   Print a recording's activity over time, to choose where each site
            and each transit flight starts and ends.
  compose   Cut the recording into the segments a spec file names, and join
            them into many randomised sessions: a sequence of site visits with
            a transit segment between consecutive visits.

Tile reuse within a site, and between sites recorded in the same run, stays
real: segments keep their recorded tile ids, so a revisit replays the same
tiles. Only the order of visits, revisits and partial revisits is synthetic.

Spec file (JSON):
  {
    "segments": [
      {"name": "columbia", "kind": "site",    "file": "traces/run.csv", "start": 0,   "end": 140},
      {"name": "c-to-g",   "kind": "transit", "file": "traces/run.csv", "start": 140, "end": 170},
      {"name": "greenville","kind": "site",   "file": "traces/run.csv", "start": 170}
    ]
  }
`start` and `end` are seconds on the recording's own clock, as `inspect`
prints them; leave `end` out to run to the end of the file. Relative `file`
paths are resolved from the spec file's folder.

usage:
  compose-sessions.py inspect TRACE.csv [--bucket SECONDS]
  compose-sessions.py compose SPEC.json --out DIR [--sessions N] [--visits MIN-MAX]
                      [--revisit P] [--revisit-fraction MIN-MAX] [--seed N]
"""
import argparse
import json
import os
import random
import sys

US = 1_000_000


def read_rows(path):
    rows = []
    with open(path) as f:
        for line in f:
            parts = line.rstrip("\n").split(",")
            if len(parts) != 6 or not parts[0].isdigit():
                continue
            rows.append((int(parts[0]), parts[1], parts[2], parts[3], parts[4], parts[5]))
    return rows


def object_sizes(rows):
    sizes = {}
    for _, op, oid, size, _, _ in rows:
        if op in ("S", "H") and int(size) > 0:
            sizes[oid] = int(size)
    return sizes


def inspect(args):
    rows = read_rows(args.trace)
    if not rows:
        print("no rows", file=sys.stderr)
        return 1
    sizes = object_sizes(rows)
    bucket = args.bucket * US
    seen = set()
    total = 0
    print(f"{'from s':>7} {'to s':>6} {'lookups':>8} {'misses':>7} {'new MB':>7} {'total MB':>9}")
    start = 0
    i = 0
    end_time = rows[-1][0]
    while start <= end_time:
        lookups = misses = 0
        new_bytes = 0
        while i < len(rows) and rows[i][0] < start + bucket:
            _, op, oid, _, _, _ = rows[i]
            if op in ("H", "M"):
                lookups += 1
                misses += op == "M"
                if oid not in seen:
                    seen.add(oid)
                    new_bytes += sizes.get(oid, 0)
            i += 1
        total += new_bytes
        quiet = "  quiet" if lookups == 0 else ""
        print(
            f"{start // US:>7} {(start + bucket) // US:>6} {lookups:>8} {misses:>7} "
            f"{new_bytes / 2**20:>7.1f} {total / 2**20:>9.1f}{quiet}"
        )
        start += bucket
    print(
        "\nNew MB is data not requested earlier in this file. A site shows as a "
        "burst of new data while zooming in; quiet stretches are natural cuts.",
        file=sys.stderr,
    )
    return 0


def parse_range(text, cast):
    lo, _, hi = text.partition("-")
    lo = cast(lo)
    hi = cast(hi) if hi else lo
    if hi < lo:
        raise argparse.ArgumentTypeError(f"bad range {text}")
    return lo, hi


def load_segments(spec_path):
    with open(spec_path) as f:
        spec = json.load(f)
    base = os.path.dirname(os.path.abspath(spec_path))
    cache = {}
    segments = []
    for s in spec["segments"]:
        path = s["file"] if os.path.isabs(s["file"]) else os.path.join(base, s["file"])
        if path not in cache:
            cache[path] = read_rows(path)
        start = int(s.get("start", 0) * US)
        end = s.get("end")
        end = int(end * US) if end is not None else None
        rows = [r for r in cache[path] if r[0] >= start and (end is None or r[0] < end)]
        lookups = sum(1 for r in rows if r[1] in ("H", "M"))
        if lookups == 0:
            raise SystemExit(f"segment {s['name']} has no lookups")
        kind = s.get("kind", "site")
        if kind not in ("site", "transit"):
            raise SystemExit(f"segment {s['name']}: kind must be site or transit")
        segments.append({"name": s["name"], "kind": kind, "rows": rows, "lookups": lookups})
    return segments


def plan_session(rng, sites, visits, revisit):
    order = []
    visited = []
    current = None
    for _ in range(visits):
        unvisited = [s for s in sites if s not in visited]
        others = [s for s in visited if s is not current]
        if others and (not unvisited or rng.random() < revisit):
            site = rng.choice(others)
        elif unvisited:
            site = rng.choice(unvisited)
        else:
            site = current  # only one site exists
        if site not in visited:
            visited.append(site)
        order.append(site)
        current = site
    return order


def compose(args):
    segments = load_segments(args.spec)
    sites = [s for s in segments if s["kind"] == "site"]
    transits = [s for s in segments if s["kind"] == "transit"]
    if not sites:
        raise SystemExit("the spec names no site segments")
    os.makedirs(args.out, exist_ok=True)
    rng = random.Random(args.seed)
    manifest = []

    for n in range(args.sessions):
        visits = rng.randint(*args.visits)
        order = plan_session(rng, sites, visits, args.revisit)
        parts = []
        seen_sites = set()
        for k, site in enumerate(order):
            if k > 0 and transits:
                t = rng.choice(transits)
                parts.append((t, t["rows"], "transit"))
            rows = site["rows"]
            label = "visit"
            if site["name"] in seen_sites:
                # A revisit covers a random contiguous part of the site.
                lo, hi = args.revisit_fraction
                share = rng.uniform(lo, hi)
                count = max(1, int(len(rows) * share))
                first = rng.randint(0, len(rows) - count)
                rows = rows[first:first + count]
                label = f"revisit {share:.2f}"
            seen_sites.add(site["name"])
            parts.append((site, rows, label))

        path = os.path.join(args.out, f"session-{n:03d}.csv")
        offset = 0
        steps = []
        with open(path, "w") as out:
            out.write("t_us,op,id,size,dur_us,flag\n")
            for seg, rows, label in parts:
                base = rows[0][0]
                for t, op, oid, size, dur, flag in rows:
                    out.write(f"{offset + t - base},{op},{oid},{size},{dur},{flag}\n")
                offset += rows[-1][0] - base + 1
                steps.append(f"{seg['name']} ({label})")
        manifest.append({"session": os.path.basename(path), "steps": steps})

    with open(os.path.join(args.out, "manifest.json"), "w") as f:
        json.dump({"seed": args.seed, "sessions": manifest}, f, indent=1)
    print(f"wrote {args.sessions} sessions to {args.out} "
          f"({len(sites)} sites, {len(transits)} transits)")
    return 0


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = ap.add_subparsers(dest="command", required=True)

    p = sub.add_parser("inspect")
    p.add_argument("trace")
    p.add_argument("--bucket", type=int, default=10, help="seconds per row (default 10)")

    p = sub.add_parser("compose")
    p.add_argument("spec")
    p.add_argument("--out", required=True)
    p.add_argument("--sessions", type=int, default=50)
    p.add_argument("--visits", type=lambda s: parse_range(s, int), default=(3, 10),
                   help="site visits per session, MIN-MAX (default 3-10)")
    p.add_argument("--revisit", type=float, default=0.3,
                   help="chance that a visit returns to an earlier site (default 0.3)")
    p.add_argument("--revisit-fraction", type=lambda s: parse_range(s, float), default=(0.3, 1.0),
                   help="share of a site a revisit covers, MIN-MAX (default 0.3-1.0)")
    p.add_argument("--seed", type=int, default=1)

    args = ap.parse_args()
    return inspect(args) if args.command == "inspect" else compose(args)


if __name__ == "__main__":
    sys.exit(main())
