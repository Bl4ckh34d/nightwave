// Nightwave's second bank uses one full-screen triangle and one fragment
// program per scene. No textures or third-party assets are fetched at runtime.
class NightwaveShaders {
    constructor(base) {
        this.surface = document.createElement('canvas');
        this.surface.setAttribute('aria-hidden','true');
        this.surface.style.cssText = 'position:absolute;inset:0;width:100%;height:100%;pointer-events:none;display:none';
        const gl = this.gl = this.surface.getContext('webgl2', {
            alpha:false, antialias:false, depth:false, stencil:false, powerPreference:'low-power'
        });
        if (!gl) throw Error('WebGL 2 unavailable');
        this.programs = new Map();
        this.parallel = gl.getExtension('KHR_parallel_shader_compile');
        this.surface.addEventListener('webglcontextlost', event => {
            event.preventDefault();
            this.hide();
            this.programs.clear();
        });
        this.surface.addEventListener('webglcontextrestored', () => {
            this.parallel = gl.getExtension('KHR_parallel_shader_compile');
        });
        base.after(this.surface);
        this.mobile = matchMedia('(pointer:coarse)').matches;
        this.budget = this.mobile ? 310000 : 920000;
        this.maxPixels = this.mobile ? 640000 : 2073600;
        this.samples = this.elapsed = 0;
    }
    prepare(id) {
        if (this.programs.has(id) || this.gl.isContextLost()) return;
        const gl=this.gl, program=gl.createProgram();
        const compile=(type,code)=>{
            const s = gl.createShader(type);
            gl.shaderSource(s,code); gl.compileShader(s);
            gl.attachShader(program,s);
            gl.deleteShader(s);
        };
        compile(gl.VERTEX_SHADER, `#version 300 es
            void main(){
                vec2 p=vec2(gl_VertexID==1?3.:-1.,gl_VertexID==2?3.:-1.);
                gl_Position=vec4(p,0.,1.);
            }`);
        compile(gl.FRAGMENT_SHADER,NightwaveShaders.common+NightwaveShaders.scenes[id]+NightwaveShaders.finish);
        gl.linkProgram(program);
        if (this.programs.size>=4) {
            const oldest=this.programs.keys().next().value;
            gl.deleteProgram(this.programs.get(oldest).program);
            this.programs.delete(oldest);
        }
        this.programs.set(id,{program});
    }
    hide() {
        this.surface.style.display='none';
        this.lastTime=0;
    }
    render(id,scene,width,height,now,force=false) {
        const gl=this.gl;
        if (gl.isContextLost()) return false;
        this.prepare(id);
        const pass=this.programs.get(id), program=pass.program;
        if (pass.failed) return false;
        if (!pass.loc) {
            if (!force && this.parallel && !gl.getProgramParameter(program,this.parallel.COMPLETION_STATUS_KHR)) return false;
            if (!gl.getProgramParameter(program,gl.LINK_STATUS)) {
                pass.failed=true;
                console.warn('Visual '+id,gl.getProgramInfoLog(program),
                    ...gl.getAttachedShaders(program).map(sh=>gl.getShaderInfoLog(sh)));
                return false;
            }
            pass.loc = ['res','audio','rhythm','clock','bands[0]','wave[0]'].map(n=>gl.getUniformLocation(program,n));
        }
        // Control fill cost without readPixels, gl.finish or per-frame GPU queries.
        // Long stalls (tab switches, program linking) don't count as slow frames.
        const delta=now-this.lastTime;
        this.lastTime=now;
        if (delta>0 && delta<180 && this.lastId===id) {
            this.elapsed+=delta;
            if (++this.samples>=24) {
                const avg=this.elapsed/this.samples;
                const target=this.mobile?33.4:17;
                if (avg>target*1.28) this.budget=Math.max(105000,Math.floor(this.budget*.69));
                else if (avg<target*1.07) this.budget=Math.min(this.maxPixels,Math.round(this.budget*1.18));
                this.elapsed=this.samples=0;
            }
        }
        this.lastId=id;
        const scale=Math.min(devicePixelRatio||1,2100/Math.max(width,height),Math.sqrt(this.budget/(width*height)));
        const w=Math.max(1,Math.round(width*scale)), h=Math.max(1,Math.round(height*scale));
        const surface=this.surface;
        if (w!==surface.width || h!==surface.height) { surface.width=w; surface.height=h; }
        gl.viewport(0,0,w,h);
        gl.useProgram(program);
        const u=pass.loc;
        gl.uniform2f(u[0],w,h);
        gl.uniform4f(u[1],scene.bass,scene.mid,scene.high,scene.volume);
        gl.uniform4f(u[2],scene.kick,scene.snap,scene.beat,scene.pulse);
        gl.uniform2f(u[3],scene.phase+1.61,scene.time);
        gl.uniform1fv(u[4],scene.bands);
        gl.uniform1fv(u[5],scene.wave);
        gl.drawArrays(gl.TRIANGLES,0,3);
        if (surface.style.display!=='block') surface.style.display='block';
        return true;
    }
    static common = `#version 300 es
precision highp float;
out vec4 frag;
uniform vec2 res,clock;
uniform vec4 audio,rhythm;
uniform float bands[31],wave[96];
#define B audio.x
#define M audio.y
#define H audio.z
#define V audio.w
#define K rhythm.x
#define S rhythm.y
#define BEAT rhythm.z
#define P rhythm.w
#define T clock.x
#define TAU 6.283185307
#define PI 3.141592654
mat2 turn(float a){float s=sin(a),c=cos(a);return mat2(c,s,-s,c);}
float sat(float a){return clamp(a,0.,1.);}
float hash(vec2 p){
    vec3 q=fract(p.xyx*vec3(.1031,.11369,.13787));
    q+=dot(q,q.yzx+19.19);return fract((q.x+q.y)*q.z);
}
float noise2(vec2 p){
    vec2 i=floor(p),u=fract(p); u=u*u*(3.-2.*u);
    return mix(mix(hash(i),hash(i+vec2(1,0)),u.x),mix(hash(i+vec2(0,1)),hash(i+1.),u.x),u.y);
}
float fbm(vec2 p){
    float f=0.,a=.53;
    for(int i=0;i<5;i++){f+=a*noise2(p);p=mat2(1.61,1.21,-1.21,1.61)*p+7.3;a*=.5;}
    return f;
}
float sq(float x){return x*x;}
float beam(float x,float w){return 1./(1.+sq(x/w));}
float edge(float x,float w){return 1.-smoothstep(0.,w,abs(x));}
vec3 pal(float h){return .53+.47*cos(TAU*(h+vec3(0.,.67,.33)));}
float band(float u){return bands[int(clamp(u*30.+.5,0.,30.))]*.1;}
float sampleAt(float u){return wave[int(clamp(u*95.+.5,0.,95.))];}
float stars(vec2 p,float scale){
    vec2 g=p*scale,cell=floor(g);
    float n=hash(cell), size=.035+.035*n;
    vec2 q=fract(g)-.17-.66*vec2(hash(cell+19.2),hash(cell-2.1));
    float d=length(q);
    return smoothstep(.835,1.,n)*beam(d,size)*(.65+.31*sin(n*512.+clock.y*2.)+.9*S+.27*H);
}
vec3 space(vec2 p){
    return vec3(.63,.78,1.)*(stars(p,15.)+stars(p+15.8,37.)*.52)+vec3(.004,.009,.022);
}
float box(vec2 p,vec2 r){vec2 d=abs(p)-r;return length(max(d,0.))+min(max(d.x,d.y),0.);}
float pixel(){return 2./min(res.x,res.y);}
`;
    static finish = `
void main(){
    vec2 uv=(2.*gl_FragCoord.xy-res)/min(res.x,res.y);
    vec2 norm=gl_FragCoord.xy/res-.5;
    vec3 col=max(vec3(0.),paint(uv));
    col*=max(.42,1.-.94*dot(norm,norm))*(.83+.34*V+.09*P);
    col=1.-exp(-col*1.34);
    col=pow(col,vec3(.81));
    frag=vec4(col+(hash(gl_FragCoord.xy)-.5)/255.,1.);
}`;
    static scenes = [
        // 25. Quicksilver
        `// Two smooth-union droplets in a moving strip-light studio.
float shape(vec3 p) {
    p.xy=turn(.4*T)*p.xy;
    float d=length(p)-.49-.08*B-.045*P;
    for (int i=0;i<4;i++) {
        float a=float(i)*1.571+.24*T;
        vec3 v=vec3(cos(a),sin(a),.4*sin(a+T))*(.59+.15*sin(T*1.3+float(i)*4.)+.09*K);
        float f=length(p-v)-.15-.064*band(.17+float(i)*.22);
        float h=max(.27-abs(f-d),0.)/.27;
        d=min(f,d)-h*h*.0675;
    }
    return d+.016*sin(12.*p.x+T)*sin(14.*p.y)*sin(11.*p.z-2.*T);
}
vec3 paint(vec2 p){
    vec3 col=vec3(.095,.032,.17)*beam(length(p)-.7,.32)+space(p)*.37;
    if(length(p)>1.28)return col;
    vec3 d=normalize(vec3(p,-2.9)),pos=vec3(0,0,3.1);
    float f=1.; for(int i=0;i<36;i++){f=shape(pos);if(f<.002||pos.z< -1.)break;pos+=d*f*.82;}
    if(f>.005)return col;
    vec2 e=vec2(.002,0);
    vec3 n=normalize(vec3(shape(pos+e.xyy),shape(pos+e.yxy),shape(pos+e.yyx))-f);
    vec3 r=reflect(d,n);
    float rim=pow(1.-sat(dot(n,-d)),3.);
    float strip=abs(r.y+.15*sin(r.x*4.+T*.5)+.2*r.z);
    col=vec3(.035,.035,.09)+vec3(.08,.52,.84)*(.55+.5*r.y)+vec3(.83,.11,.34)*beam(r.y+.55,.25);
    col*=.1+.9*smoothstep(.03,.2,strip);
    col+=vec3(1.,.97,.83)*beam(strip-.24,.034+.05*H)*2.2;
    col+=vec3(.3,.98,1.)*beam(r.x-.62,.085)+rim*vec3(.98,.8,1.)*(1.+S);
    return col;
}
`,
        // 26. Cathedral
        `vec3 paint(vec2 p){
    p=turn(.075*sin(T*.53))*p; p.y+=.18;
    vec3 col=vec3(.22,.056,.014)*beam(p.x,.24);
    float glass=cos(atan(p.y,p.x)*16.)*.5+.5;
    col+=vec3(1.,.55,.13)*(glass*.7+.45)*beam(length(p)-.18,.039);
    for(int i=0;i<10;i++) {
        float z=1.+float(i)-fract(.42*T);
        vec2 q=p*z;
        float rib=max(abs(q.x)-.93,length(vec2(abs(q.x)+.52,max(0.,q.y-.12)))-1.45);
        rib=max(rib,-q.y-.79);
        float light=band(fract(.1*(float(i)-floor(.42*T))));
        float lit=beam(rib,.014+.013*K)+.18*beam(rib,.1);
        float tracery=beam(abs(q.x)-.812,.025)*step(q.y,.2)+beam(abs(rib+.087),.014);
        float floorLine=beam(abs(q.y+.79),.028)*sat(1.-abs(q.x));
        vec3 ink=mix(vec3(.112,.27,.51),vec3(1.45,.52,.073),.46+.48*sin(1.22*z-T));
        col+=ink*(lit+.35*tracery+floorLine*.6)*(.62+light+.24*P)*smoothstep(0.,.88,z);
    }
    float beams=.5+.5*sin(atan(p.y,abs(p.x))*57.+.16*T);
    return col+vec3(.54,.24,.087)*beam(length(p),.47)*(.75+beams*.29+.34*V);
}
`,
        // 27. Star Forge
        `vec3 paint(vec2 p){
    vec2 uv=p*turn(.12*sin(T*.22))-.05*T*vec2(.32,.53);
    float cloud=fbm(uv*1.73+9.7);
    vec2 warp=vec2(cloud,fbm(uv*2.+.08*T));
    float f=fbm(3.3*uv+warp*(2.3+.42*B));
    float ridge=abs(f-.53-.13*sin(p.x*2.+.37*T));
    float dust=fbm(8.*uv+4.*warp);
    float edgeCloud=beam(ridge,.036+.07*dust);
    vec3 col=space(p+.002*T)*(.5+f);
    col+=mix(vec3(.059,.085,.7),vec3(.8,.105,.23),smoothstep(.28,.69,cloud))*(.2+1.5*edgeCloud)*dust;
    col+=vec3(1.,.59,.21)*pow(edgeCloud,3.)*dust*dust*(3.+V+K);
    col+=vec3(.51,.87,1.)*beam(length(p+vec2(.48,.13)),.075)*(2.+S);
    return col+vec3(1.,.65,.39)*stars(uv*1.5,28.)*2.;
}
`,
        // 28. Bioluminescence
        `vec3 paint(vec2 p){
    vec2 q=p; q.x+=.15*sin(T*.34);
    float shaft=fbm(vec2(7.*p.x+1.33*p.y,T*.32+p.y*.22));
    vec3 col=vec3(.008,.26,.31)*(1.+p.y*.62)*sq(shaft+.17);
    for(int i=0;i<4;i++){
        float f=float(i),sz=1.28+f*1.17;
        vec2 g=q*sz-vec2(f*8.3+.12*sin(2.*p.y+f+T),T*(.18+.07*f));
        vec2 cell=floor(g);
        float n=hash(cell),r=.064+n*.239+.042*band(n);
        vec2 v=fract(g)-.5-.175*sin(T*.7+vec2(n,hash(cell-42.))*41.);
        float d=length(v)/r;
        float rim=beam(d-1.,.033+.013*sz);
        float glint=beam(length(v/r-vec2(-.42,.65)),.15);
        col+=mix(vec3(.025,.85,.81),vec3(.39,.21,.94),n)*
            (.28*rim+glint*(1.+S)+beam(d-.94,.4)*.11+.09*beam(d,.35))*(1.2-.19*f);
    }
    return col+vec3(.19,.92,.84)*stars(q-.024*T,19.)*(.8+H);
}
`,
        // 29. Saffron Dunes
        `vec3 paint(vec2 p){
    float y=p.y-.045;
    vec3 col=mix(vec3(1.32,.36,.057),vec3(.027,.105,.15),smoothstep(-.2,.83,y));
    vec2 sun=p-vec2(.36,.32);
    float r=length(sun)-.254-.02*P;
    col+=vec3(1.,.52,.136)*(2.35*(1.-smoothstep(0.,.009,r))+.56*beam(max(r,0.),.28));
    col+=stars(p,20.)*smoothstep(.26,.93,y);
    col=mix(col,vec3(.14,.057,.076),1.-smoothstep(.075,.083,length(p-vec2(.07,.5))));
    for(int i=0;i<7;i++){
        float f=float(i), x=p.x+f*5.3+T*(.014+f*.008);
        float ridge=.081*sin(x*3.3)+.09*sin(x*1.9+.7)+.043*fbm(vec2(x*6.,f))+.03*M;
        float d=y-ridge+f*.143;
        float ridges=sin(d*(159.-f*11.)-5.*sin(x*6.+d*2.));
        float slope=sat(.57+.46*cos(3.3*x+d*1.8)+.22*cos(x*1.9+.7));
        vec3 sand=mix(vec3(.083,.028,.061),vec3(1.32,.43,.098),slope*slope);
        sand*=.76+.23*exp(5.*min(0.,d))+.062*ridges;
        sand+=vec3(1.,.57,.17)*beam(d,.009)*(.3+.34*B+.2*S);
        col=mix(col,sand*(1.-.127*f),smoothstep(-.004,.003,-d));
    }
    return col;
}
`,
        // 30. Moiré
        `vec3 paint(vec2 p){
    p=turn(T*.17)*p;
    float sep=.39+.19*sin(T*.73)+.06*K;
    vec2 a=p+vec2(sep,.26*M),b=p-vec2(sep,.26*M);
    float r=length(p);
    float x=length(a)*(60.+5.*B)-BEAT*PI;
    float y=length(b)*58.-T*3.;
    float l=sin(x)+sin(y)+.32*sin(6.*atan(p.y,p.x)+7.*r-T);
    float f=1.-smoothstep(.0,.14+pixel()*38.,abs(l));
    vec3 c=pal(.72+.19*sin(.4*T+2.*r)+.31*cos(.138*x-.116*y));
    c*=.5+f*1.27+.18*H;
    return c*(f+.056)*(1.32-.52*smoothstep(.6,1.6,r))+vec3(.68,.77,1.)*beam(l,.038+.057*S);
}
`,
        // 31. Deep Cut
        `vec3 paint(vec2 p){
    vec2 q=p+vec2(.12,0.);float a=atan(q.y,q.x),r=length(q);
    vec3 col=vec3(.062,.028,.016)*(.72+.36*p.y);
    float vinyl=smoothstep(.894,.901,r);
    float groove=sin(305.*r+.75*sin(7.*a+2.*T))*.25+.68;
    float shine=pow(abs(cos(a+.76+.12*sin(T))),8.);
    vec3 disc=vec3(.015,.019,.023)+vec3(.61,.59,.54)*(.022+.6*shine)*groove;
    float sector=fract(a/TAU-.09*T);
    float m=band(1.-abs(2.*sector-1.));
    disc+=vec3(1.,.62,.2)*beam(r-.77-.091*m,.004+.005*S)*(.7+H);
    disc+=vec3(.91,.4,.071)*beam(r-.9,.0038+.003*K);
    float label=.29+.018*P;
    if(r<label){
        disc=mix(vec3(.64,.043,.019),vec3(1.,.36,.04),step(.06,cos(a-1.6*T)*r));
        disc+=vec3(1.,.84,.37)*(beam(r-.26,.004)+beam(r-.075,.006));
        if(r<.031)disc=vec3(.02);
    }
    col=mix(disc,col,vinyl);
    vec2 arm=turn(.71)*(p-vec2(.72,.28));
    col=mix(col,vec3(.68,.56,.41)*(.45+beam(arm.x,.012)),1.-smoothstep(.0,.005,box(arm,vec2(.026,.62))));
    col+=vec3(1.,.13,.029)*beam(length(arm+vec2(.0,.595)),.026)*(1.3+P);
    return col;
}
`,
        // 32. Splinter
        `vec3 paint(vec2 p){
    vec3 col=space(p)*.7;
    float rad=length(p);
    col+=vec3(.11,.27,.62)*beam(rad,.5);
    for(int i=0;i<4;i++){
        float f=float(i);
        vec2 q=turn(.12*T*(f-1.64)+f)*p;
        float a=atan(q.y,q.x),cut=TAU/(9.+f*3.);
        float wedge=floor(a/cut+.5);
        float n=hash(vec2(wedge,f));
        vec2 z=turn(-cut*wedge)*q;
        z.x-=.24+.12*f+.28*n+(.15*K+.28*band(n))*(.36+n);
        z=turn(sin(T*.48+n*27.)*1.1)*z;
        float h=.23+.24*n;
        float d=max(abs(z.y+.18*z.x)+z.x*.245-.041,-z.x-h);
        float light=sat(.5+.5*sin(n*27.+2.*T+atan(z.y,z.x)));
        vec3 pane=pal(.61+.26*n+.4*z.y)*(.15+light*.62+beam(z.y+.14*z.x,.017)*.37);
        col=mix(col,pane,smoothstep(-.003,.0,-d)*.84);
        col+=pal(n*.36+.45)*beam(d,.004+.002*S)*1.5;
    }
    return col+vec3(.45,.9,1.)*beam(rad,.058)*(2.+V);
}
`,
        // 33. Midnight Rain
        `vec3 paint(vec2 p){
    vec2 q=p;
    float sy=.08;
    if(p.y<sy){
        q.y=sy+(sy-p.y)*.79;
        q.x+=(noise2(vec2(p.y*123.,T*3.))-.5)*(.14+.08*B)*(sy-p.y);
    }
    vec3 col=vec3(.006,.016,.044)+vec3(.13,.081,.21)*beam(q.x,.32);
    for(int i=0;i<3;i++){
        float f=float(i),par=3.-f*.7;
        float gx=abs(q.x)*par+f*.85+.1*sin(T*.29);
        float n=hash(vec2(floor(gx)*sign(q.x),f));
        float h=(.18+.76*n)*abs(q.x)+.12*f;
        vec2 w=vec2(fract(gx)-.5,q.y-sy);
        vec3 lit=mix(vec3(1.16,.024,.115),vec3(.01,.64,.99),step(.53,n));
        float signboard=box(w-vec2(.13,.53*h),vec2(.104,.25*h));
        float glow=beam(signboard,.014)*1.46+beam(signboard,.07)*.48;
        float panes=step(.84,fract(w.y*23.))*step(.36,fract(w.x*5.))*step(w.y,h);
        col+=lit*(glow+panes*.22)*smoothstep(.052,.42,gx/par-f*.28)*(.43+.61*band(n));
    }
    col*=p.y<sy?.59+.19*sin(p.y*156.):1.;
    vec2 rain=vec2(1.,.124)*(turn(-.18)*p*42.)+vec2(0.,T*3.7);
    float drop=beam(fract(rain.x)-.5,.035)*smoothstep(.84,1.,fract(rain.y+hash(floor(rain))*3.));
    return col+vec3(.56,.76,1.)*drop*(.41+S)+vec3(1.,.27,.12)*beam(length(p-vec2(0,sy)),.024);
}
`,
        // 34. Nautilus
        `vec3 paint(vec2 p){
    p=turn(-.17*T)*p;
    float r=max(.0001,length(p)),a=atan(p.y,p.x)/TAU+.5;
    float spiral=log(r)*.91-a+.24+.065*sin(.63*T);
    float u=fract(spiral),v=fract(18.*a+2.*sin(3.*u)+.07*K);
    float nacre=sin(54.*u+4.*sin(8.*v+T))+sin(94.*v);
    float polish=.32+.47*sin(PI*u)+.3*cos(v*3.);
    vec3 shell=mix(vec3(.91,.45,.163),vec3(.12,.79,.71),.49+.47*cos(5.7*u+T*.61+.8*nacre));
    shell*=polish*(.23+.77*pow(max(0.,sin(PI*v)),.38));
    shell+=vec3(.98,.81,.41)*(beam(u-.992,.016)+beam(v-.048,.035))*(.66+.52*H);
    shell+=pal(u+.09*T)*beam(u-.48,.072)*(.66+.4*B);
    float edgeR=.78+.12*a+.035*P;
    return mix(shell,space(p)*.7,smoothstep(edgeR,edgeR+.006,r))+vec3(.98,.63,.18)*beam(r-edgeR,.009);
}
`,
        // 35. Photosphere
        `vec3 paint(vec2 p){
    vec2 q=p+vec2(.32,.69);float r=length(q),a=atan(q.y,q.x);
    float rad=1.18+.03*P;
    vec2 uv=vec2(a*4.+T*.16,(r-rad)*4.);
    float flame=fbm(uv+vec2(0.,-.55*T));
    float f=fbm(2.*uv+flame*2.6-T*.19);
    float d=r-rad;
    float fire=pow(f,3.)*(8.+3.*B+3.*K)*exp(-max(0.,d)*(6.+6.*f));
    vec3 col=space(p)*.46+vec3(.887,.087,.002)*fire;
    col+=vec3(1.5,.45,.035)*beam(d,.025+.018*flame)*(1.+f+H);
    if(d<0.){
        vec2 n=q/(rad+sqrt(max(0.,rad*rad-r*r)));
        vec2 u=n*6.+vec2(T*.17,0.);
        float grains=fbm(u*5.+fbm(u+.4*T)*4.);
        col+=vec3(1.,.16,.009)*(.18+grains*1.94)+vec3(.97,.55,.083)*pow(grains,4.)*6.;
    }
    float moon=length(p-vec2(.65+.08*sin(.23*T),.17));
    return mix(vec3(.01,.002,.007),col,smoothstep(.23,.237,moon))+vec3(1.,.22,.01)*beam(moon-.232,.013);
}
`,
        // 36. Gyroid
        `float shell(vec3 q){
    q.xy=turn(T*.23)*q.xy;q.yz=turn(-T*.29)*q.yz;
    float s=8.+.93*M;
    float v=dot(sin(q*s),cos(q.zxy*s));
    return max((abs(v)-.19-.14*B)*(.41/s),abs(length(q)-.66-.04*P)-.103);
}
vec3 paint(vec2 p){
    vec3 col=space(p)*.55+vec3(.05,.26,.39)*beam(length(p)-.6,.28);
    if(length(p)>1.08)return col;
    vec3 rd=normalize(vec3(p,-3.1)),q=vec3(0.,0.,3.);
    float f=0.,glow=0.;
    for(int i=0;i<52;i++){
        f=shell(q);
        glow+=.007/(1.+90.*f);
        if(f<.0019||q.z<-.94)break;
        q+=rd*f*.94;
    }
    col+=(vec3(.1,.83,1.)*glow+vec3(.41,.95,.95)*beam(length(p),.24))*(1.-smoothstep(.78,1.07,length(p)));
    if(f>.003)return col;
    vec2 e=vec2(.003,0.);
    vec3 n=normalize(vec3(shell(q+e.xyy),shell(q+e.yxy),shell(q+e.yyx))-f);
    float d=sat(dot(n,normalize(vec3(.56,.53,.66))));
    float rim=pow(1.-sat(dot(n,-rd)),2.);
    return (.54+.52*q.z)*(vec3(.1,.028,.24)+vec3(.04,.85,.61)*d*d+
        vec3(.84,.95,1.)*(pow(d,18.)*1.5+rim*(.8+S))+vec3(.48,.03,.8)*glow*4.);
}
`,
        // 37. Ripple Tank
        `float ripple(vec2 p){
    float a=length(p+vec2(.56,.38)),b=length(p-vec2(.55,.32));
    float c=length(p-vec2(.32,-.25)*turn(.48*T));
    return sin(28.*a-TAU*BEAT)*.37+sin(36.*b-TAU*BEAT)*.28+
       (.11+.25*B)*sin(42.*c-2.*TAU*BEAT)*exp(-1.61*c)+.34*noise2(6.*p+.58*T);
}
vec3 paint(vec2 p){
    vec2 e=vec2(.008,0.);
    float f=ripple(p);
    vec3 n=normalize(vec3(ripple(p+e)-f,ripple(p+e.yx)-f,.18));
    vec3 r=reflect(normalize(vec3(p*.34,-1.)),n);
    float w=r.x+r.y*.62+.21*sin(r.y*6.+T);
    vec3 col=mix(vec3(.016,.057,.158),vec3(.12,.65,.53),.5+.5*n.y);
    col+=pal(.56+w*.23+.06*T)*beam(w,.42)*.53;
    col+=vec3(.91,1.,.77)*beam(w-.3,.05+.018*P)*(1.5+S);
    col+=vec3(1.,.57,.12)*beam(w+.87,.062)*(.9+H);
    return col*(.23+.34*f+.28*n.z)*(.66+.25*cos(p.x*2.+.35*T));
}
`,
        // 38. Circuit Run
        `vec3 paint(vec2 p){
    p=turn(.12*sin(.36*T))*p;
    vec2 q=vec2(p.x,abs(p.y)+.043);
    vec2 u=vec2(q.x,1.)/q.y*2.1;
    u.y+=BEAT*1.5;
    float chip=hash(floor(u));
    vec2 v=fract(u)-.5;
    vec3 col=vec3(.013,.044,.049);
    float speed=fract(.33*BEAT+chip);
    vec3 ink=mix(vec3(.06,.74,.62),vec3(1.,.42,.029),step(.72,chip));
    float w=min(.16,pixel()*2.1/q.y);
    float wire=abs(abs(v.x)-.19-.054*sin(v.y*4.+chip));
    float foot=abs(abs(v.y)-.36);
    float gate=box(v,vec2(.25,.35));
    float pat=chip>.6?gate:min(wire,max(foot,abs(v.x)-.14));
    col+=ink*(beam(pat,w+.009)*(.42+.96*band(chip))+.21*beam(pat,.093));
    col+=vec3(.88,1.,.83)*beam(length(v-vec2(.19,speed-.5)),.038+.025*K);
    col*=smoothstep(.08,.54,q.y);
    float horizon=length(vec2(p.x*.39,p.y));
    return col+vec3(.095,.94,.79)*beam(horizon,.083)*1.43+vec3(.98,.24,.025)*beam(p.y,.009);
}
`,
        // 39. Incense
        `vec3 paint(vec2 p){
    vec3 col=space(p)*.32;
    float y=p.y+.89;
    vec2 q=p;
    q.x-=.19*y*sin(4.*p.y-.59*T);
    vec2 f=vec2(fbm(q*2.1-vec2(0.,T*.41)),fbm(q*2.2+.2*T));
    q+=.45*(f-.5)*y;
    for(int i=0;i<6;i++){
        float j=float(i),m=band(j*.17);
        float d=q.x+y*(.32+.052*m)*sin(2.97*q.y+j*.32+T*.64+2.6*f.y)+.088*(f.x-.5);
        float wisps=sin(42.*d+.9*j+8.*f.x);
        float nearLine=beam(d,.014+.066*max(y,0.));
        col+=mix(vec3(.076,.42,.57),vec3(.92,.19,.43),j*.2)*
            nearLine*(.48+.62*m+.23*S)*(.81+.31*wisps)*smoothstep(.0,.41,y)*(1.-smoothstep(1.,2.1,y));
    }
    col+=vec3(.9,.48,.19)*beam(length(p+vec2(.0,.89)),.053+.012*P);
    return col;
}
`,
        // 40. Cinder Wings
        `vec3 paint(vec2 p){
    vec3 col=space(p)*.75+vec3(.16,.035,.09)*beam(length(p),.59);
    p.y-=.046*sin(T*1.6);
    vec2 q=vec2(abs(p.x)/(.95+.16*cos(BEAT*PI)+.08*K),p.y);
    float a=atan(q.y,q.x+.0001);
    float r=length(q);
    float shape=.18+.77*pow(abs(sin(a*1.89+.13)),1.07)*(.94+.14*sin(3.*a));
    shape+=.046*sin(12.*a)+.022*cos(30.*a);
    float d=r-shape;
    if(d<.0){
        float u=r/shape;
        float vein=abs(sin(17.*a+4.*u+sin(7.*a+2.*u)));
        float speck=sin(64.*r+3.*sin(a*14.));
        vec3 ink=mix(vec3(.96,.123,.016),vec3(.037,.54,1.),smoothstep(-.18,.15,q.y));
        ink*=.45+.63*band(.31+.56*u)+.21*speck;
        col=mix(ink*.06,ink,smoothstep(.033,.28,vein))*smoothstep(.05,.44,u);
        col+=vec3(.98,.63,.14)*beam(sin(a*6.),.23)*beam(u-.65,.081)*1.37;
        col+=vec3(1.,.84,.43)*beam(vein,.13)*beam(u-.88,.064);
    }
    col+=vec3(1.,.41,.13)*beam(d,.007+.005*S);
    col+=vec3(1.,.68,.34)*beam(q.x,.017)*beam(q.y,.24);
    return col+vec3(.9,.25,.09)*stars(p-T*.049,8.)*1.2;
}
`,
        // 41. Monolith
        `vec3 paint(vec2 p){
    float y=-.32;
    bool ocean=p.y<y;
    float swell=noise2(vec2(2.8*p.x,133.*p.y+.7*T))-.5;
    if(ocean) {
        p.x+=swell*(.04+.36*(y-p.y));
        p.y=2.*y-p.y+swell*.051;
    }
    float sky=fbm(vec2(.71,2.3)*p+vec2(T*.028,.12));
    float m=length(p-vec2(.0,.17));
    vec3 col=mix(vec3(.64,.087,.135),vec3(.056,.024,.16),smoothstep(-.33,.87,p.y+sky*.27));
    col+=vec3(1.,.29,.09)*beam(m-.49,.16)*.46+stars(p,16.)*.51;
    col+=vec3(1.9,.88,.27)*(1.-smoothstep(.476,.483,m));
    col*=.58+.61*sky;
    float gap=.022+.024*B+.008*K;
    for(int i=0;i<7;i++){
        float j=float(i)-3., ht=.41-.097*abs(j)+.055*band(abs(j)*.32);
        vec2 z=p-vec2(.193*j,-.22+ht+.03*sin(.7*T+j));
        float d=box(z,vec2(.084-gap*.34,ht));
        col=mix(vec3(.009,.009,.022)+.067*sat(8.*z.x),col,smoothstep(-.004,.002,d));
        col+=vec3(1.,.37,.19)*beam(d,.003)*(.55+.8*P);
    }
    if(ocean)col*=.29+swell*.42+.26*H;
    return col+vec3(1.,.16,.06)*beam(p.y-y,.012)*.4;
}
`,
        // 42. Pop Art
        `vec3 paint(vec2 p){
    p=turn(.41)*p;
    vec3 ink=vec3(.014,.013,.041);
    float u=sin(p.y*6.+T*.65)+.42*cos(3.*p.x+T);
    vec2 x=p+vec2(.11*u,.32*sin(.63*T+2.8*p.x));
    vec3 col=mix(vec3(1.,.47,.024),vec3(.96,.012,.131),smoothstep(-.06,.035,x.y));
    float dots=length(fract(p*18.5)-.5);
    col=mix(col,ink,1.-smoothstep(.28+.13*u,.33+.13*u,dots));
    float d=abs(x.y)-.27-.13*B-.06*K;
    vec3 cyan=mix(vec3(.006,.54,1.),vec3(.018,.95,.94),step(x.y,.0));
    cyan*=.31+.74*smoothstep(.24,.31,length(fract(p*24.+.7)-.5));
    if(d<.0)col=cyan;
    if(abs(d)<.048)col=ink;
    float r=length(p)-.395-.095*cos(11.*atan(p.y,p.x)+T)-.052*P;
    if(r<.0)col=vec3(1.9,1.67,1.21);
    if(abs(r)<.024)col=ink;
    float waveY=sampleAt(p.x*1.1+.5)*.33+.088*sin(p.x*20.+BEAT*PI);
    if(abs(p.y-waveY)<.033&&r<-.04)col=ink;
    return col;
}
`,
        // 43. Crystal Vault
        `vec3 paint(vec2 p){
    vec2 q=turn(T*.18)*p;
    float r=length(q),theta=atan(q.y,q.x),ray=PI/4.;
    float a=mod(theta+ray*.5,ray)-ray*.5;
    vec3 col=space(q)*.61;
    for (int i=0;i<6;i++){
        float f=float(i);
        float z=fract(f/6.+T*.065);
        float radius=exp(-z*2.9)*1.98;
        vec2 v=vec2(cos(a),sin(a))*r/radius;
        float x=v.x-.69-.042*P, y=abs(v.y);
        float side=abs(x+.076)+y*.91-.239;
        float d=max(side,y-.166-.043*band(.13*f));
        vec3 ink=mix(vec3(.063,.27,1.18),vec3(.91,.081,.46),sat(2.1*y+.34*sin(f+T*.56)));
        float facet=fract((abs(x*.72-y)+.82*y)*3.22+.71*f);
        float shine=beam(facet-.42-.23*sin(T*.51+f),.089);
        float face=step(0.,x+.075+y*.67)*.3+step(.0,x+.07-y*1.46)*.21;
        float opacity=smoothstep(0.,.13,z)*(1.-smoothstep(.79,1.,z));
        vec3 gem=ink*(.056+face+.23*facet)*(.65+.23*cos(23.*y+T))+vec3(.4,.8,1.)*shine*(.22+.46*H);
        col=mix(col,gem,opacity*(1.-smoothstep(.0,.013,d)));
        col+=opacity*(vec3(.56,.95,1.)*beam(d,.005+.003*S)+ink*.36*beam(d,.049));
    }
    col+=vec3(.98,.58,.17)*beam(sin(theta*4.),.033)*beam(r-.4,.43)*(.72+.3*B);
    return col+vec3(.6,.91,1.)*beam(r,.047+.024*K);
}
`,
        // 44. Ion Storm
        `vec3 paint(vec2 p){
    float cloud=fbm(vec2(2.2*p.x+.21*T,p.y*4.+7.));
    vec3 col=vec3(.059,.043,.189)*cloud*cloud*(.85+.83*V);
    float center=floor(BEAT*.5);
    for(int i=0;i<6;i++){
        float j=float(i);
        float y=p.y+.54;
        float drift=.37*sin(.28*T+center);
        float noise=fbm(vec2(p.y*4.3,j+floor(BEAT)*7.5+.35*T));
        float f=y*(hash(vec2(j,center))-.55)*1.64+.15*sin(T+j);
        float d=p.x-drift-f-(noise-.5)*.55;
        float strength=band(.17*j)*.71+.19+S;
        col+=mix(vec3(.2,.21,.94),vec3(.84,.94,1.),beam(d,.019))*
             (beam(d,.006)*2.14+.42*beam(d,.082))*strength*(.41+.71*K);
    }
    float mountain=-.79+.47*fbm(vec2(4.*p.x,9.))+.16*abs(p.x);
    col*=smoothstep(mountain-.005,mountain,p.y);
    return col+vec3(.2,.24,.51)*beam(p.y-mountain,.008);
}
`,
        // 45. Gas Giant
        `vec3 paint(vec2 p){
    vec2 q=turn(-.29+.044*sin(T*.41))*p;
    float r=length(q),size=.581+.021*B+.009*P;
    vec3 col=space(p)*1.11+vec3(.044,.13,.26)*beam(r-size,.17);
    vec3 light=normalize(vec3(-.55,.34,.38+.17*sin(T*.27)));
    if(r<size){
        vec3 n=vec3(q/size,sqrt(max(0.,1.-sq(r/size))));
        float dist=dot(n,light);
        float fine=fbm(vec2(1.5*n.x+.22*T,14.*n.y+.2*sin(n.x*5.+T*.6)));
        float cloud=.47+.38*sin(n.y*15.+2.3*fine)+.23*fine;
        vec3 gas=mix(vec3(.05,.15,.36),vec3(.74,.61,.46),cloud);
        gas+=vec3(.13,.33,.47)*fine;
        col=gas*(.036+1.15*sat(dist+.1))+
            vec3(.44,.85,1.)*pow(1.-n.z,3.)*(.2+sat(dist));
    }
    vec2 v=q*vec2(1.,4.3);
    float ring=length(v);
    if((q.y<.0||r>size)&&ring>.73&&ring<1.43){
        float grooves=.65+.19*sin(149.*ring)+.19*cos(247.*ring+T);
        float shade=.4+.6*smoothstep(-.26,.18,-q.x+abs(q.y)*3.);
        float gap=1.-.93*beam(ring-1.113,.026);
        col+=vec3(1.12,.71,.38)*grooves*gap*shade*(.49+band((ring-.73)*1.43));
        col+=vec3(.84,.89,1.)*(beam(ring-.77,.014)+beam(ring-1.35,.009))*(1.11+S);
    }
    return col;
}
`,
        // 46. Infinity Loom
        `vec3 paint(vec2 p){
    vec2 q=turn(.65+.22*sin(.17*T))*p;
    vec2 g=4.*q+.38*sin(q.yx*4.+vec2(T,-T*.62))+.37*sin(2.*q.yx+T*.49);
    g+=vec2(.16*BEAT,-.24*BEAT);
    vec2 tile=floor(g),f=fract(g)-.5;
    float pattern=mod(tile.x+tile.y,2.);
    if(pattern>.5){f=f.yx;tile=tile.yx;}
    float a=abs(f.x),b=abs(f.y);
    float w=.308+.065*B+.017*K;
    float across=1.-smoothstep(w-.019,w,a);
    float under=1.-smoothstep(w-.019,w,b);
    vec3 k=pal(.41*pattern+tile.x*.069+.93+.025*T);
    vec3 v=pal(.41*(1.-pattern)+tile.y*.069+.93+.025*T);
    float ribs=.68+.17*sin(f.x*199.)+.13*cos(f.x*79.);
    float light=.38+.58*cos(a*4.25)+beam(a-w+.046,.021)*(.64+H);
    vec3 col=under*v*(.22+.52*smoothstep(w,.51,a))*(.26+.45*cos(3.6*b))+.018;
    return mix(col,k*light*ribs*(1.+.48*P)+vec3(.24)*beam(f.x-.12,.051),across);
}
`,
        // 47. Disco Ball
        `vec3 paint(vec2 p){
    p.y-=.05*cos(.79*T);
    float r=length(p),rad=.65+.041*P;
    float a=atan(p.y,p.x);
    float ray=pow(abs(sin(11.*a+T*.5)),18.);
    vec3 col=space(p)*1.2+pal(a/TAU+.061*T)*(.02+.41*ray*(.6+B))*beam(r-.62,.48);
    if(r<rad){
        vec3 n=vec3(p/rad,sqrt(max(0.,1.-sq(r/rad))));
        n.yz=turn(.26)*n.yz;
        vec2 cell=vec2(atan(n.x,n.z)*7.+T*2.,asin(clamp(n.y,-1.,1.))*7.);
        vec2 q=fract(cell)-.5,u=floor(cell);
        float pixelLight=hash(u);
        float moving=sin(.47*(u.x+T)+.52*u.y+3.*pixelLight+.53*T);
        vec3 tile=pal(.71+.031*u.x+.43*pixelLight+.04*T);
        float lit=.176+pow(sat(.5+.5*moving),5.)*(.7+2.*H);
        col=tile*lit*(.51+.63*n.z)+.026;
        col*=.13+.87*(1.-smoothstep(.38,.48,max(abs(q.x),abs(q.y))));
        float sun=beam(length(n.xy-vec2(-.36,.41)),.177);
        col+=vec3(.81,.93,1.)*(sun*(1.+2.*pixelLight)+beam(q.y+.35,.041)*.27);
    }
    vec2 shine=p+vec2(.243,-.42);
    col+=vec3(.87,.97,1.)*(beam(shine.x,.005)+beam(shine.y,.006))*beam(length(shine),.21)*(1.24+S);
    return col+vec3(.28,.51,1.)*beam(r-rad,.012);
}
`,
        // 48. Lotus Engine
        `vec3 paint(vec2 p){
    float r=length(p);
    vec3 col=space(p)*.6;
    for(int i=0;i<7;i++){
        float f=float(i), z=fract(f/7.+T*.039);
        vec2 uv=turn(z*2.7+T*.1)*p*exp(2.9*z-.4);
        float cut=TAU/(10.+2.*mod(f,2.));
        float a=mod(atan(uv.y,uv.x),cut)-.5*cut;
        vec2 q=vec2(cos(a),sin(a))*length(uv);
        float ring=.7+.095*band(.157*f)+.047*P;
        float d=length(vec2((q.x-ring)*.54,q.y))-.17;
        float filigree=abs(sin(43.*d+.58*sin(5.*a+.52*T)));
        vec3 ink=pal(.068*f+.97+.019*T);
        float light=beam(d,.01+.004*K)+beam(d+.037,.007)*.51+beam(filigree,.14)*beam(d,.094)*.47;
        col+=ink*(.16*beam(d,.084)+light*(1.+.51*H))*smoothstep(0.,.15,z)*(1.-smoothstep(.84,1.,z));
    }
    return col+vec3(1.,.63,.13)*beam(r,.071+.017*K);
}
`
    ];
}
