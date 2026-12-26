"""
Minimal MQTT 3.1.1 client (standard library only).

Enough for the SCADA simulator: CONNECT, SUBSCRIBE, PUBLISH (QoS 0, receives
QoS 0/1), PINGREQ keep-alive and a background reader thread.
If you prefer a full client, paho-mqtt can be used instead - the topics and
JSON payloads are identical.
"""
import socket
import struct
import threading
import time


def _enc_str(s):
    b = s.encode("utf-8")
    return struct.pack("!H", len(b)) + b


def _enc_len(n):
    out = bytearray()
    while True:
        d = n % 128
        n //= 128
        if n:
            d |= 0x80
        out.append(d)
        if not n:
            return bytes(out)


class MqttLite:
    def __init__(self, client_id, on_message=None, keepalive=30):
        self.client_id = client_id
        self.on_message = on_message
        self.keepalive = keepalive
        self.sock = None
        self.connected = False
        self._lock = threading.Lock()
        self._pid = 1
        self._last_tx = 0.0
        self._reader = None

    # ---------------------------------------------------------------- connection
    def connect(self, host="127.0.0.1", port=1883, username=None, password=None, timeout=5.0):
        self.sock = socket.create_connection((host, port), timeout=timeout)
        self.sock.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
        flags = 0x02  # clean session
        payload = _enc_str(self.client_id)
        if username:
            flags |= 0x80
            payload += _enc_str(username)
            if password:
                flags |= 0x40
                payload += _enc_str(password)
        vh = _enc_str("MQTT") + bytes([4, flags]) + struct.pack("!H", self.keepalive)
        self._send(0x10, vh + payload)
        hdr = self._recv_exact(2)
        if hdr[0] != 0x20:
            raise ConnectionError("unexpected CONNACK header")
        ack = self._recv_exact(hdr[1])
        if ack[1] != 0:
            raise ConnectionError(f"broker refused connection (code {ack[1]})")
        self.sock.settimeout(None)
        self.connected = True
        self._reader = threading.Thread(target=self._read_loop, name="mqtt-reader", daemon=True)
        self._reader.start()
        threading.Thread(target=self._ping_loop, name="mqtt-ping", daemon=True).start()

    def disconnect(self):
        if not self.connected:
            return
        try:
            self._send(0xE0, b"")
        except OSError:
            pass
        self.connected = False
        try:
            self.sock.close()
        except OSError:
            pass

    # ---------------------------------------------------------------- api
    def subscribe(self, topic, qos=0):
        pid = self._next_pid()
        self._send(0x82, struct.pack("!H", pid) + _enc_str(topic) + bytes([qos]))

    def publish(self, topic, payload, retain=False):
        if isinstance(payload, str):
            payload = payload.encode("utf-8")
        self._send(0x30 | (0x01 if retain else 0), _enc_str(topic) + payload)

    # ---------------------------------------------------------------- internals
    def _next_pid(self):
        self._pid = self._pid % 65535 + 1
        return self._pid

    def _send(self, first_byte, body):
        data = bytes([first_byte]) + _enc_len(len(body)) + body
        with self._lock:
            self.sock.sendall(data)
            self._last_tx = time.monotonic()

    def _recv_exact(self, n):
        buf = bytearray()
        while len(buf) < n:
            chunk = self.sock.recv(n - len(buf))
            if not chunk:
                raise ConnectionError("connection closed by broker")
            buf.extend(chunk)
        return bytes(buf)

    def _read_loop(self):
        try:
            while self.connected:
                b0 = self._recv_exact(1)[0]
                mult, length = 1, 0
                while True:
                    d = self._recv_exact(1)[0]
                    length += (d & 0x7F) * mult
                    mult *= 128
                    if not d & 0x80:
                        break
                body = self._recv_exact(length) if length else b""
                ptype = b0 >> 4
                if ptype == 3:  # PUBLISH
                    qos = (b0 >> 1) & 0x03
                    tlen = struct.unpack("!H", body[:2])[0]
                    topic = body[2:2 + tlen].decode("utf-8", "replace")
                    pos = 2 + tlen
                    if qos > 0:
                        pid = body[pos:pos + 2]
                        pos += 2
                        if qos == 1:
                            self._send(0x40, pid)  # PUBACK
                    if self.on_message:
                        try:
                            self.on_message(topic, body[pos:])
                        except Exception as e:  # never kill the reader thread
                            print(f"[mqtt] handler error on {topic}: {e}")
                # SUBACK / PINGRESP / PUBACK need no action
        except (OSError, ConnectionError) as e:
            if self.connected:
                print(f"[mqtt] connection lost: {e}")
        self.connected = False

    def _ping_loop(self):
        while self.connected:
            time.sleep(1.0)
            if time.monotonic() - self._last_tx > self.keepalive * 0.5:
                try:
                    self._send(0xC0, b"")
                except OSError:
                    self.connected = False
