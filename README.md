# Nightwave

Nightwave is a private radio station for Windows. Your PC uses [ACE Music](https://acemusic.ai) v1 Flash to generate music, with English commentary from Mara or Miles. Listen at your desk or tune in from a phone over Tailscale.

Nightwave prepares up to two songs ahead. Pausing holds your place. A fresh installation keeps the **last 100 songs and last 10 announcements** as MP3s. Adjust each limit under **Settings → Station**. The music limit controls downloads for everyone, including guests.

![Nightwave desktop player](docs/player.png)

[Download Nightwave for Windows x64](https://github.com/Bl4ckh34d/nightwave/releases/latest/download/Nightwave.exe)

## First start

1. Run `Nightwave.exe`. If you cloned the repository, double-click **Start Nightwave.cmd** to download the release matching the checkout, verify its SHA-256 digest against GitHub and start the player. You can open the downloaded EXE directly after that.
2. Choose a model folder in **Nightwave setup**. Check available storage and VRAM, then click **Install missing tools**. Allow about 43 GB of free space for a fresh setup. The estimate varies with the GPU and installed tools. Keep the PC online during installation. Cancel and retry in the same folder to reuse completed files and resume supported downloads.
3. Press **Play**. Give the station time to generate the first song. Open the wrench to choose genres, song length, singing and a host. To check existing installations, use **Local models → Run setup**. Select **Use local files** to configure your own engines.

Automatic setup targets Windows x64 with a [supported NVIDIA GPU and working driver](https://github.com/ACE-Music/ACE-Music-V1-Flash/blob/v0.4.1/docs/INSTALL.md). The player includes its .NET runtime. Setup checks for Microsoft Visual C++ and Edge WebView2, installs missing runtimes and prepares Python, PyTorch, CUDA libraries and FFmpeg. Windows may ask for permission. Your GPU driver stays unchanged.

## Music and voices

![Genre pool, song length and host controls](docs/settings.png)

- **Random genre pool** has 2,240 choices including the [MusicBrainz genre list](https://musicbrainz.org/genres). Search for `dnb`, `jazz` or a different style. Hover over or tap the genre count in the Windows, private web or guest player to see the active rotation. This list is read-only. **Selected only** in Settings shows your rotation. **Original eight** restores Techno, Electro, Post-rock, Space Ambient, Trance, Goa Trance, Drum & Bass and Dubstep.
- **Mixed** is the default. Each unprompted track has an even chance of singing. The local language model can write original verses and choruses and suggest a language, voice and delivery. [ACE Music](https://github.com/ACE-Music/ACE-Music-V1-Flash/blob/v0.4.1/docs/PROMPTING.md) renders the performance. **Instrumental only** takes priority over requests for singing.
- Choose **Random** under **Track length** to set a minimum and maximum from **1:00 to 10:00** in 15-second steps. The range starts at **2:00–10:00**. Nightwave picks a whole number of bars within your range for each new track. Switching to a fixed length keeps your range for later. Songs already rendering or queued keep their original length. The generated performance can drift from the planned beat.
- **Enable narrator** and **Explicit banter** control the hosts separately from song vocals. Mara and Miles answer in English and can talk about the genre, instruments and change of pace. They use production notes. The music director sees up to five recent ideas to help vary the songs.

Nightwave checks new music for a repeating 40 ms pattern in the treble reported in [ACE Music issue 111](https://github.com/ACE-Music/ACE-Music-V1-Flash/issues/111). When the pattern persists across independent sections, the player applies a small correction to that frequency band. Both songs and announcements get dynamic de-essing and smooth peak control before playback and MP3 export. The player leaves existing recordings alone. Some roughness can remain in the generated voice.

### Side panels

**Studio chat** and **Playlist** open each time you launch the player or load the web page. Use the player buttons to reopen a closed panel. Drag the title bar of any of the three windows toward the top, bottom, left or right edge of another. A mint outline marks the target. Release to snap. Try stacking the playlist under chat and moving the pair beside the player.

Drag the player to move the whole group. Pull a side panel away to detach it. A panel attached to that panel travels with it. **Shift-drag** moves just the window you grab and disables snapping for that drag. Use an outer edge or a striped corner to resize a side panel.

- **Windows**. Double-click a side panel's title bar or click its mint button to detach it or return it to its original side. Double-click the player title to switch sizes. The app remembers panel sizes and connections on exit. A floating chat window has its own input with the same name and draft.
- **Desktop browser**. Snapping works inside the player page. Double-click a title bar to reset the layout. The layout also resets when you open or close a panel or resize the browser. Double-click a resize handle to reset a panel's size. The mint button still opens a separate browser window. Use it again to dock the panel. Allow pop-ups if prompted and keep the original tab open for audio.
- **Phone**. Scroll below the player for chat and the playlist. Tap either player button to expand that panel into a full-height drawer. Closing the drawer preserves your draft.

![Studio chat and the playlist docked beside the player](docs/panels.png)

### Playlist and downloads

![Song downloads](docs/playlist.png)

Open **Playlist** with the list icon beside the download arrow. **Now playing** follows the song you hear, including the phone buffer. **Up next** shows the production queue. **Recently played** and **Saved songs** show retained tracks. Tap, hover over or focus the info button beside a web playlist title to read its music prompt. Older recordings without a prompt omit the button.

Use **Download current song** or the arrow beside a retained track. You get the complete song and any sung vocals in a 48 kHz stereo MP3 at 320 kbps. The host and crossfade stay out of the download. Nightwave encodes each new song once in the background. Both players download that same MP3. Allow about 2.4 MB per minute of music.

### Save recordings on this PC

Set **Music** and **Narrator** independently on the PC or in the private web player. Music goes to `Songs` beside the EXE. Voice breaks go to `Songs/Announcements` as 48 kHz mono MP3s at 128 kbps. Use **Open folder** to see them.

| Setting | Files kept on the PC | Song downloads when applied to Music |
| --- | --- | --- |
| All | Every Nightwave recording of that type | All retained songs, including earlier sessions |
| Last 100 (Music) | The newest 100 songs | Up to 100 total, including completed songs waiting to play |
| Last 10 (Narrator) | The newest ten announcements | Voice recordings stay private |
| None | No new recordings of that type | Off, including previous links |

**Lowering a limit permanently deletes older Nightwave recordings of that type when you save.** Selecting None removes managed recordings of that type. Your separate downloads stay in place. Keep personal files outside the recording folders. Check your music limit before sharing the guest link.

On upgrade, the previous **Last 10** music setting becomes **Last 100**. All and None stay as selected. Older enabled checkboxes map to All and disabled checkboxes map to None. Nightwave applies the selected limits and converts retained Nightwave WAVs to MP3 in the background. It verifies each replacement before removing the original. If conversion fails, the WAV stays in place. Unfinished conversions resume the next time you open Nightwave.

**Close** saves the playback position, crossfade, current song, up to two prepared songs and their recorded breaks in a one-use local `resume.nw` file. Playback resumes on the PC if its speakers were playing. Otherwise press Play to continue. Closing needs enough free space for the queued PCM audio, up to about 1 GB. The player consumes the file at startup even with retention set to None. An unfinished render needs to restart. **Stop** deliberately clears the live queue.

**After rapid skips** the producer can fill one empty slot with a retained MP3 from the selected genres and give it a fresh introduction. A pending studio request always takes priority. A two-hour exclusion window follows playback across restarts. Instrumental mode excludes older recordings whose vocal status is unknown. With music retention set to None, the producer always generates fresh tracks.

Retained songs remain downloadable across restarts. The web player can show the original music prompt stored with a song. A saved announcement can include a listener's name or request. If an export would leave less than 1 GB free, or the folder is unwritable, the PC shows a save error and playback continues.

### Talk to the studio

Enter an optional **Name** and a message on either player. Press **Enter** or **Send**. Leave the name blank for **Listener1**, **Listener2** and so on. The station reserves names across active players without accounts. The desktop and private Tailscale players can share the same chosen nickname. Each device keeps its own reservation. A name collision with a guest adds a number, even with different capitalization. Mara and Miles are reserved. A disconnected browser's reservation expires after two minutes without a check-in. Everyone with station access can read the chat.

The web player remembers your chosen name locally. The desktop and **everyone using the private player** share a single station-owner profile, regardless of device or nickname. Mara and Miles each remember their own relationship with the boss. Even when they hold a grudge, they honor the owner's radio requests. Host names and @ tags are excluded from spoken listener names. The two pending request slots are shared across owner devices. Restrict private player access to people you trust as station owners.

The **Funnel link always treats you as a guest**. Changing names or claiming to be the boss in chat cannot grant the owner role. An HTTP-only cookie lets Mara recognize a returning guest browser after a rename. Clearing site data or using another browser creates a new guest identity. Gemma chooses a natural spoken pronunciation for handles. The original spelling stays in chat.

- **Joining and leaving.** The DJ can greet several named listeners together or comment on departures, mid-song or in a transition. A working audio stream counts as listening. A brief reconnect gets an 18-second grace period. A host can skip the greeting, and a listener who drops out before recording is removed from the welcome.
- **Mara’s memory.** Mara keeps up to three brief memories and a rapport score for each of up to 256 listeners. Repeated personal attacks can make her decline a song request until an apology. Jokes, swearing and criticism of the music are allowed. This has no effect on credits or access to the stream.

- **Read along.** Each spoken line appears once as a new chat post when the host comes on air, including after **Next**. Replies quote the listener when the original message is still available. The phone follows the buffered stream. Only listener posts go into future host discussions.
- **Chat with other listeners.** A plain mention of Mara or Miles stays in chat unless the post also contains a clear request. The host can react with emojis, type a reply or join in on air. Use `@Mara` or `@Miles` to put a message in the studio queue. For a follow-up to the same post, the DJ gets their earlier chat or voice answer as context, including prepared voice breaks. Mara and Miles see a rolling window of up to five listener messages from the last three minutes, with a 768-byte limit on the chat JSON. The window excludes host posts and clears on Stop or restart. Direct requests stay in the separate studio queue until handled. Ordinary chat stays out of music generation and leaves the request queue free.
- **React to a message.** Use the smile button to pick one or more emojis. Tap a reaction again to remove yours. Everyone sees the count and which host joined in. Your own reactions are highlighted on this device. The picker includes 🖕 and 💩.
- **Look for replies.** With the narrator enabled, a listener tuned in and both upcoming tracks ready, Mara or Miles can react and write back several times during a song. The host considers fresh posts after a short random delay. Emoji-only checks have a 15–30 second cooldown. Written replies have a 35–60 second cooldown. The host can pass, use several emojis, write a reply, or do both. Music production and spoken breaks take priority. Reactions and typing leave the messages available for a spoken reply.
- **Crowd favorites** get an occasional second look within the same recent conversation. If an older comment attracts more people than the newest one, two or more distinct listeners give it a 12–30% chance of becoming the host's focus. Multiple emojis from one person count once. Host reactions do not count. A new direct message keeps priority. The host can still reply to posts with no reactions.
- **Listen for a reply during a song.** Once one upcoming song is ready, the host can answer a queued question or pick up the room conversation over lowered music. After the first 22 seconds, the host can speak for up to two sentences and 12 seconds. Spoken interruptions are spaced at least 75 seconds apart on the song clock and leave room for the transition. Attempts are spaced 35–55 seconds apart. If the answer airs, its message leaves the queue. If it runs long or the opportunity passes, the question stays queued for a later break. Song wishes and combined requests stay in the music queue.
- **Address the host.** Tap **@** to add the current host's name, or type “@Mara, chocolate or vanilla? Tell me why.” Clear requests such as “Play liquid DnB” also go directly to the studio. Use **@** for an unusual theme, a message in another language or a question you want answered individually. For example, “@Miles Bitte Bossa Nova mit rauer Frauenstimme auf Französisch über den letzten Zug nach Paris.”
- **Suggest a mood.** Try “@Mara, whisper a secret about the night shift” or “@Miles, tell me about your morning in your driest voice.” Try **sassy** for a cheeky comeback or **flirty** for a playful delivery. The local language model picks a delivery for each spoken break, including mid-song replies. VoxCPM2 keeps the host's voice and speaks English. The effect varies by line. You see only the spoken words in the transcript. A mood request leaves song vocals and future breaks alone.
- **To studio** marks a message sent to the host. The queue counts messages, including comments and questions. Only music requests influence the next song. Mentioning Mara or Miles by name or explaining “you have to write @Mara” stays in ordinary chat. Use **@Mara**, **@Miles**, **@DJ**, **@studio**, **/dj** or **/request** to address the studio. The current host handles them.

A song request can use a genre outside your rotation for the **next new generation**. It leaves your checkboxes alone. Songs already rendering or ready to play stay in order. Greetings and questions wait for a host when narration is off. Sending a message keeps an idle station asleep.

The current listener message is pinned in mint below the player. Scroll it to read more than five lines. The separate queue below it shows names and requests already assigned to upcoming songs, followed by pending requests in arrival order.

Nightwave saves the last 50 posts with their reactions, replies and announcements. Everyone with station access can read this history after Stop or restart. To clear it, right-click the **Studio chat** title bar on Windows and choose **Clear chat history**. This also clears Mara’s private notebook. The separate inbox keeps up to eight pending requests, at most two per listener, with up to 240 characters and an optional 32-character name. Restarting does not resubmit old chat to the host. The PC stores the timeline in `%LOCALAPPDATA%\Nightwave\chat.json`, pending messages in `inbox.json`, Mara’s notes in `mara-memory.json` and temporary replay exclusions in `recent-plays.json`. Keep these files private.

All listeners, including guests, can read queued messages and names. The current message follows the phone's audio buffer.

### Music visuals

Press **V** or click the spectrum on the desktop. Double-click the visual or press **F11** for full screen. **Esc** returns to the window. On your phone, tap the expand button on the visual.

Choose from **48 presets** under **Settings → Visuals**. Turn **Shuffle** off to keep one scene. With Shuffle enabled, use **− / +** for 15, 30, 60, 120 or 300 seconds, or enable **Change on new song**. Song mode gives each incoming track one preset from a shuffled set. The phone follows its buffered copy, so it switches when the track reaches that listener. Pausing and seeking keep the same effect.

All 48 scenes run locally in WebGL 2. Kick drums, midrange hits and treble attacks move different parts of each scene. A rolling two-second spectrum drives effects such as the ridges in Vector Peaks and the glowing sea pens in Bioluminescence. Light trails and bloom follow the motion. Full screen renders at physical pixel size up to 4096 × 2160 pixels of total area on desktop or 1440 × 3200 on touch devices. At high resolutions the renderer skips busy frames to keep details sharp. Browsers without WebGL 2 use 24 Canvas effects.

The phone analyzes the sound as you hear it. Animation can continue with the playback clock if the browser blocks audio analysis. The reduced motion preference still suppresses incidental interface animation.

![Nightwave presets from Solar Bloom to Oscilloscope](docs/visuals.jpg)

![Nightwave presets from Quicksilver to Lotus Engine](docs/shaders.jpg)

## Listen on Android

1. Connect the PC and phone to the same Tailscale network. Open the wrench on the PC, choose **Phone → Enable phone player** and save. Test the [local player](http://127.0.0.1:17864/) on the PC. Nightwave listens only on loopback.
2. Check `tailscale serve status` first. If HTTPS port 8443 is free, set up [Tailscale Serve](https://tailscale.com/docs/reference/tailscale-cli/serve) on the PC.

   ```powershell
   tailscale serve --bg --https=8443 http://127.0.0.1:17864
   ```

3. Keep the PC awake and Nightwave open. Copy the link from **Settings → Phone**, open it on your phone and tap **Play**. Bookmark the page or add it to your home screen. Reload the page after updating the PC player.

The phone hears the same mix through a six-second buffer. Up to four listeners can connect at 192 kbps stereo MP3 per stream. The timer runs locally between station updates every two seconds. The spectrum and visuals use the existing audio stream.

Anyone who can reach that private address can listen, send messages, skip tracks and change shared station settings. There is no extra login. Volume and pause are local to each listener. Starting from the phone can leave the PC speakers quiet. Close desktop settings before editing from the phone. To disconnect, clear **Enable phone player**. To remove the route above, run `tailscale serve --https=8443 off`.

### Invite friends outside Tailscale

Use the separate guest port. Keep the player on **17864** private. Anyone with the full invitation URL can listen, read chat and queued requests, add reactions and send messages. **Guests can download every retained song covered by your Music setting, including earlier sessions, and view available music prompts.** Separate voice recordings stay private. Guest Play and Pause affect only that device. Guests can earn a shared Skip. On the PC and private web player, the owner can skip and shortlist their own pending music requests for free. Station pause and settings stay private.

1. Enable the phone player. Review `tailscale serve status` and make sure port 10000 is free. Set up [Tailscale Funnel](https://tailscale.com/docs/features/tailscale-funnel) for **17865**. Follow the one-time account approval if prompted.

   ```powershell
   tailscale funnel --bg --https=10000 http://127.0.0.1:17865
   ```

2. On the PC, reopen **Settings → Phone** and check **Allow guests via Tailscale Funnel**. Choose **Copy invite** beside **Funnel guest link**, save settings and share the entire link privately. A guest needs a browser. The bare hostname does not open the station.
3. **New link** followed by **Save settings** revokes the old invitation. Clear the guest checkbox and save to stop guest access. To remove this Funnel route, run `tailscale funnel --https=10000 off`.

Guests can chat even when the eight-slot studio queue is full. Each guest browser can send up to eight messages in five seconds, including at most one direct studio request. Aggregate request limits protect the station. Guests have four audio slots separate from the four private streams. Browser limits can be reset by clearing cookies. Keep the invite within your intended audience and rotate it if it spreads. Obvious attempts to change a host’s instructions stay visible in chat and are filtered from studio context. This filter can miss disguised instructions. While sharing, use **Pause station** on the private web player or Pause on the PC to hold the station for everyone. Audio already buffered may still play briefly. The private web player's regular Play and Pause buttons only affect that device.

### Guest chat and advertising

Mara checks guest posts for unsolicited advertising, even when Miles is on air or narration is off. Roasts, swearing, criticism, and sharing music, including your own tracks, are welcome. Existing chat rate limits still apply.

- Ordinary conversation skips review. A likely sales pitch goes to the local language model on CPU, one message at a time. It sees just that message. If the check is busy or offline, the player keeps the draft so you can try again.
- A kick requires an advertising verdict and a matching quote from the post. A confirmed ad stays out of chat and the studio queue. The sender loses all credits and progress toward the next credit. Nightwave stops their guest streams and closes their chat panels and pop-outs in that browser. Other listeners keep playing with their own balances and chat unchanged.
- **Press Play to rejoin immediately.** You can earn credits again from zero and reopen chat. No ban or wait applies. The station keeps the disconnect notice in memory to prevent automatic reconnection. Like any classifier, it can miss an ad or misinterpret a message.

### Free guest credits

Open the guest link and press **Play**. The thin amber meter below the controls fills as you listen. Tap it to see the rules.

- **Listening earns 1 credit per minute.** A posted message and a new emoji reaction can each earn 1 extra credit every three listening minutes. Only the first rewarded reaction on a particular post counts. The maximum balance is 90.
- **Shortlist costs 10 credits.** Send a clear song request such as “Play Goa”. When it can move up, the button appears beside your request under the player. Shortlisted requests go ahead of ordinary requests in the order they were promoted. A track already in production and the ready songs with their intros keep their places.
- **Skip costs 30 credits.** The button unlocks while listening when the next song is ready and the station can switch. This changes the song for everyone. All guests share a one-minute cooldown. If another listener gets there first, your balance stays intact.

The PC counts successful audio delivery. Opening more tabs in the same browser earns no extra listening time. An anonymous browser cookie reconnects you to your balance after a reload or station restart. Changing your name keeps it. Switching browsers or clearing cookies starts a separate balance. The station stores up to 512 balances and retires the least recently active unused one when full.

## Playback and shortcuts

| Key | Action |
| --- | --- |
| Space | Play or pause |
| Home | Restart the current song |
| N | Crossfade to the next song when ready |
| C | Show or hide studio chat |
| L | Show or hide the playlist |
| Ctrl+S | Download the current song |
| V | Open or close the desktop visualizer |
| M | Mute or restore the PC volume |
| Ctrl+D | Switch between compact and full size, also available by double-clicking the title bar |
| Enter in Name | Move to the message field |
| Enter or Esc in the message field | Send or return to playback shortcuts |
| Ctrl+, | Open settings |

The position bar seeks within the current track for everyone. **Next** is free on the PC and private web player. Guests unlock it with [listening credits](#free-guest-credits). **Stop** ends all streams and cancels production. Closing the player saves its volume, size and panel layout.

The listener count covers active web audio connections and one audible PC player. Private listeners and guests see the same total. Hover over the count on Windows or tap it on the private web player to see the current names. Only the private player can request the list. Guests see the count. Multiple devices count separately. Chat, playlists, downloads and inactive tabs without audio add no listeners.

If a stream drops, leave the player page open. The browser automatically tunes back in when the station returns. Pause cancels retries. Desktop Stop keeps automatic listeners waiting until the station starts again. If the browser blocks autoplay, tap Play once.

- **Rendering** shows progress on the first song. The title and tempo can appear while ACE is still producing the audio. Desktop Play restores the last nonzero player volume if muted. Phone playback leaves the PC volume alone.

- **1 ready** means the next track is waiting and a short mid-song reply is possible. **2 ready** means both advance slots are full and the host can also type and react. When everyone pauses, work already in progress may finish. Production resumes as listeners return and slots open.
- The mixer lowers the music during announcements. Late speech gives way to a music-only crossfade. If a track is late, a section of the current song loops with a short crossfade.
- If the text model is unavailable, the station uses local prompts and scripted intros. If speech fails, the music continues. New songs require ACE.

## Local engines and storage

| Component | Setup configuration |
| --- | --- |
| Music | [ACE Music V1 Flash](https://github.com/ACE-Music/ACE-Music-V1-Flash) v0.4.1 with its own environment and GPU-specific weights. Nightwave starts the service or reuses it on `127.0.0.1:23765`. If you manage an older CLI separately, [update ACE](https://github.com/ACE-Music/ACE-Music-V1-Flash/releases/tag/v0.4.1) to get its [recovery for stuck music generation](https://github.com/ACE-Music/ACE-Music-V1-Flash/issues/17). |
| Text | [llama.cpp](https://github.com/ggml-org/llama.cpp) b11680 with the `llama.exe serve` command and [Gemma 4 E4B Instruct Q4_K_M](https://huggingface.co/unsloth/gemma-4-E4B-it-GGUF). |
| Speech | [VoxCPM2](https://huggingface.co/openbmb/VoxCPM2), VoxCPM 2.0.3, Python 3.12 and PyTorch 2.10 CPU. The two synthetic voice profiles are embedded in the player. |
| Streaming | [FFmpeg](https://ffmpeg.org/download.html) with `libmp3lame`. Setup reuses an installation on PATH or downloads the Windows tools. |

Nightwave uses CUDA for Gemma when the configured llama.cpp includes `ggml-cuda.dll` and NVIDIA reports enough free memory. It fits as many layers as possible while leaving headroom. The text worker exits before ACE starts rendering. Voice synthesis runs on the CPU alongside the music. If GPU loading fails, Nightwave retries on the CPU. The automatic installer supplies a CPU build of llama.cpp. To enable acceleration on a fresh installation, select the CUDA build's `llama.exe` with its runtime libraries under **Settings → Local models**.

Model generation runs locally. The installer checks the size and SHA-256 of its direct downloads. ACE and the Python package managers handle their own dependencies. Keep the engine folder in place after setup.

Settings, the guest link key, engine paths, chat history (`chat.json`), pending messages (`inbox.json`), guest credit balances (`credits.json`) and a bounded log live under `%LOCALAPPDATA%\Nightwave`. Open **Local models → Open local settings and logs** for diagnostics. Nightwave requests cleanup of its own temporary ACE sessions. If the service is interrupted, a session can remain in ACE. The shared ACE service may keep running after the player closes.

## Build and test

On Windows x64, install the .NET 8 SDK and run `./build.ps1` from the checkout. It runs the offline checks, publishes the self-contained player, copies `Nightwave.exe` to the project root and prints its SHA-256. The first build restores NuGet packages.

```powershell
dotnet run --project Tests/Checks.csproj -c Release
python -B Tests/voice_levels.py
python -B Tests/visuals.py
python -B Tests/visuals.py --fallback
python -B Tests/phone_spectrum.py
python -B Tests/playlist.py
```

The optional audio test needs NumPy. The browser tests use FFmpeg, Python Playwright and Chromium. The playlist test also uses FFprobe. It runs two temporary loopback players with synthetic audio, checks chat, pop-outs, resizing, reconnects and MP3 downloads. The following optional checks use installed engines. The text check compares CPU and CUDA with the same short prompt and requires a CUDA build. The last three checks generate real music.

```powershell
dotnet run --project Tests/Checks.csproj -- --setup-check
dotnet run --project Tests/Checks.csproj -- --text-check
dotnet run --project Tests/Checks.csproj -- --room-check
dotnet run --project Tests/Checks.csproj -- --emotion-check
dotnet run --project Tests/Checks.csproj -- --ads-check
dotnet run --project Tests/Checks.csproj -- --typing-check
dotnet run --project Tests/Checks.csproj -- --comment-check
dotnet run --project Tests/Checks.csproj -- --direct-comment-check
dotnet run --project Tests/Checks.csproj -- --listener Mara "Play liquid DnB about a comet" Alex
dotnet run --project Tests/Checks.csproj -- --compare-hosts "C:\Models\candidate.gguf"
dotnet run --project Tests/Checks.csproj -- --short-check
dotnet run --project Tests/Checks.csproj -- --vocal-check
dotnet run --project Tests/Checks.csproj -- --broadcast Miles
```

See [third-party notices](THIRD-PARTY-NOTICES.txt) for the bundled runtime and libraries. External programs and model weights are subject to their respective terms. The [ACE Music v1 Flash Community License Agreement](https://huggingface.co/ACE-Music/ACE-Music-V1-Flash/blob/main/LICENSE) covers the music model weights.
