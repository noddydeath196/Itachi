using Itachi.Core.Mind;
using Itachi.Hands;

namespace Itachi.Tests;

public class HandTrackerTests
{
    // Dark background, and a block of skin colour where the hand is.
    static byte[] Frame(int w, int h, params (int X, int Y, int W, int H)[] boxes)
    {
        var px = new byte[w * h * 4];
        for (var i = 0; i < px.Length; i += 4) { px[i] = 90; px[i + 1] = 40; px[i + 2] = 20; px[i + 3] = 255; }
        foreach (var b in boxes)
            for (var y = b.Y; y < b.Y + b.H; y++)
                for (var x = b.X; x < b.X + b.W; x++)
                {
                    var i = (y * w + x) * 4;
                    px[i] = 120; px[i + 1] = 150; px[i + 2] = 200; px[i + 3] = 255;
                }
        return px;
    }

    [Fact]
    public void A_hand_moving_to_the_owners_right_is_read_as_right_once()
    {
        var t = new HandTracker();
        var first = t.Feed(Frame(640, 480, (430, 180, 110, 110)), 640, 480, 1000);
        Assert.True(first.Seen);
        Assert.Equal("", first.Move);
        Assert.True(first.X < 0.35);
        // In the camera picture the hand goes the other way, because the view is mirrored for the owner.
        var second = t.Feed(Frame(640, 480, (80, 180, 110, 110)), 640, 480, 1300);
        Assert.Equal("right", second.Move);
        Assert.True(second.X > 0.65);
        // Holding the hand still does not repeat the move.
        var third = t.Feed(Frame(640, 480, (80, 180, 110, 110)), 640, 480, 1600);
        Assert.Equal("", third.Move);
    }

    [Fact]
    public void No_skin_colour_means_no_hand()
    {
        var t = new HandTracker();
        var none = t.Feed(Frame(640, 480), 640, 480, 1000);
        Assert.False(none.Seen);
        Assert.Equal("not in view", none.Where);
    }
}

public class HandCommandTests
{
    [Theory]
    [InlineData("start hand control", "hands.on")]
    [InlineData("turn on hand gestures", "hands.on")]
    [InlineData("enable hand tracking", "hands.on")]
    [InlineData("stop hand control", "hands.off")]
    [InlineData("turn off hand gestures", "hands.off")]
    [InlineData("disable gesture control", "hands.off")]
    public void Hand_control_phrases_work_without_a_model(string said, string intent)
    {
        Assert.Equal(intent, Router.Read(said)?.Name);
    }
}

public class VoiceCommandTests
{
    [Theory]
    [InlineData("remember my voice", "voice.enroll")]
    [InlineData("remember my voice, this is me", "voice.enroll")]
    [InlineData("learn my voice now", "voice.enroll")]
    [InlineData("learn my voice", "voice.enroll")]
    [InlineData("this is my voice", "voice.enroll")]
    [InlineData("forget my voice", "voice.forget")]
    [InlineData("obey only my voice", "voice.only")]
    [InlineData("answer to my voice only", "voice.only")]
    [InlineData("only obey me", "voice.only")]
    [InlineData("obey everyone", "voice.anyone")]
    [InlineData("stop obeying only my voice", "voice.anyone")]
    public void Voice_owner_phrases_work_without_a_model(string said, string intent)
    {
        Assert.Equal(intent, Router.Read(said)?.Name);
    }

    [Fact]
    public void Voiceprint_similarity_finds_the_owner_and_rejects_a_stranger()
    {
        var owner = new[] { new[] { 1f, 0f, 0f }, new[] { 0.9f, 0.1f, 0f } };
        Assert.Equal(1f, Itachi.Voice.VoiceOwner.Similarity(new[] { 1f, 0f, 0f }, new[] { 2f, 0f, 0f }), 3);
        Assert.Equal(0f, Itachi.Voice.VoiceOwner.Similarity(new[] { 1f, 0f, 0f }, new[] { 0f, 1f, 0f }), 3);
        Assert.True(Itachi.Voice.VoiceOwner.Best(owner, new[] { 0.98f, 0.05f, 0f }) >= Itachi.Voice.VoiceOwner.ThresholdFor("normal"));
        Assert.True(Itachi.Voice.VoiceOwner.Best(owner, new[] { 0f, 0f, 1f }) < Itachi.Voice.VoiceOwner.ThresholdFor("normal"));
        Assert.True(Itachi.Voice.VoiceOwner.ThresholdFor("low") < Itachi.Voice.VoiceOwner.ThresholdFor("normal"));
        Assert.True(Itachi.Voice.VoiceOwner.ThresholdFor("high") > Itachi.Voice.VoiceOwner.ThresholdFor("normal"));
        Assert.Equal(Itachi.Voice.VoiceOwner.ThresholdFor("normal"), Itachi.Voice.VoiceOwner.ThresholdFor(""));
        Assert.Equal(Itachi.Voice.VoiceOwner.ThresholdFor("high"), Itachi.Voice.VoiceOwner.ThresholdFor("Strict"));
    }
}

public class CodeFileTests
{
    [Fact]
    public void Text_files_can_be_written_inside_the_owners_folder_and_undone()
    {
        var root = Path.Combine(Path.GetTempPath(), "itachi-code-" + Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "main.py");
            Assert.True(Code.Allowed(path, [root], out var full));
            Assert.True(Code.TextFile(full));
            Assert.False(Code.Allowed(Path.Combine(root, "..", "outside.py"), [root], out _));
            var made = Code.Write(full, "print('hi')\n", out var was);
            Assert.True(made.Ok);
            Assert.Null(was);
            Assert.Equal("print('hi')\n", File.ReadAllText(full));
            var again = Code.Write(full, "print('bye')\n", out was);
            Assert.True(again.Ok);
            Assert.Equal("print('hi')\n", was);
            Assert.True(Code.Restore(full, was).Ok);
            Assert.Equal("print('hi')\n", File.ReadAllText(full));
            var binary = Code.Write(Path.Combine(root, "tool.exe"), "x", out _);
            Assert.False(binary.Ok);
        }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
    }
}
