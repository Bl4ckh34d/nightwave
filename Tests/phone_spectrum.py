"""Headless browser check. No live station, model files or audio device needed."""
from pathlib import Path
import subprocess
import os

from playwright.sync_api import sync_playwright


# Two pitched sections followed by silence, with the station's MP3 format.
MP3 = subprocess.check_output([
    "ffmpeg", "-nostdin", "-v", "error", "-f", "lavfi", "-i",
    r"aevalsrc=if(lt(t\,2)\,0.28*sin(2*PI*94*t)\,if(lt(t\,4)\,0.28*sin(2*PI*6000*t)\,0)):s=48000:d=7",
    "-ac", "2", "-c:a", "libmp3lame", "-b:a", "192k", "-write_xing", "0", "-f", "mp3", "pipe:1"
])
HTML = Path(__file__).resolve().parents[1] / "Source" / "Phone.html"
URL = "http://127.0.0.1:17864/"

# Inspect the visible cells, independently of how the player computes the FFT.
SAMPLE = """() => {
    const c = document.querySelector('#spectrum'), ctx = c.getContext('2d');
    const pixels = ctx.getImageData(0,0,c.width,c.height).data;
    const has = (x,y,r,g,b) => {
        const i = (x*5+1 + y*c.width)*4;
        return pixels[i] === r && pixels[i+1] === g && pixels[i+2] === b;
    };
    return Array.from({length:31}, (_,x) => ({
        lit: has(x,30,59,163,127),
        off: has(x,30,23,55,45),
        mint: has(x,18,131,255,194),
        peak: Array.from({length:11}, (_,y) => has(x,y*3,255,203,108)).some(Boolean)
    }));
}"""


def check(browser, mode):
    large = mode == "fullscreen"
    page = browser.new_page(viewport={"width": 1920, "height": 800} if large else {"width": 360, "height": 740},
                            is_mobile=not large, has_touch=not large, device_scale_factor=2 if large else 1)
    errors, tunes, polls = [], [], []
    page.on("pageerror", lambda e: errors.append(str(e)))

    def route(req):
        url = req.request.url
        if url == URL:
            req.fulfill(path=HTML, content_type="text/html; charset=utf-8")
        elif url == URL + "Visuals.js":
            req.fulfill(body=HTML.with_name("Shaders.js").read_bytes() + b"\n" + HTML.with_name("Visuals.js").read_bytes(),
                        content_type="text/javascript")
        elif url.split("?")[0] == URL + "state":
            polls.append(url)
            req.fulfill(json={"title": "Spectrum check", "genre": "Techno", "bpm": 128,
                              "seconds": 30, "length": 120, "host": "Mara", "status": "Ready",
                              "visual": 0, "visualSeconds": 30,
                              "studioPost": {"name": "Alex", "text": "Dark chocolate or vanilla?"}})
        elif url.startswith(URL + "live.mp3?"):
            tunes.append(url)
            req.fulfill(body=MP3, content_type="audio/mpeg", headers={"Accept-Ranges": "none"})
        else:
            req.abort()

    page.route("**/*", route)
    if mode == "unavailable":
        page.add_init_script("window.AudioContext = window.webkitAudioContext = undefined")
    if mode == "no-analyser":
        page.add_init_script("""(() => {
            const Context = window.AudioContext || window.webkitAudioContext;
            if (Context) Context.prototype.createAnalyser = () => { throw new Error("blocked"); };
        })()""")
    if mode == "fallback":
        page.add_init_script("HTMLMediaElement.prototype.captureStream = undefined")
    page.goto(URL)
    assert page.locator("#spectrum").count() == 1, "missing spectrum"
    assert not page.locator("#previous").count() and not page.locator("#post").is_visible()
    if mode == "fullscreen":
        page.locator("#expand").click()
        page.wait_for_function("scene.gpu?.gl.drawingBufferWidth === 3840 && scene.gpu.gl.drawingBufferHeight === 1600")
        assert page.evaluate("scene.surface.width===3840 && scene.surface.height===1600 && scene.gpu.targets.length===3")
        page.locator("#expand").click()
        page.wait_for_function("scene.surface.width < 3800 && scene.surface.height < 1600")
        assert not errors, errors
        page.close()
        print("PASS fullscreen WebGL 3840 x 1600 on a scaled desktop and return to window size")
        return
    if mode == "visuals":
        # Exercise all 48 scenes, with a deterministic shuffle bag and a fixed preset.
        frames = page.evaluate("""() => {
            const c = document.createElement('canvas');
            c.style = 'width:260px;height:152px'; document.body.append(c);
            const v = new NightwaveVisuals(c, () => 0.5);
            const rows = new Set(), frames = new Set();
            v.configure(0,15);
            const gpu = v.getGPU();
            if (!gpu) throw Error("WebGL 2 not available");
            gpu.parallel = null;
            for (let j=0;j<48;j++) {
                rows.add(v.scene);
                const stamp=20+j*15000;
                v.frame(Array(31).fill(4),Array(96).fill(.02),stamp);
                // A new morph starts on the preceding frame. Sample the settled
                // preset after the four-beat transformation.
                v.frame(Array(31).fill(4),Array(96).fill(.02),stamp+3500);
                if (v.surface!==gpu.surface) throw Error("Shader " + v.scene);
                frames.add(v.surface.toDataURL());
                v.advance(15);
            }
            v.configure(17,0); v.advance(900);
            v.resize.disconnect(); gpu.surface.remove(); v.fade?.remove(); c.remove();
            return [rows.size, frames.size, v.scene];
        }""")
        assert frames == [48,48,17], frames
        page.close()
        print("PASS 48 distinct scenes, WebGL 2 and shuffle without replacement")
        return
    assert all(b["off"] for b in page.evaluate(SAMPLE)) and not tunes
    button = page.locator("#toggle")
    button.tap()
    page.wait_for_function("document.querySelector('audio').currentTime > 0.65", timeout=5000)
    if mode in ("unavailable", "no-analyser"):
        assert all(b["off"] for b in page.evaluate(SAMPLE))
        before = page.locator("#stage").screenshot()
        page.wait_for_timeout(250)
        after = page.locator("#stage").screenshot()
        assert page.evaluate("scene.playing && scene.time > 0.1"), "visuals stopped without Web Audio"
        assert before != after, "visuals stayed frozen without Web Audio"
    else:
        low = page.evaluate(SAMPLE)
        assert any(b["lit"] and b["mint"] and b["peak"] for b in low[:7]) and not low[26]["lit"], low
        if mode == "normal":
            assert page.locator("#sender").inner_text() == "Alex"
            assert "vanilla" in page.locator("#originalNote").inner_text()
            before = len(polls)
            page.wait_for_function("document.querySelector('#clock').getAttribute('aria-label') === '00:31 elapsed'", timeout=1500)
            assert len(polls) == before, "clock advanced only at a server poll"
            page.wait_for_function("document.querySelector('audio').currentTime > 2.85", timeout=5000)
            high = page.evaluate(SAMPLE)
            assert any(b["lit"] and b["peak"] for b in high[23:]) and not high[3]["lit"], high
            page.wait_for_function("document.querySelector('audio').currentTime > 5.8", timeout=5000)
            assert all(b["off"] and not b["peak"] for b in page.evaluate(SAMPLE))
            assert len(polls) <= 5, polls
            assert page.evaluate("scene.time > 1 && scene.playing")
            page.locator("#expand").tap()
            assert page.locator("#expand").get_attribute("aria-expanded") == "true"
            page.locator("#expand").tap()
            assert page.locator("#expand").get_attribute("aria-expanded") == "false"
    button.tap()
    assert all(b["off"] for b in page.evaluate(SAMPLE))
    assert not page.locator("#post").is_visible()
    assert len(tunes) == 1 and not page.locator("audio").get_attribute("src")
    page.emulate_media(reduced_motion="reduce")
    button.tap()
    page.wait_for_function("document.querySelector('audio').currentTime > 0.5", timeout=5000)
    assert page.evaluate("scene.playing")
    if mode not in ("unavailable", "no-analyser"):
        page.wait_for_timeout(250)
        assert any(b["lit"] for b in page.evaluate(SAMPLE)), "spectrum stopped under reduced motion"
    else:
        assert all(b["off"] for b in page.evaluate(SAMPLE))
    page.emulate_media(reduced_motion="no-preference")
    if mode not in ("unavailable", "no-analyser"):
        page.wait_for_timeout(350)
        assert any(b["lit"] for b in page.evaluate(SAMPLE))
    page.wait_for_function("scene.playing", timeout=1500)
    button.tap()
    assert not errors and len(tunes) == 2, (errors, tunes)
    page.close()
    print("PASS phone spectrum", mode)


def check_credits(browser):
    page = browser.new_page(viewport={"width":375,"height":820},is_mobile=True,has_touch=True)
    prefix = URL+"listen/demo/"
    errors, posts = [], []
    page.on("pageerror",lambda e: errors.append(str(e)))
    wallet = dict(active=True,balance=29,progressMs=36500,cooldown=0,skipCost=30,shortlistCost=10,max=200,setCost=100,setCooldown=0)
    live_set = [False]
    queue = [dict(name="Piper",text="Play house"),dict(name="Zoe",text="Play Goa",shortlistId="mine")]
    track = "081b8284-aeb5-4376-a728-9218c0eb9eff"
    def serve(route):
        req = route.request
        path = req.url.removeprefix(prefix).split("?")[0]
        if path == "":
            route.fulfill(body=HTML.read_text(encoding="utf-8").replace("<body>", "<body data-guest>"),content_type="text/html; charset=utf-8")
        elif path == "Visuals.js":
            route.fulfill(body=HTML.with_name("Shaders.js").read_bytes()+b"\n"+HTML.with_name("Visuals.js").read_bytes(),content_type="text/javascript")
        elif path == "state":
            route.fulfill(json=dict(credits=wallet,liveSet=live_set[0],trackId=track,title="Signal",genre="Electro",bpm=145,seconds=48,
                                length=186,host="Mara",visual=47,visualSeconds=0,next="Cold Wave",canSkip=wallet["balance"]>=30,
                                studioQueue=queue,messages=2))
        elif path == "live.mp3":
            assert "session=" in req.url
            route.fulfill(body=MP3,content_type="audio/mpeg",headers={"Accept-Ranges":"none"})
        elif path=="set-genres":
            route.fulfill(json=["House","Techno","Neurofunk"])
        elif path=="set":
            assert req.post_data_json==({"enabled":False} if live_set[0] else
                {"enabled":True,"bpm":172,"genre":"","text":"","follow":False})
            posts.append((path,req.post_data_json))
            live_set[0]=req.post_data_json["enabled"]
            wallet.update(balance=wallet["balance"]-100,setCooldown=900)
            route.fulfill(json=dict(liveSet=live_set[0]))
        elif path in ("skip","shortlist"):
            posts.append((path,req.post_data_json))
            wallet["balance"] -= 30 if path=="skip" else 10
            if path=="skip":
                wallet["cooldown"]=60
            else:
                queue.reverse()
                queue[0].pop("shortlistId")
                queue[0]["shortlisted"]=True
            route.fulfill(status=200,body="")
        else:
            route.abort()
    page.route("**/*",serve)
    page.goto(prefix)
    page.locator("#creditPanel").wait_for()
    page.locator("#toggle").tap()
    page.wait_for_function("document.querySelector('audio').currentTime > .3")
    fill = page.locator("#creditFill")
    assert page.locator("#nextSong").is_disabled()
    initial = fill.bounding_box()["width"]
    page.wait_for_timeout(480)
    assert fill.bounding_box()["width"]>initial+.4 and initial>100
    if os.environ.get("NIGHTWAVE_REVIEW"):
        page.screenshot(path=os.path.join(os.environ["NIGHTWAVE_REVIEW"],"credits-375.png"))
    wallet.update(balance=40,progressMs=1800)
    page.evaluate("update()")
    page.locator("#nextSong:enabled").wait_for(timeout=3200)
    assert page.locator("#settings").is_disabled()
    page.locator("#studioQueue button").tap()
    page.locator("#studioQueue").get_by_text("Shortlisted").wait_for(timeout=2500)
    assert page.locator("#nextSong").is_enabled()
    page.locator("#nextSong").tap()
    page.wait_for_function("document.querySelector('#nextSong').disabled && document.querySelector('#creditBalance').textContent.includes('0')")
    assert posts==[("shortlist",dict(requestId="mine")),("skip",dict(trackId=track))],posts
    button = page.locator("#setMode")
    assert button.is_disabled() and button.get_attribute("aria-pressed")=="false"
    wallet.update(balance=99)
    page.evaluate("update()")
    assert button.is_disabled()
    wallet.update(balance=100)
    page.evaluate("update()")
    page.locator("#setMode:enabled").wait_for(timeout=3300)
    assert "100" in button.inner_text()
    active_button = page.locator("#setMode[aria-pressed=true]:disabled")
    off_color = button.locator(".setDot").evaluate("el=>getComputedStyle(el).backgroundColor")
    button.tap()
    page.locator("#tempoDialog").wait_for()
    assert wallet["balance"]==100
    page.locator("#tempoInput").fill("172")
    if os.environ.get("NIGHTWAVE_REVIEW"):
        page.screenshot(path=os.path.join(os.environ["NIGHTWAVE_REVIEW"],"tempo-guest.png"))
    page.locator("#tempoApply").tap()
    active_button.wait_for(timeout=3300)
    assert posts[-1]==("set",dict(enabled=True,bpm=172,genre="",text="",follow=False)) and wallet["balance"]==0
    assert button.locator(".setDot").evaluate("el=>getComputedStyle(el).backgroundColor")!=off_color
    assert ":" in button.inner_text()
    if os.environ.get("NIGHTWAVE_REVIEW"):
        page.screenshot(path=os.path.join(os.environ["NIGHTWAVE_REVIEW"],"set-paid.png"))
    wallet.update(balance=100,setCooldown=0,cooldown=0)
    page.evaluate("update()")
    page.locator("#setMode:enabled").wait_for(timeout=3300)
    assert page.locator("#nextSong").is_disabled()
    assert page.locator("#skipHint").inner_text()=="No skips in sets"
    assert page.evaluate("""() => {
        const saved=state;
        state={...saved, liveSet:false, inSet:true, canSkip:true};
        controls();
        const blocked=byId('nextSong').disabled;
        state=saved;
        controls();
        return blocked;
    }""")
    print("PASS guest Skip locked at full balance through the buffered last set piece")
    button.tap()
    page.locator("#setMode[aria-pressed=false]:disabled").wait_for(timeout=3300)
    assert posts[-1]==("set",dict(enabled=False)) and wallet["balance"]==0
    page.locator("#toggle").tap()
    page.locator("#creditPanel summary").tap()
    for w in (320,375,768,1440):
        page.set_viewport_size(dict(width=w,height=900))
        assert page.evaluate("document.querySelector('#creditPanel').scrollWidth <= document.querySelector('#creditPanel').clientWidth+1")
    assert not errors,errors
    page.close()
    print("PASS guest credit progress, shortlist, paid shared skip, Set button, cooldown and settings isolation")


def check_guest(browser):
    page = browser.new_page(viewport={"width": 360, "height": 740}, is_mobile=True, has_touch=True)
    errors, requests, posts = [], [], []
    page.on("pageerror", lambda e: errors.append(str(e)))
    prefix = URL + "listen/test-invitation/"

    def serve(route):
        req = route.request
        path = req.url.removeprefix(prefix).split("?")[0]
        requests.append((req.method, path))
        if path == "":
            route.fulfill(body=HTML.read_text(encoding="utf-8").replace("<body>", "<body data-guest>"),
                          content_type="text/html; charset=utf-8")
        elif path == "Visuals.js":
            route.fulfill(body=HTML.with_name("Shaders.js").read_bytes() + b"\n" + HTML.with_name("Visuals.js").read_bytes(),
                          content_type="text/javascript")
        elif path == "state":
            route.fulfill(json={"title": "Signal", "genre": "Electro", "bpm": 145, "seconds": 48,
                                "length": 186, "host": "Mara", "visual": 47, "visualSeconds": 0,
                                "canSkip": True, "shared": True, "messages": len(posts)})
        elif path == "live.mp3":
            route.fulfill(body=MP3, content_type="audio/mpeg", headers={"Accept-Ranges": "none"})
        elif path == "studio":
            posts.append(req.post_data_json)
            route.fulfill(status=200, body="")
        else:
            route.abort()

    page.route("**/*", serve)
    page.goto(prefix)
    page.wait_for_function("document.querySelector('#title').textContent === 'Signal'")
    for control in ("#settings", "#nextSong"):
        assert page.locator(control).is_disabled() and page.locator(control).is_visible()
    assert not page.locator("#stationHold").is_visible()
    page.locator("#toggle").tap()
    page.wait_for_function("document.querySelector('audio').currentTime > .55")
    assert page.locator("#label").inner_text() == "Pause"
    page.locator("#listenerName").fill("Sam")
    page.locator("#note").fill("Hi Mara!")
    page.locator("#submitNote").tap()
    page.wait_for_function("document.querySelector('#note').value === ''")
    page.locator("#toggle").tap()
    assert page.locator("#label").inner_text() == "Play"
    assert not page.locator("audio").get_attribute("src")
    assert posts == [{"name": "Sam", "text": "Hi Mara!"}]
    note=page.locator("#note")
    sheet="@Mara play techno\nLyrics:\n[Verse]\n"+"Night line 語\n"*160+"[Chorus]\nFinal line"
    initial_height=note.bounding_box()["height"]
    note.fill("z"*4097)
    assert page.locator("#submitNote").is_disabled() and len(note.input_value())==4097
    note.fill(sheet)
    assert note.bounding_box()["height"]>initial_height and note.evaluate("el=>el.scrollHeight>el.clientHeight")
    assert page.evaluate("document.documentElement.scrollWidth<=innerWidth")
    page.locator("#submitNote").tap()
    page.wait_for_function("document.querySelector('#note').value === ''")
    assert posts[-1]=={"name":"Sam","text":sheet} and note.bounding_box()["height"]==initial_height
    assert [path for verb, path in requests if verb == "POST"] == ["studio","studio"]
    assert not errors, errors
    page.close()
    print("PASS guest Play / Pause, disabled controls and named message on invite path")


if __name__ == "__main__":
    with sync_playwright() as playwright:
        chrome = playwright.chromium.launch(args=["--use-gl=angle", "--use-angle=swiftshader", "--enable-unsafe-swiftshader"])
        check(chrome,"visuals")
        check(chrome,"fullscreen")
        chrome.close()
        chrome = playwright.chromium.launch()
        for scenario in ("normal", "fallback", "unavailable", "no-analyser"):
            check(chrome, scenario)
        check_guest(chrome)
        check_credits(chrome)
        chrome.close()
