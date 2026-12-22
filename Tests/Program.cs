using Nightwave;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

static void Check(bool condition, string label)
{
    if (!condition) throw new InvalidDataException(label);
    Console.WriteLine("PASS " + label);
}

if (args is ["--broadcast", var destination, var voice])
{
    Directory.CreateDirectory(Paths.Data);
    Paths.Models = Models.Load();
    Paths.Songs = Path.GetFullPath(destination);
    Directory.CreateDirectory(Paths.Songs);
    var settings = new Settings { Male = voice == "Miles", Narrator = voice != "off", Volume = 0, Seconds = 165 };
    // Include a warm start and a genre change when possible.
    var warm = Song.Library().FirstOrDefault().Track;
    if (warm != null) settings = settings with { Genres = [warm.Genre, warm.Genre == "Techno" ? "Goa Trance" : "Techno"] };
    var station = new Radio(settings);
    var timer = Stopwatch.StartNew();
    using var device = new WaveOutEvent { DesiredLatency = 160, NumberOfBuffers = 4 };
    device.Init(station.Bus.ToWaveProvider16());
    device.Play();
    station.Start();
    try
    {
        var last = "";
        while (timer.Elapsed.TotalMinutes < 7)
        {
            var v = station.Bus.State;
            string message = $"{v.Now?.Track.Title} / {station.Status} / {station.VoiceState} / {v.Next?.Track.Title}";
            if (message != last) { Console.WriteLine($"{timer.Elapsed.TotalSeconds,5:F1}s {message}"); last = message; }
            if (station.Fault != null || station.VoiceState == "Unavailable") throw new Exception("Check the station log");
            if (v.Next != null && (v.HasBreak || !settings.Narrator)) break;
            await Task.Delay(250);
        }
        var snapshot = station.Bus.State;
        Check(snapshot.Now != null && snapshot.Next != null && snapshot.Frame > Song.Hz, "live buffering while WaveOut is playing");
        Check(!station.DesignFallback && (!settings.Narrator || station.VoiceState == "Ready"), "local composition and script");
        Check(settings.Genres.Contains(snapshot.Next!.Track.Genre), "selected genre");
        station.Bus.Seek(.957);
        bool heard = false;
        for (int i = 0; i < 250; i++)
        {
            var v = station.Bus.State;
            heard |= v.Speaking == voice;
            if (v.Now == snapshot.Next && !v.Mixing) break;
            await Task.Delay(100);
        }
        var done = station.Bus.State;
        Check(done.Now == snapshot.Next && !done.Mixing && done.Speaking == null && heard == settings.Narrator, "automatic handoff and voice release");
        Check(device.PlaybackState == PlaybackState.Playing, "continuous audio device");
    }
    finally { await station.Stop(); device.Stop(); }
    Check(!station.Running && station.Bus.State.Now == null, "station shutdown");
    return;
}
if (args is ["--mix", var folder, var voiceFile, var target])
{
    Paths.Songs = Path.GetFullPath(folder);
    var pair = Song.Library().Reverse().Take(2).ToArray();
    var a = Song.Open(pair[0].File, pair[0].Track);
    var b = Song.Open(pair[1].File, pair[1].Track);
    using var reader = new WaveFileReader(voiceFile);
    var speech = new float[reader.Length / 4];
    reader.ToSampleProvider().Read(speech, 0, speech.Length);
    var mixer = new Mixer();
    mixer.Volume(90);
    mixer.Load(a); mixer.Load(b);
    mixer.Narrate(new(a.Track.Seed, b.Track.Seed, "Mara", speech));
    mixer.Seek(1 - (speech.Length + 4.0 * Song.Hz) / (a.Frames - Song.Hz));
    var mix = new float[Song.Hz * 2 * 20];
    mixer.Read(mix, 0, mix.Length);
    Check(mixer.State.Now == b && !mixer.State.Mixing && speech.All(x => x == 0), "real crossfade and speech cleared");
    using var writer = new WaveFileWriter(target, mixer.WaveFormat);
    writer.WriteSamples(mix, 0, mix.Length);
    return;
}

var initial = new Settings();
Check(Genre.All.Length == 48 && initial.Genres.Length == 8 && Genre.Valid(initial.Genres).Length == 8, "genre defaults");
Check(initial.Narrator && !initial.Male, "female default");
HashSet<string> seen = [];
string? previous = null;
for (int n = 0; n < 24; n++)
{
    var song = Tune.Pick(initial, previous, seen);
    if (previous == song.Genre || !seen.Add(song.Genre) || !initial.Genres.Contains(song.Genre)) throw new Exception("Bad shuffle");
    previous = song.Genre;
}
Check(seen.Count == 8, "three shuffle cycles without repeats");
var solo = initial with { Genres = ["Space Ambient"], Male = true, Narrator = false };
Check(Tune.Pick(solo, "Space Ambient", seen).Genre == "Space Ambient", "single-genre rotation");
const int hz = Song.Hz;
Song Tone(int id, float l, float r)
{
    var pcm = new float[hz * 2 * 40];
    for (int i = 0; i < pcm.Length; i += 2) { pcm[i] = l; pcm[i + 1] = r; }
    return new(new("Song " + id, "Techno", 132, "", "", id), pcm, "");
}
var one = Tone(1, .18f, .14f);
var two = Tone(2, .10f, .22f);
var bus = new Mixer();
var audio = new float[hz * 2];
void Run(int seconds)
{
    for (int n = 0; n < seconds; n++)
    {
        bus.Read(audio, 0, audio.Length);
        if (audio.Any(x => !float.IsFinite(x) || Math.Abs(x) > 1)) throw new Exception("Invalid output");
    }
}
bus.Load(one); bus.Load(two);
var line = Enumerable.Repeat(.3f, hz * 6).ToArray();
bus.Narrate(new(1, 2, "Mara", line));
Run(8);
int pos = bus.State.Frame;
bus.Pause(true);
Run(1);
Check(bus.State.Frame == pos && audio.All(x => x == 0), "pause holds the clock");
bus.Pause(false);
Run(26);
Check(bus.State.Now == two && bus.State.Mixing && bus.State.Speaking == "Mara", "narration over two decks");
Run(7);
Check(!bus.State.Mixing && bus.State.Now == two && line.All(x => x == 0), "voice buffer released");
Run(88);
Check(bus.State.Waiting && audio.Min() > .02f, "extended music on late generation");
bus.Load(one);
Run(11);
Check(bus.State.Now == one && !bus.State.Mixing, "late recovery");
bus.Load(two);
Array.Fill(line, .2f);
bus.Narrate(new(1, 2, "Mara", line));
bus.Apply(initial with { Narrator = false });
Check(!bus.State.HasBreak && line.All(x => x == 0), "narrator off");
bus.Apply(solo);
Check(bus.State.Next == null, "discard deselected queue");
bus.Load(two);
bus.Skip(); Run(3);
Check(bus.State.Now == two && !bus.State.Mixing, "skip without speech");
bus.Clear();
Run(1);
Check(audio.All(x => x == 0), "stop");
var temp = Directory.CreateTempSubdirectory("Nightwave-Checks-");
try
{
    Paths.Data = temp.FullName;
    solo.Save();
    var read = Settings.Load();
    Check(read.Male && !read.Narrator && read.Genres.SequenceEqual(solo.Genres), "settings persisted");
}
finally
{
    if (File.Exists(Paths.SettingsFile)) File.Delete(Paths.SettingsFile);
    temp.Delete(false);
}
