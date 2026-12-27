using Itachi.Core;
using Itachi.Core.Guardian;
using Itachi.Core.Store;
using Itachi.Service;
using SherpaOnnx;

namespace Itachi.Voice;

/// <summary>Whose voice is asking. The owner may teach ITACHI their voice and ask it to obey only them.</summary>
public sealed class VoiceOwner(Settings settings)
{
    /// <summary>Cosine similarity at or above this counts as the owner: relaxed, normal or strict.</summary>
    public static float ThresholdFor(string? strictness) => strictness?.ToLowerInvariant() switch { "low" or "relaxed" => 0.45f, "high" or "strict" => 0.65f, _ => 0.55f };
    /// <summary>Speech shorter than this is too little to judge; a quick "yes" or "stop" counts only right after the owner's own words.</summary>
    public const int NeedMs = 800;
    public const int MostSamples = 5;
    public static readonly TimeSpan ShortGrace = TimeSpan.FromSeconds(15);
    DateTime _lastOwner = DateTime.MinValue;
    static string Model => Where.Audio("speaker.onnx");
    static string Store => Paths.In("voice", "owner.voice");
    readonly object _gate = new();
    SpeakerEmbeddingExtractor? _ex;
    string _loaded = "";

    public bool ModelHere => File.Exists(Model);
    public bool Trained => File.Exists(Store);
    /// <summary>True when the owner asked ITACHI to obey only their voice and a voiceprint exists.</summary>
    public bool Enforced => settings.Flag("voice.owner") && Trained && ModelHere;
    public float Threshold => ThresholdFor(settings.Get("voice.owner.strict", "normal"));

    public static float Similarity(float[] a, float[] b)
    {
        if (a.Length == 0 || a.Length != b.Length) return 0;
        double dot = 0, na = 0, nb = 0;
        for (var i = 0; i < a.Length; i++) { dot += a[i] * b[i]; na += a[i] * a[i]; nb += b[i] * b[i]; }
        return na == 0 || nb == 0 ? 0 : (float)(dot / Math.Sqrt(na * nb));
    }

    /// <summary>The closest match among the saved voiceprints.</summary>
    public static float Best(IReadOnlyList<float[]> saved, float[] probe)
    {
        var best = 0f;
        foreach (var s in saved) best = Math.Max(best, Similarity(s, probe));
        return best;
    }

    float[]? Embed(float[] audio)
    {
        if (audio.Length < NeedMs * Mic.Rate / 1000 || !ModelHere) return null;
        try
        {
            lock (_gate)
            {
                if (_ex == null || _loaded != Model)
                {
                    _ex?.Dispose();
                    _ex = new SpeakerEmbeddingExtractor(new SpeakerEmbeddingExtractorConfig { Model = Model, NumThreads = 1, Debug = 0 });
                    _loaded = Model;
                }
                using var stream = _ex.CreateStream();
                stream.AcceptWaveform(Mic.Rate, audio);
                stream.InputFinished();
                if (!_ex.IsReady(stream)) return null;
                var v = _ex.Compute(stream);
                return v is { Length: > 0 } ? v : null;
            }
        }
        catch (Exception e) { Log.Info("voiceprint: " + e.Message); return null; }
    }

    /// <summary>True when this speech is the owner's, or when the owner didn't ask for this rule.</summary>
    public bool MightBeOwner(float[] audio)
    {
        if (!Enforced) return true;
        var v = Embed(audio);
        if (v == null)
        {
            // Too short to judge: a quick "yes" or "stop" counts only right after the owner's own words.
            return audio.Length < NeedMs * Mic.Rate / 1000 && DateTime.UtcNow - _lastOwner <= ShortGrace;
        }
        var saved = Load(); var match = saved.Count > 0 ? Best(saved, v) : 0f;
        var ok = saved.Count > 0 && match >= Threshold;
        Log.Info($"voiceprint: {(ok ? "owner" : "not the owner")} (match {match:0.00}, need {Threshold:0.00}, samples {saved.Count}, audio {audio.Length * 1000 / Mic.Rate} ms)");
        if (ok) _lastOwner = DateTime.UtcNow; else _lastOwner = DateTime.MinValue;
        return ok;
    }

    List<float[]> Load()
    {
        try { return File.Exists(Store) ? Json.Read<List<float[]>>(File.ReadAllText(Store)) : []; }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException) { return []; }
    }

    /// <summary>Learns the owner's voice from one spoken sentence. A few sentences make it surer.</summary>
    public Outcome Learn(float[] audio)
    {
        if (!ModelHere) return new(false, "The voice model isn't installed. Run scripts/get-models.sh small, or reinstall ITACHI.");
        var v = Embed(audio);
        if (v == null) return new(false, "That was too short to learn your voice. Say a full sentence, such as “Itachi, remember my voice, this is me”.");
        lock (_gate)
        {
            var all = Load();
            all.Add(v);
            while (all.Count > MostSamples) all.RemoveAt(0);
            Directory.CreateDirectory(Path.GetDirectoryName(Store)!);
            File.WriteAllText(Store, Json.Write(all));
            Log.Info($"voiceprint learned ({all.Count} samples)");
            return new(true, $"I learned your voice ({all.Count} of {MostSamples} samples).{(all.Count == MostSamples ? "" : " Say “remember my voice” again later to make it surer.")}", true, new { samples = all.Count });
        }
    }

    public Outcome Forget()
    {
        try
        {
            if (File.Exists(Store)) File.Delete(Store);
            return new(true, "Your voiceprint is deleted. I no longer know your voice.", true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new(false, "I couldn't delete the voiceprint. " + e.Message); }
    }
}
