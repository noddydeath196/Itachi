using Itachi.Core;
using Itachi.Core.Guardian;
using Itachi.Core.Mind;

namespace Itachi.Service;

/// <summary>Fast-path commands for the owner's voice.</summary>
public sealed partial class Assistant
{
    float[]? _voiceSample;
    DateTime _voiceSampleAt;

    /// <summary>Keeps the latest stretch of spoken words, so the owner can teach ITACHI their voice.</summary>
    public void VoiceSample(float[] audio) { _voiceSample = audio; _voiceSampleAt = DateTime.UtcNow; }

    async Task<Reply> EnrollVoice(string text, string g, CancellationToken c)
    {
        if (_via != "voice" || _voiceSample is not { Length: > 0 } s || DateTime.UtcNow - _voiceSampleAt > TimeSpan.FromSeconds(20))
            return new(L(g, "I learn your voice from your spoken words. Press Ctrl+Alt+V and say: “Itachi, remember my voice, this is me”.", "Main aapki awaaz aapke bole shabdon se seekhta hoon. Ctrl+Alt+V dabaiye aur kahiye: “Itachi, remember my voice”.", "मैं आपकी आवाज़ आपके बोले शब्दों से सीखता हूँ। Ctrl+Alt+V दबाइए और कहिए: “Itachi, remember my voice”।"), null, g, Ok: false);
        var r = await Act("voice.owner", new { action = "learn" }, "Learn your voice", text, _ =>
        {
            var o = k.Owner.Learn(s);
            if (o.Ok) k.Settings.Set("voice.owner", "true", Origin.Owner);
            return Task.FromResult(o);
        }, g, c: c);
        if (!r.Ok) return r;
        _voiceSample = null;
        return new(r.Text + " " + L(g, "From now on I obey only your voice when you speak. Say it again later to teach me more, or say “obey everyone” to turn this off.", "Ab se main sirf aapki awaaz sununga. Baad mein phir boliye to aur seekh lunga, ya “obey everyone” boliye.", "अब से मैं केवल आपकी आवाज़ सुनूँगा। बाद में फिर कहिए तो और सीख लूँगा, या “obey everyone” कहिए।"), null, g);
    }
}
