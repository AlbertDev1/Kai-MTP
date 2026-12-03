#!/usr/bin/env python3
"""
Host-side integration tests for Kai-MTP's high-speed HTTP/Turbo server,
ringio async I/O, multi-stream parallel chunk uploads, Range downloads,
streaming USTAR .tar extraction, and security checks.

usage: net_test.py <host_net binary>
"""
import concurrent.futures
import http.client
import json
import os
import random
import shutil
import socket
import subprocess
import sys
import tarfile
import tempfile
import time
import urllib.parse

BIN = sys.argv[1]
FAILS = []
CHECKS = 0


def check(cond, msg):
    global CHECKS
    CHECKS += 1
    if not cond:
        FAILS.append(msg)
        print("  FAIL:", msg)


def free_port():
    s = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
    s.bind(("127.0.0.1", 0))
    p = s.getsockname()[1]
    s.close()
    return p


def req(port, method, path, body=None, headers=None):
    conn = http.client.HTTPConnection("127.0.0.1", port, timeout=15)
    try:
        conn.request(method, path, body=body, headers=headers or {})
        r = conn.getresponse()
        data = r.read()
        return r.status, dict(r.getheaders()), data
    finally:
        conn.close()


def run():
    root = tempfile.mkdtemp(prefix="ouncenet")
    port = free_port()
    env = dict(os.environ, ASAN_OPTIONS="detect_leaks=1")
    proc = subprocess.Popen([BIN, root, str(port)], env=env, stderr=subprocess.PIPE, text=True)
    try:
        # Wait for READY
        line = proc.stderr.readline()
        check("READY" in line, f"server started ({line!r})")
        rnd = random.Random(2026)

        # 1. WebUI & info
        st, _, d = req(port, "GET", "/")
        check(st == 200 and b"Kai-MTP" in d, "GET / WebUI")
        st, _, d = req(port, "GET", "/api/info")
        info = json.loads(d)
        check(st == 200 and info["sd_total"] > 0 and info["version"] == "3.0.0", "GET /api/info")

        # 2. Directory traversal blocked
        st, _, _ = req(port, "GET", "/api/list?path=/../../etc")
        check(st == 400, "path traversal rejected in list")
        st, _, _ = req(port, "PUT", "/api/upload?path=/../escape.bin", body=b"bad")
        check(st == 400, "path traversal rejected in upload")

        # 3. Single-stream upload via 8 MiB async ring buffer (>256 KiB triggers ringio)
        big = rnd.randbytes(5 * (1 << 20) + 12345)
        st, _, _ = req(port, "PUT", "/api/upload?path=/dir1/big_ring.bin", body=big)
        check(st == 200, f"ring upload status={st}")
        check(open(os.path.join(root, "dir1", "big_ring.bin"), "rb").read() == big, "ring upload content matches")

        # 4. Full download via 8 MiB ring reader
        st, _, d = req(port, "GET", "/dl/dir1/big_ring.bin")
        check(st == 200 and d == big, "ring download content matches")

        # 5. Parallel 4-stream Range download
        part = len(big) // 4
        ranges = [(i * part, (len(big) - 1) if i == 3 else (i + 1) * part - 1) for i in range(4)]
        with concurrent.futures.ThreadPoolExecutor(max_workers=4) as ex:
            futs = [ex.submit(req, port, "GET", "/dl/dir1/big_ring.bin", None, {"Range": f"bytes={s}-{e}"}) for s, e in ranges]
            pieces = [f.result() for f in futs]
        check(all(st == 206 for st, _, _ in pieces), "4x Range 206 Partial Content")
        check(b"".join(d for _, _, d in pieces) == big, "4x Range reassembled matches")

        # 6. Parallel 4-stream chunk upload + commit via /api/open slot (tests shared_file concurrency)
        turbo_data = rnd.randbytes(8 * (1 << 20) + 777)
        st, _, d = req(port, "POST", f"/api/open?path=/turbo.bin&total={len(turbo_data)}&mode=w")
        slot = json.loads(d)["slot"]
        check(st == 200 and slot >= 0, f"api/open write slot={slot}")
        chunk_sz = 2 * (1 << 20)
        chunks = []
        off = 0
        while off < len(turbo_data):
            ln = min(chunk_sz, len(turbo_data) - off)
            chunks.append((off, turbo_data[off:off + ln]))
            off += ln
        with concurrent.futures.ThreadPoolExecutor(max_workers=4) as ex:
            futs = [
                ex.submit(req, port, "PUT", f"/api/chunk?slot={slot}&offset={o}&total={len(turbo_data)}", chunk)
                for o, chunk in chunks
            ]
            res = [f.result()[0] for f in futs]
        check(all(s == 200 for s in res), f"4x parallel chunk uploads ok ({res})")
        st, _, _ = req(port, "POST", f"/api/commit?slot={slot}")
        check(st == 200, "commit chunked upload by slot")
        check(open(os.path.join(root, "turbo.bin"), "rb").read() == turbo_data, "parallel chunked file matches byte-for-byte")

        # 7. Streaming USTAR .tar upload (many small files in one request)
        tar_tmp = os.path.join(root, "..", "pack_test.tar")
        src_dir = tempfile.mkdtemp(prefix="tarsrc")
        expected_small = {}
        try:
            os.makedirs(os.path.join(src_dir, "sub", "deep"))
            for i in range(40):
                rel = f"sub/deep/f{i:02d}.dat" if i % 2 else f"f{i:02d}.txt"
                content = rnd.randbytes(rnd.randint(0, 5000))
                expected_small[rel] = content
                open(os.path.join(src_dir, rel), "wb").write(content)
            with tarfile.open(tar_tmp, "w", format=tarfile.USTAR_FORMAT) as tar:
                for rel in expected_small:
                    tar.add(os.path.join(src_dir, rel), arcname=rel, recursive=False)
            tar_bytes = open(tar_tmp, "rb").read()
            st, _, d = req(port, "POST", "/api/tar?path=/extracted", body=tar_bytes)
            check(st == 200 and json.loads(d)["files"] == 40, f"tar extract status={st} body={d}")
            for rel, want in expected_small.items():
                got = open(os.path.join(root, "extracted", rel), "rb").read()
                check(got == want, f"tar file {rel} matches")
        finally:
            shutil.rmtree(src_dir, ignore_errors=True)
            if os.path.exists(tar_tmp):
                os.unlink(tar_tmp)

        # 8. mkdir / list / rename / delete
        st, _, _ = req(port, "POST", "/api/mkdir?path=/newdir")
        check(st == 200 and os.path.isdir(os.path.join(root, "newdir")), "mkdir")
        st, _, _ = req(port, "POST", "/api/rename?from=/turbo.bin&to=/newdir/renamed.bin")
        check(st == 200 and os.path.exists(os.path.join(root, "newdir", "renamed.bin")), "rename")
        st, _, d = req(port, "GET", "/api/list?path=/newdir")
        names = [e["name"] for e in json.loads(d)]
        check(st == 200 and names == ["renamed.bin"], f"list /newdir ({names})")
        st, _, _ = req(port, "DELETE", "/api/delete?path=/newdir")
        check(st == 200 and not os.path.exists(os.path.join(root, "newdir")), "recursive delete")
        st, _, _ = req(port, "DELETE", "/api/delete?path=/")
        check(st == 403, "refuse delete root")

        proc.terminate()
        _, err = proc.communicate(timeout=10)
        check(proc.returncode == 0, f"clean shutdown rc={proc.returncode}")
        check("AddressSanitizer" not in err and "runtime error" not in err, f"sanitizers clean: {err[-500:]}")
    finally:
        if proc.poll() is None:
            proc.kill()
            proc.communicate()
        shutil.rmtree(root, ignore_errors=True)


if __name__ == "__main__":
    t0 = time.time()
    run()
    print(f"\n[net_test] {CHECKS - len(FAILS)}/{CHECKS} checks passed in {time.time() - t0:.1f}s")
    sys.exit(1 if FAILS else 0)
