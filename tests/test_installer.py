import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

import installer


class InstallerTests(unittest.TestCase):
    def test_install_creates_templates_and_preserves_user_config_and_token(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            payload = root / "bundle" / "payload"
            resources = payload / "resources"
            resources.mkdir(parents=True)
            (payload / "TelegramAutoPoster.exe").write_bytes(b"x" * 150_000)
            for relative in installer.RESOURCE_FILES:
                file = resources / relative
                file.parent.mkdir(parents=True, exist_ok=True)
                file.write_text("template", encoding="utf-8")
            (resources / "config.example.json").write_text('{"targets":[]}', encoding="utf-8")
            (resources / ".env.example").write_text("TOKEN=placeholder", encoding="utf-8")
            target = root / "installed"

            with patch.object(installer, "resource_root", return_value=root / "bundle"):
                with patch.object(installer, "windows_known_folder", return_value=None):
                    installer.install_payload(target, desktop_shortcut=False)
                    self.assertTrue((target / "TelegramAutoPoster.exe").exists())
                    self.assertEqual((target / "config.json").read_text(encoding="utf-8"), '{"targets":[]}')
                    self.assertEqual((target / ".env").read_text(encoding="utf-8"), "TOKEN=placeholder")
                    self.assertTrue((target / "data" / "inbox").is_dir())

                    (target / "config.json").write_text("my-config", encoding="utf-8")
                    (target / ".env").write_text("my-secret", encoding="utf-8")
                    installer.install_payload(target, desktop_shortcut=False)
                    self.assertEqual((target / "config.json").read_text(encoding="utf-8"), "my-config")
                    self.assertEqual((target / ".env").read_text(encoding="utf-8"), "my-secret")


if __name__ == "__main__":
    unittest.main()

