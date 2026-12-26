using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;

// ============================================================================
//  Minimal MQTT 3.1.1 client (QoS 0 publish, QoS 0/1 receive) over plain TCP.
//  Zero dependencies - works with Mosquitto, HiveMQ, EMQX, Node-RED Aedes and
//  the bundled Tools/scada_simulator/mini_broker.py.
// ============================================================================
namespace HybridPlant.Mqtt
{
    public class MiniMqttClient : IDisposable
    {
        TcpClient _tcp;
        NetworkStream _stream;
        Thread _reader;
        readonly object _writeLock = new object();
        volatile bool _running;
        DateTime _lastSend = DateTime.UtcNow;
        ushort _packetId = 1;
        ushort _keepAlive = 30;

        public readonly ConcurrentQueue<KeyValuePair<string, byte[]>> Inbox = new ConcurrentQueue<KeyValuePair<string, byte[]>>();
        public string LastError { get; private set; }
        public bool IsConnected => _running && _tcp != null && _tcp.Connected;

        public bool Connect(string host, int port, string clientId, string username = null, string password = null,
                            ushort keepAliveSeconds = 30, int timeoutMs = 3000)
        {
            try
            {
                _keepAlive = keepAliveSeconds;
                _tcp = new TcpClient { NoDelay = true };
                var ar = _tcp.BeginConnect(host, port, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(timeoutMs))
                {
                    LastError = $"Timeout connecting to {host}:{port}";
                    Close();
                    return false;
                }
                _tcp.EndConnect(ar);
                _stream = _tcp.GetStream();

                // ---- CONNECT
                var vh = new List<byte>(64);
                WriteString(vh, "MQTT");
                vh.Add(4); // protocol level 3.1.1
                byte flags = 0x02; // clean session
                if (!string.IsNullOrEmpty(username)) flags |= 0x80;
                if (!string.IsNullOrEmpty(password)) flags |= 0x40;
                vh.Add(flags);
                vh.Add((byte)(_keepAlive >> 8));
                vh.Add((byte)(_keepAlive & 0xFF));
                WriteString(vh, clientId);
                if (!string.IsNullOrEmpty(username)) WriteString(vh, username);
                if (!string.IsNullOrEmpty(password)) WriteString(vh, password);
                Send(0x10, vh);

                // ---- CONNACK
                _stream.ReadTimeout = timeoutMs;
                int header = _stream.ReadByte();
                int len = ReadRemainingLength();
                byte[] body = ReadExact(len);
                if ((header & 0xF0) != 0x20 || body.Length < 2 || body[1] != 0)
                {
                    LastError = "Broker refused connection (CONNACK rc=" + (body.Length > 1 ? body[1].ToString() : "?") + ")";
                    Close();
                    return false;
                }
                _stream.ReadTimeout = Timeout.Infinite;

                _running = true;
                _reader = new Thread(ReadLoop) { IsBackground = true, Name = "MQTT-Reader" };
                _reader.Start();
                LastError = null;
                return true;
            }
            catch (Exception e)
            {
                LastError = e.Message;
                Close();
                return false;
            }
        }

        public void Subscribe(string topicFilter)
        {
            var b = new List<byte>(topicFilter.Length + 8);
            ushort id = NextId();
            b.Add((byte)(id >> 8));
            b.Add((byte)(id & 0xFF));
            WriteString(b, topicFilter);
            b.Add(0); // requested QoS 0
            Send(0x82, b);
        }

        public void Publish(string topic, string payload, bool retain = false)
        {
            if (!IsConnected) return;
            var data = Encoding.UTF8.GetBytes(payload ?? "");
            var b = new List<byte>(topic.Length + data.Length + 4);
            WriteString(b, topic);
            b.AddRange(data);
            Send((byte)(0x30 | (retain ? 1 : 0)), b);
        }

        /// <summary>Call regularly (main thread) to keep the session alive.</summary>
        public void Tick()
        {
            if (!IsConnected) return;
            if ((DateTime.UtcNow - _lastSend).TotalSeconds > _keepAlive * 0.5)
            {
                try { Send(0xC0, new List<byte>()); }
                catch (Exception e) { LastError = e.Message; _running = false; }
            }
        }

        public void Disconnect()
        {
            try { if (IsConnected) Send(0xE0, new List<byte>()); } catch { /* ignore */ }
            Close();
        }

        public void Dispose() => Disconnect();

        // ------------------------------------------------------------------
        void Close()
        {
            _running = false;
            try { _stream?.Close(); } catch { /* ignore */ }
            try { _tcp?.Close(); } catch { /* ignore */ }
            _stream = null;
            _tcp = null;
        }

        ushort NextId()
        {
            _packetId++;
            if (_packetId == 0) _packetId = 1;
            return _packetId;
        }

        void Send(byte header, List<byte> body)
        {
            lock (_writeLock)
            {
                if (_stream == null) throw new IOException("Not connected");
                var packet = new List<byte>(body.Count + 5) { header };
                int len = body.Count;
                do
                {
                    byte enc = (byte)(len % 128);
                    len /= 128;
                    if (len > 0) enc |= 0x80;
                    packet.Add(enc);
                } while (len > 0);
                packet.AddRange(body);
                var arr = packet.ToArray();
                _stream.Write(arr, 0, arr.Length);
                _lastSend = DateTime.UtcNow;
            }
        }

        void ReadLoop()
        {
            try
            {
                while (_running)
                {
                    int h = _stream.ReadByte();
                    if (h < 0) break;
                    int len = ReadRemainingLength();
                    byte[] body = ReadExact(len);
                    int type = h >> 4;
                    if (type == 3) // PUBLISH
                    {
                        int qos = (h >> 1) & 0x03;
                        int tl = (body[0] << 8) | body[1];
                        string topic = Encoding.UTF8.GetString(body, 2, tl);
                        int idx = 2 + tl;
                        if (qos > 0)
                        {
                            byte hi = body[idx], lo = body[idx + 1];
                            idx += 2;
                            if (qos == 1) Send(0x40, new List<byte> { hi, lo }); // PUBACK
                        }
                        var payload = new byte[body.Length - idx];
                        Buffer.BlockCopy(body, idx, payload, 0, payload.Length);
                        Inbox.Enqueue(new KeyValuePair<string, byte[]>(topic, payload));
                    }
                    // SUBACK (9), PINGRESP (13), PUBACK (4) are ignored
                }
            }
            catch (Exception e)
            {
                if (_running) LastError = e.Message;
            }
            _running = false;
        }

        int ReadRemainingLength()
        {
            int multiplier = 1, value = 0, b;
            do
            {
                b = _stream.ReadByte();
                if (b < 0) throw new IOException("Connection closed");
                value += (b & 0x7F) * multiplier;
                multiplier *= 128;
            } while ((b & 0x80) != 0);
            return value;
        }

        byte[] ReadExact(int n)
        {
            var buf = new byte[n];
            int off = 0;
            while (off < n)
            {
                int r = _stream.Read(buf, off, n - off);
                if (r <= 0) throw new IOException("Connection closed");
                off += r;
            }
            return buf;
        }

        static void WriteString(List<byte> b, string s)
        {
            var d = Encoding.UTF8.GetBytes(s);
            b.Add((byte)(d.Length >> 8));
            b.Add((byte)(d.Length & 0xFF));
            b.AddRange(d);
        }
    }
}
