"""Synthetic checks for the Actions boundary and release handoff."""
import hashlib
import os
from pathlib import Path
import re
import sys
import tempfile
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "tools"))
import automation as ci
import privacy


class AutomationTests(unittest.TestCase):
    def test_only_named_automation_files(self):
        for path in (".github/check/action.yml", ".github/workflows/verify.yml"):
            self.assertTrue(privacy.TEXT.fullmatch(path))
        for path in (".github/workflows/extra.yml", ".github/check/local.yml",
                     ".github/check/action.yml.bak", ".github/workflows/verify.yaml"):
            self.assertFalse(privacy.TEXT.fullmatch(path))

    def test_public_gate_precedes_every_runner(self):
        workflow = (ROOT / ".github/workflows/verify.yml").read_text()
        jobs = re.split(r"^  [a-z]+:$", workflow.split("jobs:\n")[1], flags=re.M)[1:]
        self.assertEqual(len(jobs), 3)
        for job in jobs:
            guard, runner = job.split("    runs-on:")
            self.assertIn("github.event.repository.visibility == 'public' &&", guard)
            self.assertIn("github.repository_id == '1511033840' &&", guard)
            self.assertIn("github.event.repository.private == false &&", guard)
            self.assertIn(runner.splitlines()[0].strip(),
                          ("ubuntu-24.04", "windows-2025", "$" + "{{ matrix.os }}"))
            if "contents: write" in job:
                self.assertIn("github.event_name == 'push' && github.ref_type == 'tag'", guard)
                self.assertIn("github.event.created && !github.event.deleted", guard)
        self.assertIn("os: [ubuntu-24.04, windows-2025]", workflow)
        for text in (workflow, (ROOT / ".github/check/action.yml").read_text()):
            for action in re.findall(r"uses: (\S+)", text):
                if action != "./.github/check":
                    self.assertRegex(action, r"^actions/(checkout|setup-python|setup-dotnet)@[a-f0-9]{40}$")

    def test_invalid_tag_or_visibility(self):
        with patch.object(ci, "api") as api:
            for tag in ("v1", "20260230", "2026-12-01", "../test"):
                with self.assertRaises(ValueError):
                    ci.check_tag(tag, "a" * 40)
            api.assert_not_called()
            for visibility in ("private", "internal", None, ""):
                api.return_value = dict(id=1511033840, visibility=visibility, private=False)
                with self.assertRaises(ValueError):
                    ci.check_tag("20261201", "a" * 40)

    def test_verified_download_requires_exact_inventory_and_bytes(self):
        checksum = hashlib.sha256(b"synthetic").hexdigest()
        asset = dict(name="test.zip", state="uploaded", id=7, digest="sha256:" + checksum)
        expected = {"test.zip": checksum}
        with patch.object(ci.subprocess, "run") as run:
            for assets in ([], [asset, asset], [dict(asset, name="extra.zip")],
                           [dict(asset, digest=None)], [dict(asset, state="new")]):
                with self.assertRaises(ValueError):
                    ci.verify_downloads(dict(assets=assets), expected)
            run.assert_not_called()
            with self.assertRaises(ValueError):
                ci.verify_downloads(dict(assets=[asset]), expected)
            run.side_effect = lambda *a, **kw: kw["stdout"].write(b"synthetic")
            ci.verify_downloads(dict(assets=[asset]), expected)

    def test_two_platform_handoff(self):
        tag, revision = "20261201", "a" * 40
        draft = dict(id=8, tag_name=tag, name=tag, draft=True, prerelease=False,
                     body="Verified build from " + revision, assets=[])
        checksum = hashlib.sha256(b"synthetic").hexdigest()
        with (tempfile.TemporaryDirectory() as temp, patch.object(ci, "check_tag"),
              patch.object(ci, "git", return_value=revision.encode()),
              patch.object(ci, "verified") as verified, patch.object(ci, "gh") as gh,
              patch.object(ci, "api") as api, patch.object(ci, "find_release") as find,
              patch.object(ci, "verify_downloads") as verify, patch.object(ci, "PLATFORM", "linux"),
              patch.dict(os.environ, GITHUB_REF_NAME=tag, GITHUB_OUTPUT=str(Path(temp) / "out"),
                         LINUX_SHA=checksum)):
            package = Path(temp) / "synthetic.zip"
            package.write_bytes(b"synthetic")
            verified.return_value = package, checksum, {}
            find.side_effect = [None, draft, draft, dict(draft, draft=False)]
            api.side_effect = [draft, draft, dict(draft, draft=False)]
            ci.release(True)
            self.assertEqual(Path(os.environ["GITHUB_OUTPUT"]).read_text(), "checksum=" + checksum + "\n")
            self.assertNotIn("PATCH", str(gh.call_args_list))
            ci.PLATFORM = "windows"
            ci.release(False)
            self.assertIn("PATCH", str(gh.call_args_list))
            self.assertEqual(verify.call_args.args[1], {
                "JAM.APImagen-Linux-20261201.tar.gz": checksum,
                "JAM.APImagen-Windows-20261201.zip": checksum})
            gh.reset_mock()
            with self.assertRaises(ValueError):
                ci.release(False)
            gh.assert_not_called()
