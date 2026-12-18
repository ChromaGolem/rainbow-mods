#!/usr/bin/env bash
# Unit tests for the Sims 4 library, on the game's Python (3.7) and on the newest Python here:
#   PYTHON37=/path/to/python3.7 python/tests/run.sh
# Then the built .ts4script (tests/test_built.py) and a syntax check that every source file still
# compiles under 3.7. None of this runs inside The Sims 4 itself; see the README's in-game checklist.
set -euo pipefail
dir="$(cd "$(dirname "$0")/.." && pwd)"
python37="${PYTHON37:-python3.7}"
"$python37" -c 'import sys; assert sys.version_info[:2] == (3, 7), sys.version' || { echo "PYTHON37 must be a Python 3.7 (the game's version)"; exit 1; }
echo "== Python 3.7"
PYTHON37="$python37" "$python37" -W ignore -m unittest discover -s "$dir/tests" -t "$dir/tests"
echo "== Python 3.7, pure-Python hashes"
RAINBOW_PURE_CRYPTO=1 "$python37" -W ignore -m unittest discover -s "$dir/tests" -p "test_[ct]*.py" -t "$dir/tests"
if command -v python3 >/dev/null && [ "$(python3 -c 'import sys; print(sys.version_info[:2] != (3, 7))')" = True ]; then
  echo "== $(python3 --version)"
  PYTHON37="$python37" python3 -W ignore -m unittest discover -s "$dir/tests" -t "$dir/tests"
fi
