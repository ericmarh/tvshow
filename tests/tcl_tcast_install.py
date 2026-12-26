"""Install an APK on TCL/FFALCON (雷鸟) TVs that reject `adb install`.

Some China-market TCL/FFALCON firmwares (e.g. tcl_mt5879_cn, Android 11)
return INSTALL_FAILED_VERIFICATION_FAILURE for every adb/pm install. The
built-in T-Cast app can still install a locally offered APK after the user
confirms a prompt on the TV. This helper serves the APK over HTTP and sends
the T-Cast MANAGE_APP command on TCP 6553. It auto-confirms only when the TV
reports `confirm_pending` and an ADB device is authorized.

Protocol notes came from the community project:
https://github.com/no10playerzyf/tcl-ffalcon-tv-sideload
"""
import argparse
import http.server
import json
import socket
import struct
import subprocess
import threading
import time
import functools
import os


def frame(text: str) -> bytes:
    b = text.encode("utf-8")
    return struct.pack(">i", len(b)) + b


def adb_shell(adb, serial, *args, timeout=8):
    try:
        return subprocess.run(
            [adb, "-s", serial, "shell", *args],
            capture_output=True, text=True, timeout=timeout,
        )
    except Exception as e:
        print("adb error:", e, flush=True)
        return None


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--tv", default="192.168.1.200")
    ap.add_argument("--apk", default=r"D:\APP\AI\apk\tvshow\dist\tvshow-receiver.apk")
    ap.add_argument("--package", default="com.tvshow.receiver")
    ap.add_argument("--name", default="TVShow")
    ap.add_argument("--port", type=int, default=47891)
    ap.add_argument("--adb", default=r"D:\APP\AI\apk\tvshow\.tools\platform-tools\adb.exe")
    ap.add_argument("--timeout", type=int, default=120)
    ap.add_argument("--no-auto-confirm", action="store_true")
    args = ap.parse_args()
    serial = args.tv + ":5555"
    apk = args.apk
    print("APK:", apk, os.path.getsize(apk), "bytes", flush=True)

    # Determine which local address the TV can reach.
    probe = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    probe.connect((args.tv, 9))
    host = probe.getsockname()[0]
    probe.close()
    url = f"http://{host}:{args.port}/tvshow-receiver.apk"
    print("URL:", url, flush=True)

    class Handler(http.server.SimpleHTTPRequestHandler):
        def log_message(self, fmt, *a):
            print("HTTP:", fmt % a, flush=True)

        def do_GET(self):
            if self.path != "/tvshow-receiver.apk":
                self.send_error(404)
                return
            with open(apk, "rb") as f:
                data = f.read()
            self.send_response(200)
            self.send_header("Content-Type", "application/vnd.android.package-archive")
            self.send_header("Content-Length", str(len(data)))
            self.send_header("Connection", "close")
            self.end_headers()
            self.wfile.write(data)
            print("HTTP: served APK", len(data), flush=True)

    server = http.server.ThreadingHTTPServer(("0.0.0.0", args.port), Handler)
    serving = threading.Thread(target=server.serve_forever, daemon=True)
    serving.start()
    print("HTTP server listening", flush=True)

    sock = socket.create_connection((args.tv, 6553), timeout=6)
    sock.settimeout(1.0)
    messages = []
    confirmed = threading.Event()
    done = threading.Event()
    lock = threading.Lock()

    def reader():
        buf = b""
        try:
            while True:
                data = sock.recv(8192)
                if not data:
                    print("TCast connection closed", flush=True)
                    break
                buf += data
                while len(buf) >= 4:
                    (n,) = struct.unpack(">i", buf[:4])
                    if n <= 0 or n > 4 * 1024 * 1024 or len(buf) < 4 + n:
                        break
                    text = buf[4:4 + n].decode("utf-8", "replace")
                    buf = buf[4 + n:]
                    with lock:
                        messages.append(text)
                    print("[TV]", text[:500], flush=True)
                    if "confirm_pending" in text:
                        confirmed.set()
                    if "onReceive: code=0" in text or "安装完成" in text:
                        done.set()
                    if "code=0" in text and ("INSTALL" in text or "PROGRESS" in text):
                        done.set()
        except socket.timeout:
            pass
        except Exception as e:
            print("TCast reader:", repr(e), flush=True)

    threading.Thread(target=reader, daemon=True).start()
    print("Sending T-Cast handshake", flush=True)
    sock.sendall(frame("159>>0>>0"))
    time.sleep(0.6)
    print("Sending T-Cast install command", flush=True)
    sock.sendall(frame(">>".join(["223", "INSTALL", args.package, args.name, url, "2"])))

    start = time.monotonic()
    next_heartbeat = start + 7
    attempted_confirm = False
    while time.monotonic() - start < args.timeout:
        now = time.monotonic()
        if confirmed.is_set() and not attempted_confirm and not args.no_auto_confirm:
            attempted_confirm = True
            print("TV shows confirm_pending; sending RIGHT + OK key events", flush=True)
            time.sleep(1.0)
            adb_shell(args.adb, serial, "input", "keyevent", "22")
            time.sleep(0.5)
            adb_shell(args.adb, serial, "input", "keyevent", "23")
            print("Confirmation keys sent", flush=True)
        if done.is_set():
            print("TV reported success", flush=True)
            break
        # Also check package manager installation state.
        if attempted_confirm:
            r = adb_shell(args.adb, serial, "dumpsys", "package", args.package)
            out = (r.stdout or "") if r else ""
            if "versionCode=35" in out:
                print("PackageManager reports versionCode=35 installed", flush=True)
                break
        if now >= next_heartbeat:
            try:
                sock.sendall(frame("150>>1"))
                print("heartbeat", flush=True)
            except Exception as e:
                print("heartbeat failed:", repr(e), flush=True)
            next_heartbeat = now + 7
        time.sleep(0.25)
    else:
        print("TIMEOUT waiting for install", flush=True)
    try:
        sock.close()
    except Exception:
        pass
    server.shutdown()
    print("messages:", json.dumps(messages, ensure_ascii=False)[:2000], flush=True)


if __name__ == "__main__":
    main()
