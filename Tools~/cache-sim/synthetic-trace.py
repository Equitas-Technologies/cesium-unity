#!/usr/bin/env python3
"""Writes a synthetic trace in the CESIUM_CACHE_TRACE format, for checking
tilesim without a recorded session.

A camera flies across a quadtree of tiles, loiters, flies on, and finally
returns to where it started. Each step it requests the tiles around it at
several levels of detail. The trace's H/M flags are what an unbounded cache
would have seen, so `tilesim --sqlite-max-items <huge>` must reproduce the
`observed` hit ratio exactly.

usage: synthetic-trace.py OUT.csv [--seed N] [--steps N]
"""
import argparse
import random


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("out")
    ap.add_argument("--seed", type=int, default=1)
    ap.add_argument("--steps", type=int, default=3000)
    args = ap.parse_args()
    rng = random.Random(args.seed)

    # Camera path: out along a line, a loiter, on to a second area, then home.
    path = []
    x, y = 0.0, 0.0
    legs = [(1.0, 0.0, 0.3), (0.0, 0.0, 0.15), (0.3, 1.0, 0.3), (-1.0, -0.8, 0.25)]
    for dx, dy, share in legs:
        n = int(args.steps * share)
        for _ in range(n):
            jitter = 0.002 if (dx, dy) == (0.0, 0.0) else 0.0
            x += dx / args.steps * 4 + rng.uniform(-jitter, jitter)
            y += dy / args.steps * 4 + rng.uniform(-jitter, jitter)
            path.append((x, y))

    sizes = {}
    seen = set()
    t_us = 0
    rows = ["t_us,op,id,size,dur_us,flag"]

    def size_of(key):
        if key not in sizes:
            sizes[key] = max(512, int(rng.lognormvariate(10.6, 0.8)))  # ~40 KB
        return sizes[key]

    for cx, cy in path:
        for level in range(12, 18):
            scale = 2 ** (level - 12) * 8  # tiles per unit at this level
            radius = 2 if level < 16 else 1
            tx, ty = int(cx * scale), int(cy * scale)
            for ix in range(tx - radius, tx + radius + 1):
                for iy in range(ty - radius, ty + radius + 1):
                    if rng.random() < 0.15:
                        continue  # culled this frame
                    key = hash((level, ix, iy)) & 0xFFFFFFFFFFFFFFFF
                    t_us += rng.randint(50, 400)
                    uncacheable = key % 97 == 0  # e.g. no-store responses
                    if key in seen and not uncacheable:
                        rows.append(f"{t_us},H,{key},{size_of(key)},{rng.randint(80, 900)},0")
                    else:
                        rows.append(f"{t_us},M,{key},0,{rng.randint(40, 300)},0")
                        if not uncacheable:
                            t_us += rng.randint(5000, 60000)
                            rows.append(f"{t_us},S,{key},{size_of(key)},{rng.randint(200, 3000)},1")
                            seen.add(key)

    with open(args.out, "w") as f:
        f.write("\n".join(rows) + "\n")
    print(f"wrote {len(rows) - 1} rows to {args.out}")


if __name__ == "__main__":
    main()
