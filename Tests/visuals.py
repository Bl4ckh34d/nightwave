"""Compare equal-time renders with different synthetic audio. No station or GPU audio required."""
from pathlib import Path
import argparse
import base64
from playwright.sync_api import sync_playwright

SOURCE = Path(__file__).resolve().parents[1] / "Source"
# Only forward travel changes. A brighter beat or a different palette cannot pass this check.
FLIGHT = """reduced => {
    const v=new NightwaveVisuals(document.createElement('canvas'));
    v.resize.disconnect(); v.draw=()=>{}; v.configure(4,0);
    const fft=new Float32Array(31), pcm=new Float32Array(96);
    const check=(ok,what)=>{if(!ok) throw Error(what);};
    function run(fps,bpm) {
        let tick=0;
        function sample(low,amp,count) {
            const start=v.rush,from=v.glide;
            for(let i=0;i<count;i++){
                const before=v.rush, was=v.glide;
                fft.fill(1); fft.fill(low,0,6); pcm.fill(amp);
                v.frame(fft,pcm,1000+1000*tick/fps,bpm,tick/fps);
                const speed=(v.rush-before)*fps, drift=(v.glide-was)*fps;
                check(speed>0 && speed<=4 && drift>0 && drift<=3,'camera jumped or reversed');
                tick++;
            }
            return [(v.rush-start)*fps/count,(v.glide-from)*fps/count];
        }
        sample(1,.02,2*fps);
        const [calm,slow]=sample(1,.02,fps);
        const [hit,soft]=sample(9,.22,Math.round(fps*.1));
        sample(7,.22,fps);
        const [loud,cruise]=sample(7,.22,fps);
        if(reduced) check(hit<=calm*1.01 && cruise<=slow*1.01,'surges in reduced motion');
        else {
            check(loud>3*calm && cruise>2*slow,'too little quiet/drop contrast');
            check(hit>loud && hit>soft*1.5,'no quick kick response');
        }
        const old=v.rush;
        v.frame(fft,pcm,1000+tick*1000/fps,95,999);
        check(v.rush>old && v.rush-old<=4/fps,'seek changed distance');
        return loud;
    }
    // Same bass hit in a break and in a steady groove should feel different.
    const test=new NightwaveVisuals(document.createElement('canvas'));
    test.resize.disconnect(); test.draw=()=>{}; test.configure(4,0);
    for(let i=0;i<540;i++){
        const loud=i>=180;
        fft.fill(loud?8:0); pcm.fill(loud?.23:0);
        test.frame(fft,pcm,1000+i*1000/60,120,i/60);
        if(reduced) check(!(test.drop || test.build || test.breakdown || test.tone),'section changes in reduced motion');
        else {
            if(i===179) check(test.breakdown>.95 && !test.drop,'silence not detected');
            if(i===191) check(test.drop>.65 && test.breakdown<.4,'no drop after break');
            if(i>400) check(test.drop<.01,'steady bass retriggered a drop');
        }
    }
    const slow=run(60,88), fast=run(60,176), phone=run(30,176);
    if (!reduced) check(fast>slow*1.25,'tempo has no effect');
    check(Math.abs(phone/fast-1)<.05,'phone/desktop pace');
    return true;
}"""

PROBE = """([fallback,sheets]) => {
    const canvas = document.querySelector('canvas');
    const scene = new NightwaveVisuals(canvas, () => .5);
    const gpu = fallback ? null : scene.getGPU();
    if(gpu) gpu.parallel = null;
    scene.dissolve = () => {};
    const realDraw = scene.draw.bind(scene);
    const sheet = document.createElement("canvas");
    sheet.width=1280; sheet.height=1080;
    const brush = sheet.getContext("2d");
    const temp = document.createElement("canvas");
    temp.width=144;temp.height=81;
    const ctx = temp.getContext("2d",{willReadFrequently:true});
    const snapshots = [], results=[];
    const n = fallback ? 24 : 48;

    function drive(type, frames=88) {
        const input = document.createElement("canvas");
        const beat = new NightwaveVisuals(input);
        beat.resize.disconnect();
        beat.draw = () => {};
        const signal = new Float32Array(31), samples = new Float32Array(96);
        for(let f=0; f<frames; f++){
            const last=f===frames-1;
            for(let i=0;i<31;i++){
                let base=3.6+.94*Math.sin(i*1.25+f*.18)+.5*Math.cos(i*.4-f*.12);
                if (type==='silent') base=0;
                if (last && (type==='kick' && i<5 || type==='hat' && i>21 || type==='snare' && i>=7 && i<18))
                    base=9.3;
                signal[i]=base;
            }
            for(let i=0;i<96;i++)samples[i]=type==='silent'?0:
                Math.sin(i*.18+f*.08)*.076 + Math.sin(i*.89-f*.21)*.05;
            beat.frame(signal,samples,100+f*1000/60,128,f/60);
        }
        return beat;
    }
    const states=['steady','kick','snare','hat','silent'].map(type=>drive(type));
    const preview=drive('steady',275);
    function render(id,state) {
        const fields = ['scene','canvas','ctx','gpu','surface','noGL','resize','random','visible','draw','bag','fresh','start','interval','elapsed','dissolve'];
        for (const key in state) if (!fields.includes(key)) scene[key]=state[key];
        scene.scene=id;scene.visible=id;scene.fresh=true;scene.playing=true;
        realDraw();
        ctx.drawImage(scene.surface,0,0,temp.width,temp.height);
        return ctx.getImageData(0,0,temp.width,temp.height).data;
    }
    const difference = (a,b) => a.reduce((d,x,j)=>d+Math.abs(x-b[j]),0)/(a.length*.75);
    for(let i=0;i<n;i++){
        const [flat,kick,snare,hat,silent] = states.map(s=>render(i,s));
        const pic=render(i,preview);
        if(sheets) {
            brush.drawImage(scene.surface,i%4*320,Math.floor(i%24/4)*180,320,180);
            if(i%24===23) snapshots.push(sheet.toDataURL('image/jpeg',.94).split(',')[1]);
        }
        if (!fallback) {
            const quiet=render(i,{...preview,breakdown:.95,build:0,drop:0,tone:.15});
            const drop=render(i,{...preview,breakdown:0,build:.7,drop:.85,tone:.85});
            if (difference(quiet,drop)<.5) throw Error("No section response in "+(i+1));
        }
        const colours=render(i,{...preview,colorBeats:preview.colorBeats+10});
        if(difference(pic,colours)<1.) throw Error("Static palette in "+(i+1));
        if(!fallback){
            const beat=8+4*(i%3);
            const before=render(i,{...preview,colorBeats:beat-.0001});
            const after=render(i,{...preview,colorBeats:beat+.0001});
            if(difference(before,after)>.25) throw Error("Palette jumped in "+(i+1));
        }
        const light=pic.reduce((s,x,j)=>s+(j%4===3?0:x),0)/(pic.length*.75);
        results.push([i+1,scene.surface!==canvas,light,...[kick,snare,hat,silent,pic].map(a=>difference(flat,a))]);
        const flights=fallback ? [3,5,6,19] : [3,5,6,7,9,11,13,16,17,19,20,22,23,26,29,30,32,33,34,35,36,38,41,43,46];
        if(flights.includes(i+1)){
            const shifted=render(i,{...preview,rush:preview.rush+.42,glide:preview.glide+.42});
            if(difference(pic,shifted)<.2) throw Error("No forward motion in "+(i+1));
        }
    }
    return {results,snapshots};
}"""


# Verify the live compositor, including async dispatch and rapid changes.
MORPH = """() => {
    const root = document.querySelector("canvas");
    const scene = new NightwaveVisuals(root);
    scene.resize.disconnect();
    const gpu = scene.getGPU();
    gpu.parallel = null;
    scene.tempo=120; scene.playing=true;
    scene.bands.fill(5); scene.bass=.45; scene.mid=.33; scene.high=.29; scene.volume=.41;
    const gl=gpu.gl;
    function take(id,ms) {
        scene.scene=id; scene.last=ms; scene.fresh=true;
        scene.draw();
        if (scene.surface!==gpu.surface || gl.getError()!==gl.NO_ERROR) throw Error("WebGL dropped");
        const b=new Uint8Array(4*gpu.surface.width*gpu.surface.height);
        gl.readPixels(0,0,gpu.surface.width,gpu.surface.height,gl.RGBA,gl.UNSIGNED_BYTE,b);
        return b;
    }
    const dist=(a,b)=>a.reduce((sum,x,i)=>sum+Math.abs(x-b[i]),0)*4/(3*a.length);
    const before=take(0,100);
    const start=take(2,200);
    if (!gpu.morph || dist(before,start)>1) throw Error("cut at start");
    const half=take(2,1200);
    const end=take(2,2250);
    const blend=before.map((x,i)=>(x+end[i])/2);
    if (gpu.morph || dist(half,before)<5 || dist(half,end)<5 || dist(half,blend)<4 || dist(end,take(2,2320))>1)
        throw Error("frozen, linear or incomplete morph");
    gpu.order=[];
    const modes=[];
    for(let n=0;n<48;n++) {
        take(n,2400+n*700);
        take(n,2790+n*700);
        modes.push(gpu.morph?.mode);
    }
    if(new Set(modes).size!==16 || modes.some((m,i)=>m===modes[i-1]) ||
       modes.some((m,i)=>modes.filter(v=>v===m).length!==3)) throw Error("morph rotation");
    root.style.width='180px';root.style.height='320px';
    take(3,36500);take(7,36600);take(7,37500);take(7,39500);
    if(gpu.morph || gl.getError()!==gl.NO_ERROR) throw Error("unfinished portrait change");
    return true;
}"""


def run():
    parser=argparse.ArgumentParser()
    parser.add_argument("--sheets",type=Path,help="Write the settings thumbnails to this folder")
    parser.add_argument("--fallback",action="store_true")
    parser.add_argument("--report",action="store_true")
    opts=parser.parse_args()
    errors=[]
    with sync_playwright() as p:
        browser=p.chromium.launch()
        page=browser.new_page()
        page.on("pageerror",lambda err:errors.append(str(err)))
        page.on("console",lambda msg:errors.append(msg.text[:500]) if msg.text.startswith("Visual ") else None)
        page.set_content('<canvas style="width:320px;height:180px"></canvas>')
        if opts.fallback:
            page.evaluate("""() => {const get=HTMLCanvasElement.prototype.getContext;
                HTMLCanvasElement.prototype.getContext=function(k,...a){
                    return k==='webgl2'?null:get.call(this,k,...a);};}""")
        for module in ("Shaders.js","Visuals.js"):
            page.add_script_tag(path=str(SOURCE/module))
        assert page.evaluate(FLIGHT,False)
        page.emulate_media(reduced_motion="reduce")
        assert page.evaluate(FLIGHT,True)
        page.emulate_media(reduced_motion="no-preference")
        print("PASS continuous camera travel, kick, sustained bass, tempo, seek, 30/60 fps and reduced motion")
        report=page.evaluate(PROBE,[opts.fallback,bool(opts.sheets)])
        if not opts.fallback:
            page.set_content('<canvas style="width:208px;height:117px"></canvas>')
            assert page.evaluate(MORPH)
            print("PASS 16 shuffled nonlinear WebGL morphs, endpoints, 48 rapid changes and portrait resize")
        browser.close()
    assert not errors, errors
    if opts.sheets:
        opts.sheets.mkdir(exist_ok=True)
        for name,content in zip(["visuals.jpg","shaders.jpg"],report["snapshots"]):
            (opts.sheets/name).write_bytes(base64.b64decode(content))
    bad=[]
    for num,gpu,level,low,mid,top,silence,change in report["results"]:
        if opts.report:
            print(f"{num:2} {'GL' if gpu else '2D'} {level:4.1f} kick {low:.2f} mid {mid:.2f} high {top:.2f} silence {silence:.2f} time {change:.2f}")
        if gpu==opts.fallback or not 5<level<192 or min(low,mid,top)<.4 or silence<2 or change<4:
            bad.append((num,round(level),*[round(d,2) for d in (low,mid,top,silence,change)]))
    assert not bad, bad
    print("PASS",len(report["results"]),"scenes with independent bass, mid, treble and silence, and evolving motion")


if __name__ == "__main__":
    run()
