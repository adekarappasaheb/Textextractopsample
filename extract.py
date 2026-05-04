"""
Text File Extractor
====================
Reads a fixed-width text file where:
  - Characters 0-3 (first 4) = type code
  - Characters 4+             = data fields extracted sequentially
                                per the lengths defined in rules.json

Usage:
    python extract.py [input_file] [rules_file] [output_csv]

Defaults:
    input_file  = input.txt
    rules_file  = rules.json
    output_csv  = output.csv
"""

import json
import csv
import sys
from pathlib import Path

TYPE_CODE_LENGTH = 4  # Number of leading characters that identify the record type


def load_rules(rules_file: str) -> dict:
    """Load extraction rules from a JSON file."""
    path = Path(rules_file)
    if not path.exists():
        raise FileNotFoundError(f"Rules file not found: {rules_file}")
    with path.open("r", encoding="utf-8") as f:
        data = json.load(f)
    # Support both legacy (type codes at root) and new format (recordTypes key)
    if "recordTypes" in data:
        return data
    return {"recordTypes": data}  # wrap legacy format


def extract_fields(line: str, type_code: str, fields: list) -> dict:
    """
    Extract field values from a line using fixed-length rules.

    Supports two field formats:
      - New:    {"name", "start" (1-based), "length", "type", ...}
      - Legacy: {"name", "length"} — extracted sequentially after the type code

    Fields with "ignore": true are skipped.
    """
    result = {}
    seq_pos = TYPE_CODE_LENGTH  # fallback position for legacy sequential rules

    for field in fields:
        if field.get("ignore", False):
            # Advance sequential cursor even for ignored fields (legacy compat)
            if "start" not in field:
                seq_pos += field["length"]
            continue

        name   = field["name"]
        length = field["length"]

        if "start" in field:
            start = field["start"] - 1  # convert 1-based to 0-based
        else:
            start = seq_pos             # legacy sequential mode
            seq_pos += length

        end = start + length
        raw = line[start:end] if start < len(line) else ""

        field_type = field.get("type", "string")
        if field_type in ("number",):
            result[name] = raw.strip()
        elif field_type in ("date", "time"):
            result[name] = raw.strip()
        else:  # string
            align = field.get("align", "left")
            result[name] = raw.rstrip() if align == "left" else raw.lstrip()

    return result


def collect_all_fieldnames(all_rows: list) -> list:
    """Return an ordered list of CSV column names across all extracted rows."""
    seen = set()
    ordered = ["line_number", "type_code"]
    seen.update(ordered)

    for row in all_rows:
        for key in row:
            if key not in seen:
                ordered.append(key)
                seen.add(key)

    return ordered


def process_file(input_file: str, rules_file: str, output_file: str) -> None:
    """Main processing pipeline: read → match rules → extract → write CSV."""
    rules = load_rules(rules_file)

    all_rows: list[dict] = []
    skipped_lines: list[int] = []

    input_path = Path(input_file)
    if not input_path.exists():
        raise FileNotFoundError(f"Input file not found: {input_file}")

    record_types = rules.get("recordTypes", rules)

    with input_path.open("r", encoding="utf-8") as f:
        for line_num, raw_line in enumerate(f, start=1):
            line = raw_line.rstrip("\n").rstrip("\r")

            # Skip blank lines
            if not line.strip():
                continue

            # Line must be at least TYPE_CODE_LENGTH characters
            if len(line) < TYPE_CODE_LENGTH:
                print(f"  [WARN] Line {line_num}: too short ({len(line)} chars), skipping.")
                skipped_lines.append(line_num)
                continue

            type_code = line[:TYPE_CODE_LENGTH]

            if type_code not in record_types:
                print(f"  [WARN] Line {line_num}: unknown type code '{type_code}', skipping.")
                skipped_lines.append(line_num)
                continue

            rule   = record_types[type_code]
            fields = rule.get("fields", [])

            extracted = extract_fields(line, type_code, fields)
            extracted["type_code"]   = type_code
            extracted["line_number"] = line_num

            all_rows.append(extracted)

    # ── Output ──────────────────────────────────────────────────────────────
    if not all_rows:
        print("No records extracted. Check your input file and rules.")
        return

    fieldnames = collect_all_fieldnames(all_rows)

    with open(output_file, "w", newline="", encoding="utf-8") as csvfile:
        writer = csv.DictWriter(csvfile, fieldnames=fieldnames, extrasaction="ignore")
        writer.writeheader()
        for row in all_rows:
            writer.writerow(row)

    json_output_file = str(Path(output_file).with_suffix(".json"))
    json_rows = [{k: v for k, v in row.items() if k != "type_code"} for row in all_rows]
    with open(json_output_file, "w", encoding="utf-8") as jsonfile:
        json.dump(json_rows, jsonfile, indent=2)

    grouped: dict = {}
    for row in json_rows:
        key = row.get("transactionType", "unknown")
        grouped.setdefault(key, []).append(row)

    json_grouped_file = str(Path(output_file).with_stem(Path(output_file).stem + "_grouped").with_suffix(".json"))
    with open(json_grouped_file, "w", encoding="utf-8") as jsonfile:
        json.dump(grouped, jsonfile, indent=2)

    print(f"\nDone: {len(all_rows)} record(s) extracted → '{output_file}', '{json_output_file}', '{json_grouped_file}'")
    if skipped_lines:
        print(f"Skipped {len(skipped_lines)} line(s): {skipped_lines}")


# ── Entry point ──────────────────────────────────────────────────────────────

if __name__ == "__main__":
    input_file  = sys.argv[1] if len(sys.argv) > 1 else "input.txt"
    rules_file  = sys.argv[2] if len(sys.argv) > 2 else "rules.json"
    output_file = sys.argv[3] if len(sys.argv) > 3 else "output.csv"

    print(f"Input  : {input_file}")
    print(f"Rules  : {rules_file}")
    print(f"Output : {output_file}")
    print()

    try:
        process_file(input_file, rules_file, output_file)
    except FileNotFoundError as e:
        print(f"[ERROR] {e}")
        sys.exit(1)
