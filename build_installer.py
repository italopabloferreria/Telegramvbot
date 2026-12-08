from __future__ import annotations

import json
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path


ROOT = Path(__file__).resolve().parent
DIST = ROOT / "dist"
BUILD = ROOT / "build"
RESOURCE_FILES = (
    "README.md",
    "ARCHITECTURE.md",
    "config.example.json",
    ".env.example",
    "legenda-exemplo.txt",
    "default-caption.example.txt",
    "examples/post.example.json",
)


def run(command: list[str], *, cwd: Path = ROOT, capture: bool = False) -> subprocess.CompletedProcess:
    print("+", subprocess.list2cmdline(command))
    result = subprocess.run(command, cwd=cwd, check=False, text=True, capture_output=capture)
    if result.returncode:
        if capture:
            print(result.stdout)
            print(result.stderr, file=sys.stderr)
        raise subprocess.CalledProcessError(result.returncode, command)
    return result


def prepare_payload(app_exe: Path) -> Path:
    payload = BUILD / "installer-payload" / "payload"
    resources = payload / "resources"
    resources.mkdir(parents=True, exist_ok=True)
    shutil.copy2(app_exe, payload / "TelegramAutoPoster.exe")
    for relative in RESOURCE_FILES:
        source = ROOT / relative
        if not source.is_file():
            raise FileNotFoundError(f"Recurso de instalação ausente: {source}")
        destination = resources / relative
        destination.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(source, destination)
    return payload


def smoke_test_app(app_exe: Path) -> None:
    result = run([str(app_exe), "--help"], capture=True)
    if "Publica arquivos locais" not in (result.stdout or ""):
        raise RuntimeError("A ajuda da aplicação empacotada não foi encontrada.")

    with tempfile.TemporaryDirectory(prefix="telegram-poster-smoke-") as temp:
        root = Path(temp)
        inbox = root / "inbox"
        inbox.mkdir()
        media = inbox / "smoke.pdf"
        media.write_bytes(b"smoke fixture")
        (inbox / "smoke.txt").write_text("Prévia de teste", encoding="utf-8")
        config = {
            "inbox_dir": str(inbox),
            "archive_dir": str(root / "archive"),
            "database_path": str(root / "state.sqlite3"),
            "log_path": str(root / "poster.log"),
            "default_caption_file": None,
            "caption_parse_mode": "HTML",
            "caption_fallback": "error",
            "allowed_destinations": [{"name": "destino de teste", "chat_id": "@nao_enviar"}],
            "scan_interval_seconds": 1,
            "minimum_file_age_seconds": 0,
            "post_interval_seconds": 0,
            "request_timeout_seconds": 5,
            "max_attempts": 1,
            "retry_base_seconds": 1,
            "default_send_as": "auto",
            "archive_after_success": True,
        }
        config_path = root / "config.json"
        config_path.write_text(json.dumps(config, ensure_ascii=False), encoding="utf-8")
        result = run(
            [str(app_exe), "--config", str(config_path)],
            capture=True,
        )
        output = (result.stdout or "") + (result.stderr or "")
        if "smoke.pdf" not in output or "Prévia de teste" not in output:
            raise RuntimeError("Prévia do executável falhou ou não mostrou a fixture.")
        if media.exists() is False:
            raise RuntimeError("A prévia alterou/arquivou o arquivo de teste.")


def main() -> int:
    DIST.mkdir(parents=True, exist_ok=True)
    (BUILD / "app-work").mkdir(parents=True, exist_ok=True)
    (BUILD / "installer-work").mkdir(parents=True, exist_ok=True)
    (BUILD / "specs").mkdir(parents=True, exist_ok=True)

    run([sys.executable, "-m", "unittest", "discover", "-s", "tests", "-v"])
    pyinstaller = [sys.executable, "-m", "PyInstaller"]

    app_exe = DIST / "TelegramAutoPoster.exe"
    run(
        pyinstaller
        + [
            "--noconfirm",
            "--clean",
            "--onefile",
            "--console",
            "--collect-data",
            "certifi",
            "--name",
            "TelegramAutoPoster",
            "--distpath",
            str(DIST),
            "--workpath",
            str(BUILD / "app-work"),
            "--specpath",
            str(BUILD / "specs"),
            str(ROOT / "poster.py"),
        ]
    )
    smoke_test_app(app_exe)

    payload_root = prepare_payload(app_exe)
    setup_exe = DIST / "Instalar Telegram Auto Poster.exe"
    run(
        pyinstaller
        + [
            "--noconfirm",
            "--clean",
            "--onefile",
            "--windowed",
            "--name",
            "Instalar Telegram Auto Poster",
            "--distpath",
            str(DIST),
            "--workpath",
            str(BUILD / "installer-work"),
            "--specpath",
            str(BUILD / "specs"),
            "--add-data",
            f"{payload_root};payload",
            str(ROOT / "installer.py"),
        ]
    )

    self_test = subprocess.run([str(setup_exe), "--self-test"], check=False, timeout=60)
    if self_test.returncode:
        raise RuntimeError(f"Self-test do instalador falhou: exit {self_test.returncode}")

    print(f"App: {app_exe} ({app_exe.stat().st_size:,} bytes)")
    print(f"Instalador: {setup_exe} ({setup_exe.stat().st_size:,} bytes)")
    print("Build e smoke tests concluídos; nenhum envio ao Telegram foi feito.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

