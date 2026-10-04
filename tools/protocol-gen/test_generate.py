"""Tests for generate.py's catalog rules: append-only IDs and the retired list (docs/service/16-pod-protocol.md §16.1).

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


if __name__ == "__main__":
    unittest.main()
