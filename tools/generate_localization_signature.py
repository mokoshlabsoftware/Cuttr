#!/usr/bin/env python3
"""Generate collision-free, uint-backed localization resource signatures."""

from __future__ import annotations

import argparse
import csv
import secrets
import sys
from pathlib import Path


ALPHABET = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789"
BASE = len(ALPHABET)
SIGNATURE_LENGTH = 6
UINT32_MAX = (1 << 32) - 1
EXPECTED_HEADER = [
    "ID",
    "Context",
    "English",
    "Polish",
    "ChineseSimplified",
    "ChineseTraditional",
    "Japanese",
    "Korean",
    "French",
]
DEFAULT_CSV = (
    Path(__file__).resolve().parents[1]
    / "src"
    / "Cuttr.App"
    / "Localization"
    / "strings.csv"
)


def uint_to_signature(value: int) -> str:
    """Encode an unsigned 32-bit integer as fixed-width base 62."""
    if not 0 <= value <= UINT32_MAX:
        raise ValueError(f"value must be between 0 and {UINT32_MAX}")

    characters = [ALPHABET[0]] * SIGNATURE_LENGTH
    remaining = value
    for index in range(SIGNATURE_LENGTH - 1, -1, -1):
        remaining, digit = divmod(remaining, BASE)
        characters[index] = ALPHABET[digit]

    if remaining:
        raise ValueError("value does not fit in a six-character signature")
    return "".join(characters)


def load_used_ids(csv_path: Path) -> set[str]:
    """Load IDs while enforcing the localization table's strict CSV contract."""
    try:
        stream = csv_path.open("r", encoding="utf-8-sig", newline="")
    except OSError as error:
        raise ValueError(f"cannot read localization table {csv_path}: {error}") from error

    with stream:
        reader = csv.reader(stream)
        header = next(reader, None)
        if header != EXPECTED_HEADER:
            raise ValueError(
                f"{csv_path}: expected header {EXPECTED_HEADER!r}, got {header!r}"
            )

        used_ids: set[str] = set()
        for line_number, row in enumerate(reader, start=2):
            if len(row) != len(EXPECTED_HEADER):
                raise ValueError(
                    f"{csv_path}:{line_number}: expected {len(EXPECTED_HEADER)} "
                    f"columns, got {len(row)}"
                )

            resource_id = row[0]
            if len(resource_id) != SIGNATURE_LENGTH or any(
                character not in ALPHABET for character in resource_id
            ):
                raise ValueError(
                    f"{csv_path}:{line_number}: invalid resource ID {resource_id!r}"
                )
            if resource_id in used_ids:
                raise ValueError(
                    f"{csv_path}:{line_number}: duplicate resource ID {resource_id!r}"
                )
            used_ids.add(resource_id)

    return used_ids


def generate_unique(used_ids: set[str]) -> tuple[str, int]:
    """Generate one unused signature and reserve it in the supplied set."""
    while True:
        value = secrets.randbits(32)
        signature = uint_to_signature(value)
        if signature not in used_ids:
            used_ids.add(signature)
            return signature, value


def positive_int(raw_value: str) -> int:
    value = int(raw_value)
    if value < 1:
        raise argparse.ArgumentTypeError("must be at least 1")
    return value


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description=(
            "Generate case-sensitive six-character localization signatures that "
            "do not collide with the current strings.csv table."
        )
    )
    parser.add_argument(
        "--count",
        type=positive_int,
        default=1,
        help="number of unique signatures to generate (default: 1)",
    )
    parser.add_argument(
        "--csv",
        type=Path,
        default=DEFAULT_CSV,
        help=f"localization table to check (default: {DEFAULT_CSV})",
    )
    parser.add_argument(
        "--show-uint",
        action="store_true",
        help="print each signature followed by its source uint",
    )
    return parser.parse_args()


def main() -> int:
    args = parse_args()
    try:
        used_ids = load_used_ids(args.csv.resolve())
    except ValueError as error:
        print(f"error: {error}", file=sys.stderr)
        return 2

    for _ in range(args.count):
        signature, value = generate_unique(used_ids)
        if args.show_uint:
            print(f"{signature}\t{value}")
        else:
            print(signature)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

