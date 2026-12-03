#!/usr/bin/env python3
"""
Kai-MTP Turbo CLI — High-speed Hybrid Multi-Link (USB + Wi-Fi 6 / LAN) PC client.
Zero external Python dependencies (Python 3 standard library only).

Features:
  - TRUE HYBRID MULTI-LINK (USB + Wi-Fi 6 / Gigabit Ethernet on the SAME file!):
    Automatically detects Switch 2 on USB via Windows WPD (tools/wpd_usb.exe,
    no Zadig / no driver install!) and combines USB bulk (~35-40 MiB/s) with
    4 parallel TCP streams over Wi-Fi 6 / LAN (~70-112 MiB/s) via dynamic
    work-stealing -> up to ~115-145 MiB/s on a single file!
  - Streaming USTAR .tar uploads (POST /api/tar) for folders with thousands
    of small files.
  - Built-in upload/download/hybrid speed benchmark (bench) with SHA-256 check.

Examples:
  python kai_turbo.py ls 192.168.1.42
  python kai_turbo.py push 192.168.1.42 big_file.bin /
  python kai_turbo.py push 192.168.1.42 my_folder /games
  python kai_turbo.py pull 192.168.1.42 /big_file.bin .
  python kai_turbo.py bench 192.168.1.42 64
"""
import argparse
import concurrent.futures
import hashlib
import http.client
import json
import os
import queue
import socket
import struct
import subprocess
import sys
import tarfile
import tempfile
import threading
import time
import urllib.parse

DEFAULT_PORT = 8080
SOCK_BUF = 2 * 1024 * 1024
IO_SLICE = 256 * 1024


def parse_host(raw: str):
    raw = raw.replace("http://", "").replace("https://", "").rstrip("/")
    if ":" in raw:
        h, p = raw.rsplit(":", 1)
        return h, int(p)
    return raw, DEFAULT_PORT


def open_conn(host: str, port: int, timeout: float = 60.0) -> http.client.HTTPConnection:
    conn = http.client.HTTPConnection(host, port, timeout=timeout)
    conn.connect()
    try:
        conn.sock.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
        conn.sock.setsockopt(socket.SOL_SOCKET, socket.SO_SNDBUF, SOCK_BUF)
        conn.sock.setsockopt(socket.SOL_SOCKET, socket.SO_RCVBUF, SOCK_BUF)
    except OSError:
        pass
    return conn


def fmt_size(n: float) -> str:
    if n >= 1 << 30:
        return f"{n / (1 << 30):.2f} GiB"
    if n >= 1 << 20:
        return f"{n / (1 << 20):.1f} MiB"
    if n >= 1024:
        return f"{n / 1024:.1f} KiB"
    return f"{int(n)} B"


class UsbWpdBridge:
    """Talks to Switch 2 over USB MTP vendor opcodes via tools/wpd_usb.exe (Windows WPD)."""

    def __init__(self):
        self.proc = None
        self.friendly = ""

    def open(self) -> bool:
        if os.name != "nt":
            return False
        exe = os.path.join(os.path.dirname(os.path.abspath(__file__)), "wpd_usb.exe")
        if not os.path.isfile(exe):
            return False
        try:
            self.proc = subprocess.Popen(
                [exe],
                stdin=subprocess.PIPE,
                stdout=subprocess.PIPE,
                stderr=subprocess.DEVNULL,
            )
            line = self.proc.stdout.readline().decode("utf-8", errors="replace").strip()
            if line.startswith("OK"):
                self.friendly = line[3:].strip() or "Nintendo Switch 2"
                return True
            self.close()
            return False
        except Exception:
            self.close()
            return False

    def _read_exact(self, n: int) -> bytes:
        buf = bytearray()
        while len(buf) < n:
            chunk = self.proc.stdout.read(n - len(buf))
            if not chunk:
                raise EOFError("wpd_usb.exe closed")
            buf += chunk
        return bytes(buf)

    def write_chunk(self, slot: int, offset: int, data: bytes) -> bool:
        hdr = struct.pack("<BIQI", ord("W"), slot, offset, len(data))
        self.proc.stdin.write(hdr)
        self.proc.stdin.write(data)
        self.proc.stdin.flush()
        resp = self._read_exact(5)
        status, rc = struct.unpack("<BI", resp)
        if status != ord("O"):
            raise RuntimeError(f"USB write failed (rc=0x{rc:08X})")
        return True

    def read_chunk(self, slot: int, offset: int, length: int) -> bytes:
        hdr = struct.pack("<BIQI", ord("R"), slot, offset, length)
        self.proc.stdin.write(hdr)
        self.proc.stdin.flush()
        resp = self._read_exact(5)
        status, got_len = struct.unpack("<BI", resp)
        if status != ord("O"):
            raise RuntimeError("USB read failed")
        return self._read_exact(got_len) if got_len else b""

    def close(self):
        if self.proc is not None:
            try:
                if self.proc.stdin:
                    self.proc.stdin.write(b"Q")
                    self.proc.stdin.flush()
            except Exception:
                pass
            try:
                self.proc.wait(timeout=2)
            except Exception:
                self.proc.kill()
            self.proc = None


class Progress:
    def __init__(self, label: str, total: int, hybrid: bool = False):
        self.label = label
        self.total = total
        self.hybrid = hybrid
        self.done_net = 0
        self.done_usb = 0
        self.t0 = time.monotonic()
        self.last = 0.0
        self.lock = threading.Lock()

    def add(self, n: int, via_usb: bool = False):
        with self.lock:
            if via_usb:
                self.done_usb += n
            else:
                self.done_net += n
            done = self.done_net + self.done_usb
            now = time.monotonic()
            if now - self.last >= 0.1 or done >= self.total:
                self.last = now
                dt = max(now - self.t0, 1e-6)
                spd = done / dt
                pct = (done * 100.0 / self.total) if self.total else 100.0
                rem = (self.total - done) / spd if spd > 0 and self.total > done else 0
                extra = ""
                if self.hybrid:
                    extra = f" [NET {self.done_net / dt / (1 << 20):.1f} + USB {self.done_usb / dt / (1 << 20):.1f}]"
                sys.stdout.write(
                    f"\r  {self.label}: {pct:5.1f}%  {fmt_size(done)}/{fmt_size(self.total)}  "
                    f"{spd / (1 << 20):5.1f} MiB/s{extra}  ETA {int(rem // 60)}:{int(rem % 60):02d}   "
                )
                sys.stdout.flush()

    def finish(self):
        dt = max(time.monotonic() - self.t0, 1e-6)
        done = self.done_net + self.done_usb
        spd = done / dt
        extra = ""
        if self.hybrid:
            extra = f" (NET {self.done_net / dt / (1 << 20):.1f} + USB {self.done_usb / dt / (1 << 20):.1f} MiB/s)"
        sys.stdout.write(
            f"\r  {self.label}: 100.0%  {fmt_size(done)} in {dt:.2f}s  "
            f"({spd / (1 << 20):.1f} MiB/s avg){extra}          \n"
        )
        sys.stdout.flush()


def join_remote(base: str, name: str) -> str:
    base = "/" + base.strip("/")
    name = name.strip("/")
    if base == "/":
        return "/" + name
    return f"{base}/{name}"


def api_open_slot(host: str, port: int, remote_path: str, total: int, mode: str) -> tuple:
    q = urllib.parse.quote(remote_path, safe="/")
    conn = open_conn(host, port)
    try:
        conn.request("POST", f"/api/open?path={q}&total={total}&mode={mode}")
        resp = conn.getresponse()
        body = resp.read()
        if resp.status >= 300:
            raise RuntimeError(f"/api/open HTTP {resp.status}: {body.decode(errors='replace')}")
        j = json.loads(body)
        return int(j["slot"]), int(j["size"])
    finally:
        conn.close()


def api_commit_slot(host: str, port: int, slot: int):
    conn = open_conn(host, port)
    try:
        conn.request("POST", f"/api/commit?slot={slot}")
        resp = conn.getresponse()
        body = resp.read()
        if resp.status >= 300:
            raise RuntimeError(f"/api/commit HTTP {resp.status}: {body.decode(errors='replace')}")
    finally:
        conn.close()


def upload_single(host: str, port: int, local_path: str, remote_path: str):
    total = os.path.getsize(local_path)
    prog = Progress(os.path.basename(local_path), total)
    conn = open_conn(host, port)
    try:
        q = urllib.parse.quote(remote_path, safe="/")
        conn.putrequest("PUT", f"/api/upload?path={q}")
        conn.putheader("Content-Length", str(total))
        conn.putheader("Content-Type", "application/octet-stream")
        conn.endheaders()
        with open(local_path, "rb") as f:
            while True:
                buf = f.read(IO_SLICE)
                if not buf:
                    break
                conn.send(buf)
                prog.add(len(buf))
        resp = conn.getresponse()
        body = resp.read()
        if resp.status >= 300:
            raise RuntimeError(f"HTTP {resp.status}: {body.decode(errors='replace')}")
    finally:
        conn.close()
    prog.finish()


def upload_turbo(host: str, port: int, local_path: str, remote_path: str,
                 streams: int, chunk_mb: int, allow_usb: bool = True):
    total = os.path.getsize(local_path)
    chunk_sz = chunk_mb * (1 << 20)
    if total == 0 or (streams <= 1 and not allow_usb) or total < chunk_sz * 2:
        upload_single(host, port, local_path, remote_path)
        return

    usb = UsbWpdBridge()
    use_usb = allow_usb and usb.open()
    slot, _ = api_open_slot(host, port, remote_path, total, "w")

    label = f"{os.path.basename(local_path)} ({'NET+USB' if use_usb else f'{streams}x NET'})"
    prog = Progress(label, total, hybrid=use_usb)

    tasks: "queue.Queue[tuple[int, int]]" = queue.Queue()
    off = 0
    while off < total:
        ln = min(chunk_sz, total - off)
        tasks.put((off, ln))
        off += ln

    err_lock = threading.Lock()
    first_err = []

    def net_worker():
        with open(local_path, "rb") as f:
            while not first_err:
                try:
                    c_off, c_len = tasks.get_nowait()
                except queue.Empty:
                    return
                try:
                    conn = open_conn(host, port)
                    try:
                        url = f"/api/chunk?slot={slot}&offset={c_off}&total={total}"
                        conn.putrequest("PUT", url)
                        conn.putheader("Content-Length", str(c_len))
                        conn.putheader("Content-Type", "application/octet-stream")
                        conn.endheaders()
                        f.seek(c_off)
                        rem = c_len
                        while rem > 0:
                            data = f.read(min(IO_SLICE, rem))
                            if not data:
                                raise EOFError("Unexpected EOF reading local file")
                            conn.send(data)
                            rem -= len(data)
                            prog.add(len(data), via_usb=False)
                        resp = conn.getresponse()
                        body = resp.read()
                        if resp.status >= 300:
                            raise RuntimeError(f"Chunk @{c_off} HTTP {resp.status}: {body.decode(errors='replace')}")
                    finally:
                        conn.close()
                except Exception as exc:
                    with err_lock:
                        first_err.append(exc)
                    return

    def usb_worker():
        with open(local_path, "rb") as f:
            while not first_err:
                try:
                    c_off, c_len = tasks.get_nowait()
                except queue.Empty:
                    return
                try:
                    f.seek(c_off)
                    data = f.read(c_len)
                    usb.write_chunk(slot, c_off, data)
                    prog.add(len(data), via_usb=True)
                except Exception as exc:
                    # Re-queue failed chunk so network workers finish seamlessly
                    tasks.put((c_off, c_len))
                    sys.stderr.write(f"\n  [USB channel paused: {exc}; continuing on NET]\n")
                    return

    try:
        total_workers = streams + (1 if use_usb else 0)
        with concurrent.futures.ThreadPoolExecutor(max_workers=total_workers) as ex:
            futs = [ex.submit(net_worker) for _ in range(streams)]
            if use_usb:
                futs.append(ex.submit(usb_worker))
            for fut in futs:
                fut.result()
        if first_err:
            raise first_err[0]
        api_commit_slot(host, port, slot)
        prog.finish()
    finally:
        usb.close()


def upload_tar_batch(host: str, port: int, base_dir: str, rel_files: list, remote_dir: str):
    if not rel_files:
        return
    with tempfile.NamedTemporaryFile(delete=False) as tf:
        tar_path = tf.name
    try:
        with tarfile.open(tar_path, "w", format=tarfile.USTAR_FORMAT) as tar:
            for rel in rel_files:
                full = os.path.join(base_dir, rel)
                arcname = rel.replace("\\", "/")
                tar.add(full, arcname=arcname, recursive=False)
        total = os.path.getsize(tar_path)
        prog = Progress(f"tar ({len(rel_files)} small files)", total)
        conn = open_conn(host, port)
        try:
            q = urllib.parse.quote(remote_dir, safe="/")
            conn.putrequest("POST", f"/api/tar?path={q}")
            conn.putheader("Content-Length", str(total))
            conn.putheader("Content-Type", "application/x-tar")
            conn.endheaders()
            with open(tar_path, "rb") as f:
                while True:
                    buf = f.read(IO_SLICE)
                    if not buf:
                        break
                    conn.send(buf)
                    prog.add(len(buf))
            resp = conn.getresponse()
            body = resp.read()
            if resp.status >= 300:
                raise RuntimeError(f"Tar upload failed HTTP {resp.status}: {body.decode(errors='replace')}")
        finally:
            conn.close()
        prog.finish()
    finally:
        try:
            os.unlink(tar_path)
        except OSError:
            pass


def cmd_push(args):
    host, port = parse_host(args.target)
    local = os.path.abspath(args.local)
    remote_dir = args.remote or "/"
    allow_usb = not args.no_usb
    if os.path.isfile(local):
        rpath = join_remote(remote_dir, os.path.basename(local))
        upload_turbo(host, port, local, rpath, args.streams, args.chunk_mb, allow_usb=allow_usb)
    elif os.path.isdir(local):
        root_name = os.path.basename(local.rstrip("\\/"))
        target_dir = join_remote(remote_dir, root_name)
        small_files = []
        large_files = []
        threshold = 8 * (1 << 20)
        for dirpath, _, filenames in os.walk(local):
            for fn in filenames:
                full = os.path.join(dirpath, fn)
                rel = os.path.relpath(full, local)
                if os.path.getsize(full) < threshold:
                    small_files.append(rel)
                else:
                    large_files.append((full, rel))
        if small_files:
            upload_tar_batch(host, port, local, small_files, target_dir)
        for full, rel in large_files:
            rpath = join_remote(target_dir, rel.replace("\\", "/"))
            upload_turbo(host, port, full, rpath, args.streams, args.chunk_mb, allow_usb=allow_usb)
    else:
        sys.exit(f"Local path not found: {local}")


def cmd_pull(args):
    host, port = parse_host(args.target)
    rpath = "/" + args.remote.lstrip("/")
    dl_url = "/dl" + urllib.parse.quote(rpath, safe="/")
    allow_usb = not args.no_usb

    slot, total = api_open_slot(host, port, rpath, 0, "r")

    out_path = args.local or os.path.basename(rpath)
    if os.path.isdir(out_path):
        out_path = os.path.join(out_path, os.path.basename(rpath))

    if total == 0:
        api_commit_slot(host, port, slot)
        open(out_path, "wb").close()
        print(f"  Saved empty file {out_path}")
        return

    usb = UsbWpdBridge()
    use_usb = allow_usb and total >= 8 * (1 << 20) and usb.open()

    chunk_sz = args.chunk_mb * (1 << 20)
    tasks: "queue.Queue[tuple[int, int]]" = queue.Queue()
    off = 0
    while off < total:
        ln = min(chunk_sz, total - off)
        tasks.put((off, ln))
        off += ln

    streams = min(args.streams, max(1, (total + chunk_sz - 1) // chunk_sz))
    label = f"{os.path.basename(rpath)} ({'NET+USB' if use_usb else f'{streams}x NET'})"
    prog = Progress(label, total, hybrid=use_usb)

    with open(out_path, "wb") as f:
        f.truncate(total)

    file_lock = threading.Lock()
    err_lock = threading.Lock()
    first_err = []

    def net_dl_worker():
        with open(out_path, "r+b") as f:
            while not first_err:
                try:
                    s, ln = tasks.get_nowait()
                except queue.Empty:
                    return
                e = s + ln - 1
                try:
                    conn = open_conn(host, port)
                    try:
                        conn.request("GET", dl_url, headers={"Range": f"bytes={s}-{e}"})
                        resp = conn.getresponse()
                        if resp.status not in (200, 206):
                            raise RuntimeError(f"Range {s}-{e} HTTP {resp.status}")
                        buf = bytearray()
                        rem = ln
                        while rem > 0:
                            data = resp.read(min(IO_SLICE, rem))
                            if not data:
                                raise EOFError("Truncated download")
                            buf += data
                            rem -= len(data)
                            prog.add(len(data), via_usb=False)
                        with file_lock:
                            f.seek(s)
                            f.write(buf)
                    finally:
                        conn.close()
                except Exception as exc:
                    with err_lock:
                        first_err.append(exc)
                    return

    def usb_dl_worker():
        with open(out_path, "r+b") as f:
            while not first_err:
                try:
                    s, ln = tasks.get_nowait()
                except queue.Empty:
                    return
                try:
                    data = usb.read_chunk(slot, s, ln)
                    if len(data) != ln:
                        raise EOFError(f"Short USB read {len(data)} != {ln}")
                    with file_lock:
                        f.seek(s)
                        f.write(data)
                    prog.add(len(data), via_usb=True)
                except Exception as exc:
                    tasks.put((s, ln))
                    sys.stderr.write(f"\n  [USB channel paused: {exc}; continuing on NET]\n")
                    return

    try:
        total_workers = streams + (1 if use_usb else 0)
        with concurrent.futures.ThreadPoolExecutor(max_workers=total_workers) as ex:
            futs = [ex.submit(net_dl_worker) for _ in range(streams)]
            if use_usb:
                futs.append(ex.submit(usb_dl_worker))
            for fut in futs:
                fut.result()
        if first_err:
            raise first_err[0]
        prog.finish()
    finally:
        usb.close()
        try:
            api_commit_slot(host, port, slot)
        except Exception:
            pass


def cmd_ls(args):
    host, port = parse_host(args.target)
    rdir = args.remote or "/"
    conn = open_conn(host, port)
    try:
        q = urllib.parse.quote(rdir, safe="/")
        conn.request("GET", f"/api/list?path={q}")
        resp = conn.getresponse()
        data = resp.read()
        if resp.status >= 300:
            raise RuntimeError(f"HTTP {resp.status}: {data.decode(errors='replace')}")
        entries = json.loads(data)
    finally:
        conn.close()
    entries.sort(key=lambda e: (not e["is_dir"], e["name"].lower()))
    for e in entries:
        kind = "<DIR>" if e["is_dir"] else fmt_size(e["size"])
        print(f"  {kind:>10}  {e['name']}")


def cmd_bench(args):
    host, port = parse_host(args.target)
    size_mb = args.size_mb
    print(f"Benchmarking {host}:{port} with {size_mb} MiB random payload...")
    usb = UsbWpdBridge()
    has_usb = (not args.no_usb) and usb.open()
    if has_usb:
        print(f"  USB Hybrid link detected: {usb.friendly} (USB + NET active!)")
    else:
        print("  USB Hybrid link: not detected (running NET-only tests)")
    usb.close()

    data = os.urandom(1 << 20) * size_mb
    expected_sha = hashlib.sha256(data).hexdigest()

    with tempfile.NamedTemporaryFile(delete=False) as f:
        f.write(data)
        tmp_up = f.name
    tmp_dn = tmp_up + ".down"
    remote = "/.kaimtp_bench.tmp"
    try:
        print("\n[1/4] Single-stream NET upload (8 MiB Ring Buffer):")
        upload_single(host, port, tmp_up, remote)

        print(f"\n[2/4] {args.streams}-stream NET Turbo upload:")
        upload_turbo(host, port, tmp_up, remote, args.streams, args.chunk_mb, allow_usb=False)

        if has_usb:
            print(f"\n[3/4] HYBRID (USB + {args.streams}-stream NET) upload:")
            upload_turbo(host, port, tmp_up, remote, args.streams, args.chunk_mb, allow_usb=True)
        else:
            print("\n[3/4] HYBRID upload skipped (connect USB cable to Switch 2 to test USB+NET!)")

        print(f"\n[4/4] {'HYBRID (USB + NET)' if has_usb else f'{args.streams}-stream NET'} download:")
        ns = argparse.Namespace(target=args.target, remote=remote, local=tmp_dn,
                                streams=args.streams, chunk_mb=args.chunk_mb, no_usb=args.no_usb)
        cmd_pull(ns)

        got_sha = hashlib.sha256(open(tmp_dn, "rb").read()).hexdigest()
        if got_sha != expected_sha:
            raise RuntimeError("SHA-256 mismatch!")
        print("\n  SHA-256 verified OK!")
    finally:
        try:
            conn = open_conn(host, port)
            conn.request("DELETE", f"/api/delete?path={urllib.parse.quote(remote, safe='/')}")
            conn.getresponse().read()
            conn.close()
        except Exception:
            pass
        for p in (tmp_up, tmp_dn):
            try:
                os.unlink(p)
            except OSError:
                pass


def main():
    ap = argparse.ArgumentParser(description="Kai-MTP Hybrid (USB + Wi-Fi/LAN) Turbo PC client")
    sub = ap.add_subparsers(dest="cmd", required=True)

    p_push = sub.add_parser("push", help="Upload file or folder to Switch 2 (auto USB+NET Hybrid)")
    p_push.add_argument("target", help="Switch 2 IP[:port] (e.g. 192.168.1.42)")
    p_push.add_argument("local", help="Local file or folder")
    p_push.add_argument("remote", nargs="?", default="/", help="Remote destination folder on SD")
    p_push.add_argument("--streams", type=int, default=4, help="Parallel TCP streams (default: 4)")
    p_push.add_argument("--chunk-mb", type=int, default=4, help="Chunk size in MiB (default: 4)")
    p_push.add_argument("--no-usb", action="store_true", help="Disable USB channel (Wi-Fi/LAN only)")
    p_push.set_defaults(func=cmd_push)

    p_pull = sub.add_parser("pull", help="Download file from Switch 2 (auto USB+NET Hybrid)")
    p_pull.add_argument("target", help="Switch 2 IP[:port]")
    p_pull.add_argument("remote", help="Remote file path on SD")
    p_pull.add_argument("local", nargs="?", default="", help="Local output file or directory")
    p_pull.add_argument("--streams", type=int, default=4, help="Parallel TCP streams (default: 4)")
    p_pull.add_argument("--chunk-mb", type=int, default=4, help="Chunk size in MiB (default: 4)")
    p_pull.add_argument("--no-usb", action="store_true", help="Disable USB channel (Wi-Fi/LAN only)")
    p_pull.set_defaults(func=cmd_pull)

    p_ls = sub.add_parser("ls", help="List SD card folder")
    p_ls.add_argument("target", help="Switch 2 IP[:port]")
    p_ls.add_argument("remote", nargs="?", default="/", help="Remote folder")
    p_ls.set_defaults(func=cmd_ls)

    p_bench = sub.add_parser("bench", help="Run NET vs HYBRID (USB+NET) speed benchmark")
    p_bench.add_argument("target", help="Switch 2 IP[:port]")
    p_bench.add_argument("size_mb", nargs="?", type=int, default=64, help="Benchmark size in MiB (default: 64)")
    p_bench.add_argument("--streams", type=int, default=4, help="Parallel TCP streams (default: 4)")
    p_bench.add_argument("--chunk-mb", type=int, default=4, help="Chunk size in MiB (default: 4)")
    p_bench.add_argument("--no-usb", action="store_true", help="Disable USB channel")
    p_bench.set_defaults(func=cmd_bench)

    args = ap.parse_args()
    args.func(args)


if __name__ == "__main__":
    main()
