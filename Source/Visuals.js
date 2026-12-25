// Shared, offline canvas renderer. Frames come from the local output on each
// device so the phone's MP3 buffer is already accounted for. No audio output.
class NightwaveVisuals {
    constructor(canvas, random = Math.random) {
        this.canvas = canvas;
        this.mobile=matchMedia('(pointer:coarse)').matches;
        this.ctx = canvas.getContext('2d', {alpha:false});
        this.random = random;
        this.time = 0;
        this.phase = 0;
        this.bass = this.mid = this.high = this.kick = 0;
        this.raw = new Float32Array(31);
        this.floor = new Float32Array(31);
        this.floor.fill(.32);
        this.history = new Uint8Array(31*64);
        this.strike = this.drive = this.shimmer = this.sinceTick = 0;
        this.rush = this.glide = this.rushSpeed = this.glideSpeed = 0;
        this.reducedMotion = matchMedia('(prefers-reduced-motion: reduce)');
        this.colorBeats = this.heat = this.flares = 0;
        this.build = this.drop = this.burst = this.breakdown = this.tone = 0;
        this.shortPower = this.barPower = this.longPower = this.triggerLock = this.analysisAge = 0;
        this.age = 8;
        this.offset = this.beat = this.snap = this.volume = this.pulse = 0;
        this.onset = -1;
        this.bands = new Float32Array(31);
        this.wave = new Float32Array(96);
        this.bag = [];
        this.configure(0,30);
        this.draw();
        this.resize = new ResizeObserver(() => {
            // A paused or throttled window still needs an immediate native-size image.
            this.fade?.remove(); this.fade=null; this.fresh=true;
            this.draw();
        });
        this.resize.observe(canvas);
    }
    pixelScale(width,height,edge=8192) {
        const cap=this.mobile ? 1440*3200 : 4096*2160;
        return Math.min(devicePixelRatio||1,edge/Math.max(width,height),Math.sqrt(cap/(width*height)));
    }
    configure(index,seconds) {
        if (this.start === index && this.interval === seconds) return;
        this.start = this.scene = index;
        this.interval = seconds;
        this.elapsed = 0;
        this.bag.length = 0;
        this.fresh = true;
        if (!this.playing) this.draw();
    }
    prepareNext() {
        if (this.bag.length || !this.interval) return;
        const count=this.noGL ? 24 : 48;
        for(let i=0;i<count;i++) if(i!==this.scene) this.bag.push(i);
        for(let i=this.bag.length-1;i>0;i--){
            const j=Math.floor(this.random()*(i+1));
            [this.bag[j],this.bag[i]]=[this.bag[i],this.bag[j]];
        }
    }
    advance(dt) {
        if (!this.interval) return;
        this.elapsed+=dt;
        if(this.elapsed<this.interval-1.4) return;
        this.prepareNext();
        const next=this.bag[this.bag.length-1];
        // Link the next GPU program ahead of the switch, on devices that
        // support async compilation. The old scene stays visible until ready.
        if (!this.noGL) {
            const gpu=this.getGPU();
            if (gpu?.parallel) gpu.prepare(next);
        }
        if (this.elapsed<this.interval) return;
        this.elapsed%=this.interval;
        this.scene=this.bag.pop();
        this.fresh=true;
    }
    getGPU() {
        if(!this.gpu && !this.noGL) {
            try { this.gpu=new NightwaveShaders(this.canvas); }
            catch { this.noGL=true; }
        }
        return this.gpu;
    }
    get surface() {
        return this.gpu?.surface.style.display==='block' ? this.gpu.surface : this.canvas;
    }
    stop() {
        this.playing = false;
        this.last = 0;
        if(this.raf) cancelAnimationFrame(this.raf);
        this.raf=this.due=0;
    }
    // WPF sends only one outstanding analysis packet. Interpolate its clock
    // locally on the WebView's animation frames, never queue up GPU draws.
    feed(bands,wave,tempo,position) {
        this.packet={bands,wave,tempo,position,at:performance.now()};
        if (this.raf || document.hidden) return;
        const loop=now=>{
            const p=this.packet, age=Math.max(0,now-p.at);
            if (document.hidden || age>260) { this.stop(); return; }
            this.raf=requestAnimationFrame(loop);
            if (this.due && now<this.due-.25) return;
            const period=1000/(this.noGL || this.mobile ? 30 : 60);
            this.due=Math.max(now,(this.due||now)+period);
            this.frame(p.bands,p.wave,now,p.tempo,p.position+age*.001);
        };
        this.raf=requestAnimationFrame(loop);
    }
    frame(bands,wave,now=performance.now(),tempo=120,position=NaN) {
        if (document.hidden) { this.stop(); return; }
        const dt = this.last ? Math.min(.15, Math.max(.001,(now-this.last)/1000)) : .041;
        this.last = now;
        this.playing = true;
        this.advance(dt);
        this.wave.set(wave);
        // Adapt each bin to its local noise floor. Keep absolute energy as
        // well, so a rest stays dark and sustained notes retain their weight.
        let low=0,mid=0,high=0,transient=0,body=0,treble=0,power=0;
        const decay=Math.exp(-dt*10), follow=1-Math.exp(-dt*.95);
        for(let i=0;i<31;i++){
            const x=Math.max(0,Math.min(1,bands[i]*.1));
            const rise=Math.max(0,x-this.raw[i]-.012);
            this.raw[i]=x;
            this.floor[i]+=(x-this.floor[i])*follow;
            const y=Math.min(1,.65*x+.35*x/(.32+this.floor[i])+Math.max(0,x-this.floor[i])*.47);
            this.bands[i]=Math.max(10*y,this.bands[i]*decay);
            if (i<6) {low+=y*y; transient+=rise;}
            else if (i<20) {mid+=y*y; body+=rise;}
            else {high+=y*y; treble+=rise;}
        }
        // One two-second spectrogram shared by every preset, even during
        // shuffle. Decouple row spacing from device refresh rate.
        this.sinceTick+=dt;
        const rows=Math.floor(this.sinceTick*32);
        if(rows){
            this.history.copyWithin(31*rows,0);
            this.sinceTick-=rows/32;
        }
        for(let i=0;i<31;i++) this.history[i]=Math.round(25.5*this.bands[i]);
        for(let i=1;i<rows;i++) this.history.copyWithin(i*31,0,31);
        for(let i=0;i<wave.length;i++)power+=wave[i]*wave[i];
        const amp=Math.min(1,Math.sqrt(power/wave.length)*3.7);
        const lowNow=Math.sqrt(low/6), bright=Math.sqrt(high/11);
        const smooth=(x,y)=>x+(y-x)*(1-Math.exp(-dt*(y>x?27:7)));
        this.volume=smooth(this.volume,amp);
        this.bass=smooth(this.bass,lowNow);
        this.mid=smooth(this.mid,Math.sqrt(mid/14));
        this.high=smooth(this.high,bright);
        // Spectral flux catches sharp attacks that are shorter than a beat.
        // Three exponential releases keep movement smooth between FFT packets.
        const kick=Math.min(1,transient*1.06);
        this.age=kick>.44 && this.age>.16 ? 0 : Math.min(8,this.age+dt);
        this.kick=Math.max(this.kick*Math.exp(-dt*8.5),kick);
        this.strike=Math.max(this.strike*Math.exp(-dt*10),Math.min(1,body*.57));
        this.snap=Math.max(this.snap*Math.exp(-dt*14),Math.min(1,treble*.71));
        // Tempo predicts the next pulse. Bass onsets correct small offsets
        // between the requested bar grid and what the generator really played.
        const hz=Math.max(40,Math.min(260,tempo||120))/60;
        const cursor=Number.isFinite(position) ? position : (this.cursor||0)+dt;
        if (this.tempo!==tempo || Math.abs(cursor-(this.cursor??cursor))>.36) {
            this.offset=0; this.onset=-1;
        }
        this.cursor=cursor; this.tempo=tempo;
        const grid=cursor*hz;
        if (transient>.58 && lowNow>.26 && cursor-this.onset>.62/hz) {
            const error=grid+this.offset-Math.round(grid+this.offset);
            if (Math.abs(error)<.34) this.offset-=.26*error;
            this.onset=cursor;
        }
        this.beat=grid+this.offset;
        this.pulse=Math.max(this.kick,Math.exp(-6*(this.beat-Math.floor(this.beat)))*Math.min(1,this.volume+this.bass));
        this.phase+=dt*(.27+hz*.19+.36*this.volume+.43*this.bass+.79*this.kick);
        this.drive+=dt*(.19+.16*hz+.79*this.bass+1.6*this.kick);
        this.analyzeSection(dt,hz,lowNow,amp,bright);
        this.advanceFlight(dt,hz,lowNow,amp);
        this.shimmer+=dt*(.3+.85*this.high+1.7*this.snap+.38*this.strike);
        // Keep a continuous phrase clock through seeks and tempo changes.
        // A sustained change of instrumentation shifts the light between accents.
        if (!this.reducedMotion.matches) {
            this.colorBeats+=dt*hz;
            this.heat+=(this.bass-this.high-.26*this.mid-this.heat)*(1-Math.exp(-dt*2.2));
            const light=Math.min(1,.51*this.snap+.53*this.strike+.43*this.pulse);
            this.flares+=(light-this.flares)*(1-Math.exp(-dt*(light>this.flares?19:5)));
        }
        this.time+=dt;
        this.draw();
    }
    // Compare a short accent with the surrounding bars. The same kick can
    // launch a new scene after a break and leave a steady groove alone.
    analyzeSection(dt,hz,low,amp,bright) {
        const clip=x=>Math.min(1,Math.max(0,x));
        const follow=(from,to,rate)=>from+(to-from)*(1-Math.exp(-dt*rate));
        const power=.46*amp+.34*low+.12*this.mid+.08*bright;
        if (this.analysisAge===0) this.shortPower=this.barPower=this.longPower=power;
        this.analysisAge+=dt;
        this.shortPower=follow(this.shortPower,power,18);
        this.barPower=follow(this.barPower,power,hz*.56);
        this.longPower=follow(this.longPower,power,hz*.079);
        const quiet=clip((.46-this.barPower)*3.2+1.32*(this.longPower-this.barPower));
        const brightness=clip(.47+1.1*(bright-low)+.31*(this.snap-this.kick));
        const lift=clip(3.9*(this.barPower-this.longPower)+
            .75*bright+.51*this.snap+.28*this.strike-.57*low-.085);
        this.triggerLock=Math.max(0,this.triggerLock-dt*hz);
        const rise=this.shortPower-Math.max(this.barPower,this.longPower*.87);
        const hit=this.analysisAge>2 && !this.triggerLock && this.shortPower>.51 &&
            rise>.146 && low>.38 && (this.kick>.22 || rise>.235);
        if(hit) this.triggerLock=8;
        const still=this.reducedMotion.matches;
        // Ease the leading edge so a large drop can move geometry without teleporting it.
        this.burst=still ? 0 : hit ? clip(.48+rise*2) : this.burst*Math.exp(-dt*1.87);
        this.drop=still ? 0 : follow(this.drop,this.burst,38);
        const rest=quiet*(1-clip(1.6*this.drop));
        this.breakdown=follow(this.breakdown,still?0:rest,rest>this.breakdown?2.3:10);
        this.tone=follow(this.tone,still?0:brightness,4.5);
        this.build=follow(this.build,still?0:lift*(1-this.drop),this.drop>.36?10:1.85);
    }
    // Integrate distance, never multiply the playhead by a changing speed.
    // Both cameras in a morph share the same two continuous flight paths.
    advanceFlight(dt,hz,lowNow,amp) {
        const pace=Math.min(1.38,Math.max(.64,Math.pow(hz*.5,.68)));
        const load=.58*this.bass+.42*this.volume;
        // Accents in quiet material should stay small. Let a real kick hit
        // immediately, even when the low-frequency envelope is still rising.
        const attack=Math.min(1,.77*lowNow+.56*amp);
        const kick=attack*this.kick*this.kick;
        const pulse=this.pulse*load;
        const power=load*load;
        const rush=Math.min(3.65,.115+pace*(1.64*power+.52*pulse+3.8*kick));
        const glide=Math.min(2.48,.18+pace*(1.86*power+.32*load+.21*pulse+.48*kick));
        const calm=this.reducedMotion.matches;
        const before=this.rushSpeed, drift=this.glideSpeed;
        const target=calm ? .18 : rush, cruise=calm ? .16 : glide;
        this.rushSpeed+=(target-before)*(1-Math.exp(-dt*(target>before?51:12)));
        this.glideSpeed+=(cruise-drift)*(1-Math.exp(-dt*(cruise>drift?9:4)));
        this.rush+=dt*.5*(before+this.rushSpeed);
        this.glide+=dt*.5*(drift+this.glideSpeed);
    }
    // Canvas fallback only. WebGL transforms two live scenes in its compositor.
    dissolve() {
        if (!this.playing || this.visible===undefined) return;
        const old=this.surface;
        const mix=document.createElement('canvas');
        mix.width=old.width; mix.height=old.height;
        mix.getContext('2d').drawImage(old,0,0);
        mix.style.cssText='position:absolute;inset:0;display:block;width:100%;height:100%;pointer-events:none';
        mix.setAttribute('aria-hidden','true');
        (this.gpu?.surface || this.canvas).after(mix);
        this.fade?.remove();
        this.fade=mix;
        const anim=mix.animate([{opacity:1,transform:'scale(1) rotate(0deg)'},
            {opacity:.78,transform:'scale(1.24) rotate(4deg)',offset:.42},
            {opacity:0,transform:'scale(1.8) rotate(9deg)'}],
            {duration:120000/Math.min(180,Math.max(75,this.tempo||120)),easing:'ease-in-out',fill:'forwards'});
        anim.onfinish=()=>{mix.remove();if(this.fade===mix)this.fade=null;};
    }
    draw() {
        const c=this.ctx, canvas=this.canvas, width=canvas.clientWidth, height=canvas.clientHeight;
        if (!width || !height) return;
        const gpu=this.getGPU(), now=this.last||0;
        const change=this.visible!==undefined && this.visible!==this.scene;
        if (gpu?.render(this.scene,this,width,height,now,!this.playing,change)) {
            this.visible=gpu.lastId;
            this.fresh=false;
            return;
        }
        if(change) {
            if(this.surface!==canvas) gpu.showLast();
            this.dissolve();
        }
        this.visible=this.scene;
        this.gpu?.hide();
        const ratio=this.pixelScale(width,height);
        const W=Math.max(1,Math.round(width*ratio)), H=Math.max(1,Math.round(height*ratio));
        if (canvas.width!==W || canvas.height!==H) {
            canvas.width=W; canvas.height=H; this.fresh=true;
        }
        const R=Math.min(W,H)/2, X=W/(2*R), Y=H/(2*R);
        const {sin,cos,pow,abs,sqrt,floor,PI}=Math, tau=PI*2;
        const id=this.scene%24, t=this.phase+1.61, clock=this.time, b=this.bass, m=Math.min(1,this.mid+.39*this.strike), h=Math.min(1,this.high+.38*this.snap), k=this.pulse;
        const level=i=>this.bands[Math.abs(i|0)%31]*.1;
        const wave=i=>this.wave[Math.abs(i|0)%96] || 0;
        const frac=x=>x-floor(x), rand=n=>frac(sin(n*13.143+14.22)*48319.8);
        const hue=[169,31,323,157,199,272,183,336,198,9,169,35,212,26,272,351,182,194,152,163,323,195,24,146][id]+
            11.7*this.colorBeats+42*this.heat+26*this.flares;
        const col=(shift,light=60,a=1)=>'hsla('+(hue+shift)+',100%,'+light+'%,'+a+')';
        const point=(x,y,r,ink)=>{
            c.fillStyle=ink; c.beginPath(); c.arc(x,y,r,0,tau); c.fill();
        };
        const glow=(x,y,r,ink)=>{
            const g=c.createRadialGradient(x,y,0,x,y,r);
            g.addColorStop(0,ink); g.addColorStop(1,'transparent');
            c.fillStyle=g; c.fillRect(x-r,y-r,2*r,2*r);
        };
        const stroke=(ink,size=.006)=>{
            c.strokeStyle=ink; c.lineWidth=Math.max(.7/R,size); c.stroke();
        };
        const trace=(count,pos,ink,size,halo=0)=>{
            c.beginPath();
            for(let j=0;j<=count;j++){
                const [x,y]=pos(j/count,j);
                if (!j) c.moveTo(x,y); else c.lineTo(x,y);
            }
            if (halo) {
                c.globalAlpha=halo;
                stroke(ink,size*5);
                c.globalAlpha=1;
            }
            stroke(ink,size);
        };
        const polar=(a,r)=>[cos(a)*r,sin(a)*r];
        const stars=(count=135)=>{
            for(let j=0;j<count;j++) {
                const x=(rand(j)-.5)*2*X, y=(rand(j+744)-.5)*2*Y;
                const shine=.5+.5*sin(t*1.3+12*j);
                point(x,y,(.0015+.004*rand(j+93))*(1+h),col(j%90,80,.17+shine*.68));
            }
        };
        c.setTransform(R,0,0,R,W/2,H/2);
        c.globalCompositeOperation='source-over';
        c.globalAlpha=1;
        c.lineJoin=c.lineCap='round';
        // Feed back the previous frame with a beat-dependent zoom and twist.
        // The raster budget stays bounded even when the display is maximized.
        const still=this.fresh || !this.playing;
        if (!still) {
            const zoom=1.007+b*.01+k*.023+this.volume*.006;
            c.save(); c.scale(zoom,zoom);
            c.rotate(.006*sin(t*.47+id)+k*.007);
            c.drawImage(canvas,-X,-Y,X*2,Y*2);
            c.restore();
        }
        c.fillStyle=still?'#03080f':'rgba(3,8,15,'+([1,2,9,13,16,19,22].includes(id)?.55:.218)+')';
        c.fillRect(-X,-Y,X*2,Y*2);
        this.fresh=false;
        c.globalCompositeOperation='lighter';
        c.save();
        glow(0,0,1.28+b*.4,col(12,32,still?.17:.028+.031*this.volume));
        // Canvas fallback for devices without WebGL. Filaments follow the
        // real spectrum with a different winding and palette for each scene.
        c.rotate(.018*sin(id+t)*m);
        for(let layer=0;layer<3;layer++){
            const f=layer/3;
            trace(156,(u,i)=>{
                const a=tau*u+.7*f+.047*this.drive;
                const radius=.45+.44*f+.16*cos((id%7+3)*a+t*.41)+.14*b+.08*k
                    +.17*level(30-30*abs(2*u-1))+.28*m*sin(3*a-t+f)+.08*wave(i);
                return [cos(a)*radius*X,sin(a)*radius*Y];
            },col(layer*55+id*12,55+h*20,.16+.15*h),.002+.004*h,.3);
        }
        for(let i=0;i<132;i++){
            const z=frac(rand(i*8)+.09*this.drive), a=tau*rand(i+1)+.09*this.shimmer+z*id*.13;
            const d=(z*z*1.48+.09)*(.94+.1*k);
            point(X*cos(a)*d,Y*sin(a)*d,.001+z*.005*(1+h),col(i%118-50,76,z*(1-z)*(.65+1.65*h)));
        }
        switch(id) {
        case 0: { // Solar Bloom: winding interference petals around a hot core.
            stars(180);
            for(let j=0;j<26;j++) {
                const f=j/25;
                trace(360,(u,i)=>{
                    const a=u*tau, lobe=cos(6*a+t*.38+f*1.8);
                    const r=.44+.17*f+.21*lobe+.081*sin(12*a-t+f*4)+.12*b+.17*k+.04*level(30*f);
                    return polar(a+t*.21+.08*sin(a*6-t)+.01*wave(i),r);
                },col(-131*f+15*sin(t),55+24*f,.23+.27*abs(cos(f*PI))),.0038,j%6?0:.12);
            }
            for(let j=0;j<72;j++){
                const a=j*tau/72+t*.14, r=.25+.59*rand(j)+.28*level(j);
                const [x,y]=polar(a,r);
                point(x,y,.005+.006*level(j),col(-130,84,.8));
            }
            glow(0,0,.34+k*.24,col(-122,50,.52)); break;
        }
        case 1: { // Event Horizon: front of the accretion disc crosses the shadow.
            stars(220);
            c.rotate(-.24+.1*sin(t*.3));
            glow(0,0,.93,col(-12,52,.4));
            for(let j=0;j<22;j++) {
                const r=.44+.011*j+.035*b;
                trace(112,u=>polar(tau*u,r*(1+.012*sin(tau*5*u+j+t))),col(5-j,62,.23),.006);
            }
            c.globalCompositeOperation='source-over';
            point(0,0,.44+.035*b,'#020309');
            c.globalCompositeOperation='lighter';
            for(let j=0;j<66;j++) {
                const r=.59+1.56*rand(j), a=rand(j+4)*tau+t*(2.5/r);
                trace(64,u=>{
                    const p=a+u*2.8, x=r*cos(p), y=.18*r*sin(p);
                    return [x,y-(sin(p)<0?.61*pow(Math.max(0,1-abs(x)/.86),2):-.10)*(.93+.17*b)+.017*level(j)];
                },col(-j*.52,55+rand(j+7)*33,.34),.004+.007*rand(j+2));
            }
            break;
        }
        case 2: { // Vector Peaks: a perspective terrain built from the FFT.
            stars();
            glow(0,-.29,.78,col(51,50,.52));
            for (let j=0;j<21;j++) {
                const y=(j/21-.5)*2, half=sqrt(1-y*y)*(.33+.07*b);
                c.fillStyle=col(72-3*j,64,.78); c.fillRect(-half,-.35+y*.36,half*2,.032-j*.00075);
            }
            const terrain=(i,z)=>{
                const x=(i-21)*.106;
                const y=.08+.94*z-(.2+level(i)*.48)*abs(x)*(.4+.27*sin(3*x+3*z+t)+.18*cos(17*z-t));
                return [x*(.96+z)*X,y];
            };
            for(let j=0;j<29;j++){
                const depth=pow((j+frac(3*this.glide))/28,2);
                trace(42,(_,i)=>terrain(i,depth),col(18-127*depth,57,.38+depth*.42),.005);
            }
            for(let i=0;i<43;i++) trace(30,u=>terrain(i,u*u),col(-92,58,.35),.004);
            break;
        }
        case 3: { // Aurora: many strands gather into magnetic curtains.
            stars(180);
            for(let j=0;j<94;j++){
                const z=j/94;
                trace(90,(u,i)=>{
                    const x=u*2-1;
                    return [x*X,.38*sin(4*x+t+z)+.15*sin(7*x-t)+.05*cos(13*x+t*2+z*4)+
                        (.74+.46*level(i/3))*(z-.5)+.04*wave(i)];
                },col(99*z-20+20*sin(t),52,.055+.23*pow(1-z,6)),.013);
            }
            break;
        }
        case 4: { // Hyperspace: a moving vanishing point with streaking stars.
            const x=.43*sin(t*.7), y=.29*cos(t*.77);
            glow(x,y,.6,col(10,72,.28));
            for(let j=0;j<540;j++){
                const a=rand(j)*tau+t*.15, z=frac(this.rush*.34+rand(j+900)), r=2.4*z*z*z;
                const tail=r*(1.12+.19*b+.55*k)+.005;
                c.beginPath(); c.moveTo(x+X*cos(a)*r,y+Y*sin(a)*r);
                c.lineTo(x+X*cos(a+.012)*tail,y+Y*sin(a+.012)*tail);
                stroke(col(105*rand(j+44)-16,50+32*z,z*.91),.001+.007*z*z);
            }
            break;
        }
        case 5: { // Prism Tunnel: independently twisting wireframe portals.
            for(let j=0;j<36;j++){
                const z=(j+frac(this.rush*2))/36, a=t*.36+z*2.4+sin(t+z*6)*.46;
                const radius=.045*pow(48,z)*(1+.1*b+.12*k);
                trace(6,u=>[.37*sin(t+z*4)+radius*cos(a+tau*u),.25*cos(t*.7+z*4)+radius*sin(a+tau*u)],
                    col(z*142,55+z*17,.23+z*.62),.005+.006*z,j%4?0:.18);
            }
            break;
        }
        case 6: { // Jellyfish: a contracting translucent bell with trailing tentacles.
            stars(70); c.translate(.31*sin(t*.58),-.19+.11*sin(2*t));
            const bell=.58+.14*b+.06*sin(3*t);
            for(let j=0;j<54;j++){
                const x=j/53-.5;
                trace(84,u=>[x*bell*1.7+u*(.18*sin(7*u+t+x*9)+.09*cos(u*13-t*2+x*5)),
                    u*(1.26+.3*rand(j)+.3*level(j))+.07*cos(x*17+t)],col(88*rand(j),67,.28),.004);
            }
            for(let j=0;j<28;j++){
                const z=j/28;
                trace(84,u=>[bell*cos(PI*u),-(.54-.5*z)*sin(PI*u)+.06*sin(u*PI*12+t)*z],
                    col(z*95,65,.35),.007);
            }
            glow(0,-.24,.66,col(6,58,.27)); break;
        }
        case 7: { // Double Helix
            c.rotate(-.32+.1*sin(t*.5));
            const strand=(x,side)=>{
                const a=4.6*x+t*1.6+side*PI;
                return [x,cos(a)*(.34+.13*b)+.08*sin(x+t)];
            };
            for(let j=0;j<94;j++){
                const x=(j/94-.5)*5;
                trace(1,u=>strand(x,u),col(64,63,.42),.006+.012*level(j));
                for(let s=0;s<2;s++) {
                    const [xx,y]=strand(x,s);
                    point(xx,y,.012+.013*level(j),col(s*190,76,.9));
                }
            }
            for(let s=0;s<2;s++) trace(340,u=>strand((u-.5)*5,s),col(s*190,59,.83),.014,.15);
            break;
        }
        case 8: { // Crystal Garden: recursive ice needles with jointed branches.
            stars();
            const branch=(x,y,a,d,len)=>{
                const xx=x+len*cos(a), yy=y+len*sin(a);
                c.beginPath(); c.moveTo(x,y); c.lineTo(xx,yy);
                stroke(col(14*d,80-d*5,.66),.002+d*.0022);
                if(d===0){ point(xx,yy,.007+.005*h,col(-24,77,.82)); return; }
                const bend=.64+.24*sin(t+d)+.22*m;
                for(const dir of [-1,1]) branch(xx,yy,a+bend*dir,d-1,len*.62);
                if(d>2) branch(xx,yy,a,d-1,len*.72);
            };
            for(let i=0;i<8;i++) branch(0,0,i*PI/4+t*.13,5,.31+.076*b+.05*k);
            glow(0,0,.56,col(38,45,.37)); break;
        }
        case 9: { // Lava Lamp: overlapping inverse-distance fields and contour lines.
            const tile=this.tile || (this.tile=document.createElement('canvas'));
            const nx=192, ny=Math.max(64,Math.round(148*Y/X));
            if (tile.width!==nx || tile.height!==ny) { tile.width=nx; tile.height=ny; this.pixels=null; }
            const tc=tile.getContext('2d');
            const pixels=this.pixels || (this.pixels=tc.createImageData(nx,ny));
            // This scene writes pixels directly. Mix its three inks once per frame.
            const ink=(offset)=>[0,120,240].map(channel=>{
                const l=.5+.5*cos((hue+offset-channel)*PI/180);
                return .04+.96*l*l;
            });
            const molten=ink(-9), rim=ink(48+37*this.flares), shadow=ink(-102);
            const blobs=Array.from({length:7},(_,j)=>[.79*sin(j*17+t*.51),.76*cos(j*33+t*.67),.033+.026*level(j*4)]);
            for(let y=0,p=0;y<ny;y++) for(let x=0;x<nx;x++){
                let value=0;
                for(let j=0;j<blobs.length;j++) {
                    const blob=blobs[j], dx=(x/nx*2-1-blob[0])*X, dy=(y/ny*2-1-blob[1])*Y;
                    value+=blob[2]/(.008+dx*dx+dy*dy);
                }
                const edge=1/(1+500*(value-.74)**2), v=Math.min(1,value), heat=Math.max(0,value-.75);
                const body=208*v*v, sheen=149*edge+76*heat, haze=88*sin(v*PI)**3;
                for(let ch=0;ch<3;ch++)
                    pixels.data[p++]=5+body*molten[ch]+sheen*rim[ch]+haze*shadow[ch]+24*heat;
                pixels.data[p++]=255;
            }
            tc.putImageData(pixels,0,0);
            c.globalCompositeOperation='source-over';
            c.drawImage(tile,-X,-Y,X*2,Y*2);
            break;
        }
        case 10: { // Arc Reactor: banked readouts and rotary shutters.
            for(let j=0;j<12;j++){
                const r=.17+.059*j+.022*sin(t+j)+.04*b;
                const count=4+(j%4)*6;
                for(let i=0;i<count;i++){
                    const a=tau*i/count+t*(j%2?1:-1)*(.23+.05*j);
                    const end=a+(tau/count)*(.2+.65*level(i+j)+.12*cos(t+j));
                    c.beginPath(); c.arc(0,0,r,a,end);
                    stroke(col(j%3?10:-126,55+16*level(j),.62),.009+.019*(j%2));
                }
            }
            for(let j=0;j<124;j++){
                const a=tau*j/124;
                trace(1,u=>polar(a,.9+u*(.04+.21*level(j/4))),col(-130,74,.8),.006);
            }
            glow(0,0,.31+k*.25,col(12,58,.68)); break;
        }
        case 11: { // Torus Knot: a 3D trefoil ribbon with depth projection.
            stars();
            const tilt=t*.47, twist=t*.29;
            c.rotate(twist);
            for(let j=0;j<25;j++) {
                const f=j/25;
                trace(300,(u,i)=>{
                    const a=tau*u,r=.47+.13*b+.244*cos(3*a+f*.74+t*.2)+.025*wave(i);
                    const x=r*cos(2*a), y=r*sin(2*a), z=.36*sin(3*a+f*.7+t*.2);
                    const perspective=1/(1+.41*(y*sin(tilt)+z*cos(tilt)));
                    return [x*perspective,(y*cos(tilt)-z*sin(tilt))*perspective];
                },col(-f*149,66,.39),.005);
            }
            break;
        }
        case 12: { // Spiral Galaxy: differential rotation and dust lanes.
            stars(240);
            c.rotate(-.31+.13*sin(t*.3));
            glow(0,0,1.1,col(42,54,.25));
            for(let j=0;j<1600;j++){
                const r=pow(rand(j),.7)*1.55, a=t*.29+(j%4)*PI/2+4.9*r+(rand(j+86)-.5)*1.3;
                const x=r*cos(a), y=.51*r*sin(a)+(.036+b*.09)*(rand(j+505)-.5);
                point(x,y,.002+rand(j+16)**4*(.012+.012*h),col(190*r-105,72,.3+rand(j+676)*.58));
            }
            glow(0,0,.23+.25*k,col(-144,78,1)); break;
        }
        case 13: { // Mirror Lake: the reflection breaks up with the treble.
            stars();
            const radius=.29+.052*b, cx=.31*sin(t*.24);
            glow(cx,-.4,.87,col(9,54,.44));
            point(cx,-.4,radius,col(10,74,.94));
            for(let j=0;j<3;j++){
                c.beginPath(); c.moveTo(-X,.06);
                for(let i=0;i<=180;i++){
                    const x=i/90-1;
                    c.lineTo(x*X,.035-.07*j-.25*x*x-.063*sin(x*12+j*4+t*.1)-rand(j+i)*.05);
                }
                c.lineTo(X,.06); c.closePath(); c.fillStyle=col(306-47*j,14,.73); c.fill();
            }
            for(let j=0;j<220;j++){
                const y=rand(j)*.97+.04, shift=sin(23*y+t+rand(j+7)*10)*(.02+y*.18+.1*h);
                const x=cx+shift+(rand(j+23)-.5)*(y+.14);
                c.fillStyle=col(-y*49,64,.73-y*.47);
                c.fillRect(x,y,.008+.17*rand(j+80)*y,.003+.007*y);
            }
            trace(140,(u,i)=>[(2*u-1)*X,.04+.05*wave(i)],col(-16,74,.9),.006,.2); break;
        }
        case 14: { // Plasma Globe: charged fractal tendrils.
            for(let j=0;j<15;j++){
                const a=tau*j/15+.65*sin(t*.83+5*j);
                const bolt=(u,i)=>{
                    const sway=.1*sin(u*8+t*5+j)+.058*sin(u*32+j-t*7)+.17*(rand(j*100+i+floor(t*6))-.5);
                    return polar(a+sway*sin(PI*u),u*(.77+.12*b));
                };
                trace(90,bolt,col(95*rand(j),68,.48+.49*level(j)),.004+.007*level(j),.18);
                const [x,y]=bolt(1,90);
                glow(x,y,.09+h*.17,col(30,55,.64));
            }
            trace(132,u=>polar(tau*u,.79+.12*b),col(-45,64,.87),.008,.18);
            glow(0,0,.24+.19*k,col(35,67,1)); break;
        }
        case 15: { // Kaleidoscope: mirrored, folding sectors of stained glass.
            c.rotate(t*.19);
            for(let s=0;s<12;s++) {
                c.save(); c.rotate(s*PI/6); if(s%2) { c.rotate(PI/6); c.scale(1,-1); }
                for(let j=0;j<17;j++){
                    const r=.08+j*.076+.11*sin(j*.7+t)+.07*level(j);
                    const a=PI/12*(1+cos(j+t)), f=.115+.09*sin(t*.6+j);
                    c.beginPath(); c.moveTo(r,0); c.lineTo(...polar(a,r+f));
                    c.lineTo(...polar(PI/6,r)); c.lineTo(...polar(PI/12,r-.08)); c.closePath();
                    c.fillStyle=col(j*22,45,.11); c.fill();
                    stroke(col(j*22,62,.45),.004);
                }
                c.restore();
            }
            break;
        }
        case 16: { // Neon City: parallax towers, windows and traffic.
            stars();
            glow(.43,-.29,.99,col(113,61,.33));
            point(.43,-.29,.22,col(133,79,.83));
            c.globalCompositeOperation='source-over';
            for(let layer=0;layer<3;layer++){
                const step=.115+layer*.061, cols=Math.ceil(2*X/step)+2, shift=t*(.11+.17*layer);
                for(let j=0;j<cols;j++){
                    const n=j+floor(shift)+43*layer, x=(j-frac(shift))*step-X;
                    const y=.05+.22*layer-.74*rand(n)-.3*level(n);
                    c.fillStyle=col(-6*layer,8+layer*3,.98); c.fillRect(x,y,step-.012,Y+.9);
                    c.fillStyle=col(117*rand(n+211),66,.94); c.fillRect(x,y,step-.012,.011);
                    for(let row=0;row<13;row++) for(let a=0;a<3;a++) {
                        if(rand(n*133+row*21+a)>.37+.31*level(n+row)) continue;
                        c.fillStyle=col(row%4?6:-141,66,.68);
                        c.fillRect(x+.018+a*step*.284,y+.041+.069*row,step*.177,.027);
                    }
                }
            }
            for(let j=0;j<43;j++){
                c.fillStyle=col(j%2?135:-148,72,.87);
                c.fillRect((frac(rand(j)+t*.42)*2-1)*X,.61+.38*rand(j+65),.28,.007);
            }
            break;
        }
        case 17: { // Silk Waves: a continuously folded ribbon of live samples.
            for(let j=0;j<52;j++) {
                const z=j/52;
                trace(140,(u,i)=>{
                    const x=(u*2-1)*X;
                    const v=.36*sin(3*x+t+z*3)+.22*cos(4*x-t*1.4)+.14*sin(9*x+t+z*4);
                    return [x,v*(.66+.75*b)+(.025+.13*m)*wave(i)+.18*(z-.5)];
                },col(171*z+31*sin(t),60,.16+.12*sin(z*5+t)),.006);
            }
            break;
        }
        case 18: { // Gravity Well: a tilted mesh sinks into a throat.
            c.rotate(.17*sin(.39*t));
            const well=(u,a)=>{
                const r=.13+u*u*2.55;
                return [r*cos(a)+.21*sin(4*u+t),r*sin(a)*.38+.95-1.32*u+.076*level(28*u)];
            };
            for(let i=0;i<38;i++) trace(96,u=>well((i+1-frac(this.rush*1.46))/38,u*tau),col(i*2,59,.55),.005);
            for(let i=0;i<56;i++) trace(56,u=>well(u,tau*i/56+u*2.7+t*.31),col(-66,57,.4),.004);
            glow(.2*sin(t),.8,.36+.1*k,col(18,52,.57)); break;
        }
        case 19: { // Photon Rain: independently falling pixel trails.
            const cols=Math.ceil(X*24);
            for(let j=0;j<cols;j++){
                const x=(j/cols*2-1)*X;
                const y=(frac(t*(.12+.25*rand(j))+rand(j+99))*2.6-1)*Y;
                for(let p=0;p<19;p++){
                    c.fillStyle=col(p*2,88-p*3,.84-p*.043);
                    const bits=floor(rand(p+j*57+floor(t*4))*512);
                    for(let q=0;q<9;q++) if(bits & (1<<q))
                        c.fillRect(x+(q%3)*.016,y-p*.073+floor(q/3)*.017,.012,.013);
                }
                glow(x+.025,y,.038+.085*level(j),col(-21,55,.78));
            }
            break;
        }
        case 20: { // Sea Urchin: rotating Fibonacci sphere and spectral spines.
            const a=t*.46, tilt=.8*sin(t*.59);
            for(let j=0;j<450;j++){
                const z=j/225-1, radius=sqrt(1-z*z), p=j*2.399963+a;
                const x=radius*cos(p), y=radius*sin(p)*cos(tilt)-z*sin(tilt);
                const d=radius*sin(p)*sin(tilt)+z*cos(tilt);
                const end=.5+.34*level(j)+.17*rand(j)+.087*k;
                trace(1,u=>[x*(.33+u*(end-.33)),y*(.33+u*(end-.33))],col(70*d,61,.26+.21*d),.004);
                point(x*end,y*end,(.009+.005*d)*(1+h),col(92*d,74,.66+.33*d));
            }
            glow(0,0,.56,col(43,42,.55)); break;
        }
        case 21: { // Vortex: a turbulent pinwheel of curling streamlines.
            for(let j=0;j<84;j++){
                const a=tau*j/84, offset=rand(j)*.27;
                trace(95,u=>{
                    const r=.06+u*u*2.38;
                    const theta=a+logSpiral(r)+t+.11*sin(7*r+t+3*a);
                    return [cos(theta)*r+.23*sin(t+r),sin(theta)*r+.14*cos(t*1.3+r)];
                },col(115*sin(a*5+t),58,.23),.005+.008*level(j));
                function logSpiral(r) { return Math.log(r+offset+.04)*(.99+b*.62); }
            }
            break;
        }
        case 22: { // Beat Blocks: isometric light columns, back to front.
            const face=(x,y,dx,dy,hh,ink)=>{
                c.fillStyle=ink; c.beginPath(); c.moveTo(x,y); c.lineTo(x+dx,y+dy);
                c.lineTo(x+dx,y+dy+hh); c.lineTo(x,y+hh); c.closePath(); c.fill();
            };
            c.globalCompositeOperation='source-over';
            for(let z=0;z<19;z++) for(let i=-14;i<=14;i++){
                const x=(i+(z%2)*.5)*.18, f=(i*3+z*2);
                const floorY=z*.044+.19, hh=.08+.2*(1+sin(.6*z+.6*i+t*2))+.72*level(f);
                const y=floorY-hh, shade=3*z+6*i;
                face(x,y,-.086,-.043,hh,col(shade,24,.98));
                face(x,y,.086,-.043,hh,col(shade,13,.98));
                c.fillStyle=col(shade,64+16*level(f));
                c.beginPath(); c.moveTo(x,y); c.lineTo(x-.086,y-.043);
                c.lineTo(x,y-.086); c.lineTo(x+.086,y-.043); c.fill();
            }
            break;
        }
        case 23: { // Oscilloscope: phosphor graticule and phase orbits.
            for(let i=-20;i<=20;i++){
                c.fillStyle=col(3,40,.13);
                c.fillRect(i*.2,-Y,.004,Y*2); c.fillRect(-X,i*.2,X*2,.004);
            }
            for(let j=0;j<7;j++){
                const a=t*.76+j*.035;
                trace(510,(u,i)=>[.91*sin(tau*3*u+a)*(.91+.31*b)+wave(i)*.075,
                    .65*cos(tau*2*u+t*.48+j*.09)+.145*wave(i+7)],col(7*j,63,.49),.005,.12);
            }
            trace(95,(u,i)=>[(u*2-1)*X,.43*wave(i)],col(-94,77,.62),.006);
            break;
        }
        }
        c.restore();
    }
}
