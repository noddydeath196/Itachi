using Itachi.Core.Guardian;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;
using Windows.Storage.Streams;

namespace Itachi.Hands;

/// <summary>One look through the webcam: is a hand in view, where (0 to 1, like a mirror), and which move it just made.</summary>
public sealed record HandReading(bool Seen, double X, double Y, double Size, string Move, long At)
{
    public static readonly HandReading None = new(false, 0, 0, 0, "", 0);
    /// <summary>Which part of the view, in words.</summary>
    public string Where => !Seen ? "not in view" : $"{(Y < 0.33 ? "upper" : Y > 0.67 ? "lower" : "middle")} {(X < 0.33 ? "left" : X > 0.67 ? "right" : "centre")}";
}

/// <summary>Finds a skin-coloured hand in a camera frame and reads where it moves. No model and no network.</summary>
public sealed class HandTracker
{
    const int GridW = 160, GridH = 120;
    const double MinBlob = 0.008, MaxBlob = 0.7, MoveBy = 0.10;
    readonly bool[] _mask = new bool[GridW * GridH];
    readonly bool[] _seenMask = new bool[GridW * GridH];
    readonly int[] _queue = new int[GridW * GridH];
    readonly List<(long Ms, double X, double Y)> _past = [];
    string _lastMove = "";
    long _lastMoveAt;

    static bool Skin(int r, int g, int b)
    {
        // Two common rules together, so more skin tones and more room light still count, and dark clothes or a blue wall do not.
        var mx = Math.Max(r, Math.Max(g, b)); var mn = Math.Min(r, Math.Min(g, b));
        if (mx - mn > 15 && r > 95 && g > 40 && b > 20 && r > g && r > b && Math.Abs(r - g) > 15) return true;
        var y = 0.299 * r + 0.587 * g + 0.114 * b;
        var cb = 128 - 0.168736 * r - 0.331264 * g + 0.5 * b;
        var cr = 128 + 0.5 * r - 0.418688 * g - 0.081312 * b;
        return y > 50 && cb is >= 77 and <= 127 && cr is >= 133 and <= 173;
    }

    /// <param name="ms">A clock in milliseconds; only differences matter.</param>
    public HandReading Feed(byte[] bgra, int width, int height, long ms)
    {
        if (width < 8 || height < 8 || bgra.Length < width * height * 4) return HandReading.None with { At = ms };
        // Sample the frame on a small grid so one frame costs little.
        var stepX = Math.Max(1, width / GridW); var stepY = Math.Max(1, height / GridH);
        var gw = Math.Min(GridW, width / stepX); var gh = Math.Min(GridH, height / stepY);
        for (var gy = 0; gy < gh; gy++)
            for (var gx = 0; gx < gw; gx++)
            {
                var i = ((gy * stepY) * width + gx * stepX) * 4;
                _mask[gy * GridW + gx] = Skin(bgra[i + 2], bgra[i + 1], bgra[i]);
            }
        // The largest connected patch of skin colour is the hand.
        Array.Clear(_seenMask);
        int bestCount = 0; double sumX = 0, sumY = 0;
        for (var gy0 = 0; gy0 < gh; gy0++)
        for (var gx0 = 0; gx0 < gw; gx0++)
        {
            var start = gy0 * GridW + gx0;
            if (!_mask[start] || _seenMask[start]) continue;
            int head = 0, tail = 0; _queue[tail++] = start; _seenMask[start] = true; long cx = 0, cy = 0;
            while (head < tail)
            {
                var p = _queue[head++]; var px = p % GridW; var py = p / GridW; cx += px; cy += py;
                for (var dy = -1; dy <= 1; dy++)
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        var nx = px + dx; var ny = py + dy;
                        if (nx < 0 || ny < 0 || nx >= gw || ny >= gh) continue;
                        var q = ny * GridW + nx;
                        if (_mask[q] && !_seenMask[q]) { _seenMask[q] = true; _queue[tail++] = q; }
                    }
            }
            if (tail > bestCount) { bestCount = tail; sumX = cx; sumY = cy; }
        }
        var area = bestCount / (double)(gw * gh);
        var seen = area is >= MinBlob and <= MaxBlob;
        // Mirror the picture so "right" means the owner's own right hand side.
        var x = seen ? 1 - sumX / bestCount / (gw - 1) : 0;
        var y = seen ? sumY / bestCount / (gh - 1) : 0;
        var reading = new HandReading(seen, Math.Round(x, 3), Math.Round(y, 3), Math.Round(area, 3), "", ms);
        if (!seen)
        {
            _lastMove = ""; _past.Clear();
            return reading;
        }
        _past.Add((ms, x, y));
        while (_past.Count > 0 && ms - _past[0].Ms > 900) _past.RemoveAt(0);
        // Compare with where the hand was at least 200 ms ago.
        double ox = 0, oy = 0; var found = false;
        foreach (var p in _past) if (ms - p.Ms is >= 200 and <= 850) { ox = p.X; oy = p.Y; found = true; break; }
        if (found)
        {
            var dx = x - ox; var dy = y - oy;
            if (Math.Abs(dx) >= MoveBy || Math.Abs(dy) >= MoveBy)
                _pending = Math.Abs(dx) >= Math.Abs(dy) ? (dx > 0 ? "right" : "left") : (dy > 0 ? "down" : "up");
            else _pending = "";
        }
        // One clean move is reported once; the same move again needs a pause or a new direction.
        if (_pending.Length == 0) { _lastMove = ""; return reading; }
        if (_pending != _lastMove && ms - _lastMoveAt >= 500) { _lastMove = _pending; _lastMoveAt = ms; return reading with { Move = _pending }; }
        return reading;
    }

    string _pending = "";
}

/// <summary>The webcam hand watcher. It runs only while the owner has switched it on, and never stores a picture.</summary>
public sealed class HandCamera : IDisposable
{
    readonly HandTracker _tracker = new();
    MediaCapture? _capture;
    MediaFrameReader? _reader;
    long _frames;
    int _busy;

    public HandReading Last { get; private set; } = HandReading.None;
    public bool Running => _reader != null;
    /// <summary>Half the frames the camera sent were looked at; zero means no picture arrived.</summary>
    public long Frames => Interlocked.Read(ref _frames) / 2;
    /// <summary>The first problem the camera gave, if any, in words.</summary>
    public string Why { get; private set; } = "";
    /// <summary>Raised on a camera thread when the hand makes a clear move: left, right, up or down.</summary>
    public event Action<HandReading>? Gesture;

    public async Task<Outcome> Start(CancellationToken c = default)
    {
        Stop();
        try
        {
            var groups = await MediaFrameSourceGroup.FindAllAsync();
            var group = groups == null ? null : groups.FirstOrDefault(g => g.SourceInfos.Any(i => i.SourceKind == MediaFrameSourceKind.Color));
            if (group == null) return new(false, "I can't find a camera on this PC.");
            var capture = new MediaCapture();
            await capture.InitializeAsync(new MediaCaptureInitializationSettings
            {
                SourceGroup = group,
                SharingMode = MediaCaptureSharingMode.SharedReadOnly,
                MemoryPreference = MediaCaptureMemoryPreference.Cpu,
                StreamingCaptureMode = StreamingCaptureMode.Video,
            });
            var source = capture.FrameSources.Values.FirstOrDefault(s => s.Info.SourceKind == MediaFrameSourceKind.Color);
            if (source == null) { capture.Dispose(); return new(false, "The camera gives no colour picture."); }
            var reader = await capture.CreateFrameReaderAsync(source, MediaEncodingSubtypes.Bgra8);
            if (reader == null) { capture.Dispose(); return new(false, "The camera didn't give me a reader."); }
            Last = HandReading.None; _frames = 0; Why = "";
            _capture = capture; _reader = reader;
            reader.FrameArrived += OnFrame;
            await reader.StartAsync();
            _ = c;
            return new(true, "The camera is on.", true);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Stop();
            var why = e.Message.Length > 0 ? e.Message : e.GetType().Name; Why = why;
            return new(false, $"The camera didn't start. {why}");
        }
    }

    void OnFrame(MediaFrameReader sender, MediaFrameArrivedEventArgs args)
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            using var frame = sender.TryAcquireLatestFrame();
            var bmp = frame?.VideoMediaFrame?.SoftwareBitmap;
            if (bmp == null) return;
            if (bmp.BitmapPixelFormat != BitmapPixelFormat.Bgra8)
            {
                var converted = SoftwareBitmap.Convert(bmp, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);
                bmp.Dispose();
                if (converted == null) return;
                bmp = converted;
            }
            using (bmp)
            {
                if (Interlocked.Increment(ref _frames) % 2 != 0) return; // about half the frames is plenty
                var w = bmp.PixelWidth; var h = bmp.PixelHeight;
                if (w < 8 || h < 8) return;
                var buffer = new Windows.Storage.Streams.Buffer((uint)(w * h * 4));
                bmp.CopyToBuffer(buffer);
                using var data = DataReader.FromBuffer(buffer);
                var bytes = new byte[w * h * 4];
                data.ReadBytes(bytes);
                var reading = _tracker.Feed(bytes, w, h, Environment.TickCount64);
                Last = reading;
                if (reading.Move.Length > 0) Gesture?.Invoke(reading);
            }
        }
        catch (Exception e)
        {
            // A frame can fail while the camera wakes up or stops. The next one is tried.
            if (Why.Length == 0) Why = e.Message.Length > 0 ? e.Message : e.GetType().Name;
        }
        finally { Interlocked.Exchange(ref _busy, 0); }
    }

    public void Stop()
    {
        var reader = _reader; _reader = null;
        var capture = _capture; _capture = null;
        if (reader != null)
        {
            try { reader.FrameArrived -= OnFrame; } catch (Exception) { }
            try { Task.Run(async () => { try { await reader.StopAsync(); } catch (Exception) { } try { reader.Dispose(); } catch (Exception) { } }).Wait(2000); } catch (Exception) { }
        }
        try { capture?.Dispose(); } catch (Exception) { }
        Last = HandReading.None;
    }

    public void Dispose() => Stop();
}
