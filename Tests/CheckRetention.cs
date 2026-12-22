using Nightwave;
using NAudio.Wave;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

internal static class CheckRetention
{
    internal static async Task Run(string temp, Action<bool,string> check)
    {
        var songs = Directory.CreateDirectory(Path.Combine(temp,"Example recordings"));
        var voices = Path.Combine(songs.FullName,"Announcements");
        var oldSongs = Paths.Songs;
        var oldData = Paths.Data;
        try
        {
            Paths.Songs = Paths.Data = songs.FullName;
            File.WriteAllText(Paths.SettingsFile,"""{"KeepMusic":true,"KeepNarrator":true,"Volume":51}""");
            var all = Settings.Load();
            check(all is { MusicFiles: Retention.All, NarratorFiles: Retention.All, Volume: 51 },
                "legacy keep switches migrate to All");
            var station = new Radio(all);
            station.OpenArchive();
            var unrelated = Path.Combine(songs.FullName,"20181222-010203-123 - My file - 23.wav");
            File.WriteAllText(unrelated,"Unrelated");
            File.WriteAllText(Path.Combine(songs.FullName,"download.mp3"),"Saved by listener");
            File.WriteAllText(Path.Combine(songs.FullName,"my.wav"),"Private");
            using var audio = new MemoryStream();
            using (var writer = new WaveFileWriter(audio,new WaveFormat(48000,24,2)))
                writer.WriteSamples(new float[96000],0,96000);
            byte[] wave = audio.ToArray();
            Guid oldest = Guid.Empty;
            for (int i=0; i<13; i++)
            {
                var tune = new Tune("Test " + i,"Trance",140,"","Warm pads",i+1);
                var song = new Song(tune,new float[96000],"");
                if (i == 0) oldest = song.Download.Id;
                station.SaveMusic(song,wave);
                station.SaveVoice(tune,new float[480],"Mara");
                await Task.Delay(3);
            }
            check(station.Playlist().Length == 13 && station.Playlist().All(r=>r.Status=="Ready") &&
                Directory.GetFiles(voices,"*.wav").Length==13, "All exposes every retained song and keeps each announcement");
            var flag = Path.Combine(Paths.Data,"last-ten.once");
            File.WriteAllText(flag,Paths.Songs);
            Settings.ApplyPendingRetention();
            var ten = Settings.Load();
            check(!File.Exists(flag) && ten is {MusicFiles: Retention.Last10, NarratorFiles: Retention.Last10, Volume:51},
                "one-time upgrade changes just the two retention limits");
            var safe = new Radio(new Settings());
            safe.OpenArchive();
            check(safe.Playlist().Length == 0 && Directory.GetFiles(voices,"*.wav").Length==13,
                "unconfigured previews leave previous recordings untouched and private");
            safe.Update(ten);
            check(safe.Playlist().Length == 10 && Directory.GetFiles(voices,"*.wav").Length==10,
                "enabling Last 10 from None discovers existing Nightwave recordings");
            station.SaveMusic(new Song(new Tune("Test 13","Trance",140,"","Warm pads",14),new float[96000],""),wave);
            station.SaveVoice(new Tune("Test 13","Trance",140,"","Warm pads",14),new float[480],"Miles");
            var next = new Radio(ten);
            next.OpenArchive();
            var rows = next.Playlist();
            check(rows.Length==10 && rows[0].Title=="Test 13" && rows[^1].Title=="Test 4" &&
                rows.All(r=>r.Prompt=="Warm pads" && r.Bpm==140) &&
                Directory.GetFiles(voices,"*.wav").Length==10 && Directory.GetFiles(Paths.Songs,"*.wav").Length==12 &&
                await next.Download(oldest,default)==null, "restart prunes both archives to their newest ten, keeping prompts");
            var retired = rows[^1].Id!.Value;
            string invite = PhoneServer.NewInvite();
            ten = ten with {PhoneEnabled=true,GuestKey=invite};
            next.Update(ten);
            var server = new PhoneServer(next, () => Task.FromResult(false), _ => Task.FromResult(409));
            await using var guest = await server.StartWeb(0,invite);
            await using var owner = await server.StartWeb(0,null);
            using var client = new HttpClient();
            var guestUrl = guest.Urls.Single() + "/listen/" + invite;
            var ownerUrl = owner.Urls.Single();
            var guestList = await client.GetFromJsonAsync<JsonNode>(guestUrl+"/state?playlist=1");
            var privateList = await client.GetFromJsonAsync<JsonNode>(ownerUrl+"/state?playlist=1");
            check(guestList!["playlist"]!.AsArray().Count == 10 &&
                JsonNode.DeepEquals(guestList["playlist"],privateList!["playlist"]) &&
                !guestList.ToJsonString().Contains("Example recordings"), "both players see the same ten retained songs without local paths");
            if (PhoneServer.FindEncoder(Paths.Models.Ffmpeg) != null)
            {
                var old = await client.GetByteArrayAsync(guestUrl+"/download/"+retired);
                check(old.Length > 39000 && !next.Running, "guest downloads a retained song after restart without playing it");
            }
            var last = new Song(new Tune("Fresh","Jazz",120,"","piano",23),new float[96000],"");
            next.SaveMusic(last,wave);
            next.Bus.Load(last);
            next.SaveVoice(last.Track,new float[480],"Miles");
            check(next.Playlist().Length == 10 && next.Playlist().Count(r=>r.Id == last.Download.Id)==1 &&
                await next.Download(retired,default)==null && Directory.GetFiles(voices,"*.wav").Length==10,
                "one new recording rotates the correct file out of each ten-slot archive");
            check((int)(await client.GetAsync(guestUrl+"/download/"+retired)).StatusCode == 404 &&
                (int)(await client.GetAsync(ownerUrl+"/download/"+retired)).StatusCode == 404,
                "both players reject a retired song URL immediately");
            next.Update(ten with { NarratorFiles=Retention.None });
            check(Directory.GetFiles(voices,"*.wav").Length==0 && next.Playlist().Length==10,
                "narration cleanup leaves songs available");
            next.Update(ten with { MusicFiles=Retention.None, NarratorFiles=Retention.None });
            next.SaveMusic(last,wave);
            check(next.Playlist() is [{Status:"Off"}] && Directory.GetFiles(songs.FullName,"*.wav").Length==2 &&
                File.ReadAllText(unrelated)=="Unrelated" && File.Exists(Path.Combine(songs.FullName,"download.mp3")),
                "None removes only recognized Nightwave recordings and disables the playing track download");
        }
        finally
        {
            Paths.Songs = oldSongs;
            Paths.Data = oldData;
            if (Directory.Exists(voices))
            {
                foreach (var file in Directory.GetFiles(voices)) File.Delete(file);
                Directory.Delete(voices);
            }
            foreach (var file in songs.GetFiles()) file.Delete();
            songs.Delete(false);
        }
    }
}
