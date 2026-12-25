"""Compare equal-time renders with different synthetic audio. No station or GPU audio required."""
from pathlib import Path
import argparse
import base64
from playwright.sync_api import sync_playwright

SOURCE = Path(__file__).resolve().parents[1] / "Source"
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
        const light=pic.reduce((s,x,j)=>s+(j%4===3?0:x),0)/(pic.length*.75);
        results.push([i+1,scene.surface!==canvas,light,...[kick,snare,hat,silent,pic].map(a=>difference(flat,a))]);
    }
    return {results,snapshots};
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
        report=page.evaluate(PROBE,[opts.fallback,bool(opts.sheets)])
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
