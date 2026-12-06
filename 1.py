#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
VLESS over WebSocket 端到端自测（纯 Python 标准库，不用装任何东西）

作用：在【能直连 Cloudflare 的机器】上真跑一遍完整链路
      你的客户端 → CF 边缘 → 隧道 → 落地机 Xray → 目标网站
      并把出口 IP 打出来。

用法：
  python3 vless_ws_test.py \
    --host cdn.emptychan.work --sni cdn.emptychan.work \
    --uuid 5a951d95-304a-429b-ba9b-2c896fc60b64 --path /bkffws \
    --target ifconfig.me

参数说明：
  --host    连接的地址（域名或 IP）
  --port    连接端口，默认 443
  --sni     TLS 的 SNI，默认等于 --host
  --uuid    VLESS 用户 ID
  --path    WebSocket 路径
  --target  要访问的目标网站域名（用来测出口 IP）
  --plain   本地自测用：不走 TLS（只对 --host 127.0.0.1 有意义）
"""
import argparse
import base64
import hashlib
import os
import socket
import ssl
import struct
import sys

WS_GUID = b"258EAFA5-E914-47DA-95CA-C5AB0DC85B11"


def log(msg):
    print(msg, flush=True)


def ws_handshake(sock, host, path):
    key = base64.b64encode(os.urandom(16)).decode()
    req = (
        "GET %s HTTP/1.1\r\n"
        "Host: %s\r\n"
        "Upgrade: websocket\r\n"
        "Connection: Upgrade\r\n"
        "Sec-WebSocket-Key: %s\r\n"
        "Sec-WebSocket-Version: 13\r\n"
        "User-Agent: Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 "
        "(KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36\r\n"
        "\r\n"
    ) % (path, host, key)
    sock.sendall(req.encode())
    buf = b""
    while b"\r\n\r\n" not in buf:
        d = sock.recv(4096)
        if not d:
            raise RuntimeError("服务端在握手阶段就关掉了连接（连接被重置 / 不是 WS 服务）")
        buf += d
        if len(buf) > 65536:
            raise RuntimeError("握手响应异常（超过 64KB）")
    head, rest = buf.split(b"\r\n\r\n", 1)
    lines = head.decode("latin1").split("\r\n")
    status = lines[0]
    hdrs = {}
    for ln in lines[1:]:
        if ":" in ln:
            k, v = ln.split(":", 1)
            hdrs[k.strip().lower()] = v.strip()
    expect = base64.b64encode(hashlib.sha1(key.encode() + WS_GUID).digest()).decode()
    got = hdrs.get("sec-websocket-accept", "")
    if got.lower() != expect.lower():
        raise RuntimeError("Sec-WebSocket-Accept 不正确（这不是正常的 WS 服务端）：%r" % got)
    return status, hdrs, rest


def ws_send(sock, payload, opcode=2):
    mask = os.urandom(4)
    n = len(payload)
    hdr = bytes([0x80 | opcode])
    if n < 126:
        hdr += bytes([0x80 | n])
    elif n < 65536:
        hdr += bytes([0x80 | 126]) + struct.pack("!H", n)
    else:
        hdr += bytes([0x80 | 127]) + struct.pack("!Q", n)
    masked = bytes(b ^ mask[i % 4] for i, b in enumerate(payload))
    sock.sendall(hdr + mask + masked)


def ws_recv(sock, buf):
    def need(n):
        nonlocal buf
        while len(buf) < n:
            d = sock.recv(65536)
            if not d:
                raise RuntimeError("连接被对端关闭（这就是你手机上看到的那种 reset）")
            buf += d
        return buf

    need(2)
    b0, b1 = buf[0], buf[1]
    op = b0 & 0x0F
    masked = b1 & 0x80
    ln = b1 & 0x7F
    off = 2
    if ln == 126:
        need(4)
        ln = struct.unpack("!H", buf[2:4])[0]
        off = 4
    elif ln == 127:
        need(10)
        ln = struct.unpack("!Q", buf[2:10])[0]
        off = 10
    mk = b""
    if masked:
        need(off + 4)
        mk = buf[off:off + 4]
        off += 4
    need(off + ln)
    data = buf[off:off + ln]
    if masked:
        data = bytes(b ^ mk[i % 4] for i, b in enumerate(data))
    return op, data, buf[off + ln:]


def build_vless(uuid, host, port):
    uid = bytes.fromhex(uuid.replace("-", ""))
    out = b"\x00" + uid + b"\x00"   # version + uuid + addon length
    out += b"\x01"                    # command = TCP
    out += struct.pack("!H", port)
    dom = host.encode()
    out += b"\x02" + bytes([len(dom)]) + dom
    return out


def parse_vless_response(data):
    # 不同 Xray 版本的响应头长度略有差异，这里用最稳的办法：
    # 直接在返回数据里找 HTTP 响应开头，找不到再按标准格式剥头。
    idx = data.find(b"HTTP/1.")
    if idx >= 0:
        return data[idx - 1] if idx > 0 else data[idx], data[idx:]
    if len(data) < 19:
        raise RuntimeError("VLESS 响应太短（%d 字节）" % len(data))
    addon_len = data[17]
    body = data[18 + addon_len:]
    return (body[0] if body else 0), body[1:]


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--host", required=True)
    ap.add_argument("--port", type=int, default=443)
    ap.add_argument("--sni", default=None)
    ap.add_argument("--uuid", required=True)
    ap.add_argument("--path", required=True)
    ap.add_argument("--target", default="ifconfig.me")
    ap.add_argument("--target-port", type=int, default=80)
    ap.add_argument("--plain", action="store_true")
    args = ap.parse_args()

    sni = args.sni or args.host
    log("[1] 连接 %s:%s ..." % (args.host, args.port))
    sock = socket.create_connection((args.host, args.port), timeout=20)
    sock.settimeout(25)
    log("    TCP 连通 OK")
    if not args.plain:
        ctx = ssl.create_default_context()
        ctx.check_hostname = True
        ctx.verify_mode = ssl.CERT_REQUIRED
        sock = ctx.wrap_socket(sock, server_hostname=sni)
        log("    TLS 握手 OK（证书有效，SNI=%s）" % sni)
    else:
        log("    （--plain：跳过 TLS）")

    log("[2] WebSocket 握手 ...")
    status, hdrs, rest = ws_handshake(sock, args.host, args.path)
    log("    %s" % status)
    if " 101 " not in status:
        raise RuntimeError("不是 101，服务器说：%s" % status)
    log("    101 Switching Protocols OK")

    log("[3] 发 VLESS 请求（目标 %s:%s）..." % (args.target, args.target_port))
    vless = build_vless(args.uuid, args.target, args.target_port)
    http = (
        "GET / HTTP/1.1\r\n"
        "Host: %s\r\n"
        "User-Agent: curl/8.4.0\r\n"
        "Accept: */*\r\n"
        "Connection: close\r\n"
        "\r\n"
    ) % args.target
    ws_send(sock, vless + http.encode())
    log("    已发送 %d 字节" % (len(vless) + len(http)))

    log("[4] 等响应 ...")
    op, data, rest = ws_recv(sock, rest)
    log("    收到 WS 帧：opcode=%d，长度=%d" % (op, len(data)))
    resp_code, body = parse_vless_response(data)
    log("    VLESS 响应码 = %d" % resp_code)
    text = body.decode("utf-8", "replace")
    log("")
    log("===== 目标网站返回 =====")
    log(text[:1200])
    log("======================")
    log("")
    log("★ 如果上面能看到一个 IP（不是 127.0.0.1 / 不是你的本地 IP），")
    log("  说明整条链路 + VLESS 全部正常，问题只在【手机客户端】那一侧。")


if __name__ == "__main__":
    try:
        main()
    except Exception as e:
        print("")
        print("!! 失败：%s" % e)
        sys.exit(1)

