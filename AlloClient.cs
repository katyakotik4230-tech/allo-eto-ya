using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using SocketIOClient;
using SocketIOClient.Transport;
using UnityEngine;

public class AlloClient : MonoBehaviour
{
    SocketIOUnity io;
    JObject S;
    string url = "http://localhost:3000", nick = "Игрок", code = "", answer = "", text = "", note = "";
    bool hostMode = true, picking, wasRinging;
    float noteUntil, nextRing;
    double skew;
    Vector2 scroll;
    readonly Dictionary<string, int> marks = new Dictionary<string, int>();
    AudioSource voice, sfx;
    AudioClip mic;
    int micPos;
    readonly Queue<float> incoming = new Queue<float>();

    [RuntimeInitializeOnLoadMethod]
    static void Boot() => new GameObject("Allo").AddComponent<AlloClient>();

    void Start()
    {
        Application.runInBackground = true;
        sfx = gameObject.AddComponent<AudioSource>();
        voice = gameObject.AddComponent<AudioSource>();
        voice.clip = AudioClip.Create("voice", 8000, 1, 8000, true, data =>
        {
            lock (incoming)
                for (int i = 0; i < data.Length; i++) data[i] = incoming.Count > 0 ? incoming.Dequeue() : 0;
        });
        voice.loop = true;
        voice.Play();
    }

    void Connect(string type, object data)
    {
        io?.Disconnect();
        io = new SocketIOUnity(new Uri(url), new SocketIOOptions { Transport = TransportProtocol.WebSocket });
        io.OnConnected += (s, e) => io.Emit(type, data);
        io.OnUnityThread("note", r =>
        {
            note = (string)JArray.Parse(r.ToString())[0];
            noteUntil = Time.time + 5;
        });
        io.OnUnityThread("state", r =>
        {
            var old = Call;
            S = (JObject)JArray.Parse(r.ToString())[0];
            skew = (double)S["now"] - Now;
            if (old != null && Call == null) { Beep(220, .5f); lock (incoming) incoming.Clear(); }
            if ((string)S["phase"] != "ROUND_END") marks.Clear();
            if ((string)S["phase"] != "IN_GAME") { answer = ""; picking = false; }
        });
        io.OnUnityThread("signal", r =>
        {
            var pcm = (string)JArray.Parse(r.ToString())[0]["pcm"];
            if (pcm == null || Call == null) return;
            var b = Convert.FromBase64String(pcm);
            lock (incoming)
            {
                if (incoming.Count > 8000) incoming.Clear();
                for (int i = 0; i + 1 < b.Length; i += 2) incoming.Enqueue(BitConverter.ToInt16(b, i) / 32768f);
            }
        });
        io.Connect();
    }

    static double Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    JObject Call => S?["call"] as JObject;
    void Act(string type, object data = null) => io.Emit("act", type, data ?? new { });

    void Beep(float freq, float sec)
    {
        var d = new float[(int)(8000 * sec)];
        for (int i = 0; i < d.Length; i++) d[i] = Mathf.Sin(2 * Mathf.PI * freq * i / 8000) * .15f;
        var c = AudioClip.Create("b", d.Length, 1, 8000, false);
        c.SetData(d, 0);
        sfx.PlayOneShot(c);
    }

    void Update()
    {
        var c = Call;
        bool talking = c != null && (bool)c["on"];
        if (talking && mic == null && Microphone.devices.Length > 0)
        {
            mic = Microphone.Start(null, true, 1, 8000);
            micPos = 0;
            Beep(880, .2f);
        }
        if (!talking && mic != null) { Microphone.End(null); mic = null; }
        if (mic != null)
        {
            int n = (Microphone.GetPosition(null) - micPos + mic.samples) % mic.samples;
            if (n >= 1600)
            {
                var f = new float[n];
                mic.GetData(f, micPos);
                micPos = (micPos + n) % mic.samples;
                var b = new byte[n * 2];
                for (int i = 0; i < n; i++)
                    BitConverter.GetBytes((short)(Mathf.Clamp(f[i], -1, 1) * 32767)).CopyTo(b, i * 2);
                Act("signal", new { pcm = Convert.ToBase64String(b) });
            }
        }
        bool ringing = c != null && !talking && !(bool)c["caller"];
        if (ringing && (!wasRinging || Time.time > nextRing)) { Beep(700, .4f); nextRing = Time.time + 1; }
        wasRinging = ringing;
    }

    bool B(string label) => GUILayout.Button(label, GUILayout.MinHeight(36));
    void L(string label) => GUILayout.Label(label);

    void Room(string id, string caption)
    {
        var rect = GUILayoutUtility.GetRect(640, 300);
        var tex = Resources.Load<Texture2D>("rooms/" + id);
        if (tex) GUI.DrawTexture(rect, tex, ScaleMode.ScaleAndCrop);
        else GUI.Box(rect, "");
        GUI.Box(new Rect(rect.x + 10, rect.yMax - 70, 220, 60), caption);
    }

    void OnGUI()
    {
        float k = Screen.height / 720f;
        GUI.matrix = Matrix4x4.Scale(new Vector3(k, k, 1));
        GUILayout.BeginArea(new Rect(20, 10, Screen.width / k - 40, 700));
        scroll = GUILayout.BeginScrollView(scroll);
        if (Time.time < noteUntil) GUILayout.Box(note);
        if (S == null) Menu(); else Game();
        GUILayout.EndScrollView();
        GUILayout.EndArea();
    }

    void Menu()
    {
        L("АЛЛО, ЭТО Я!");
        L("Адрес сервера"); url = GUILayout.TextField(url);
        L("Имя"); nick = GUILayout.TextField(nick, 20);
        hostMode = GUILayout.Toggle(hostMode, "Я ведущий");
        if (B("Создать лобби")) Connect("create", new { name = nick, hostMode });
        L("Код лобби"); code = GUILayout.TextField(code);
        if (B("Присоединиться")) Connect("join", new { code = code.Trim(), name = nick });
    }

    void Game()
    {
        var me = S["me"];
        var players = (JArray)S["players"];
        string phase = (string)S["phase"], myId = (string)me["id"];
        var others = players.Where(p => (string)p["id"] != myId).ToList();
        int left = phase == "IN_GAME" ? Mathf.Max(0, (int)(((double)S["endsAt"] - Now - skew) / 1000)) : 0;
        L($"Лобби {S["code"]}   РАУНД {S["round"]} / 10   {left} с");

        if (phase == "LOBBY")
        {
            foreach (var p in players) L($"{p["name"]}, комната {p["room"]}");
            GUI.backgroundColor = Color.red;
            if ((bool)me["boss"] && GUILayout.Button("НАЧАТЬ ИГРУ", GUILayout.Height(120))) Act("start");
            GUI.backgroundColor = Color.white;
            return;
        }
        if (phase == "GAME_OVER") { L("ИТОГИ. Победитель отмечен короной"); Table(players); return; }
        if (S["game"] is JObject g) L($"{g["name"]}: {g["rules"]}");
        if ((bool)me["isHost"]) { Host(players, phase); return; }

        var mine = players.First(p => (string)p["id"] == myId);
        var c = Call;
        Room(me["room"].ToString(), $"{mine["name"]}\nКомната {me["room"]}\n{(c == null ? "свободен" : "разговаривает")}");
        if (c != null)
        {
            var peer = players.First(p => (string)p["id"] == (string)c["peer"]);
            bool on = (bool)c["on"], caller = (bool)c["caller"];
            string status = on ? $"Разговор {(int)((Now + skew - (double)c["since"]) / 1000)} с" : caller ? "Гудки" : "ВАМ ЗВОНЯТ!";
            L($"{status}: {peer["name"]}, комната {peer["room"]}");
            if (!on && !caller && B("Ответить")) Act("accept");
            if (B(on ? "Завершить звонок" : caller ? "Отменить" : "Отклонить")) Act("hang");
        }
        else if (phase == "IN_GAME" && B("☎ Телефон: позвонить")) picking = !picking;

        if (picking && c == null)
            foreach (var p in others)
            {
                bool free = !(bool)p["busy"] && (bool)p["online"];
                GUI.enabled = free;
                if (B($"ROOM {p["room"]}  {p["name"]}{(free ? "" : "  (занят)")}")) { Act("call", new { to = (string)p["id"] }); picking = false; }
                GUI.enabled = true;
            }

        if (phase == "IN_GAME")
        {
            L("Планшет: " + me["task"]);
            if (!(bool)me["answered"])
            {
                answer = GUILayout.TextField(answer, 200);
                if (B("Отправить ответ")) Act("answer", new { text = answer });
            }
            if (!(bool)me["voted"])
            {
                L("Доска голосования");
                GUILayout.BeginHorizontal();
                foreach (var p in others) if (B((string)p["name"])) Act("vote", new { to = (string)p["id"] });
                GUILayout.EndHorizontal();
            }
        }
        L("История: " + string.Join("; ", S["log"].Select(x => (string)x)));
    }

    void Host(JArray players, string phase)
    {
        Room("host", "Комната ведущего");
        foreach (var p in players) L($"ROOM {p["room"]} {p["name"]}: {((bool)p["busy"] ? "разговаривает" : "свободен")}");
        text = GUILayout.TextField(text);
        if (B("Отправить всем")) Act("note", new { text });
        if (phase == "IN_GAME" && B("Завершить раунд")) Act("end");
        if (phase == "ROUND_END")
        {
            foreach (var p in players)
            {
                string id = (string)p["id"];
                if (!marks.ContainsKey(id)) marks[id] = (int?)p["suggest"] ?? 0;
                GUILayout.BeginHorizontal();
                L($"{p["name"]}: {p["answer"]}");
                marks[id] = GUILayout.Toolbar(marks[id], new[] { "0", "1", "2" }, GUILayout.Width(150));
                GUILayout.EndHorizontal();
            }
            if (B("ПОДТВЕРДИТЬ БАЛЛЫ")) Act("award", marks);
        }
        Table(players);
    }

    void Table(JArray players)
    {
        var sorted = players.OrderByDescending(p => (int?)p["total"] ?? 0).ToList();
        int best = sorted.Count > 0 ? (int?)sorted[0]["total"] ?? 0 : 0;
        foreach (var p in sorted)
        {
            int total = (int?)p["total"] ?? 0;
            string crown = (string)S["phase"] == "GAME_OVER" && total == best ? "👑 " : "";
            L($"{crown}{p["name"]}  |  {string.Join(" ", p["points"] ?? new JArray())}  |  всего {total}");
        }
    }

    void OnDestroy()
    {
        io?.Disconnect();
        if (mic != null) Microphone.End(null);
    }
}
