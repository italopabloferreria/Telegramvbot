from __future__ import annotations

import argparse
import hashlib
import html
import json
import logging
import os
import sqlite3
import sys
import time
from contextlib import contextmanager
from dataclasses import dataclass
from datetime import datetime, timezone
from html.parser import HTMLParser
from pathlib import Path
from typing import Any
import requests


class ConfigurationError(Exception):
    pass


class TelegramAPIError(Exception):
    def __init__(self, code: int, description: str, retry_after: int | None = None):
        super().__init__(f"Telegram API rejected the request ({code}): {description}")
        self.code = code
        self.description = description
        self.retry_after = retry_after


class AmbiguousDeliveryError(Exception):
    pass


@dataclass(frozen=True)
class Destination:
    name: str
    chat_id: str


@dataclass(frozen=True)
class Post:
    path: Path
    relative_path: str
    post_id: str
    sha256: str
    caption: str
    parse_mode: str | None
    metadata: dict[str, Any]
    destination_names: tuple[str, ...]
    send_as: str
    scheduled_at: datetime | None

    @property
    def sidecars(self) -> list[Path]:
        candidates = [
            caption_sidecar(self.path),
            metadata_sidecar(self.path),
        ]
        return [p for p in candidates if p.exists() and p != self.path]


def load_dotenv(path: Path) -> None:
    """Load KEY=VALUE lines without overriding variables already in the process."""
    if not path.exists():
        return
    for raw_line in path.read_text(encoding="utf-8-sig").splitlines():
        line = raw_line.strip()
        if not line or line.startswith("#") or "=" not in line:
            continue
        key, value = line.split("=", 1)
        key = key.strip()
        value = value.strip()
        if len(value) >= 2 and value[0] == value[-1] and value[0] in {"'", '"'}:
            value = value[1:-1]
        if key:
            os.environ.setdefault(key, value)


def _resolve_path(root: Path, value: str | None, field: str) -> Path | None:
    if value is None or value == "":
        return None
    if not isinstance(value, str):
        raise ConfigurationError(f"{field} precisa ser uma string de caminho.")
    candidate = Path(value).expanduser()
    return candidate.resolve() if candidate.is_absolute() else (root / candidate).resolve()


def load_config(config_path: Path) -> dict[str, Any]:
    config_path = config_path.expanduser().resolve()
    if not config_path.is_file():
        raise ConfigurationError(
            f"Configuração não encontrada: {config_path}. Copie config.example.json para config.json."
        )
    try:
        raw = json.loads(config_path.read_text(encoding="utf-8-sig"))
    except json.JSONDecodeError as exc:
        raise ConfigurationError(f"JSON inválido em {config_path}: {exc}") from exc
    if not isinstance(raw, dict):
        raise ConfigurationError("A raiz de config.json precisa ser um objeto JSON.")

    root = config_path.parent
    raw["_project_root"] = root
    raw["_config_path"] = config_path
    for field in ("inbox_dir", "archive_dir", "database_path", "log_path", "default_caption_file"):
        raw[field] = _resolve_path(root, raw.get(field), field)

    raw.setdefault("caption_parse_mode", "HTML")
    raw.setdefault("caption_fallback", "error")
    raw.setdefault("allowed_destinations", [])
    raw.setdefault("scan_interval_seconds", 30)
    raw.setdefault("minimum_file_age_seconds", 3)
    raw.setdefault("post_interval_seconds", 3)
    raw.setdefault("request_timeout_seconds", 60)
    raw.setdefault("max_attempts", 5)
    raw.setdefault("retry_base_seconds", 30)
    raw.setdefault("default_send_as", "auto")
    raw.setdefault("archive_after_success", True)
    return raw


def validate_config(config: dict[str, Any], require_token: bool = False) -> list[str]:
    errors: list[str] = []
    for field in ("inbox_dir", "archive_dir", "database_path", "log_path"):
        if not isinstance(config.get(field), Path):
            errors.append(f"Campo obrigatório inválido ou ausente: {field}")

    if config.get("caption_parse_mode") not in (None, "HTML"):
        errors.append("caption_parse_mode deve ser HTML ou null.")
    if config.get("caption_fallback") not in ("filename", "empty", "error"):
        errors.append("caption_fallback deve ser filename, empty ou error.")
    if config.get("default_send_as") not in ("auto", "document"):
        errors.append("default_send_as deve ser auto ou document.")

    integer_fields = {
        "scan_interval_seconds": 1,
        "minimum_file_age_seconds": 0,
        "post_interval_seconds": 0,
        "request_timeout_seconds": 1,
        "max_attempts": 1,
        "retry_base_seconds": 1,
    }
    for field, minimum in integer_fields.items():
        value = config.get(field)
        if isinstance(value, bool) or not isinstance(value, (int, float)) or value < minimum:
            errors.append(f"{field} precisa ser um número maior ou igual a {minimum}.")

    destinations = config.get("allowed_destinations")
    if not isinstance(destinations, list) or not destinations:
        errors.append("allowed_destinations precisa ter pelo menos um destino autorizado.")
    else:
        names: set[str] = set()
        ids: set[str] = set()
        for index, entry in enumerate(destinations, start=1):
            if not isinstance(entry, dict):
                errors.append(f"Destino #{index} precisa ser um objeto.")
                continue
            name = entry.get("name")
            chat_id = entry.get("chat_id")
            if not isinstance(name, str) or not name.strip():
                errors.append(f"Destino #{index}: informe um name não vazio.")
                continue
            if not isinstance(chat_id, (str, int)) or not str(chat_id).strip():
                errors.append(f"Destino {name!r}: informe um chat_id.")
                continue
            name = name.strip()
            chat_id = str(chat_id).strip()
            if name in names:
                errors.append(f"Nome de destino duplicado: {name!r}.")
            if chat_id in ids:
                errors.append(f"chat_id duplicado: {chat_id!r}.")
            names.add(name)
            ids.add(chat_id)

    inbox = config.get("inbox_dir")
    archive = config.get("archive_dir")
    if isinstance(inbox, Path) and isinstance(archive, Path):
        if inbox == archive or inbox in archive.parents or archive in inbox.parents:
            errors.append("inbox_dir e archive_dir não podem ser a mesma pasta nem estar uma dentro da outra.")

    if require_token:
        token = os.environ.get("TELEGRAM_BOT_TOKEN", "").strip()
        if not token or token == "COLOQUE_SEU_TOKEN_AQUI":
            errors.append("TELEGRAM_BOT_TOKEN não encontrado; edite .env ou defina a variável de ambiente.")

    return errors


def destinations_from_config(config: dict[str, Any]) -> dict[str, Destination]:
    result: dict[str, Destination] = {}
    for entry in config.get("allowed_destinations", []):
        if isinstance(entry, dict) and entry.get("name") and entry.get("chat_id") is not None:
            name = str(entry["name"]).strip()
            result[name] = Destination(name=name, chat_id=str(entry["chat_id"]).strip())
    return result


def caption_sidecar(media_path: Path) -> Path:
    extended = Path(str(media_path) + ".caption.txt")
    if extended.exists():
        return extended
    if media_path.suffix.lower() != ".txt":
        return media_path.with_suffix(".txt")
    return extended


def metadata_sidecar(media_path: Path) -> Path:
    extended = Path(str(media_path) + ".meta.json")
    if extended.exists():
        return extended
    if media_path.suffix.lower() != ".json":
        return media_path.with_suffix(".json")
    return extended


def _has_media_sibling(path: Path) -> bool:
    for sibling in path.parent.iterdir():
        if not sibling.is_file() or sibling == path:
            continue
        if sibling.name.lower().endswith((".caption.txt", ".meta.json")):
            continue
        if sibling.stem.casefold() == path.stem.casefold() and sibling.suffix.lower() not in (".txt", ".json"):
            return True
    return False


def is_sidecar(path: Path) -> bool:
    name = path.name.lower()
    if name.endswith(".caption.txt") or name.endswith(".meta.json"):
        return True
    if path.suffix.lower() in (".txt", ".json") and _has_media_sibling(path):
        return True
    return False


def list_media_files(inbox: Path) -> list[Path]:
    if not inbox.exists():
        inbox.mkdir(parents=True, exist_ok=True)
    if not inbox.is_dir():
        raise ConfigurationError(f"inbox_dir não é uma pasta: {inbox}")
    return sorted(
        (p for p in inbox.rglob("*") if p.is_file() and not p.name.startswith(".") and not is_sidecar(p)),
        key=lambda p: str(p).casefold(),
    )


def file_sha256(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        for chunk in iter(lambda: handle.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def parse_schedule(value: Any) -> datetime | None:
    if value is None or value == "":
        return None
    if not isinstance(value, str):
        raise ValueError("schedule_at precisa ser uma data/hora ISO-8601 em texto.")
    try:
        parsed = datetime.fromisoformat(value)
    except ValueError as exc:
        raise ValueError("schedule_at inválido. Exemplo: 2026-12-08T10:30:00-03:00") from exc
    if parsed.tzinfo is None or parsed.utcoffset() is None:
        raise ValueError("schedule_at precisa incluir fuso horário, como -03:00 ou Z.")
    return parsed


def _expand_caption(caption: str, media_path: Path, parse_mode: str | None) -> str:
    values = {
        "filename": media_path.name,
        "stem": media_path.stem,
        "ext": media_path.suffix.lstrip("."),
    }
    if parse_mode == "HTML":
        values = {key: html.escape(value, quote=False) for key, value in values.items()}
    for key, value in values.items():
        caption = caption.replace("{{" + key + "}}", value)
    return caption.strip()


def load_post(
    media_path: Path,
    config: dict[str, Any],
    destinations: dict[str, Destination],
) -> Post:
    inbox = config["inbox_dir"]
    try:
        relative = media_path.resolve().relative_to(inbox.resolve()).as_posix()
    except ValueError as exc:
        raise ValueError(f"Arquivo fora da pasta de entrada: {media_path}") from exc

    metadata_path = metadata_sidecar(media_path)
    metadata: dict[str, Any] = {}
    if metadata_path.exists():
        try:
            parsed = json.loads(metadata_path.read_text(encoding="utf-8-sig"))
        except json.JSONDecodeError as exc:
            raise ValueError(f"JSON inválido em {metadata_path.name}: {exc}") from exc
        if not isinstance(parsed, dict):
            raise ValueError(f"{metadata_path.name} precisa conter um objeto JSON.")
        metadata = parsed

    scheduled_at = parse_schedule(metadata.get("schedule_at"))
    raw_targets = metadata.get("targets")
    if raw_targets is None:
        destination_names = tuple(destinations.keys())
    else:
        if not isinstance(raw_targets, list) or not all(isinstance(item, str) for item in raw_targets):
            raise ValueError("targets no sidecar JSON precisa ser uma lista de nomes de destinos.")
        unknown = [name for name in raw_targets if name not in destinations]
        if unknown:
            raise ValueError(f"Destino(s) fora da allowlist/configuração: {', '.join(unknown)}")
        if not raw_targets:
            raise ValueError("targets vazio; omita a propriedade para usar todos os destinos.")
        if len(set(raw_targets)) != len(raw_targets):
            raise ValueError("targets não pode repetir o mesmo destino.")
        destination_names = tuple(raw_targets)

    send_as = metadata.get("send_as", config["default_send_as"])
    if send_as not in ("auto", "document"):
        raise ValueError("send_as deve ser auto ou document.")

    parse_mode = metadata.get("parse_mode", config["caption_parse_mode"])
    if parse_mode not in (None, "HTML"):
        raise ValueError("parse_mode deve ser HTML ou null.")

    caption_path = caption_sidecar(media_path)
    if caption_path.exists():
        raw_caption = caption_path.read_text(encoding="utf-8-sig")
    elif config["default_caption_file"] and config["default_caption_file"].is_file():
        raw_caption = config["default_caption_file"].read_text(encoding="utf-8-sig")
    else:
        fallback = config["caption_fallback"]
        if fallback == "filename":
            raw_caption = media_path.name
        elif fallback == "empty":
            raw_caption = ""
        else:
            raise ValueError(f"Sem legenda para {media_path.name}; crie um .txt correspondente.")
    caption = _expand_caption(raw_caption, media_path, parse_mode)

    content_hash = file_sha256(media_path)
    post_id = hashlib.sha256(f"{relative}\0{content_hash}".encode("utf-8")).hexdigest()
    return Post(
        path=media_path,
        relative_path=relative,
        post_id=post_id,
        sha256=content_hash,
        caption=caption,
        parse_mode=parse_mode,
        metadata=metadata,
        destination_names=destination_names,
        send_as=send_as,
        scheduled_at=scheduled_at,
    )


def media_method(path: Path, send_as: str) -> tuple[str, str]:
    if send_as == "document":
        return "sendDocument", "document"
    suffix = path.suffix.lower()
    if suffix in {".jpg", ".jpeg", ".png"}:
        return "sendPhoto", "photo"
    if suffix == ".mp4":
        return "sendVideo", "video"
    if suffix in {".mp3", ".m4a"}:
        return "sendAudio", "audio"
    return "sendDocument", "document"


class StateStore:
    def __init__(self, path: Path):
        path.parent.mkdir(parents=True, exist_ok=True)
        self.path = path
        with self.connect() as db:
            db.execute("PRAGMA journal_mode=WAL")
            db.execute(
                """CREATE TABLE IF NOT EXISTS posts (
                    post_id TEXT PRIMARY KEY,
                    sha256 TEXT NOT NULL,
                    relative_path TEXT NOT NULL,
                    caption TEXT NOT NULL,
                    metadata_json TEXT NOT NULL,
                    created_at TEXT NOT NULL
                )"""
            )
            db.execute(
                """CREATE TABLE IF NOT EXISTS deliveries (
                    post_id TEXT NOT NULL,
                    target_name TEXT NOT NULL,
                    status TEXT NOT NULL,
                    attempts INTEGER NOT NULL DEFAULT 0,
                    message_id TEXT,
                    last_error TEXT,
                    next_attempt_at REAL NOT NULL DEFAULT 0,
                    updated_at TEXT NOT NULL,
                    PRIMARY KEY (post_id, target_name),
                    FOREIGN KEY(post_id) REFERENCES posts(post_id)
                )"""
            )

    @contextmanager
    def connect(self):
        db = sqlite3.connect(self.path, timeout=30)
        db.row_factory = sqlite3.Row
        db.execute("PRAGMA foreign_keys=ON")
        try:
            yield db
            db.commit()
        except Exception:
            db.rollback()
            raise
        finally:
            db.close()

    def ensure_post(self, post: Post) -> None:
        with self.connect() as db:
            db.execute(
                """INSERT OR IGNORE INTO posts
                   (post_id, sha256, relative_path, caption, metadata_json, created_at)
                   VALUES (?, ?, ?, ?, ?, ?)""",
                (
                    post.post_id,
                    post.sha256,
                    post.relative_path,
                    post.caption,
                    json.dumps(post.metadata, ensure_ascii=False),
                    datetime.now(timezone.utc).isoformat(),
                ),
            )

    def ensure_delivery(self, post_id: str, target_name: str) -> None:
        with self.connect() as db:
            db.execute(
                """INSERT OR IGNORE INTO deliveries
                   (post_id, target_name, status, updated_at)
                   VALUES (?, ?, 'pending', ?)""",
                (post_id, target_name, datetime.now(timezone.utc).isoformat()),
            )

    def get_delivery(self, post_id: str, target_name: str) -> dict[str, Any]:
        with self.connect() as db:
            row = db.execute(
                "SELECT * FROM deliveries WHERE post_id=? AND target_name=?",
                (post_id, target_name),
            ).fetchone()
        return dict(row) if row else {}

    def claim_delivery(self, post_id: str, target_name: str) -> int | None:
        """Atomically claim a pending delivery so two local runs cannot send it twice."""
        now = time.time()
        with self.connect() as db:
            cursor = db.execute(
                """UPDATE deliveries
                   SET status='sending', attempts=attempts+1, last_error=NULL, updated_at=?
                   WHERE post_id=? AND target_name=? AND status='pending' AND next_attempt_at<=?""",
                (datetime.now(timezone.utc).isoformat(), post_id, target_name, now),
            )
            if cursor.rowcount != 1:
                return None
            row = db.execute(
                "SELECT attempts FROM deliveries WHERE post_id=? AND target_name=?",
                (post_id, target_name),
            ).fetchone()
            return int(row["attempts"])

    def update_delivery(
        self,
        post_id: str,
        target_name: str,
        status: str,
        *,
        attempts: int | None = None,
        message_id: str | None = None,
        last_error: str | None = None,
        next_attempt_at: float = 0,
    ) -> None:
        with self.connect() as db:
            current = db.execute(
                "SELECT attempts FROM deliveries WHERE post_id=? AND target_name=?",
                (post_id, target_name),
            ).fetchone()
            current_attempts = int(current["attempts"]) if current else 0
            db.execute(
                """UPDATE deliveries
                   SET status=?, attempts=?, message_id=COALESCE(?, message_id),
                       last_error=?, next_attempt_at=?, updated_at=?
                   WHERE post_id=? AND target_name=?""",
                (
                    status,
                    current_attempts if attempts is None else attempts,
                    message_id,
                    last_error,
                    next_attempt_at,
                    datetime.now(timezone.utc).isoformat(),
                    post_id,
                    target_name,
                ),
            )

    def recover_inflight(self) -> int:
        with self.connect() as db:
            cursor = db.execute(
                """UPDATE deliveries SET status='uncertain',
                   last_error='Processo terminou enquanto o envio estava em andamento; verifique o destino.',
                   updated_at=? WHERE status='sending'""",
                (datetime.now(timezone.utc).isoformat(),),
            )
            return cursor.rowcount

    def reset_statuses(self, statuses: tuple[str, ...]) -> int:
        if not statuses:
            return 0
        placeholders = ",".join("?" for _ in statuses)
        with self.connect() as db:
            cursor = db.execute(
                f"""UPDATE deliveries SET status='pending', next_attempt_at=0,
                    last_error=NULL, updated_at=?
                    WHERE status IN ({placeholders})""",
                (datetime.now(timezone.utc).isoformat(), *statuses),
            )
            return cursor.rowcount

    def list_statuses(self) -> list[dict[str, Any]]:
        with self.connect() as db:
            rows = db.execute(
                """SELECT p.relative_path, d.target_name, d.status, d.attempts,
                          d.message_id, d.last_error, d.updated_at
                   FROM deliveries d JOIN posts p USING(post_id)
                   ORDER BY p.created_at, d.target_name"""
            ).fetchall()
        return [dict(row) for row in rows]


class TelegramClient:
    def __init__(self, token: str, timeout: int):
        self.token = token
        self.timeout = timeout
        self.session = requests.Session()

    def send_file(self, post: Post, destination: Destination) -> str:
        method, field = media_method(post.path, post.send_as)
        data: dict[str, str] = {"chat_id": destination.chat_id}
        if post.caption:
            data["caption"] = post.caption
            if post.parse_mode:
                data["parse_mode"] = post.parse_mode

        # The token is kept out of logs and errors; do not log this URL.
        url = f"https://api.telegram.org/bot{self.token}/{method}"
        try:
            with post.path.open("rb") as file_handle:
                response = self.session.post(
                    url,
                    data=data,
                    files={field: (post.path.name, file_handle, "application/octet-stream")},
                    timeout=(15, self.timeout),
                )
        except requests.RequestException as exc:
            raise AmbiguousDeliveryError(
                f"Falha de rede sem confirmação; verifique {destination.name} antes de repetir ({type(exc).__name__})."
            ) from exc

        try:
            payload = response.json()
        except ValueError as exc:
            raise AmbiguousDeliveryError(
                f"Resposta HTTP {response.status_code} sem JSON válido; confira o destino manualmente."
            ) from exc

        if response.status_code >= 500:
            raise AmbiguousDeliveryError(
                f"Servidor respondeu HTTP {response.status_code}; resultado do envio pode ser ambíguo."
            )
        if not payload.get("ok"):
            parameters = payload.get("parameters") or {}
            raise TelegramAPIError(
                int(payload.get("error_code", response.status_code)),
                str(payload.get("description", "Erro sem descrição")),
                int(parameters["retry_after"]) if parameters.get("retry_after") else None,
            )

        result = payload.get("result") or {}
        message_id = result.get("message_id", "")
        return str(message_id)


class Poster:
    def __init__(self, config: dict[str, Any], token: str, logger: logging.Logger):
        self.config = config
        self.destinations = destinations_from_config(config)
        self.store = StateStore(config["database_path"])
        self.client = TelegramClient(token, int(config["request_timeout_seconds"]))
        self.logger = logger
        self.last_send = 0.0

    def _wait_rate_limit(self) -> None:
        minimum = float(self.config["post_interval_seconds"])
        elapsed = time.monotonic() - self.last_send
        if self.last_send and elapsed < minimum:
            time.sleep(minimum - elapsed)

    def preview(self) -> int:
        now = datetime.now(timezone.utc)
        files = list_media_files(self.config["inbox_dir"])
        shown = 0
        for path in files:
            age = time.time() - path.stat().st_mtime
            if age < float(self.config["minimum_file_age_seconds"]):
                print(f"AGUARDANDO idade mínima ({age:.1f}s): {path.name}")
                continue
            try:
                post = load_post(path, self.config, self.destinations)
            except Exception as exc:
                print(f"ERRO {path.name}: {exc}")
                continue
            if post.scheduled_at and post.scheduled_at.astimezone(timezone.utc) > now:
                print(f"AGENDADO para {post.scheduled_at.isoformat()}: {path.name}")
                continue
            print(f"\nARQUIVO: {post.relative_path}")
            print(f"FORMATO: {media_method(path, post.send_as)[0]}")
            print(f"DESTINOS: {', '.join(post.destination_names)}")
            print(f"LEGENDA:\n{post.caption or '(sem legenda)'}")
            shown += 1
        if shown == 0:
            print("Nenhum arquivo pronto para publicação.")
        return shown

    def run_once(self, retry_failed: bool = False, retry_uncertain: bool = False) -> None:
        if retry_failed:
            count = self.store.reset_statuses(("failed",))
            self.logger.warning("Entregas failed redefinidas para pending: %s", count)
        if retry_uncertain:
            count = self.store.reset_statuses(("uncertain",))
            self.logger.warning("Entregas uncertain redefinidas; possível duplicação: %s", count)

        self._process_ready_files()

    def watch(self, retry_failed: bool = False, retry_uncertain: bool = False) -> None:
        if retry_failed:
            count = self.store.reset_statuses(("failed",))
            self.logger.warning("Entregas failed redefinidas para pending: %s", count)
        if retry_uncertain:
            count = self.store.reset_statuses(("uncertain",))
            self.logger.warning("Entregas uncertain redefinidas; possível duplicação: %s", count)

        self.logger.info("Monitorando %s. Ctrl+C para parar.", self.config["inbox_dir"])
        while True:
            self._process_ready_files()
            time.sleep(float(self.config["scan_interval_seconds"]))

    def _process_ready_files(self) -> None:
        now_utc = datetime.now(timezone.utc)
        minimum_age = float(self.config["minimum_file_age_seconds"])
        for path in list_media_files(self.config["inbox_dir"]):
            try:
                if time.time() - path.stat().st_mtime < minimum_age:
                    self.logger.info("Aguardando cópia terminar: %s", path.name)
                    continue
                post = load_post(path, self.config, self.destinations)
                if post.scheduled_at and post.scheduled_at.astimezone(timezone.utc) > now_utc:
                    continue
                self._process_post(post)
            except Exception as exc:
                self.logger.exception("Não foi possível processar %s: %s", path.name, exc)

    def _process_post(self, post: Post) -> None:
        self.store.ensure_post(post)
        any_pending = False
        all_sent = True

        for target_name in post.destination_names:
            destination = self.destinations[target_name]
            self.store.ensure_delivery(post.post_id, target_name)
            delivery = self.store.get_delivery(post.post_id, target_name)
            status = delivery["status"]

            if status == "sent":
                continue
            all_sent = False
            if status == "uncertain":
                self.logger.error(
                    "Envio uncertain; não será repetido sem confirmação: %s -> %s",
                    post.path.name,
                    target_name,
                )
                continue
            if status == "failed":
                self.logger.error(
                    "Envio failed; corrija a causa e execute --retry-failed: %s -> %s (%s)",
                    post.path.name,
                    target_name,
                    delivery.get("last_error"),
                )
                continue
            if status == "sending":
                self.store.update_delivery(
                    post.post_id, target_name, "uncertain",
                    last_error="Estado sending recuperado sem confirmação; verifique manualmente.",
                )
                continue
            if status == "pending" and float(delivery.get("next_attempt_at") or 0) > time.time():
                any_pending = True
                continue

            self._wait_rate_limit()
            attempts = self.store.claim_delivery(post.post_id, target_name)
            if attempts is None:
                self.logger.info("Entrega já reivindicada por outra execução: %s -> %s", post.path.name, target_name)
                continue
            self.logger.info("Enviando %s para %s (tentativa %s)", post.path.name, target_name, attempts)
            try:
                message_id = self.client.send_file(post, destination)
            except TelegramAPIError as exc:
                if exc.code == 429 and attempts < int(self.config["max_attempts"]):
                    retry_seconds = exc.retry_after or int(self.config["retry_base_seconds"])
                    self.store.update_delivery(
                        post.post_id,
                        target_name,
                        "pending",
                        attempts=attempts,
                        last_error=str(exc),
                        next_attempt_at=time.time() + retry_seconds,
                    )
                    self.logger.warning("Rate limit para %s; nova tentativa em %ss.", target_name, retry_seconds)
                    any_pending = True
                else:
                    self.store.update_delivery(
                        post.post_id, target_name, "failed", attempts=attempts, last_error=str(exc)
                    )
                    self.logger.error("Telegram rejeitou %s -> %s: %s", post.path.name, target_name, exc)
                continue
            except AmbiguousDeliveryError as exc:
                self.store.update_delivery(
                    post.post_id, target_name, "uncertain", attempts=attempts, last_error=str(exc)
                )
                self.logger.error("Envio ambíguo para %s -> %s: %s", post.path.name, target_name, exc)
                continue

            self.last_send = time.monotonic()
            self.store.update_delivery(
                post.post_id,
                target_name,
                "sent",
                attempts=attempts,
                message_id=message_id,
                last_error=None,
            )
            self.logger.info("Publicado %s em %s (message_id=%s)", post.path.name, target_name, message_id)

        statuses = [
            self.store.get_delivery(post.post_id, name).get("status")
            for name in post.destination_names
        ]
        all_sent = bool(statuses) and all(status == "sent" for status in statuses)
        if all_sent and self.config.get("archive_after_success", True):
            self._archive_post(post)
        elif any_pending:
            self.logger.info("Post aguardando janela de retry: %s", post.path.name)

    def _archive_post(self, post: Post) -> None:
        if not post.path.exists():
            return
        archive_root: Path = self.config["archive_dir"]
        destination = archive_root / post.relative_path
        destination.parent.mkdir(parents=True, exist_ok=True)
        if destination.exists():
            destination = destination.with_name(f"{destination.stem}__{post.post_id[:8]}{destination.suffix}")
        try:
            post.path.replace(destination)
            for sidecar in post.sidecars:
                if sidecar.exists():
                    sidecar_destination = destination.with_name(
                        destination.name + (".caption.txt" if sidecar == caption_sidecar(post.path) else ".meta.json")
                    )
                    if sidecar_destination.exists():
                        sidecar_destination = sidecar_destination.with_name(
                            sidecar_destination.name + f".{post.post_id[:8]}"
                        )
                    sidecar.replace(sidecar_destination)
            self.logger.info("Arquivado: %s", destination)
        except OSError as exc:
            self.logger.exception("Envio concluído, mas não foi possível arquivar %s: %s", post.path.name, exc)


def configure_logging(log_path: Path) -> logging.Logger:
    log_path.parent.mkdir(parents=True, exist_ok=True)
    logger = logging.getLogger("telegram_auto_poster")
    logger.setLevel(logging.INFO)
    logger.handlers.clear()
    formatter = logging.Formatter("%(asctime)s %(levelname)s %(message)s")
    file_handler = logging.FileHandler(log_path, encoding="utf-8")
    file_handler.setFormatter(formatter)
    console_handler = logging.StreamHandler(sys.stdout)
    console_handler.setFormatter(formatter)
    logger.addHandler(file_handler)
    logger.addHandler(console_handler)
    return logger


def make_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description="Publica arquivos locais em destinos Telegram permitidos.")
    if getattr(sys, "frozen", False):
        default_config = Path(sys.executable).resolve().parent / "config.json"
    else:
        default_config = Path(__file__).resolve().parent / "config.json"
    parser.add_argument("--config", default=str(default_config), help="Caminho de config.json.")
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--validate", action="store_true", help="Valida configuração e token; não envia.")
    mode.add_argument("--preview", action="store_true", help="Mostra a fila sem enviar.")
    mode.add_argument("--once", action="store_true", help="Processa a fila pronta uma vez.")
    mode.add_argument("--watch", action="store_true", help="Monitora a pasta continuamente.")
    mode.add_argument("--status", action="store_true", help="Lista entregas registradas no SQLite.")
    parser.add_argument("--retry-failed", action="store_true", help="Permite repetir falhas rejeitadas pela API.")
    parser.add_argument(
        "--retry-uncertain", action="store_true",
        help="Repete envios ambíguos; só use após verificar manualmente se houve publicação.",
    )
    parser.add_argument(
        "--confirm-possible-duplicate", action="store_true",
        help="Confirma que você aceita o risco de duplicar mensagens ao repetir uncertain.",
    )
    return parser


def main(argv: list[str] | None = None) -> int:
    args = make_parser().parse_args(argv)
    if args.retry_uncertain and not args.confirm_possible_duplicate:
        print("ERRO: --retry-uncertain exige --confirm-possible-duplicate.", file=sys.stderr)
        return 2
    if args.confirm_possible_duplicate and not args.retry_uncertain:
        print("ERRO: --confirm-possible-duplicate só pode ser usado com --retry-uncertain.", file=sys.stderr)
        return 2
    if not (args.validate or args.preview or args.once or args.watch or args.status):
        if args.retry_failed or args.retry_uncertain:
            print("ERRO: use --once ou --watch junto com opções de retry.", file=sys.stderr)
            return 2
        args.preview = True
    config_path = Path(args.config).expanduser().resolve()
    load_dotenv(config_path.parent / ".env")

    try:
        config = load_config(config_path)
    except ConfigurationError as exc:
        print(f"ERRO: {exc}", file=sys.stderr)
        return 2

    require_token = not (args.preview or args.status)
    errors = validate_config(config, require_token=require_token)
    if errors:
        for error in errors:
            print(f"ERRO: {error}", file=sys.stderr)
        return 2

    if args.validate:
        config["inbox_dir"].mkdir(parents=True, exist_ok=True)
        print("Configuração válida. Nenhuma mensagem foi enviada.")
        return 0

    logger = configure_logging(config["log_path"])
    token = os.environ.get("TELEGRAM_BOT_TOKEN", "").strip()
    poster = Poster(config, token, logger)
    recovered = poster.store.recover_inflight()
    if recovered:
        logger.warning("%s entrega(s) em andamento foram marcadas uncertain; revise antes de repetir.", recovered)

    if args.preview:
        poster.preview()
        return 0
    if args.status:
        rows = poster.store.list_statuses()
        if not rows:
            print("Ainda não há entregas registradas.")
            return 0
        for row in rows:
            print(
                f"{row['status']:10} | {row['relative_path']} | {row['target_name']} | "
                f"tentativas={row['attempts']} | message_id={row['message_id'] or '-'}"
            )
            if row["last_error"]:
                print(f"  erro: {row['last_error']}")
        return 0

    if args.watch:
        try:
            poster.watch(args.retry_failed, args.retry_uncertain)
        except KeyboardInterrupt:
            logger.info("Monitoramento interrompido pelo usuário.")
        return 0

    # O modo padrão é uma execução única para evitar envio acidental em loop.
    poster.run_once(args.retry_failed, args.retry_uncertain)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

