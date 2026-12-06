import json
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import synthetic_farmhands_harness as h  # noqa: E402


class SyntheticFarmhandsHarnessTests(unittest.TestCase):
    def test_validate_farmhand_count(self):
        for n in (4, 8, 12, 16):
            self.assertEqual(h.validate_farmhand_count(n), n)
        with self.assertRaises(ValueError):
            h.validate_farmhand_count(3)

    def test_build_instance_specs(self):
        specs = h.build_instance_specs(8)
        self.assertEqual(len(specs), 9)
        self.assertTrue(specs[0].is_host)
        self.assertEqual(specs[0].name, "host")
        self.assertEqual([s.name for s in specs[1:]], [f"fh{i:02d}" for i in range(1, 9)])
        self.assertEqual(len({s.admin_port for s in specs}), 9)
        self.assertEqual(len({s.bridge_port for s in specs}), 9)
        self.assertEqual(len({s.display for s in specs}), 9)

    def test_build_configs(self):
        pcfg = h.build_pelican_config(is_host=True, save_name="S_123", admin_port=18090, farmhands=8,
                                      enable_test_commands=True, allow_unverified_game_version=True,
                                      checkpoint_interval_minutes=0)
        self.assertTrue(pcfg["AgentHost"])
        self.assertEqual(pcfg["AutoHostSaveName"], "S_123")
        self.assertEqual(pcfg["FarmSlotCount"], 8)
        self.assertEqual(pcfg["AdminApiPort"], 18090)
        self.assertTrue(pcfg["EnableTestCommands"])
        bcfg = h.build_bridge_config(25555, "/tmp/caps")
        self.assertEqual(bcfg["Port"], 25555)
        self.assertEqual(bcfg["CapturesDir"], "/tmp/caps")

    def test_extract_and_summarize_metrics(self):
        lines = [
            "INFO checkpoint.created xmlBytes=12345 totalMs=456.7 longestTickMs=89.1 cloneMs=12.3 farmhands=8 nitvCreatures=2",
            "INFO backup.created xmlBytes=13000 totalMs=500.0 longestTickMs=90.0 farmhands=8 nitvCreatures=3",
            "INFO unrelated line",
        ]
        rows = h.extract_metric_lines(lines)
        self.assertEqual(len(rows), 2)
        summary = h.summarize_metrics(rows)
        self.assertEqual(summary["samples"], 2)
        self.assertEqual(summary["xml_bytes"]["max"], 13000)
        self.assertEqual(summary["farmhands"]["last"], 8)

    def test_render_report_dry_run(self):
        cfg = h.HarnessConfig(farmhands=4, game_dir=Path("/g"), save_source=Path("/s"), lab_root=Path("/l"),
                              save_name="S", dry_run=True)
        specs = h.build_instance_specs(4)
        report = h.render_report(cfg, specs, [], {"samples": 0}, [])
        self.assertIn("4 farmhands", report)
        self.assertIn("dry-run", report)
        self.assertIn("fh04", report)

    def test_dry_run_cli_writes_report(self):
        with tempfile.TemporaryDirectory() as td:
            out = Path(td) / "report.md"
            from io import StringIO
            from contextlib import redirect_stdout
            with redirect_stdout(StringIO()):
                rc = h.main(["--farmhands", "4", "--dry-run", "--report", str(out)])
            self.assertEqual(rc, 0)
            self.assertTrue(out.exists())
            text = out.read_text()
            self.assertIn("4 farmhands", text)


if __name__ == "__main__":
    unittest.main()
