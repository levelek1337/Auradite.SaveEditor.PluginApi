import base64
import ctypes
import json
import queue
import sys
import threading
import tkinter as tk

# Enable PerMonitorV2 DPI awareness before creating the Tk window so dimensions match Auradite.
try:
    ctypes.windll.user32.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4))
except Exception:
    try:
        ctypes.windll.user32.SetProcessDPIAware()
    except Exception:
        pass


BG = "#000000"
CARD = "#0C0C10"
CYAN = "#00D2FF"
LIME = "#32CD32"
AMBER = "#FFC678"
TEXT = "#FFFFFF"
MUTED = "#90AABF"

raw_bytes = b""
REPLY_QUEUE = queue.Queue()
PENDING_CMDS = queue.Queue()


def send_cmd(cmd: str, expects_reply: bool = False) -> None:
    if expects_reply:
        PENDING_CMDS.put(cmd.split(" ", 1)[0].upper())
    try:
        sys.stdout.write(cmd + "\n")
        sys.stdout.flush()
    except Exception:
        pass


def stdin_reader_loop() -> None:
    try:
        for raw in sys.stdin:
            REPLY_QUEUE.put(raw.rstrip("\r\n"))
    except Exception:
        pass


def format_hex_preview(data: bytes, limit: int = 256) -> str:
    head = data[:limit]
    lines = []
    for i in range(0, len(head), 16):
        chunk = head[i : i + 16]
        hex_part = " ".join(f"{b:02X}" for b in chunk)
        ascii_part = "".join(chr(b) if 32 <= b <= 126 else "." for b in chunk)
        lines.append(f"{i:04X}: {hex_part:<47}  {ascii_part}")
    return "\n".join(lines) if lines else "(empty)"


def main() -> None:
    global raw_bytes
    threading.Thread(target=stdin_reader_loop, daemon=True).start()

    root = tk.Tk()
    root.overrideredirect(True)
    root.configure(bg=BG)
    root.geometry("610x254+0+0")

    outer = tk.Frame(root, bg=BG, padx=8, pady=6)
    outer.pack(fill="both", expand=True)

    # Top bar
    top = tk.Frame(outer, bg=BG)
    top.pack(fill="x", pady=(0, 6))

    tk.Label(
        top,
        text="AURADITE PYTHON PLUGIN EXAMPLE",
        bg=BG,
        fg=CYAN,
        font=("Segoe UI", 9, "bold"),
    ).pack(side="left")

    tk.Button(
        top,
        text="Standard Editor",
        bg=BG,
        fg=AMBER,
        relief="solid",
        bd=1,
        font=("Segoe UI", 8, "bold"),
        padx=8,
        command=lambda: (send_cmd("DETACH"), root.destroy()),
    ).pack(side="right")

    body = tk.Frame(outer, bg=BG)
    body.pack(fill="both", expand=True)

    # Left panel: host metadata + IPC action buttons
    left = tk.Frame(body, bg=CARD, highlightbackground="#1E3142", highlightthickness=1, width=230)
    left.pack(side="left", fill="y", padx=(0, 8))
    left.pack_propagate(False)

    game_var = tk.StringVar(value="Game: ...")
    title_var = tk.StringVar(value="TitleId: ...")
    blob_var = tk.StringVar(value="Blob: ...")
    xuid_var = tk.StringVar(value="XUID: ...")
    xuid_hex_var = tk.StringVar(value="XUID Hex: ...")
    uisize_var = tk.StringVar(value="UI Size: 610x254")
    status_var = tk.StringVar(value="Loading blob...")

    for var, fg_color in (
        (game_var, TEXT),
        (title_var, MUTED),
        (blob_var, MUTED),
        (xuid_var, LIME),
        (xuid_hex_var, CYAN),
        (uisize_var, MUTED),
    ):
        tk.Label(
            left,
            textvariable=var,
            bg=CARD,
            fg=fg_color,
            font=("Consolas", 8),
            anchor="w",
        ).pack(fill="x", padx=6, pady=1)

    is_text_mode = False

    def get_edited_bytes() -> bytes:
        if is_text_mode:
            return editor.get("1.0", "end-1c").encode("utf-8")
        return raw_bytes

    def refresh_host_info():
        send_cmd("INFO", expects_reply=True)
        send_cmd("UISIZE", expects_reply=True)
        send_cmd("XUID", expects_reply=True)
        send_cmd("XUIDHEX", expects_reply=True)
        send_cmd("GET_BLOB", expects_reply=True)

    def commit_local():
        b64 = base64.b64encode(get_edited_bytes()).decode("ascii")
        status_var.set("Committing locally...")
        send_cmd(f"COMMIT_B64 {b64}", expects_reply=True)

    def save_and_upload():
        b64 = base64.b64encode(get_edited_bytes()).decode("ascii")
        status_var.set("Uploading via Auradite...")
        send_cmd("STATUS Info Python plugin triggered Save & Upload...")
        send_cmd(f"SAVE_B64 {b64}", expects_reply=True)

    btns = tk.Frame(left, bg=CARD)
    btns.pack(fill="x", side="bottom", padx=6, pady=6)

    tk.Button(btns, text="Refresh Info (IPC)", bg=BG, fg=CYAN, relief="solid", bd=1, font=("Segoe UI", 8), command=refresh_host_info).pack(fill="x", pady=1)
    tk.Button(btns, text="Apply Local (COMMIT)", bg=BG, fg=CYAN, relief="solid", bd=1, font=("Segoe UI", 8), command=commit_local).pack(fill="x", pady=1)
    tk.Button(btns, text="Save & Upload (SAVE)", bg=BG, fg=LIME, relief="solid", bd=1, font=("Segoe UI", 8, "bold"), command=save_and_upload).pack(fill="x", pady=1)
    tk.Label(left, textvariable=status_var, bg=CARD, fg=AMBER, font=("Segoe UI", 8), wraplength=214, justify="left").pack(anchor="w", padx=6, pady=(4, 0))

    # Right panel: text/hex view
    right = tk.Frame(body, bg=CARD, highlightbackground="#1E3142", highlightthickness=1)
    right.pack(side="left", fill="both", expand=True)

    editor = tk.Text(
        right,
        bg="#06080C",
        fg="#D8ECFF",
        insertbackground=CYAN,
        font=("Consolas", 8),
        relief="flat",
        wrap="none",
    )
    editor.pack(fill="both", expand=True, padx=4, pady=4)

    def load_blob_into_editor(data: bytes) -> None:
        nonlocal is_text_mode
        global raw_bytes
        raw_bytes = data
        editor.delete("1.0", "end")
        try:
            decoded = raw_bytes.decode("utf-8")
            if "\x00" not in decoded:
                is_text_mode = True
                editor.insert("1.0", decoded)
            else:
                is_text_mode = False
                editor.insert("1.0", format_hex_preview(raw_bytes))
        except Exception:
            is_text_mode = False
            editor.insert("1.0", format_hex_preview(raw_bytes))
        status_var.set(f"Loaded {len(raw_bytes):,} bytes")

    def poll_replies():
        while True:
            try:
                reply = REPLY_QUEUE.get_nowait()
            except queue.Empty:
                break

            cmd = PENDING_CMDS.get_nowait() if not PENDING_CMDS.empty() else ""
            if cmd == "INFO" and reply.startswith("{"):
                try:
                    info = json.loads(reply)
                    game_var.set(f"Game: {info.get('gameName') or '-'}")
                    title_var.set(f"TitleId: {info.get('titleIdHex')} ({info.get('titleIdDecimal')})")
                    if info.get("blobName"):
                        blob_var.set(f"Blob: {info['blobName']}")
                    if info.get("xuid"):
                        xuid_var.set(f"XUID: {info['xuid']}")
                    if info.get("xuidHex"):
                        xuid_hex_var.set(f"XUID Hex: {info['xuidHex']}")
                except Exception:
                    pass
            elif cmd == "UISIZE" and "x" in reply:
                uisize_var.set(f"UI Size: {reply}")
                try:
                    w_str, h_str = reply.split("x", 1)
                    w, h = int(w_str), int(h_str)
                    if w > 100 and h > 100:
                        root.geometry(f"{w}x{h}+0+0")
                except Exception:
                    pass
            elif cmd == "XUID":
                xuid_var.set(f"XUID: {reply or '(none)'}")
            elif cmd == "XUIDHEX":
                xuid_hex_var.set(f"XUID Hex: {reply or '(none)'}")
            elif cmd == "GET_BLOB" and reply.startswith("BLOB_DATA "):
                try:
                    data = base64.b64decode(reply[10:].strip())
                    load_blob_into_editor(data)
                except Exception as ex:
                    status_var.set(f"Blob decode error: {ex}")
            elif cmd == "GET_BLOB" and reply == "BLOB_ERR":
                status_var.set("No active blob.")
            elif reply == "OK":
                status_var.set(f"{cmd or 'Action'} succeeded!")
            elif reply.startswith("ERR"):
                status_var.set(reply)

        root.after(80, poll_replies)

    root.update_idletasks()
    hwnd = ctypes.windll.user32.GetAncestor(root.winfo_id(), 2) or root.winfo_id()

    send_cmd(f"ATTACH {int(hwnd)}")
    refresh_host_info()
    send_cmd("STATUS Success Python example UI attached.")
    root.after(80, poll_replies)
    root.mainloop()


if __name__ == "__main__":
    main()
