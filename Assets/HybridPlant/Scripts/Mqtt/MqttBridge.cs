using System;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;

// ============================================================================
//  MQTT bridge between the Digital Twin and the SCADA layer.
//  Topics (base = hybridplant):
//    base/state        full PlantSnapshot JSON        (SCADA -> Twin, or Twin -> dashboards)
//    base/cmd          PlantCommand JSON              (Twin/Node-RED -> SCADA)
//    base/events       PlantEvent JSON                (alarms / EMS actions)
//    base/solar|wind|generator|bess|substation|loads|kpi   per-unit telemetry (for dashboards / DB)
// ============================================================================
namespace HybridPlant.Mqtt
{
    public class MqttBridge : MonoBehaviour
    {
        [Header("Broker")]
        public string host = "127.0.0.1";
        public int port = 1883;
        public string username = "";
        public string password = "";
        public string baseTopic = "hybridplant";
        public bool connectOnStart = false;

        [Header("Telemetry publishing (Internal simulator mode)")]
        public bool publishTelemetry = true;
        public float publishInterval = 1f;

        public string Status { get; private set; } = "Disconnected";
        public bool IsConnected => _client != null && _client.IsConnected;
        public int MessagesIn { get; private set; }
        public int MessagesOut { get; private set; }

        MiniMqttClient _client;
        Task<bool> _connectTask;
        MiniMqttClient _pending;
        float _pubTimer;
        PlantController _plant;
        readonly string _clientId = "unity-twin-" + Guid.NewGuid().ToString("N").Substring(0, 6);

        void Start()
        {
            _plant = PlantController.Instance != null ? PlantController.Instance : FindFirstObjectByType<PlantController>();
            if (_plant != null) _plant.Alarms.OnAlarm += OnAlarm;
            if (connectOnStart) Connect();
        }

        public void Connect()
        {
            if (_connectTask != null) return;
            Disconnect();
            Status = $"Connecting to {host}:{port} ...";
            var c = new MiniMqttClient();
            string h = host, u = username, p = password;
            int prt = port;
            string bt = baseTopic;
            _pending = c;
            _connectTask = Task.Run(() =>
            {
                bool ok = c.Connect(h, prt, _clientId, u, p);
                if (ok)
                {
                    c.Subscribe(bt + "/state");
                    c.Subscribe(bt + "/cmd");
                    c.Subscribe(bt + "/events");
                }
                return ok;
            });
        }

        public void Disconnect()
        {
            if (_client != null)
            {
                _client.Disconnect();
                _client = null;
            }
            Status = "Disconnected";
        }

        void OnDestroy()
        {
            if (_plant != null) _plant.Alarms.OnAlarm -= OnAlarm;
            Disconnect();
        }

        void OnApplicationQuit() => Disconnect();

        void Update()
        {
            if (_plant == null) _plant = PlantController.Instance;

            // ---- finish async connect on the main thread
            if (_connectTask != null && _connectTask.IsCompleted)
            {
                bool ok = _connectTask.Status == TaskStatus.RanToCompletion && _connectTask.Result;
                if (ok)
                {
                    _client = _pending;
                    Status = $"Connected {host}:{port}";
                    Debug.Log($"[MQTT] Connected to {host}:{port} as {_clientId}");
                }
                else
                {
                    Status = "Error: " + (_pending?.LastError ?? "connect failed");
                    Debug.LogWarning("[MQTT] " + Status);
                }
                _pending = null;
                _connectTask = null;
            }

            if (_client == null) return;
            if (!_client.IsConnected)
            {
                Status = "Connection lost: " + _client.LastError;
                _client = null;
                return;
            }
            _client.Tick();

            // ---- inbound
            int budget = 50;
            while (budget-- > 0 && _client.Inbox.TryDequeue(out var msg))
            {
                MessagesIn++;
                HandleMessage(msg.Key, Encoding.UTF8.GetString(msg.Value));
            }

            // ---- outbound telemetry (when Unity itself is the simulator)
            if (_plant != null && _plant.mode == DataSourceMode.InternalSimulator && publishTelemetry)
            {
                _pubTimer += Time.unscaledDeltaTime;
                if (_pubTimer >= publishInterval)
                {
                    _pubTimer = 0f;
                    PublishTelemetry(_plant.State);
                }
            }
        }

        void HandleMessage(string topic, string json)
        {
            if (_plant == null) return;
            try
            {
                if (topic == baseTopic + "/state")
                {
                    if (_plant.mode != DataSourceMode.MqttLive) return;
                    var snap = JsonUtility.FromJson<PlantSnapshot>(json);
                    if (snap != null) _plant.OnSnapshotReceived(snap);
                }
                else if (topic == baseTopic + "/cmd")
                {
                    if (_plant.mode != DataSourceMode.InternalSimulator) return; // external simulator handles it
                    var cmd = JsonUtility.FromJson<PlantCommand>(json);
                    if (cmd != null && cmd.origin != "unity") _plant.OnRemoteCommand(cmd);
                }
                else if (topic == baseTopic + "/events")
                {
                    if (_plant.mode != DataSourceMode.MqttLive) return;
                    var ev = JsonUtility.FromJson<PlantEvent>(json);
                    if (ev != null) _plant.OnRemoteEvent(ev);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[MQTT] Bad message on {topic}: {e.Message}");
            }
        }

        public void PublishCommand(PlantCommand c)
        {
            if (!IsConnected) { Debug.LogWarning("[MQTT] Not connected - command dropped"); return; }
            c.origin = "unity";
            Pub(baseTopic + "/cmd", JsonUtility.ToJson(c));
        }

        void OnAlarm(AlarmRecord r)
        {
            if (!IsConnected || _plant == null || _plant.mode != DataSourceMode.InternalSimulator) return;
            var ev = new PlantEvent { severity = r.severity, unit = r.unit, message = r.message, day = _plant.State.day, timeOfDay = _plant.State.timeOfDay };
            Pub(baseTopic + "/events", JsonUtility.ToJson(ev));
        }

        public void PublishTelemetry(PlantSnapshot s)
        {
            if (!IsConnected || s == null) return;
            Pub(baseTopic + "/state", JsonUtility.ToJson(s));
            Pub(baseTopic + "/solar", JsonUtility.ToJson(s.solar));
            Pub(baseTopic + "/wind", JsonUtility.ToJson(s.wind));
            Pub(baseTopic + "/generator", JsonUtility.ToJson(s.generator));
            Pub(baseTopic + "/bess", JsonUtility.ToJson(s.battery));
            Pub(baseTopic + "/substation", JsonUtility.ToJson(s.substation));
            Pub(baseTopic + "/loads", JsonUtility.ToJson(s.loads));
            Pub(baseTopic + "/kpi", JsonUtility.ToJson(s.kpi));
        }

        void Pub(string topic, string payload)
        {
            try
            {
                _client.Publish(topic, payload);
                MessagesOut++;
            }
            catch (Exception e)
            {
                Status = "Publish error: " + e.Message;
            }
        }
    }
}
