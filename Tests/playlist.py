"""Mobile browser with both real loopback players and a synthetic, temporary station."""
import os
from pathlib import Path
import subprocess
from playwright.sync_api import sync_playwright


def check(browser, url, guest):
    page = browser.new_page(viewport={"width": 375, "height": 760}, is_mobile=True, has_touch=True)
    errors, queries = [], []
    page.on("pageerror", lambda exc: errors.append(str(exc)))
    page.on("request", lambda req: queries.append(req.url.split("/")[-1]))

    # The fixture has no WaveOut device. Only substitute its live audio source.
    live = subprocess.check_output([
        "ffmpeg", "-nostdin", "-v", "error", "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:d=25",
        "-ac", "2", "-c:a", "libmp3lame", "-b:a", "192k", "-f", "mp3", "pipe:1"
    ])
    page.route("**/live.mp3?*", lambda r: r.fulfill(body=live, content_type="audio/mpeg"))
    page.goto(url)
    page.locator("#download:enabled").wait_for(timeout=6000)
    assert page.locator("#settings").is_disabled() == guest
    assert not any("playlist=" in q for q in queries)
    page.locator("#toggle").tap()
    page.locator("#status", has_text="On air").wait_for(timeout=5000)

    def download(selector, title):
        with page.expect_download(timeout=6000) as got:
            page.locator(selector).tap()
        result = got.value
        try:
            assert result.suggested_filename == f"Nightwave - {title}.mp3", result.suggested_filename
            data = subprocess.check_output([
                "ffprobe", "-v", "error", "-select_streams", "a:0", "-show_entries",
                "stream=codec_name,channels,sample_rate,bit_rate,duration", "-of", "csv=p=0", str(result.path())
            ], text=True).strip().split(",")
            assert data[:3] == ["mp3", "48000", "2"] and data[-1] == "320000" and abs(float(data[3]) - 25) < .1, data
        finally:
            result.delete()

    download("#download", "Phosphor _ Échos")
    page.locator("#openPlaylist").tap()
    page.wait_for_selector("#songs li")
    assert page.locator("#songs h3").all_text_contents() == ["Now playing", "Up next", "Recently played"]
    assert page.locator("#songs strong").all_text_contents() == ["Phosphor / Échos", "Still Orbit", "Low Pressure", "Night Lines"]
    assert page.locator("#songs button:enabled").count() == 4
    download("#songs li.playing button", "Phosphor _ Échos")
    download("#songs ol:nth-of-type(2) li:first-child button", "Still Orbit")
    download("#songs ol:last-child button", "Night Lines")
    for w, h in ((320, 568), (375, 760), (760, 360), (430, 932)):
        page.set_viewport_size({"width": w, "height": h})
        assert page.evaluate("""() => ['main', '.transport', '#playlist','#songs'].every(s => {
            const el = document.querySelector(s);
            return el.scrollWidth <= el.clientWidth+1;
        }) && [...document.querySelectorAll('#songs button')].every(b=>b.clientHeight>=42 && b.clientWidth>=42)"""), (w, h)
        if w == 375 and not guest and os.environ.get("NIGHTWAVE_REVIEW"):
            page.screenshot(path=os.path.join(os.environ["NIGHTWAVE_REVIEW"],"phone-playlist.png"))
    page.locator("#closePlaylist").tap()
    assert page.locator("#label").inner_text() == "Pause"
    assert page.evaluate("!document.querySelector('audio').paused")
    assert len([q for q in queries if q.startswith("live.mp3")]) == 1
    assert not errors, errors
    page.locator("#toggle").tap()
    page.close()
    print("PASS playlist and four 320 kbps downloads during playback,", "guest" if guest else "owner")


if __name__ == "__main__":
    root = Path(__file__).resolve().parents[1]
    subprocess.run(["dotnet", "build", "Tests/Checks.csproj", "-c", "Release", "--nologo", "-v:q"],
                   cwd=root, check=True)
    with subprocess.Popen(["dotnet", "Tests/bin/Release/net8.0-windows/Checks.dll", "--playlist-server"],
                          stdin=subprocess.PIPE, stdout=subprocess.PIPE, cwd=root, text=True) as server:
        try:
            urls = [server.stdout.readline().strip() for _ in range(2)]
            assert all(url.startswith("http://127.0.0.1:") for url in urls)
            with sync_playwright() as playwright:
                chrome = playwright.chromium.launch()
                for index, url in enumerate(urls):
                    check(chrome, url, index == 1)
                chrome.close()
        finally:
            if server.poll() is None:
                server.stdin.write("\n")
                server.stdin.flush()
            assert server.wait(timeout=10) == 0
