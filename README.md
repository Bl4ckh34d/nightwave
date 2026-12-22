# Nightwave

Nightwave is a private radio station for Windows. Your PC writes and plays new music, with English commentary from Mara or Miles. Listen at your desk or tune in from a phone over Tailscale.

**Songs and announcements stay in memory during playback.** Nightwave prepares up to two tracks ahead and releases audio after use. Pausing holds your place. Stopping the station or closing the player clears the queue. The next session starts with a newly generated track. Older recordings from previous versions are left untouched.

![Nightwave desktop player](docs/player.png)

[Download Nightwave for Windows x64](https://github.com/Bl4ckh34d/nightwave/releases/latest/download/Nightwave.exe)

## First start

1. Run `Nightwave.exe`. If you cloned the repository, double-click **Start Nightwave.cmd** to download the release matching the checkout, verify its SHA-256 digest against GitHub and start the player. You can open the downloaded EXE directly after that.
2. Choose a model folder in **Nightwave setup**. Check available storage and VRAM, then click **Install missing tools**. Allow about 43 GB of free space for a fresh setup. The estimate varies with the GPU and installed tools. Keep the PC online during installation. Cancel and retry in the same folder to reuse completed files and resume supported downloads.
3. Press **Play**. Give the station time to generate the first song. Open the wrench to choose genres, song length, singing and a host. To check existing installations, use **Local models → Run setup**. Select **Use local files** to configure your own engines.

Automatic setup targets Windows x64 with a [supported NVIDIA GPU and working driver](https://github.com/ACE-Music/ACE-Music-V1-Flash/blob/v0.1.2/docs/INSTALL.md). The player includes its .NET runtime. Setup checks for Microsoft Visual C++ and Edge WebView2, installs missing runtimes and prepares Python, PyTorch, CUDA libraries and FFmpeg. Windows may ask for permission. Your GPU driver stays unchanged.

## Music and voices

![Genre pool, song length and host controls](docs/settings.png)

- **Random genre pool** has 2,240 choices including the [MusicBrainz genre list](https://musicbrainz.org/genres). Search for `dnb`, `jazz` or a different style. **Selected only** shows your rotation. **Original eight** restores Techno, Electro, Post-rock, Space Ambient, Trance, Goa Trance, Drum & Bass and Dubstep.
- **Mixed** is the default. Each unprompted track has an even chance of singing. The local language model can write original verses and choruses and suggest a language, voice and delivery. [ACE Music](https://github.com/ACE-Music/ACE-Music-V1-Flash/blob/v0.1.2/docs/PROMPTING.md) renders the performance. **Instrumental only** takes priority over requests for singing.
- **Random 2:00–10:00** chooses a whole number of bars in that range. Fixed lengths round to a bar boundary at the planned tempo and meter. The generated performance can drift from the plan.
- **Enable narrator** and **Explicit banter** control the hosts separately from song vocals. Mara and Miles answer in English and can talk about the genre, instruments and change of pace. They use production notes. The music director sees up to five recent ideas to help vary the songs.

### Talk to the studio

Enter an optional **Name** and a message on either player. Press **Enter** or **Send**. Try “Mara, chocolate or vanilla? Tell me why.” or “Bitte Bossa Nova mit rauer Frauenstimme auf Französisch über den letzten Zug nach Paris.”

A song request can use a genre outside your rotation for the **next new generation**. It leaves your checkboxes alone. Songs already rendering or ready to play stay in order. Greetings and questions wait for a host when narration is off. Sending a message keeps an idle station asleep.

The local inbox holds up to eight pending messages, each with up to 240 characters and an optional 32-character name. **Listeners can see the original message and name below the player when the reply goes on air.** The phone follows its buffered audio.

### Music visuals

Press **V** or click the spectrum on the desktop. Double-click the visual or press **F11** for full screen. **Esc** returns to the window. On your phone, tap the expand button on the visual.

Pick one of 24 presets under **Settings → Visuals**. Switch **Shuffle** off to keep it, or switch it on and use **− / +** to change the interval to 15, 30, 60, 120 or 300 seconds. The default is 30 seconds. The PC and phone render the effects locally from the sound they play.

![The 24 Nightwave effects reacting to music](docs/visuals.jpg)

## Listen on Android

1. Connect the PC and phone to the same Tailscale network. Open the wrench on the PC, choose **Phone → Enable phone player** and save. Test the [local player](http://127.0.0.1:17864/) on the PC. Nightwave listens only on loopback.
2. Check `tailscale serve status` first. If HTTPS port 8443 is free, set up [Tailscale Serve](https://tailscale.com/docs/reference/tailscale-cli/serve) on the PC.

   ```powershell
   tailscale serve --bg --https=8443 http://127.0.0.1:17864
   ```

3. Keep the PC awake and Nightwave open. Copy the link from **Settings → Phone**, open it on your phone and tap **Play**. Bookmark the page or add it to your home screen. Reload the page after updating the PC player.

The phone hears the same mix through a six-second buffer. Up to four listeners can connect at 192 kbps stereo MP3 per stream. The timer runs locally between station updates every two seconds. The spectrum and visuals use the existing audio stream.

Anyone who can reach that private address can listen, send messages, skip tracks and change shared station settings. There is no extra login. Volume and pause are local to each listener. Starting from the phone can leave the PC speakers quiet. Close desktop settings before editing from the phone. To disconnect, clear **Enable phone player**. To remove the route above, run `tailscale serve --https=8443 off`.

## Playback and shortcuts

| Key | Action |
| --- | --- |
| Space | Play or pause |
| Home | Restart the current song |
| N | Crossfade to the next song when ready |
| V | Open or close the desktop visualizer |
| M | Mute or restore the PC volume |
| Ctrl+D | Switch between compact and full size, also available by double-clicking the title bar |
| Enter in Name | Move to the message field |
| Enter or Esc in the message field | Send or return to playback shortcuts |
| Ctrl+, | Open settings |

The position bar seeks within the current track for everyone. **Next** is available on both players. There is no playback history. **Stop** ends all streams and cancels production. Closing the player saves its volume and size.

- **1 ready** means the next track is waiting. **2 ready** means production is idle until a slot opens. When everyone pauses, work already in progress may finish. Production resumes as listeners return and slots open.
- The mixer lowers the music during announcements. Late speech gives way to a music-only crossfade. If a track is late, a section of the current song loops with a short crossfade.
- If the text model is unavailable, the station uses local prompts and scripted intros. If speech fails, the music continues. New songs require ACE.

## Local engines and storage

| Component | Setup configuration |
| --- | --- |
| Music | [ACE Music V1 Flash](https://github.com/ACE-Music/ACE-Music-V1-Flash) v0.1.2 with its own environment and GPU-specific weights. Nightwave starts the service or reuses it on `127.0.0.1:23765`. |
| Text | [llama.cpp](https://github.com/ggml-org/llama.cpp) b11680 with the `llama.exe serve` command and [Gemma 4 E4B Instruct Q4_K_M](https://huggingface.co/unsloth/gemma-4-E4B-it-GGUF). |
| Speech | [VoxCPM2](https://huggingface.co/openbmb/VoxCPM2), VoxCPM 2.0.3, Python 3.12 and PyTorch 2.10 CPU. The two synthetic voice profiles are embedded in the player. |
| Streaming | [FFmpeg](https://ffmpeg.org/download.html) with `libmp3lame`. Setup reuses an installation on PATH or downloads the Windows tools. |

Text and speech workers run on the CPU so the music engine can use the GPU. Model generation runs locally. The installer checks the size and SHA-256 of its direct downloads. ACE and the Python package managers handle their own dependencies. Keep the engine folder in place after setup.

Settings, engine paths, pending messages (`inbox.json`) and a bounded log live under `%LOCALAPPDATA%\Nightwave`. Open **Local models → Open local settings and logs** for diagnostics. Nightwave requests cleanup of its own temporary ACE sessions. If the service is interrupted, a session can remain in ACE. The shared ACE service may keep running after the player closes.

## Build and test

On Windows x64, install the .NET 8 SDK and run `./build.ps1` from the checkout. It runs the offline checks, publishes the self-contained player, copies `Nightwave.exe` to the project root and prints its SHA-256. The first build restores NuGet packages.

```powershell
dotnet run --project Tests/Checks.csproj -c Release
python -B Tests/voice_levels.py
python -B Tests/phone_spectrum.py
```

The optional audio test needs NumPy. The browser test uses FFmpeg, Python Playwright and Chromium with a synthetic MP3. The following optional checks use installed engines. The last two generate real music.

```powershell
dotnet run --project Tests/Checks.csproj -- --setup-check
dotnet run --project Tests/Checks.csproj -- --listener Mara "Play liquid DnB about a comet" Alex
dotnet run --project Tests/Checks.csproj -- --compare-hosts "C:\Models\candidate.gguf"
dotnet run --project Tests/Checks.csproj -- --vocal-check
dotnet run --project Tests/Checks.csproj -- --broadcast Miles
```

See [third-party notices](THIRD-PARTY-NOTICES.txt) for the bundled runtime and libraries. External programs and model weights are subject to their respective terms.
