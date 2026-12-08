from __future__ import annotations

import ctypes
import os
import shutil
import subprocess
import sys
import tkinter as tk
from pathlib import Path
from tkinter import filedialog, messagebox, ttk


APP_NAME = "Telegram Auto Poster"
RESOURCE_FILES = (
    "README.md",
    "ARCHITECTURE.md",
    "config.example.json",
    ".env.example",
    "legenda-exemplo.txt",
    "default-caption.example.txt",
    "examples/post.example.json",
)


def resource_root() -> Path:
    if getattr(sys, "frozen", False):
        return Path(getattr(sys, "_MEIPASS"))
    return Path(__file__).resolve().parent


def windows_known_folder(csidl: int) -> Path | None:
    if os.name != "nt":
        return None
    try:
        buffer = ctypes.create_unicode_buffer(32768)
        result = ctypes.windll.shell32.SHGetFolderPathW(None, csidl, None, 0, buffer)
        if result == 0 and buffer.value:
            return Path(buffer.value)
    except Exception:
        return None
    return None


def default_install_dir() -> Path:
    documents = windows_known_folder(5) or (Path.home() / "Documents")
    return documents / "Projetos" / APP_NAME / "Aplicativo"


def _ps_quote(value: str) -> str:
    return "'" + value.replace("'", "''") + "'"


def create_shortcut(link_path: Path, target_path: Path, arguments: str, working_dir: Path) -> None:
    link_path.parent.mkdir(parents=True, exist_ok=True)
    script = (
        "$ws = New-Object -ComObject WScript.Shell; "
        f"$sc = $ws.CreateShortcut({_ps_quote(str(link_path))}); "
        f"$sc.TargetPath = {_ps_quote(str(target_path))}; "
        f"$sc.Arguments = {_ps_quote(arguments)}; "
        f"$sc.WorkingDirectory = {_ps_quote(str(working_dir))}; "
        "$sc.Save()"
    )
    subprocess.run(
        ["powershell.exe", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", script],
        check=True,
        capture_output=True,
        text=True,
        timeout=20,
    )


def install_payload(
    target: Path,
    desktop_shortcut: bool = True,
    start_menu_shortcuts: bool = True,
) -> list[str]:
    payload = resource_root() / "payload"
    app_source = payload / "TelegramAutoPoster.exe"
    if not app_source.is_file():
        raise FileNotFoundError("O executável TelegramAutoPoster.exe não está incluído no instalador.")

    target = target.expanduser().resolve()
    target.mkdir(parents=True, exist_ok=True)
    shutil.copy2(app_source, target / "TelegramAutoPoster.exe")

    for relative_name in RESOURCE_FILES:
        source = payload / "resources" / relative_name
        if not source.is_file():
            raise FileNotFoundError(f"Recurso ausente no pacote: {relative_name}")
        destination = target / relative_name
        destination.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(source, destination)

    # Não substitui as configurações e segredos do usuário quando atualizar.
    if not (target / "config.json").exists():
        shutil.copy2(target / "config.example.json", target / "config.json")
    if not (target / ".env").exists():
        shutil.copy2(target / ".env.example", target / ".env")

    (target / "data" / "inbox").mkdir(parents=True, exist_ok=True)
    (target / "data" / "publicados").mkdir(parents=True, exist_ok=True)

    shortcut_errors: list[str] = []
    programs = windows_known_folder(0x0002) if start_menu_shortcuts else None  # CSIDL_PROGRAMS
    if programs:
        menu_dir = programs / APP_NAME
        shortcuts = (
            (menu_dir / "Prévia da fila.lnk", "--preview"),
            (menu_dir / "Monitorar pasta.lnk", "--watch"),
        )
        for shortcut, arguments in shortcuts:
            try:
                create_shortcut(shortcut, target / "TelegramAutoPoster.exe", arguments, target)
            except Exception as exc:
                shortcut_errors.append(f"{shortcut.name}: {exc}")

    if desktop_shortcut:
        desktop = windows_known_folder(0x0010)  # CSIDL_DESKTOPDIRECTORY
        if desktop:
            try:
                create_shortcut(
                    desktop / "Telegram Auto Poster - Prévia.lnk",
                    target / "TelegramAutoPoster.exe",
                    "--preview",
                    target,
                )
            except Exception as exc:
                shortcut_errors.append(f"atalho da área de trabalho: {exc}")

    return shortcut_errors


def self_test() -> int:
    payload = resource_root() / "payload"
    checks = [
        payload / "TelegramAutoPoster.exe",
        payload / "resources" / "config.example.json",
        payload / "resources" / "legenda-exemplo.txt",
        payload / "resources" / "README.md",
    ]
    missing = [str(path) for path in checks if not path.is_file()]
    if missing:
        print("Arquivos ausentes no pacote: " + "; ".join(missing))
        return 1
    if (payload / "TelegramAutoPoster.exe").stat().st_size < 100_000:
        print("O executável do aplicativo está menor que o esperado.")
        return 1
    import tempfile

    with tempfile.TemporaryDirectory(prefix="telegram-poster-install-test-") as temp:
        target = Path(temp) / "Aplicativo"
        install_payload(target, desktop_shortcut=False, start_menu_shortcuts=False)
        if not (target / "TelegramAutoPoster.exe").is_file():
            print("Instalação de teste não criou o executável.")
            return 1
        if not (target / "config.json").is_file() or not (target / ".env").is_file():
            print("Instalação de teste não criou os templates locais.")
            return 1
        if not (target / "data" / "inbox").is_dir():
            print("Instalação de teste não criou a pasta de entrada.")
            return 1
    return 0


def run_gui() -> int:
    if os.name != "nt":
        print("Este instalador foi criado para Windows.")
        return 2

    root = tk.Tk()
    root.title("Instalar Telegram Auto Poster")
    root.geometry("650x385")
    root.resizable(False, False)

    outer = ttk.Frame(root, padding=22)
    outer.pack(fill="both", expand=True)
    ttk.Label(outer, text="Telegram Auto Poster", font=("Segoe UI", 18, "bold")).pack(anchor="w")
    ttk.Label(
        outer,
        text="Instala o aplicativo e os componentes Python incluídos no pacote. Não precisa instalar Python nem pip.",
        wraplength=595,
    ).pack(anchor="w", pady=(8, 16))

    path_var = tk.StringVar(value=str(default_install_dir()))
    ttk.Label(outer, text="Pasta de instalação:").pack(anchor="w")
    path_row = ttk.Frame(outer)
    path_row.pack(fill="x", pady=(5, 12))
    path_entry = ttk.Entry(path_row, textvariable=path_var)
    path_entry.pack(side="left", fill="x", expand=True)

    def browse() -> None:
        initial = Path(path_var.get()).expanduser()
        selected = filedialog.askdirectory(
            title="Escolher pasta de instalação",
            initialdir=str(initial if initial.exists() else initial.parent),
            mustexist=False,
        )
        if selected:
            path_var.set(selected)

    ttk.Button(path_row, text="Procurar…", command=browse).pack(side="left", padx=(8, 0))

    desktop_var = tk.BooleanVar(value=True)
    ttk.Checkbutton(outer, text="Criar atalho de prévia na área de trabalho", variable=desktop_var).pack(
        anchor="w", pady=(0, 12)
    )

    status_var = tk.StringVar(value="As configurações existentes serão preservadas em atualizações.")
    ttk.Label(outer, textvariable=status_var, wraplength=595).pack(anchor="w", pady=(2, 14))

    button_row = ttk.Frame(outer)
    button_row.pack(side="bottom", fill="x")

    def install() -> None:
        chosen = path_var.get().strip()
        if not chosen:
            messagebox.showerror("Pasta inválida", "Escolha uma pasta de instalação.", parent=root)
            return
        try:
            target = Path(chosen)
            warnings = install_payload(target, desktop_var.get())
        except Exception as exc:
            messagebox.showerror("Falha na instalação", str(exc), parent=root)
            return

        status_var.set(f"Instalado em: {target.resolve()}")
        details = [
            "Instalação concluída.",
            "",
            "Agora edite config.json (destinos autorizados) e .env (token local do bot).",
            "Execute TelegramAutoPoster.exe --preview antes de ativar os envios.",
            "O instalador não criou bot nem publicou mensagens.",
        ]
        if warnings:
            details.extend(["", "Avisos de atalhos:", *warnings])
        messagebox.showinfo("Instalação concluída", "\n".join(details), parent=root)

    ttk.Button(button_row, text="Instalar", command=install).pack(side="right")
    ttk.Button(button_row, text="Fechar", command=root.destroy).pack(side="right", padx=(0, 8))
    root.mainloop()
    return 0


def main() -> int:
    if "--self-test" in sys.argv:
        return self_test()
    return run_gui()


if __name__ == "__main__":
    raise SystemExit(main())

