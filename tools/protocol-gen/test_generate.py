"""Tests for generate.py's catalog rules: append-only IDs and the retired lists (docs/service/16-pod-protocol.md §16.1),
for control messages, Bulk kinds and tunable keys, and the tunables' range checks.

Standard library only. Run from this folder:  python -m unittest
Nothing here writes the generated files; every case goes through load_schema() and validate() on a scratch copy.
"""

from __future__ import annotations

import tempfile
import unittest
from pathlib import Path

import generate

RESYNC = "  - id: 0x86\n    name: ResyncRequest\n    direction: P2S\n    fields: []\n"
RETIRED_RESYNC = "retired:\n  - { id: 0x86, name: ResyncRequest, retired: 2026-10-01, note: test }"


class CatalogRulesTests(unittest.TestCase):
    def setUp(self) -> None:
        self.base = generate.SCHEMA_PATH.read_text(encoding="utf-8")
        self.assertIn(RESYNC, self.base, "the tests edit ResyncRequest's entry; the schema no longer has it as expected")
        self.assertIn("retired: []", self.base)
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        # The IDs the committed output holds, read the same way a real run reads them.
        self.previous = generate.previously_generated_ids()

    def check(self, schema_text: str, previous: dict[int, str] | None = None) -> None:
        path = Path(self.tmp.name) / "schema.yaml"
        path.write_text(schema_text, encoding="utf-8")
        generate.validate(generate.load_schema(path), self.previous if previous is None else previous)

    def assertRefused(self, schema_text: str, fragment: str, previous: dict[int, str] | None = None) -> None:
        with self.assertRaises(SystemExit) as refused:
            self.check(schema_text, previous)
        self.assertIn(fragment, str(refused.exception))

    # ------------------------------------------------------------------ accepted

    def test_the_committed_schema_is_accepted(self) -> None:
        self.check(self.base)

    def test_a_message_moved_to_retired_is_accepted(self) -> None:
        self.check(self.base.replace(RESYNC, "").replace("retired: []", RETIRED_RESYNC))

    def test_a_first_run_with_nothing_generated_yet_is_accepted(self) -> None:
        self.check(self.base.replace(RESYNC, ""), previous={})

    # ------------------------------------------------------------------ refused

    def test_a_message_deleted_without_retiring_is_refused(self) -> None:
        self.assertRefused(self.base.replace(RESYNC, ""), "move it to 'retired'")

    def test_a_retired_id_reused_by_a_new_message_is_refused(self) -> None:
        schema = self.base.replace(RESYNC, RESYNC.replace("ResyncRequest", "Fresh")).replace("retired: []", RETIRED_RESYNC)
        self.assertRefused(schema, "was retired from ResyncRequest")

    def test_a_retired_name_reused_at_a_new_id_is_refused(self) -> None:
        schema = self.base.replace(RESYNC, RESYNC.replace("0x86", "0x87")).replace("retired: []", RETIRED_RESYNC)
        self.assertRefused(schema, "name of a retired message")

    def test_the_same_id_retired_twice_is_refused(self) -> None:
        twice = RETIRED_RESYNC + "\n  - { id: 0x86, name: Other, retired: 2026-10-02 }"
        self.assertRefused(self.base.replace(RESYNC, "").replace("retired: []", twice), "listed twice")

    # ------------------------------------------------------------------ reading the previous output

    def test_the_committed_output_yields_every_id_in_the_schema(self) -> None:
        schema = generate.load_schema(generate.SCHEMA_PATH)
        self.assertEqual({m.id: m.name for m in schema.messages}, self.previous)

    def test_an_output_in_an_unrecognised_format_is_an_error_not_an_empty_record(self) -> None:
        # What a format change in emit_csharp would look like to the parser: the file is there, the IDs are not found.
        path = Path(self.tmp.name) / "ControlMessages.g.cs"
        path.write_text("public enum MessageId : byte\n{\n    Handshake = 129,\n}\n", encoding="utf-8")
        with self.assertRaises(SystemExit) as refused:
            generate.previously_generated_ids(path)
        self.assertIn("no longer matches", str(refused.exception))

    def test_no_output_at_all_reads_as_a_first_run(self) -> None:
        self.assertEqual({}, generate.previously_generated_ids(Path(self.tmp.name) / "missing.g.cs"))


TICK = ("  - { key: 0x0101, name: tick_ms, group: input, type: u16, default: 2, min: 1, max: 20,\n"
        "      doc: \"Core 1's loop period; keep it well under read_period_ms.\" }\n")
RETIRED_TICK = "retired_tunables:\n  - { key: 0x0101, name: tick_ms, retired: 2026-11-01, note: test }"
SET_KIND = "    - { id: 0x01, name: TunablesSet, direction: S2P }\n"


class BulkAndTunablesRulesTests(unittest.TestCase):
    """The same append-only rules for Bulk kinds and tunable keys, plus the tunables' own range checks."""

    def setUp(self) -> None:
        self.base = generate.SCHEMA_PATH.read_text(encoding="utf-8")
        for fragment in (TICK, SET_KIND, "retired_tunables: []", "retired_kinds: []"):
            self.assertIn(fragment, self.base, "the tests edit this entry; the schema no longer has it as expected")
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.previous = generate.previous_output()

    def check(self, schema_text: str) -> None:
        path = Path(self.tmp.name) / "schema.yaml"
        path.write_text(schema_text, encoding="utf-8")
        generate.validate(generate.load_schema(path), self.previous)

    def assertRefused(self, schema_text: str, fragment: str) -> None:
        with self.assertRaises(SystemExit) as refused:
            self.check(schema_text)
        self.assertIn(fragment, str(refused.exception))

    def test_the_committed_output_yields_every_kind_and_key(self) -> None:
        schema = generate.load_schema(generate.SCHEMA_PATH)
        self.assertEqual({k.id: k.name for k in schema.bulk.kinds}, self.previous.bulk_kinds)
        self.assertEqual({t.key: t.pascal for t in schema.tunables}, self.previous.tunable_keys)

    def test_the_committed_schema_is_accepted(self) -> None:
        self.check(self.base)

    def test_a_tunable_moved_to_retired_is_accepted(self) -> None:
        self.check(self.base.replace(TICK, "").replace("retired_tunables: []", RETIRED_TICK))

    def test_a_tunable_deleted_without_retiring_is_refused(self) -> None:
        self.assertRefused(self.base.replace(TICK, ""), "move it to 'retired_tunables'")

    def test_a_retired_key_reused_is_refused(self) -> None:
        renamed = TICK.replace("tick_ms", "fresh_ms")
        self.assertRefused(
            self.base.replace(TICK, renamed).replace("retired_tunables: []", RETIRED_TICK), "was retired from tick_ms")

    def test_a_duplicate_key_is_refused(self) -> None:
        twin = TICK.replace("tick_ms", "twin_ms")
        self.assertRefused(self.base.replace(TICK, TICK + twin), "duplicate key 0x0101")

    def test_a_default_outside_its_range_is_refused(self) -> None:
        self.assertRefused(self.base.replace(TICK, TICK.replace("default: 2,", "default: 21,")), "default 21 outside")

    def test_a_range_the_type_cannot_hold_is_refused(self) -> None:
        self.assertRefused(self.base.replace(TICK, TICK.replace("type: u16", "type: u8").replace("max: 20", "max: 300")),
                           "does not fit u8")

    def test_a_negative_range_needs_a_signed_type(self) -> None:
        self.assertRefused(self.base.replace(TICK, TICK.replace("min: 1,", "min: -1,")), "does not fit u16")
        self.check(self.base.replace(TICK, TICK.replace("type: u16", "type: i16").replace("min: 1,", "min: -1,")))

    def test_an_unknown_group_is_refused(self) -> None:
        self.assertRefused(self.base.replace(TICK, TICK.replace("group: input", "group: audio")), "unknown group")

    def test_a_kind_outside_its_direction_range_is_refused(self) -> None:
        self.assertRefused(self.base.replace(SET_KIND, SET_KIND.replace("0x01", "0x90")), "outside 0x01-0x7F")

    def test_a_kind_deleted_without_retiring_is_refused(self) -> None:
        self.assertRefused(self.base.replace(SET_KIND, ""), "move it to 'retired_kinds'")

    def test_lengths_follow_the_catalog(self) -> None:
        schema = generate.load_schema(generate.SCHEMA_PATH)
        entries = sum(3 + generate.TUNABLE_TYPES[t.type][0] for t in schema.tunables)
        self.assertEqual(entries, generate.tunables_set_max_length(schema))
        self.assertEqual(4 + entries + (entries // 4) * 4, generate.tunables_echo_max_length(schema))
        self.assertEqual(12, generate.bulk_header_size(schema))


if __name__ == "__main__":
    unittest.main()
