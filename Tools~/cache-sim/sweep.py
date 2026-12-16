#!/usr/bin/env python3
"""Runs tilesim over every session in a folder and summarises each cache
configuration across sessions.

For every session, `ceiling` is the hit ratio of an unbounded cache: every
tile is downloaded once and never again. Each configuration is reported as a
share of that ceiling, so long and short sessions weigh equally.

Output (CSV, one row per configuration):
  scenario, mem_algo, mem_mb, l2_algo, l2_mb, sessions,
  of_ceiling_p10/p50/p90   hit ratio as a share of the session's ceiling
  hit_p50                  hit ratio
  from_memory_p50          share of lookups served from memory
  l2_write_mb_p50          MB written to the LMDB tier
  peak_mb_p50              largest total cache size reached

usage: sweep.py SESSIONS_DIR [--out summary.csv] [--jobs N]
       [--mem-sizes 32MB,64MB,128MB] [--l2-sizes 512MB,1GB,2GB,4GB]
       [--tier-algos sieve,lru,s3fifo,wtinyLFU,arc,lhd,gdsf]
       [--l2-algos fifo,lru,s3fifo,sieve] [--algos ...]
"""
import argparse
import csv
import glob
import io
import os
import statistics
import subprocess
import sys
from concurrent.futures import ThreadPoolExecutor

HERE = os.path.dirname(os.path.abspath(__file__))
UNBOUNDED = 1_000_000_000


def run_tilesim(tilesim, session, l2_algo, with_reference, args):
    cmd = [
        tilesim, session,
        "--mem-sizes", args.mem_sizes,
        "--l2-sizes", args.l2_sizes,
        "--tier-algos", args.tier_algos,
        "--l2-algo", l2_algo,
        "--algos", args.algos if with_reference else "",
        "--sqlite-max-items", f"4096,{UNBOUNDED}",
    ]
    result = subprocess.run(cmd, capture_output=True, text=True)
    if result.returncode != 0:
        raise RuntimeError(f"tilesim failed on {session}: {result.stderr.strip()[-500:]}")
    rows = list(csv.DictReader(io.StringIO(result.stdout)))
    if not with_reference:
        rows = [r for r in rows if r["scenario"] == "tiered"]
    return session, rows


def pct(values, p):
    values = sorted(values)
    if not values:
        return float("nan")
    k = (len(values) - 1) * p
    lo = int(k)
    hi = min(lo + 1, len(values) - 1)
    return values[lo] + (values[hi] - values[lo]) * (k - lo)


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("sessions")
    ap.add_argument("--out", default=None, help="summary CSV (default SESSIONS/summary.csv)")
    ap.add_argument("--tilesim", default=os.path.join(HERE, "_build", "tilesim"))
    ap.add_argument("--jobs", type=int, default=os.cpu_count() or 4)
    ap.add_argument("--mem-sizes", default="32MB,64MB,128MB")
    ap.add_argument("--l2-sizes", default="512MB,1GB,2GB,4GB")
    ap.add_argument("--tier-algos", default="sieve,lru,s3fifo,wtinyLFU,arc,lhd,gdsf")
    ap.add_argument("--l2-algos", default="fifo,lru,s3fifo,sieve")
    ap.add_argument("--algos", default="lru,sieve,s3fifo,wtinyLFU,arc,lhd,gdsf,beladySize",
                    help="memory-only policies to include for reference")
    args = ap.parse_args()

    sessions = sorted(glob.glob(os.path.join(args.sessions, "*.csv")))
    sessions = [s for s in sessions if os.path.basename(s) != "summary.csv"]
    if not sessions:
        raise SystemExit(f"no session CSVs in {args.sessions}")
    l2_algos = [a for a in args.l2_algos.split(",") if a]

    jobs = []
    with ThreadPoolExecutor(max_workers=args.jobs) as pool:
        for s in sessions:
            for i, l2 in enumerate(l2_algos):
                jobs.append(pool.submit(run_tilesim, args.tilesim, s, l2, i == 0, args))
        results = [j.result() for j in jobs]

    ceiling = {}
    per_config = {}
    problems = []
    for session, rows in results:
        for r in rows:
            if r["scenario"] == "sqlite-current" and f"maxItems={UNBOUNDED}" in r["note"]:
                ceiling[session] = float(r["hit_ratio"])
    for session, rows in results:
        for r in rows:
            if r["scenario"] in ("observed", "error"):
                if r["scenario"] == "error":
                    problems.append(f"{session}: {r['mem_algo']} {r['note']}")
                continue
            if r["scenario"] == "sqlite-current":
                if f"maxItems={UNBOUNDED}" in r["note"]:
                    continue
                scenario, mem_algo = "sqlite-current", "sqlite maxItems=4096"
            else:
                scenario, mem_algo = r["scenario"], r["mem_algo"]
            if "disagreed" in r["note"]:
                problems.append(f"{session}: {r['mem_algo']} {r['note']}")
            key = (scenario, mem_algo, int(r["mem_bytes"]) >> 20, r["l2_algo"], int(r["l2_bytes"]) >> 20)
            n = int(r["requests"])
            hit = float(r["hit_ratio"])
            per_config.setdefault(key, []).append({
                "of_ceiling": hit / ceiling[session] if ceiling.get(session) else float("nan"),
                "hit": hit,
                "from_memory": int(r["mem_hits"]) / n if n else 0.0,
                "l2_write_mb": int(r["l2_write_bytes"]) / 2**20,
                "peak_mb": int(r["peak_bytes"]) / 2**20,
            })

    out_path = args.out or os.path.join(args.sessions, "summary.csv")
    with open(out_path, "w", newline="") as f:
        w = csv.writer(f)
        w.writerow(["scenario", "mem_algo", "mem_mb", "l2_algo", "l2_mb", "sessions",
                    "of_ceiling_p10", "of_ceiling_p50", "of_ceiling_p90", "hit_p50",
                    "from_memory_p50", "l2_write_mb_p50", "peak_mb_p50"])
        for key in sorted(per_config):
            v = per_config[key]
            col = lambda name: [x[name] for x in v]
            w.writerow(list(key) + [
                len(v),
                f"{pct(col('of_ceiling'), 0.1):.4f}",
                f"{pct(col('of_ceiling'), 0.5):.4f}",
                f"{pct(col('of_ceiling'), 0.9):.4f}",
                f"{pct(col('hit'), 0.5):.4f}",
                f"{pct(col('from_memory'), 0.5):.4f}",
                f"{pct(col('l2_write_mb'), 0.5):.1f}",
                f"{pct(col('peak_mb'), 0.5):.1f}",
            ])

    c = list(ceiling.values())
    print(f"{len(sessions)} sessions; ceiling hit ratio p10 {pct(c, 0.1):.3f}, "
          f"median {statistics.median(c):.3f}, p90 {pct(c, 0.9):.3f}")
    print(f"summary written to {out_path}")
    if problems:
        print(f"{len(problems)} problems, first: {problems[0]}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
