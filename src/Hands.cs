using Itachi.Core;
using Itachi.Core.Guardian;
using Itachi.Core.Mind;
using Itachi.Hands;

namespace Itachi.Service;

/// <summary>Watching the owner's hand on the webcam and turning a clear swipe into a small, allowed action.</summary>
public sealed partial class Assistant
{
    HandCamera? _handsCam;

    /// <summary>Turns the webcam hand watcher on or off. The camera runs only while the owner has switched it on.</summary>
    public async Task<Reply> HandControl(bool on, string text, string g, CancellationToken c)
    {
        if (!on)
        {
            var had = _handsCam != null;
            CloseHands();
            return had
                ? new(L(g, "Hand control is off.", "Hand control band hai.", "हैंड कंट्रोल बंद है।"), null, g, Ok: true)
                : new(L(g, "Hand control is already off.", "Hand control pehle se band hai.", "हैंड कंट्रोल पहले से बंद है।"), null, g);
        }
        if (_handsCam?.Running == true) return new(L(g, "Hand control is already on.", "Hand control pehle se chalu hai.", "हैंड कंट्रोल पहले से चालू है।"), null, g);
        var cam = new HandCamera();
        var r = await Act("camera.read", new { use = "hands" }, "Start hand control through the webcam", text, async _ =>
        {
            var o = await cam.Start(c);
            if (o.Ok) { cam.Gesture += OnGesture; _handsCam = cam; Log.Info("hand control: camera started"); }
            return o;
        }, g, c: c);
        if (!r.Ok) { Log.Info("hand control: camera failed: " + r.Text); return r with { Text = L(g, $"I couldn't start hand control. {r.Text}", $"Hand control start nahi ho paya. {r.Text}", $"हैंड कंट्रोल शुरू नहीं हो पाया। {r.Text}") }; }
        return new(L(g, "Hand control is on. Swipe left to go back, right for the next app, up for task view, and down to minimise the current app. Say “stop hand control” to turn it off.", "Hand control chalu hai. Left swipe karo peeche jaane ke liye, right swipe agle app ke liye, upar task view ke liye, aur neeche current app chhupane ke liye. Band karne ke liye bolo “stop hand control”.", "हैंड कंट्रोल चालू है। बाएँ स्वाइप करें पीछे जाने के लिए, दाएँ अगले ऐप के लिए, ऊपर टास्क व्यू के लिए, और नीचे मौजूदा ऐप छिपाने के लिए। बंद करने के लिए कहें “stop hand control”।"), null, g);
    }

    /// <summary>What the camera sees right now, in words, for the hand_see tool.</summary>
    public string HandLook()
    {
        var cam = _handsCam;
        if (cam == null || !cam.Running) return "Hand control is off. The owner can say “start hand control”.";
        var r = cam.Last; var seen = $"The camera has looked at {cam.Frames} pictures" + (cam.Why.Length > 0 ? $" and reported: {cam.Why}" : "") + ".";
        if (!r.Seen || Environment.TickCount64 - r.At > 1500) return $"Hand control is on, but no hand is in view of the camera right now. {seen}";
        var move = r.Move.Length > 0 ? $", and it just moved {r.Move}" : "";
        return $"Hand control is on. A hand is in the {r.Where} part of the camera view{move}. Side to side it is at {r.X:0.00}, top to bottom {r.Y:0.00} (0 to 1). {seen}";
    }

    public void CloseHands()
    {
        var cam = Interlocked.Exchange(ref _handsCam, null);
        if (cam == null) return;
        try { cam.Gesture -= OnGesture; } catch (Exception) { }
        cam.Stop();
        cam.Dispose();
    }

    void OnGesture(HandReading r)
    {
        if (r.Move.Length == 0) return;
        Log.Info($"hand gesture: {r.Move} (at {r.X:0.00}, {r.Y:0.00})");
        _ = Task.Run(async () =>
        {
            try
            {
                if (k.Guardian.Halted || k.Guardian.Stop.IsCancellationRequested) return;
                var reply = await Swipe(r.Move);
                if (reply.Text.Length > 0 && !k.Guardian.Stop.IsCancellationRequested) k.Show(Note(reply.Text, reply.Ok ? "quiet" : "warn", 4));
            }
            catch (OperationCanceledException) { }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { Log.Info("hand swipe: " + e.Message); }
            catch (Exception e) { Log.Error("hand swipe", e); }
        });
    }

    static Win32Window? NextWindow()
    {
        // A stable order (by window handle) so repeated swipes visit every open window in turn.
        var list = Desk.All().Where(w => !w.Minimized && !Desk.Own.Contains(w.Pid) && w.Title.Length > 0).OrderBy(w => w.Handle).ToList();
        if (list.Count == 0) return null;
        var front = Desk.Working();
        var i = front == null ? -1 : list.FindIndex(w => w.Handle == front.Handle);
        if (i < 0) return list[0];
        return list.Count == 1 ? null : list[(i + 1) % list.Count];
    }

    /// <summary>One swipe: left goes back, right switches to the next app, up opens task view, down minimises the current app.</summary>
    async Task<Reply> Swipe(string dir)
    {
        var c = k.Guardian.Stop;
        switch (dir)
        {
            case "left":
            {
                var w = Desk.Working();
                if (w == null) return new("No app is in front to go back in.", null, "en", Ok: false);
                var name = Desk.Name(w); var h = w.Handle;
                return await Act("input.act", new { app = name, keys = "alt+left" }, $"Go back in {name}", "hand gesture left", async t =>
                {
                    var o = await k.Hands.Keys("alt+left", h, t);
                    return o.Ok ? new Outcome(true, $"Went back in {name}.", o.Verified) : o;
                }, "en", c: c);
            }
            case "right":
            {
                if (NextWindow() is not { } next) return new("No other app is open to switch to.", null, "en", Ok: false);
                var name = Desk.Name(next); var h = next.Handle;
                return await Act("window.manage", new { app = name, op = "front" }, $"Switch to {name}", "hand gesture right", async t =>
                {
                    var ok = await Desk.Focus(h, t);
                    return new Outcome(ok, ok ? $"{name} is in front." : $"{name} didn't come to the front.", ok);
                }, "en", c: c);
            }
            case "up":
                return await Act("input.act", new { keys = "win+tab" }, "Open task view", "hand gesture up", t => k.Hands.TaskView(t), "en", c: c);
            case "down":
            {
                var w = Desk.Working();
                if (w == null) return new("No app is in front to minimise.", null, "en", Ok: false);
                var name = Desk.Name(w); var h = w.Handle;
                return await Act("window.manage", new { app = name, op = "minimize" }, $"Minimise {name}", "hand gesture down", async t =>
                {
                    var ok = await Desk.Minimize(h, t);
                    return new Outcome(ok, ok ? $"{name} is minimised." : $"{name} didn't minimise.", ok);
                }, "en", c: c);
            }
            default: return new("", null, "en");
        }
    }
}
