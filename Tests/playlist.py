"""Mobile browser with both real loopback players and a synthetic, temporary station."""
import os
from pathlib import Path
import subprocess
from playwright.sync_api import sync_playwright


def until(page,expression,timeout=8000):
    for _ in range(timeout//200):
        if page.evaluate(expression):
            return
        page.wait_for_timeout(200)
    raise AssertionError((expression,page.locator("#status").inner_text(),page.locator("#inbox").inner_text()))


def guest_kick(browser, url):
    # Two isolated browser profiles, real Kestrel and MP3 audio. The test
    # station supplies a deterministic local model verdict for the sales pitch.
    context = browser.new_context(viewport={"width":375,"height":812},is_mobile=True,has_touch=True)
    source = context.new_page()
    peer = browser.new_page()
    sibling = context.new_page()
    sibling.set_viewport_size({"width":1440,"height":900})
    urls, errors = [], []
    source.on("request",lambda req:urls.append(req.url) if "/live.mp3?" in req.url else None)
    try:
        for page in (source,peer):
            page.on("pageerror",lambda e:errors.append(str(e)))
            page.goto(url)
            page.locator("#creditPanel").wait_for()
            page.locator("#toggle").click()
        for page in (source,peer):
            until(page,"state.credits.active && player.currentTime > 0.5",18000)
        source.locator("#listenerName").fill("Drew")
        roast = "Mara your fucking taste in music sucks. Try https://youtu.be/example"
        source.locator("#note").fill(roast)
        source.locator("#submitNote").tap()
        peer.locator("#chatLog li").filter(has_text=roast).wait_for(timeout=6000)
        until(source,"state.credits.balance===1")
        peer.locator("#note").fill("Keep that bass going!")
        peer.locator("#submitNote").click()
        until(peer,"state.credits.balance===1")
        # A chat-only tab from the same browser has a detached chat window.
        sibling.goto(url)
        sibling.locator("#creditPanel").wait_for()
        with sibling.expect_popup(timeout=4500) as pop:
            sibling.locator("#chat .detach").click()
        detached = pop.value
        detached.locator("#chat .detach").wait_for(timeout=4500)
        source.locator("#openChat").tap()
        assert source.locator("#chat:modal").count()==1
        base = peer.evaluate("player.currentTime")
        audience = peer.evaluate("state.listeners")
        pitch = "@Mara Buy 5000 followers now for $9 at https://store.example/deal"
        source.locator("#note").fill(pitch)
        source.locator("#submitNote").tap()
        source.locator("#notice",has_text="Press Play to rejoin").wait_for(timeout=40000)
        assert not source.locator("audio").get_attribute("src")
        until(source,"!state.credits.active && !active && state.kick")
        until(peer,"state.listeners === "+str(audience-1))
        source.wait_for_timeout(3300)
        assert len(urls)==1 and source.locator("#label").inner_text()=="Play"
        assert peer.evaluate("!player.paused && state.credits.active && !state.kick && player.currentTime")>base
        assert "5000 followers" not in peer.locator("#chatLog").inner_text()+peer.locator("#studioQueue").inner_text()
        until(source,"state.credits.balance===0 && state.credits.progressMs===0 && !chat.open")
        until(sibling,"!!state.kick && !chat.open && !popped.has(chat)")
        assert detached.is_closed()
        for tab in (source,sibling):
            assert tab.locator("#openChat").is_disabled() and not tab.locator("#note").is_visible()
            assert tab.locator("#creditCount").inner_text()=="0 credits"
            assert tab.locator("#creditTrack").get_attribute("aria-valuenow")=="0"
            assert tab.locator("#playlist").is_visible()
        assert peer.locator("#creditCount").inner_text()=="1 credit"
        assert peer.locator("#chat").is_visible() and peer.locator("#note").is_visible()
        source.locator("#toggle").tap()
        until(source,"state.credits.active && !state.kick && player.currentTime > .25",16000)
        assert len(urls)==2 and "resume=" not in urls[1]
        assert source.locator("#creditCount").inner_text()=="0 credits"
        assert source.locator("#openChat").is_enabled() and not source.locator("#chat").is_visible()
        source.locator("#openChat").tap()
        source.locator("#chatLog li").filter(has_text=roast).wait_for(timeout=6000)
        assert source.locator("#note").is_visible()
        assert not source.locator("#notice").inner_text() and not errors,errors
        print("PASS guest kick resets credits, closes mobile and detached chat, preserves peers and allows instant rejoin")
    finally:
        context.close()
        peer.close()


def active_roster(browser, urls):
    owner = browser.new_page(viewport={"width":375, "height":812}, is_mobile=True, has_touch=True)
    guest = browser.new_page()
    try:
        owner.goto(urls[0])
        guest.goto(urls[1])
        assert guest.locator("button#listeners, #tunedIn").count() == 0
        for page in (guest, owner):
            button = page.locator("#rotationButton")
            button.wait_for(timeout=7000)
            if page == guest:
                button.hover()
            else:
                button.tap()
            expected = page.evaluate("state.genreCount")
            page.locator("#rotationNames li").filter(has_not_text="Loading…").nth(expected - 1).wait_for(state="attached",timeout=6000)
            names = page.locator("#rotationNames li").all_text_contents()
            assert len(names) == expected and expected > 0 and "Loading…" not in names
            if os.environ.get("NIGHTWAVE_ROSTER_PREVIEW"):
                imagepath = os.path.join(os.path.dirname(os.environ["NIGHTWAVE_ROSTER_PREVIEW"]), "genres-" + ("guest" if page == guest else "phone") + ".png")
                page.screenshot(path=imagepath)
            assert not page.locator("#rotationPanel input").count()
            assert names == sorted(names, key=str.casefold)
            page.keyboard.press("Escape")
            assert not page.locator("#rotationPanel").is_visible()
        owner.locator("#rotationButton").tap()
        owner.locator("#closeRotation").tap()
        assert not owner.locator("#rotationPanel").is_visible()
        print("PASS guest hover and private phone tap show the active rotation without an extra input")
        assert owner.locator("span#tempoReading").count()==1
        owner.locator("#tempoReading").tap()
        assert not owner.locator("#tempoDialog").is_visible()
        owner.locator("#setMode").tap()
        owner.locator("#setGenre").fill("Neurofunk")
        owner.locator("#setWish").fill("Opening with a rolling bassline")
        owner.locator("#tempoInput").fill("154")
        assert not owner.evaluate("state.liveSet")
        if os.environ.get("NIGHTWAVE_REVIEW"):
            owner.screenshot(path=os.path.join(os.environ["NIGHTWAVE_REVIEW"],"owner-set.png"))
        with owner.expect_request("**/set") as submit:
            owner.locator("#tempoApply").tap()
        assert submit.value.post_data_json==dict(enabled=True,bpm=154,genre="Neurofunk",
            text="Opening with a rolling bassline",follow=False)
        until(owner,"state.setQueued && state.targetBpm===154 && !tempoDialog.open && !setButton.disabled")
        prefs=owner.evaluate("fetch('settings').then(r=>r.json())")
        assert prefs["current"]["setPreset"]=="Only Neurofunk"
        assert "Only Neurofunk" in [opt["name"] for opt in prefs["setPresets"]]
        owner.locator("#setMode").tap()
        until(owner,"!state.liveSet && state.targetBpm===0 && !setButton.disabled")
        owner.locator("#setMode").tap()
        assert owner.locator("#setGenre").input_value()=="Neurofunk"
        owner.locator("#tempoCancel").tap()
        print("PASS display-only BPM, private set booking, stored genre and automatic radio tempo")
        owner.locator("#listenerName").fill("StudioMobile")
        owner.locator('#listenerName[data-claimed="StudioMobile"]').wait_for(timeout=5000)
        owner.locator("#toggle").tap()
        until(owner, "player.currentTime > 0.5", 15000)
        # A private MP3 client without a session must also share the PC's
        # audience slot. Keep both connections open while a guest tunes in.
        owner.evaluate("""async () => {
            window.extraStream = new AbortController()
            const r = await fetch('live.mp3', {signal: extraStream.signal})
            if(!r.ok || (await r.body.getReader().read()).done) throw Error('no MP3')
        }""")
        private = owner.evaluate("fetch('state?audience=1').then(r=>r.json())")
        assert private["listeners"] == 1 and private["tunedIn"] == ["StudioMobile"]
        guest.locator("#listenerName").fill("Skyline")
        guest.locator('#listenerName[data-claimed="Skyline"]').wait_for(timeout=5000)
        guest.locator("#toggle").click()
        owner.locator("button#listeners").tap()
        names = owner.locator("#listenerNames")
        names.get_by_text("Skyline", exact=True).wait_for(timeout=15000)
        public = guest.evaluate("fetch('state?audience=1').then(res=>res.json())")
        private = owner.evaluate("fetch('state?audience=1').then(res=>res.json())")
        assert public["listeners"] == private["listeners"] == 2
        assert private["tunedIn"] == ["StudioMobile", "Skyline"]
        assert not {"tunedIn","rewards"}.intersection(public)
        owner.evaluate("extraStream.abort()")
        print("PASS PC plus private phone and direct MP3 count once, Funnel guest adds one")
        assert guest.locator("span#tempoReading").count()==1
        grant=names.get_by_role("button",name="Give Skyline 10 credits")
        grant.wait_for(timeout=7000)
        guest.evaluate("""async () => {
            window.overlap=new AbortController()
            const url=new URL(player.currentSrc)
            url.searchParams.set('reconnect','1')
            const r=await fetch(url,{signal:overlap.signal})
            window.extraReader=r.body.getReader()
            if(!r.ok || (await extraReader.read()).done) throw Error('no second stream')
        }""")
        during = owner.evaluate("fetch('state?audience=1').then(r=>r.json())")
        assert during["listeners"] == 2 and during["tunedIn"] == ["StudioMobile", "Skyline"]
        assert len([r for r in during["rewards"] if r["ticket"]]) == 1
        grant.tap()
        until(guest,"state.credits.balance >= 10")
        guest.evaluate("overlap.abort()")
        print("PASS overlapping guest MP3 requests leave one listener and one usable reward")
        if os.environ.get("NIGHTWAVE_ROSTER_PREVIEW"):
            owner.locator("main").screenshot(path=os.environ["NIGHTWAVE_ROSTER_PREVIEW"])
        guest.locator("#listenerName").fill("Skyline Two")
        names.get_by_text("Skyline Two", exact=True).wait_for(timeout=6500)
        guest.locator("#toggle").click()
        names.get_by_text("Skyline Two", exact=True).wait_for(state="detached",timeout=9000)
        owner.keyboard.press("Escape")
        assert not owner.locator("#tunedIn").is_visible()
        owner.locator("#listeners").tap()
        owner.locator("#clock").tap()
        assert not owner.locator("#tunedIn").is_visible()
        print("PASS owner-only mobile listener list, real guest stream, rename, pause, dismissal and server isolation")
    finally:
        guest.close()
        owner.close()


def credit_stream(browser, url):
    # Real audio GET and cookie over loopback. Status polls alone never earn.
    page = browser.new_page(viewport={"width":375,"height":812},is_mobile=True,has_touch=True)
    page.goto(url)
    page.locator("#creditPanel").wait_for(timeout=4000)
    assert page.locator("#creditCount").inner_text()=="0 credits"
    assert page.evaluate("!document.cookie.includes('nightwave-guest')")
    page.locator("#toggle").tap()
    def until(expression,timeout):
        # Playwright's string-based wait_for_function uses eval, blocked by the player CSP.
        for _ in range(timeout//200):
            if page.evaluate(expression):
                return
            page.wait_for_timeout(200)
        raise AssertionError((expression,page.evaluate("state.credits"),page.locator("#status").inner_text()))
    until("state.credits.active && state.credits.progressMs > 500 && !player.paused",16000)
    page.locator("#listenerName").fill("Reed")
    page.locator("#note").fill("Love the bass line!")
    page.locator("#submitNote").tap()
    until("state.credits.balance===1",4500)
    if os.environ.get("NIGHTWAVE_FULL_MINUTE"):
        until("state.credits.balance===2",68000)
    amount = page.locator("#creditCount").inner_text()
    page.locator("#toggle").tap()
    until("!state.credits.active",8000)
    at = page.evaluate("state.credits.progressMs")
    page.reload()
    page.locator("#creditPanel").wait_for()
    assert page.evaluate("state.credits.progressMs")==at
    assert page.locator("#creditCount").inner_text()==amount
    assert page.locator("#nextSong").is_disabled()
    # Reopen an invite from outside the station, as a friend would in a messenger.
    page.route("https://messenger.example/**", lambda r:r.fulfill(content_type="text/html",body=f'<a href="{url}">Radio</a>'))
    page.goto("https://messenger.example/")
    page.get_by_role("link").click()
    page.locator("#creditPanel").wait_for()
    assert page.locator("#creditCount").inner_text()==amount
    page.close()
    print("PASS real guest stream, credits, pause and persistent cookie after reload",amount)


def owner_shortlist(browser,urls):
    page = browser.new_page(viewport={"width":375,"height":812},is_mobile=True,has_touch=True)
    page.goto(urls[0])
    assert not page.locator("#creditPanel").is_visible()
    for text in ("Play synthwave","Play Goa"):
        page.locator("#note").fill(text)
        page.locator("#submitNote").tap()
        page.locator("#studioQueue li",has_text=text).wait_for(timeout=4000)
    visitor = browser.new_page()
    visitor.goto(urls[1])
    item = visitor.locator("#studioQueue li",has_text="Play Goa")
    item.wait_for(timeout=3500)
    assert not item.locator("button").count()
    page.locator("#studioQueue li",has_text="Play Goa").get_by_role("button").tap()
    page.locator("#studioQueue li",has_text="Play Goa").get_by_text("Shortlisted").wait_for(timeout=4500)
    item.get_by_text("Shortlisted").wait_for(timeout=4500)
    visitor.close()
    page.close()
    print("PASS private shortlist and shared queue order")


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
    assert page.locator("#chat[open]").is_visible() and page.locator("#playlist[open]").is_visible()
    assert not page.locator("dialog:modal").count()
    assert any("playlist=" in q and "chat=" in q for q in queries)
    credit = page.get_by_role("link", name="ACE Music", exact=True)
    assert credit.is_visible() and credit.get_attribute("href") == "https://acemusic.ai"
    assert "noreferrer" in credit.get_attribute("rel")
    assert credit.get_attribute("target") == "_blank"
    assert page.evaluate("!document.activeElement.closest('.side')")
    visits = []
    def accept_credit(route):
        visits.append((route.request.url, route.request.headers.get("referer")))
        route.fulfill(content_type="text/html",body="<title>ACE Music</title>")
    page.context.route("https://acemusic.ai/**", accept_credit)
    with page.expect_popup(timeout=4000) as outbound:
        credit.click()
    outbound.value.wait_for_load_state()
    outbound.value.close()
    assert visits == [("https://acemusic.ai/",None)], visits
    page.evaluate("window.scrollTo(0,0)")
    assert page.locator("audio").evaluate("el=>el.paused")
    page.locator("#chatLog li").first.wait_for(timeout=4000)
    page.locator("#songs li").first.wait_for(timeout=4000)
    for w,h in [(320,568),(760,360),(768,1024),(900,700),(1080,760),(1092,800),(1440,900),(375,760)]:
        page.set_viewport_size({"width":w,"height":h})
        page.evaluate("window.scrollTo(0,0)")
        assert page.evaluate("""() => {
            const boxes = ['main','#chat','#playlist'].map(s=>document.querySelector(s).getBoundingClientRect());
            return window.scrollY===0 && boxes.every((a,i)=>a.width>0 && a.height>160 && a.left>=-1 && a.right<=innerWidth+1 &&
                boxes.every((b,j)=> i===j || a.right<=b.left || b.right<=a.left || a.bottom<=b.top || b.bottom<=a.top)) &&
                !document.querySelector('dialog:modal') && document.querySelector('#toggle').getBoundingClientRect().top>=0;
        }"""), (w,h,page.evaluate("""[...document.querySelectorAll('main,.side')].map(p=>p.getBoundingClientRect().toJSON())"""))
        if w in (375,900,1440) and os.environ.get("NIGHTWAVE_REVIEW") and not guest:
            page.screenshot(path=os.path.join(os.environ["NIGHTWAVE_REVIEW"],f"startup-{w}.png"),full_page=True)
    assert not any('lyrics=' in q for q in queries)
    page.locator("#openLyrics").tap()
    page.locator("#lyrics:modal #lyricLines", has_text="Neon on the water").wait_for(timeout=4500)
    assert page.locator("#lyricsTrack").inner_text()=="Phosphor / Échos"
    assert "<b>" not in page.locator("#lyricLines").inner_text()
    assert page.locator("#lyricLines .bold").inner_text()=="at night"
    assert int(page.locator("#lyricLines .bold").evaluate("el=>getComputedStyle(el).fontWeight"))>=600
    assert page.locator("#lyricLines").evaluate("e=>e.scrollHeight>e.clientHeight")
    if os.environ.get("NIGHTWAVE_REVIEW") and not guest:
        page.screenshot(path=os.path.join(os.environ["NIGHTWAVE_REVIEW"],"phone-lyrics.png"))
    page.locator("#closeLyrics").tap()
    page.locator("#closeChat").tap()
    page.locator("#closePlaylist").tap()
    page.locator("#composerHome #note").wait_for()
    assert not page.locator(".side[open]").count()
    assert not any(q.startswith("live.mp3") for q in queries)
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

    if not guest:
        for music, narrator in (("0","2"), ("1","1"), ("2","0")):
            page.locator("#settings").tap()
            page.locator("#keepMusic:enabled").wait_for(timeout=3500)
            assert page.locator('#options input[name="voice"]').count() == 0
            if music == "0":
                narration, banter = page.locator("#narrator"), page.locator("#banter")
                assert narration.is_checked() and banter.is_enabled()
                narration.uncheck()
                assert banter.is_disabled() and page.locator("#mixed").is_enabled()
                narration.check()
                assert banter.is_enabled()
            duration, low, high = (page.locator("#"+key) for key in ("seconds","minTrack","maxTrack"))
            if music == "0":
                live=page.locator("#liveSet")
                assert live.is_visible() and not live.is_checked()
                preset=page.locator("#setPreset")
                assert preset.input_value()=="Auto" and preset.is_visible()
                preset.select_option("Drum & Bass")
                live.check()
                assert preset.input_value()=="Drum & Bass"
                assert duration.is_disabled() and not low.is_visible()
                if os.environ.get("NIGHTWAVE_REVIEW"):
                    page.screenshot(path=os.path.join(os.environ["NIGHTWAVE_REVIEW"],"live-set.png"))
                live.uncheck()
                assert preset.input_value()=="Drum & Bass"
                assert duration.is_enabled()
                assert not low.is_visible() and not high.is_visible()
                duration.select_option("0")
                assert low.is_visible() and high.is_visible()
                assert (low.input_value(),high.input_value()) == ("120","600")
                assert low.locator("option").first.inner_text() == "1:00" and high.locator("option").last.inner_text() == "10:00"
                high.select_option("75")
                assert low.input_value() == "60"
                low.select_option("585")
                assert high.input_value() == "600"
                low.select_option("180")
                high.select_option("300")
            elif music == "1":
                assert duration.input_value() == "0" and (low.input_value(),high.input_value()) == ("180","300")
                assert page.evaluate("document.querySelector('#scroll').scrollWidth <= document.querySelector('#scroll').clientWidth")
                if os.environ.get("NIGHTWAVE_REVIEW"):
                    page.screenshot(path=os.path.join(os.environ["NIGHTWAVE_REVIEW"],"phone-range.png"))
                duration.select_option("165")
                assert not low.is_visible()
            else:
                assert duration.input_value() == "165"
                duration.select_option("0")
                assert (low.input_value(),high.input_value()) == ("180","300")
                low.select_option("60")
                high.select_option("600")
            if music!="0":
                assert page.locator("#setPreset").input_value()=="Drum & Bass"
            assert page.locator("#keepMusic option").all_text_contents() == ["None","Last 100","All"]
            assert page.locator("#keepNarrator option").all_text_contents() == ["None","Last 10","All"]
            page.locator("#keepMusic").select_option(music)
            page.locator("#keepNarrator").select_option(narrator)
            if music == "1" and os.environ.get("NIGHTWAVE_REVIEW"):
                page.screenshot(path=os.path.join(os.environ["NIGHTWAVE_REVIEW"],"phone-retention.png"))
            page.locator("#save").tap()
            page.locator("#options").wait_for(state="hidden",timeout=3500)
            page.locator("#download:disabled" if music=="0" else "#download:enabled").wait_for(timeout=4500)
            if music == "0":
                page.locator("#openPlaylist").tap()
                page.locator("#songs li").first.wait_for(timeout=4000)
                assert not page.locator("#songs button.key:enabled").count()
                page.locator("#closePlaylist").tap()
    download("#download", "Phosphor _ Échos")
    page.locator("#openPlaylist").tap()
    page.wait_for_selector("#songs li")
    assert page.locator("#songs h3").all_text_contents() == ["Now playing", "Up next", "Recently played"]
    assert page.locator("#songs strong").all_text_contents() == ["Phosphor / Échos", "Still Orbit", "Low Pressure", "Night Lines", "Crosswind"]
    assert page.locator("#songs .key:enabled").count() == 5
    hint = page.locator("#songs li.playing .prompt")
    hint.tap()
    assert page.locator("#songs li.playing [role=tooltip]").inner_text() == "A rising acid bass line and a sparse electro beat."
    if os.environ.get("NIGHTWAVE_REVIEW") and guest:
        page.screenshot(path=os.path.join(os.environ["NIGHTWAVE_REVIEW"],"prompt.png"))
    hint.tap()
    assert not page.locator("#songs li.playing [role=tooltip]").is_visible()
    download("#songs li.playing .key", "Phosphor _ Échos")
    download("#songs ol:nth-of-type(2) li:first-child .key", "Still Orbit")
    download("#songs ol:last-child li:first-child .key", "Night Lines")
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
    # Conversation stays in chat. The @ button sends one direct studio request.
    page.set_viewport_size({"width": 375, "height": 760})
    page.locator("#listenerName").fill("Sky" if guest else "Mina")
    page.locator("#note").fill("Any downtempo next?" if guest else "This mix is <perfect>.")
    page.locator("#openChat").tap()
    page.locator("#chatLog .transition").last.wait_for(timeout=5000)
    assert page.locator("#chatLog .transition strong").all_text_contents() == ["Mara", "Mara"]
    assert page.locator("#chatLog .transition small").first.inner_text() == "Night Lines"
    assert page.locator("#chatLog .transition p").first.inner_text() == "Still feeling that bass? Night Lines takes us into trance."
    assert "Jules" in page.locator("#chatLog .transition blockquote").inner_text()
    assert "crooked electro" in page.locator("#chatLog .transition p").last.inner_text()
    assert "Rae" in page.locator("#chatLog .typed blockquote").inner_text()
    post = page.locator('#chatLog li[data-id="4"]')
    assert "Mara" in post.locator(".reactions").inner_text()
    post.locator(".react").tap()
    choices = post.locator(".emoji-picker button")
    assert choices.count() == 14 and {"🖕", "💩"} <= set(choices.all_text_contents())
    post.get_by_role("button", name="Fire", exact=True).tap()
    post.locator('.reactions [aria-pressed="true"]').wait_for(timeout=4500)
    assert "2" in post.locator(".reactions").inner_text()
    post.locator(".reactions button").tap()
    post.locator('.reactions [aria-pressed="false"]').wait_for(timeout=4500)
    assert "1" in post.locator(".reactions").inner_text()
    if not guest and os.environ.get("NIGHTWAVE_REVIEW"):
        page.screenshot(path=os.path.join(os.environ["NIGHTWAVE_REVIEW"],"phone-intro.png"))
    assert page.locator("#chat").evaluate("el => el.matches(':modal')")
    assert page.locator("#chat #note").input_value()
    page.locator("#submitNote").tap()
    page.locator("#chatLog li").filter(has_text="Sky" if guest else "Mina").wait_for(timeout=5000)
    assert page.locator("#chatLog li").count() == (7 if guest else 6)
    assert page.locator("#chatLog .typed strong").all_text_contents() == ["Mara"]
    assert page.locator("#chatLog .typed small").inner_text() == "To Rae"
    assert page.locator("#chatLog .typed p").inner_text() == "Save me a window seat!"
    assert page.locator("#chatLog perfect").count() == 0
    assert "This mix is <perfect>." in page.locator("#chatLog").inner_text()
    assert page.locator("#chatCount").inner_text() == ""
    if guest:
        page.locator("#note").fill("Chocolate or vanilla?")
        page.locator("#addressHost").tap()
        assert page.locator("#note").input_value() == "@Mara Chocolate or vanilla?"
        page.locator("#submitNote").tap()
        page.locator("#chatLog li").filter(has_text="Chocolate").wait_for(timeout=5000)
        assert page.locator("#chatCount").inner_text() == "1 queued"
        assert page.locator("#chatLog li").last.locator(".direct").inner_text() == "To studio"
        assert "Chocolate" in page.locator("#studioQueue").text_content()
    assert len([q for q in queries if q == "studio"]) == (2 if guest else 1)
    evidence = os.environ.get("NIGHTWAVE_REVIEW")
    if evidence and guest:
        page.screenshot(path=os.path.join(evidence,"phone-chat.png"))
    page.locator("#note").fill("Keep my draft")
    page.locator("#closeChat").tap()
    page.locator("#composerHome #note").wait_for()
    assert page.locator("#note").input_value() == "Keep my draft"
    page.set_viewport_size({"width": 1440, "height": 900})
    page.locator("#openChat").tap()
    page.locator("#openPlaylist").tap()
    page.locator("#songs li").first.wait_for(timeout=5000)
    page.locator("#chatLog li").first.wait_for(timeout=5000)
    assert page.evaluate("""() => {
        const [a,b,c] = ['#chat','main','#playlist'].map(s=>document.querySelector(s).getBoundingClientRect());
        return a.right <= b.left && b.right <= c.left && a.width >= 300 && c.width >= 300 &&
            a.height === b.height && b.height === c.height && !document.querySelector('dialog:modal');
    }""")
    assert page.locator("#note").input_value() == "Keep my draft"
    if evidence and guest:
        page.screenshot(path=os.path.join(evidence,"web-panels.png"))

    # Moving and sizing panels must never start a second audio stream.
    deck = page.locator("main").bounding_box()
    for key, direction in (("chat", -1), ("playlist", 1)):
        panel = page.locator("#" + key)
        bounds = panel.bounding_box()
        grip = panel.locator(".corner").bounding_box()
        x, y = grip["x"] + 8, grip["y"] + 8
        page.mouse.move(x, y)
        page.mouse.down()
        page.mouse.move(x + 25 * direction, y + 24, steps=5)
        page.mouse.up()
        resized = panel.bounding_box()
        assert resized["width"] > bounds["width"] + 25 and resized["height"] > bounds["height"] + 15, (bounds, resized)
        assert page.locator("main").bounding_box()["width"] == deck["width"]
    assert page.locator("#note").bounding_box()["width"] > 2 * page.locator("#listenerName").bounding_box()["width"]

    def detach(key):
        with page.expect_popup(timeout=3500) as event:
            page.locator("#" + key + " .detach").click()
        popup = event.value
        popup.on("pageerror", lambda exc: errors.append(str(exc)))
        popup.set_viewport_size({"width": 420, "height": 560})
        popup.locator("#" + key + " .detach").wait_for(timeout=4000)
        assert popup.locator("audio").count() == 0
        bounds = popup.locator("#" + key).bounding_box()
        assert abs(bounds["height"] - 560) < 1, (bounds, popup.evaluate("[innerHeight, innerWidth]"))
        return popup

    page.locator("#openLyrics").tap()
    page.locator("#lyricLines",has_text="夜の街").wait_for(timeout=4500)
    for width in [768, 1024, 1092, 1350, 1440]:
        page.set_viewport_size({"width": width, "height": 900})
        assert page.evaluate("""() => {
            const boxes = [...document.querySelectorAll('main,.side[open]')].map(s=>s.getBoundingClientRect());
            return boxes.length===4 && boxes.every((a,i)=>a.width>250 && a.height>160 && a.left>=-1 && a.right<=innerWidth+1 &&
                boxes.every((b,j)=>i===j || a.right<=b.left || b.right<=a.left || a.bottom<=b.top || b.bottom<=a.top));
        }"""),width
    if evidence and not guest: page.screenshot(path=os.path.join(evidence,"web-lyrics.png"))
    words = detach("lyrics")
    assert "Neon on the water" in words.locator("#lyricLines").inner_text()
    words.locator("#lyrics .detach").click()
    page.locator("#closeLyrics").tap()
    floating = detach("chat")
    tracks = detach("playlist")
    assert floating.locator("#note").input_value() == "Keep my draft"
    assert tracks.locator("#songs li").count() == 5
    assert floating.locator("#chatLog .transition strong").all_text_contents() == ["Mara", "Mara"]
    if guest:
        floating.locator("#note").fill("Posted from a separate window")
        floating.locator("#submitNote").click()
        floating.locator("#chatLog li").filter(has_text="Posted from a separate window").wait_for(timeout=4500)
        with tracks.expect_download(timeout=5000) as got:
            tracks.locator("#songs li.playing .key").click()
        assert got.value.suggested_filename == "Nightwave - Phosphor _ Échos.mp3"
        got.value.delete()
    floating.locator("#note").fill("Keep my draft")
    floating.locator(".detach").click()
    page.locator("#chat #note").wait_for(timeout=3000)
    tracks.close()
    page.locator("#playlist #songs li").first.wait_for(timeout=3000)
    assert page.locator("#note").input_value() == "Keep my draft"
    assert not page.evaluate("document.querySelector('audio').paused")
    page.locator("#openPlaylist").tap()
    assert page.locator("#chat").is_visible() and not page.locator("#playlist").is_visible()
    page.set_viewport_size({"width": 320, "height": 568})
    page.wait_for_selector("#chat[open]:not(:modal)", timeout=5000)
    page.locator("#openChat").tap()
    page.wait_for_selector("#chat:modal", timeout=5000)
    assert page.locator("#chat #note").input_value() == "Keep my draft"
    assert page.locator("#chat").evaluate("el => el.scrollWidth <= el.clientWidth + 1")
    # A listener's newer post can be visible before the delayed handoff.
    assert page.evaluate("""() => {
        const batch = {instance:'demo', chatVersion:1, chat:[{id:2, name:'Mara', text:'Nice!', time:0}]};
        showChat(batch);
        const listener = document.querySelector('#chatLog li');
        batch.chat.unshift({id:1, name:'Mara', text:'Up next <live>', time:0, song:'Echo', transition:true});
        showChat(batch);
        showChat(batch);
        const rows = document.querySelectorAll('#chatLog li');
        return rows.length === 2 && rows[1] === listener && rows[0].matches('.transition') &&
               rows[0].querySelector('p').textContent === 'Up next <live>' && !rows[0].querySelector('live');
    }""")
    page.keyboard.press("Escape")
    page.wait_for_selector("#chat", state="hidden")
    assert page.locator("#composerHome #note").input_value() == "Keep my draft"
    assert page.evaluate("!document.querySelector('audio').paused")
    assert len([q for q in queries if q.startswith("live.mp3")]) == 1
    assert not errors, errors
    page.locator("#toggle").tap()
    page.close()
    print("PASS responsive panels, drag, pop-outs, drafts and MP3 downloads during playback,", "guest" if guest else "owner")


def set_mode(browser, urls):
    owner,guest = [browser.new_page(viewport={"width":375,"height":800},is_mobile=True,has_touch=True) for _ in urls]
    owner.add_init_script("""{
        const media=navigator.mediaSession;
        const register=media.setActionHandler.bind(media);
        media.setActionHandler=(kind,callback)=>{
            if (kind==='nexttrack') window.hasNext=!!callback;
            register(kind,callback);
        };
    }""")
    try:
        for view,url in zip((owner,guest),urls):
            view.goto(url)
            view.locator("#download:enabled").wait_for(timeout=6000)
        assert guest.locator("#setMode").is_disabled()
        guest.locator("#note").fill("Mara, start the set!")
        guest.locator("#submitNote").tap()
        guest.locator("#inbox",has_text="No credits spent").wait_for(timeout=4500)
        assert guest.locator("#setMode").get_attribute("aria-pressed")=="false"
        owner.locator("#toggle").tap()
        until(owner,"window.hasNext && !byId('nextSong').disabled",12000)
        owner.locator("#note").fill("Mara, can you start the set?")
        owner.locator("#submitNote").tap()
        owner.locator("#setMode[aria-pressed=true]:enabled").wait_for(timeout=5000)
        guest.locator("#setMode[aria-pressed=true]:disabled").wait_for(timeout=5000)
        assert owner.locator("#nextSong").is_disabled()
        assert not owner.evaluate("window.hasNext")
        assert "live set" in owner.locator("#nextSong").get_attribute("title").lower()
        owner.locator("#setMode").tap()
        guest.locator("#setMode[aria-pressed=false]:disabled").wait_for(timeout=5000)
        assert owner.locator("#setMode").get_attribute("aria-pressed")=="false"
        until(owner,"window.hasNext && !byId('nextSong').disabled")
        print("PASS private Next button and Media Session action disabled for a set and restored for radio")
        print("PASS owner can direct the host or tap the button, guest chat never spends, mode is shared")
        guest.locator("#listenerName").fill("Sunset")
        guest.locator('#listenerName[data-claimed="Sunset"]').wait_for(timeout=7000)
        guest.locator("#toggle").tap()
        until(guest, "earning()",16000)
        owner.locator("button#listeners").tap()
        grant=owner.get_by_role("button",name="Give Sunset 10 credits")
        for _ in range(10):
            grant.tap(timeout=4500)
            until(owner,"!document.querySelector('#listenerNames button:disabled')")
        until(guest,"state.credits.balance>=100 && !setButton.disabled")
        before=guest.evaluate("state.credits.balance")
        # Open against a simulated in-progress set. The real server is on
        # radio and must reject this stale successor without spending money.
        guest.evaluate("Object.assign(state,{liveSet:true,canBookSet:true}); setControl(); setButton.click();")
        guest.locator("#endCurrentSet").wait_for(timeout=3000)
        until(guest,"document.querySelectorAll('#setGenreList option').length>2000")
        guest.locator("#setGenre").fill("Neurofunk")
        guest.locator("#setWish").fill("A storm over the ocean with rolling bass")
        guest.locator("#tempoInput").fill("172")
        assert guest.locator("#tempoDialog").evaluate("e=>e.scrollWidth<=e.clientWidth+1 && e.getBoundingClientRect().bottom<=innerHeight")
        if os.environ.get("NIGHTWAVE_SET_PREVIEW"):
            guest.screenshot(path=os.environ["NIGHTWAVE_SET_PREVIEW"])
        guest.locator("#tempoApply").tap()
        guest.locator("#tempoError",has_text="No credits spent").wait_for(timeout=6000)
        assert guest.locator("#setWish").input_value().startswith("A storm")
        guest.locator("#tempoCancel").tap()
        until(guest,"!state.liveSet && !setButton.disabled")
        guest.locator("#setMode").tap()
        assert not guest.locator("#endCurrentSet").is_visible()
        guest.locator("#setGenre").fill("MadeupGenre")
        guest.locator("#tempoApply").tap()
        guest.locator("#tempoError",has_text="listed genre").wait_for(timeout=4000)
        guest.locator("#setGenre").fill("Neurofunk")
        guest.locator("#tempoInput").fill("172")
        with guest.expect_request("**/set") as submit:
            guest.locator("#tempoApply").tap()
        assert submit.value.post_data_json==dict(enabled=True,bpm=172,genre="Neurofunk",
            text="A storm over the ocean with rolling bass",follow=False)
        until(guest,"state.setQueued && state.targetBpm===172 && setButton.disabled && !tempoDialog.open")
        assert guest.evaluate("state.credits.balance")==before-100
        guest.locator("#toggle").tap()
        print("PASS funded guest booking, mobile form, stale order, catalogue, opener text and one payment")
    finally:
        owner.close()
        guest.close()


def unique_names(browser, urls):
    private_phone = browser.new_page(viewport={"width":375,"height":812}, is_mobile=True, has_touch=True)
    a = browser.new_page()
    b = browser.new_page(viewport={"width":375,"height":760}, is_mobile=True, has_touch=True)
    try:
        a.goto(urls[0])
        b.goto(urls[1])
        a.locator("#listenerName").fill("River")
        a.locator('#listenerName[data-claimed="River"]').wait_for(timeout=4000)
        private_phone.goto(urls[0])
        private_phone.locator("#listenerName").fill("River")
        private_phone.locator('#listenerName[data-claimed="River"]').wait_for(timeout=4000)
        private_phone.locator("#note").fill("Two devices sharing a name")
        private_phone.locator("#submitNote").tap()
        private_phone.locator("#chatLog li").filter(has_text="Two devices sharing a name").last.wait_for(timeout=5000)
        assert private_phone.locator("#listenerName").input_value() == "River"
        b.locator("#listenerName").fill("river")
        b.locator('#listenerName[data-claimed="river2"]').wait_for(timeout=4000)
        assert b.locator("#listenerName").input_value() == "river2"
        a.reload()
        a.locator('#listenerName[data-claimed="River"]').wait_for(timeout=5000)
        assert a.evaluate("localStorage.getItem('nightwave-private-name')") == "River"
        assert b.evaluate("localStorage.getItem('nightwave-guest-name')") == "river"
        assert not a.evaluate("document.cookie.includes('nightwave-listener')")
        for page in (a,b):
            page.locator("#listenerName").fill("")
            page.locator("#note").fill("Anonymous test")
            page.locator("#submitNote").click()
            page.locator('#listenerName[data-claimed^="Listener"]').wait_for(timeout=4000)
            assert page.locator("#note").input_value() == ""
        assigned = [page.locator("#listenerName").input_value() for page in (a,b)]
        assert all(name.startswith("Listener") and name[8:].isdigit() for name in assigned) and assigned[0]!=assigned[1], assigned
        assert b.locator("#chat[open]").is_visible()
        b.locator("#chatLog li").filter(has_text="Anonymous test").last.wait_for(timeout=4000)
        assert b.locator("#chatLog li").filter(has_text="Anonymous test").locator("strong").all_text_contents()==assigned
        print("PASS shared private nickname on two devices, guest suffix and numbered anonymous names")
    finally:
        private_phone.close()
        a.close()
        b.close()


def magnets(browser, url):
    page = browser.new_page(viewport={"width": 1680, "height": 1200})
    errors = []
    page.on("pageerror", lambda exc: errors.append(str(exc)))
    page.goto(url)
    assert page.locator("#chat[open]").is_visible() and page.locator("#playlist[open]").is_visible()
    page.locator("#chatLog .typed").wait_for(timeout=4000)
    page.locator("#note").fill("Still typing")
    def bounds(selector):
        return page.locator(selector).bounding_box()

    def pull(selector, dx, dy, shift=False, highlight=False):
        start = bounds(selector)
        x, y = start["x"] + 40, start["y"] + 19
        if shift:
            page.keyboard.down("Shift")
        page.mouse.move(x, y)
        page.mouse.down()
        page.mouse.move(x + dx, y + dy, steps=8)
        if highlight:
            assert page.locator(".will-snap").count() == 1
        page.mouse.up()
        if shift:
            page.keyboard.up("Shift")
        assert not errors, errors

    def stack():
        upper, lower = bounds("#chat"), bounds("#playlist")
        assert abs(upper["x"] - lower["x"]) < 1 and abs(upper["y"] + upper["height"] + 8 - lower["y"]) < 1, (upper, lower)

    for panel in ("#chat", "#playlist"):
        grip = bounds(panel + " .bottom")
        x, y = grip["x"]+20, grip["y"]+3
        page.mouse.move(x, y)
        page.mouse.down()
        page.mouse.move(x, y-400, steps=4)
        page.mouse.up()
    a, b = bounds("#chat"), bounds("#playlist")
    pull("#playlist .bar", a["x"]-b["x"]+5, a["height"]+15, highlight=True)
    stack()
    if os.environ.get("NIGHTWAVE_REVIEW"):
        page.screenshot(path=os.path.join(os.environ["NIGHTWAVE_REVIEW"],"magnetic-stack.png"))
    old = bounds("#chat")
    pull("header", 80, 30)
    stack()
    assert abs(bounds("#chat")["x"]-old["x"]-80)<1
    old = bounds("#chat")
    pull("header", 96, 25, shift=True)
    assert bounds("#chat") == old
    pull("#chat .bar", -50, -30)
    stack()
    a, b = bounds("#chat"), bounds("main")
    pull("header", a["x"]+a["width"]+15-b["x"], a["y"]+3-b["y"], highlight=True)
    a, b = bounds("#chat"), bounds("main")
    assert abs(a["x"]+a["width"]+8-b["x"])<1 and abs(a["y"]-b["y"])<1
    pull("header", 51, 23)
    stack()
    assert abs(bounds("#chat")["x"]-a["x"]-51)<1
    assert page.locator("#note").input_value() == "Still typing"
    page.locator("header").dblclick(position={"x":45,"y":18})
    assert page.locator(".placed").count() == 0
    assert not errors, errors
    page.close()
    print("PASS magnetic stack, moving a pair, pulling the player free, reverse docking, draft and layout reset")


def reconnect(browser, url):
    """A short MP3 ends naturally. The next stream represents a recovered station."""
    page = browser.new_page(viewport={"width": 375, "height": 760}, is_mobile=True, has_touch=True)
    errors, streams = [], []
    page.on("pageerror", lambda exc: errors.append(str(exc)))

    def tone(seconds):
        return subprocess.check_output([
            "ffmpeg", "-nostdin", "-v", "error", "-f", "lavfi", "-i", f"sine=frequency=440:sample_rate=48000:d={seconds}",
            "-ac", "2", "-c:a", "libmp3lame", "-b:a", "192k", "-f", "mp3", "pipe:1"
        ])

    short, long = tone(1), tone(30)
    message = ("WOW! Which wave was my favourite? MIDNIGHT WAVE, hands down! " * 5)[:236] + "END!"
    snapshot = dict(title="Live test", length=30, seconds=0, status="Ready", listeners=1, instance="before",
                    studioPost=dict(name="Alex", text=message),
                    studioQueue=[dict(name="Ren",text="Play jazz"),dict(name="Joy",text="@Mara go faster")])
    offline = False

    def stream(route):
        streams.append(route.request.url)
        if offline:
            route.fulfill(status=503, body="")
        else:
            route.fulfill(body=short if len(streams) == 1 else long, content_type="audio/mpeg")

    def status(route):
        if offline:
            route.fulfill(status=503, body="")
        else:
            route.fulfill(json=snapshot)

    page.route("**/live.mp3?*", stream)
    page.route("**/state*", status)
    page.goto(url)
    page.locator("#listeners", has_text="1 listener").wait_for(timeout=3500)
    page.locator("#toggle").tap()
    page.locator("#status", has_text="On air").wait_for(timeout=3500)
    offline = True
    page.locator("#status", has_text="Reconnecting").wait_for(timeout=5000)
    page.wait_for_timeout(2200)
    assert len(streams) == 1 and page.locator("#label").inner_text() == "Pause"
    snapshot.update(stopped=True)
    offline = False
    page.locator("#status", has_text="Waiting for station").wait_for(timeout=4000)
    assert len(streams) == 1
    snapshot.update(stopped=False, listeners=3)
    page.locator("#status", has_text="On air").wait_for(timeout=5000)
    assert len(streams) == 2 and "resume=1" in streams[-1]
    assert page.locator("#listeners").inner_text() == "3 listeners"
    page.locator("#originalNote").wait_for()
    assert page.locator("#studioQueue li b").all_text_contents() == ["Ren","Joy"]
    assert "go faster" in page.locator("#studioQueue").inner_text()
    assert page.evaluate("""getComputedStyle(document.querySelector('#originalNote')).color !== getComputedStyle(document.querySelector('#studioQueue li')).color""")
    assert page.locator("#originalNote").evaluate("""el => {
        if (el.scrollHeight <= el.clientHeight || !el.textContent.endsWith('END!')) return false;
        el.scrollTop = el.scrollHeight;
        return el.scrollTop > 0 && el.scrollWidth <= el.clientWidth+1;
    }""")
    if os.environ.get("NIGHTWAVE_REVIEW"):
        page.screenshot(path=os.path.join(os.environ["NIGHTWAVE_REVIEW"],"web-long-message.png"),full_page=True)
    snapshot.update(instance="restarted", studioPost=dict(name="Alex",text="Back here."))
    page.wait_for_function("document.querySelector('audio').currentSrc.includes('resume=1') && document.querySelector('audio').currentTime > .15")
    page.wait_for_timeout(2400)
    assert len(streams) == 3 and not page.evaluate("document.querySelector('audio').paused"), streams
    assert page.locator("#originalNote").evaluate("el=>el.textContent==='Back here.' && el.scrollTop===0")
    page.locator("#toggle").tap()
    snapshot.update(instance="again")
    page.wait_for_timeout(2300)
    assert len(streams) == 3 and page.locator("#label").inner_text() == "Play"
    offline = True
    page.locator("#toggle").tap()
    page.locator("#status", has_text="Reconnecting").wait_for(timeout=4500)
    page.locator("#toggle").tap()
    offline = False
    page.wait_for_timeout(2600)
    assert len(streams) == 4 and page.locator("#label").inner_text() == "Play"
    assert not errors, errors
    page.close()
    print("PASS end of audio, offline wait, Stop, reconnect, server restart, pause, cancel and listener count")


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
                magnets(chrome, urls[0])
                unique_names(chrome, urls)
                reconnect(chrome, urls[1])
                credit_stream(chrome, urls[1])
                active_roster(chrome,urls)
                owner_shortlist(chrome, urls)
                guest_kick(chrome, urls[1])
                set_mode(chrome,urls)
                chrome.close()
        finally:
            if server.poll() is None:
                server.stdin.write("\n")
                server.stdin.flush()
            assert server.wait(timeout=10) == 0
