// All 48 presets share a spectrum texture, scene framebuffer and two alternating
// trail buffers. Everything is generated locally, including the bloom mip chain.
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
            this.post=this.targets=this.spectrum=null;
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
    link(fragment) {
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
        compile(gl.FRAGMENT_SHADER,fragment);
        gl.linkProgram(program);
        return program;
    }
    prepare(id) {
        const gl=this.gl;
        if (this.programs.has(id) || gl.isContextLost()) return;
        const program=this.link(NightwaveShaders.common+NightwaveShaders.scenes[id]+NightwaveShaders.finish);
        if (this.programs.size>=4) {
            const oldest=this.programs.keys().next().value;
            gl.deleteProgram(this.programs.get(oldest).program);
            this.programs.delete(oldest);
        }
        this.programs.set(id,{program});
    }
    texture(w,h,fft=false,mip=false) {
        const gl=this.gl,tex=gl.createTexture();
        gl.bindTexture(gl.TEXTURE_2D,tex);
        gl.texParameteri(gl.TEXTURE_2D,gl.TEXTURE_WRAP_S,gl.CLAMP_TO_EDGE);
        gl.texParameteri(gl.TEXTURE_2D,gl.TEXTURE_WRAP_T,gl.CLAMP_TO_EDGE);
        gl.texParameteri(gl.TEXTURE_2D,gl.TEXTURE_MIN_FILTER,mip?gl.LINEAR_MIPMAP_LINEAR:gl.LINEAR);
        gl.texParameteri(gl.TEXTURE_2D,gl.TEXTURE_MAG_FILTER,gl.LINEAR);
        const levels=mip ? 1+Math.min(5,Math.floor(Math.log2(Math.max(w,h)))) : 1;
        gl.texStorage2D(gl.TEXTURE_2D,levels,fft?gl.R8:gl.RGBA8,w,h);
        return tex;
    }
    setup(w,h) {
        const gl=this.gl;
        if (!this.post) {
            const shader=this.link(NightwaveShaders.bloom);
            if(!gl.getProgramParameter(shader,gl.LINK_STATUS)) throw Error('Visual compositor unavailable');
            const loc=name=>gl.getUniformLocation(shader,name);
            this.post={shader,scene:loc('scene'),previous:loc('previous'),warp:loc('warp'),size:loc('size')};
            gl.pixelStorei(gl.UNPACK_ALIGNMENT,1);
            this.spectrum=this.texture(31,64,true);
        }
        if(this.targets) for(const {texture,buffer} of this.targets) {
            gl.deleteTexture(texture); gl.deleteFramebuffer(buffer);
        }
        // Only the scene needs mipmaps. Two small RGBA8 targets alternate
        // reading and writing history. Reset on resize and context restoration.
        this.targets=Array.from({length:3},(_,i)=>{
            const texture=this.texture(w,h,false,i===0), buffer=gl.createFramebuffer();
            gl.bindFramebuffer(gl.FRAMEBUFFER,buffer);
            gl.framebufferTexture2D(gl.FRAMEBUFFER,gl.COLOR_ATTACHMENT0,gl.TEXTURE_2D,texture,0);
            return {texture,buffer};
        });
        this.front=1;
    }
    showLast() {
        if(!this.targets)return;
        const gl=this.gl, {width:w,height:h}=this.surface;
        gl.bindFramebuffer(gl.READ_FRAMEBUFFER,this.targets[this.front].buffer);
        gl.bindFramebuffer(gl.DRAW_FRAMEBUFFER,null);
        gl.blitFramebuffer(0,0,w,h,0,0,w,h,gl.COLOR_BUFFER_BIT,gl.NEAREST);
        gl.bindFramebuffer(gl.READ_FRAMEBUFFER,null);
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
            pass.loc = ['res','audio','rhythm','clock','bands[0]','wave[0]','accents','spectra'].map(n=>gl.getUniformLocation(program,n));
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
        const switched=this.lastId!==id;
        this.lastId=id;
        const scale=Math.min(devicePixelRatio||1,2100/Math.max(width,height),Math.sqrt(this.budget/(width*height)));
        const w=Math.max(1,Math.round(width*scale)), h=Math.max(1,Math.round(height*scale));
        const surface=this.surface;
        const resized=w!==surface.width || h!==surface.height || !this.targets;
        if (resized) {
            surface.width=w; surface.height=h;
            this.setup(w,h);
        }
        gl.bindFramebuffer(gl.FRAMEBUFFER,this.targets[0].buffer);
        gl.activeTexture(gl.TEXTURE0);
        gl.bindTexture(gl.TEXTURE_2D,this.spectrum);
        gl.texSubImage2D(gl.TEXTURE_2D,0,0,0,31,64,gl.RED,gl.UNSIGNED_BYTE,scene.history);
        gl.viewport(0,0,w,h);
        gl.useProgram(program);
        const u=pass.loc;
        gl.uniform2f(u[0],w,h);
        gl.uniform4f(u[1],scene.bass,scene.mid,scene.high,scene.volume);
        gl.uniform4f(u[2],scene.kick,scene.snap,scene.beat,scene.pulse);
        gl.uniform2f(u[3],scene.phase+1.61,scene.time);
        gl.uniform1fv(u[4],scene.bands);
        gl.uniform1fv(u[5],scene.wave);
        gl.uniform4f(u[6],scene.strike,scene.drive,scene.shimmer,scene.age);
        gl.uniform1i(u[7],0);
        gl.drawArrays(gl.TRIANGLES,0,3);

        const post=this.post, next=3-this.front;
        gl.bindFramebuffer(gl.FRAMEBUFFER,this.targets[next].buffer);
        gl.useProgram(post.shader);
        gl.bindTexture(gl.TEXTURE_2D,this.targets[0].texture);
        gl.generateMipmap(gl.TEXTURE_2D);
        gl.activeTexture(gl.TEXTURE1);
        gl.bindTexture(gl.TEXTURE_2D,this.targets[this.front].texture);
        gl.uniform1i(post.scene,0);
        gl.uniform1i(post.previous,1);
        gl.uniform2f(post.size,w,h);
        const history=!switched && !resized && !scene.fresh && scene.playing && delta>0 && delta<160;
        const dt=history ? delta*.001 : 0;
        gl.uniform4f(post.warp,dt*(.04+.29*scene.kick+.06*scene.bass),
            dt*(.052+.17*scene.strike)*Math.sin(id+scene.phase*.37),
            history ? Math.exp(-dt*(5.4+id%4*1.3)) : 0, scene.snap);
        gl.drawArrays(gl.TRIANGLES,0,3);
        gl.activeTexture(gl.TEXTURE0);
        this.front=next;
        this.showLast();
        if (surface.style.display!=='block') surface.style.display='block';
        return true;
    }
    static bloom = `#version 300 es
precision highp float;
out vec4 frag;
uniform sampler2D scene,previous;
uniform vec2 size;
uniform vec4 warp;
void main(){
    vec2 uv=gl_FragCoord.xy/size;
    vec3 color=texture(scene,uv).rgb;
    float scale=log2(max(1.,min(size.x,size.y)/340.));
    vec3 nearGlow=textureLod(scene,uv,1.65+scale).rgb;
    vec3 farGlow=textureLod(scene,uv,3.9+scale).rgb;
    vec3 glow=nearGlow*nearGlow*.28+farGlow*farGlow*.34;
    color+=glow*(1.-color)*(.88+.3*warp.w);
    // Zoom and twist the prior frame in physical screen space. A decaying
    // light trail has a bounded lifetime even on sustained white highlights.
    vec2 p=gl_FragCoord.xy-.5*size;
    vec2 source=.5+((1.-warp.x)*p+warp.y*vec2(-p.y,p.x))/size;
    vec3 old=texture(previous,source).rgb*warp.z;
    frag=vec4(mix(color,max(color,old),.88),1.);
}`;
    static common = `#version 300 es
precision highp float;
out vec4 frag;
uniform vec2 res,clock;
uniform vec4 audio,rhythm,accents;
uniform highp sampler2D spectra;
#define STRIKE accents.x
#define DRIVE accents.y
#define SHIMMER accents.z
#define AGE accents.w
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
float band(float u){
    float x=sat(u)*30.;int i=int(x);
    return .1*mix(bands[i],bands[min(30,i+1)],fract(x));
}
float sampleAt(float u){
    float x=sat(u)*95.;int i=int(x);
    return mix(wave[i],wave[min(95,i+1)],fract(x));
}
float past(float u,float lag){
    return textureLod(spectra,(vec2(30.*sat(u),63.*sat(lag))+.5)/vec2(31,64),0.).r;
}
float stars(vec2 p,float scale){
    vec2 g=p*scale,cell=floor(g);
    float n=hash(cell), size=.035+.035*n;
    vec2 q=fract(g)-.17-.66*vec2(hash(cell+19.2),hash(cell-2.1));
    float d=length(q);
    return smoothstep(.835,1.,n)*beam(d,size)*(1.-smoothstep(.08,.17,d))*(.65+.31*sin(n*512.+clock.y*2.)+.9*S+.27*H);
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
        // 1. Solar Bloom
        `// Petal whorls wind at different speeds. A bass pulse folds through each rib.
vec3 paint(vec2 p){
    float r=max(.0001,length(p)),a=atan(p.y,p.x+1e-7),t=.31*DRIVE;
    vec2 dir=p/r;
    float pulse=exp(-2.4*AGE)*beam(r-.13-1.3*AGE,.09);
    float radius=.81+.17*B+.082*K+.055*pulse;
    float x=r/radius;
    vec2 dust=turn(.025*T)*p;
    float gas=fbm(2.65*dust+dir*.39+.25*sin(t+3.*p.yx));
    vec3 c=space(dust)*.68+vec3(.008,.077,.07)*sq(gas)*beam(x-.67,.8);
    float plume=noise2(12.*dir+vec2(t,-t)+x*1.7);
    float corona=beam(x-.21,.27)*(.32+sq(plume)*1.5);
    c+=vec3(.86,.19,.014)*corona*(.57+.29*pulse);
    for(int j=0;j<6;j++){
        float f=float(j)/5.;
        float twist=(.6-f)*sin(t*1.2+x*2.1)+.65*f+.28*M*sin(3.7*x-t);
        float theta=a-t*.59+twist+x*(.67-.96*f);
        float u=6.*theta;
        float chord=past(.54+.4*sin(a-t+f),f*.66);
        float tip=.95-.49*f+.045*sin(t*3.+f*5.)+.075*chord;
        float side=(x-.115)/(tip-.115);
        float arch=.5+.5*cos(u);
        float profile=pow(arch,.68+.64*f+.42*M);
        float d=side-profile;
        float sheet=smoothstep(.0,.28,side)*(1.-smoothstep(-.01,.01,d));
        float rim=beam(d,.012+.004*H);
        float rib=sqrt(max(.0,arch))*(1.-side);
        float veins=sin(63.*d+1.5*sin(14.*rib+T)+6.*side+f*12.-SHIMMER);
        float fiber=beam(veins,.2)*(.46+.54*sin(17.*rib-T*1.5+2.*u));
        float flare=pow(.5+.5*cos(3.*u-7.*x+T*1.2),8.);
        vec3 silk=mix(vec3(.002,.51,.76),vec3(.18,1.,.54),.5+.5*cos(3.*x+f*2.4-t));
        silk=mix(silk,vec3(1.,.39,.024),smoothstep(.15,.95,f));
        c*=1.-sheet*.28;
        c+=silk*(sheet*(.055+.24*abs(fiber)+.15*sq(rib))+.17*beam(d,.09)
            +rim*(.37+.66*chord+.8*flare));
        c+=vec3(1.,.87,.46)*rim*flare*(1.+2.*S);
    }
    float core=.135+.024*B+.012*K;
    float rays=.5+.5*cos(36.*a+6.*x-2.*T);
    c+=vec3(1.,.47,.045)*beam(x-core,.038)*(.8+2.*rays)
       +vec3(1.,.95,.56)*beam(x,.071)*4.;
    vec2 seeds=vec2(53.*a/TAU,2.6*log(x+.1)-.61*SHIMMER);
    vec2 cell=floor(seeds);
    cell.x=mod(cell.x+27.,53.);
    float n=hash(cell);
    vec2 grain=(fract(seeds)-.2-.6*vec2(n,hash(cell+1.)))*vec2(.42,1.);
    float spark=1.-smoothstep(.05,.15,length(fract(seeds)-.5)*.3);
    c+=vec3(1.,.82,.35)*beam(length(grain),.009+.012*H)*smoothstep(.43,1.,n)*(1.+S*3.)*spark;
    return c;
}
`,
        // 2. Event Horizon
        `// Direct image of the hot disc and two images deflected around the shadow.
vec3 spiral(float radius,float a,float side){
    float r=clamp(radius,.4,5.);
    float lag=.34*sat((r-.4)*1.6);
    float heat=past(.18+.52*sat((r-.4)*.65),lag);
    float phase=a-DRIVE*1.55+.36*sin(4.*r-T*.38)+r*4.;
    vec2 trail=vec2(sin(phase),cos(phase));
    float f=noise2(trail*2.3+r*12.);
    float k=r+.003*f+.009*sin(phase*2.+r)*M;
    float dust=noise2(trail*3.+k*47.);
    float phaseGas=k*83.+1.55*f+.41*dust+.8*heat;
    float bandsOfGas=sin(phaseGas);
    float alias=smoothstep(.76,3.12,fwidth(phaseGas));
    float filaments=mix(beam(bandsOfGas,.28+.25*H),.27+.14*H,alias);
    dust=mix(dust,.53,.51*alias);
    float inner=.54+.039*B+.032*K;
    float edgeHeat=beam(r-inner,.23+.11*heat);
    float plasma=(.19+1.58*sq(dust)+filaments*(.51+.51*H))*(.36+f);
    float doppler=1.-.45*side;
    float plume=smoothstep(inner-.03,inner+.09,r)*(1.-smoothstep(1.,3.35,r));
    vec3 light=mix(vec3(.82,.082,.017),vec3(1.,.56,.17),sat(heat*.4+edgeHeat*.64-.26*side));
    return (light*plasma+vec3(.88,.74,.51)*sq(edgeHeat)*filaments*(.54+.54*S))
        *doppler*plume*(.05+.31/r+edgeHeat*1.18);
}
vec3 paint(vec2 p){
    p=turn(-.25+.12*sin(.22*T))*p;
    float r=max(.0001,length(p)),a=atan(p.y,p.x+1e-7);
    vec2 dir=p/r;
    float shadow=.388+.053*B+.026*K;
    float d=r-shadow;
    vec2 bend=turn(.035*T-.13/(r+.27))*(p-dir*(.4*shadow/(r+.05)));
    float dust=fbm(bend*3.+vec2(.054*T,1.23));
    vec3 c=space(bend)+vec3(.051,.086,.21)*pow(dust,3.);
    c+=vec3(.34,.083,.026)*beam(d,.31)*(.37+dust);
    float elevation=.137+.05*sin(.21*T)+.047*M+.016*K;
    float lens=shadow+.017;
    float q=max(.0,r-lens);
    float height=.31+.09*B+.04*STRIKE;
    float radial=.47+q*(1.68+.86*sq(dir.x))/(height+.18);
    float farSide=smoothstep(-.13,.14,dir.y);
    radial=mix(.47+q*8.8,radial,farSide);
    c+=spiral(radial,a,dir.x)*(.53+.47*farSide);
    c*=smoothstep(-.005,.022,d);
    c+=vec3(1.,.53,.16)*(1.-.53*dir.x)*(.21*beam(d,.041)+1.8*beam(d,.0047));
    c+=vec3(.45,.58,.94)*beam(d+.014,.002)*(.46+H);
    float y=p.y+.043*exp(-sq(p.x)*2.1);
    float plane=length(vec2(p.x,y/elevation));
    float z=y/elevation;
    float back=smoothstep(-.02,.03,z)*(1.-smoothstep(shadow,shadow+.42,abs(p.x)));
    float front=1.-back;
    c*=1.-front*.86*smoothstep(.47,.79,plane)*(1.-smoothstep(.89,2.15,plane));
    c+=spiral(plane,atan(z,p.x+1e-7),p.x/max(.001,plane))*front;
    c+=vec3(.56,.136,.024)*beam(y,.096)*beam(abs(p.x)-.78,.78)*(.28+.26*K)*smoothstep(.16,.67,abs(p.x));
    return c;
}
`,
        // 3. Vector Peaks
        `// Every wire spans the same pair of terrain samples, including under an overhang.
float heightAt(float x,float z,float lag){
    float outside=abs(x+.38*sin(z*.51+T*.28));
    float f=.29+.29*cos(x*2.5+z*.89)+.15*sin(1.9*z+x*4.);
    float energy=past(sat(.11*abs(x)+.09),lag);
    float hills=.74+.56*f+.24*noise2(vec2(x*4.,z*1.3));
    hills+=energy*(.82+.47*f)+.23*M*sin(6.*x+z*1.65);
    return hills*smoothstep(.36,2.26,outside)+.14*sin(z+x*2.)+.11*energy;
}
vec3 paint(vec2 p){
    if(p.y<-.6)p.y=-.6+(p.y+.6)*min(1.,.65/max(.01,res.y/res.x-.6));
    float horizon=-.096+.03*sin(T*.32);
    vec2 solar=p-vec2(.0,horizon+.374);
    float r=length(solar),size=.343+.045*B+.021*K;
    vec3 c=mix(vec3(.013,.008,.061),vec3(.58,.041,.12),exp(-3.8*abs(p.y-horizon)));
    vec2 sky=p+vec2(.009*T,.0);
    float nebula=fbm(sky*vec2(2.,8.)+.18*sin(4.*sky.yx+T*.1));
    c+=vec3(.20,.023,.127)*sq(nebula)*beam(p.y-horizon,.56);
    c+=space(sky)*smoothstep(.06,.64,p.y)*smoothstep(size,size+.09,r);
    c+=vec3(1.,.27,.028)*beam(r,.38)*.56;
    c+=vec3(.87,.19,.033)*beam(r-size,.067)*.3;
    float y=solar.y/size;
    float stripe=fract(y*7.-.51*DRIVE);
    float mask=smoothstep(-.018,.014,stripe-.3+.27*y+.12*H);
    vec3 sun=mix(vec3(1.4,.033,.12),vec3(2.3,1.28,.16),sat(.54+y*.51));
    c+=sun*(1.-smoothstep(size,size+pixel(),r))*mask;
    c+=vec3(.71,.03,.25)*beam(p.y-horizon-.06,.021)*(.44+.25*STRIKE);
    float path=DRIVE*2.45;
    float oldY=horizon,oldX=.0;
    for(int j=25;j>=0;j--){
        float row=float(j)-fract(path);
        float depth=1./(1.+row*.174);
        float z=row+path;
        float x=p.x/depth;
        float col=x*5.;
        float a=floor(col);
        float lag=sat((25.-row)*.041);
        float h0=heightAt(.2*a,z,lag);
        float h1=heightAt(.2*(a+1.),z,lag);
        float hill=mix(h0,h1,fract(col))*(1.-.91*smoothstep(.59,1.,depth));
        float y1=horizon+depth*(hill-1.45-.122*B+.12*K);
        float line=p.y-y1;
        float width=max(pixel()*.62,.0026*depth)*sqrt(1.+25.*sq(h1-h0));
        float along=sat((p.y-y1)/max(.002,oldY-y1));
        float lateral=mix(col,oldX,along);
        float offset=abs(fract(lateral+.5)-.5)*.2*depth;
        float stroke=beam(line,width);
        float rail=beam(offset,.0019+.0021*H);
        float fog=1.-smoothstep(19.,26.,row);
        vec3 neon=mix(vec3(1.24,.03,.31),vec3(.035,.29,1.33),smoothstep(.17,.79,depth));
        vec3 facet=mix(vec3(.007,.004,.023),neon*.15,sat(.08+abs(h1-h0)*2.3));
        float ripple=beam(row-23.+AGE*17.,1.2)*exp(-AGE*.83);
        vec3 land=facet+neon*(.083*beam(offset,.024)+.42*rail)*(.44+depth+.91*ripple);
        land+=neon*.17*beam(line,.033);
        c=mix(c,land,fog*(1.-smoothstep(-width,width,line)));
        c+=fog*(neon*(.54+.69*depth+1.25*ripple)*stroke+
            vec3(1.,.68,.72)*rail*stroke*(.44+2.1*S+1.43*H));
        oldY=y1;
        oldX=col;
    }
    return c;
}
`,
        // 4. Aurora
        `// Pleats cross as the wind pushes successive sheets of aurora past each other.
vec3 curtains(vec2 p){
    float t=.23*T;
    vec3 sky=mix(vec3(.004,.008,.033),vec3(.057,.162,.19),exp(-4.*abs(p.y)));
    sky+=space(p+vec2(t*.038,.0))*.53;
    float haze=fbm(p*vec2(1.9,4.)+vec2(t*.12,.0));
    sky+=vec3(.1,.26,.39)*sq(haze)*exp(-2.6*p.y);
    for(int j=0;j<14;j++){
        float z=float(j)/13.;
        float foldDepth=.5+.5*sin(z*5.7-1.31);
        float x=p.x*(.78+.26*z)+.089*p.y*p.x+foldDepth*.57;
        float a=2.35*x-.32*DRIVE+z*.39;
        float billow=.24*sin(a)+.126*sin(2.2*a+.85*cos(a+t)+t);
        float fold=.07*sin(6.*x+4.8*z+t*1.7+.55*sin(15.*x+t));
        float hair=noise2(vec2(43.*x+.74*sin(9.*x-t)-SHIMMER,12.*z+t*.8));
        float frequency=.49+.42*sin(1.9*x+.4*z+.32*t);
        float strand=past(frequency,z*.72);
        float lip=.45+foldDepth*.27+billow+fold*(1.+.56*M)+.058*strand
            +(.084*B+.055*K)*sin(2.7*x+z*5.+t);
        float d=(p.y-lip-.014*hair)/(.8+.45*strand+.23*B);
        float height=exp(-max(.0,d)*(3.1+1.2*z))*smoothstep(-.045,.066,d);
        float filament=noise2(vec2(163.*x-1.26*SHIMMER,5.*z+t+hair*.49));
        float ray=.21+.68*sq(hair)+(.47+.77*H+.61*S)*sq(filament);
        float crest=beam(d,.011+.008*strand);
        vec3 green=mix(vec3(.006,.76,.51),vec3(.34,1.,.26),.5+.43*sin(a+3.*z+.61*t));
        vec3 tip=mix(vec3(.027,.18,.65),vec3(.49,.038,.33),smoothstep(.16,.51,d));
        vec3 silk=mix(green,tip,smoothstep(.04,.45,d));
        float arc=.56+.47*sq(cos(4.2*x-1.17*t+z*5.))+.4*strand;
        sky+=arc*(silk*height*ray*.183+green*crest*(.066+.11*hair+.042*STRIKE));
    }
    return sky;
}
vec3 paint(vec2 p){
    float h=p.y+.46;
    float ripple=.0;
    vec2 q=vec2(p.x,abs(h));
    if(h<0.){
        ripple=noise2(vec2(p.x*22.,p.y*143.-1.8*DRIVE))-.5;
        q.y*=1.55+.33*ripple;
        q.x+=ripple*(.14+.17*B)*min(.8,-h*2.);
        q.y+=ripple*(.035+.081*H);
    }
    vec3 c=curtains(q);
    for(int j=0;j<3;j++){
        float z=float(j);
        float x=q.x+.022*T*(z+.25);
        float ridge=.131+.196*abs(sin(x*1.55+1.7*z))+.323*(fbm(vec2(5.*x,5.2*z))-.54)-.095*z;
        ridge*=.48+.52*smoothstep(.18,1.26,abs(q.x));
        float stone=ridge-q.y;
        vec3 rock=vec3(.022,.059,.102)*exp(-1.03*z);
        float snow=beam(stone,.018)*sq(noise2(vec2((x-q.y*.51)*59.,q.y*11.)));
        c=mix(c,rock+vec3(.18,.34,.47)*snow,smoothstep(.0,pixel(),stone));
    }
    if(h<0.)c*=.36+.45*ripple;
    return c+vec3(.035,.108,.138)*beam(h,.014);
}
`,
        // 5. Hyperspace
        `// Exponential flight through a cloud. Trails follow the local bend of the flight path.
vec3 paint(vec2 p){
    float t=.36*T;
    vec2 focus=vec2(.34*sin(t*1.21),.22*cos(t*1.43));
    p-=focus;
    float r=max(length(p),.0004);
    float logR=log(.053+r);
    float bend=.12*sin(r*1.5+t)+.042*M*sin(2.*logR-t);
    vec2 dir=turn(.077*T+bend)*(p/r);
    float a=atan(dir.y,dir.x+1e-7);
    vec2 vortex=dir*(1.8+.34*sin(logR*2.-t))+vec2(.4*logR-.19*DRIVE,t*.28);
    float gas=fbm(vortex*1.5);
    float turbulence=fbm(vortex*2.4+gas*2.+.35*dir);
    vec3 hot=vec3(.78,.078,.29);
    vec3 ice=vec3(.023,.39,.98);
    vec3 jets=mix(ice,hot,.46+.45*sin(2.*a+.9*sin(t)+gas*3.));
    vec3 c=vec3(.002,.004,.019)+jets*pow(turbulence,3.)*(.49+.61*gas);
    c+=vec3(.14,.36,1.)*beam(r,.31)*(.36+gas);
    float shock=beam(r-.074-2.3*AGE,.095+.14*AGE)*exp(-AGE*3.4);
    c+=jets*(.22+.52*turbulence)*shock;
    for(int j=0;j<8;j++){
        float layer=float(j);
        float lanes=63.+21.*layer;
        float sector=lanes*a/TAU+layer*.371;
        float id=mod(floor(sector),lanes);
        vec2 seed=vec2(id,layer+5.);
        float n=hash(seed);
        float q=hash(seed+21.4);
        float speed=.41+.073*layer+.36*n;
        float s=fract(DRIVE*speed*.235+q);
        float head=exp(4.12*s-3.14);
        float trail=head*(.104+.17*B+.26*K+.19*M*n+.15*shock);
        float x=TAU*(fract(sector)-.2-.6*n)/lanes*r;
        float y=r-head;
        float w=max(.43*pixel(),(.00084+.0021*n+.0011*H)*(.47+r));
        float l=clamp(-y/max(.002,trail),.0,1.);
        float dy=y+l*trail;
        float streak=beam(x,w*(1.-.66*l))*beam(dy,w*1.2)*sq(1.-l);
        float halo=beam(x,3.8*w)*beam(dy,3.5*w)*(1.-l);
        float star=beam(length(vec2(x,y)),w*1.96);
        float glint=beam(x,w*4.)*beam(y,w*.55);
        float heat=smoothstep(.034,.37,s)*(1.-smoothstep(.88,1.,s));
        vec3 color=mix(jets,vec3(.16,.69,1.),n*.74);
        color=mix(color,vec3(1.,.45,.19),smoothstep(.86,1.,q));
        float fade=smoothstep(.0,.20,min(fract(sector),1.-fract(sector)));
        float gain=fade*heat*(.17+1.48*sq(n))*(.73+.45*past(q,.42*s));
        c+=gain*(color*(1.18*streak+.20*halo)+vec3(.87,.93,1.)*(.92*star+glint*(.24+2.1*S)));
    }
    c+=vec3(.44,.75,1.)*beam(r,.056+.017*K)*1.9;
    c+=vec3(.31,.45,.98)*beam(p.y,.0049)*beam(p.x,.36)*(.44+.58*STRIKE);
    return c;
}
`,
        // 6. Prism Tunnel
        `// Hexagonal ribs. Reflecting bevels separate the smoked glass wall panels.
vec3 prismLight(float h){
    return .021+.96*pow(.5+.5*cos(TAU*(h+vec3(.0,.665,.335))),vec3(2.2));
}
vec3 paint(vec2 p){
    float t=.32*T;
    p*=1.-.039*B-.024*K;
    p-=vec2(.24*sin(t),.17*cos(1.42*t));
    float r=max(.002,length(p));
    float z=-log(r);
    float twistWave=.29*sin(2.51*z-t)+.11*sin(z*4.3+t*.73);
    float twist=t*.48+.54*z+twistWave+.11*M*sin(2.4*z+T);
    vec2 q=turn(twist)*p;
    float sector=atan(q.y,q.x+1e-7)*3./PI;
    float angle=(fract(sector+.5)-.5)*PI/3.;
    float side=mod(floor(sector+.5),6.);
    float u=tan(angle)*.8660254;
    float depth=-log(max(.002,r*cos(angle)));
    float count=4.65*depth+DRIVE*1.46;
    float ring=floor(count);
    float v=fract(count);
    float edgeDist=.5-abs(u);
    float heard=past((side+.5)/6.,sat(.24*depth+.16));
    float level=.79+.26*heard;
    float echo=exp(-1.59*AGE)*beam(depth-2.3+4.8*AGE,.35);
    float hue=.062*T+.235*depth+.17*sin(t+.41*depth)+.064*mod(side,2.);
    vec3 color=prismLight(hue);
    vec3 other=prismLight(hue+.152);
    float reflection=.5+.5*cos(9.*u+1.3*sin(t+side)+v*.74);
    float shard=abs(v-.5-.56*u*sign(mod(side,2.)-.5));
    float glint=pow(reflection,10.);
    vec3 c=(.018+.11*reflection+.035*glint)*color;
    c+=other*(.083*beam(shard,.15)+.19*beam(shard,.017))*(.32+M);
    c+=other*(.12*beam(edgeDist,.123)+.37*beam(edgeDist,.019));
    float rail=.104+.077*B+.022*K;
    float bar=min(v,1.-v);
    float aa=min(.099,.004+pixel()/r*2.7);
    float glass=smoothstep(.0,aa,rail-bar);
    float facet=smoothstep(.0,aa,bar-.53*rail);
    vec3 bevel=mix(color*.048,color*(.5+.41*glint),facet);
    c=mix(c,bevel,glass);
    c+=color*(.47*beam(bar,.12)+.93*beam(bar,.018+aa))*(level+.37*K+echo);
    c+=vec3(.99,.89,1.)*beam(bar-rail,.012+aa*.53)*(.21+.69*glint+.66*echo);
    c+=other*beam(bar-.248,.014+aa*.48)*(.11+.22*heard);
    float prism=abs(u)-(.34-.037*B-.034*heard);
    float runner=beam(v-.5,.28)*smoothstep(.64,.92,.5+.5*sin(2.*ring-2.8*SHIMMER+side*PI/3.));
    c+=other*beam(prism,.012)*(.46+runner*(2.2+1.8*S));
    float lamps=beam(sin(PI*19.*u),.24+.27*H)*beam(v-.39,.027+aa);
    c+=vec3(.89,.96,1.)*lamps*(.42+.69*heard+.77*S);
    float corner=beam(edgeDist,.035)*beam(bar,.11);
    c+=vec3(1.)*corner*(.47+.88*H+1.43*STRIKE);
    c*=smoothstep(.035,.46,r)*(.63+.21*heard+.51*echo);
    c+=vec3(.81,.57,1.)*beam(r,.063)*(.76+.59*B);
    return c;
}
`,
        // 7. Jellyfish
        `// Each pulse narrows the bell and launches a wave down the oral arms.
vec3 medusa(vec2 p,float id){
    float t=.76*DRIVE+id;
    float frame=1.-smoothstep(1.28,1.85,abs(p.x));
    frame*=1.-smoothstep(1.69,2.14,-p.y);
    frame*=1.-smoothstep(.81,1.37,p.y);
    if(frame<=.0)return vec3(.0);
    float pump=.5-.5*cos(2.16*t+id);
    float inhale=.46*pump+.34*B+.27*K;
    float width=.581-.117*inhale;
    float height=.471+.111*inhale;
    p.y-=.088*pump+.044*B;
    vec2 q=p/vec2(width,height);
    float r=length(vec2(q.x,max(.0,q.y)));
    float x=asin(clamp(q.x,-1.,1.));
    float skirt=.087*sin(x*12.+.41*sin(4.*x+t)+t)+.05*cos(4.*x+t*1.5);
    float rim=q.y-skirt+.064*cos(x);
    vec3 cyan=vec3(.031,.69,1.);
    vec3 lilac=vec3(.51,.19,1.);
    vec3 pearl=vec3(.59,1.,.99);
    vec3 c=cyan*.048*beam(r,.94)*beam(q.y-.59,.68);
    c+=lilac*.15*beam(length(vec2(q.x*1.14,q.y-.12)),.46);
    if(q.y<.4){
        float cap=1.-smoothstep(.245,.4,q.y);
        float z=max(.0,-p.y+.057);
        float flow=.15*sin(4.*z-2.36*t)+.053*sin(8.*z-1.36*t);
        float pulse=exp(-AGE*2.4)*beam(z-.99*AGE,.22);
        float stream=p.x-z*flow*(1.+M*.41);
        int hairs=id>.0?12:21;
        for(int j=0;j<hairs;j++){
            float i=float(j),k=hash(vec2(i,id+31.));
            float lane=sin(i*2.4);
            float inject=past(.23+.69*k,sat(z*.67));
            float phase=z*(5.+4.1*k)-1.61*t+i*2.4;
            float path=lane*width*(.90-.26*z)+z*(.065+.064*inject+.066*pulse)*sin(phase);
            float strand=stream-path-.023*sin(2.21*phase+2.6*z);
            float d=length(vec2(strand,max(.0,p.y-.046)));
            float taper=cap*(1.-smoothstep(.45+.41*k,1.6+.45*k,z));
            float thick=.0016+.0028*k+.001*H;
            float shine=.5+.5*cos(16.*z+i*4.-2.79*SHIMMER);
            float light=beam(d,thick)*(.25+shine*.31+.68*pulse)+.097*beam(d,thick*4.);
            c+=mix(cyan,lilac,k)*taper*(.28+.7*k)*light;
            c+=pearl*beam(d,.005)*pow(shine,17.)*taper*(.34+.88*S);
        }
        for(int j=0;j<5;j++){
            float k=float(j);
            float u=7.3*z+sin(14.*z-t+k)-1.74*t+k*2.23;
            float curl=.088*sin(u)+.024*sin(3.*u+T);
            float y=stream-(k-2.)*.081-curl;
            float twist=.054+.025*sin(u+.75)+.015*cos(2.*u+T)+.007*H;
            float d=y/max(.013,twist);
            float flare=sq(.5+.5*sin(k+3.*u+.75*d+4.*sin(u*2.)));
            float glow=beam(d,.81)*(.088+.36*flare+.19*pulse)+beam(abs(d)-.81,.116)*.19;
            float lace=beam(d,.94)*beam(cos(8.*d+u),.19)*(.19+.31*H);
            float lengthFade=(1.-smoothstep(.56+.097*k,.92+.092*k,z))*(1.-smoothstep(.026,.12,p.y));
            c+=mix(lilac,cyan,.45+.45*sin(k+z))*(glow+lace)*lengthFade;
        }
    }
    if(r<1.24&&q.y>-.43){
        float shell=(1.-smoothstep(1.07,1.24,r))*smoothstep(-.43,-.27,q.y);
        float skin=1.-smoothstep(.984,1.012,r);
        float top=smoothstep(-.044,.038,rim);
        float azimuth=atan(q.x,sqrt(max(.001,1.-sq(r))));
        float veins=12.*azimuth+.61*sin(5.*q.y+2.*azimuth+t)+.38*M*sin(7.*q.y-t);
        float rib=beam(sin(veins),.16+.11*H);
        float fiber=beam(sin(4.*veins+1.81*cos(6.*q.y+t)),.18);
        float bulb=beam(length(vec2(q.x*1.1,q.y-.2)),.52);
        float organ=beam(q.y-.25-.11*cos(8.*x+t),.115)*beam(x,.53);
        float folds=.5+.5*sin(2.*veins);
        vec3 hood=mix(lilac,cyan,smoothstep(.0,.91,q.y));
        vec3 flesh=hood*(.071+.111*folds+.28*sq(r)+.15*bulb);
        flesh+=vec3(.52,.14,.45)*organ*(.46+folds+.67*STRIKE);
        flesh+=pearl*(.17*rib+.083*fiber)*(.24+.81*sq(r));
        float speck=stars(q-.041*vec2(sin(t),t),23.)*1.51;
        flesh+=pearl*(speck+.28*beam(r-.89,.035))*smoothstep(.25,.91,r);
        c*=1.-.45*skin*top;
        c+=flesh*skin*top;
        c+=pearl*shell*top*(.49*beam(r-.99,.016)+.33*beam(r-.969,.043));
        c+=skin*shell*(lilac*.54*beam(rim,.13)+pearl*beam(rim,.024)*(.32+.74*sq(folds)+.46*S));
    }
    return c*frame;
}
vec3 paint(vec2 p){
    float t=.29*T;
    float shaft=fbm(vec2(p.x*4.3-p.y*1.84+.51*sin(t),.71+.16*T));
    vec3 c=vec3(.001,.012,.036)+vec3(.001,.143,.235)*sq(shaft)*exp(1.28*(p.y-.14));
    c+=vec3(.017,.17,.27)*beam(length(p-vec2(.31,1.4)),.78);
    c+=vec3(.38,.76,.96)*(.37*stars(p-vec2(.026*sin(t),.071*T),13.)
       +.25*stars(p-vec2(.072*sin(t),.041*SHIMMER),32.));
    vec2 drift=vec2(.17*sin(t*1.33),.077*cos(t*1.71));
    c+=medusa(turn(-.24)*(p-vec2(-1.04,.18)-drift*.47)*2.64,2.1)*.39;
    c+=medusa(turn(.26)*(p-vec2(1.17,-.11)-drift*.36)*3.1,3.5)*.27;
    c+=medusa(turn(.12+.17*sin(t*.8))*(p-vec2(.0,.18)-drift),.0);
    return c;
}
`,
        // 8. Double Helix
        `// Analytic cylinders and spheres permit the two chains to occlude each other.
vec3 molecule(float x,float side){
    float twist=4.55*x+1.19*DRIVE+.28*sin(2.8*x-.73*T);
    float radius=.358+.086*B+.051*K+.038*M*cos(4.*x-T);
    float axis=.127*sin(2.4*x+.41*T);
    return vec3(x,axis+side*radius*cos(twist),side*radius*sin(twist));
}
void bond(inout vec4 surface,inout vec3 halo,vec2 p,vec3 a,vec3 b,float radius,vec3 pigment,float impulse){
    vec3 axis=b-a;
    float f=sat(dot(p-a.xy,axis.xy)/max(.000001,dot(axis.xy,axis.xy)));
    vec3 center=mix(a,b,f);
    vec2 v=p-center.xy;
    float r=radius*(1.+.44*center.z);
    float d=length(v);
    float depth=center.z+sqrt(max(.0,r*r-d*d));
    if(dot(axis,axis)<.000001)depth+=.55*r;
    float glisten=.81+impulse*.36;
    float taper=1.-smoothstep(.054,.107,d);
    halo+=pigment*(.07+.14*impulse)*beam(d,r*1.77)*(.58+center.z)*taper;
    if(d>r+.66*pixel()||depth<surface.w)return;
    vec2 xy=v/r;
    vec3 normal=vec3(xy,sqrt(max(.0,1.-dot(xy,xy))));
    vec3 key=normalize(vec3(-.42,.62,.71));
    float light=sat(dot(normal,key));
    float white=pow(sat(dot(normal,normalize(key+vec3(.0,.0,1.)))),29.);
    float fresnel=sq(1.-normal.z);
    vec3 c=pigment*(.082+.82*light+.76*fresnel+.163*impulse)+vec3(.79,.9,1.)*white*glisten*1.32;
    c+=pigment*beam(normal.y+.64,.133)*.52+vec3(.89,.94,1.)*fresnel*.34;
    c*=.85+center.z*.78;
    float coverage=1.-smoothstep(r-.67*pixel(),r+.67*pixel(),d);
    surface=vec4(mix(surface.rgb,c,coverage),depth);
}
vec3 paint(vec2 p){
    float portrait=smoothstep(.0,.91,res.y/res.x-.8);
    p=turn(-.27-.14*sin(.28*T)-portrait*.98)*p;
    vec2 cloud=p+vec2(.048*T,.076*sin(.47*T));
    float mist=fbm(cloud*2.08);
    vec3 c=mix(vec3(.029,.16,.33),vec3(.39,.029,.123),sat(.5+.51*sin(p.x+T*.36)))*sq(mist);
    c+=vec3(.83,.72,1.)*(.48*stars(cloud,9.)+.52*stars(p-.036*T,21.));
    c+=vec3(.023,.084,.126)*beam(p.y-.16*sin(2.*p.x-.19*T),.42);
    float scroll=.098*T;
    float spacing=.109;
    float at=floor((p.x+scroll)/spacing);
    vec3 rose=vec3(1.,.046,.195);
    vec3 teal=vec3(.013,.71,.96);
    // Ionized gas streams off both chains. The bass wave travels along the axis.
    float shock=beam(abs(p.x)-1.94*AGE,.26)*exp(-AGE);
    float spin=4.55*p.x+1.19*DRIVE+.28*sin(2.8*p.x-.73*T);
    float y=p.y-.127*sin(2.4*p.x+.41*T);
    for(int j=0;j<6;j++){
        float f=float(j)/5.;
        float az=spin+.72*f+.06*sin(T-5.3*p.x+2.*f);
        float rail=(.42+.21*f+.073*B+.07*shock+.026*M*cos(3.*az))*cos(az);
        float nearSide=.43+.31*sin(az);
        float trail=beam(y-rail,.006+.005*f);
        float other=beam(y+rail,.006+.005*f);
        float glint=.5+.5*cos(2.*az-T+3.*f);
        float glow=(.116+.096*glint+.24*shock)*(1.-.81*f);
        c+=glow*(rose*nearSide*(trail+.16*beam(y-rail,.075))
            +teal*(1.-nearSide)*(other+.16*beam(y+rail,.075)));
    }
    c+=vec3(.49,.49,1.)*shock*beam(y,.16)*.26;
    vec4 surface=vec4(c,-1.5);
    vec3 halo=vec3(.0);
    vec3 first=molecule((at-2.)*spacing-scroll,1.);
    vec3 second=molecule(first.x,-1.);
    for(int j=-1;j<3;j++){
        float idx=at+float(j);
        float x=idx*spacing-scroll;
        vec3 a=molecule(x,1.);
        vec3 b=molecule(x,-1.);
        float seq=hash(vec2(idx,4.2));
        float charge=past(seq,sat(abs(.37*x)));
        float ripple=beam(abs(x)-1.94*AGE,.23)*exp(-AGE);
        float flash=pow(.5+.5*cos(6.4*x-3.35*SHIMMER),5.);
        float light=charge+.65*H+ripple+flash*(.49+S);
        float thickness=.012+.006*M+.004*charge;
        vec3 base=mix(vec3(.97,.42,.081),vec3(.57,.32,.91),seq);
        vec3 mid=mix(a,b,.5+.074*sin(8.*x-T)+.071*STRIKE);
        bond(surface,halo,p,a,mid,thickness,mix(base,rose,.31),light);
        bond(surface,halo,p,mid,b,thickness,mix(base,teal,.27),light);
        bond(surface,halo,p,mid,mid,.021+.01*charge+.009*H,vec3(.92,.75,.38),light);
        bond(surface,halo,p,first,a,.022,rose,light);
        bond(surface,halo,p,second,b,.022,teal,light);
        float bead=.043+.011*charge+.006*ripple;
        bond(surface,halo,p,a,a,bead,rose,light);
        bond(surface,halo,p,b,b,bead,teal,light);
        first=a;second=b;
    }
    return surface.rgb+halo;
}
`,
        // 9. Crystal Garden
        `// Quartz rosettes. Each prism has a separate termination, cleavage and inclusions.
vec3 crystal(vec3 under,vec2 p,float count,float spin,float depth,float size,float width){
    float wedge=TAU/count, id=floor((atan(p.y,p.x+.000001)+spin)/wedge+.5);
    vec2 q=turn(spin-id*wedge)*p;
    float shard=mod(id,count);
    float seed=hash(vec2(shard,depth));
    float energy=past(.1+.84*seed,depth*.18);
    float tip=size*(.86+.2*seed+.095*energy+.095*B+.065*K+.07*sin(T*.87+seed*22.));
    q.x-=tip;
    float w=width*(.90+.19*M+.034*STRIKE+.12*sin(seed*17.+T*.64));
    vec2 pt=q/w;
    float twinkle=pow(.5+.5*sin(seed*81.+SHIMMER*2.),6.)*(.25+1.48*H+1.96*S);
    vec3 glint=vec3(.68,.94,1.22)*twinkle*(beam(length(q),.019+.011*H)+
        .65*(beam(q.x,.002)*beam(q.y,.073)+beam(q.y,.002)*beam(q.x,.088)));
    float side=abs(pt.y)-1.+max(0.,-q.x-tip*.25)*.84/tip;
    float roof=pt.x*.62+abs(pt.y);
    float d=max(max(roof,side)*w,-q.x-tip);
    if(d>pixel()*1.6)return under+glint;
    float x=pt.y-.46*sin(seed*19.+T*.32);
    float shoulder=pt.x+2.43-.86*abs(pt.y);
    float face=step(0.,x)-.64*step(.53,abs(x))+.64*step(0.,shoulder);
    float ray=sin(face*3.7+shard*1.77+T*.72);
    float cut=abs(fract(1.3*pt.x+.84*abs(pt.y)+seed*7.)-.5);
    float vein=beam(cut,.016)*(.1+.6*noise2(pt*2.5));
    float tint=.55+.42*sin(seed*6.+depth+T*.27+face*1.23);
    vec3 color=mix(vec3(.62,.1,.58),vec3(.035,.92,1.),tint);
    float fresnel=beam(x,.055)+beam(side,.064)+beam(shoulder,.065)+beam(roof,.06);
    float caustic=beam(sin(3.9*x+.18*pt.x+T*.44+face),.15);
    float flame=beam(q.x+tip*(.43+.29*sin(T*.91+seed*6.)),.08+.11*M);
    vec3 prism=color*(.055+.22*sq(ray+.35)+.46*caustic+.31*flame+vein);
    prism+=vec3(.64,.86,1.)*(fresnel*(.34+.38*energy)+.8*pow(max(ray,0.),16.)*step(.0,shoulder));
    prism+=under*.22+vec3(.13,.045,.27)*beam(q.x+tip,.27);
    return mix(under,prism,.94*(1.-smoothstep(-pixel(),pixel(),d)))+glint;
}
vec3 paint(vec2 p){
    float r=length(p);
    vec2 v=turn(.09*T)*p;
    float mist=fbm(v*2.+vec2(0,T*.075));
    vec3 c=space(v*.91)+vec3(.07,.08,.19)*mist*mist;
    c+=vec3(.04,.18,.34)*beam(r-.68,.32)*mist;
    c+=vec3(.19,.055,.17)*beam(r-.98,.26)*sq(noise2(v*4.1));
    c=crystal(c,p,32.,.15*T,4.,1.21,.063);
    c=crystal(c,p,21.,-.12*DRIVE,3.,.91,.097);
    c=crystal(c,p,13.,.16*T,2.,.665,.109);
    c=crystal(c,p,9.,-.19*T,1.,.445,.102);
    c=crystal(c,p,6.,.23*DRIVE,0.,.273,.081);
    c+=vec3(.33,.73,1.)*(beam(r,.058+.04*K)+.13*beam(r,.19));
    return c+vec3(.69,.94,.99)*stars(v*1.1-vec2(.12,.045)*SHIMMER,12.)*(.46+H);
}
`,
        // 10. Lava Lamp
        `// Hot wax. Differentiating the metaball potential gives a continuous curved meniscus.
vec3 wax(vec2 p,float z){
    vec3 field=vec3(0.);
    for(int i=0;i<13;i++){
        float n=float(i), seed=hash(vec2(n,17.+z)), phase=seed*TAU;
        float t=DRIVE*(.24+.17*seed)+phase+z*2.;
        vec2 v=vec2(1.34*sin(n*2.41+T*.18+.7*cos(t)),1.29*sin(t+.62*cos(n*3.21)));
        if(i<3)v*=vec2(.41,.63);
        float size=(.109+.16*sq(.5+.5*sin(n*4.1+z))+.043*B+.025*K);
        size*=.87+.27*past(.07+seed*.81,.32*z)+.1*sin(t*1.2);
        vec2 aspect=vec2(1.,.91+.18*sin(n+t));
        vec2 q=(p-v)*aspect;
        float f=1./(.001+dot(q,q));
        field+=size*size*f*vec3(1.,q*aspect*f);
    }
    return field;
}
vec3 paint(vec2 p){
    vec2 uv=p*.95;
    uv.x+=.05*sin(uv.y*3.5+T)+.043*M*sin(6.*uv.y-.9*T);
    vec3 back=wax(uv*1.21+vec2(.32,-.17),1.);
    float depth=sat(back.x);
    vec3 c=vec3(.014,.002,.043)+vec3(.097,.005,.25)*sq(depth)+vec3(.27,.017,.16)*beam(back.x-1.,.25);
    c+=vec3(.44,.048,.019)*exp(-2.8*abs(p.y+1.));
    vec3 field=wax(uv,0.);
    float m=field.x;
    float d=(1.-m)/max(2.*length(field.yz),.3);
    c+=vec3(.42,.016,.016)*beam(m-1.,.28);
    if(m>.69){
        vec3 normal=normalize(vec3(field.yz/max(1.,m*m),.26+2.1*sqrt(max(0.,m-1.))));
        vec2 q=uv+.17*normal.xy;
        q+=.18*vec2(sin(3.*q.y+T*.55),sin(3.*q.x-T*.44));
        float flow=fbm(q*2.93-vec2(0.,T*.24));
        float stripe=beam(sin(flow*18.+3.4*q.y+T*.6),.16+.18*M);
        vec3 mat=mix(vec3(.42,.003,.062),vec3(1.25,.041,.012),smoothstep(.03,.9,normal.z));
        mat=mix(mat,vec3(1.79,.77,.061),sat(1.52*flow-.29*uv.y-.18)*normal.z);
        mat+=vec3(.34,.09,.006)*stripe*normal.z;
        vec3 r=reflect(vec3(0.,0.,-1.),normal);
        mat+=vec3(1.,.52,.22)*pow(max(0.,dot(r,normalize(vec3(-.67,.82,.27)))),16.);
        mat+=vec3(1.1,.58,.37)*beam(r.x+.46,.065)*smoothstep(.0,.71,r.y);
        mat+=vec3(.84,.13,.4)*sq(1.-normal.z)+vec3(.65,.22,.04)*beam(r.y+.66,.17);
        mat+=vec3(1.,.44,.23)*beam(d,.009);
        c=mix(c,mat,1.-smoothstep(-1.33*pixel(),1.33*pixel(),d));
    }
    for(int i=0;i<2;i++){
        float j=float(i);
        vec2 q=(p+vec2(.062*sin(2.*p.y+T*.62+j),-SHIMMER*(.12+j*.035)))*(4.3+j*4.);
        float rnd=hash(floor(q)+19.), radius=.024+.074*sq(rnd)+.029*H+.011*S;
        vec2 f=fract(q)-.28-.41*vec2(rnd,hash(floor(q)));
        float b=length(f);
        c+=vec3(.96,.54,.27)*smoothstep(.4,.92,rnd)*(.39+H+S)*
           (beam(b-radius,.016)*(max(0.,.47-.28*f.y/radius))+.54*beam(length(f+vec2(.026,-.049)),.035));
    }
    return c;
}
`,
        // 11. Arc Reactor
        `// A turbine seen through its coils. Separate flywheels sample live and trailing harmonics.
float spoke(float a,float n){ return abs(fract(a*n/TAU+.5)-.5); }
vec3 paint(vec2 p){
    vec2 lean=.07*vec2(cos(T*.47),sin(T*.36));
    p*=1.034+dot(lean,p)-.048*B-.044*K;
    float r=length(p),a=atan(p.y,p.x+.000001), aa=pixel();
    float t=DRIVE*.24;
    vec3 ice=vec3(.045,.78,1.36),hot=vec3(1.,.34,.053),metal=vec3(.27,.39,.48);
    float glint=pow(.5+.5*sin(a*4.+T*.59),6.);
    float spokeLight=.12+glint+.23*sin(7.*a-4.*t);
    vec3 col=vec3(.008,.015,.025)+metal*(.08+.09*glint)*beam(r-1.,.51);
    float turbine=spoke(a-1.2*r+t*.41,36.);
    col+=metal*(.064+.2*glint)*beam(turbine-.35,.06)*smoothstep(.86,1.,r);
    col+=hot*(.137+.41*H)*beam(spoke(a+1.1*r-t*.31,24.),.05)*beam(r-1.08,.19);
    float ph=a-t*.61;
    float freq=spoke(ph,1.)*2.;
    float amp=.48*past(freq,.07)+.52*band(freq);
    float gauge=1.-smoothstep(.09,.18,spoke(ph,120.));
    col+=mix(ice,hot,smoothstep(.39,.78,amp))*(.27+amp)*gauge*
         smoothstep(.895,.906,r)*(1.-smoothstep(.95+.26*amp,.96+.26*amp,r));
    col+=metal*(.21+.55*glint)*(beam(r-.897,.008)+beam(r-.862,.013)+beam(r-.807,.004));
    float pin=length(vec2(r-.84,spoke(a-t*.5,16.)*.32));
    col+=hot*(beam(pin,.013)+beam(spoke(a-t*.5,16.)-.36,.021)*beam(r-.843,.016));

    // Brushed copper induction blocks, with insulating gaps and polished edges.
    float y=spoke(a+t*.83,12.);
    float cap=max((abs(r-.713)-.086),.37*(y-.335))+.017*smoothstep(.27,.35,y);
    float winding=spoke(a+t*.83,96.);
    float copper=(.05+.59*beam(r-.747,.026)+.36*beam(r-.65,.023))*(.38+.62*glint);
    vec3 coil=hot*copper*(.26+1.13*beam(winding-.32,.14))+metal*(.12+.46*glint)*beam(cap,.005);
    coil+=vec3(1.,.79,.53)*beam(r-.747,.006)*beam(winding-.3,.12);
    col+=ice*(.35+.44*amp)*(beam(r-.69,.082)+beam(r-.587,.015));
    col=mix(col,coil,1.-smoothstep(-aa,aa,cap));
    col+=ice*.53*beam(y-.5,.05)*beam(r-.71,.079);

    float rotor=a-t*2.1+(.72+.24*M)*r;
    float plate=max(abs(r-.482)-.075,.2*(spoke(rotor,9.)-.421));
    vec3 steel=metal*(.14+.62*spokeLight+.17*sin(rotor*9.))*(.42+.55*beam(r-.53,.046));
    steel+=metal*(.31+.65*glint)*beam(plate,.006);
    steel+=ice*(.56+H+S)*beam(r-.478,.011)*(1.-smoothstep(.18+.125*H,.24+.125*H,spoke(rotor,9.)));
    col=mix(col,steel,1.-smoothstep(-aa,aa,plate));
    col+=hot*beam(r-.39,.005)*(.34+M)*(.2+.8*step(.19,spoke(a+3.*t,6.)));

    vec2 center=p+lean*.22;
    float d=length(center),iris=.216+.05*B+.032*K;
    float vane=spoke(atan(center.y,center.x+.000001)+d*1.91+t*3.3,24.);
    col+=ice*(.07+.16*glint+beam(vane,.071)*(.32+M))*
        smoothstep(iris-.015,iris+.02,d)*(1.-smoothstep(.348,.369,d));
    col+=metal*(.31+glint)*beam(d-.37,.009);
    float plasma=fbm(center*14.+vec2(T*1.47,.34*T));
    float arc=beam(d-iris+.065*(plasma-.49),.008+.011*STRIKE);
    col+=ice*(.074*beam(d,.48)+.52*beam(d-iris,.028)+arc*(1.12+M));
    col+=vec3(.34,.87,1.22)*exp(-8.6*d)*(.62+plasma*3.1+1.7*K);
    col+=vec3(.56,1.,1.)*beam(d,.076+.04*B)*1.62;
    return col+ice*beam(center.y,.006+.008*H)*beam(center.x,.58)*(.14+.49*P);
}
`,
        // 12. Torus Knot
        `// Find both projected turns of a trefoil, then resolve their depth at the tube surfaces.
vec3 braidPoint(float u,float phase,vec2 tilt,out vec2 tangent,out vec2 curvature){
    vec2 dir=vec2(cos(u),sin(u));
    float a=1.5*u+phase;
    float r=.506+.064*B+.039*K+(.227+.024*M)*cos(a);
    float z=.38*sin(a);
    tangent=vec2(-dir.y,dir.x)*r-1.5*(.227+.024*M)*sin(a)*dir+.57*cos(a)*tilt;
    curvature=-(r+2.25*(.227+.024*M)*cos(a))*dir-3.*(.227+.024*M)*sin(a)*vec2(-dir.y,dir.x)-2.25*z*tilt;
    return vec3(r*dir+z*tilt,z);
}
vec3 paint(vec2 p){
    vec2 v=turn(.19*DRIVE)*p;
    v.y*=1.12+.085*sin(T*.36);
    vec2 tilt=.156*vec2(sin(T*.52),cos(T*.41));
    float phase=.38*T,a=atan(v.y,v.x+.000001),r=length(v);
    float glow=fbm(2.15*v-.065*T);
    vec3 bg=vec3(.011,.006,.024)+space(p*.84+tilt*.24)*.55;
    bg+=vec3(.05,.11,.21)*glow*glow*beam(r-.52,.51);
    if(r>1.23)return bg;
    vec3 front=vec3(0.),rear=vec3(0.);
    float top=-2.,mask=0.,rearMask=0.;
    for(int j=0;j<2;j++){
        float u=a+float(j)*TAU;
        vec2 tanDir,curvature;
        for(int k=0;k<3;k++){
            vec3 ctr=braidPoint(u,phase,tilt,tanDir,curvature);
            float speed=dot(tanDir,tanDir);
            float denom=max(.47*speed,speed-dot(v-ctr.xy,curvature));
            u+=clamp(dot(v-ctr.xy,tanDir)/denom,-.36,.36);
        }
        vec3 center=braidPoint(u,phase,tilt,tanDir,curvature);
        vec2 d=v-center.xy;
        float w=.091+.02*M+.011*K+.009*sin(4.*u-T*2.)+.015*past(.48+.39*sin(u),.11);
        float dist=length(d);
        vec3 hue=pal(.88+.45*sin(1.5*u-.38*T)+.082*cos(3.*u+phase));
        float falloff=(1.-smoothstep(.14,.28,dist))*smoothstep(.11,.24,r);
        bg+=hue*falloff*(.063*beam(dist-w,.059)+.13*beam(dist-w,.028));
        float aa=pixel();
        if(dist>w+aa)continue;
        vec2 n=vec2(-tanDir.y,tanDir.x)/max(length(tanDir),.0001);
        float x=clamp(dot(d,n)/w,-1.,1.), z=sqrt(max(0.,1.-x*x));
        float phi=atan(x,z+.000001);
        float angle=phi+u*3.5-DRIVE*1.21;
        float strand=.5+.5*cos(angle*5.);
        float thread=beam(sin(angle*13.),.18+.16*H);
        float streak=beam(sin(3.*u-1.8*SHIMMER+angle*.5+phi),.19);
        float etched=beam(sin(u*68.+phi*2.+T*4.),.19);
        vec3 coat=mix(hue,pal(.61+.28*sin(1.5*u-T*.38+angle)),strand);
        float diffuse=sat(.5+.5*dot(n*x,vec2(-.62,.78)));
        vec3 color=coat*(.089+.71*sq(strand)+.69*thread+.16*etched)*(.36+.85*diffuse);
        color+=mix(coat,vec3(1.),.48)*(.82*pow(strand,12.)+thread*.65)*streak*(.72+H+1.2*S);
        color+=vec3(.61,.91,1.)*(.42*beam(z-.25,.117)+.69*pow(diffuse,12.));
        color+=vec3(1.,.67,.38)*beam(strand-.92,.05)*beam(x+.31,.31);
        color*=.78+.94*center.z;
        float cover=1.-smoothstep(w-aa,w+aa,dist);
        if(center.z+w*z>top){
            rear=front; rearMask=mask;
            top=center.z+w*z; front=color; mask=cover;
        }else{
            rear=color; rearMask=cover;
        }
    }
    return mix(mix(bg,rear,rearMask),front,mask);
}
`,
        // 13. Spiral Galaxy
        `// Differential rotation carries the dust, clusters and young blue stars at different rates.
vec3 cluster(vec2 uv,float scale,float sparkle){
    vec2 g=uv*scale,cell=floor(g);
    float seed=hash(cell);
    vec2 f=fract(g)-.14-.72*vec2(hash(cell+6.2),hash(cell-3.7));
    float size=.03+.051*seed*seed+.009*H;
    float d=length(f),fire=beam(d,size)+.086*beam(d,.24);
    float flash=smoothstep(.94,1.,seed)*sparkle;
    fire+=flash*(beam(f.x,.013)*beam(f.y,.17)+beam(f.y,.016)*beam(f.x,.23));
    vec3 c=mix(vec3(.29,.52,1.),vec3(1.,.72,.39),hash(cell*.32));
    fire*=1.-smoothstep(.29,.49,max(abs(fract(g).x-.5),abs(fract(g).y-.5)));
    return c*fire*sq(seed)*(.72+.43*sin(seed*137.+SHIMMER*2.1)+.48*H+S);
}
vec3 paint(vec2 p){
    vec2 sky=turn(-.23-.13*sin(T*.24))*p;
    vec2 disk=sky;
    disk.y/=.48+.128*sin(.29*T);
    disk*=1./max(.51,1.+.105*disk.y+.063*B+.038*K);
    disk+=.026*vec2(sin(T*.21),cos(T*.27));
    float r=length(disk),theta=atan(disk.y,disk.x+.000001);
    vec3 c=vec3(.003,.006,.014)+vec3(.54,.74,1.)*stars(p*.81+T*.006,30.)*.51;
    float gas=fbm(sky*2.2+.031*T);
    c+=vec3(.043,.03,.095)*sq(gas)*beam(sky.y,.79);
    float sweep=2.93*log(.26+r)-.24*DRIVE+.16*sin(T*.36+r*4.);
    vec2 armSpace=turn(sweep)*disk;
    float lane=fbm(armSpace*4.45+T*.033);
    float knots=fbm(turn(-.22*DRIVE)*disk*12.25+3.2);
    float dust=fbm(turn(.14)*armSpace*6.1+vec2(.04*T,4.));
    float spiral=theta+sweep+.63*(lane-.5);
    float mainArm=beam(sin(spiral*2.),.248+.143*M);
    float spur=beam(sin(3.*spiral+knots*1.73+.32+.27*STRIKE),.23);
    float arm=mainArm+.46*spur;
    float fade=exp(-1.54*r*r);
    float clumps=smoothstep(.19,.84,knots*.66+lane*.34);
    float echo=past(.18+.5*sat(r*.65),sat(.62*r));
    float density=fade*(.23+1.94*arm)*(.21+1.54*clumps)*(.68+.42*echo);
    vec3 azure=mix(vec3(.13,.18,.59),vec3(.36,.62,1.),knots);
    vec3 glow=mix(vec3(1.,.43,.16),azure,smoothstep(.17,.78,r));
    c+=glow*(.49*density+.064*fade);
    c+=vec3(.83,.043,.092)*density*smoothstep(.52,.88,knots)*(.94+1.6*M);
    vec2 orbit=turn(-.265*DRIVE-.23*sin(r*4.+T*.19))*disk;
    c+=(cluster(orbit,39.,.48)+.79*cluster(orbit*1.06+7.5,83.,.23))*(.14+2.45*density);
    c+=vec3(.48,.23,.086)*exp(-4.8*r);
    float soot=smoothstep(.27,.68,dust)*beam(sin(spiral*2.+.69+1.26*(dust-.51)),.38);
    soot=max(soot,.83*smoothstep(.52,.84,dust)*fade);
    c*=1.-.92*soot*smoothstep(.105,.46,r);
    float heart=length(sky*vec2(1.,1.3));
    c+=vec3(1.17,.68,.32)*beam(heart,.114+.029*B)*1.46;
    c+=vec3(1.4,1.2,.83)*beam(heart,.053+.035*K)*2.34;
    c+=vec3(1.,.61,.36)*beam(sky.y,.005+.011*H)*beam(sky.x,.46)*(.31+.45*P);
    c+=cluster(p+.017*vec2(cos(T*.51),sin(T*.44)),8.1,1.33)*.44;
    return c;
}
`,
        // 14. Mirror Lake
        `// Alpenglow. A single landscape seen directly and in a rippled mountain lake.
float snowRidge(float x,float level){
    float u=x+.073*T*(.17+level*.23)+level*29.7;
    float hills=fbm(vec2(u*2.21,level*2.6+3.13));
    float crags=abs(noise2(vec2(u*7.,level))-.5);
    return (.057+.52*sq(hills)+.085*crags+.036*noise2(vec2(71.*u,level)))*(.81+.8*min(1.,abs(x)))*(1.-.33*level);
}
vec3 paint(vec2 p){
    p.y+=.088;
    float lake=max(-p.y,0.);
    float moonX=.26*sin(T*.23);
    vec2 uv=vec2(p.x,abs(p.y));
    float chop=0.,shock=0.;
    if(lake>0.){
        float depth=.33+lake;
        vec2 water=vec2(p.x*3.7,13.*log(depth)-1.54*T);
        chop=noise2(water*2.)-.5+.52*(noise2(water*vec2(3.,5.)-.91*T)-.5);
        float range=length(vec2(.41*(p.x-moonX),lake));
        float pulse=range-AGE*1.49;
        shock=sin(56.*pulse)*beam(pulse,.167)*exp(-1.78*AGE);
        float wake=.68*chop+shock*.22;
        uv.x+=wake*depth*(.21+.28*H+.16*B);
        uv.y=max(.0,uv.y+wake*(.065+.11*M)*sqrt(lake));
    }
    vec2 moon=uv-vec2(moonX,.493+.037*sin(T*.31));
    float d=length(moon),radius=.204+.036*B+.017*K;
    float air=exp(-3.21*uv.y);
    vec3 color=mix(vec3(.006,.016,.059),vec3(.69,.148,.18),air);
    color+=vec3(.36,.12,.08)*exp(-3.4*abs(uv.x-moonX))*exp(-2.7*uv.y);
    vec2 sky=uv+vec2(.008*T,0.);
    color+=space(sky*1.25)*(.37+.56*H)*smoothstep(.14,.6,uv.y);
    float curtain=.53+.105*sin(2.41*uv.x+.45*T)+.16*sin(5.*uv.x-.38*T);
    float strand=uv.x-.23*uv.y+sin(uv.y*2.+.31*T)*.1-.16*T;
    float rays=noise2(vec2(strand*17.,T*.25))*.6+noise2(vec2(strand*61.,T*.52))*.4;
    float veil=uv.y-curtain-.095*M-.082*noise2(vec2(strand*6.,0.));
    float lights=smoothstep(-.08,.054,veil)*exp(-max(veil,0.)*4.5);
    color+=mix(vec3(.18,.035,.29),vec3(.018,.38,.49),rays)*lights*(.22+1.05*M+STRIKE*.4)*(.36+sq(rays));
    color+=vec3(1.,.42,.136)*beam(d,.25)*.65+vec3(1.,.34,.165)*beam(d-radius,.038)*.39;
    if(d<radius+pixel()){
        float seas=fbm(moon*20.+vec2(T*.08,1.9));
        float shade=1.-.49*seas+.19*moon.y/radius;
        vec3 lunar=mix(vec3(1.74,.74,.23),vec3(1.93,1.55,.94),shade);
        color=mix(color,lunar*shade,1.-smoothstep(radius-pixel(),radius+pixel(),d));
    }
    float cirrus=fbm(vec2(uv.x*1.25+T*.037,uv.y*9.1+2.));
    color=mix(color,vec3(.31,.112,.22)+vec3(.55,.18,.065)*beam(d,.35),
        smoothstep(.48,.78,cirrus)*beam(uv.y-.32,.17)*.72);

    for(int i=0;i<3;i++){
        float j=float(i);
        float y=snowRidge(uv.x,j);
        float below=y-uv.y;
        if(below< -pixel())continue;
        float side=2.*smoothstep(-.21,.21,uv.x)-1.;
        vec2 rock=vec2(uv.x-.47*side*uv.y+.073*T*(.17+j*.23),uv.y);
        float fold=.71*noise2(rock*vec2(35.,7.)+j)+.29*noise2(rock*vec2(122.,69.));
        vec3 ridge=mix(vec3(.155,.079,.179),vec3(.008,.015,.04),j*.5);
        ridge*=.56+.58*fold;
        float snow=smoothstep(.49,.73,fold+uv.y*.51)*exp(-17.*max(0.,below))*(1.-.49*j);
        ridge+=vec3(.58,.32,.31)*snow*(.31+.72*beam(uv.x-moonX,.76));
        ridge+=vec3(.23,.082,.073)*beam(uv.x-moonX,.47)*(1.-.39*j);
        color=mix(color,ridge,smoothstep(-pixel(),pixel(),below));
    }
    float bank=.018+.072*smoothstep(.27,1.67,abs(uv.x));
    float trees=uv.x*87.+T*4.;
    float fir=hash(vec2(floor(trees),1.))*(1.-abs(fract(trees)-.5)*2.)*(.025+.051*min(1.,abs(uv.x)));
    color=mix(color,vec3(.005,.01,.029),1.-smoothstep(bank+fir-pixel(),bank+fir+pixel(),uv.y));
    if(lake>0.){
        color*=vec3(.59,.57,.82)*(.94-.27*chop);
        float path=beam(p.x-moonX+.31*chop,.085+.19*lake);
        color+=vec3(1.,.47,.19)*path*(.098+smoothstep(.22,.5,chop+.11*shock)*(.72+H+S));
        color+=vec3(.22,.39,.69)*sq(shock)*(.22+.61*B)+vec3(.009,.015,.034);
    }
    return color+vec3(.38,.12,.066)*beam(p.y,.005)*beam(p.x-moonX,.9);
}
`,
        // 15. Plasma Globe
        `// The globe is optically thick at grazing angles. Discharges terminate at
// different projected radii on the near and far sides of the glass.
vec3 discharge(vec2 p,float count,float spin,float layer){
    float r=length(p),a=atan(p.y,p.x+.000001)+spin;
    float wedge=TAU/count;
    float base=floor(a/wedge+.5);
    vec3 col=vec3(0.);
    for(int i=-1;i<=1;i++){
        float id=base+float(i);
        float seed=hash(vec2(mod(id,count),layer+13.));
        float hz=.09+.86*seed;
        float charge=past(hz,.25*layer);
        float t=.93*T+seed*17.;
        float reach=.77+.18*sin(t*.89)+.04*charge;
        if(layer<.5)reach=.961+.018*sin(t);
        float u=r/reach;
        if(u>1.32)continue;
        float bend=sin(PI*sat(u));
        float f=noise2(vec2(9.*u-2.3*T,seed*78.))-.5;
        float fine=noise2(vec2(28.*u-T*3.,t*1.5))-.5;
        float hair=noise2(vec2(93.*u,t*3.1))-.5;
        float path=.33*sin(t+.52*u)+.12*sin(3.*u-t*.78);
        path+=bend*(.30*sin(7.*u+1.75*t)+.23*f+.102*fine+.054*hair)*(.84+.43*M);
        float offset=(a-id*wedge)-wedge*path;
        float x=offset*r;
        float endFade=1.-smoothstep(.96,1.014,u);
        float contact=length(vec2(x,reach-r));
        float pulse=beam(r-AGE*2.22,.127)*exp(-AGE);
        float current=(.12+.72*charge+.74*sq(.5+.5*sin(t*1.42))+.54*pulse)*(.92-.25*layer);
        float w=.0032+.0032*charge+.0017*B+.0013*STRIKE;
        float bolt=beam(x,w)+.37*beam(x,w*3.4)+.058*beam(x,.041);
        float split=max(0.,u-.44-.11*sin(t));
        float branch=x+split*(.22*sin(seed*113.)+.23*f+.13*fine-.073*hair);
        bolt+=.69*beam(branch,w*.77)*smoothstep(.0,.11,split);
        vec3 tint=mix(vec3(.049,.38,1.34),vec3(1.29,.014,.27),smoothstep(.26,.88,seed+.11*u));
        col+=current*endFade*(tint*bolt+vec3(.7,.4,.78)*beam(x,w*.69));
        col+=current*vec3(1.,.108,.054)*(.59*beam(contact,.051)+1.61*beam(contact,.021));
        col+=current*vec3(1.,.71,.69)*beam(contact,.01+.011*H)*(.57+H+1.85*S);
    }
    return col;
}
vec3 paint(vec2 p){
    float radius=.844+.046*B+.032*K;
    vec2 uv=p/radius;
    float r=length(uv);
    vec3 edgeColor=vec3(.2,.25,1.);
    float haze=fbm(uv*2.+vec2(0.,T*.16));
    vec3 c=vec3(.009,.002,.022)+vec3(.29,.032,.26)*sq(haze)*beam(r-.87,.51);
    c+=edgeColor*.21*beam(r-1.,.053)+vec3(.73,.079,.26)*.13*beam(r-.98,.14);
    c+=space(p*.61)*.19;
    if(r>1.+pixel())return c;
    float z=sqrt(max(0.,1.-r*r));
    vec3 normal=vec3(uv,z);
    vec3 reflected=reflect(vec3(0.,0.,-1.),normal);
    vec2 q=uv*(1.+.036*(1.-z));
    vec3 light=discharge(q,11.,.22*DRIVE,0.)+discharge(q,8.,-.31*T,1.);
    vec3 glass=c+light+vec3(.2,.019,.089)*beam(r,.36);
    float electrode=.112+.032*B+.019*K;
    vec3 copper=vec3(1.,.21,.046);
    float shine=beam(length(uv-vec2(-.052,.053)),.037);
    vec3 core=copper*(.14+beam(r-electrode,.034))+.59*shine;
    core+=vec3(1.,.61,.19)*beam(r,.068+.018*B);
    glass=mix(glass,core,1.-smoothstep(electrode-pixel(),electrode+pixel(),r));
    glass+=copper*beam(r-electrode,.019)*1.36+vec3(1.,.64,.49)*beam(r-electrode,.006);
    glass+=vec3(.47,.055,.071)*beam(r-electrode,.13);
    float rim=beam(r-.992,.006)+.41*beam(r-.96,.016);
    glass+=mix(edgeColor,vec3(.99,.4,.69),sat(.5+.52*uv.y))*rim;
    float softbox=pow(max(dot(reflected,normalize(vec3(-.74,.84,-.13))),0.),41.);
    float strip=beam(reflected.x-.57,.036)*smoothstep(.16,.84,reflected.y)*smoothstep(.14,.66,r);
    glass+=vec3(.68,.81,.98)*(.29*softbox+strip*.24+.29*pow(1.-z,3.));
    return mix(glass,c,smoothstep(1.-pixel(),1.+pixel(),r));
}
`,
        // 16. Kaleidoscope
        `// A revolving chamber of cut glass. Repeated reflection tiles the inlaid lozenges.
vec2 mirrorFan(vec2 p,float count,float twist){
    float a=atan(p.y,p.x+.000001)+twist;
    float stepAngle=TAU/count;
    a=abs(mod(a+stepAngle*.5,stepAngle)-stepAngle*.5);
    return length(p)*vec2(cos(a),sin(a));
}
vec3 paint(vec2 p){
    float r=length(p);
    float swirl=.15*DRIVE+.17*sin(.57*T+2.1*r);
    vec2 q=mirrorFan(p,8.,swirl);
    float echo=past(.15+.59*sat(r*.74),sat(r*.63));
    q/=1.+.073*B+.032*K+.011*echo;
    float scroll=.053*T+.091*sin(.69*T);
    vec2 v=q;
    v.x-=.52+.08*sin(.47*T);
    v=mirrorFan(v,3.,.21*T);
    v=turn(.27*DRIVE+.109*M)*v;
    v+=vec2(.24*sin(.27*T),scroll);
    vec2 cell=v*vec2(3.5,4.7);
    vec2 a=fract(cell)-.5,b=fract(cell+.5)-.5;
    vec2 u=dot(a,a)<dot(b,b)?a:b;
    vec2 id=cell-u;
    float seed=hash(floor(2.*id+.5));
    vec2 local=abs(u)*2.;
    float filigree=1.-local.x-local.y;
    float cut=abs(local.x-local.y);
    float facet=step(local.x,local.y)+step(.48,local.x+local.y)+.51*sign(u.x*u.y);
    float shade=.5+.5*sin(facet*3.2+3.*T*.31+seed*17.);
    float tide=.18*sin(1.8*r-T*.37);
    vec3 jewel=pal(.51+tide+.38*seed+.091*facet+.059*sin(T*.43));
    jewel*=jewel;
    vec3 gold=vec3(1.17,.53,.097);
    vec3 col=jewel*(.059+.56*sq(shade)+.25*filigree);
    col+=jewel*(.75+.51*echo)*beam(cut,.083)*filigree;
    col+=vec3(.49,.91,.91)*beam(length(local),.115+.027*H)*(.42+.69*H+.35*S);
    col+=gold*(beam(filigree-.14,.032)*.37+beam(filigree,.048)*(.19+.64*shade));
    col*=1.-.81*beam(filigree-.073,.048);
    col+=vec3(1.,.87,.46)*beam(filigree,.045)*beam(cut-.56,.09)*(.37+.81*H+.55*S);
    // Curved brass ribs cast shadows onto the smaller moving facets underneath.
    vec2 arch=mirrorFan(q-vec2(.48+.06*M,0.),4.,.12*T);
    float rib=length((arch-vec2(.29,.29))*vec2(.89,1.28))-.345;
    float ring=beam(rib,.0042+.0017*M+.001*S);
    float light=.5+.5*sin(22.*arch.x+1.36*SHIMMER);
    col*=1.-.74*beam(rib+.019,.023);
    col+=gold*(.24+.87*light)*ring;
    col+=vec3(.78,.94,.91)*beam(abs(rib)-.013,.003)*(.1+.48*light);
    float flare=beam(rib,.013)*beam(arch.y-.11,.028);
    col+=vec3(1.15,.86,.39)*flare*(.73+1.9*H+1.4*S);
    return col*(.67+.48*beam(r-.47,.61))+gold*.36*beam(r,.076+.06*K);
}
`,
        // 17. Neon City
        `// Five terraces of spectral towers reflected in a wind-blown harbour.
vec3 paint(vec2 p){
    float sea=-.48+.04*sin(.24*T);
    float water=max(sea-p.y,0.);
    vec2 q=vec2(p.x,abs(p.y-sea));
    float wind=noise2(vec2(p.x*11.,p.y*181.+DRIVE*3.))-.5;
    float chop=noise2(vec2(p.x*26.+T,p.y*375.))-.5;
    q+=vec2(wind+.52*chop,.45*chop)*sqrt(water)*(.224+.13*B+.05*K);
    vec2 sun=q-vec2(.32+.24*sin(.14*T),.91+.06*sin(.28*T));
    float r=length(sun)-.324-.04*B-.027*K;
    vec3 dusk=vec3(1.,.115,.062);
    float mist=fbm(q*vec2(2.,8.)+vec2(.095*T,0.));
    vec3 col=space(q*.81)*(.52*smoothstep(.59,1.18,q.y))+vec3(.035,.008,.084);
    col+=dusk*(.26+.52*mist)*beam(r,.46)+vec3(.035,.115,.29)*beam(q.y-.55,.4);
    col+=mix(vec3(1.6,.09,.11),vec3(1.8,1.05,.36),sat(.46+sun.y*1.8))*
        (1.-smoothstep(-.003,.003,r))*(1.-.72*smoothstep(.58,.83,mist));
    col+=vec3(.98,.36,.19)*(.054*beam(r,.028)+.21*beam(r-.065,.002));
    for(int i=0;i<5;i++){
        float z=float(i)*.25;
        float x=q.x*(12.-9.5*z)+(.16+.35*z)*T+float(i)*43.;
        float cell=floor(x),u=fract(x)-.5;
        vec2 key=vec2(cell,i);
        float a=hash(key),b=hash(key+16.),c=hash(key+27.);
        float amp=past(c,.29*(1.-z));
        float roof=(.19+.63*a*a+.28*amp+.047*STRIKE*c)*(1.-.43*z)+.25*(1.-z)+.081*K*b;
        float v=(q.y-roof)*(12.-9.5*z);
        float width=.341+.146*b;
        float setback=.061+.173*a;
        float crown=.043+.258*abs(b-c);
        float side=width-abs(u);
        float wall=min(side,-v);
        wall=max(wall,min(side-setback,crown-v));
        wall=max(wall,min(side-setback-.082,crown+.12*a-v));
        float mast=(c-.5)*.39;
        float aerial=crown+.12*a+.47*c;
        wall=max(wall,min(.018-abs(u-mast),aerial-v));
        vec3 lamp=mix(vec3(.025,.68,1.),vec3(1.,.021,.24),smoothstep(.43,.6,b));
        if(wall>-.01){
            float front=smoothstep(-.24,-.23,u);
            vec3 stone=mix(vec3(.093,.067,.185),vec3(.002,.004,.016),sqrt(z));
            vec2 grid=(vec2(u,q.y*(12.-9.5*z))+.5)*vec2(6.+floor(6.*c),7.4+floor(4.7*c));
            float win=hash(floor(grid)+cell*12.);
            vec2 g=abs(fract(grid)-.5);
            float glass=(1.-smoothstep(.29,.39,g.x))*(1.-smoothstep(.11+.071*H,.24+.071*H,g.y));
            vec3 light=mix(lamp,vec3(1.,.65,.27),step(.82,win));
            float cascade=beam(fract(.056*floor(grid.y)-.47*SHIMMER+a)-.5,.069+.09*H);
            stone+=light*glass*smoothstep(.36,.56,win+amp*.17)*(.09+.84*z*z)*(.38+.62*front)*(1.+cascade*(.47+H+S));
            stone+=lamp*(.22+.83*M+.64*amp)*(beam(side-.04,.012)*step(.35,c)+
                beam(v+.034,.018)+.53*beam(u+.24,.009)*step(.51,a));
            float panel=box(vec2(u-.109,v+.44),vec2(.166,.227));
            stone+=lamp*step(.54,b)*(.66*beam(panel,.013)+(.17+.6*amp+.42*STRIKE)*step(panel,0.)*(.7+.3*sin(72.*v+6.*SHIMMER)));
            col=mix(col,stone,smoothstep(-.009,.009,wall));
        }
        float signal=length(vec2(u-mast,v-aerial));
        col+=lamp*(.17+.62*H+.83*S)*beam(signal,.041)*(1.-smoothstep(.13,.24,signal));
        col+=vec3(.014,.062,.105)*beam(q.y,.19+.067*z);
    }
    for(int i=0;i<5;i++){
        float k=float(i), y=q.y-.019-.026*k;
        float fx=fract(.34*p.x+(.22+.061*k)*DRIVE*sign(2.4-k)+k*.56);
        float line=beam(y,.0028+.003*S)*(.051+1.9*beam(fx-.5,.049+.055*M));
        col+=line*mix(vec3(.073,.7,1.),vec3(1.,.12,.032),mod(k,2.));
    }
    if(water>0.)col*=vec3(.66,.82,1.)*(.68+.53*wind+.37*chop);
    return col;
}
`,
        // 18. Silk Waves
        `// Woven metal and translucent organza. The foreshortening of each pleat
// narrows both its weave and its specular reflections as it rolls away.
vec3 paint(vec2 p){
    p=turn(-1.24*smoothstep(1.,1.54,res.y/res.x))*p;
    float t=T*.69,x=p.x;
    vec3 col=vec3(.007,.005,.018)+vec3(.026,.012,.057)*beam(p.y-.3*sin(x+t),.55);
    col+=vec3(.24,.14,.086)*stars(p+vec2(-T*.026,.01*T),11.);
    float swell=.32+.21*B+.08*K;
    float sweep=sin(1.45*x+t)*swell+.13*cos(2.9*x-.93*t);
    for(int i=0;i<7;i++){
        float z=float(i)/6.;
        float k=z*7.41;
        float u=x+.16*sin(1.9*x+t+k)+.11*cos(t-.7*k);
        float tilt=2.45*u+.77*DRIVE+1.4*k+.72*sin(1.91*u+.85*k-.51*t);
        float twist=sin(tilt);
        float y=sweep+.35*sin(2.12*u+.8*k-.79*t)+.14*cos(2.81*u-k+1.14*t);
        y+=(.037+.08*M)*cos(5.*x-k+t)+.052*past(z,.54*(1.-z))*sin(6.*x+k);
        float width=.022+(.19+.13*z+.055*B)*abs(twist);
        float v=(p.y-y)/width;
        float aa=min(.8,fwidth(v));
        float face=1.-smoothstep(.98-aa,1.+aa,abs(v));
        float rim=beam(abs(v)-1.,.018+aa*.29);
        float f=asin(clamp(v,-1.,1.))*.637;
        float ripple=(.16+.047*STRIKE)*sin(3.*f+4.*u-t)*sin(1.81*u+k+t)+.057*M*cos(9.*f+7.*u+2.*t);
        float fold=cos(tilt)+f*(.64+.27*twist)+ripple;
        float glint=beam(fold-.11,.062+.071*H)+.32*beam(fold+.45,.12);
        float thread=(f+.18*ripple)*21.+.39*sin(6.*u+k)+.69*SHIMMER;
        float weave=beam(fract(thread)-.5,.079+.04*H)*(1.-smoothstep(.17,.66,fwidth(thread)));
        float grain=beam(fract(thread*2.8)-.5,.11)*(1.-smoothstep(.12,.23,fwidth(thread)));
        float flash=beam(fold+.11,.027+.019*STRIKE)*beam(sin(11.*u-3.*SHIMMER+k),.32);
        vec3 dye=mix(vec3(.012,.55,.98),vec3(1.04,.021,.214),.5+.49*sin(.82*u+.66*k+.44*t));
        vec3 satin=mix(dye,vec3(1.,.64,.36),smoothstep(.24,.88,fold));
        vec3 cloth=satin*(.037+.63*glint+.53*weave+.24*grain+.14*sq(f));
        cloth+=vec3(.59,.91,1.)*(.33+weave+.41*S)*glint*(.45+.55*abs(twist));
        cloth+=vec3(1.7,.99,.52)*flash*(.52+S);
        col=mix(col,cloth*(.35+.78*z),face*(.45+.47*z));
        col+=(.36+.47*z)*mix(dye,vec3(1.,.82,.59),glint*.6)*
             (rim*(.61+.67*M)+.048*beam(abs(v)-1.,.19));
    }
    return col;
}
`,
        // 19. Gravity Well
        `// Intersect an inclined gravity sheet y = a*z - h/(r*r+d).
// All real roots are drawn, so the mesh wraps through the throat.
vec3 paint(vec2 p){
    p=turn(.17*sin(.31*T)-.09)*p;
    p.x-=.16*sin(T*.68-2.6*p.y)*beam(p.y+.49,.74);
    float incline=.36+.07*sin(.37*T);
    float depth=.272+.051*B+.038*K;
    float core=.269;
    float m=(p.y-.43)/(3.*incline),c=p.x*p.x+core;
    float u=c/3.-m*m,v=-m*(m*m+c)-depth/(2.*incline);
    float disc=v*v+u*u*u;
    vec3 roots;
    if(disc<0.){
        float s=sqrt(-u);
        float arg=acos(clamp(-v/(s*s*s),-1.,1.));
        roots=m+2.*s*cos((vec3(0.,TAU,2.*TAU)+arg)/3.);
    } else {
        float s=sqrt(disc);
        // Use the larger cube root to avoid cancellation near the fold.
        float w=(v>0.?-1.:1.)*pow(abs(v)+s,1./3.);
        roots=vec3(m+w-(abs(w)>.00001?u/w:0.));
    }
    vec2 throat=p-vec2(0.,.43-depth/core);
    float radius=length(throat);
    vec3 col=space(p*(.69+.075/(.13+radius))+vec2(.02*T,0.))*.66;
    col+=vec3(.004,.079,.135)*beam(p.y-.32,.64);
    for(int i=0;i<3;i++){
        if(i>0 && disc>=0.)break;
        vec2 q=vec2(p.x,roots[i]);
        float r=max(.0001,length(q));
        float a=atan(q.y,q.x+.00001);
        float slope=2.*depth/sq(r*r+core);
        float face=abs(incline+q.y*slope);
        float focus=1./(.13+face);
        float foreshorten=.69+focus*abs(q.y)/r;
        float radial=log(1.+2.68*r);
        float spin=a+1.36*radial+.51*DRIVE+.12*M*sin(5.*a+4.*r-T);
        float rings=radial*17.+DRIVE*1.14+.22*M*sin(7.*a+T);
        float spokes=spin*(54./TAU);
        float ww=min(.24,(.0014+.43*pixel())*foreshorten*40./(1.+r*2.8));
        float lines=beam(fract(rings)-.5,ww);
        float ribs=beam(fract(spokes)-.5,min(.19,.029+pixel()*3./r));
        float fleck=beam(fract(3.*rings)-.5,.086)*beam(fract(spokes*.25)-.5,.04);
        float surge=beam(fract(.21*rings+.27*DRIVE)-.5,.078+.067*B+.037*STRIKE);
        float level=past(sat(radial*.4),sat(.74-.32*radial));
        float caustic=beam(face,.07);
        vec3 hue=mix(vec3(.024,.29,.87),vec3(.018,.93,.61),.5+.48*sin(2.73*radial-.55*T+2.*a));
        hue=mix(hue,vec3(1.,.47,.084),surge*.86);
        vec3 wire=hue*(.023+.52*lines+.48*ribs+.43*surge*lines+(.17+.094*STRIKE)*caustic);
        wire+=vec3(.62,.99,1.)*(fleck*(.65+1.13*S)+lines*ribs*(.61+1.13*H));
        col+=wire*(.38+.69*level+.19*focus)*(.61+.39*beam(r,1.6))*(1.-smoothstep(2.55,4.3,r));
    }
    col+=vec3(.17,.9,.76)*(.79*beam(radius,.056+.028*K)+.11*beam(radius,.31));
    col+=vec3(.5,.93,1.)*.46*beam(throat.y,.006)*beam(throat.x,.29);
    return col;
}
`,
        // 20. Photon Rain
        `// Each filament has a ballistic head, a trail of dissolving pixels and
// a timed impact on the mirror, all derived from the same fall clock.
vec3 paint(vec2 p){
    float impact=beam(p.y+.28+1.51*AGE,.076)*smoothstep(0.,.069,AGE);
    float waves=noise2(p*vec2(19.,209.)+vec2(0.,1.84*T))-.5;
    waves+=.16*impact*sin(97.*p.y+1.6*T);
    float sway=.064*sin(.6*T);
    vec3 col=vec3(.001,.008,.014)+vec3(.006,.035,.043)*beam(p.y+.39,.35);
    col+=vec3(.005,.048,.044)*fbm(vec2(2.1*p.x+.16*T,.7*p.y-.16*T));
    for(int i=0;i<8;i++){
        float z=float(i)/7.;
        float scale=.044+.266*z*z;
        float foot=-.29-.64*z*z;
        float y=p.y-foot;
        float wet=max(-y,0.);
        float x=p.x/(1.+.057*max(y,0.))+sway*(z+.24)*abs(y)+wet*waves*.24;
        x+=.024*B*sin(3.4*abs(y)-T+4.*z);
        float lane=x/scale+.16*T*(z-.52)+z*41.;
        vec2 key=vec2(floor(lane),i);
        float a=hash(key),b=hash(key+8.5),c=hash(key+22.4);
        float tint=hash(key+51.);
        float e=past(b,.53*(1.-z));
        float dx=fract(lane)-.37-.26*b;
        float cycle=fract((.14*T+.21*DRIVE+.035*SHIMMER)*(.64+.74*c)+a);
        float drop=3.17-4.96*cycle*cycle;
        float trail=abs(y)-drop;
        float span=.54+.73*a+.52*M+.36*e+.36*K;
        float alpha=smoothstep(-.016,.025,trail)*(1.-smoothstep(0.,span,trail));
        float size=.009+.019*z+.022*K;
        float d=length(vec2(dx,trail/scale));
        float head=beam(d,.029+size+.013*H);
        float ray=beam(dx,size);
        vec2 cell=vec2(dx,trail/scale*.92+cycle*4.);
        vec2 block=vec2(cell.x*16.,fract(cell.y)*11.-5.5);
        float bit=hash(floor(block)+floor(cell.y)*vec2(31.,4.)+key*7.);
        vec2 edges=abs(fract(block)-.5);
        float glyph=step(abs(block.x),2.4)*step(abs(block.y),3.4)*step(.52-.24*e,bit)
            *(1.-smoothstep(.28,.48,max(edges.x,edges.y)));
        float glyphs=glyph*smoothstep(.025,.13,scale);
        vec3 neon=mix(vec3(.025,1.,.63),vec3(.01,.45,.99),smoothstep(.29,.87,tint));
        neon=mix(neon,vec3(1.,.27,.062),smoothstep(.85,.93,tint));
        float lens=.039*beam(dx,.22)*alpha+.12*beam(d,.21);
        vec3 rain=neon*(alpha*(ray*(.56+.32*B)+glyphs*(.61+.86*M+.55*STRIKE))+lens);
        rain+=mix(neon,vec3(1.),.65)*head*(3.1+1.64*S);
        rain+=neon*beam(trail,.0021+.002*S)*beam(dx,.36)*(.23+H);
        if(y<0.)rain*=vec3(.59,.85,.83)*(.82+.74*waves)*beam(y,.27);
        float age=max(0.,-drop);
        float radius=(.36+.08*K)*sqrt(age);
        float pool=length(vec2(dx,y*4./scale));
        float ripple=beam(pool-radius,.033)+.45*beam(pool-radius*.62,.018);
        float spout=beam(abs(dx)-.46*age,.027)*beam(y/scale-age*(1.8-2.1*age),.064);
        rain+=neon*(1.68*ripple+.96*spout)*smoothstep(.0,.12,age)*(1.-smoothstep(.07,1.,age));
        rain+=neon*impact*beam(y,.14)*(.041+.39*ripple);
        float strength=(.22+1.16*sq(z))*(.47+.65*c+.44*e);
        col+=rain*strength*(1.-smoothstep(.25,.365,abs(dx)));
    }
    for(int i=0;i<3;i++){
        float n=float(i);
        vec2 q=vec2((p.x+sway*p.y)*(14.+13.*n),p.y*(2.3+1.7*n)+SHIMMER*(1.14+.32*n));
        float a=hash(floor(q));
        vec2 d=fract(q)-.18-.64*vec2(a,hash(floor(q)+22.));
        float spark=beam(d.x,.072)*beam(d.y,.026+.041*H);
        col+=vec3(.31,.93,.74)*spark*sq(a)*(.32+.54*S)*smoothstep(-.63,-.18,p.y);
    }
    return col;
}
`,
        // 21. Sea Urchin
        `// Concentric latitudes of a living test. Resolve the nearest spine on
// each latitude in polar space, then composite from the far side forward.
float plankton(vec2 p){
    vec2 cell=floor(p);
    float glow=hash(cell);
    vec2 q=fract(p)-.23-.54*vec2(hash(cell+8.),hash(cell-3.));
    return smoothstep(.79,1.,glow)*sq(beam(length(q),.055+.043*glow))*(.62+.27*sin(26.*glow+T)+.57*S);
}
vec3 paint(vec2 p){
    vec2 drift=vec2(.118*sin(T*.52),.057*cos(T*.62));
    p-=drift;
    float r=max(.0002,length(p)),a=atan(p.y,p.x+.00001);
    float body=.245+.068*B+.041*K;
    vec3 col=vec3(.002,.008,.023)+vec3(.012,.055,.067)*beam(r,.93);
    float shafts=noise2(vec2(4.*p.x-1.3*p.y+.12*T,.21*p.y+.043*T));
    col+=vec3(.007,.061,.084)*sq(shafts)*max(0.,.65+p.y);
    col+=vec3(.11,.52,.64)*(plankton((p*.9+drift*.84-vec2(.026,.04)*SHIMMER)*9.)+
        .57*plankton((p+drift*.53-vec2(-.011,.034)*T)*27.));
    col+=vec3(.16,.018,.093)*beam(r-body,.31);
    if(r>1.33)return col;
    for(int i=0;i<16;i++){
        float layer=(float(i)+.5)/16.;
        if(i==8){
            float zn=sqrt(max(0.,1.-sq(r/body)));
            float turntable=a-.42*DRIVE;
            vec2 cells=vec2(turntable*19./TAU,acos(zn)*6.8);
            cells.x+=.5*mod(floor(cells.y),2.);
            float pit=length(fract(cells)-.5);
            vec3 shell=vec3(.052,.013,.071)+vec3(.89,.085,.124)*sq(1.-zn);
            shell+=vec3(.36,.07,.27)*beam(pit-.32,.054)*(.36+M);
            shell+=vec3(.12,.72,.93)*beam(pit,.11)*(.5+H);
            col=mix(col,shell,1.-smoothstep(body-pixel(),body+pixel(),r));
        }
        float theta=PI*layer;
        float count=floor(8.+44.*sin(theta));
        float twist=.39*DRIVE+1.71*float(i)+.25*sin(.62*T+3.*theta);
        float wave=sin(3.*a-T*1.12+4.*theta);
        float bend=(r-body)*(.136+.103*M)*wave+.024*sin(7.*r+2.*theta-.98*T);
        float longitude=(a-twist-bend)*count/TAU+.5;
        float id=mod(floor(longitude),count);
        float delta=TAU*(fract(longitude)-.5)/count;
        float along=r*cos(delta);
        float side=r*sin(delta);
        vec2 seed=vec2(id,i);
        float tint=hash(seed),phase=hash(seed+9.7);
        float lat=theta+.126*sin(2.*a-.52*T+1.7*theta)*sin(theta);
        float z=-cos(lat);
        float extent=sin(lat)*(1.+.105*z);
        float amp=past(tint,.31*(1.-layer));
        float base=extent*body;
        float end=extent*(.48+.179*phase+.216*amp+.113*B+.087*K+.05*wave+.036*STRIKE*tint);
        float h=sat((along-base)/max(.0001,end-base));
        float thickness=(.0031+.0127*(1.-h))*(.74+.37*layer);
        float tip=(.004+.009*tint+.005*H+.005*S)*(.63+.66*layer);
        float spine=length(vec2(side,along-clamp(along,base,end)));
        float bulb=length(vec2(side,along-end));
        float shaft=1.-smoothstep(thickness-pixel()*.6,thickness+pixel()*.6,spine);
        float highlight=beam(side+.28*thickness,.27*thickness);
        float pulse=beam(h-fract(.64*DRIVE+.24*theta+.24*phase),.086);
        vec3 hue=mix(vec3(.86,.043,.128),vec3(.28,.043,.63),.5+.47*sin(3.*a+2.*theta+.6*T));
        hue=mix(hue,vec3(.032,.46,.69),smoothstep(.78,.99,tint));
        vec3 ink=hue*(.079+.94*highlight+.23*pulse+.084*sq(sin(h*41.)));
        vec3 lamp=mix(vec3(1.,.4,.052),vec3(.074,.79,1.),smoothstep(.61,.85,tint));
        ink+=lamp*(.41*pulse+.54*beam(h-.88,.027+.026*STRIKE)+.47*beam(h-.22,.03));
        float vis=(.19+.89*layer)*smoothstep(.03,.28,extent);
        float mask=(1.-smoothstep(.25,.499,abs(fract(longitude)-.5)))*(1.-smoothstep(1.18,1.33,r));
        col=mix(col,ink*vis,shaft*.92*mask);
        col+=lamp*(beam(bulb,tip)*(.83+.74*amp+.62*S)+.085*sq(beam(bulb,4.*tip)))*vis*mask;
        col+=vec3(1.,.93,.78)*beam(bulb,.44*tip)*(.55+.9*H)*vis*mask;
    }
    return col;
}
`,
        // 22. Vortex
        `// Moving polar coordinates carry the fine filaments at the same rate
// as the broad folds of the whirlpool. Surface slope catches the rim light.
vec3 paint(vec2 p){
    float t=.55*DRIVE;
    vec2 eye=vec2(.21*sin(.46*T),.114*cos(.51*T));
    p-=eye;
    p=turn(.32*sin(.31*T))*p;
    p.y*=1.11+.1*sin(.34*T);
    float r=length(p);
    float depth=log(.047+r);
    float a=atan(p.y,p.x+.00001)+2.12*depth-t;
    a+=.16*sin(4.4*r-.93*T+2.*a)+.086*sin(7.*r+1.44*T-.8);
    float crest=beam(r-.49-.21*B,.22);
    a+=.11*crest*(K+B);
    float advance=depth+.46*DRIVE;
    vec2 flow=vec2(cos(a),sin(a))*(1.8+.19*sin(1.1*advance));
    vec2 field=flow+vec2(.53*advance,.2*T);
    float foam=0.,curl=0.,weight=.46;
    for(int i=0;i<6;i++){
        field+=.54*sin(field.yx*1.43+vec2(T*.29,-.39*T));
        float v=sin(field.x-.73*field.y+.27*T);
        foam+=weight*abs(v);
        curl+=weight*v;
        field=mat2(1.85,1.39,-1.39,1.85)*field+vec2(1.4,-5.2);
        weight*=.51;
    }
    float response=past(sat(.69*r),sat(.77-.45*r));
    float sheet=4.*a+(.72+.96*M+.21*STRIKE)*curl+.39*response+.56*sin(2.*a+.87*T)+.16*sin(11.*a+advance);
    float ridge=sin(sheet);
    float folds=ridge+.64*curl-.19;
    float glint=beam(folds,.081+.035*H);
    float streak=beam(sin(sheet*4.+2.77*curl-.7*T),.095+.056*S+.073*response);
    float fiber=beam(cos(sheet*12.+9.*curl+.66*SHIMMER),.16);
    float edgeLight=beam(foam-.52,.063);
    vec2 slope=vec2(dFdx(folds),dFdy(folds))/pixel();
    vec3 normal=normalize(vec3(slope*.038,1.));
    float spec=pow(sat(dot(normal,vec3(-.49,.47,.73))),7.);
    vec3 ink=mix(vec3(.009,.092,.24),vec3(.042,.84,.76),.5+.5*cos(sheet+.22));
    ink=mix(ink,vec3(1.24,.206,.041),smoothstep(.07,.94,sin(2.*a+.62*T+1.7*curl)));
    vec3 pearl=mix(ink,vec3(.97,.83,.55),.48);
    float lace=(.39*streak+.17*fiber+.28*edgeLight)*(.2+.8*sq(cos(sheet)));
    vec3 col=ink*(.044+.16*sq(ridge)+1.12*lace+.95*glint)*(.56+.42*foam);
    col+=pearl*(.49*glint+.38*spec+.17*edgeLight*streak)*(.51+.47*B+.45*H);
    vec2 specks=vec2(a*(108./TAU),advance*5.);
    vec2 key=vec2(mod(floor(specks.x),108.),floor(specks.y));
    vec2 q=fract(specks)-.5;
    float spark=sq(beam(q.x,.096)*beam(q.y,.2))*smoothstep(.81,1.,hash(key));
    col+=vec3(1.,.92,.68)*spark*(.75+S*1.65);
    col*=smoothstep(.033,.19,r)*(.61+.54*beam(r-.51,.63));
    col+=vec3(.076,.48,.94)*beam(r-.09,.075)*(.24+.28*B);
    col+=vec3(1.32,.61,.17)*beam(r-.11-.031*K,.062)*(.14+.69*glint+.31*streak);
    return col;
}
`,
        // 23. Beat Blocks
        `// Isometric equalizer. The projection tells us which column can cover a
// pixel in each row. Search only rows within the maximum piston travel.
float lift(vec2 cell){
    float r=length(cell);
    float f=sat(.052*abs(cell.x)+.021*abs(cell.y));
    float level=past(f,min(.96,.044*r));
    float ring=sin(.71*r-2.5*DRIVE);
    float wave=sin(cell.x*.39+cell.y*.36+T);
    return .39+level*(1.86+.86*M)+sq(.5+.5*ring)*(1.52+.56*B)+
        (.59+.59*wave)+K*beam(r-3.,2.4)*.57;
}
vec3 paint(vec2 p){
    float pitch=.56+.069*cos(T*.34);
    vec2 q=p/(.111+.009*cos(.44*T)+.005*B);
    q/=max(.62,1.-.014*q.y);
    q+=vec2(1.73*sin(.47*T),.81*sin(.33*T)+2.41);
    float first=floor((q.y-6.99)/pitch);
    vec3 col=vec3(.004,.011,.029);
    for(int i=0;i<17;i++){
        float row=first+float(i);
        float x=2.*floor((q.x-row+1.)*.5)+row;
        float u=q.x-x;
        if(abs(u)>.96)continue;
        vec2 cell=vec2(x,row);
        float top=lift(cell);
        float y=q.y-row*pitch;
        float v=(y-top)/pitch;
        float border=.958-abs(u);
        if(v>border || y< -border*pitch)continue;
        float r=length(cell);
        float side=.5+.5*sign(u);
        float h=-v-border;
        float roll=.5+.49*cos(.34*x-.11*row+.43*T);
        float hit=beam(sin(.355*r-1.25*DRIVE)-.63,.29);
        float hi=hash(cell);
        float level=sat((top-.72)*.247);
        vec3 neon=mix(vec3(.012,.36,.93),vec3(.02,1.03,.71),roll);
        neon=mix(neon,vec3(1.56,.21,.022),smoothstep(.431,.89,level+.23*hit));
        vec3 glint=mix(neon,vec3(1.35,.98,.63),.52);
        if(h<0.){
            float edgeDist=border-abs(v);
            float halo=beam(edgeDist-.16,.032);
            float groove=beam(edgeDist-.23,.026);
            float seam=beam(edgeDist-.056,.038);
            float shine=beam(.114*row+.061*x+u*.14+v*.14-sin(T*.56),.37);
            float light=(.04+.78*level+.33*hit);
            col=neon*light*(.52+.21*v+.24*hi);
            col+=glint*(.42*seam+halo*(.14+.43*H)+.28*shine);
            col*=1.-.66*groove;
            float pad=1.-smoothstep(.41,.51,abs(u)+abs(v));
            col+=neon*pad*(.19+.51*H+S*hi)*(.26+hit);
        }else{
            float elev=sat(h*pitch/top);
            float rib=beam(fract(h*2.)-.5,.079);
            float bevel=beam(abs(u)-.048,.033)+beam(border-.037,.023);
            float occlusion=lift(cell+vec2(sign(u),-1.))-y;
            float ao=.25+.75*smoothstep(-.8,.33,-occlusion);
            col=neon*(.076+.29*side)*(.18+.77*beam(h,.91)+.054*rib)*ao;
            col+=neon*(.14*bevel+.24*beam(h-.51,.084)+.17*beam(h,.25));
            col+=glint*(.69+.52*M)*beam(h-.26,.037+.028*H);
            col+=neon*beam(abs(u)-.79,.04)*step(.56,hi)*(.25+.56*STRIKE);
            col*=1.-.77*elev;
        }
        col*=.64+.48*beam(r,14.);
        col=mix(col,vec3(.016,.046,.094),.76*smoothstep(6.,25.,row));
        break;
    }
    return col;
}
`,
        // 24. Oscilloscope
        `// Phosphor persistence. Invert the horizontal deflection to resolve all
// four passes of the beam at this x, including the return sweeps.
float scopeWave(float u){
    float pos=95.*sat(u);
    float k=floor(pos),f=fract(pos);
    float a=sampleAt((k-1.)/95.),b=sampleAt(k/95.);
    float c=sampleAt((k+1.)/95.),d=sampleAt((k+2.)/95.);
    return mix(b,c,f)+.5*f*(1.-f)*mix(2.*b-a-c,2.*c-b-d,f);
}
vec3 paint(vec2 p){
    float px=pixel();
    p*=1.+.033*dot(p,p);
    float aspect=max(res.x,res.y)/min(res.x,res.y);
    vec3 green=vec3(.087,.92,.57);
    vec3 amber=vec3(1.31,.33,.044);
    vec2 grid=abs(fract(p*5.+.5)-.5);
    float squares=beam(min(grid.x,grid.y),.009);
    vec2 axes=abs(p);
    float rulers=beam(min(axes.x,axes.y),.002);
    vec2 ticks=abs(fract(p*25.+.5)-.5);
    float graduations=beam(ticks.x,.053)*step(axes.y,.019)+beam(ticks.y,.053)*step(axes.x,.019);
    vec3 col=vec3(.001,.012,.018)+green*(.033*squares+.11*rulers+.23*graduations);
    col+=green*.063*beam(length(p),.81);
    float portrait=smoothstep(1.,1.52,res.y/res.x);
    float span=.77+.53*min(1.3,aspect-1.)+.124*B+.056*K;
    vec2 q=turn(.13*sin(.37*T)+1.49*portrait)*p;
    q.x-=.16*sin(3.*q.y-.79*T)+.087*q.y*cos(.56*T);
    q.y+=.068*cos(4.*q.x+.52*T);
    float x=q.x/span;
    float stretch=.58+.14*M+.074*B;
    float scan=asin(clamp(x,-1.,1.));
    float inside=1.-smoothstep(1.03,1.14,abs(x));
    float resonance=past(.29,.16);
    float decay=past(.69,.52);
    for(int i=0;i<4;i++){
        float theta=(float(i)*PI+(i%2==0?scan:-scan))*.5;
        float phase=3.*theta+.76*T+.29*B;
        float overtone=sin(5.*theta-1.17*T);
        float e=mix(resonance,decay,.5+.49*overtone);
        float mainY=stretch*sin(phase)+(.078+.084*M)*overtone;
        float twist=.12*sin(4.*theta+.74*T)+.063*cos(7.*theta-.67*T);
        float flash=beam(sin(theta-1.21*SHIMMER),.14);
        float dx=2.*span*cos(2.*theta);
        float dy=3.*stretch*cos(phase)+5.*(.078+.084*M)*cos(5.*theta-1.17*T);
        float dtwist=.48*cos(4.*theta+.74*T)-.441*sin(7.*theta-.67*T);
        float de=2.45*(decay-resonance)*cos(5.*theta-1.17*T);
        for(int j=0;j<7;j++){
            float loss=float(j)/6.;
            float y=mainY+loss*twist*(1.+.81*e)+.078*sin(6.*theta+loss*2.+T);
            // Project onto a local parabola near each reversal of the beam.
            float speed=dy+loss*(dtwist*(1.+.81*e)+.81*twist*de)+.468*cos(6.*theta+loss*2.+T);
            float stepT=clamp((q.y-y)*speed/(dx*dx+speed*speed+.0001),-.127,.127);
            float d=length(vec2(span*clamp(x,-1.,1.)*(1.-2.*sq(stepT))+dx*stepT-q.x,y+speed*stepT-q.y));
            vec3 glow=mix(green,vec3(.018,.55,1.),loss);
            float gain=(.38+.216*e+.74*flash)*(1.-.61*loss);
            float ray=beam(d,.0016+.34*px+.0012*H);
            col+=glow*inside*gain*(ray+.044*beam(d,.022));
            if(j==0)col+=vec3(.57,1.,.79)*inside*(.82+.37*H+flash)*ray;
        }
    }
    float pos=.5+.49*p.x/(max(1.,res.x/res.y)*(1.+.033*sq(max(1.,res.x/res.y))));
    float voltage=scopeWave(pos);
    float y=p.y-(.33+.47*B)*voltage;
    float normalizer=max(1.,length(vec2(dFdx(y),dFdy(y)))/px);
    float d=y/normalizer;
    float spark=beam(fract(pos-.47*SHIMMER)-.5,.06);
    col+=amber*(.37+.71*V+.64*STRIKE+spark)*(beam(d,.0021+.33*px)+.093*beam(d,.027));
    return col*(.94+.06*cos(PI*gl_FragCoord.y+1.57));
}
`,
        // 25. Quicksilver
        `// A height field with smoothly joined liquid surfaces. Each drop bends the studio lights.
vec3 dropSurface(vec3 pool,vec2 v,float radius,float blend){
    float drop=radius*radius-dot(v,v);
    float h=sat(.5+.5*(drop-pool.x)/blend);
    return mix(pool,vec3(drop,v),h)+vec3(blend*h*(1.-h),0.,0.);
}
vec3 paint(vec2 p){
    float t=.43*T+.33*DRIVE;
    vec2 q=turn(.17*sin(.56*t))*p;
    q.x*=mix(.995,.782,smoothstep(.74,1.6,res.x/res.y));
    vec2 flow=q+.093*sin(q.yx*4.1+vec2(t,-1.45*t));
    float sheen=fbm(flow*1.8-vec2(.3*t,0.));
    float fold=flow.y+.41*sin(2.6*flow.x+t)+.41*sheen;
    vec3 sky=mix(vec3(.13,.012,.077),vec3(.006,.09,.16),smoothstep(-.24,.35,fold));
    vec3 col=sky*(.23+sheen+1.3*beam(fold,.17));
    col+=vec3(.034,.32,.46)*beam(abs(fold)-.14,.021)*(.35+H);
    col+=vec3(.57,.104,.17)*beam(fold+.22,.047)*(.6+M)+space(flow+.04*t)*.34;
    vec2 slope=flow+.3813*flow.yx*cos(q*4.1+vec2(-1.45*t,t));
    vec3 pool=vec3(sq(.36+.117*B)-dot(flow,flow),slope);
    for(int i=0;i<7;i++){
        float j=float(i),fft=band(.04+j*.146);
        float a=j*TAU/7.+t*.61+.43*sin(t+j*2.8);
        vec2 v=vec2(cos(a),sin(a));
        vec2 d=q-v*(.485+.176*cos(t*1.45+j*2.3)+K*.142+fft*.155);
        pool=dropSurface(pool,d,.178+.078*sin(1.36*t+j*3.)+.078*fft,.128);
        vec2 bud=q-v*(.924+.175*cos(.87*t+j*5.)+K*.15);
        pool=dropSurface(pool,bud,.036+.034*fft+.016*sin(t+j)+.014*H,.035);
    }
    float wav=8.*q.x+5.*q.y+t, ripple=17.*q.y-9.*q.x-2.*t;
    float wave=.0027+.0023*M;
    pool.x+=sin(wav)*sin(ripple)*wave;
    float stepSize=max(.0004,fwidth(pool.x));
    float mask=smoothstep(-stepSize,stepSize,pool.x);
    vec2 tilt=pool.yz-.5*wave*(vec2(8.,5.)*cos(wav)*sin(ripple)+vec2(-9.,17.)*cos(ripple)*sin(wav));
    tilt+=.016*sin(vec2(wav,ripple))*(.35+H);
    col+=sky*beam(pool.x+.015,.027);
    if(mask<=.001)return col;
    vec3 n=normalize(vec3(tilt,sqrt(max(.00001,pool.x))));
    vec3 r=reflect(normalize(vec3(.23*q,-1.)),n);
    float horizon=r.y+.19*sin(4.*r.x+.72*t)+.13*r.z;
    float light=r.x+.36*r.z+.14*sin(7.*r.y-t*.72);
    vec3 metal=mix(vec3(.51,.046,.108),vec3(.021,.29,.48),smoothstep(-.5,.4,horizon));
    metal*=.075+.71*beam(abs(horizon)-.49,.185)+.27*beam(light+.48,.39);
    metal+=vec3(1.21,1.48,1.6)*(beam(horizon-.47,.093)+.56*beam(horizon-.59,.017));
    metal+=vec3(1.46,.66,.29)*(beam(horizon+.39,.052)+.42*beam(horizon+.29,.012));
    metal+=vec3(.44,.87,1.04)*(beam(light+.56,.059)+beam(light-.71,.16)*.64)*(.43+H+S);
    metal+=vec3(1.1,.91,.72)*sq(sq(1.-n.z))*(1.12+.74*S);
    return mix(col,metal,mask);
}
`,
        // 26. Cathedral
        `// Stained-glass nave. Each portico has a separate reflection in the aisle.
float ogive(vec2 q,float w){
    return length(vec2(abs(q.x)+w*.52,max(0.,q.y)))-w*1.52;
}
vec3 glass(vec2 q,float note){
    float r=length(q);
    float a=atan(q.y,q.x+1e-6);
    float petal=.5+.5*cos(a*12.);
    vec2 tile=vec2(a*6./PI,r*4.2+petal*.54);
    float seed=hash(floor(tile));
    vec3 pane=mix(vec3(1.03,.034,.016),vec3(.01,.176,.95),step(.38,seed));
    pane=mix(pane,vec3(1.12,.58,.116),smoothstep(.74,.96,seed));
    vec2 lead=abs(fract(tile)-.5);
    float wheel=beam(r-.63-.139*petal,.059)+beam(r-.28,.044);
    float web=max(lead.x,lead.y);
    float solder=beam(web-.48,.022);
    pane*=.071+1.04*(1.-smoothstep(.377,.49,web));
    pane+=vec3(.43,.21,.051)*solder;
    pane+=vec3(1.,.72,.4)*(wheel+.93*beam(r-.94,.039)+beam(r,.215));
    return pane*(.32+.61*note+.55*H);
}
vec3 paint(vec2 p){
    p=turn(.032*sin(.38*T))*p;
    p.y+=.125;
    p*=1.-.044*B-.032*K;
    float travel=.28*T+.31*DRIVE;
    vec2 q=vec2(abs(p.x),p.y);
    float tiles=noise2(vec2(14.*q.x,169.*q.y)+.27*T);
    q.x+=.008*tiles*smoothstep(.0,.35,-q.y);
    float zWall=.91/max(.007,q.x);
    vec2 wall=vec2(fract(zWall/.87+travel)-.5,q.y*zWall);
    float window=ogive(wall-vec2(0.,.22),.32);
    float mullion=ogive(vec2(abs(wall.x)-.141,wall.y-.27),.123);
    vec3 col=vec3(.009,.014,.044)+vec3(.052,.096,.24)*beam(window,.2);
    vec3 gilt=vec3(1.07,.48,.093);
    vec3 cobalt=vec3(.12,.31,.75);
    float panes=(1.-smoothstep(-.02,.013,mullion))*smoothstep(-.49,-.31,wall.y);
    col+=glass(wall*vec2(2.4,1.82),M)*.86*panes;
    col+=gilt*beam(abs(wall.x)-.14,.008)*panes*.64;
    vec2 halo=wall-vec2(0.,.484);
    float trefoil=length(halo);
    col+=gilt*beam(trefoil-.063,.007)*.74+cobalt*beam(trefoil,.046);
    float crown=ogive(vec2(abs(wall.x)-.144,wall.y-.64),.111);
    col+=mix(gilt,cobalt,wall.x+.5)*beam(crown,.011)*smoothstep(.5,.66,wall.y)*.81;
    col+=gilt*(beam(window,.012)+.54*beam(mullion,.012))*smoothstep(-.57,-.53,wall.y);
    col*=smoothstep(.19,.51,zWall)*(1.-smoothstep(4.,6.,zWall));
    vec2 rose=(p-vec2(0.,.061))/(.126+.018*B+.017*STRIKE);
    float r=length(rose);
    col+=vec3(.076,.085,.21)*beam(r,3.3);
    col+=glass(turn(-.09*T)*rose,.86)*(1.-smoothstep(.974,1.01,r))*(1.3+.83*M);
    col+=gilt*(1.56*beam(r-1.06,.033)+.38*beam(r-1.,.32));
    for(int i=7;i>=0;i--){
        float j=float(i);
        float z=.87*(j+1.-fract(travel));
        float note=past(.18+.47*hash(vec2(j+floor(travel),14.)),min(.94,z*.147));
        vec2 v=q*z;
        float reflected=step(v.y,-.56);
        v.y=abs(v.y+.56)-.56;
        float relief=ogive(v-vec2(0.,.19),.85)-.023*note;
        float width=.005+pixel()*z*.38;
        float light=.24+.62*note+.42*M+.26*STRIKE;
        vec3 bronze=mix(cobalt,gilt,.54+.43*cos(3.*z-.57*T));
        float flutes=beam(relief,width)+.69*beam(relief-.047,width)+.65*beam(relief-.113,width);
        float base=beam(abs(v.y+.51)-.035,.012)+beam(abs(v.y-.19)-.028,.009);
        float beading=abs(fract((v.x+v.y*1.43)*13.)-.5);
        float dots=beam(relief-.082,.016)*beam(beading,.131);
        float ornament=abs(v.x-.92);
        float cap=beam(ornament,.078)*base+beam(ornament,.036)*beam(v.y-.19,.063);
        vec3 rib=bronze*(light*flutes+beam(relief-.078,.063)*.19);
        rib+=gilt*(.81*cap+.42*beam(relief-.026,.007)+.74*dots)*(.67+H);
        rib+=vec3(1.,.62,.26)*beam(v.x-.776,.017)*beam(v.y+.34,.087)*(1.+S+M);
        rib+=gilt*beam(v.y+.56,width)*.25*sat(1.-v.x);
        float fade=smoothstep(.26,.65,z)*(1.-smoothstep(4.6,6.,z));
        float occlusion=beam(relief-.061,.11)*fade;
        col*=1.-occlusion*.97;
        col+=rib*fade*mix(1.,.19+.31*tiles,reflected);
    }
    float spokes=atan(q.y-.06,q.x+.0001);
    float rays=.3+sq(.5+.5*cos(33.*spokes+.35*T))*.44+.22*cos(63.*spokes-.18*T);
    col+=gilt*beam(r,.86)*(.57+rays*(.81+1.84*H))*(1.+.69*P);
    float floorFade=smoothstep(.088,.47,-p.y);
    col+=floorFade*gilt*(.18+.47*tiles)*beam(p.x,.097-.28*p.y);
    return col+vec3(.87,.58,.32)*stars(p+vec2(.032,-.058)*SHIMMER,14.)*(.5+H);
}
`,
        // 27. Star Forge
        `// A contracting stellar nursery with a hot accretion plane and two plasma jets.
vec3 paint(vec2 p){
    float t=T*.156+DRIVE*.173;
    vec2 q=turn(-.31+.18*sin(.68*t))*(p-.115*vec2(sin(t*.72),cos(t*.55)));
    float d=length(q);
    vec2 v=vec2(q.x,q.y*1.91);
    float r=length(v);
    float a=atan(v.y,v.x+.00001);
    float drift=t-.84*log(r+.21)+.135*sin(r*3.1+1.36*t);
    vec2 swirl=turn(drift)*v;
    vec2 uv=.87*swirl+.096*t;
    float gas=fbm(uv*2.+13.66);
    float knots=fbm(3.75*uv+vec2(.42*t,gas*2.6));
    vec2 turbulent=swirl+vec2(gas-.5,knots-.5)*(.31+.19*M);
    float arm=cos(3.*(a+drift)+1.5*gas+1.4*sin(2.*knots));
    float smoke=fbm(turbulent*5.33);
    float belt=beam(r-.61-.19*B-.12*K,.33+.36*knots);
    float field=.55*gas+.58*smoke+.20*arm+.12*knots;
    float fiber=beam(field-.792,.031+.027*M);
    float filigree=beam(field-.726,.017)+.67*beam(field-.838,.014);
    float hot=beam(r,.47+.085*B);
    float density=(.17+.81*belt)*(.76+.85*knots);
    vec3 soot=vec3(.022,.033,.154);
    vec3 ember=vec3(1.22,.184,.042);
    vec3 gold=vec3(1.19,.65,.227);
    vec3 col=space(p+.024*t)*(.54+.97*smoke);
    vec3 cloud=mix(soot,vec3(.37,.032,.107),smoothstep(.21,.69,gas));
    col+=cloud*sq(field)*(.5+density);
    col+=mix(vec3(.045,.29,.81),ember,smoothstep(.31,.64,gas+.117*arm))*density*(.13+fiber+.43*filigree);
    col+=gold*sq(fiber)*belt*(.3+.82*STRIKE+1.93*sq(knots));
    col+=ember*sq(hot)*(.74+1.6*field*smoke);
    vec2 jet=vec2(q.x+.036*sin(5.*q.y+2.4*t),abs(q.y));
    float blast=fbm(jet*vec2(21.,4.4)-vec2(0.,.8*DRIVE));
    float stream=beam(jet.x,.009+.077*jet.y)*beam(jet.y,.35+.38*M);
    col+=vec3(.31,.61,1.)*stream*(.61+3.*blast*blast)*(.55+.48*M+.58*STRIKE);
    float core=.102+.036*B+.027*K;
    float corona=d-core*(1.+.31*gas+.18*smoke);
    col+=gold*(beam(corona,.028)*1.44+beam(corona,.15)*.38);
    col+=vec3(1.51,1.31,1.03)*(beam(d,core)*2.27+beam(q.y,.006)*beam(d,.51)*.71);
    vec2 grains=turn(.26*SHIMMER)*swirl;
    col+=vec3(1.47,.82,.44)*stars(grains,22.)*(.44+1.63*belt+.56*S);
    col+=vec3(.61,.82,1.)*stars(turbulent+.017*SHIMMER,45.)*(.44+H+S);
    return col;
}
`,
        // 28. Bioluminescence
        `// A colony of sea pens filters a current of luminous plankton.
vec3 seaPen(vec2 p,float seed,float tint,float size){
    float y=p.y;
    if(y<-.04||y>1.36)return vec3(0.);
    float t=.54*T+.32*DRIVE+seed;
    float sway=sin(1.87*y-t)+.39*sin(5.*y-t*.71);
    p.x+=y*(.178*sway+.131*sin(seed)+.081*(B+.42*K)*cos(3.*y-t));
    p.y/=1.+.079*B+.067*K+.033*sin(t*1.64);
    p.y+=p.x*(.31*cos(2.4*y-t*.38+seed)+.19*sin(4.*y-.86*t));
    float side=sign(p.x);
    float x=abs(p.x);
    if(x>.48)return vec3(0.);
    vec3 cyan=mix(vec3(.016,.56,.62),vec3(.34,.028,.47),tint);
    vec3 mint=mix(vec3(.059,1.18,.71),vec3(1.11,.12,.28),tint);
    vec3 pearl=mix(vec3(.41,.89,1.),vec3(1.,.58,.13),tint);
    float f=p.y;
    float thick=.006+.016*sq(1.-f);
    float aa=.73*pixel()/size;
    float veins=beam(p.x,thick+aa);
    float up=beam(sin(PI*(f-.37*SHIMMER-.089*seed)),.396);
    float stalk=1.-smoothstep(.97,1.02,f);
    vec3 col=(cyan*.43*veins+mint*.23*beam(x,.048))*stalk;
    col+=pearl*veins*stalk*(.17+.68*up+.37*K);
    float a=f-x*(.34+.39*f)-1.53*x*x;
    a+=.049*sin(11.*f-1.7*t+side*1.35)*smoothstep(.0,.19,x);
    float z=a*19.+.24*side;
    float row=floor(z+.5);
    float variation=hash(vec2(row+seed,side));
    float u=(row-.24*side)/19.;
    float note=past(.23+.69*variation,sat(.63*u));
    float taper=sqrt(max(0.,sin(PI*sat((u-.073)/.906))));
    float span=(.032+.179*taper)*(.61+.47*variation+.31*note+.21*M+.091*STRIKE);
    span*=1.-.61*smoothstep(.57,1.,u);
    float end=x-span;
    float off=(z-row)/19.+.011*sin(32.*x+t+3.*variation)*smoothstep(0.,.16,x);
    float reach=(1.-smoothstep(.0,.016,end))*smoothstep(.073,.124,u)*(1.-smoothstep(.899,1.015,u));
    float vanes=beam(off,.0026+.67*aa);
    float barb=beam(sin(198.*x-68.*off+3.*variation),.37);
    float pulse=beam(sin(PI*(x/max(span,.004)-.67*SHIMMER-.6*u)),.52);
    col+=cyan*(.034+.171*barb+.21*vanes)*reach*(.61+.61*note);
    col+=mint*vanes*reach*(.22+.41*up+.53*pulse+note*.3);
    float tip=length(vec2(end,off));
    float sparkle=.51+.43*cos(8.*SHIMMER*1.1+31.*variation);
    float light=1.61*beam(tip,.009+aa)+.19*beam(tip,.023);
    col+=pearl*light*reach*(.47+.87*H+sparkle*(.29+.73*S));
    col+=cyan*sq(taper)*.043*beam(end,.061);
    col+=mint*beam(off,.016)*barb*reach*sq(pulse)*.63;
    return col*smoothstep(-.036,.036,y)*(1.-smoothstep(1.19,1.359,y));
}
vec3 paint(vec2 p){
    p.y*=mix(1.,.73,1.-smoothstep(.55,.97,res.x/res.y));
    float t=.24*T+.092*DRIVE;
    vec2 water=vec2((p.x-.34)/max(.49,2.7-p.y*.61),p.y*.047);
    float rays=fbm(water*vec2(18.,1.)-vec2(t*.38,t*.09));
    vec3 col=mix(vec3(.002,.005,.026),vec3(.012,.206,.233),sat(.45+.51*p.y)*sq(rays+.36));
    col+=vec3(.023,.255,.32)*beam(p.y-1.27,.51)*rays;
    col+=vec3(.21,.68,.89)*stars(p-.033*SHIMMER,31.)*.49;
    float floorY=-.79+.31*fbm(vec2(p.x*2.4+.09*t,2.81));
    col*=.33+.67*smoothstep(-.41,.17,p.y-floorY);
    for(int i=0;i<8;i++){
        float j=float(i);
        float x=-1.91+j*.54+.09*sin(t*.32+j*.13);
        float size=.56+.57*hash(vec2(j,16.1));
        vec2 v=(p-vec2(x,floorY-.11))/size;
        col+=seaPen(v,j*1.38,.38,size)*.211;
    }
    float visible=.12+.78*smoothstep(-1.1,-.43,p.y);
    col+=seaPen((p-vec2(-.39,-.95))/1.46,1.42,.037,1.46)*visible;
    col+=seaPen((p-vec2(.67,-.89))/1.08,5.13,.96,1.08)*visible;
    col+=seaPen((p-vec2(-1.25,-.91))/1.05,8.41,.71,1.05)*visible;
    col+=seaPen((p-vec2(1.45,-.96))/1.39,3.33,.14,1.39)*visible;
    col+=seaPen((p-vec2(.138,-1.01))/.73,7.61,.19,.73);
    float reef=fbm(vec2(4.2*p.x+.11*t,5.37+p.y*2.6));
    float sporesY=p.y+.79-.34*(reef-.5)+.044*sin(4.7*p.x+t*.43);
    vec3 seabed=vec3(.007,.042,.053)*reef;
    seabed+=vec3(.027,.37,.28)*sq(reef)*beam(sporesY,.094);
    col=mix(seabed,col,smoothstep(-.13,.06,sporesY));
    col+=vec3(.37,.86,.62)*stars(p+vec2(.016,-.004)*t,25.)*beam(sporesY,.13);
    vec2 spores=p+.093*sin(4.*p.yx+vec2(t,.79*t));
    col+=vec3(.18,.79,.73)*stars(spores+vec2(.078,-.056)*SHIMMER,11.)*(.75+.97*H);
    col+=vec3(1.,.53,.11)*stars(spores*.86+vec2(.13,-.1)*SHIMMER,8.)*(.41+.69*H);
    for(int i=0;i<2;i++){
        float j=float(i);
        vec2 grid=spores*(2.62+2.7*j)+SHIMMER*vec2(.17+j*.09,-.29);
        vec2 loc=floor(grid);
        float id=hash(loc+vec2(11.,j));
        vec2 v=fract(grid)-.5-.27*sin(t*.78+vec2(14.*id,26.*hash(loc)));
        float r=length(v);
        float a=atan(v.y,v.x+.00001);
        float membrane=.085+.023*cos(7.*a+.84*T+id*19.)+.019*H;
        float glimmer=.59+.32*sin(4.*SHIMMER+id*51.);
        vec3 plankton=mix(vec3(.13,1.,.75),vec3(1.,.53,.061),hash(loc-2.73));
        float body=beam(r-membrane,.014)*.46+beam(r,.026)*1.13+beam(r,.105)*.24;
        float abundance=smoothstep(.49,.96,id)*(1.-smoothstep(.146,.213,r));
        col+=plankton*body*abundance*glimmer*(.43+.87*H+.43*S);
    }
    return col;
}
`,
        // 29. Saffron Dunes
        `// Windward ripples turn into luminous sheet music along the dune crests.
vec3 paint(vec2 p){
    float t=.23*T+.127*DRIVE;
    vec3 sunlit=vec3(1.48,.62,.106);
    vec3 dust=vec3(.95,.172,.037);
    vec3 indigo=vec3(.018,.017,.067);
    float height=p.y-.046;
    vec3 sky=mix(vec3(.017,.135,.189),indigo,smoothstep(.42,1.04,height));
    vec2 drift=vec2(.063*t,.014*t);
    float vapor=fbm(p*vec2(1.23,4.7)+drift);
    vec2 wind=vec2(p.x+.46*vapor,1.94*p.y);
    float aurora=fbm(wind*2.41-drift);
    float banding=beam(vapor+.52*aurora-.86,.071);
    sky+=vec3(.107,.172,.23)*sq(aurora)*(.31+banding)*(.53+M);
    sky+=vec3(.78,.63,.44)*stars(p+drift*.24,26.)*(.67+H+S);
    sky=mix(dust,sky,smoothstep(-.091,.72,height+.12*vapor));
    sky+=sunlit*beam(height-.075,.119)*(.43+.31*vapor);
    vec2 solar=p-vec2(.34+.09*sin(.57*t),.338+.079*cos(.27*t));
    float disc=length(solar)-.273-.037*B-.016*K;
    float crackle=fbm(solar*7.+drift*2.);
    vec3 col=sky+sunlit*(.71*beam(max(disc,0.),.216)+.37*beam(disc,.027));
    col+=vec3(1.5,.967,.36)*(1.-smoothstep(-.004,.003,disc))*(1.19+.69*crackle);
    float azimuth=atan(solar.y,solar.x+.00001);
    float sunspot=.5+.5*cos(azimuth*29.+6.*crackle+.46*t);
    float burst=beam(disc-.037-.015*sunspot,.004+.009*M);
    float rays=beam(disc,.117+.059*STRIKE)*sq(sunspot);
    col+=sunlit*(.43*burst+.51*rays)*(.33+M+.52*STRIKE);
    vec2 orbit=turn(-.37)*solar;
    float ring=length(orbit*vec2(1.,4.8));
    float lanes=beam(ring-.493,.006)+.48*beam(ring-.537,.011)+.13*beam(ring-.58,.04);
    col+=sunlit*lanes*(.32+H+S)*smoothstep(-.05,.054,max(disc,-orbit.y));
    vec2 satellite=solar-vec2(-.41,.141+.056*sin(.62*t));
    float moon=length(satellite)-.087;
    col=mix(col,vec3(.075,.05,.084)*(.84+.63*vapor),1.-smoothstep(-.003,.002,moon));
    col+=sunlit*sat(.59+6.*satellite.x-2.*satellite.y)*beam(moon,.004);
    float rock=fbm(vec2(3.*p.x+t*.09,4.37));
    float skyline=.017+.22*rock+.072*smoothstep(.55,.58,rock);
    col=mix(col,vec3(.72,.16,.066)+.47*sunlit*beam(solar.x,.62),1.-smoothstep(-.004,.004,p.y-skyline));
    float grit=hash(floor(gl_FragCoord.xy));
    for(int i=0;i<7;i++){
        float j=float(i), layer=j/6.;
        float x=p.x*(1.43-layer*.72)+3.7*j+t*(.092+.163*layer);
        float note=past(.08+.12*j,.71-.09*j);
        float driftWave=sin(4.1*x+.51*sin(2.5*x+t*.26));
        float crest=.12-.178*j+.139*driftWave+.089*sin(2.4*x)+.029*sin(8.*x);
        crest+=.057*(B+.78*K)*cos(4.*x-t)+.062*(note+.64*M+.21*STRIKE)*sin(7.2*x+.36*t);
        float depth=crest-p.y;
        if(depth<-.046)continue;
        float slope=x+depth*(.89-.54*layer);
        float facing=.64*cos(slope*4.1)+.37*cos(2.4*slope+.41)+.19*cos(8.*slope);
        float light=smoothstep(-.26,.69,facing+.176*cos(4.*slope+1.5*depth));
        float leeward=smoothstep(-.05,.19,depth-.054*driftWave);
        vec3 umber=mix(vec3(.23,.038,.057),indigo,layer);
        vec3 ochre=mix(vec3(1.29,.29,.058),sunlit,light);
        vec3 sand=mix(umber,ochre,.086+.89*light);
        float ripples=depth*(167.-72.*layer)+6.*sin(x*4.19+depth*4.+j)-t*3.;
        float lines=sq(.5+.5*sin(ripples));
        sand*=1.-.31*leeward+.16*(lines-.53)*(1.+M)+.119*(grit-.52);
        sand=mix(sand,dust+.23*sunlit,(1.-layer)*.37);
        sand*=1.-.54*layer;
        float seam=beam(depth,.0035+.004*H);
        float glints=beam(depth-.017,.0024)+beam(depth-.036,.002);
        sand+=sunlit*(seam*(.52+note)+glints*(.12+.45*H))*(.46+.54*light);
        col=mix(col,sand,smoothstep(-pixel(),pixel(),depth));
        col+=sunlit*beam(depth,.025)*(.075+.61*sq(grit)*S);
        float gust=beam(depth+.014,.021)*sq(.5+.5*sin(3.91*x-1.8*SHIMMER));
        col+=sunlit*gust*(.21+.42*H+.14*M);
    }
    vec2 blowing=vec2(p.x-.26*SHIMMER,p.y+.043*sin(3.*p.x-t));
    return col+sunlit*stars(blowing*vec2(.61,2.3),21.)*(.14+.87*H)*beam(p.y+.31,.49);
}
`,
        // 30. Moiré
        `// Interference between counter-rotating, slightly detuned pleats of silk.
float filament(float phase,float width){
    float aa=max(.03,fwidth(phase));
    float x=abs(fract(phase/TAU+.5)-.5)*TAU;
    return (1.-smoothstep(width-.51*aa,width+.51*aa,x))*(1.-smoothstep(2.,5.9,aa));
}
vec3 paint(vec2 p){
    float t=.31*T+.16*DRIVE;
    vec2 v=turn(t*.39)*p;
    float radius=length(v);
    float angle=atan(v.y,v.x+.000001);
    float u=log(radius+.142);
    float spiral=angle+.72*u+.39*sin(u*2.63-t*.72);
    float crest=cos(5.*spiral+.66*t);
    float pleat=sin(5.*spiral+.66*t);
    float fold=.125*sin(3.*angle-2.*u-.8*t)+.072*sin(8.*angle+1.73*t);
    float r=u+.087*crest+.026*sin(10.*spiral)+fold*.47;
    float spacing=.37+.12*sin(t*.66)+.047*B+.015*K;
    vec2 left=v+vec2(spacing,.16*cos(t*.91));
    vec2 right=v-vec2(spacing,.15*sin(t*.81));
    float a=68.*length(left)+27.*r+(1.16+2.43*M)*crest-t*3.;
    float b=67.*length(right)+29.*r-(3.55+1.91*B)*pleat+t*3.23;
    float warp=6.*fold+1.6*sin(4.*u-t);
    float beat=.5*(a-b)+warp;
    float wave=.5*(a+b);
    float weave=cos(wave)*cos(beat);
    float coverage=.099+.037*M+.069*min(1.83,fwidth(wave));
    float threads=beam(weave,coverage)*(.118/coverage);
    float shimmer=filament(a+warp,.39+.17*H)*filament(b-warp,.74);
    float arcs=filament(2.*beat,.32+.18*S);
    float sheen=sq(.5+.5*sin(spiral*5.+2.44*u-.73*t));
    float front=smoothstep(-.78,.84,sin(spiral*5.+.66*t+fold*1.71));
    float bright=beam(radius-.72-.15*B,.97);
    vec3 jade=vec3(.02,.84,.67);
    vec3 silk=vec3(1.37,.22,.029);
    vec3 blue=vec3(.051,.134,.76);
    float spectrum=.5+.5*cos(2.*angle-2.73*u+t);
    vec3 thread=mix(mix(blue,jade,smoothstep(.0,.54,spectrum)),silk,smoothstep(.42,.92,spectrum));
    vec3 col=blue*(.024+.096*sq(1.-front));
    col+=thread*(.018+.196*sheen)*(.31+.71*sq(cos(beat)));
    col+=thread*threads*(.74+.88*sheen+.53*sq(cos(wave)));
    col+=mix(jade,silk,front)*arcs*(.11+.26*front);
    col+=vec3(.78,.97,1.12)*(shimmer*(.53+1.51*H)+threads*sheen*(.19+.94*S));
    col*=bright*(.51+.63*front)*smoothstep(.037,.164,radius);
    return col+vec3(.034,.47,.88)*beam(radius,.068)*(.27+P);
}
`,
        // 31. Deep Cut
        `// A lacquer master on a brushed deck, with sound written into the rotating grooves.
float plate(float d){
    return 1.-smoothstep(-pixel()*.72,pixel()*.72,d);
}
vec3 steel(float k){
    return vec3(.21,.189,.17)*(.26+beam(k+.52,.24))
        +vec3(.95,.83,.65)*beam(k-.43,.36)+vec3(.28,.56,.71)*beam(k+.86,.17);
}
float trace(float u,float age){
    float x=clamp(u,0.,1.)*30.;
    float bin=floor(x);
    return mix(past(bin/30.,age),past(min(1.,(bin+1.)/30.),age),smoothstep(.0,1.,fract(x)));
}
vec3 paint(vec2 p){
    float t=.92*T+1.06*DRIVE;
    float portrait=1.-smoothstep(.68,.94,res.x/res.y);
    vec2 q=turn(-.112+.026*sin(.13*T)+1.571*portrait)*p;
    q.y*=1.21+.052*sin(.17*T);
    q/=max(.68,1.+.107*q.y);
    q.x+=.28*smoothstep(1.,1.56,max(res.x/res.y,res.y/res.x));
    q.y-=.035;
    float r=length(q),a=atan(q.y,q.x+.00001);
    float spin=a+t;
    float grain=hash(floor(gl_FragCoord.xy));
    float brush=noise2(vec2(3.61*q.x,q.y*273.));
    vec3 copper=vec3(1.28,.399,.065);
    vec3 ice=vec3(.045,.56,.71);
    vec3 dark=vec3(.014,.015,.021);
    vec3 col=dark*(1.13+.74*brush+.22*grain)+vec3(.106,.056,.026)*beam(q.x-1.37,.49);
    col+=copper*.13*beam(r-1.18,.173)+ice*.061*beam(r-1.23,.28);
    float seam=box(q-vec2(.25,0.),vec2(1.669,1.36));
    col+=steel(.51*q.y)*beam(seam,.009);
    vec2 panel=q-vec2(1.46,-.36);
    col=mix(col,dark*.29,plate(box(panel,vec2(.213,.588))-.032));
    col+=steel(panel.y*1.67)*beam(box(panel,vec2(.213,.588))-.032,.005);
    vec2 meter=vec2(panel.x,fract(panel.y*21.)-.5);
    float lamp=plate(box(vec2(abs(meter.x)-.083,meter.y*.04),vec2(.064,.012)));
    float gain=panel.x<0.?B+.21*K:M+.31*H;
    float lit=1.-smoothstep(.04,.14,panel.y+.48-1.18*gain);
    vec3 led=mix(ice,copper,smoothstep(.18,.39,panel.y));
    col+=led*step(abs(panel.y),.545)*(.067+lit)*(1.46*lamp+.083*beam(panel.x,.116));
    float head=cos(a+.93+.093*sin(.31*T));
    float shine=sq(sq(sq(head)));
    float flash=beam(cos(a-.63),.113);
    float dots=abs(fract(a*124./TAU)-.5);
    float steps=abs(fract((r-1.062)*43.)-.5);
    float studs=(1.-smoothstep(.21,.46,dots))*(1.-smoothstep(.21,.48,steps));
    vec3 rim=steel(head)*(.44+.56*brush)+copper*(.084+.73*beam(head+.46,.34));
    rim*=.21+.74*studs;
    rim+=steel(head)*(beam(r-1.121,.005)+beam(r-1.063,.004));
    col*=.39+.61*smoothstep(1.113,1.23,r);
    col=mix(col,rim,plate(r-1.128));
    float hat=H+.38*S;
    float groove=305.*r+.49*sin(7.*spin+26.*r);
    float etch=.68+.25*cos(groove)+.12*sin(63.*r+1.42*sin(3.*spin));
    vec3 reflected=mix(ice,copper,.5+.45*head);
    vec3 vinyl=dark*(.39+.76*grain);
    vinyl+=etch*(vec3(.34,.405,.444)*shine+vec3(.65,.54,.47)*flash)*(.68+.61*H);
    vinyl+=reflected*etch*(.076+.23*sq(shine))*(.61+.57*hat);
    vinyl*=1.-.62*beam(sin(21.72*r+.49),.089);
    float sector=acos(clamp(cos(spin),-1.,1.))/PI;
    float history=trace(sector,.076);
    float signal=trace(sector,0.);
    float outer=r-.76-.163*signal-.045*B-.029*K-.022*sin(4.*spin);
    float inner=r-.63-.093*history-.033*M-.017*sin(6.*spin+t);
    float chatter=beam(fract(a*146./TAU)-.5,.113);
    float fan=plate(max(outer,-inner));
    vinyl+=copper*(beam(outer,.004+.002*hat)*(.78+.62*B)+.13*beam(outer,.033));
    vinyl+=mix(ice,copper,sector)*fan*(.084+.57*chatter)*(.36+signal+.84*STRIKE);
    vinyl+=ice*(.86*beam(inner,.004)+.16*beam(inner,.027))*(.76+.55*hat);
    float echo=r-.424-.082*sin(4.*spin+1.92*t)*history-.043*M;
    vinyl+=ice*beam(echo,.007)*(.41+M)+copper*beam(echo-.032,.003)*(.35+hat);
    vinyl+=copper*(.47+.35*hat)*beam(r-1.048,.004);
    col=mix(col,vinyl,plate(r-1.056));
    vec2 art=turn(t)*q;
    float printY=art.y+.044*sin(8.*art.x);
    vec3 label=mix(vec3(.058,.14,.172),vec3(.76,.056,.016),smoothstep(-.003,.002,printY+.063));
    label=mix(label,vec3(1.33,.54,.099),plate(length(art-vec2(.051,.073))-.194));
    float stripe=beam(sin(printY*134.),.32)*smoothstep(.14,.24,r);
    label*=1.-.67*stripe;
    label+=vec3(1.21,.87,.46)*(beam(r-.309,.003)+beam(r-.105,.003)+beam(printY+.094,.006));
    label*=.68+.19*grain+.19*shine;
    col=mix(col,label,plate(r-.328));
    col=mix(col,steel(head),plate(r-.034));
    col+=vec3(1.,.96,.78)*beam(length(q-vec2(-.009,.017)),.012);
    vec2 pivot=q-vec2(1.197,.573);
    vec2 arm=turn(.57+.023*sin(T*.47)+.013*M)*pivot;
    float bearing=length(pivot);
    vec2 headPos=turn(-.28)*(arm+vec2(0.,1.045));
    float rail=box(arm+vec2(0.,.482),vec2(.031,.495));
    float pickup=box(headPos,vec2(.058,.117))-.008;
    float shadow=min(box(arm+vec2(-.078,.543),vec2(.067,.55)),box(headPos+vec2(-.076,.059),vec2(.093,.159)));
    col*=.29+.71*smoothstep(-.04,.054,shadow);
    col=mix(col,steel(bearing*29.-4.2)*(.53+.53*brush),plate(bearing-.211));
    col=mix(col,steel(pivot.x*7.),plate(bearing-.127));
    col=mix(col,steel(arm.x*32.)*(.72+.25*grain),plate(rail));
    col=mix(col,steel(arm.x*15.),plate(box(arm-vec2(0.,.129),vec2(.082,.16))));
    col=mix(col,vec3(.052,.037,.03)+.27*steel(headPos.x*19.),plate(pickup));
    col+=steel(headPos.x*15.)*.62*beam(pickup,.004);
    col+=copper*beam(headPos.y+.067,.006)*plate(pickup);
    float stylus=length(headPos+vec2(0.,.131));
    return col+vec3(1.74,.126,.018)*(beam(stylus,.013)*1.55+.154*beam(stylus,.053))*(1.+S+K);
}
`,
        // 32. Splinter
        `// A rotating spray of double-pointed crystals. A different spectrum bin drives each crystal.
vec3 paint(vec2 p){
    vec2 q=p-.124*vec2(sin(.51*T),cos(.43*T));
    float radius=length(q);
    float theta=atan(q.y,q.x+.000001);
    float t=.28*T+.19*DRIVE;
    vec3 cyan=vec3(.091,.761,1.16);
    vec3 ruby=vec3(1.12,.088,.183);
    vec3 pearl=vec3(.92,1.06,1.33);
    vec3 violet=vec3(.26,.1,.83);
    vec3 col=space(p+.014*SHIMMER)*.72;
    float dust=fbm(turn(.26*t)*q*2.1);
    vec2 rays=vec2(cos(theta+.19*t),sin(theta+.19*t));
    float streak=sq(noise2(42.*rays))*noise2(13.*rays);
    col+=(violet*sq(dust)*.4+cyan*(.104+streak))*beam(radius,.38+.22*B);
    for(int i=0;i<6;i++){
        float j=float(i),depth=j*.2;
        float orbit=.21*(j-2.3)*t+1.23*j;
        vec2 layer=turn(orbit)*q;
        float angle=atan(layer.y,layer.x+.000001);
        float count=26.-j*3.;
        float sector=TAU/count;
        float index=floor(angle/sector+.5);
        float seed=hash(vec2(mod(index,count),j+2.));
        float pitch=hash(vec2(j,mod(index,count)+6.1));
        float note=past(seed,.061*j);
        vec2 v=turn(-index*sector)*layer;
        float travel=.5+.5*sin(seed*41.+t*(.91+depth));
        float start=.069+(.39+.69*depth)*sq(seed)+(.046+.195*depth)*travel;
        start+=(.11*K+.13*B+.23*note)*(.51+seed);
        float extent=(.21+.57*pitch+.27*depth)*(.71+.44*travel+.27*M);
        float u=(v.x-start)/extent;
        if(u<-.065||u>1.065)continue;
        float spread=max(.01,v.x)*sector*.485;
        float y=v.y/spread;
        float turnFace=sin(3.7*t+29.*seed+depth);
        float ridge=(u-.5)*(.41*turnFace+.35*M-.18)+.119*turnFace;
        float mid=.24+.43*pitch;
        float width=min(u/mid,(1.-u)/(1.-mid))*(.61+.14*depth);
        float side=y-ridge;
        float d=(abs(side)-width)*spread;
        float line=.0018+.0016*depth+pixel()*.32;
        float shell=1.-smoothstep(-line,line,d);
        float axis=side-.275*width*turnFace;
        float ratio=side/max(.027,width);
        float bevel=abs(ratio)-.68;
        float normal=step(0.,axis)*.4+step(0.,bevel)*.31+step(mid,u)*.17;
        float refractAngle=normal+u*.26+ratio*.065+t*.29+pitch*5.79;
        float light=sq(.5+.5*cos(TAU*refractAngle));
        float color=.5+.5*cos(9.*seed+.62*t+normal*1.47);
        vec3 gem=mix(cyan,violet,smoothstep(.25,.76,color));
        gem=mix(gem,ruby,smoothstep(.72,1.,color));
        vec3 pane=gem*(.049+.71*light)*(.54+.58*pitch+.23*M);
        pane+=pearl*beam(fract(refractAngle)-.5,.031)*(.21+.31*H);
        pane+=gem*(.39*beam(axis*spread,line)+.27*beam(bevel*spread,line));
        pane+=pearl*beam((u-mid-.14*side)*extent,line)*.21;
        float sparkle=sq(sq(light))*(.46+H+S);
        float clear=.56+.39*depth;
        col=mix(col,pane,clear*shell);
        col+=mix(gem,pearl,.24+sparkle*.23)*beam(d,line)*(.43+sparkle)*(.38+depth);
        col+=gem*beam(d,line*4.)*.084;
    }
    float lens=beam(q.y-.039*q.x,.004)*beam(radius,.6);
    col+=cyan*beam(radius,.223)*.45+pearl*(1.69*beam(radius,.068+.039*K)+.51*lens);
    vec2 spray=turn(.37*t)*q/(.81+.071*B+.13*K);
    return col+pearl*stars(spray,25.)*(.71+H+S);
}
`,
        // 33. Midnight Rain
        `// Fold the rain-slick pavement across the skyline before projecting both walls.
vec3 paint(vec2 p){
    float t=.63*T+.72*DRIVE;
    p-=vec2(.18*sin(.34*T),.04+.032*cos(.55*T));
    float ground=max(-p.y,0.);
    vec2 q=vec2(p.x,abs(p.y));
    if(ground>0.){
        vec2 water=p*vec2(13.,183.)+vec2(0.,-t*3.);
        float swell=noise2(water*.51)+.6*noise2(water*1.7)-.8;
        q+=vec2(.16,.25)*swell*ground*(1.+.6*B);
    }
    vec3 red=vec3(1.4,.025,.09),ice=vec3(.006,.61,1.2);
    float haze=beam(q.x,.32)*exp(-q.y*1.5);
    float moon=length(q-vec2(.04,.48))-.188-.027*B;
    vec3 col=vec3(.014,.019,.047)+vec3(.32,.062,.17)*haze;
    col+=vec3(.6,.24,.19)*(beam(moon,.069)*.43+1.-smoothstep(-.004,.004,moon));
    col*=.39+.94*fbm(3.*q+vec2(.1*T,0.));
    for(int i=0;i<3;i++){
        float f=float(i),layer=(3.-f)*.85;
        float gx=(abs(q.x)+.017)*8.*layer;
        float n=hash(vec2(floor(gx)*sign(q.x),f+7.));
        float roof=(.085+.49*n)*(.56+abs(q.x))+.05;
        vec2 w=vec2(fract(gx),q.y);
        float mask=smoothstep(.012,.16,abs(q.x))*smoothstep(-.009,0.,roof-w.y);
        vec2 windows=w*vec2(7.,71.);
        float panes=step(.41,fract(windows.x))*step(.65,fract(windows.y))*step(.47,hash(floor(windows)+n));
        col=mix(col,vec3(.021,.033,.071)+mix(ice,red,n)*panes*(.1+.32*band(n)),mask*(.4+.21*f));
    }
    float z=1./max(.032,abs(q.x));
    float y=q.y*z,road=z+t;
    vec2 wall=vec2(.59*road,.83*y);
    vec2 id=floor(wall)+vec2(sign(p.x)*14.,2.);
    vec2 uv=fract(wall)-.5;
    float seed=hash(id),power=band(seed);
    float top=1.68+2.1*hash(vec2(id.x,4.));
    float fog=1.-smoothstep(4.,19.,z);
    float mask=fog*smoothstep(.0,.06,top-y);
    vec3 light=mix(red,ice,smoothstep(.32,.68,seed));
    float aa=clamp(pixel()*z*z*.45,.005,.11);
    vec3 facade=vec3(.009,.014,.033)+light*.024;
    vec2 panel=uv-vec2(.1,0.);
    float frame=box(panel,vec2(.172,.32+.08*power));
    float neon=beam(frame,.013+aa*.38)+.17*beam(frame,.076);
    vec2 letters=fract((panel+.11)*vec2(8.,10.))-.5;
    float glyph=beam(box(letters,vec2(.24,.29)),.091)*step(.4,hash(floor((panel+.11)*vec2(8.,10.))+id));
    float glass=beam(fract(uv.x*9.)-.5,.23)*beam(fract(uv.y*8.)-.5,.27);
    facade+=light*(neon+.77*glyph*step(frame,-.03))*(.32+power+.38*STRIKE)*step(.27,seed);
    facade+=vec3(.48,.61,.79)*glass*(.15+.42*seed)*step(.3,hash(floor(uv*vec2(9.,8.))+id))*step(.09,frame);
    float train=beam(y-.14,.012+.01*K)+.28*beam(y-.14,.064);
    facade+=mix(ice,red,step(0.,p.x))*train*(1.+sin(road*1.6+2.*t)*.7);
    col=mix(col,facade,mask);
    col+=vec3(1.,.43,.15)*beam(length(q*vec2(.63,1.)),.054+.034*K)*2.4;
    if(ground>0.){
        float lane=abs(p.x)-ground*(.97+.14*B);
        col*=.31+.51*noise2(vec2(26.*p.x,218.*p.y-t));
        col+=vec3(1.,.49,.25)*beam(lane,.009+.009*ground)*smoothstep(.1,.18,ground)*smoothstep(.53,.65,fract(.75/ground+t*.5));
    }
    for(int i=0;i<3;i++){
        float f=float(i);
        vec2 rain=vec2(p.x-.19*p.y,p.y)*vec2(67.-22.*f,9.-3.*f);
        float seedX=hash(vec2(floor(rain.x),f+17.));
        rain.y+=SHIMMER*(4.+4.*seedX)+seedX*16.;
        vec2 drop=fract(rain)-.5;
        float wet=beam(drop.x,.042+.015*S)*edge(drop.y,.23+.14*H);
        col+=vec3(.52,.72,1.)*wet*smoothstep(.57,.93,hash(floor(rain)))*(.5+.53*S);
    }
    return col;
}
`,
        // 34. Nautilus
        `// A cutaway spiral, each pressure chamber acting as a curved pearl mirror.
vec3 paint(vec2 p){
    vec2 origin=vec2(.15*sin(T*.38),.06*cos(.42*T));
    p-=origin;
    float r=max(.0001,length(p));
    vec2 q=turn(-.15*DRIVE-.23*sin(T*.38))*p;
    float a=atan(q.y,q.x+.00001),theta=a/TAU;
    float depth=fbm(p*2.1+vec2(.14*T,0.));
    vec3 sea=vec3(.002,.014,.034)+vec3(.015,.17,.19)*depth*depth;
    float rays=noise2(vec2((p.x+.4)/(2.44+abs(p.y-1.))*18.,.22*T));
    sea+=vec3(.08,.28,.23)*rays*rays*sat(.44+.42*p.y);
    sea+=vec3(.37,.98,.74)*(stars(p+vec2(.02,-.046)*T,7.)+stars(p-.017*T,19.)*.36);
    float rim=.828+.057*B+.044*K+.088*cos(a-.5)+.021*sin(a*3.);
    float cut=r-rim;
    sea+=vec3(.043,.35,.39)*beam(cut,.14);
    float wake=sin(4.*a+2.8*DRIVE);
    float crest=cut-.184-.062*wake;
    float pearls=beam(sin(7.*a+3.1*SHIMMER),.088);
    sea+=vec3(.16,.59,.56)*beam(crest,.004)*(.5+.46*cos(124.*a))*(.53+.45*wake);
    sea+=vec3(.98,.61,.18)*pearls*beam(crest,.021)*(.45+.72*H);
    if(cut>.035)return sea;
    float spiral=1.18*log(r)-theta-.071*DRIVE+.055*sin(T*.6)-.064*B;
    float u=fract(spiral);
    float arch=sin(u*PI);
    float ribs=20.*theta+(.62+.18*M+.075*STRIKE)*arch+.18*sin(2.*a+DRIVE)+.14*M*cos(u*TAU);
    float v=fract(ribs);
    float song=past(fract(floor(ribs)*.05),sat(.87-r));
    float vault=sqrt(max(0.,sin(PI*v)*arch));
    vec3 normal=normalize(vec3(cos(PI*u)-.21*cos(PI*v),cos(PI*v)*.79,.14+.94*vault));
    normal.xy=turn(a)*normal.xy;
    vec3 ref=reflect(vec3(0.,0.,-1.),normal);
    float tide=sin(13.*u+2.*sin(5.*v+.64*T)+song*3.);
    float tooth=sin(119.*u+4.*sin(11.*v+1.6*tide))*smoothstep(.23,.57,r);
    float gleam=.5+.5*cos(.87*T+5.*ref.y+tide+.64*cos(a*6.+7.*u));
    vec3 pearl=mix(vec3(.014,.18,.24),vec3(.33,.87,.67),gleam);
    pearl=mix(pearl,vec3(.99,.45,.23),.21+.21*cos(ref.x*6.+tide));
    float lamp=beam(ref.y+.31*ref.x-.4,.14)+.33*beam(ref.y+.31*ref.x-.54,.039);
    vec3 shell=pearl*(.053+vault*(.44+.51*song+.092*tooth))*(.71+.36*normal.y);
    shell+=vec3(.72,.98,.94)*lamp*(.14+.55*vault+.32*H);
    float wall=min(min(u,1.-u),.43*min(v,1.-v));
    float fine=smoothstep(.05,.27,r);
    vec3 gold=vec3(1.,.57,.19);
    shell+=gold*(beam(wall,.008)+.24*beam(wall-.026,.006))*(.6+.46*normal.x+.46*S);
    vec2 gem=(vec2(u,v)-vec2(.67,.54))*vec2(1.9,1.);
    float bead=length(gem)-.102-.041*song;
    shell+=vec3(.35,1.,.89)*beam(bead,.016)*fine*(.52+H);
    shell+=vec3(1.,.9,.6)*beam(length(gem+vec2(.054,-.056)),.038)*fine*(1.+STRIKE);
    shell*=.29+.73*fine;
    shell+=vec3(.049,.38,.37)*beam(r,.081);
    shell+=gold*beam(r,.027+.016*STRIKE)*1.37;
    shell+=gold*beam(cut+.041,.005)*(.64+.46*cos(92.*a));
    return mix(shell,sea,smoothstep(-.004,.005,cut))+gold*beam(cut,.009)*(1.+.3*sin(a*37.));
}
`,
        // 35. Photosphere
        `// Magnetically confined plasma loops break free above the photosphere.
vec3 paint(vec2 p){
    vec2 q=p+vec2(.31+.1*sin(.31*T),.68+.095*cos(.24*T));
    float r=length(q),a=atan(q.y,q.x+.00001);
    float rad=1.08+.041*B+.046*K;
    float d=r-rad;
    vec3 copper=vec3(1.3,.146,.008);
    vec3 col=space(p+.021*T)*.73+vec3(.043,.006,.017);
    vec2 sun=q/max(rad,r+.0001);
    vec2 u=turn(.083*DRIVE)*sun*(5.8-1.38*min(1.,d))-.36*T;
    float fire=fbm(u);
    float curls=fbm(u*2.65+2.88*fire+vec2(.34*T,-.4*T));
    float warp=fire+.64*curls;
    float spray=beam(d-(warp-.47)*.12,.061);
    float emission=pow(max(.001,warp),3.)*exp(-max(d,0.)*5.4);
    col+=copper*(emission*(.53+.74*M)+.09*spray);
    if(d<.007){
        float z=sqrt(max(.0,1.-dot(sun,sun)));
        vec2 uv=sun/(1.+z)*9.2+vec2(.31*T,0.);
        vec2 flow=vec2(fbm(uv+vec2(.13*T,0.)),fbm(uv*1.35-vec2(.12*T,0.)));
        vec2 arcs=uv*1.63+flow*(3.74+.55*M);
        float cell=fbm(arcs),grain=fbm(arcs*4.2+flow*8.);
        float spot=smoothstep(.26,.57,cell+.28*grain);
        float flux=(.15+cell*grain*2.56)*spot;
        float thread=beam(sin(21.*cell+9.*grain-.6*SHIMMER),.36);
        vec3 boiling=vec3(.29,.008,.002)*flux+copper*flux*flux;
        boiling+=vec3(1.,.58,.059)*sq(sq(flux))*(.31+thread*.42+.33*H);
        boiling+=vec3(1.,.23,.03)*beam(spot-.62,.21)*(.32+.48*STRIKE);
        col=mix(boiling*(.78+.32*z),col,smoothstep(-.02,.006,d));
    }
    col+=vec3(1.68,.52,.05)*beam(d,.017+.016*fire)*(1.+fire+.61*H);
    if(d>-.12&&d<.93){
        for(int i=0;i<3;i++){
            float f=float(i),n=13.+8.*f;
            float longitude=a*n/TAU+f*17.2+.23*DRIVE;
            longitude+=d*(.84*sin(3.*a-.33*T)+.66*cos(7.*a+f+.27*T))+.12*(warp-.72);
            float id=mod(floor(longitude),n),seed=hash(vec2(id,f+4.));
            float arch=fract(longitude)-.5;
            float lift=.08+.29*seed+.24*past(seed,.33*seed)+.13*STRIKE;
            lift*=.77+.26*cos(.93*DRIVE+7.*seed);
            float err=length(vec2(arch*(2.19+.93*seed),(d+.033)/lift))-.91-.17*(warp-.72);
            float plasma=beam(err,.027)+.19*beam(err,.131);
            plasma+=.37*beam(sin(err*33.+fire*3.-1.4*T),.25)*beam(err,.23);
            col+=vec3(1.72,.29,.02)*plasma*(.19+fire)*smoothstep(-.12,.09,d)*(1.-smoothstep(.73,.93,d));
        }
    }
    col+=copper*stars(p-vec2(.037,.12)*SHIMMER,11.)*(.32+.82*S)*smoothstep(-.1,.12,d);
    vec2 m=p-vec2(.56+.27*sin(.32*T),.28+.16*cos(.41*T));
    float moon=length(m)-.257;
    float sliver=sat(-dot(m,q/max(.0001,r))*3.9);
    col=mix(vec3(.006,.003,.011)+copper*.086*beam(moon,.048)*sliver,col,smoothstep(-.004,.003,moon));
    return col+vec3(1.47,.4,.037)*beam(moon,.008)*(.28+1.44*sliver+.35*S);
}
`,
        // 36. Gyroid
        `// Rotate the ray into crystal space once. The two faces of the lattice
// reflect different strips of light, with a warm emitter inside the void.
float shell(vec3 q,float scale,float width){
    vec3 t=q*scale;
    float field=dot(sin(t),cos(t.zxy));
    float cell=(abs(field)-width)*(.52/scale);
    return max(cell,abs(length(q)-.632)-.142);
}
vec3 paint(vec2 p){
    p=turn(.13*sin(T*.2))*p;
    float radius=length(p);
    vec3 ice=vec3(.011,.73,.84),ember=vec3(1.23,.26,.029);
    vec3 col=space(p+.02*DRIVE)*.56+vec3(.009,.014,.032);
    float dust=fbm(p*2.+vec2(.06*T,.0));
    col+=mix(ice,ember,smoothstep(-.65,.88,p.x))*(.031+.38*dust*dust)*beam(radius-.67,.59);
    vec2 orbit=vec2(p.x,p.y/.34);
    float bandR=length(orbit);
    float phi=atan(orbit.y,orbit.x+.00001);
    float path=1.11+.077*sin(phi*3.+DRIVE)+.077*B;
    float pulse=.5+.5*cos(phi*6.-2.1*SHIMMER);
    vec3 halo=ember*(.6*beam(bandR-path,.012)+.15*beam(bandR-path-.055,.008));
    halo+=vec3(1.4,.82,.27)*beam(bandR-path,.028)*pow(pulse,8.)*(1.1+S);
    if(p.y>=0.)col+=halo;
    float zoom=1.+.072*B+.069*K;
    vec3 rd=normalize(vec3(p/zoom,-3.15)),eye=vec3(0.,0.,3.);
    mat2 roll=turn(.25*DRIVE),pitch=turn(.37*T);
    eye.yz=pitch*eye.yz;
    rd.xy=roll*rd.xy;rd.yz=pitch*rd.yz;
    float center=dot(-rd,eye),span=.78*.78-9.+center*center;
    if(span>0.){
        vec3 q=eye+rd*(center-sqrt(span));
        float scale=9.15+1.34*sin(.38*DRIVE)+.67*M;
        float width=.19+.12*B+.083*STRIKE;
        float dist=0.,glow=0.;
        for(int i=0;i<45;i++){
            dist=shell(q,scale,width);
            glow+=.0085/(1.+86.*abs(dist));
            if(dist<.00138 || dot(q,rd)>sqrt(span))break;
            q+=dist*rd;
        }
        col+=ice*(glow+.38*beam(radius,.44));
        col+=ember*beam(radius,.13)*(1.+2.*K);
        if(dist<.00138){
            vec3 s=sin(q*scale),c=cos(q*scale);
            float f=dot(s,c.zxy);
            vec3 lattice=sign(f)*(c*c.zxy-s*s.yzx);
            vec3 face=sign(length(q)-.632)*normalize(q);
            float seam=abs(length(q)-.632)-.142-(abs(f)-width)*(.52/scale);
            vec3 normal=normalize(mix(lattice,face,smoothstep(-.005,.005,seam))+.000001);
            vec3 ref=reflect(rd,normal);
            ref.yz=transpose(pitch)*ref.yz;
            ref.xy=transpose(roll)*ref.xy;
            float facing=sat(dot(normal,-rd));
            float depth=.48-.58*dot(q,rd);
            float caustic=ref.y+.28*ref.x+.16*sin(ref.z*5.+T);
            float veins=dot(sin(q*29.),cos(q.zxy*29.));
            float facets=beam(fract(veins*.92-.16*SHIMMER)-.5,.091);
            float lamps=beam(caustic-.32,.078)+.59*beam(caustic-.54,.018);
            float groove=beam(length(q)-.751,.004)+beam(length(q)-.735,.002);
            float core=sat(dot(normal,-q)*1.41);
            vec3 skin=mix(vec3(.021,.009,.051),vec3(.012,.37,.52),sq(.51+.49*ref.x));
            skin*=.34+.72*depth+.28*facets;
            skin+=vec3(.49,.96,1.04)*(lamps*(1.+.37*H)+sq(1.-facing)*.79);
            skin+=ember*(beam(caustic+.56,.048)+.31*beam(caustic+.67,.15))*(.84+.5*S);
            skin+=ice*(.33*facets*band(sat(.52+.61*q.x))+.31*groove);
            skin+=ember*core*core*.77;
            col=skin*(.13+1.13*depth)+ember*glow*.54;
        }
    }
    return col+(p.y<0.?halo:vec3(0.));
}
`,
        // 37. Ripple Tank
        `// Accumulate the slope and Hessian of concentric wave trains. The inverse
// focal area of the refracted beams paints the caustics on the tank floor.
void source(vec2 v,float k,float phase,float amp,inout vec2 slope,inout vec3 curve){
    float r=max(.001,length(v));
    vec2 n=v/r;
    float wave=r*k-phase;
    float amplitude=amp/(1.+.82*r);
    float radial=sin(wave)*amplitude;
    float tangential=radial/max(.048,r);
    slope+=n*radial;
    curve+=(amplitude*k*cos(wave)-tangential)*vec3(n.x*n.x,n.y*n.y,n.x*n.y)
        +vec3(tangential,tangential,0.);
}
vec3 paint(vec2 p){
    vec2 q=turn(.16*sin(.26*DRIVE))*p;
    q.y*=1.12+.061*sin(.41*T);
    vec2 a=.58*vec2(cos(.52*T),sin(.52*T));
    vec2 b=.66*vec2(cos(.47*T+2.53),sin(.47*T+2.53));
    vec2 c=.43*vec2(cos(.74*T-1.7),sin(.74*T-1.7));
    vec2 slope=vec2(0.);
    vec3 curve=vec3(0.);
    float bass=length(q-a),mid=length(q-b),treble=length(q-c);
    float impact=beam(bass-1.72*AGE,.17)*exp(-1.32*AGE);
    source(q-a,17.,4.6*DRIVE+.88*B,.23+.29*B+.47*impact+.14*K,slope,curve);
    source(q-b,23.,4.2*T+1.16*M,.17+.26*M+.14*STRIKE,slope,curve);
    source(q-c,35.,6.2*SHIMMER,.076+.17*H+.092*S,slope,curve);
    source(q,8.,2.4*DRIVE,.1+.11*past(.18,sat(length(q)*.58)),slope,curve);
    float focal=(1.+.113*curve.x)*(1.+.113*curve.y)-.01277*sq(curve.z);
    vec2 bed=q+.113*slope;
    vec2 cell=fract(bed*5.+.5)-.5;
    float grout=beam(max(abs(cell.x),abs(cell.y))-.49,.022);
    float depth=fbm(3.*bed+vec2(.19*T,.04*T));
    vec3 jade=vec3(.014,.54,.41),pool=vec3(.008,.078,.186);
    vec3 col=mix(pool,jade,depth*.77)*(.45+.42*depth+.71*grout);
    col+=vec3(.13,.81,.62)*beam(focal,.168)*(.2+.67*depth);
    vec3 normal=normalize(vec3(slope,1.));
    vec3 ref=reflect(normalize(vec3(.34*q,-1.)),normal);
    float lamp=.58*ref.x+.81*ref.y+.16*cos(4.*ref.z+.48*T);
    vec3 lapis=vec3(.027,.33,.86),gold=vec3(1.46,.62,.084);
    col+=lapis*(.21+.41*depth)*beam(lamp+.43,.24);
    col+=vec3(.61,1.,1.22)*(beam(lamp+.46,.061)+.39*beam(lamp+.61,.018))*(.8+H);
    col+=gold*(beam(lamp-.65,.065)+.18*beam(lamp-.63,.22))*(.71+.53*S);
    col+=vec3(.36,.92,.93)*(.36*beam(length(q-a),.083)+impact*.21)*(.7+B);
    col+=gold*(beam(mid,.069)+.24*beam(mid-.11,.013))*(.81+STRIKE);
    col+=lapis*beam(treble,.071);
    float bead=min(bass,min(mid,treble));
    float seed=.042+.019*B;
    float glint=beam(bead-seed,.007);
    vec2 drop=q-(bead==bass?a:(bead==mid?b:c));
    col*=.22+.78*smoothstep(seed*.73,seed,bead);
    col+=vec3(.31,.89,1.)*glint*(.61+H+.51*clamp(drop.x/seed,-1.,1.))*edge(bead,.13);
    col+=vec3(1.,.99,.86)*beam(length(drop+vec2(.34,-.43)*seed),.012)*1.6;
    return col*(.53+.32*noise2(q*.94+.2*T)+.36*ref.y);
}
`,
        // 38. Circuit Run
        `// An eight-sided bus. Traces sit on the hull, chips and contacts on
// a second plane above them, so the two layers separate at grazing angles.
vec3 paint(vec2 p){
    p-=vec2(.19*sin(.47*T),.14*cos(.56*T));
    p=turn(.38*sin(.33*T)+.24*DRIVE+.17*length(p)*sin(.72*T))*p;
    float angle=atan(p.y,p.x+.00001);
    float sector=mod(floor(angle*4./PI+.5),8.);
    vec2 face=turn(-sector*PI*.25)*p;
    float z=1./max(.038,face.x);
    float x=face.y*z*1.2071;
    float motion=1.84*DRIVE+.72*T;
    float distanceFog=1.-smoothstep(3.5,17.,z);
    vec3 cyan=vec3(.016,.89,.72),brass=vec3(1.37,.375,.031);
    vec3 tint=mix(cyan,brass,step(.5,fract(sector*.5)));
    float rim=.5-abs(x);
    float aa=min(.079,pixel()*z*1.21);
    float rows=z*.76+motion;
    float lane=floor((x+.5)*4.);
    float seed=hash(vec2(sector,lane)+11.);
    vec2 track=vec2(fract((x+.5)*4.)-.5,rows+seed*4.);
    float signal=band(seed);
    float bend=abs(fract(track.y*.57)-.5);
    track.x+=(.76-1.52*step(.5,seed))*clamp((bend-.22)*3.,-.19,.19);
    float wire=abs(fract(track.x*3.5)-.5);
    float bus=beam(wire,.04+.44*aa)*edge(track.x,.46);
    float dash=fract(track.y*.69+seed*19.+SHIMMER*.49);
    float packet=beam(dash-.54,.039+.068*K)*(.9+1.3*signal);
    vec3 col=vec3(.004,.013,.026)+tint*.022;
    col+=tint*bus*(.32+.66*signal+packet);
    col+=vec3(.72,.97,1.)*packet*bus+.063*tint*packet;
    float rail=beam(rim-.033,.004+.31*aa)+.45*beam(rim-.06,.002+.16*aa);
    col+=tint*rail*(.74+.68*M);
    col+=vec3(.89,.99,.89)*beam(rim-.016,.005)*step(.68,fract(rows*7.))*(1.+H);
    vec2 grid=vec2((x+.5)*3.,z*(.69-.042*B-.019*K)+motion);
    vec2 id=floor(grid);
    float chip=hash(id+sector*7.);
    vec2 v=fract(grid)-.5;
    if(chip>.39){
        vec2 extent=vec2(.278,.29+.071*band(chip));
        float body=box(v,extent)-.024;
        float pins=beam(fract(v.y*12.)-.5,.18)*edge(abs(v.x)-.346,.117)*step(abs(v.y),.28);
        col*=.37+.63*smoothstep(-.002,.093,body);
        col+=vec3(.96,.64,.23)*pins*(.52+.44*S);
        float faceplate=box(v,extent*.76);
        vec3 panel=vec3(.019,.031,.052)+tint*.04;
        panel+=tint*beam(faceplate,.015+aa)*(.65+.65*STRIKE);
        panel+=vec3(.93,1.,1.)*beam(body,.009+.43*aa)*(.53+.4*H)*sat(.5-v.x+v.y);
        float core=box(v,extent*.48);
        panel+=tint*beam(core,.019)*(.7+signal)+brass*beam(length(v),.073+.043*K);
        panel+=tint*step(.73,fract(v.x*19.))*step(core,.0)*.37;
        col=mix(col,panel,1.-smoothstep(-.008,.008+aa,body));
    }
    float brace=fract(rows*.42)-.5;
    float post=abs(brace)-.027-.16*max(abs(x)-.28,0.);
    float diode=beam(fract(x*19.)-.5,.16);
    float embedded=step(abs(x),.452);
    vec3 frame=vec3(.021,.026,.037)+tint*(.18+.26*x);
    frame+=tint*diode*beam(brace,.011)*(.35+1.26*signal+S);
    col=mix(col,frame,embedded*(1.-smoothstep(-.001,.006+.17*aa,post)));
    col+=tint*beam(post,.003+.092*aa)*(.68+.38*S)*embedded;
    float gate=beam(fract(rows*.25)-.5,.007+.006*B);
    col+=tint*gate*(.38+.41*S);
    float r=length(p);
    return col*distanceFog+cyan*beam(r,.149)*.7+vec3(1.,.89,.52)*beam(r,.057+.026*K);
}
`,
        // 39. Incense
        `// Back-trace the plume through counter-rotating vortices. Each silk-thin
// sheet samples a different band, with the older notes drifting upwards.
vec3 paint(vec2 p){
    vec3 roses=vec3(1.18,.111,.32),mint=vec3(.03,.67,.81),gold=vec3(1.37,.51,.087);
    float rise=.47*T+.21*DRIVE;
    vec2 q=p-vec2(-.17+.13*sin(.42*T),-.844);
    float h=max(0.,q.y),width=min(1.,h);
    vec3 col=vec3(.009,.004,.021)+vec3(.087,.019,.058)*beam(p.x-.29,.73);
    vec2 ash=turn(.19)*q-vec2(.027,.18)*SHIMMER;
    col+=gold*(stars(ash,8.)*.66+stars(ash*1.33,15.)*.17);
    float ember=length(q);
    col+=gold*(.31*beam(ember,.23)+1.43*beam(ember,.032+.024*K));
    vec2 wick=turn(-.51)*q;
    if(wick.y<0.)col+=gold*beam(wick.x,.007)*exp(wick.y*18.);
    if(q.y<=.0)return col;
    float height=min(h,2.);
    q.x-=(.29*sin(.94*rise-2.2*h)+.15*cos(.62*T-4.*h)+.13)*height;
    vec2 flow=vec2(q.x,h-.54*rise);
    vec2 mist=vec2(noise2(flow*2.8-.12*T),noise2(flow.yx*2.3+.1*T))-.5;
    mist+=.21*sin(flow.yx*6.1+mist.yx*3.4);
    q+=mist*(.23+.24*M)*width;
    for(int j=0;j<3;j++){
        float f=float(j),drift=(rise*.29+f)/3.;
        float y=fract(drift)*3.-.35;
        vec2 at=vec2(.34*sin(4.8*y+f+.36*T),y);
        vec2 v=q-at;
        float swirl=(3.65+1.42*B+.62*K)*exp(-5.2*dot(v,v))*cos(.46+f*3.);
        q+=width*(turn(swirl)*v-v)*smoothstep(-.35,.35,y)*(1.-smoothstep(2.,2.65,y));
    }
    float noise=fbm(vec2(q.x*8.,q.y*4.-rise*1.8));
    float veil=smoothstep(.0,.19,h)*(1.-smoothstep(1.18,2.47,h));
    float volume=.55+.85*noise;
    for(int i=0;i<8;i++){
        float f=float(i)/7.;
        float note=past(.12+.76*f,sat(.49*h));
        float phase=4.31*q.y-1.27*rise+f*3.7+1.14*mist.x;
        float r=sqrt(h)*(.27+.18*note+.05*STRIKE);
        float line=q.x+r*sin(phase)+width*(.23*f-.114+.077*noise);
        float layer=.49+.48*cos(phase);
        float thread=sin(136.*line+9.1*noise+6.1*f);
        float fringe=beam(line,.008+.021*width)*(.46+.35*thread+.26*H);
        float body=beam(line,.032+.106*width)*(.27+.38*note);
        vec3 dye=mix(mint,roses,smoothstep(.17,.81,f));
        dye=mix(dye,vec3(.91,.69,1.),.27*layer);
        col+=dye*(body+fringe)*layer*volume*veil*.79;
        col+=gold*beam(line-.015,.004)*veil*pow(layer,5.)*(.34+.46*S);
    }
    float spiral=5.4*q.y-1.48*rise+.32*mist.x;
    float thread=q.x+sqrt(h)*(.46+.12*B)*sin(spiral);
    float spark=beam(sin(8.*q.y-3.7*SHIMMER),.122);
    float accent=.54+.43*cos(spiral);
    col+=gold*veil*accent*(beam(thread,.005)*.41+beam(thread,.042)*(.16+spark*(1.+H)));
    return col+gold*stars(q-vec2(0.,rise*.38),16.)*veil*beam(q.x,.32);
}
`,
        // 40. Cinder Wings
        `// Scalloped forewings and swallowtails share a radial vein network.
// Delay the spectrum along each vein so light travels from root to tip.
float wing(float a){
    float fore=.99*exp(-sq((a-.62)*1.94));
    float hind=.74*exp(-sq((a+.72)*1.83));
    float tail=.31*beam(a+1.02,.065);
    float edgeWave=.014*cos(a*29.)+.007*sin(a*52.);
    return .14+fore+hind+tail+edgeWave+.045*M*sin(a*7.+T);
}
vec3 paint(vec2 p){
    vec3 fire=vec3(1.37,.173,.023),gold=vec3(1.4,.67,.17),sky=vec3(.023,.47,1.23);
    vec2 air=p-vec2(.035,.078)*SHIMMER;
    float drift=.16*sin(.62*T);
    vec2 world=turn(drift)*(p-vec2(.13*sin(.69*T),.063*cos(1.6*T)));
    float cloud=fbm((world+vec2(.12,-.13)*T)*2.3);
    vec3 aura=mix(fire,sky,smoothstep(-.61,.66,world.y));
    vec3 col=vec3(.015,.004,.023)+aura*(.045+.28*cloud*cloud)*beam(length(world)-.67,.67);
    col+=gold*stars(air,8.)+sky*stars(air*1.27,17.)*.58;
    float flap=.82+.176*cos(PI*BEAT*.5)+.097*B+.106*K;
    vec2 q=vec2(abs(world.x)/flap,world.y);
    q.y-=.128*q.x*q.x*sin(T*1.83)+.023*q.x*cos(BEAT*PI);
    float a=atan(q.y,q.x+.00001);
    float r=length(q);
    float radius=wing(a);
    float d=r-radius;
    float u=r/radius;
    float vane=11.*a-1.31*u+.48*sin(a*8.+u*2.1)+.12*M;
    float streak=sin(43.*a+3.4*sin(6.*a+T)+u*5.);
    float pulse=past(.49+.29*a,sat(.86*u));
    float flash=beam(u-1.57*AGE,.115);
    col+=aura*beam(d,.091)*(.54+.43*streak+.38*S);
    col+=gold*beam(d-.07-.06*streak,.005)*.22*beam(d,.12);
    if(d<.005){
        float vein=abs(sin(vane));
        float branch=abs(sin(vane*2.+.93*sqrt(max(.0,u))));
        float membrane=sin(17.*u-2.*T+3.7*cos(a*6.));
        float scale=sin(u*142.+7.*branch+4.*membrane);
        float sheen=.5+.5*sin(6.*u-2.*DRIVE+2.1*a+1.18*vein);
        float cell=smoothstep(.053,.29,vein)*(.65+.35*smoothstep(.02,.28,branch));
        vec3 dye=mix(mix(fire,gold,.64*sheen),mix(sky,vec3(.039,1.02,.77),sheen),smoothstep(-.27,.24,a));
        float shine=.32+.21*membrane+.086*scale+.44*flash+.42*pulse;
        vec3 wingColor=dye*shine*(.16+.84*cell)*smoothstep(.08,.42,u);
        wingColor+=vec3(.7,.95,1.)*beam(vein-.14,.073)*(.33+.45*H)*beam(u-.62,.29);
        wingColor+=gold*beam(u-.87-.016*branch,.018)*(.53+.41*STRIKE);
        vec2 mark=q-vec2(.58,.455);
        if(q.y<0.)mark=q-vec2(.371,-.421);
        float eye=length(mark*vec2(1.,1.16));
        float sz=.112+.015*B+.012*STRIKE;
        wingColor*=.04+.96*smoothstep(sz,sz+.041,eye);
        float halo=.55+.45*cos(14.*atan(mark.y,mark.x+.00001)+1.26*SHIMMER);
        wingColor+=gold*(beam(eye-sz,.009)+halo*beam(eye-sz-.032,.009));
        wingColor+=sky*beam(eye-sz*.63,.014)*(.73+H);
        wingColor+=vec3(1.,.91,.64)*beam(length(mark+vec2(.023,-.024)),.017);
        wingColor+=gold*beam(length(vec2(vein*.11,u-.937)),.024)*(1.+S);
        col=mix(wingColor,col,smoothstep(-.004,.004,d));
    }
    col+=gold*beam(d,.006)*(.84+.59*S);
    float body=length(world*vec2(26.,3.73));
    col=mix(col,vec3(.034,.009,.017)+gold*.31*sq(cos(world.y*67.)),1.-smoothstep(.84,1.,body));
    col+=gold*(.83*beam(body-1.,.15)+beam(length(world-vec2(0.,.231)),.031));
    float tip=.496+.029*cos(T*1.54);
    float t=(world.y-.214)/(tip-.214);
    float feeler=abs(world.x)-.115*t*t-.014;
    col+=gold*beam(feeler,.005)*edge(t-.5,.59);
    col+=gold*beam(length(vec2(abs(world.x)-.129,world.y-tip)),.012)*(1.+H);
    return col+gold*stars(air-vec2(.041,.16)*SHIMMER,5.7)*(1.+H);
}
`,
        // 41. Monolith
        `// A processional of suspended basalt towers and their broken reflections.
vec3 paint(vec2 p){
    float water=max(0.,-.25-p.y), swell=0., ripples=0.;
    vec3 amber=vec3(1.,.32,.065), fire=vec3(1.4,.72,.21);
    float pulse=.65*B+.35*K;
    if(water>0.){
        vec2 lake=vec2(p.x*4.,.8/(water+.13)*14.);
        swell=noise2(lake+vec2(0.,DRIVE*1.3))-.5;
        float chop=noise2(lake*vec2(3.,2.6)-T*1.5)-.5;
        ripples=beam(length(vec2(p.x*.58,water))-.025-AGE*.94,.026+.042*water);
        p.x+=(swell+.43*chop)*(.054+(.38+.27*M)*water);
        p.y=-.25+water+(swell+.7*chop)*(.026+.25*water)+.053*ripples;
    }
    float y=p.y+.25;
    vec2 sky=p-vec2(.07*sin(.18*T),.182+.027*sin(.31*T));
    float rad=length(sky),a=atan(sky.y,sky.x+.00001);
    float cloud=fbm(vec2(p.x*.87-.061*T,p.y*3.8+.16*sin(2.4*p.x+T*.17)));
    float mist=fbm(vec2(p.x*1.61+.082*T,9.*p.y+2.9*cloud));
    float corona=rad-.475-.062*pulse-.025*M;
    float ray=noise2(vec2(cos(a)*19.,sin(a)*19.)*(1.+.07*rad)-DRIVE*.23);
    vec3 col=mix(vec3(.68,.072,.025),vec3(.028,.016,.102),smoothstep(.06,1.14,y+.36*cloud));
    col+=vec3(.41,.038,.1)*mist*cloud+amber*beam(corona,.2+.08*ray)*(.32+.4*ray);
    col+=vec3(1.4,.77,.28)*stars(p+vec2(.016*T,0.),18.)*smoothstep(.18,.79,y);
    col=mix(col,fire*vec3(2.,1.+.58*sky.y,.72+sky.y)*(.74+.29*ray),1.-smoothstep(0.,pixel(),corona));
    col+=fire*(.83*beam(corona,.009)+.45*beam(corona-.047-.029*STRIKE,.0028));
    col*=.42+smoothstep(.17,.74,mist)*.74;
    for(int k=0;k<2;k++){
        float j=float(k);
        float rock=fbm(vec2(p.x*2.75+41.*j+.03*T*(1.+j),j*7.));
        float hill=.014+.17*abs(p.x)+.42*(rock-.54)-.098*j;
        col=mix(col,mix(vec3(.083,.012,.068),vec3(.01,.006,.024),j)+amber*.081*rock,
            1.-smoothstep(hill,hill+pixel(),y));
        col+=amber*.29*beam(y-hill,.003);
    }
    float drift=.09*sin(.38*T);
    float gap=.195+.032*pulse;
    float j=clamp(floor((p.x-drift)/gap+.5),-3.,3.);
    float f=abs(j)/3., amp=past(.055+f*.54,.21*f);
    float lift=.143+.029*sin(T+j*.83)+.126*pulse*(1.-f*.63)+.068*amp;
    float ht=.755-.43*f+.144*amp+.069*M;
    float w=.086-.011*f, x=(p.x-drift-gap*j)/w;
    float ridge=.51*sin(.52*T-.48*j);
    float face=(x-ridge)/(1.-ridge*sign(x-ridge));
    float h=(y-lift+.052*abs(face))/ht;
    float d=max((abs(x)-1.)*w,max(-h,h-1.)*ht);
    float back=(x+ridge)/(1.+ridge*sign(x+ridge));
    float underside=max((abs(x)-1.)*w,lift-.104+.052*abs(back)-y);
    float jet=beam(face,.18)*beam(y-lift+.08,.13);
    col+=fire*jet*(.37+.54*amp+.34*STRIKE);
    col=mix(vec3(.094,.015,.034)+amber*(.27+.26*amp)*beam(back,.19),col,
            smoothstep(-.002,.002,max(underside,y-lift+.052*abs(face))));
    col+=fire*.55*beam(underside,.0029)*step(y,lift-.052*abs(face));
    float foil=step(ridge,x);
    vec3 slab=mix(vec3(.009,.003,.018),vec3(.071,.014,.031),mix(foil,1.-foil,smoothstep(-.5,.5,j)));
    slab+=amber*(.036*abs(face)+.21*beam(face,.031));
    float rune=abs(abs(face)-.64);
    slab+=fire*beam(rune,.029)*(.13+amp)*smoothstep(.27,.66,fract(h*14.+.24*j));
    slab+=fire*(beam(h-.91,.004)+beam(h-.935,.002)+.56*beam(h-.07,.005))*(.31+H+S);
    slab+=amber*(.23+.51*M)*beam(h-fract(.28*DRIVE-.072*abs(j)),.014);
    col=mix(slab,col,smoothstep(-.002,.002,d));
    col+=fire*(.82*beam(d,.0026)+.12*beam(d,.012))*(.42+H+.48*S);
    col+=amber*beam(y,.029)*(.85+.12*cloud);
    if(water>0.){
        col*=vec3(.7,.53,.61)*(.64+swell+.3*H);
        col+=fire*(.31+H)*ripples*(.48+swell)+vec3(.031,.014,.061);
    } else {
        col+=vec3(1.,.5,.12)*stars(p-vec2(.031*T,.08*SHIMMER),8.)*(.5+S);
    }
    return col;
}
`,
        // 42. Pop Art
        `// Misregistered ink, torn lightning, and a paper loudspeaker.
float printDot(vec2 uv,float s){
    float d=length(fract(uv)-.5);
    float aa=clamp(length(fwidth(uv))*.36,.008,.18);
    return 1.-smoothstep(s-aa,s+aa,d);
}
vec3 paint(vec2 p){
    vec3 k=vec3(.008,.002,.026),red=vec3(1.14,.012,.049), gold=vec3(1.57,.71,.008);
    vec3 cyan=vec3(.008,.72,1.32), paper=vec3(2.5,2.17,1.41);
    float pulse=.55*B+.45*K;
    p=turn(-.22+.115*sin(T*.52))*p;
    p.x+=.12*sin(.76*T);
    float a=atan(p.y,p.x+.00001);
    float r=length(p);
    float flare=a+.029*sin(r*5.-DRIVE)+.037*sin(5.*a+.7*T);
    float streak=sin(21.*flare-.35*T)+.49*sin(36.*flare+.25*T);
    vec3 col=mix(red,gold,smoothstep(-.018,.016,p.y+.22*sin(p.x*3.+T*.58)));
    col=mix(col,k,.54*step(.57,streak));
    col*=1.-.77*printDot(turn(.58)*(p*15.4-vec2(T*.31,T*.83)),.24+.11*streak+.08*M);
    col=mix(col,paper,.7*step(.958,cos(35.*flare-T))*smoothstep(.46,1.9,r));
    vec2 v=vec2(abs(p.x),p.y*sign(p.x));
    float z=v.x+.07*sin(.71*T);
    float zig=abs(fract(z*2.85)-.5)*2.;
    float bolt=abs(v.y+.14*z-.24*zig-.032)-.39/(1.+.9*z);
    bolt=max(bolt,.61-z);
    col=mix(col,k,1.-smoothstep(.027,.035,bolt));
    col=mix(col,gold+(paper-gold)*step(.061,v.y+.14*z-.24*zig)*.51,1.-smoothstep(-.01,0.,bolt));
    float theta=a*13.+T*.79+.43*sin(5.*a-.66*T)+.27*STRIKE;
    float jag=abs(fract(theta/TAU)-.5)*2.;
    float burst=.59+.092*pulse+.041*STRIKE+(.31+.13*M+.13*sin(8.*a-.6*T))*jag;
    float cut=r-burst;
    col=mix(col,k,1.-smoothstep(.065,.076,cut));
    vec3 screen=mix(cyan,k,.56*printDot(p*21.,.18+.15*sin(5.*a+T)));
    col=mix(col,screen,1.-smoothstep(-.009,0.,cut));
    col=mix(col,paper,1.-smoothstep(.007,.021,abs(cut+.058)));
    vec2 speaker=p*vec2(1.07,1.)/(1.+.146*pulse+.076*M);
    float rr=length(speaker),dd=length(speaker+vec2(.075,.102));
    float wave=rr-.536-.28*fract(.59*DRIVE);
    col=mix(col,k,edge(wave,.017)*step(.53,sin(a*3.+1.))*smoothstep(.28,.51,rr));
    col=mix(col,k,1.-smoothstep(.53,.54,dd));
    col=mix(col,red,step(dd,.501));
    col=mix(col,k,1.-smoothstep(.537,.543,rr));
    vec3 rim=mix(gold,paper,step(.4,sin(2.*a+.2*T)));
    rim=mix(rim,k,step(.42,cos(a*12.+.72*T))*edge(rr-.471,.034));
    col=mix(col,rim,1.-smoothstep(.501,.508,rr));
    col=mix(col,k,1.-smoothstep(.435,.441,rr));
    float stud=length(vec2((rr-.469)*35.,sin(6.*a+.36*T)*2.8));
    col=mix(col,paper,1.-smoothstep(.32,.41,stud));
    float lit=cos(a-.78+.22*sin(T));
    vec3 cone=mix(vec3(.034,.013,.109),cyan,.66*sat(lit*.65+.53));
    cone*=1.-.54*printDot(speaker*22.,.25-.13*lit);
    cone+=cyan*edge(rr-.378,.018)*sat(lit+.27);
    cone+=paper*.32*edge(rr-.33,.007)*sat(-lit);
    col=mix(col,cone,1.-smoothstep(.387,.395,rr));
    vec2 hub=speaker-(.012+.077*pulse)*vec2(.73,1.);
    float vibration=abs(rr-.227-.033*cos(8.*a+T)-.041*M);
    col=mix(col,cyan,edge(vibration,.013)*(.54+.38*H));
    float d=length(hub)-.18-.037*pulse;
    col=mix(col,k,1.-smoothstep(.035,.044,d));
    col=mix(col,mix(red,gold,step(.0,hub.y+.61*hub.x+.047)),1.-smoothstep(-.004,.003,d));
    col=mix(col,paper,edge(d+.035,.015)*step(.092,hub.y+.55*hub.x));
    for(int i=0;i<4;i++){
        float n=float(i),b=1.571*n+.64+.19*sin(.88*T+n);
        vec2 q=turn(T*.45+n)*(p-vec2(cos(b),sin(b))*(.82+.14*mod(n,2.)+.12*pulse));
        float shape=pow(sqrt(abs(q.x))+sqrt(abs(q.y)),2.)-(.086+.065*H+.057*S);
        col=mix(col,k,1.-smoothstep(.042,.053,shape));
        col=mix(col,paper,1.-smoothstep(.0,.016,shape));
    }
    return col;
}
`,
        // 43. Crystal Vault
        `// Interlocking flights of polished beryl around a moving vanishing point.
vec3 paint(vec2 p){
    p+=.126*vec2(sin(.36*T),cos(.47*T));
    float pulse=.62*B+.38*K;
    float r=max(length(p),.001),a=atan(p.y,p.x+.00001);
    float travel=.17*DRIVE+.124*pulse;
    float warp=.078*sin(4.*a-.57*T)*smoothstep(0.,1.,r);
    float z=log(r)+warp-travel;
    vec3 mint=vec3(.034,1.12,.83),rose=vec3(1.24,.083,.36),ice=vec3(.62,1.04,1.29);
    vec3 col=vec3(.005,.013,.039)+mint*.17*beam(r,.27);
    col+=ice*.35*stars(turn(.12*T)*p,27.);
    float ring=floor(z/.58);
    for(int i=-1;i<=1;i++){
        float j=ring+float(i),odd=mod(j,2.);
        float u=exp(z-.58*j-.29);
        vec3 behind=col;
        float rays=8.+4.*odd;
        float rot=.15*T+j*2.39+(.135+.092*M)*sin(j*1.24+.41*T)+.027*STRIKE*(odd*2.-1.);
        float th=(a+rot)*rays/TAU;
        float slot=floor(th+.5);
        float h=hash(vec2(mod(slot,rays),j));
        float amp=past(.16+.61*h,odd*.21);
        float angle=TAU*(fract(th+.5)-.5)/rays;
        vec2 q=vec2(cos(angle),sin(angle))*u;
        float x=(q.x-1.)/(.44+.082*amp);
        float y=q.y*rays/(max(.1,u)*(.99+.125*amp+.103*M)*2.16),v=abs(y);
        float flank=abs(x+.15)+.66*v-.86;
        float d=max(flank,v-.93);
        float aa=clamp(pixel()*3./r,.004,.14);
        vec3 tint=mix(vec3(.089,.052,.75),mint,sat(.62+.47*cos(h*6.+j*.46+.28*T)));
        tint=mix(tint,rose,smoothstep(.43,.89,sin(.55*j+.33*T+2.6*h)));
        if(d<.15){
            float cut=x+.12-.53*v;
            float side=x+.24+.73*v;
            float facet=step(.0,cut)+2.*step(.0,side)+4.*step(0.,y);
            float depth=sat(1.1-.83*abs(x)-v*.75);
            // Refracted strips change direction at each internal cut.
            vec3 normal=normalize(vec3(.41*sign(cut)+.46*sign(side),sign(y)*(.35+.42*step(.0,cut)),.98));
            vec3 reflection=reflect(normalize(vec3(.23*x,.24*y,-1.)),normal);
            vec2 glass=turn(.23*T+.83*h+j)*reflection.xy;
            float prism=1.27*cut+.42*side+glass.x+1.31*y+.38*h+.18*T;
            float bounce=abs(fract(prism)-.5);
            float gloss=beam(bounce-.31,.073);
            float spark=beam(sin(prism*1.3+.5*facet+SHIMMER*.43),.077);
            float vein=min(abs(side),min(abs(cut),abs(y)));
            float light=sat(.44+.41*glass.y+.21*y);
            vec3 gem=tint*(.048+.26*depth+.57*light)*(.48+.89*gloss+.41*amp);
            gem+=mix(ice,tint,.61)*(.16*gloss+1.16*spark*(.18+H));
            gem+=ice*beam(glass.x+.13+.18*depth,.106)*.87*light;
            gem+=mix(rose,mint,h)*beam(bounce-.44,.023)*.28;
            gem+=ice*(.35*beam(vein,.013)+.37*beam(d+.098,.015));
            gem*=.63+.37*smoothstep(-.16,.21,d+.41-.54*v);
            col=mix(col,gem,1.-smoothstep(-aa,aa,d));
        }
        float tip=length(vec2(x+1.01,y));
        col+=ice*beam(d,.014)*(.33+.54*H)+tint*beam(d,.072)*.21;
        float glint=.5+.5*cos(.81*SHIMMER+37.*h);
        float star=beam(x+1.01,.014)*beam(y,.29)+beam(y,.017)*beam(x+1.01,.26);
        col+=ice*(.52+1.5*S)*(beam(tip,.076)+star*sq(glint))*(.41+h);
        float seam=beam(.5-abs(fract(th+.5)-.5),.006);
        float flare=beam(u-.83,.19);
        col+=mix(tint,vec3(1.23,.63,.31),.57)*seam*flare*(.44+amp+.45*H);
        col=mix(behind,col,smoothstep(.42,.49,u)*(1.-smoothstep(1.49,2.31,u)));
    }
    col*=smoothstep(.008,.136,r)*(.65+.39*smoothstep(.06,.71,r));
    float shaft=beam(sin(4.*a+.45*T),.041+.033*H);
    return col+ice*(beam(r,.059+.033*pulse)*(1.6+M)+shaft*beam(r,.29)*(.34+.57*S));
}
`,
        // 44. Ion Storm
        `// The discharge follows a moving channel. Each fork inherits its root.
float channel(float y,float wind){
    float s=y+.56;
    return s*(wind+.22*sin(3.2*y+.48*T))+.35*(noise2(vec2(y*4.,T*.61))-.5)*smoothstep(0.,.31,s);
}
float crack(float y,float seed){
    vec2 q=vec2(y,seed+.86*SHIMMER);
    return dot(vec3(.154,.063,.017),vec3(noise2(q*vec2(14.,1.)),noise2(q*vec2(51.,1.6)),noise2(q*vec2(114.,2.1)))-.5);
}
vec3 paint(vec2 p){
    p.x+=.152*sin(T*.47);
    float wind=.31*sin(DRIVE*.42);
    float root=channel(p.y,wind)+crack(p.y,1.);
    float pulse=.44*B+.56*K;
    float impact=length((p-vec2(.0,-.56))*vec2(.72,1.));
    vec2 field=vec2(p.x*1.48-T*.18,2.45*p.y+.31*sin(3.*p.x-.74*T));
    float flow=fbm(field);
    float cloud=fbm(field*1.49+vec2(flow,flow*1.75+.12*T));
    float bank=fbm(field*.81-vec2(1.7*cloud,T*.091));
    float front=smoothstep(.13,.87,bank+.31*cloud-.24*p.y);
    vec3 violet=vec3(.46,.086,1.2),blue=vec3(.075,.47,1.28),ice=vec3(.72,1.1,1.38);
    vec3 col=mix(vec3(.012,.011,.051),vec3(.27,.052,.37),sq(front)*.85);
    col+=mix(violet,blue,cloud)*sq(cloud)*(.13+.69*flow);
    col*=.38+.99*beam(front-.58,.19)+.23*H;
    float d=p.x-root;
    float scatter=crack(p.y,3.4);
    float branches=crack(p.y,6.1);
    float plasma=.35+.54*pulse+.35*M+.34*STRIKE;
    col+=blue*beam(d,.39+.38*pulse)*plasma*sq(1.36-cloud);
    for(int i=0;i<6;i++){
        float j=float(i);
        float side=2.*mod(j,2.)-1.;
        float origin=.86-.167*j+.083*sin(.62*T+j);
        float h=origin-p.y;
        float amp=past(.15+.143*j,j*.086);
        float span=.49+.42*amp+.23*sin(3.*j+T*.8)+.29*M;
        float anchor=channel(origin,wind)+crack(origin,1.);
        float reach=.49+.34*mod(3.*j,5.)+.37*STRIKE+.19*sin(T*.42+j);
        float fault=side>0.?scatter:branches;
        float fork=anchor+side*h*reach+smoothstep(.0,.12,h)*(fault+.32*(noise2(vec2(6.1*p.y,T*.51+j))-.5));
        float dx=p.x-fork;
        float f=step(0.,h)*(1.-smoothstep(.21*span,span,h));
        float power=f*(.48+amp+.51*S+.37*STRIKE);
        float stream=beam(h-fract(.77*SHIMMER+j*.193),.09);
        float width=clamp(.46*fwidth(dx),.003,.017);
        col+=(ice*beam(dx,width+.0019*amp)+mix(violet,blue,amp)*.51*beam(dx,.04))*power*(.63+.59*stream);
        float tip=dx+side*(h-.26)*1.21+.78*(scatter-.5*branches)*smoothstep(.26,.43,h);
        col+=mix(blue,ice,.39)*power*step(.26,h)*beam(tip,width+.002*S);
    }
    float width=clamp(.58*fwidth(d),.005,.017);
    col+=ice*plasma*1.78*beam(d,width+.005*pulse)+blue*plasma*beam(d,.049)*.84;
    col+=vec3(.84,.24,.73)*beam(impact-.08-AGE*.82,.042)*cloud*.53;
    col+=ice*beam(impact,.136+.057*pulse)*(1.21+M);
    for(int i=0;i<3;i++){
        float j=float(i);
        float x=p.x+.016*T*(1.+j);
        float peak=fbm(vec2(x*3.1,j*41.))-.54;
        float line=-.56+.26*min(abs(p.x),1.7)-.137*j+peak*.43;
        if(i==2)line+=.09*noise2(vec2(x*125.,0.));
        float rim=beam(p.y-line,.006);
        vec3 slope=mix(vec3(.038,.031,.104),vec3(.004,.007,.026),j*.5);
        slope+=blue*(.083-.033*j)*beam(p.y-line+.16,.089)*(.53+cloud+pulse*.71);
        col=mix(col,slope,1.-smoothstep(line,line+pixel(),p.y));
        col+=ice*rim*(.14+.41*pulse)*(.95-.41*j);
    }
    return col+vec3(.31,.65,1.)*stars(turn(-.18)*p+vec2(0.,.38*SHIMMER),9.)*(.27+H+.96*S);
}
`,
        // 45. Gas Giant
        `// An oblique ring plane casts its shadow across turbulent cloud belts.
vec3 paint(vec2 p){
    float pulse=.63*B+.37*K;
    vec2 q=turn(-.31+.09*sin(.26*T))*(p+.092*vec2(cos(.36*T),sin(.24*T)));
    float rad=.609+.04*pulse;
    float tilt=.29+.12*sin(.29*T)+.048*M;
    vec3 axis=vec3(0.,sqrt(1.-tilt*tilt),tilt);
    vec3 sun=normalize(vec3(-.9,.59,.16+.32*sin(.19*T)));
    vec3 amber=vec3(1.14,.53,.19),sky=vec3(.13,.53,1.16),pearl=vec3(1.27,1.09,.79);
    float r=length(q);
    vec2 cosmos=turn(.74)*(p-vec2(.013*T,.023*T));
    float haze=fbm(cosmos*vec2(1.8,4.4)+.34*fbm(cosmos*2.7));
    vec3 col=space(cosmos*.91)+mix(sky,amber,haze)*pow(haze,3.)*.48*beam(cosmos.y+.23,.72);
    col+=sky*beam(r-rad,.106)*(.28+.22*H)*sat(.83-q.x);
    col+=pearl*beam(r-rad,.018)*.42*sat(.3-q.x);
    if(r<rad){
        vec3 n=vec3(q/rad,sqrt(max(.0,1.-sq(r/rad))));
        float lat=dot(n,axis);
        // Compress longitude at the poles so the storm texture closes cleanly.
        float lng=atan(n.x,max(.0,n.z*axis.y-n.y*axis.z)+.00001);
        lng=mix(lng,n.x*2.4,smoothstep(.64,.93,abs(lat)));
        vec2 map=vec2(lng,lat);
        vec2 storm=vec2(lng+.29-.45*sin(.31*DRIVE),lat-.143)*vec2(2.5,6.2);
        float eye=length(storm);
        float swirl=beam(eye,.87);
        vec2 vortex=turn(-swirl*(4.3+1.1*M+.47*sin(T)))*storm;
        map+=(vortex-storm)/vec2(2.5,6.2);
        float wind=.23*DRIVE+1.29*sin(map.y*7.1+T*.39);
        vec2 belt=vec2(map.x*2.+wind,map.y*13.);
        float folds=fbm(belt*.78);
        float detail=fbm(belt*2.9+vec2(1.7*folds,3.6*folds+.04*T));
        float banding=map.y*24.+3.2*folds+1.7*detail;
        float jet=.54+.29*sin(banding)+.17*cos(banding*2.1+3.*detail);
        vec3 gas=mix(vec3(.027,.069,.195),vec3(.279,.58,.73),smoothstep(.0,.67,jet));
        gas=mix(gas,pearl,smoothstep(.59,.92,jet));
        gas=mix(gas,amber*(.43+detail),beam(lat-.143,.094)*.48+swirl*.37);
        gas+=amber*(.33+.48*M)*beam(eye-.61-.13*pulse,.14)+pearl*.27*beam(eye-.22,.09);
        gas*=.48+.71*detail+.22*folds;
        float sunlit=dot(n,sun);
        float t=-dot(n,axis)/dot(sun,axis);
        float shade=rad*length(n+t*sun);
        float shadow=step(0.,t)*smoothstep(.78,.88,shade)*(1.-smoothstep(1.25,1.38,shade));
        float light=smoothstep(-.15,.81,sunlit)*(1.-.74*shadow);
        float limb=pow(max(0.,1.-n.z),3.);
        col=gas*(.045+1.19*light)+sky*limb*(.32+sat(sunlit));
        col+=pearl*limb*sat(sunlit*1.3);
        float aurora=beam(abs(lat)-.76-.09*B-.034*folds,.032);
        col+=vec3(.06,1.,.85)*aurora*(.26+.47*M+H)*sq(detail)*(1.-light);
    }
    vec3 pos=vec3(q,-q.y*axis.y/tilt);
    float rho=length(pos);
    float grain=1.-smoothstep(.011,.038,fwidth(rho));
    if((q.y<0.||r>=rad)&&rho>.72&&rho<1.64){
        float line=rho-.023*pulse;
        float phi=atan(pos.z,pos.x+.00001);
        float shine=noise2(vec2(line*152.,0.));
        float dust=noise2(vec2(191.*line,phi*18.-SHIMMER*3.));
        float groove=.565+grain*(.41*(shine-.5)+.19*cos(line*167.));
        float belt=beam(line-.91,.114)+.83*beam(line-1.19,.104)+.55*beam(line-1.389,.05);
        belt*=smoothstep(.74,.81,line)*(1.-smoothstep(1.42,1.58,line));
        belt*=1.-.97*beam(line-1.057,.025)-.62*beam(line-1.31,.017);
        float projected=dot(pos,sun);
        float eclipse=smoothstep(rad-.051,rad+.034,length(pos-sun*min(0.,projected)));
        vec3 rock=mix(amber,pearl,.5+(shine-.5)*grain)*(.37+.73*eclipse);
        col=mix(col,rock*groove,sat(belt*(.87+.27*M)));
        float current=beam(line-.799-.59*fract(.31*DRIVE),.023);
        float arc=beam(sin(4.*phi-SHIMMER*.87+line*6.),.083);
        col+=sky*belt*(.1+.74*current+.28*STRIKE)+pearl*arc*belt*(.18+.51*H+.65*S);
        col+=pearl*(beam(line-.826,.006)+beam(line-1.091,.006)+.59*beam(line-1.42,.006))*(.64+H)*eclipse;
        col+=pearl*pow(max(0.,dust),7.)*grain*belt*(1.32+3.4*S);
    }
    float phase=.23*DRIVE;
    vec2 moon=q-vec2(1.17*cos(phase),.75*sin(phase));
    float size=.093+.019*sin(phase);
    if(length(moon)<size){
        vec3 n=vec3(moon/size,sqrt(max(0.,1.-sq(length(moon)/size))));
        col=pearl*(.04+.89*sat(dot(n,sun)))*(.38+.82*fbm(n.xy*4.+.17*DRIVE))+sky*.32*beam(n.z,.26);
    }
    return col+sky*.21*beam(length(moon)-size,.014);
}
`,
        // 46. Infinity Loom
        `// The two poles of a conformal map are the entrances to the loom.
// An even number of shuttles closes the weave at the angular seam.
vec3 silk(vec2 uv,float layer,float w,float light,float aa){
    float id=mod(floor(uv.x),12.);
    float f=(fract(uv.x)-.5)/w;
    float y=uv.y;
    float freq=hash(vec2(id,layer));
    float response=past(.13+.73*freq,.42*layer);
    float bend=cos(PI*(y-.5+floor(uv.x)+layer));
    float crossLight=cos(PI*(y+.18*f+floor(uv.x)+layer));
    float curve=sqrt(max(0.,1.-f*f));
    float crown=curve*.64+.27+.31*bend;
    float flute=cos(f*17.+.74*sin(PI*y));
    float strands=cos(f*52.+1.18*cos(PI*y)+.63*flute);
    float cloth=.69+(.22*flute+.09*strands)*(1.-smoothstep(.066,.29,aa));
    float dye=.5+.5*cos(id*PI/3.+.46*T+layer*2.8);
    vec3 copper=vec3(1.11,.19,.051),rose=vec3(.66,.021,.19);
    vec3 blue=vec3(.024,.083,.31),green=vec3(.016,.83,.72);
    vec3 fiber=mix(mix(copper,rose,dye),mix(green,blue,dye),layer);
    float flash=beam(f-.4*crossLight-.29*light,.14);
    float knot=beam(abs(f)-.783,.047+.014*H);
    float note=beam(fract(y/6.-.28*SHIMMER+freq)-.5,.045);
    vec3 gold=vec3(1.21,.76,.32);
    vec3 col=fiber*cloth*sq(crown)*(.74+.37*response);
    col+=mix(gold,vec3(.59,.94,1.32),layer)*sq(crown)*(.43*flash+.26*beam(f+.48,.22));
    col+=gold*knot*(.47+.59*response+.37*S)*(.64+.36*flute);
    col+=fiber*note*(.63+H+S)*cloth;
    return col*(.73+.32*light+.17*crossLight);
}
vec3 paint(vec2 p){
    float pulse=.57*B+.43*K;
    p=turn(.19*sin(.26*T)+.13)*p;
    float span=.67+.064*pulse+.075*sin(.59*DRIVE);
    p.y+=.076*sin(2.4*p.x+T*.54);
    vec2 l=p-vec2(span,0.),r=p+vec2(span,0.);
    float x=log(max(.001,length(l))/max(.001,length(r)));
    float a=atan(l.y*r.x-l.x*r.y,dot(l,r)+.00001);
    float flow=x+.17*sin(3.*a+T*.68)+.11*cos(3.*x-.71*DRIVE);
    float swirl=a+.27*sin(1.7*x+T*.53)+.044*STRIKE*cos(2.*a);
    float twist=.23*sin(3.*a+2.*x-.34*T);
    float stretch=2.68+.31*M;
    vec2 g=vec2(flow*stretch+twist+.68*DRIVE,flow*stretch-twist-.55*DRIVE)+vec2(swirl,-swirl)*12./TAU;
    vec2 d=abs(fract(g)-.5);
    float aa=clamp(pixel()*3.35*(1./max(length(l),.02)+1./max(length(r),.02)),.008,.36);
    float w=.304+.056*pulse+.038*H;
    vec2 opacity=1.-smoothstep(vec2(w-aa*.5),vec2(w+aa*.5),d);
    float top=mod(floor(g.x)+floor(g.y),2.);
    float light=sin(2.*a+1.52*x-.62*T);
    vec3 warp=silk(g,0.,w,light,aa),weft=silk(g.yx,1.,w,-light,aa);
    vec3 base=vec3(.005,.009,.026)+space(turn(.08*T)*p)*.38;
    vec3 col=mix(base,mix(weft,warp,top)*(.26+.58*smoothstep(w,.5,mix(d.x,d.y,top))),mix(opacity.y,opacity.x,top));
    col=mix(col,mix(warp,weft,top),mix(opacity.x,opacity.y,top));
    float depth=abs(x);
    vec3 glow=mix(vec3(1.,.35,.061),vec3(.026,.65,.91),step(.0,x));
    float wave=beam(depth-.31-AGE*4.8,.24)*smoothstep(.0,.31,depth);
    col*=1.-smoothstep(1.59,4.31,depth);
    col+=glow*(.16*wave+.72*beam(depth-3.92,.53))*(.41+.73*pulse);
    return col;
}
`,
        // 47. Disco Ball
        `// Mirror tiles reflect coloured moving strip lights around the dance floor.
vec3 discoSpark(vec2 p,float size){
    float d=length(p);
    return vec3(1.17,1.28,1.34)*((beam(p.x,.0035)+beam(p.y,.0035))*beam(d,size)+beam(d,size*.17));
}
vec3 paint(vec2 p){
    float pulse=.59*B+.41*K;
    vec2 center=vec2(.105*sin(T*.49),.137+.042*cos(.67*T)+.061*pulse);
    vec2 q=p-center;
    float r=length(q),rad=.579+.039*pulse;
    float a=atan(q.y,q.x+.00001);
    float fog=fbm(vec2(p.x*.96+.12*T,2.3*p.y-.09*T));
    vec3 pink=vec3(1.22,.031,.31),cyan=vec3(.032,.62,1.14),gold=vec3(1.36,.71,.17);
    vec3 col=vec3(.013,.005,.039)+mix(pink,cyan,sat(.5+.41*p.x))*sq(fog)*.21;
    for(int i=0;i<3;i++){
        float j=float(i),u=a+(.21-.16*j)*DRIVE+j*1.41;
        float light=cos(u*(13.+j*6.)+.43*sin(u*4.+T));
        float cone=beam(1.-light,.037+.064*M);
        float shutter=pow(sat(.61+.42*cos(4.*u+.62*T+j)),3.);
        float ray=cone*shutter*(.26+.54*B+.71*band(.24+j*.27));
        col+=(i==0?cyan:i==1?pink:gold)*ray*(.47+.53*fog)*beam(r-rad,.86);
    }
    // Broad ceiling spots cut through haze behind the narrower reflected rays.
    float slope=.45+.46*sin(.61*DRIVE)+.21*pulse;
    float y=1.19-p.y;
    float wash=beam(abs(p.x)-1.04+y*slope,.12+.11*max(.0,y));
    col+=mix(pink,cyan,.5+.49*sin(p.x*2.1))*wash*(.17+.41*H)*fog;
    vec2 grid=turn(.23*sin(.35*T))*p*5.+vec2(.81*T,.23*T);
    float seed=hash(floor(grid));
    float spot=length(fract(grid)-.5);
    float bokeh=beam(spot,.17+.12*seed)*(1.-smoothstep(.18,.48,spot));
    float chase=pow(sat(.53+.47*cos(seed*9.+.83*SHIMMER+p.x*2.47)),6.);
    col+=mix(pink,cyan,seed)*bokeh*chase*sat(r-.58)*(.53+.71*S+.53*M);
    col+=vec3(.91,.61,.89)*stars(turn(.09*T)*p,12.)*(.56+.47*H);
    if(p.y<-.53){
        float v=-p.y-.53;
        float depth=1./(.22+v);
        vec2 tile=vec2(p.x*depth*2.8,depth*2.2+.59*DRIVE);
        vec2 d=abs(fract(tile)-.5);
        vec2 id=floor(tile);
        float n=hash(id);
        float value=.09+band(n)*(.39+.9*sin(n*19.+T*1.62));
        vec3 tint=mix(cyan,pink,sat(.5+.29*id.x-.36*sin(T+id.y)));
        tint=mix(tint,gold,smoothstep(.74,.98,n));
        vec3 floorLight=tint*(.047+sat(value)*(.37+.86*pulse));
        floorLight+=mix(cyan,pink,.52)*beam(p.x-center.x+.055*sin(p.y*121.),.43)*(.16+.19*M);
        float reflection=beam(p.x-center.x,.41+.2*v)*beam(v-.26,.22);
        floorLight+=mix(tint,vec3(1.),n*.44)*reflection*(.09+.28*d.y+.17*H);
        floorLight*=1.-.9*smoothstep(.415,.494,max(d.x,d.y));
        floorLight+=tint*beam(max(d.x,d.y)-.47,.009)*(.31+H);
        col=mix(col*.51,floorLight,smoothstep(0.,.16,v));
        col+=pink*beam(v,.015)*.28;
    }
    col+=vec3(.16,.24,.47)*beam(q.x,.003)*step(0.,q.y);
    col+=mix(cyan,pink,sat(.52+.61*q.x))*beam(r-rad,.081)*(.39+K*.31);
    float spin=.34*DRIVE;
    float tilt=.28+.17*sin(T*.31);
    if(r<rad){
        vec3 n=vec3(q/rad,sqrt(max(0.,1.-sq(r/rad))));
        n.yz=turn(tilt)*n.yz;
        float row=asin(clamp(n.y,-1.,1.))*20./PI;
        float lat=(floor(row)+.5)*PI/20.;
        float count=max(4.,floor(cos(lat)*40.+.5));
        float u=(atan(n.x,n.z+.00001)+spin)*count/TAU;
        vec2 id=vec2(mod(floor(u),count),floor(row));
        float chip=hash(id);
        float lon=(floor(u)+.5)*TAU/count-spin;
        vec2 facet=fract(vec2(u,row))-.5;
        vec3 normal=vec3(sin(lon)*cos(lat),sin(lat),cos(lon)*cos(lat));
        normal.yz=turn(-tilt)*normal.yz;
        vec3 ray=reflect(vec3(0.,0.,-1.),normal);
        float pan=ray.x+.47*ray.z+.28*sin(.63*T);
        float rise=ray.y-.37*ray.x+.39*cos(T*.53);
        float amp=past(chip,.34*(normal.y+1.));
        float flare=beam(rise+.41,.19)*beam(pan+.69,.29);
        vec3 mirror=mix(vec3(.017,.027,.078),cyan*.17,.5+.5*ray.y);
        mirror+=pink*beam(rise-.47,.149)+cyan*beam(pan-.43,.17)+gold*.83*beam(rise+pan*.64+.26,.122);
        mirror+=vec3(1.17,1.42,1.51)*(flare*2.2+beam(ray.y-.24-.15*M,.041)*.91);
        mirror*=.13+.61*chip+.76*amp+.32*STRIKE;
        float shine=beam(ray.x-.58*sin(.83*T),.081)*beam(ray.y-.46,.13);
        mirror+=vec3(1.4,1.19,.97)*shine*(1.3+.81*amp);
        float seam=max(abs(facet.x),abs(facet.y));
        mirror*=.073+.927*(1.-smoothstep(.39,.484,seam));
        mirror+=vec3(.65,.77,.93)*beam(seam-.421,.032)*(.11+sat(facet.y-facet.x)*.52);
        float glint=pow(sat(.49+.51*cos(chip*19.+2.*SHIMMER)),17.);
        mirror+=vec3(.94,1.,1.2)*glint*beam(length(facet+.28),.13)*(.74+2.*H+1.63*S);
        col=mirror*(.53+.47*sat(normal.z*1.41));
    }
    col+=vec3(.49,.69,1.)*beam(r-rad,.007)*(.67+.32*H);
    for(int i=0;i<3;i++){
        float j=float(i), angle=2.12*j+1.97+.38*sin(T*.82+j);
        vec2 pos=vec2(cos(angle),sin(angle))*(.43+.092*cos(.7*T+j));
        float bright=.76+.39*cos(1.7*T+j)+.89*S;
        col+=discoSpark(q-pos,.091+.045*H+.039*S)*bright;
        col+=vec3(.76,.64,.88)*beam(length(q-pos),.074)*bright;
    }
    return col;
}
`,
        // 48. Lotus Engine
        `// Silk petals of alternating pitch hinge open around a geared solar iris.
vec3 paint(vec2 p){
    float pulse=.57*B+.43*K;
    float r=length(p),a=atan(p.y,p.x+.00001);
    vec3 brass=vec3(1.33,.59,.11),pearl=vec3(1.6,1.17,.62);
    vec3 ruby=vec3(1.09,.034,.146),jade=vec3(.016,.59,.62);
    float b=a-.084*DRIVE;
    float glow=beam(r-.65,.69);
    vec3 col=vec3(.011,.005,.029)+jade*glow*(.113+.097*cos(20.*b));
    col+=brass*.49*stars(turn(-.07*T)*p,17.);
    float teeth=cos(80.*b);
    float filigree=beam(sin(24.*b-.72*T+3.6*r),.14);
    col+=jade*.31*filigree*beam(r-1.27,.47);
    col+=brass*beam(r-1.39-.026*sin(48.*b),.0032)*(.51+H);
    float pendulum=sin(12.*b-.36*T);
    float seed=length(vec2(pendulum*.29,r-1.32-.092*pulse));
    col+=brass*(.37*beam(seed-.054,.004)+.91*beam(seed,.012))*(.53+.87*H+S);
    float halo=.946+.068*pulse+.014*teeth;
    col+=brass*(.69*beam(r-halo,.004)+.54*beam(r-halo-.039,.0026));
    col+=pearl*beam(sin(40.*b),.13)*beam(r-halo-.07,.03)*(.21+H);
    float lace=sin(12.*b+.43*T);
    col+=jade*beam(r-1.16-.18*lace,.009)*.51;
    col+=jade*beam(r-1.16+.18*lace,.009)*.44;
    col+=brass*beam(sin(12.*b+.43*T),.081)*beam(r-1.16,.025)*(.83+S);
    for(int i=0;i<6;i++){
        float j=float(i),f=j*.2,side=mod(j,2.)*2.-1.;
        float count=16.-2.*floor(j*.97);
        float spin=side*(.104*DRIVE+.09*sin(T*.45+.57*j))+.69*j;
        float curl=(r-.49)*(.36+.34*sin(.41*T+1.43*j)+.21*M);
        float sector=(a+spin+side*curl)*count/TAU;
        float h=hash(vec2(mod(floor(sector+.5),count),j));
        float amp=past(.13+.61*h,.61*f);
        float len=(.91-.57*f)*(.94+.19*pulse+.13*amp+.055*sin(.82*T+1.31*j));
        float x=(r-.079)/len;
        float y=(fract(sector+.5)-.5)*2.;
        float w=pow(max(0.,sin(PI*clamp(x,.0,1.))),.67)*(.66+.35*x+.08*M);
        float d=(abs(y)-w)*r*PI/count;
        d=max(d,max(-x,x-1.)*len);
        if(d<.11){
            float u=y/max(.061,w);
            float fold=sat(1.-abs(u));
            float arch=sin(PI*sat(x));
            float shine=beam(u+.412*sin(T*.63+j+3.*x),.23);
            float ribs=sin(29.*u+.49*sin(17.*x)+9.*x);
            float vein=beam(sin(9.*u+side*3.27*x),.12);
            float curlLight=beam(fold-.19,.062);
            vec3 pigment=mix(jade,ruby,smoothstep(.09,.62,f+.14*cos(2.7*x+h)));
            pigment=mix(pigment,brass,.64*smoothstep(.52,.99,x*f));
            vec3 petal=pigment*(.17+.37*arch+.47*shine+.076*ribs)*(.54+.65*x);
            petal+=mix(pigment,pearl,.42)*(vein*.29+.44*curlLight)*(.36+.87*amp);
            petal+=pearl*beam(u,.027)*(.27+.42*amp)*arch;
            float wave=beam(x-fract(.61*SHIMMER-.16*j),.054);
            petal+=pigment*(.17+.38*STRIKE+H*.61)*wave*(.75+.25*ribs);
            petal*=.61+.41*fold+.17*side*u;
            col*=1.-.56*beam(d-.009,.023);
            col=mix(col,petal,1.-smoothstep(-pixel(),pixel(),d));
            col+=brass*(.61*beam(d,.0028)+.14*beam(d,.012))*(.67+M);
            float tip=length(vec2((x-.87)*len,y*r*PI/count));
            col+=pearl*beam(tip,.008+.004*H)*(.61+S+.81*amp);
        }
    }
    float rotor=a+.49*DRIVE;
    float cog=.183+.026*pulse+.012*smoothstep(-.39,.39,cos(24.*rotor));
    col=mix(col,vec3(.049,.013,.037),1.-smoothstep(-pixel(),pixel(),r-cog));
    col+=brass*(.91*beam(r-cog,.005)+.71*beam(r-.15-.017*pulse,.006));
    col+=pearl*beam(sin(8.*rotor),.15)*beam(r-.133,.01)*(.57+.68*H);
    float core=r-.074-.024*pulse-.017*sin(8.*a-2.7*T+21.*r);
    col+=brass*beam(core,.012)*1.23+pearl*beam(r,.038+.017*M)*1.93;
    return col;
}
`
    ];
}
