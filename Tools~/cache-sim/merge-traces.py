#!/usr/bin/env python3
"""Joins traces from one application run into a single trace.

The plugin starts a new trace file each time it starts, and the Editor
restarts it on every domain reload, but the SQLite cache carries over for the
whole run. Merge the files from one run, in order, to replay the run as one
cache session. Each file's timestamps are shifted to follow the previous
file's last row.

usage: merge-traces.py OUT.csv IN1.csv [IN2.csv ...]
"""
import sys


def main():
    if len(sys.argv) < 3:
        print(__doc__)
        return 2
    out_path, inputs = sys.argv[1], sys.argv[2:]
    offset = 0
    rows = 0
    with open(out_path, "w") as out:
        out.write("t_us,op,id,size,dur_us,flag\n")
        for path in inputs:
            last = 0
            with open(path) as f:
                for line in f:
                    parts = line.rstrip("\n").split(",")
                    if len(parts) != 6 or not parts[0].isdigit():
                        continue
                    t = int(parts[0])
                    last = max(last, t)
                    parts[0] = str(offset + t)
                    out.write(",".join(parts) + "\n")
                    rows += 1
            offset += last + 1
    print(f"wrote {rows} rows from {len(inputs)} files to {out_path}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
