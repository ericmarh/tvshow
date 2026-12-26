"""Minimal protocol test client: joins as a second TV and drains the media stream.

This is NOT a real video decoder. It verifies multi-device session admission,
capability-based fallback (1080p H.264 for a 1080p "TV"), TLS media exchange and
the sender's aggregate statistics UI path.
"""
import argparse
import json
import socket
import ssl
import struct
import threading
import time


def read_line(sock):
    data = bytearray()
    while True:
        b = sock.recv(1)
        if not b:
            return bytes(data).decode("utf-8", "replace")
        if b == b"\n":
            return bytes(data).decode("utf-8", "replace").rstrip("\r")
        data += b


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--host", default="192.168.1.100")
    ap.add_argument("--port", type=int, default=47800)
    ap.add_argument("--ca", default=r"D:\APP\AI\apk\tvshow\security\ca.crt")
    ap.add_argument("--device", default="Mock 1080p TV")
    ap.add_argument("--seconds", type=int, default=35)
    args = ap.parse_args()

    ctx = ssl.create_default_context(cafile=args.ca)
    ctx.check_hostname = True
    raw = socket.create_connection((args.host, args.port), timeout=5)
    ctl = ctx.wrap_socket(raw, server_hostname="tvshow.local")
    ctl.settimeout(10)

    hello = {
        "type": "hello",
        "device": args.device,
        "hevc": False,
        "h264_4k": False,
        "hevc1080": True,
        "h264": True,
        "displayWidth": 1920,
        "displayHeight": 1080,
    }
    ctl.sendall((json.dumps(hello, ensure_ascii=False) + "\n").encode())
    line = read_line(ctl)
    print("SESSION:", line, flush=True)
    session = json.loads(line)
    if session.get("type") != "session":
        raise SystemExit("session rejected: " + line)

    token = session["token"]
    media_port = int(session.get("mediaPort", 47801))
    width = int(session["width"])
    height = int(session["height"])
    codec = session["codec"]
    fps_target = int(session["fps"])
    media_raw = socket.create_connection((args.host, media_port), timeout=5)
    media = ctx.wrap_socket(media_raw, server_hostname="tvshow.local")
    media.settimeout(10)
    media.sendall(("TVSHOW_MEDIA " + token + "\n").encode())
    ack = read_line(media)
    print("MEDIA ACK:", ack, "plan:", width, height, codec, fps_target, flush=True)
    media.settimeout(5)

    running = True
    stats = {"video": 0, "audio": 0, "bytes": 0, "last_video_ts": time.monotonic()}
    lock = threading.Lock()

    def read_media():
        nonlocal running
        buf = media
        try:
            while running:
                hdr = b""
                while len(hdr) < 4:
                    chunk = buf.recv(4 - len(hdr))
                    if not chunk:
                        return
                    hdr += chunk
                (length,) = struct.unpack(">I", hdr)
                if length < 24 or length > 32 * 1024 * 1024:
                    print("bad record length", length, flush=True)
                    return
                remaining = length
                first = True
                kind = None
                while remaining > 0:
                    chunk = buf.recv(min(262144, remaining))
                    if not chunk:
                        return
                    if first:
                        kind = chunk[0]
                        first = False
                    remaining -= len(chunk)
                with lock:
                    if kind == 1:
                        stats["video"] += 1
                        stats["last_video_ts"] = time.monotonic()
                    elif kind == 2:
                        stats["audio"] += 1
                    stats["bytes"] += length + 4
        except Exception as e:
            if running:
                print("media reader error:", repr(e), flush=True)

    reader = threading.Thread(target=read_media, daemon=True)
    reader.start()
    start = time.monotonic()
    print("READY", flush=True)
    while time.monotonic() - start < args.seconds:
        time.sleep(1.0)
        with lock:
            elapsed = time.monotonic() - start
            # approximate last-second rate; the UI aggregates this fake stats
            video = stats["video"]
            audio = stats["audio"]
            total_bytes = stats["bytes"]
            mbps = total_bytes * 8.0 / max(0.1, elapsed) / 1_000_000.0
        payload = {
            "type": "stats",
            "fps": 59.9,
            "mbps": round(mbps, 1),
            "decoded": video,
            "dropped": 0,
            "audio": True,
            "width": width,
            "height": height,
            "codec": codec.upper() if codec.lower() != "hevc" else "HEVC",
            "latencyMs": 73.0,
        }
        ctl.sendall((json.dumps(payload) + "\n").encode())
    running = False
    try:
        ctl.close()
    except Exception:
        pass
    try:
        media.close()
    except Exception:
        pass
    print("DONE video=%d audio=%d bytes=%d" % (stats["video"], stats["audio"], stats["bytes"]), flush=True)


if __name__ == "__main__":
    main()
