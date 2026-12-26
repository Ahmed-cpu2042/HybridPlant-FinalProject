"""
Tiny local MQTT 3.1.1 broker for demos (standard library only, asyncio).

    python mini_broker.py              # listens on 0.0.0.0:1883
    python mini_broker.py --port 1884

Supports CONNECT, SUBSCRIBE/UNSUBSCRIBE with + and # wildcards, PUBLISH
QoS 0/1 (delivered as QoS 0), retained messages, PINGREQ, DISCONNECT.
For production use Mosquitto, EMQX or HiveMQ - clients do not change.
"""
import argparse
import asyncio
import struct
import time


def topic_matches(flt, topic):
    f, t = flt.split("/"), topic.split("/")
    for i, part in enumerate(f):
        if part == "#":
            return True
        if i >= len(t):
            return False
        if part != "+" and part != t[i]:
            return False
    return len(f) == len(t)


def enc_len(n):
    out = bytearray()
    while True:
        d = n % 128
        n //= 128
        if n:
            d |= 0x80
        out.append(d)
        if not n:
            return bytes(out)


class Client:
    def __init__(self, writer, peer):
        self.writer = writer
        self.peer = peer
        self.client_id = "?"
        self.subs = set()

    def send(self, first, body=b""):
        if not self.writer.is_closing():
            self.writer.write(bytes([first]) + enc_len(len(body)) + body)


class Broker:
    def __init__(self, verbose=False):
        self.clients = set()
        self.retained = {}
        self.verbose = verbose
        self.msg_count = 0

    def route(self, topic, payload, retain, sender=None):
        self.msg_count += 1
        if retain:
            if payload:
                self.retained[topic] = payload
            else:
                self.retained.pop(topic, None)
        tb = topic.encode("utf-8")
        body = struct.pack("!H", len(tb)) + tb + payload
        for c in list(self.clients):
            if any(topic_matches(f, topic) for f in c.subs):
                try:
                    c.send(0x30, body)
                except Exception:
                    pass

    async def handle(self, reader, writer):
        peer = writer.get_extra_info("peername")
        c = Client(writer, peer)
        try:
            while True:
                b0 = (await reader.readexactly(1))[0]
                mult, length = 1, 0
                while True:
                    d = (await reader.readexactly(1))[0]
                    length += (d & 0x7F) * mult
                    mult *= 128
                    if not d & 0x80:
                        break
                body = await reader.readexactly(length) if length else b""
                ptype = b0 >> 4

                if ptype == 1:  # CONNECT
                    pos = 2 + struct.unpack("!H", body[:2])[0]  # protocol name
                    pos += 4  # level, flags, keepalive
                    idlen = struct.unpack("!H", body[pos:pos + 2])[0]
                    c.client_id = body[pos + 2:pos + 2 + idlen].decode("utf-8", "replace") or f"anon-{peer[1]}"
                    c.send(0x20, b"\x00\x00")
                    self.clients.add(c)
                    print(f"[broker] + {c.client_id} {peer[0]}:{peer[1]}  ({len(self.clients)} clients)")
                elif ptype == 3:  # PUBLISH
                    qos = (b0 >> 1) & 0x03
                    retain = bool(b0 & 0x01)
                    tlen = struct.unpack("!H", body[:2])[0]
                    topic = body[2:2 + tlen].decode("utf-8", "replace")
                    pos = 2 + tlen
                    if qos > 0:
                        pid = body[pos:pos + 2]
                        pos += 2
                        if qos == 1:
                            c.send(0x40, pid)
                        elif qos == 2:
                            c.send(0x50, pid)
                    if self.verbose:
                        print(f"[broker] {c.client_id} -> {topic} ({len(body) - pos} B)")
                    self.route(topic, body[pos:], retain, c)
                elif ptype == 6:  # PUBREL (QoS 2 flow)
                    c.send(0x70, body[:2])
                elif ptype == 8:  # SUBSCRIBE
                    pid = body[:2]
                    pos, granted, new = 2, bytearray(), []
                    while pos < len(body):
                        tlen = struct.unpack("!H", body[pos:pos + 2])[0]
                        flt = body[pos + 2:pos + 2 + tlen].decode("utf-8", "replace")
                        pos += 2 + tlen + 1
                        c.subs.add(flt)
                        new.append(flt)
                        granted.append(0)
                    c.send(0x90, pid + bytes(granted))
                    print(f"[broker]   {c.client_id} subscribed {', '.join(new)}")
                    for topic, payload in self.retained.items():
                        if any(topic_matches(f, topic) for f in new):
                            tb = topic.encode("utf-8")
                            c.send(0x31, struct.pack("!H", len(tb)) + tb + payload)
                elif ptype == 10:  # UNSUBSCRIBE
                    pid = body[:2]
                    pos = 2
                    while pos < len(body):
                        tlen = struct.unpack("!H", body[pos:pos + 2])[0]
                        c.subs.discard(body[pos + 2:pos + 2 + tlen].decode("utf-8", "replace"))
                        pos += 2 + tlen
                    c.send(0xB0, pid)
                elif ptype == 12:  # PINGREQ
                    c.send(0xD0)
                elif ptype == 14:  # DISCONNECT
                    break
                await writer.drain()
        except (asyncio.IncompleteReadError, ConnectionError, OSError):
            pass
        finally:
            if c in self.clients:
                self.clients.discard(c)
                print(f"[broker] - {c.client_id}  ({len(self.clients)} clients)")
            try:
                writer.close()
            except Exception:
                pass

    async def stats(self):
        last, t0 = 0, time.monotonic()
        while True:
            await asyncio.sleep(30)
            n = self.msg_count
            dt = time.monotonic() - t0
            print(f"[broker] {len(self.clients)} clients, {(n - last) / dt:.1f} msg/s, {len(self.retained)} retained")
            last, t0 = n, time.monotonic()


async def main():
    ap = argparse.ArgumentParser(description="Tiny MQTT broker for the Hybrid Plant digital twin demo")
    ap.add_argument("--host", default="0.0.0.0")
    ap.add_argument("--port", type=int, default=1883)
    ap.add_argument("-v", "--verbose", action="store_true", help="log every PUBLISH")
    a = ap.parse_args()
    broker = Broker(a.verbose)
    server = await asyncio.start_server(broker.handle, a.host, a.port)
    print(f"[broker] MQTT 3.1.1 broker listening on {a.host}:{a.port}  (Ctrl+C to stop)")
    asyncio.create_task(broker.stats())
    async with server:
        await server.serve_forever()


if __name__ == "__main__":
    try:
        asyncio.run(main())
    except KeyboardInterrupt:
        print("\n[broker] stopped")
