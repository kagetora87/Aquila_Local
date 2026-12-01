using AquilaLocal.Companion.Helpers;
using Xunit;

namespace Aquila.Companion.Tests;

public sealed class VoicePackTests
{
    [Fact]
    public void Packs_the_runtime_and_kitten_but_not_the_other_speech_model_and_unpacks_whole()
    {
        using var dir = new TempDir();
        string speech = dir.File("speech");
        foreach (string f in new[] { "python/python.exe", "python/Lib/x.py", "models/kitten/config.json", "models/custom/model.safetensors", "kitten-hub/h.bin", "kitten-packages/kittenml/__init__.py" })
        {
            string p = Path.Combine(speech, f);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllText(p, f);
        }
        File.WriteAllText(Path.Combine(speech, "model-manifest.json"), "{}");
        string worker = dir.File("SpeechWorker.py");
        File.WriteAllText(worker, "print()");

        var contents = VoicePack.Contents(speech, worker);
        Assert.DoesNotContain(contents, c => c.Entry.Contains("custom"));
        Assert.Contains(contents, c => c.Entry == "models/kitten/config.json");
        Assert.Contains(contents, c => c.Entry == "SpeechWorker.py");

        string zip = dir.File("pack.zip");
        VoicePack.Build(contents, zip, null, CancellationToken.None);
        string target = dir.File("helper/speech");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "old.txt"), "old");
        VoicePack.Unpack(zip, target);
        Assert.True(VoicePack.Ready(target));
        Assert.False(File.Exists(Path.Combine(target, "old.txt")));
        Assert.Equal("models/kitten/config.json", File.ReadAllText(Path.Combine(target, "models", "kitten", "config.json")));

        Directory.Delete(Path.Combine(speech, "kitten-hub"), true);
        Assert.Throws<IOException>(() => VoicePack.Contents(speech, worker));
    }
}
