"""Headless browser check. No live station, model files or audio device needed."""
from pathlib import Path
import subprocess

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
    page = browser.new_page(viewport={"width": 360, "height": 740}, is_mobile=True, has_touch=True)
    errors, tunes, polls = [], [], []
    page.on("pageerror", lambda e: errors.append(str(e)))

    def route(req):
        url = req.request.url
        if url == URL:
            req.fulfill(path=HTML, content_type="text/html; charset=utf-8")
        elif url == URL + "Visuals.js":
            req.fulfill(path=HTML.with_name("Visuals.js"), content_type="text/javascript")
        elif url == URL + "state":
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
    if mode == "fallback":
        page.add_init_script("HTMLMediaElement.prototype.captureStream = undefined")
    page.goto(URL)
    assert page.locator("#spectrum").count() == 1, "missing spectrum"
    assert not page.locator("#previous").count() and not page.locator("#post").is_visible()
    if mode == "normal":
        # Exercise all 24 scenes, with a deterministic shuffle bag and a fixed preset.
        frames = page.evaluate("""() => {
            const c = document.createElement('canvas');
            c.style = 'width:260px;height:152px'; document.body.append(c);
            const v = new NightwaveVisuals(c, () => 0.5);
            const rows = new Set(), frames = new Set();
            v.configure(0,15);
            for (let j=0;j<24;j++) {
                rows.add(v.scene);
                v.frame(Array(31).fill(4),Array(96).fill(.02),20+j);
                frames.add(c.toDataURL());
                v.advance(15);
            }
            v.configure(17,0); v.advance(900);
            v.resize.disconnect(); c.remove();
            return [rows.size, frames.size, v.scene];
        }""")
        assert frames == [24,24,17], frames
    assert all(b["off"] for b in page.evaluate(SAMPLE)) and not tunes
    button = page.locator("#toggle")
    button.tap()
    page.wait_for_function("document.querySelector('audio').currentTime > 0.65", timeout=5000)
    if mode == "unavailable":
        assert all(b["off"] for b in page.evaluate(SAMPLE))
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
    assert all(b["off"] for b in page.evaluate(SAMPLE))
    page.emulate_media(reduced_motion="no-preference")
    if mode != "unavailable":
        page.wait_for_timeout(350)
        assert any(b["lit"] for b in page.evaluate(SAMPLE))
    button.tap()
    assert not errors and len(tunes) == 2, (errors, tunes)
    page.close()
    print("PASS phone spectrum", mode)


if __name__ == "__main__":
    with sync_playwright() as playwright:
        chrome = playwright.chromium.launch()
        for scenario in ("normal", "fallback", "unavailable"):
            check(chrome, scenario)
        chrome.close()
