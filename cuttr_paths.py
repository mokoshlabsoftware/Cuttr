"""Shared locations for local build output and generated diagnostics.

Builds and generated artifacts live in the sibling ``build`` folder so the
source checkout stays clean. Set ``CUTTR_BUILD_DIR`` to use another location.
"""

from __future__ import annotations

import os
from pathlib import Path

ROOT = Path(__file__).resolve().parent
BUILD_ROOT = Path(os.environ.get("CUTTR_BUILD_DIR", ROOT.parent / "build")).resolve()
ARTIFACTS = BUILD_ROOT / "artifacts"


def artifact(*parts: str) -> Path:
    """Return a path below the artifacts folder, creating its parent."""
    path = ARTIFACTS.joinpath(*parts)
    path.parent.mkdir(parents=True, exist_ok=True)
    return path


def legacy_example(name: str) -> Path:
    """Resolve the archived fixture for tests of the original example workflow."""
    directory = Path(os.environ.get("CUTTR_LEGACY_EXAMPLE_DIR", ARTIFACTS / "legacy-example"))
    path = directory / name
    if not path.is_file():
        raise FileNotFoundError(f"Set CUTTR_LEGACY_EXAMPLE_DIR to the archived example fixture folder. Missing {path}")
    return path
