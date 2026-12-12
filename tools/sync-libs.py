#!/usr/bin/env python3
"""Copy the Core libraries of ACR Live Timing and ACR Save Manager into lib/.

ARTimes never edits lib/: a fix goes into the library's own repository, then is
copied here again. --check compares instead of copying and fails on any difference.

    python tools/sync-libs.py --live-timing <checkout> --save-manager <checkout> [--check]

Each checkout is the root of the application's repository; its library is in src/Core.
lib/sources.json records the commit each copy came from.
"""
import argparse
import filecmp
import json
import shutil
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
LIB = ROOT / "lib"
LIBRARIES = {
    # option name: (folder in lib/, project file the copy must contain)
    "live_timing": ("ACRLiveTiming.Core", "ACRLiveTiming.Core.csproj"),
    "save_manager": ("ACRSaveManager.Core", "ACRSaveManager.Core.csproj"),
}
SKIPPED = {"bin", "obj"}


def files(folder: Path) -> list[Path]:
    """Every file of a library folder, relative, build output left out."""
    return sorted(
        p.relative_to(folder)
        for p in folder.rglob("*")
        if p.is_file() and not SKIPPED.intersection(p.relative_to(folder).parts)
    )


def commit(checkout: Path) -> str:
    """The checkout's commit, marked when its library folder has local changes."""
    def git(*args: str) -> str:
        return subprocess.run(["git", "-C", str(checkout), *args],
                              capture_output=True, text=True, check=True).stdout.strip()
    try:
        sha = git("rev-parse", "HEAD")
        dirty = git("status", "--porcelain", "--", "src/Core")
        return sha + ("+local-changes" if dirty else "")
    except (OSError, subprocess.CalledProcessError):
        return "unknown"


def differences(source: Path, copy: Path) -> list[str]:
    ours, theirs = set(files(copy)) if copy.exists() else set(), set(files(source))
    out = [f"missing   {p}" for p in sorted(theirs - ours)]
    out += [f"extra     {p}" for p in sorted(ours - theirs)]
    out += [f"different {p}" for p in sorted(ours & theirs)
            if not filecmp.cmp(source / p, copy / p, shallow=False)]
    return out


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("--live-timing", type=Path, required=True)
    parser.add_argument("--save-manager", type=Path, required=True)
    parser.add_argument("--check", action="store_true", help="compare, copy nothing")
    args = parser.parse_args()

    sources_file = LIB / "sources.json"
    sources = json.loads(sources_file.read_text()) if sources_file.exists() else {}
    failed = False
    for option, (name, project) in LIBRARIES.items():
        checkout = getattr(args, option).resolve()
        source = checkout / "src" / "Core"
        if not (source / project).is_file():
            print(f"{name}: {source / project} not found", file=sys.stderr)
            return 2
        copy = LIB / name
        diff = differences(source, copy)
        if args.check:
            if diff:
                failed = True
                print(f"{name}: differs from {source}")
                print("\n".join("  " + d for d in diff))
            else:
                print(f"{name}: identical")
            continue
        if copy.exists():
            shutil.rmtree(copy)
        for p in files(source):
            (copy / p).parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(source / p, copy / p)
        sources[name] = commit(checkout)
        print(f"{name}: {len(files(copy))} files, {len(diff)} changed, from {sources[name]}")
    if not args.check:
        sources_file.write_text(json.dumps(sources, indent=2) + "\n")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
