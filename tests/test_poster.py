import json
import logging
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

import poster


def make_config(root: Path) -> dict:
    raw = {
        "inbox_dir": "inbox",
        "archive_dir": "archive",
        "database_path": "data/state.sqlite3",
        "log_path": "data/poster.log",
        "default_caption_file": "default-caption.txt",
        "caption_parse_mode": "HTML",
        "caption_fallback": "filename",
        "allowed_destinations": [
            {"name": "canal", "chat_id": "@meucanal"},
            {"name": "grupo", "chat_id": "-1001234567890"},
        ],
        "scan_interval_seconds": 1,
        "minimum_file_age_seconds": 0,
        "post_interval_seconds": 0,
        "request_timeout_seconds": 1,
        "max_attempts": 3,
        "retry_base_seconds": 1,
        "default_send_as": "auto",
        "archive_after_success": True,
    }
    path = root / "config.json"
    path.write_text(json.dumps(raw), encoding="utf-8")
    return poster.load_config(path)


class PosterTests(unittest.TestCase):
    def test_html_caption_template_escapes_filename_and_expands_variables(self):
        caption = poster._expand_caption(
            "Arquivo {{filename}} | base {{stem}} | ext {{ext}}",
            Path("A&B <x>.mp4"),
            "HTML",
        )
        self.assertEqual(caption, "Arquivo A&amp;B &lt;x&gt;.mp4 | base A&amp;B &lt;x&gt; | ext mp4")

    def test_caption_sidecar_and_default_caption(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            config = make_config(root)
            inbox = config["inbox_dir"]
            inbox.mkdir()
            media = inbox / "aula.mp4"
            media.write_bytes(b"fake video")
            (inbox / "aula.txt").write_text("Veja <a href=\"https://exemplo.com\">aqui</a>", encoding="utf-8")
            destinations = poster.destinations_from_config(config)
            post = poster.load_post(media, config, destinations)
            self.assertIn("href=", post.caption)
            self.assertEqual(post.destination_names, ("canal", "grupo"))

            (inbox / "outro.pdf").write_bytes(b"fake pdf")
            (root / "default-caption.txt").write_text("Padrão para {{filename}}", encoding="utf-8")
            second = poster.load_post(inbox / "outro.pdf", config, destinations)
            self.assertEqual(second.caption, "Padrão para outro.pdf")

    def test_txt_document_is_supported_with_extended_caption_sidecar(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            config = make_config(root)
            inbox = config["inbox_dir"]
            inbox.mkdir()
            media = inbox / "texto.txt"
            media.write_text("conteúdo do arquivo", encoding="utf-8")
            caption = inbox / "texto.txt.caption.txt"
            caption.write_text("Legenda de {{filename}}", encoding="utf-8")
            self.assertEqual(poster.list_media_files(inbox), [media])
            post = poster.load_post(media, config, poster.destinations_from_config(config))
            self.assertEqual(post.caption, "Legenda de texto.txt")

    def test_metadata_selects_only_configured_destinations_and_schedule_requires_timezone(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            config = make_config(root)
            inbox = config["inbox_dir"]
            inbox.mkdir()
            media = inbox / "aula.mp4"
            media.write_bytes(b"fake")
            metadata = inbox / "aula.json"
            metadata.write_text(json.dumps({"targets": ["canal"], "schedule_at": "2026-12-08T10:30:00-03:00"}))
            post = poster.load_post(media, config, poster.destinations_from_config(config))
            self.assertEqual(post.destination_names, ("canal",))
            self.assertEqual(post.scheduled_at.utcoffset().total_seconds(), -3 * 3600)

            metadata.write_text(json.dumps({"targets": ["desconhecido"]}))
            with self.assertRaisesRegex(ValueError, "allowlist"):
                poster.load_post(media, config, poster.destinations_from_config(config))

            metadata.write_text(json.dumps({"targets": ["canal", "canal"]}))
            with self.assertRaisesRegex(ValueError, "repetir"):
                poster.load_post(media, config, poster.destinations_from_config(config))

            with self.assertRaisesRegex(ValueError, "fuso"):
                poster.parse_schedule("2026-12-08T10:30:00")

    def test_sidecars_are_not_listed_as_uploads(self):
        with tempfile.TemporaryDirectory() as temp:
            inbox = Path(temp)
            media = inbox / "video.mp4"
            media.write_bytes(b"video")
            (inbox / "video.txt").write_text("caption")
            (inbox / "video.json").write_text("{}")
            (inbox / "orphan.txt").write_text("plain text document")
            (inbox / "CAPTION.txt").write_text("case-insensitive companion")
            (inbox / "Caption.MP4").write_bytes(b"video")
            self.assertEqual(
                poster.list_media_files(inbox),
                [inbox / "Caption.MP4", inbox / "orphan.txt", inbox / "video.mp4"],
            )

    def test_media_method_auto_and_document(self):
        self.assertEqual(poster.media_method(Path("foto.png"), "auto"), ("sendPhoto", "photo"))
        self.assertEqual(poster.media_method(Path("aula.mp4"), "auto"), ("sendVideo", "video"))
        self.assertEqual(poster.media_method(Path("arquivo.pdf"), "auto"), ("sendDocument", "document"))
        self.assertEqual(poster.media_method(Path("foto.png"), "document"), ("sendDocument", "document"))

    def test_state_store_tracks_and_resets_delivery(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            config = make_config(root)
            inbox = config["inbox_dir"]
            inbox.mkdir()
            media = inbox / "x.pdf"
            media.write_bytes(b"pdf")
            post = poster.load_post(media, config, poster.destinations_from_config(config))
            store = poster.StateStore(config["database_path"])
            store.ensure_post(post)
            store.ensure_delivery(post.post_id, "canal")
            store.update_delivery(post.post_id, "canal", "failed", attempts=1, last_error="rejected")
            self.assertEqual(store.get_delivery(post.post_id, "canal")["status"], "failed")
            self.assertEqual(store.reset_statuses(("failed",)), 1)
            self.assertEqual(store.get_delivery(post.post_id, "canal")["status"], "pending")

    def test_state_store_claim_is_atomic_and_only_claims_pending_once(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            config = make_config(root)
            inbox = config["inbox_dir"]
            inbox.mkdir()
            media = inbox / "x.pdf"
            media.write_bytes(b"pdf")
            post = poster.load_post(media, config, poster.destinations_from_config(config))
            store = poster.StateStore(config["database_path"])
            store.ensure_post(post)
            store.ensure_delivery(post.post_id, "canal")
            self.assertEqual(store.claim_delivery(post.post_id, "canal"), 1)
            self.assertIsNone(store.claim_delivery(post.post_id, "canal"))
            self.assertEqual(store.get_delivery(post.post_id, "canal")["status"], "sending")

    def test_config_rejects_empty_destinations(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            config = make_config(root)
            config["allowed_destinations"] = []
            self.assertTrue(any("pelo menos um destino" in item for item in poster.validate_config(config)))

    def test_success_archives_file_and_second_run_does_not_repost(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            config = make_config(root)
            inbox = config["inbox_dir"]
            inbox.mkdir()
            media = inbox / "aula.mp4"
            media.write_bytes(b"video")
            caption = inbox / "aula.txt"
            caption.write_text("Legenda", encoding="utf-8")
            engine = poster.Poster(config, "fake-token", logging.getLogger("test-noop"))
            calls = []

            def send_file(post, destination):
                calls.append((post.path.name, destination.name))
                return str(len(calls))

            engine.client.send_file = send_file
            engine.run_once()
            self.assertEqual(len(calls), 2)
            self.assertFalse(media.exists())
            self.assertTrue((config["archive_dir"] / "aula.mp4").exists())
            self.assertEqual(len(engine.store.list_statuses()), 2)

            engine.run_once()
            self.assertEqual(len(calls), 2)

    def test_ambiguous_delivery_is_not_retried_automatically(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            config = make_config(root)
            inbox = config["inbox_dir"]
            inbox.mkdir()
            media = inbox / "aula.pdf"
            media.write_bytes(b"pdf")
            engine = poster.Poster(config, "fake-token", logging.getLogger("test-noop"))
            calls = []

            def fail_ambiguously(post, destination):
                calls.append(destination.name)
                raise poster.AmbiguousDeliveryError("timeout incerto")

            engine.client.send_file = fail_ambiguously
            engine.run_once()
            engine.run_once()
            self.assertEqual(calls, ["canal", "grupo"])
            self.assertEqual(
                {row["status"] for row in engine.store.list_statuses()},
                {"uncertain"},
            )


if __name__ == "__main__":
    unittest.main()
