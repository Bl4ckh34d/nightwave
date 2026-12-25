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
            this.post=this.targets=this.spectrum=this.fence=null;
            this.morph=this.outgoing=this.matcher=null;
        });
        this.surface.addEventListener('webglcontextrestored', () => {
            this.parallel = gl.getExtension('KHR_parallel_shader_compile');
        });
        base.after(this.surface);
        this.maxEdge = Math.min(gl.getParameter(gl.MAX_TEXTURE_SIZE),gl.getParameter(gl.MAX_RENDERBUFFER_SIZE));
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
        this.programs.set(id,{program,id});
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
            this.post={shader,scene:loc('scene'),previous:loc('previous'),warp:loc('warp'),size:loc('size'),
                source:loc('sourceScene'),morph:loc('morph'),energy:loc('energy'),vectors:loc('vectors'),mode:loc('mode')};
            const flow=this.link(NightwaveShaders.matches);
            const param=key=>gl.getUniformLocation(flow,key);
            if(!gl.getProgramParameter(flow,gl.LINK_STATUS)) throw Error(gl.getProgramInfoLog(flow));
            this.matcher={flow,source:param('outgoing'),scene:param('arrival'),grid:param('grid')};
            gl.pixelStorei(gl.UNPACK_ALIGNMENT,1);
            this.spectrum=this.texture(31,64,true);
        }
        this.releaseOutgoing();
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
    chooseMorph() {
        if(!this.order?.length) {
            this.order=Array.from({length:16},(_,i)=>i);
            for(let i=this.order.length-1;i>0;i--) {
                const k=Math.floor(Math.random()*(i+1));
                [this.order[i],this.order[k]]=[this.order[k],this.order[i]];
            }
            if(this.order[15]===this.recent) [this.order[0],this.order[15]]=[this.order[15],this.order[0]];
        }
        return this.recent=this.order.pop();
    }
    releaseOutgoing() {
        if (this.outgoing) {
            this.gl.deleteTexture(this.outgoing.texture);
            this.gl.deleteFramebuffer(this.outgoing.buffer);
            this.gl.deleteTexture(this.outgoing.field);
            this.gl.deleteFramebuffer(this.outgoing.mesh);
        }
        this.outgoing=this.morph=null;
    }
    startMorph(source,id,scene,w,h,now) {
        // A live second camera for four beats. Bound only the extra surface.
        const gl=this.gl;
        if (!this.outgoing) {
            const k=Math.min(1,Math.sqrt((scene.mobile?360000:1050000)/(w*h)));
            const width=Math.max(1,Math.round(w*k)),height=Math.max(1,Math.round(h*k));
            const texture=this.texture(width,height,false,true),buffer=gl.createFramebuffer();
            gl.bindFramebuffer(gl.FRAMEBUFFER,buffer);
            gl.framebufferTexture2D(gl.FRAMEBUFFER,gl.COLOR_ATTACHMENT0,gl.TEXTURE_2D,texture,0);
            const step=Math.min(1,(scene.mobile?108:168)/Math.max(w,h));
            const gx=Math.max(1,Math.round(w*step)), gy=Math.max(1,Math.round(h*step));
            const field=this.texture(gx,gy),mesh=gl.createFramebuffer();
            gl.bindFramebuffer(gl.FRAMEBUFFER,mesh);
            gl.framebufferTexture2D(gl.FRAMEBUFFER,gl.COLOR_ATTACHMENT0,gl.TEXTURE_2D,field,0);
            this.outgoing={texture,buffer,width,height,field,mesh,gx,gy};
        }
        const duration=240000/Math.min(192,Math.max(78,scene.tempo||120));
        this.morph={source,start:now,duration,seed:(this.lastId*13+id*7)%29,mode:this.chooseMorph()};
    }
    paint(pass,scene,w,h,buffer) {
        const gl=this.gl;
        gl.bindFramebuffer(gl.FRAMEBUFFER,buffer);
        gl.activeTexture(gl.TEXTURE0);
        gl.bindTexture(gl.TEXTURE_2D,this.spectrum);
        gl.viewport(0,0,w,h);
        gl.useProgram(pass.program);
        const u=pass.loc;
        gl.uniform2f(u[0],w,h);
        gl.uniform4f(u[1],scene.bass,scene.mid,scene.high,scene.volume);
        gl.uniform4f(u[2],scene.kick,scene.snap,scene.beat,scene.pulse);
        gl.uniform4f(u[3],scene.phase+1.61,scene.time,scene.rush,scene.glide);
        gl.uniform1fv(u[4],scene.bands);
        gl.uniform1fv(u[5],scene.wave);
        gl.uniform4f(u[6],scene.strike,scene.drive,scene.shimmer,scene.age);
        gl.uniform1i(u[7],0);
        // One palette per live camera. The original hues remain the starting point.
        const span=8+4*(pass.id%3), phrase=scene.colorBeats/span;
        const family=(pass.id*7%13)/12;
        const step=((pass.id*11)%17<8 ? -1 : 1)*(.105+.194*family);
        gl.uniform4f(u[8],(Math.floor(phrase)*step)%1+scene.heat*(.09-.18*family),
            phrase%1,step,scene.flares);
        gl.uniform4f(u[9],scene.build||0,scene.drop||0,scene.breakdown||0,scene.tone||0);
        gl.drawArrays(gl.TRIANGLES,0,3);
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
    render(id,scene,width,height,now,force=false,change=false) {
        const gl=this.gl;
        if (gl.isContextLost()) return false;
        this.prepare(id);
        const pass=this.programs.get(id), program=pass.program;
        if (pass.failed) return false;
        if (!pass.loc) {
            if (!force && this.parallel && !gl.getProgramParameter(program,this.parallel.COMPLETION_STATUS_KHR)) {
                if (this.lastId!==id && this.programs.get(this.lastId)?.loc && this.targets)
                    return this.render(this.lastId,scene,width,height,now);
                return false;
            }
            if (!gl.getProgramParameter(program,gl.LINK_STATUS)) {
                pass.failed=true;
                console.warn('Visual '+id,gl.getProgramInfoLog(program),
                    ...gl.getAttachedShaders(program).map(sh=>gl.getShaderInfoLog(sh)));
                return false;
            }
            pass.loc = ['res','audio','rhythm','clock','bands[0]','wave[0]','accents','spectra','chroma','arrangement'].map(n=>gl.getUniformLocation(program,n));
        }
        // A 75 Hz display or a 30 fps phone is not evidence of GPU overload.
        // Keep framebuffer size tied to physical pixels, never to requestAnimationFrame cadence.
        const delta=now-this.lastTime;
        const switched=this.lastId!==id;
        const scale=scene.pixelScale(width,height,this.maxEdge);
        const w=Math.max(1,Math.round(width*scale)), h=Math.max(1,Math.round(height*scale));
        const surface=this.surface;
        const resized=w!==surface.width || h!==surface.height || !this.targets;
        // At large sizes keep only one outstanding frame. Let the last completed
        // image stay visible while the GPU is busy instead of reducing resolution.
        if (this.fence) {
            if (!force && !resized && !switched && !scene.fresh &&
                gl.clientWaitSync(this.fence,0,0)===gl.TIMEOUT_EXPIRED) return true;
            gl.deleteSync(this.fence);
            this.fence=null;
        }
        if (resized) {
            surface.width=w; surface.height=h;
            this.setup(w,h);
        }
        const source=this.programs.get(this.lastId);
        if (switched && !resized && !force && change && source?.loc && scene.playing)
            this.startMorph(source,id,scene,w,h,now);
        else if (force || switched || (this.morph && now>=this.morph.start+this.morph.duration))
            this.releaseOutgoing();
        this.lastId=id;
        this.lastTime=now;
        gl.activeTexture(gl.TEXTURE0);
        gl.bindTexture(gl.TEXTURE_2D,this.spectrum);
        gl.texSubImage2D(gl.TEXTURE_2D,0,0,0,31,64,gl.RED,gl.UNSIGNED_BYTE,scene.history);
        if(this.morph) {
            const out=this.outgoing;
            this.paint(this.morph.source,scene,out.width,out.height,out.buffer);
            gl.bindTexture(gl.TEXTURE_2D,out.texture);
            gl.generateMipmap(gl.TEXTURE_2D);
        }
        this.paint(pass,scene,w,h,this.targets[0].buffer);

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
        gl.activeTexture(gl.TEXTURE2);
        gl.bindTexture(gl.TEXTURE_2D,this.outgoing?.texture || this.targets[0].texture);
        gl.uniform1i(post.source,2);
        const m=this.morph,t=m?Math.max(0,(now-m.start)/m.duration):1;
        gl.activeTexture(gl.TEXTURE3);
        gl.bindTexture(gl.TEXTURE_2D,m?this.outgoing.field:this.targets[0].texture);
        if(m) {
            const {flow,source,scene:arrival,grid}=this.matcher;
            const {mesh,gx,gy}=this.outgoing;
            gl.useProgram(flow);
            gl.bindFramebuffer(gl.FRAMEBUFFER,mesh);
            gl.viewport(0,0,gx,gy);
            gl.uniform1i(source,2);
            gl.uniform1i(arrival,0);
            gl.uniform2f(grid,gx,gy);
            gl.drawArrays(gl.TRIANGLES,0,3);
            gl.useProgram(post.shader);
            gl.bindFramebuffer(gl.FRAMEBUFFER,this.targets[next].buffer);
            gl.viewport(0,0,w,h);
        }
        gl.uniform1i(post.vectors,3);
        gl.uniform1i(post.mode,m?.mode||0);
        gl.uniform4f(post.morph,t,m?.seed||0,scene.drive,scene.shimmer);
        gl.uniform4f(post.energy,scene.pulse,scene.strike,scene.snap,scene.bass);
        const history=!switched && !resized && !scene.fresh && scene.playing && delta>0 && delta<160;
        const dt=history ? delta*.001 : 0;
        gl.uniform4f(post.warp,dt*(.04+.29*scene.kick+.06*scene.bass),
            dt*(.052+.17*scene.strike)*Math.sin(id+scene.phase*.37),
            history ? Math.exp(-dt*(7.2+id%4*1.3+5.7*scene.rushSpeed)) : 0, scene.snap);
        gl.drawArrays(gl.TRIANGLES,0,3);
        gl.activeTexture(gl.TEXTURE0);
        this.front=next;
        this.showLast();
        if (w*h>2000000 && scene.playing) this.fence=gl.fenceSync(gl.SYNC_GPU_COMMANDS_COMPLETE,0);
        if (surface.style.display!=='block') surface.style.display='block';
        return true;
    }
    static matches = `#version 300 es
precision highp float;
out vec4 result;
uniform sampler2D outgoing,arrival;
uniform vec2 grid;
// Track the direction and width of lit structures at two scales. Motion is
// solved at a small fixed cost, independently of display resolution.
float feature(sampler2D src,vec2 p,float mip) {
    vec3 c=textureLod(src,p,mip).rgb;
    return dot(c,vec3(.27,.52,.21))*.65+max(c.r,max(c.g,c.b))*.35;
}
vec3 slope(sampler2D src,vec2 p,vec2 radius,float mip) {
    float a=feature(src,p-vec2(radius.x,0),mip),b=feature(src,p+vec2(radius.x,0),mip);
    float c=feature(src,p-vec2(0,radius.y),mip),d=feature(src,p+vec2(0,radius.y),mip);
    return vec3(.5*(b-a),.5*(d-c),.25*(a+b+c+d));
}
void main(){
    vec2 uv=gl_FragCoord.xy/grid;
    vec2 displacement=vec2(0.);
    float contrast=0.;
    for(int i=0;i<3;i++) {
        float reach=i==0?5.4:(i==1?2.85:1.15);
        vec2 radius=reach/grid;
        vec3 a=slope(outgoing,uv-displacement*.5,radius,5.-float(i));
        vec3 b=slope(arrival,uv+displacement*.5,radius,5.-float(i));
        vec2 gradient=(a.xy+b.xy)*.5;
        float match=a.z-b.z;
        displacement+=radius*gradient*match/(dot(gradient,gradient)+.022+match*match*.09);
        contrast+=length(b.xy-a.xy);
    }
    result=vec4(.5+clamp(displacement*3.8,vec2(-.49),vec2(.49)),min(1.,contrast*1.7),1.);
}`;
    static bloom = `#version 300 es
precision highp float;
out vec4 frag;
uniform sampler2D scene,previous,sourceScene,vectors;
uniform int mode;
uniform vec2 size;
uniform vec4 warp, morph, energy;

vec3 light(sampler2D image,vec2 uv) {
    vec3 color=textureLod(image,uv,0.).rgb;
    vec2 pixels=vec2(textureSize(image,0));
    float scale=log2(max(1.,min(pixels.x,pixels.y)/340.));
    vec3 a=textureLod(image,uv,1.65+scale).rgb;
    vec3 b=textureLod(image,uv,3.9+scale).rgb;
    // Recover fine engraved edges under the bloom without lifting the black floor.
    vec3 local=textureLod(image,uv,1.).rgb;
    vec3 crisp=clamp(color+.37*clamp(color-local,-.18,.18),0.,1.);
    return crisp+(a*a*.22+b*b*.28)*(1.-crisp)*(.77+.36*warp.w);
}
vec2 mirrorUV(vec2 p){return 1.-abs(mod(p,2.)-1.);}
vec2 rotateUV(vec2 p,float angle) {
    float c=cos(angle),s=sin(angle);
    return mat2(c,s,-s,c)*p;
}
// The sign is reversed between cameras. Swapping camera and time gives
// the inverse motion, so even a hard geometric fold can resolve cleanly.
vec2 distort(vec2 q,float weight,float signDir,float theta,float low,out float mask) {
    float r=length(q), a=atan(q.y,q.x+1.e-6);
    float k=weight*signDir, s=sin(theta), c=cos(theta);
    vec2 v=q/max(.02,r), w=vec2(-v.y,v.x), result=q;
    mask=.5;
    if(mode==0) { // Accretion spiral, differential rotation
        mask=.5+.34*sin(3.*a-8.*r+theta);
        result=rotateUV(q,k*(1.15+.35*low)/(1.+5.*r))*(1.-.39*k);
    } else if(mode==1) { // Accordion folds
        float f=9.*q.x+2.2*sin(q.y*4.+theta);
        mask=.5+.44*sin(f);
        result.x+=.11*k*sin(f);
        result.y=result.y*(1.-.42*k*cos(f))+.085*k*c;
    } else if(mode==2) { // Expanding elastic shock front
        float x=r*23.-theta-8.*morph.x;
        mask=clamp(1.-r+.22*cos(x),0.,1.);
        result=q+v*weight*(.073*sin(x)-signDir*.22*r);
    } else if(mode==3) { // Kaleidoscopic aperture
        float m=3.+floor(mod(morph.y,5.));
        float fan=acos(clamp(cos(m*a),-1.,1.))/m;
        mask=.5+.4*cos(a*m+.6*theta);
        result=mix(q,r*vec2(cos(fan+.44*k),sin(fan+.44*k)),weight);
    } else if(mode==4) { // Liquefied mirror
        vec2 h=q;
        h.x+=.18*k*sin(7.*q.y+theta+2.*sin(q.x*6.));
        h.y+=.14*k*cos(h.x*11.-theta);
        mask=.5+.34*sin(h.x*6.-h.y*4.+theta);
        result=h;
    } else if(mode==5) { // Venetian prisms
        vec2 p=rotateUV(q,.5);
        float row=floor(p.y*10.), odd=mod(row,2.)*2.-1.;
        mask=.5+.37*sin(row*.71+theta);
        p.y+=weight*(.5-fract(p.y*10.))*.068;
        p.x+=k*odd*(.22+.075*low);
        result=rotateUV(p,-.5);
    } else if(mode==6) { // Gravity well
        float lens=exp(-5.2*r*r);
        mask=1.-lens;
        result=q*(1.+k*(.42-2.2*lens));
    } else if(mode==7) { // Rotating stained glass cells
        vec2 p=rotateUV(q,.22)*6., cell=floor(p);
        float phase=dot(cell,vec2(1.9,2.4))+theta;
        mask=.5+.38*cos(phase);
        vec2 shard=rotateUV(fract(p)-.5,k*(1.5+.9*sin(phase)));
        result=rotateUV((cell+.5+shard*(1.+.55*k))/6.,-.22);
    } else if(mode==8) { // Chromatic pinwheel
        float blades=sin(6.*a+theta);
        mask=.5+.38*blades;
        result=rotateUV(q,.42*k+.1*weight*blades)*(1.-.42*k*blades);
    } else if(mode==9) { // Two turning pages with perspective
        float x=q.x+.14*sin(4.*q.y+theta);
        mask=.5+.4*tanh(x*6.);
        result=vec2(q.x-.64*weight*x,q.y/(1.+1.5*k*clamp(x,-.43,.43)));
    } else if(mode==10) { // Symmetric vortices
        vec2 lens=vec2(.27,.06*s);
        vec2 l=q+lens,b=q-lens;
        mask=.5+.4*sin(8.*(length(l)-length(b))+.3*theta);
        result+=rotateUV(l,k*3.2*exp(-14.*dot(l,l)))-l;
        result+=rotateUV(b,-k*3.2*exp(-14.*dot(b,b)))-b;
    } else if(mode==11) { // Aurora curtains
        float fold=5.*q.x+theta+2.*q.y;
        mask=.5+.3*cos(fold)+.14*sin(3.*fold);
        result.y+=k*(.25*sin(fold)+.035*sin(4.*fold));
        result.x+=weight*.046*sin(12.*q.y+3.*fold);
    } else if(mode==12) { // Corkscrew tunnel
        float depth=-log(max(.04,r));
        mask=.5+.39*cos(6.*depth+theta);
        result=rotateUV(q,k*depth*.83)*exp(-k*(.62+.16*low));
    } else if(mode==13) { // Flower lens
        float petal=sin(a*5.+theta*.8);
        mask=smoothstep(.05,.62,r+.14*petal);
        result=q+v*(.08+.21*r)*k*petal+w*(.32*r*k*cos(5.*a+theta*.8));
    } else if(mode==14) { // Ripple through a tilted crystal grid
        vec2 p=rotateUV(q,.7854);
        vec2 h=sin(12.*p.yx+theta);
        mask=.5+.4*h.x*h.y;
        result=rotateUV(p+k*.087*h,-.7854);
    } else { // Hyperbolic star gate
        float d=max(abs(q.x),abs(q.y));
        mask=.5+.39*cos(13.*d-2.*theta);
        result=rotateUV(q*(1.+k*(.26-.74*cos(8.*d))),k*.32*sin(11.*d));
    }
    return result;
}
// Advect two live cameras through a common, sound-driven field. Contours
// in the actual images guide the refraction and the moving reveal front.
vec3 transformScenes(vec2 uv) {
    float t=morph.x, seed=morph.y;
    if(t>=1.) return light(scene,uv);
    if(t<=.0001) return textureLod(previous,uv,0.).rgb;
    float u=t*t*(3.-2.*t), amount=4.*u*(1.-u);
    vec2 aspect=size/min(size.x,size.y),p=(uv-.5)*aspect;
    vec2 drift=.09*vec2(sin(seed+morph.z*.37),cos(seed*.79+morph.z*.38));
    vec2 q=p-drift;
    float low=.66*energy.w+.34*energy.x;
    float theta=seed+.67*morph.z+.24*energy.y;
    vec3 map=textureLod(vectors,uv,0.).rgb;
    vec2 match=(map.rg-.5)/3.8*aspect;
    float front,back;
    vec2 oldP=distort(q,amount*(.43+.57*u),1.,theta,low,front);
    vec2 newP=distort(q,amount*(1.-.57*u),-1.,theta,low,back);
    // Bring the two edges to a common location before exchanging colour.
    oldP-=match*(u*amount);
    newP+=match*((1.-u)*amount);
    vec3 left=light(sourceScene,mirrorUV(.5+(drift+oldP)/aspect));
    vec3 right=light(scene,mirrorUV(.5+(drift+newP)/aspect));
    float edge=dot(left-right,vec3(.3,.56,.14));
    float threshold=clamp(.5*(front+back)+.085*edge,.06,.94);
    float reveal=smoothstep(-.29,.29,u*1.58-.29-threshold);
    vec3 mixed=sqrt(mix(left*left,right*right,reveal));
    float crest=reveal*(1.-reveal)*(.16+.28*energy.z+.18*map.b);
    return mixed+crest*abs(left-right)*(1.-mixed);
}
void main(){
    vec2 uv=gl_FragCoord.xy/size;
    vec3 color=transformScenes(uv);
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
uniform vec2 res;
uniform vec4 clock;
uniform vec4 audio,rhythm,accents,chroma;
uniform vec4 arrangement;
#define NWBUILD arrangement.x
#define NWDROP arrangement.y
#define NWBREAK arrangement.z
#define NWTONE arrangement.w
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
#define RUSH clock.z
#define GLIDE clock.w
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
// An iridescent secondary material. Phase is in turns along the object.
// Integer advances keep both ends of a colour phrase continuous.
vec3 opal(float phase){
    vec3 p=pal(phase+chroma.y+.082*chroma.w);
    return .028+1.23*p*p;
}
float etch(float phase,float width){
    return beam(fract(phase+.5)-.5,width);
}
// Rows of inset lights with a travelling highlight, in surface coordinates.
float inlay(vec2 tile,float drift){
    vec2 q=abs(fract(tile)-.5);
    float bias=hash(floor(tile));
    float dotLight=beam(q.x,.109)*beam(q.y,.162);
    float track=beam(q.y,.054)*smoothstep(.0,.22,.46-q.x);
    return (dotLight+.49*track)*(.13+sq(etch(bias+.037*tile.y-drift,.134))*(1.37+1.7*chroma.w));
}
// Pairs of crossing filaments on a curved membrane.
float plait(float along,float across,float wind){
    float curve=.17*sin(TAU*along+wind);
    return etch(across+curve,.041)+.72*etch(across-curve,.028)*
        (.53+.47*cos(TAU*along-wind));
}
`;
    static finish = `
void main(){
    vec2 uv=(2.*gl_FragCoord.xy-res)/min(res.x,res.y);
    vec2 norm=gl_FragCoord.xy/res-.5;
    vec3 col=max(vec3(0.),paint(uv));
    // Let a palette change propagate from bright edges to darker material.
    // Give hot and cold surfaces separate hues even between two sweeps.
    float peak=max(col.r,max(col.g,col.b)), base=min(col.r,min(col.g,col.b));
    float energy=peak/(.29+peak);
    float shape=.11*min(1.8,length(uv))+.083*sin(2.7*uv.x-2.3*uv.y+.23*T);
    float front=clamp(.51+shape-.36*energy,.16,.77);
    float sweep=smoothstep(front-.15,front+.22,chroma.y);
    float shift=chroma.x+chroma.z*mix(chroma.y,sweep,.81);
    shift+=(energy-.42)*(.088+chroma.w*.139)+.026*chroma.w;
    float angle=TAU*shift;
    vec3 axis=col-vec3(dot(col,vec3(1./3.)));
    vec3 lit=axis*cos(angle)+(axis.brg-axis.gbr)*(.57735*sin(angle));
    // Preserve the material's local range. Clipping a rotated RGB channel
    // would collapse neighbouring tones into the same primary colour.
    float lo=min(lit.r,min(lit.g,lit.b)), hi=max(lit.r,max(lit.g,lit.b));
    col=base+(lit-lo)*((peak-base)/max(.000001,hi-lo));
    col*=max(.42,1.-.94*dot(norm,norm))*(.83+.34*V+.09*P);
    col=1.-exp(-col*1.34);
    col=pow(col,vec3(.81));
    frag=vec4(col+(hash(gl_FragCoord.xy)-.5)/255.,1.);
}`;
    static scenes = [
        // 1. Solar Bloom
        `// Fly through successive corollas. Each tilted whorl passes around the lens.
vec3 paint(vec2 p){
    // A new whorl opens on each accented downbeat. The wave rides out to the tips.
    float swell=sin(.32*DRIVE+.48*sin(.21*T));
    float flight=.52*DRIVE+.22*RUSH+.37*swell;
    // Outer petals curl in before the next pair of lobes unfurls.
    float season=.5+.5*sin(.46*GLIDE+.29*T);
    float reserve=smoothstep(.06,.92,NWBUILD);
    float scatterAge=1.-NWDROP;
    float bloom=exp(-AGE*2.65)*sin(12.*AGE);
    vec2 look=vec2(.27*sin(.43*T),.19*cos(.35*T));
    p=turn(.21*sin(.34*T))*p;
    vec2 ray=p-look;
    float r=length(ray);
    vec3 c=space(ray+.021*T)+vec3(.16,.041,.008)*beam(r,.79);
    vec3 gold=vec3(1.,.32,.018), mint=vec3(.018,.85,.64);
    for(int j=9;j>=0;j--){
        float z=float(j)-fract(flight),seed=floor(flight)+float(j);
        float scale=exp(.613*z-1.92);
        vec2 bend=.07*vec2(sin(seed*.91+.26*T),cos(seed*.76-.23*T));
        vec2 q=ray*scale+bend;
        float opening=.5+.5*sin(seed*1.16+.83*DRIVE);
        q*=1.+(.18*opening-.068*bloom)*smoothstep(.1,3.,z);
        q=turn(.47*seed-.34*T+.41*sin(seed+.28*T))*q;
        float release=beam(z-7.3+8.6*scatterAge,1.27)*smoothstep(.0,.24,NWDROP);
        float split=sat(.17+.32*season+.57*reserve-.37*NWBREAK+.61*release);
        float tilt=(.39+.19*M+.19*reserve)*sin(.42*T+seed*.8);
        q.y*=1.+.7*sq(tilt);
        q/=max(.52,1.+q.y*tilt*.54);
        float x=max(.001,length(q));
        if(x>1.72||x<.16)continue;
        float history=past(.51+.42*sin(seed*3.1),z*.108);
        float wake=beam(z-7.6+AGE*10.,1.1)*exp(-1.64*AGE);
        float wind=(.58+.33*M)*sin(.81*seed+.42*T)+.24*sin(2.4*x+.57*T);
        wind+=.19*STRIKE*sin(seed*.86)+.31*wake;
        wind+=sin(seed*2.42)*(.87*reserve-.54*NWBREAK)-.96*release;
        float a=atan(q.y,q.x+1e-7)+wind*(x-.62)+.24*history;
        float u=6.*a;
        float voice=past(.5+.43*cos(2.*a-.38*T),sat(.073*z+.12*x));
        float lift=.09*sin(3.*a+seed+.87*T);
        u+=sin(u)*(.28*voice+.12*H)+.28*lift;
        float whole=.5+.5*cos(u);
        float bifid=.5+.5*cos(2.*u+.47*sin(u+.51*seed));
        float flap=mix(whole,bifid,split);
        float keel=sin(3.*a-.52*T+seed);
        flap*=1.-.19*NWBREAK*sq(keel);
        float arc=.54+.34*flap+.17*B+.06*K+.15*history;
        arc+=flap*(.21*voice+.13*wake+lift);
        float root=.34+.07*sin(.67*T+seed)-.071*wake;
        root+=.089*reserve+.065*release;
        arc+=flap*(.14*release+.075*NWTONE);
        float coord=(x-root)/max(.13,arc-root);
        float d=coord-pow(flap,.52+.34*M);
        float ridge=sin(.5*u)*1.72+sin(coord*5.+seed)*.18;
        float curl=cos(.5*u)*sin(5.2*coord+seed+.73*T);
        float highlight=pow(sat(.51+.5*cos(3.1*ridge+curl+T*.57)),8.);
        float sap=beam(coord-.19-AGE*1.98,.114)*exp(-AGE*2.35);
        float stamen=beam(sin(u*.5+.12*sin(7.8*coord)),.036+.023*H);
        float inside=smoothstep(-.012,.028,coord)*(1.-smoothstep(-.015,.014,d));
        float crest=sin(u)*cos(coord*3.5+wind);
        float shells=sin(35.*d+3.6*sin(4.*coord+seed)-1.41*SHIMMER);
        float veins=beam(shells,.18+.12*H)*(.47+.5*cos(9.*coord+u+T));
        float shine=pow(sat(.44+.56*cos(2.*u+3.7*x+.58*T)),7.);
        vec3 silk=mix(mint,gold,.5+.5*sin(1.57*seed+.29*T+coord*1.34));
        silk=mix(silk,vec3(.99,.09,.19),.36*sq(sin(seed*.53)));
        vec3 leaf=silk*(.048+.26*sq(crest)+.28*veins+.14*history);
        leaf*=.39+.67*sq(.5+.5*cos(1.9*ridge+curl+.7*seed));
        leaf+=silk*(.37*highlight+.44*stamen+.23*sap);
        leaf+=vec3(.88,.88,.53)*(.92*sap*stamen+.39*veins*highlight+.18*sq(curl));
        leaf+=vec3(.93,.78,.43)*shine*(.17+.42*veins);
        // Iridescent pinnae split off the central vein of each petal.
        float stem=mix(abs(sin(.5*u)),abs(sin(u)),split);
        float pinna=etch(15.*coord-4.*stem+curl*.46+.24*wind,.057);
        leaf+=opal(.28*seed+.31*coord+.11*stem)*pinna*beam(stem-.37,.39)*(.32+1.34*sap+.71*history);
        leaf+=opal(.52+.17*seed)*inlay(vec2(stem*8.,coord*21.),SHIMMER*.17)*(.21+.61*shine);
        float edgeGlow=beam(d,.019+.012*H)+.26*beam(d,.102);
        float fade=smoothstep(-.92,.38,z)*(1.-smoothstep(7.4,9.,z));
        fade*=smoothstep(.16,.27,x)*(1.-smoothstep(1.48,1.72,x))*(.47+.53*smoothstep(.6,3.7,z));
        c=mix(c,leaf,inside*.91*fade);
        c+=fade*(silk*(edgeGlow*(.56+.77*history+1.1*wake)+.32*beam(coord,.064))
            +vec3(1.,.81,.41)*edgeGlow*shine*(.54+1.8*S+.72*STRIKE));
        float bead=beam(sin(.5*u+.33*coord),.052)*beam(d,.064+.034*H);
        c+=vec3(1.,.75,.29)*bead*fade*(1.6+2.3*S);
        c+=fade*vec3(.96,.83,.36)*stars(q+.13*seed,13.)*(.31+.96*H)*smoothstep(.1,3.3,z);
    }
    float az=atan(ray.y,ray.x+1e-7);
    // The seed head parts in rotating tiers. Detached grains trail the travelling fold.
    float spoke=az*9./PI+.42*GLIDE+.49*r;
    float tooth=mod(floor(spoke),18.);
    float stripe=hash(vec2(tooth,7.));
    float launch=smoothstep(.0,.23,NWDROP)*scatterAge*(1.+1.21*stripe);
    float orbit=.145+.044*stripe+.047*NWBUILD+.023*sin(tooth*2.+T)+launch;
    float tangent=r*(fract(spoke)-.5)*.349066;
    float stipe=max(.0,r-orbit)+min(.0,r-.094-.69*launch);
    float seeds=beam(length(vec2(tangent,r-orbit)),.007+.007*stripe+.005*H);
    float branch=beam(tangent,.0028+.002*NWTONE)*beam(stipe,.012);
    c+=opal(.49+.24*stripe)*(seeds*(.91+.67*S)+.29*branch);
    float corona=r-.104-.023*sin(6.*az+1.4*T)-.036*B-.025*bloom;
    float lattice=beam(sin(21.*az+7.*r-SHIMMER),.29+.26*H);
    c+=gold*beam(r,.173)*.46+vec3(1.,.77,.34)*beam(r,.045+.012*K)*2.7;
    c+=vec3(1.,.48,.11)*beam(corona,.017)*(.24+1.14*lattice+.58*S);
    return c;
}
`,
        // 2. Event Horizon
        `// Direct image of the hot disc and two images deflected around the shadow.
vec3 spiral(float radius,float a,float side){
    float r=clamp(radius,.4,5.);
    float lag=.34*sat((r-.4)*1.6);
    float heat=past(.18+.52*sat((r-.4)*.65),lag);
    float phase=a-DRIVE*1.55+.56*sin(4.*r-T*.38)+r*4.+2.7*sin(.59*T)/(r+.36);
    vec2 trail=vec2(sin(phase),cos(phase));
    float f=noise2(trail*2.3+r*12.);
    float front=beam(r-.61-1.73*AGE,.21)*exp(-AGE*1.96);
    float k=r+.009*f+(.012+.016*M+.02*STRIKE)*sin(phase*2.+r);
    k-=.061*front+.011*heat*sin(7.*phase-.86*T);
    float dust=noise2(trail*3.+k*47.);
    float phaseGas=k*83.+1.55*f+.41*dust+.8*heat;
    float bandsOfGas=sin(phaseGas);
    float alias=smoothstep(.76,3.12,fwidth(phaseGas));
    float filaments=mix(beam(bandsOfGas,.28+.25*H),.27+.14*H,alias);
    dust=mix(dust,.53,.51*alias);
    float inner=.54+.039*B+.032*K;
    float edgeHeat=beam(r-inner,.23+.11*heat);
    float knot=beam(sin(phase*1.5+.49*sin(6.*k-T)),.32);
    float shock=beam(r-.54-1.97*AGE,.123)*exp(-1.88*AGE);
    float plasma=(1.+.56*knot+.87*shock)*(.19+1.58*sq(dust)+filaments*(.51+.51*H))*(.36+f);
    float doppler=1.-.45*side;
    float plume=smoothstep(inner-.03,inner+.09,r)*(1.-smoothstep(1.,3.35,r));
    vec3 light=mix(vec3(.82,.082,.017),vec3(1.,.56,.17),sat(heat*.4+edgeHeat*.64-.26*side));
// Differential rotation shears hot plasma into broken magnetic coils.
float coil=plait(phase*5./TAU+.8*f,19.*k+dust+.29*sin(phase*7.),.72*SHIMMER);
light+=opal(.48+.11*k+.09*side)*coil*(1.-alias)*(.26+.83*shock+.33*knot);
    // Blue approaching rim, gold receding rim. Travelling gaps expose
    // the fine coils through the optically thicker outer gas.
    float streamer=smoothstep(.21,.96,cos(3.*phase+1.61*k-1.43*SHIMMER));
    float blueWing=sat(.46+.49*side+.28*streamer-.34*edgeHeat);
    light=mix(light,vec3(.048,.47,1.4)+.37*light.bgr,blueWing*sat(.49+.73*filaments));
    light*=1.-.54*streamer*(1.-filaments*.88);
    return (light*plasma+vec3(.88,.74,.51)*sq(edgeHeat)*filaments*(.54+.54*S))
        *doppler*plume*(.05+.31/r+edgeHeat*1.18);
}
vec3 paint(vec2 p){
    // A banking orbit changes inclination, angular size and foreground parallax.
    float orbit=.26*DRIVE+.08*GLIDE+.19*sin(.69*T);
    // A tilted secondary flow precesses across the foreground and eclipses the disc.
    float swing=smoothstep(.03,.92,NWBUILD);
    float release=smoothstep(.0,.32,NWDROP)*sin(PI*NWDROP);
    float roll=.38*NWBREAK-.37*swing+.24*release;
    float dive=.5+.5*sin(orbit+.4*sin(.38*T));
    vec2 cam=vec2(.31*cos(orbit),.16*sin(.43*T));
    vec2 sky=p+.36*cam;
    p=turn(-.21+.52*sin(.73*orbit)+roll)*(p-cam);
    float closeUp=smoothstep(.15,.99,dive);
    p/=mix(.74,1.48,closeUp)*(.98+.18*swing-.16*NWBREAK);
    p*=1.-.044*exp(-3.*AGE)*sin(9.4*AGE);
    float r=max(.0001,length(p)),a=atan(p.y,p.x+1e-7);
    vec2 dir=p/r;
    float shadow=.388+.053*B+.026*K;
    float d=r-shadow;
    float wake=exp(-1.97*AGE)*beam(d-1.32*AGE,.113);
    vec2 bend=turn(.035*T-.13/(r+.27))*(p-dir*(.4*shadow/(r+.05)+.072*wake));
    float dust=fbm(bend*2.4+vec2(.17*T,1.23));
    vec3 c=space(bend+vec2(.087*DRIVE,.0))+vec3(.091,.166,.39)*pow(dust,3.);
    vec2 arcs=turn(.42*sin(.26*T))*(bend*vec2(.58,1.36));
    c+=vec3(.18,.39,.81)*beam(arcs.y+.63*sin(1.83*arcs.x+.18*T),.28)*sq(dust);
    c+=vec3(.34,.083,.026)*beam(d,.31)*(.37+dust);
    // Magnetic flux carries short-lived knots up the two polar outflows.
    float axial=abs(p.y)-shadow;
    float spread=.054+max(.0,axial)*(.072+.071*M+.25*release);
    float emission=past(.17+.51*abs(dir.x),max(.0,axial)*.39);
    float jetBeat=beam(axial-.073-2.05*AGE,.127)*exp(-1.62*AGE);
    float helix=11.*axial-DRIVE*3.7+.58*sin(3.*axial+T);
    float axis=p.x-sign(p.y)*.077*axial*sin(orbit+axial*2.);
    float turbulence=noise2(vec2(axis/spread*2.3,axial*14.-3.7*DRIVE));
    float jet=axis/spread-.52*sin(helix)+.25*(turbulence-.5);
    float plume=beam(jet,.84)*(.35+.65*sq(cos(helix*.5))+.45*emission);
    float cable=beam(jet-.42*cos(helix*1.83),.064+.059*H);
    float foil=beam(axis/spread+.79*sin(helix)+.23*(turbulence-.5),.126);
    float launch=smoothstep(.03,.24,axial)*exp(-1.15*max(.0,axial));
    vec3 hotJet=mix(vec3(.17,.42,1.),vec3(.74,.84,1.),.39+.33*jetBeat);
    c+=launch*(.66+1.22*turbulence)*hotJet*(plume*(.43+1.5*jetBeat)+(.61*cable+.38*foil)*(.39+H+1.13*S));
    c+=vec3(.97,.39,.083)*wake*(.16+.42*sq(dust));
    float elevation=.178+.11*sin(orbit+.4)+.073*M+.026*STRIKE;
    elevation=mix(elevation,.414+.06*sin(.61*T),NWBREAK);
    elevation=mix(elevation,.099,.73*swing)+.164*release;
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
    float warp=(.039+.038*M)*sin(3.17*p.x+.86*DRIVE)*smoothstep(.42,1.64,abs(p.x));
    float y=p.y+(.04+.28*elevation)*exp(-sq(p.x)*2.1)+warp;
    float plane=length(vec2(p.x,y/elevation));
    float z=y/elevation;
    float back=smoothstep(-.02,.03,z)*(1.-smoothstep(shadow,shadow+.42,abs(p.x)));
    float front=1.-back;
    c*=1.-front*.86*smoothstep(.47,.79,plane)*(1.-smoothstep(.89,2.15,plane));
    c+=spiral(plane,atan(z,p.x+1e-7),p.x/max(.001,plane))*front;
    c+=vec3(.56,.136,.024)*beam(y,.096)*beam(abs(p.x)-.78,.78)*(.28+.26*K)*smoothstep(.16,.67,abs(p.x));
    float inc=.64*sin(.59*GLIDE+.14*T)+.45*swing-.73*release;
    vec2 plane2=turn(inc)*p;
    plane2.y/=.29+.15*NWTONE+.16*NWBREAK;
    float ring=length(plane2),longitude=atan(plane2.y,plane2.x+1e-7);
    float radius=.83+.12*sin(2.*longitude+.45*T)+.33*release;
    float gap=ring-radius;
    float strand=gap+.033*sin(longitude*9.-2.1*DRIVE);
    float knots=beam(sin(1.5*longitude-1.9*RUSH),.27);
    float stream=smoothstep(-.11,.1,-plane2.y)+smoothstep(.43,.77,r)*smoothstep(-.1,.11,plane2.y);
    float orbital=stream*(.24+.46*swing+.43*release+.24*NWTONE);
    float rim=beam(gap,.029)+.61*beam(strand,.012+.009*H);
    c=mix(c,c*.39,sat(orbital*beam(gap,.061)*.83));
    c+=opal(.43+.32*cos(longitude))*orbital*(rim*(.47+knots)+.21*beam(gap,.115));
    c+=vec3(.91,.79,.61)*orbital*sq(knots)*beam(gap,.026)*(.67+.76*S);
    // The near side of the plasma sweeps across the photon ring.
    float spot=orbit*4.4+.52*sin(.69*T);
    vec2 flare=p-vec2(.77*cos(spot),elevation*.77*sin(spot)-.061);
    float flux=smoothstep(-.21,.13,-sin(spot))*(.31+.66*H+.84*S);
    c+=vec3(1.,.55,.23)*flux*(beam(length(flare),.079)+.41*beam(flare.y,.007)*beam(flare.x,.38));
    for(int j=0;j<3;j++){
        float z=fract(float(j)*.333333-.143*DRIVE);
        vec2 s=sky*(.44+z)+vec2(.28*DRIVE,1.3*float(j));
        c+=vec3(.71,.81,1.)*stars(s,9.)*sq(sin(PI*z))*.48*smoothstep(shadow,shadow+.23,r);
    }
    return c;
}
`,
        // 3. Vector Peaks
        `// Bank through a winding wire canyon. Camera and rails follow the same spline.
float course(float z){return .79*sin(.199*z)+.31*sin(.346*z+.31);}
float heightAt(float x,float z,float lag,float center){
    float outside=abs(x-center);
    float f=.29+.29*cos(x*2.5+z*.89)+.15*sin(1.9*z+x*4.);
    float energy=past(sat(.11*abs(x)+.09),lag);
    float hills=.74+.56*f+.154*hash(vec2(x*5.,z))+.043;
    hills+=energy*(.82+.47*f)+.23*M*sin(6.*x+z*1.65);
    return hills*smoothstep(.66,1.86,outside)*1.24+.064*sin(.86*z+x*1.1)+.09*energy;
}
vec3 paint(vec2 p){
    float pace=mix(GLIDE,RUSH,.56);
    float path=pace*4.59+.81*sin(.48*pace);
    float dive=smoothstep(.08,.95,NWBUILD);
    float jump=sin(PI*NWDROP)*smoothstep(.0,.18,NWDROP);
    // The two carriageways part above a lit chasm as the camera banks into it.
    float fork=.48*dive+.39*jump+.13*(1.-NWBREAK)*sq(sin(.37*GLIDE));
    float kickLift=exp(-3.6*AGE)*sin(11.1*AGE);
    float cam=course(path);
    float yaw=(course(path+6.)-cam)*.44;
    float bank=.117*sin(path*.199)+.055*sin(path*.346);
    bank+=.165*sin(.21*path)*(dive+.75*jump);
    p=turn(bank)*p;
    float horizon=.045+.089*sin(.41*T);
    vec2 ground=p;
    ground.x+=yaw;
    float altitude=1.05+.27*sin(.58*T)+.13*B-.072*K+.13*kickLift;
    altitude+=.35*NWBREAK-.19*dive+.47*jump;
    vec2 solar=p-vec2(-yaw*.64,horizon+.336);
    float r=length(solar),size=.343+.045*B+.021*K;
    vec3 c=mix(vec3(.013,.008,.061),vec3(.58,.041,.12),exp(-3.8*abs(p.y-horizon)));
    vec2 sky=p+vec2(.009*T+yaw*.66,.0);
    float nebula=fbm(sky*vec2(2.,8.)+.18*sin(4.*sky.yx+T*.1));
    c+=vec3(.20,.023,.127)*sq(nebula)*beam(p.y-horizon,.56);
    c+=space(sky)*smoothstep(.06,.64,p.y)*smoothstep(size,size+.09,r);
    c+=vec3(1.,.27,.028)*beam(r,.38)*.56;
    c+=vec3(.87,.19,.033)*beam(r-size,.067)*.3;
    float y=solar.y/size;
    float coverage=clamp(.27-.22*y-.08*H,.045,.62);
    float stripe=abs(fract(y*5.4-.51*DRIVE-.5*coverage+.5)-.5);
    float halo=beam(r-size-.17*AGE,.012+.006*H)*exp(-4.*AGE);
    float aa=min(.14,2.7*pixel()/size);
    float mask=smoothstep(-aa,aa,stripe-.5*coverage);
    vec3 sun=mix(vec3(1.4,.033,.12),vec3(2.3,1.28,.16),sat(.54+y*.51));
    c+=sun*(1.-smoothstep(size,size+pixel(),r))*mask;
    c+=vec3(.71,.03,.25)*beam(p.y-horizon-.06,.021)*(.44+.25*STRIKE);
    c+=vec3(.98,.34,.054)*halo*.51;
    float oldGap=.0,oldRoad=.0;
    float oldY=horizon,oldX=.0;
    for(int j=25;j>=-2;j--){
        float row=float(j)-fract(path);
        float depth=1./max(.13,.886+row*.291);
        float z=floor(path)+float(j);
        float center=course(z);
        float gateGap=fork*(.39+.61*sq(.5+.5*cos(.28*z-.49*GLIDE)));
        float x=ground.x/depth+cam;
        float col=x*5.;
        float a=floor(col);
        float lag=sat((25.-row)*.041);
        float h0=heightAt(.2*a,z,lag,center);
        float h1=heightAt(.2*(a+1.),z,lag,center);
        float ripple=beam(row-18.+AGE*27.,1.53)*exp(-AGE*1.54);
        float uplift=.13*ripple+.096*STRIKE*sq(sin(.81*z));
        float hill=mix(h0,h1,fract(col))*(1.-.91*smoothstep(.81,1.49,depth));
        hill+=uplift*smoothstep(.54,1.17,abs(x-center));
        float spread=abs(x-center);
        hill+=.28*gateGap*smoothstep(.17,.78,spread);
        hill-=.59*gateGap*(1.-smoothstep(.0,.074,spread-gateGap*.51));
        float y1=horizon+depth*(hill-altitude);
        float line=p.y-y1;
        float width=max(pixel()*.62,.0026*depth)*sqrt(1.+25.*sq(h1-h0));
        float along=sat((p.y-y1)/max(.002,oldY-y1));
        float lateral=mix(col,oldX,along);
        float offset=abs(fract(lateral+.5)-.5)*.2*depth;
        float stroke=beam(line,width);
        float rail=beam(offset,.0018+.0023*H);
        float road=x-center;
        float seam=abs(mix(road,oldRoad,along));
        float canyon=mix(gateGap,oldGap,along)*.51;
        float curb=seam-.474-.55*canyon;
        float pace=beam(abs(curb)-.035,.012)+.26*beam(curb,.12);
        float stripe=beam(curb+.403,.012)*smoothstep(.1,.4,sin((z+along)*2.5));
        float sidewall=abs(road)-.57;
        float fog=1.-smoothstep(19.,25.,row);
        float nearFade=smoothstep(-1.,-.48,row);
        float brightness=min(1.34,depth);
        vec3 neon=mix(vec3(1.24,.03,.31),vec3(.035,.29,1.33),smoothstep(.17,.79,depth));
        vec3 facet=mix(vec3(.007,.004,.023),neon*.15,sat(.08+abs(h1-h0)*2.3));
        float traceLight=beam(row+along-15.+AGE*29.,1.1)*exp(-AGE*1.49);
        vec3 land=facet+neon*(.083*beam(offset,.024)+.42*rail)*(.44+brightness+.91*ripple);
        land+=neon*.17*beam(line,.033);
        land+=vec3(.034,.68,1.18)*(pace+stripe)*(.66+.87*STRIKE+.52*ripple);
        float arrow=abs(fract((z+along-.83*abs(curb)*2.)*.54)-.5);
        float chevron=beam(arrow,.048)*smoothstep(.13,.27,-curb);
        land+=vec3(.19,.77,1.07)*(chevron*(.24+.55*M+1.2*traceLight)+traceLight*pace*.71);
        float bars=etch(3.*along+.5*fract(lateral),.036);
        float tile=etch(3.*lateral+along,.042);
        land+=opal(.53+.12*lag+.09*abs(road))*(.23*bars+.29*tile)*(.34+traceLight+abs(h1-h0))*
            smoothstep(.16,.55,depth)*smoothstep(-.05,.3,curb);
        float gorge=1.-smoothstep(-.019,.019,seam-canyon);
        float pit=smoothstep(.011,.09,canyon);
        land=mix(land,vec3(.009,.006,.057)+.16*neon*beam(seam,.042),gorge*pit);
        land+=vec3(1.31,.25,.053)*pit*beam(seam-canyon,.016)*(.43+NWTONE+.51*traceLight);
        float pole=beam(sidewall,.016+.012*H)*smoothstep(.3,.8,cos(z*1.57));
        float mast=.197+.123*B+.13*past(.21,lag);
        float screenY=line/max(.02,depth);
        float post=pole*step(.0,screenY)*(1.-smoothstep(mast-.012,mast+.011,screenY));
        float lamp=beam(length(vec2(sidewall,screenY-mast)),.037)*smoothstep(.3,.8,cos(z*1.57));
        c=mix(c,land,fog*(1.-smoothstep(-width,width,line)));
        c+=fog*(neon*(.54+.69*brightness+1.25*ripple)*stroke+
            vec3(1.,.68,.72)*rail*stroke*(.44+2.1*S+1.43*H));
        c+=fog*nearFade*(neon*post+vec3(1.,.52,.24)*lamp*(1.6+1.73*S));
        // Bevelled pylons rise into a broken arch with one spectrum sample per gate.
        if(mod(z,7.)<.5){
            float gate=past(.18+.42*hash(vec2(z,7.)),lag*.64);
            float openWing=gateGap+.36*NWBREAK+.31*jump;
            float halfSpan=.97+.13*B+.074*ripple+.26*openWing;
            vec2 g=vec2(abs(road), (p.y-horizon)/depth+altitude);
            float roof=1.57+.46*gate+.19*M+.13*STRIKE;
            float side=g.x-halfSpan;
            float top=g.y-roof+(g.x-.82)*openWing*.97;
            side+=.17*dive*(g.y-.37);
            float arch=max(max(side,top),.7071*(side+top+.42));
            float archFade=fog*nearFade*smoothstep(.03,.23,g.y)*smoothstep(.065,.32,g.x-.43*openWing);
            float w=.009+.43*pixel()/depth;
            float shell=1.-smoothstep(.032,.05,abs(arch));
            vec3 alloy=mix(vec3(.014,.033,.096),vec3(.093,.043,.145),smoothstep(-.04,.01,arch));
            c=mix(c,alloy,shell*archFade);
            float light=beam(arch+.031,w)+.41*beam(arch-.038,w)+.2*beam(arch,.081);
            float slat=beam(sin(14.*g.y-2.7*SHIMMER),.37+.29*H);
            vec3 phosphor=mix(vec3(.028,.54,1.1),vec3(1.,.18,.084),smoothstep(.41,1.,g.y/roof));
            c+=archFade*(phosphor*light*(.59+.69*gate+1.31*ripple)+vec3(.77,.88,1.)*slat*shell*(.24+.75*S));
        }
        oldGap=gateGap;
        oldRoad=road;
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
    // Eye level stays fixed as fresh veils open on the far horizon.
    float flight=DRIVE*.67+GLIDE*.37+RUSH*.12+.43*sin(.64*DRIVE);
    // The curtains gather around a moving pole, then peel open like an oval crown.
    float pole=.33*sin(.64*GLIDE);
    float charge=smoothstep(.05,.86,NWBUILD);
    float throwOut=sin(PI*NWDROP)*smoothstep(.0,.16,NWDROP);
    float apex=1.-.32*charge+.18*NWBREAK;
    vec2 poleRay=p-vec2(pole,apex);
    float lean=.18*charge+.25*throwOut;
    for(int j=0;j<12;j++){
        float layer=float(j)-fract(flight);
        float seed=float(j)+floor(flight);
        float z=layer/11.;
        float depth=.41+1.31*z;
        float fade=smoothstep(-.9,1.,layer)*(1.-smoothstep(8.8,11.,layer));
        float foldDepth=.5+.5*sin(seed*.91+t*.54);
        float front=beam(z-.88+1.51*AGE,.146)*exp(-1.76*AGE);
        float wind=.39*sin(.67*seed)+.43*sin(.48*T);
        float x=p.x*depth+.27*p.y*p.x+wind;
        float fan=(.53+.27*sin(seed*1.7))*(charge+.48*throwOut);
        x-=fan*poleRay.x*clamp(.9*p.y,.0,1.);
        x+=lean*beam(poleRay.x,.48)*sin(seed*.62-p.y*3.8+T*.53);
        x+=(.065*M+.041*STRIKE+.09*front)*sin(3.*p.y+seed+.33*DRIVE);
        float a=1.83*x-.32*DRIVE+seed*.59;
        float billow=.24*sin(a)+.126*sin(2.2*a+.85*cos(a+t)+t);
        float fold=.07*sin(6.*x+1.39*seed+t*1.7+.55*sin(15.*x+t));
        float hair=noise2(vec2(43.*x+.74*sin(9.*x-t)-SHIMMER,seed+t*.8));
        float frequency=.49+.42*sin(1.9*x+.4*z+.32*t);
        float strand=past(frequency,z*.72);
        float lip=.55+foldDepth*.39+billow+fold*(1.+.84*M)+.083*strand-.12*front
            +(.084*B+.055*K)*sin(2.7*x+z*5.+t);
        float oval=length(poleRay*vec2(.62,1.));
        float braid=.54+.24*sin(.65*seed+.53*T)+.11*throwOut;
        float field=p.y*depth-lip-.014*hair;
        float overhead=braid-oval+.061*sin(5.2*x-.47*T)+.071*fold;
        field=mix(field,overhead,sat(fan*.91+.24*charge));
        float d=field/(.8+.45*strand+.23*B);
        // Leave an open eye around the pole where the overlapping curtains turn back.
        float eye=.23+.104*throwOut+.046*sin(.73*seed+.39*T);
        fade*=mix(1.,smoothstep(eye-.12,eye+.17,oval),charge);
        float height=exp(-max(.0,d)*(2.94+1.3*z-.72*strand))*smoothstep(-.045,.066,d);
        float filament=noise2(vec2(163.*x-1.26*SHIMMER,5.*z+t+hair*.49));
        float ray=.21+.68*sq(hair)+(.43+.83*H+1.12*S)*sq(filament);
        float crest=beam(d,.011+.008*strand);
        vec3 green=mix(vec3(.006,.76,.51),vec3(.34,1.,.26),.5+.43*sin(a+3.*z+.61*t));
        vec3 tip=mix(vec3(.027,.18,.65),vec3(.49,.038,.33),smoothstep(.16,.51,d));
        green=mix(green,vec3(.11,.51,.97),.67*sq(foldDepth));
        vec3 silk=mix(green,tip,smoothstep(.01,.37,d));
        float arc=.56+.47*sq(cos(4.2*x-1.17*t+z*5.))+.4*strand;
        float surge=front;
        float knot=beam(sin(x*3.9+.55*seed+T),.42);
        float arcLight=beam(d-.092-.037*sin(13.*x-.71*T),.018+.01*H);
        sky+=fade*vec3(.21,.82,.97)*(knot*arcLight*(.043+.24*S)+front*crest*.4);
        silk=mix(silk,vec3(.79,.14,.37),.38*sq(knot)*smoothstep(.18,.52,d));
        // Curtain folds carry separate charged particles up the field lines.
        float curtain=plait(5.*x+.11*seed,16.*d+.21*hair,3.*x-T);
        float spray=inlay(vec2(45.*x+4.*d,11.*d-.6*SHIMMER),.21*seed);
        sky+=opal(.38*seed+.71*d+.13*hair)*fade*height*(curtain*.28+spray*.42)*(.49+strand+front);
        sky+=fade*arc*(silk*height*ray*(.265+.13*surge)+green*crest*(.13+.23*hair+.087*STRIKE));
    }
    vec2 arch=poleRay*vec2(.65,1.);
    float angle=atan(arch.y,arch.x+1.e-6);
    float ring=length(arch)-.25-.26*throwOut-.034*sin(7.*angle+.73*T);
    float laces=beam(sin(13.*angle+5.*ring-.71*SHIMMER),.19+.17*H);
    sky+=opal(.42+.11*sin(2.*angle))*charge*
        (beam(ring,.017)*(.21+.42*laces)+beam(ring,.12)*(.13+laces*(.46+.52*NWTONE)));
    return sky;
}
vec3 paint(vec2 p){
    p=turn(.054*sin(.34*T))*p;
    p.x+=.23*sin(.229*DRIVE);
    float h=p.y+.23+.094*sin(.31*T)+.14*NWBUILD-.092*NWBREAK;
    float ripple=.0,crest=.0,glaze=.0;
    vec2 q=vec2(p.x,abs(h));
    if(h<0.){
        float water=1./(.091-h);
        vec2 lake=vec2(p.x*water*5.,water*16.+3.7*DRIVE);
        ripple=.72*noise2(lake)+.28*noise2(lake*2.7+SHIMMER)-.5;
        // Water normals roll the reflection outward from each downbeat.
        float range=length(vec2(p.x*water,water-3.21));
        float impact=range-.14-3.61*AGE;
        float shell=exp(-2.08*AGE)*beam(impact,.28);
        float phase=12.*range-2.5*DRIVE+.63*ripple;
        float chop=sin(phase)*(.014+.043*B+.025*STRIKE);
        float swell=range-.24-4.2*(1.-NWDROP);
        float rebound=beam(swell,.43)*smoothstep(.0,.29,NWDROP);
        ripple+=shell*.31*cos(6.1*impact)+chop+.39*rebound*sin(5.3*swell);
        shell+=rebound;
        crest=shell*(.31+.56*sq(cos(phase)));
        glaze=sq(sq(sat(.47+1.23*ripple)))*beam(p.x-.19*sin(.31*T),.43);
        q.y*=1.21+.37*ripple;
        q.x+=ripple*(.14+.17*B)*min(.8,-h*2.);
        q.y+=ripple*(.035+.081*H);
    }
    vec3 c=curtains(q);
    for(int j=0;j<3;j++){
        float z=float(j);
        float x=q.x+(.029+.045*z*z)*DRIVE;
        float ridge=.131+.196*abs(sin(x*1.55+1.7*z))+.323*(fbm(vec2(5.*x,5.2*z))-.54)-.095*z;
        ridge*=.37+.83*smoothstep(.25,1.41,abs(q.x));
        float stone=ridge-q.y;
        vec3 rock=vec3(.022,.059,.102)*exp(-1.03*z);
        float snow=beam(stone,.018)*sq(noise2(vec2((x-q.y*.51)*59.,q.y*11.)));
        c=mix(c,rock+vec3(.18,.34,.47)*snow,smoothstep(.0,pixel(),stone));
    }
    // Low headlands overtake the horizon and break up the reflection.
    for(int i=0;i<4;i++){
        float run=.52*DRIVE;
        float lane=float(i)-fract(run);
        float seed=floor(run)+float(i);
        float depth=.48+lane*.66;
        float x=q.x*depth+.25*sin(seed*2.38);
        float coast=abs(x)-.74-.35*hash(vec2(seed,11.));
        float hilly=(.11+.37*noise2(vec2(x*5.,seed*9.)))*smoothstep(.0,.94,coast);
        float pine=x*28.+.12*seed;
        float sapling=hash(vec2(floor(pine),seed));
        float treeline=.133*sq(sapling)*(1.-smoothstep(.0,.46,abs(fract(pine)-.5)));
        hilly+=treeline*smoothstep(.1,.44,coast);
        float line=q.y*depth-hilly;
        float opacity=smoothstep(-.43,.34,lane)*(1.-smoothstep(2.,3.,lane))*smoothstep(.0,.27,coast);
        c=mix(c,vec3(.003,.014,.031)+vec3(.038,.21,.22)*beam(line,.014),opacity*(1.-smoothstep(-.008,.006,line)));
    }
    if(h<0.){
        c*=.49+.64*ripple;
        c+=vec3(.127,.71,.84)*(crest*(.21+.17*H)+glaze*(.35+.84*S));
    }else{
        // A gliding meteor only catches the light on the upper arc.
        float sweep=.22*SHIMMER;
        float seed=floor(sweep);
        vec2 head=vec2((fract(sweep)-.5)*4.4,.91+.44*hash(vec2(seed,5.)));
        vec2 m=turn(.24)*(p-vec2(.0,-.18))-head;
        float trail=beam(m.y,.003+.003*H)*beam(m.x,.27)*smoothstep(-.74,-.18,m.x);
        c+=vec3(.51,.84,1.)*sq(sin(PI*fract(sweep)))*(.29+1.17*S)*
            (trail*(1.-smoothstep(-.07,.01,m.x))+beam(length(m),.017));
    }
    return c+vec3(.035,.108,.138)*beam(h,.014);
}
`,
        // 5. Hyperspace
        `// Exponential flight through a cloud. Trails follow the local bend of the flight path.
vec3 paint(vec2 p){
    float t=.36*T;
    vec2 focus=vec2(.39*sin(t*1.21),.27*cos(t*1.43));
    p-=focus;
    // Two receding flight paths open independently. A complex square folds their
    // star fields together without a join along the median.
    float part=smoothstep(.06,.91,NWBUILD);
    float sling=sin(PI*NWDROP)*smoothstep(.0,.18,NWDROP);
    float separation=.46*part+.34*sling+.11*(1.-NWBREAK)*sq(sin(.36*GLIDE));
    float span=.71*tanh(separation*1.67);
    p+=focus*(span*.48);
    float roll=.76*sin(.53*GLIDE)+.27*NWTONE;
    vec2 lens=turn(roll)*p;
    float rad=length(lens);
    vec2 parabola=vec2(lens.x*lens.x-lens.y*lens.y-span*span,2.*lens.x*lens.y);
    vec2 joined=parabola/max(.17,rad+span*.53);
    float bifurcate=smoothstep(.045,.35,span);
    vec2 tunnel=mix(lens,joined,bifurcate);
    vec2 bridge=vec2(max(.0,abs(lens.x)-span),lens.y-.062*sin(6.*lens.x+T)*bifurcate);
    p=turn(-roll)*tunnel;
    float r=max(length(p),.0004);
    float logR=log(.053+r);
    float shock=beam(r-.074-2.93*AGE,.105+.14*AGE)*exp(-AGE*2.63);
    float lag=sat(.35*r);
    float torque=past(.34,lag);
    float bend=.19*sin(r*1.5+t)+.106*M*sin(2.*logR-t)+.24*logR*sin(.39*T);
    bend+=.53*bifurcate*lens.x*sin(.62*GLIDE)+.38*sling*logR;
    bend+=.11*(torque-.33)*sin(3.1*r-t)+.046*shock;
    bend+=.039*STRIKE*sin(2.8*logR+.41*T);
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
    float frontWake=beam(r-.069-2.9*AGE,.019+.094*AGE)*exp(-AGE*2.67);
    c+=jets*(.21+.53*turbulence)*shock;
    c+=vec3(.53,.84,1.)*frontWake*(.09+.36*sq(gas));
    // Broad rolling fronts peel away, carrying bright grains in the near field.
    float travel=RUSH*.88+.31*sin(.63*RUSH);
    for(int i=0;i<5;i++){
        float dz=float(i)-fract(travel), seed=float(i)+floor(travel);
        float z=exp(.89*dz-.31);
        vec2 off=.42*vec2(cos(seed*.84+t),sin(seed*.97-t));
        vec2 inside=mix(lens,tunnel,smoothstep(-.18,1.92,dz));
        vec2 q=turn(.37*seed+.11*T-roll)*(inside*z*.76+off);
        q.y+=.14*q.x*sin(t+seed);
        float x=length(q);
        if(x>2.54)continue;
        float warp=noise2(q*2.+seed);
        float freq=past(.13+.77*hash(vec2(seed,18.)),dz*.23);
        float cloud=x-.93+.37*(warp-.51)+.12*freq;
        float gasCloud=noise2(q*6.+2.4*warp+seed);
        float opacity=smoothstep(-.95,.45,dz)*(1.-smoothstep(2.7,4.,dz));
        float wisps=beam(cloud+.17*gasCloud,.05+.19*warp)*sq(gasCloud);
        float stream=beam(cloud+.21*gasCloud,.012)*sq(warp);
        float fade=opacity*(1.-smoothstep(1.7,2.54,x));
        vec3 front=mix(ice,vec3(1.,.18,.047),.5+.5*sin(seed*2.12+q.y));
        c+=fade*front*(wisps*(.44+.66*B)+stream*(.14+.48*H));
        float spool=atan(q.y,q.x+.0001)/TAU;
        float windings=plait(12.*spool+.32*seed,9.*cloud+.57*gasCloud,SHIMMER);
        c+=opal(.23*seed+.15*x)*fade*windings*beam(cloud+.12*gasCloud,.14)*(.34+freq);
        c+=fade*vec3(.61,.79,1.)*stars(q+seed,12.)*(.28+freq+.53*STRIKE);
    }
    // Two successive pairs of massive particles shear the surrounding starlight.
    float rush=RUSH*.53;
    for(int j=0;j<2;j++){
        float lane=float(j), q=lane-fract(rush);
        float id=lane+floor(rush);
        float head=exp(-1.67*q-.59);
        float phase=1.67*id-.77*T+1.06*logR+.32*sin(r*2.+T);
        vec2 jet=turn(phase)*dir;
        float gap=.069+.037*M;
        float tail=smoothstep(-1.15,-.05,logR-log(head+.053));
        tail*=1.-smoothstep(-.031,.11,r-head);
        float x=jet.y*(.33+r);
        float y=r-head;
        float flare=beam(length(vec2(x,y)),.012+.02*head);
        float trail=beam(x,gap*(.15+r*.35));
        float seam=beam(abs(x)-gap*.39,.006+.004*H);
        float fall=smoothstep(-.97,-.39,q)*(1.-smoothstep(.63,.98,q));
        vec3 energy=mix(vec3(.068,.78,1.13),vec3(1.22,.25,.083),smoothstep(-.9,.9,jet.x));
        c+=energy*fall*(tail*(.55*trail+.25*seam)*(.62+torque)+flare*(1.2+.74*B));
        c+=vec3(1.,.91,.75)*fall*(flare*1.6+beam(x,.117)*beam(y,.008)*(.28+.87*S));
    }
    for(int j=0;j<7;j++){
        float layer=float(j);
        float lanes=63.+21.*layer;
        float sector=lanes*a/TAU+layer*.371;
        float id=mod(floor(sector),lanes);
        vec2 seed=vec2(id,layer+5.);
        float n=hash(seed);
        float q=hash(seed+21.4);
        float speed=.51+.085*layer+.48*n;
        float s=fract((RUSH+.26*sin(.47*RUSH))*speed*.253+q);
        float head=exp(4.58*s-3.14);
        float trail=head*(.171+.18*B+.24*K+.24*M*n+.21*shock+.12*STRIKE);
        float x=TAU*(fract(sector)-.2-.6*n)/lanes*r;
        float y=r-head;
        float w=max(.41*pixel(),(.00093+.00234*n+.0013*H+.0011*S)*(.47+r));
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
        c+=gain*(color*(1.64*streak+.25*halo)+vec3(.87,.93,1.)*(1.13*star+glint*(.32+2.7*S)));
    }
    c+=vec3(.44,.75,1.)*beam(r,.056+.017*K)*1.9;
    c+=vec3(.31,.45,.98)*beam(p.y,.0049)*beam(p.x,.36)*(.44+.58*STRIKE);
    float bridgeRay=beam(length(bridge),.011+.014*NWTONE);
    float track=beam(sin(8.3*lens.x-3.6*GLIDE),.41);
    c+=opal(.51+.19*sin(lens.x*5.))*bridgeRay*bifurcate*(.21+.57*track+1.06*sling);
    return c;
}
`,
        // 6. Prism Tunnel
        `// Hexagonal ribs. Reflecting bevels separate the smoked glass wall panels.
vec3 prismLight(float h){
    return .021+.96*pow(.5+.5*cos(TAU*(h+vec3(.0,.665,.335))),vec3(2.2));
}
vec2 centerLine(float z){
    return vec2(.52*sin(z*.291),.43*cos(z*.228+.5));
}
// A bass pressure wave compresses successive rings. The six faces flex in pairs.
vec2 prismSlice(float k,float z,vec2 p){
    float shock=beam(z-10.9+19.4*AGE,1.87)*exp(-1.79*AGE);
    float strike=sin(.52*k+.32*T);
    float twist=.174*k+.42*strike+.082*M*sin(k+.63*T)+.24*T;
    twist+=.041*STRIKE*strike+.108*shock;
    vec2 q=turn(twist)*p;
    float aperture=.068*cos(1.31*k+.45*T)+.091*shock;
    aperture+=.21*beam(z-12.*NWDROP,1.61)*smoothstep(.0,.25,NWDROP);
    q*=1.+aperture;
    q*=1.+vec2(1.,-1.)*(.088+.057*M)*sin(.87*k-.74*T);
    return q;
}
// Interleaved trihedral shutters separate the six mirror faces. The rotating
// triangular cross-section becomes a rounded bore in a musical break.
float sectionRadius(vec2 q,float z){
    float a=q.x,b=-.5*q.x+.8660254*q.y,c=-.5*q.x-.8660254*q.y;
    float upper=max(a,max(b,c)),lower=-min(a,min(b,c));
    float peel=beam(z-12.*NWDROP,1.82)*smoothstep(.0,.24,NWDROP);
    float hinge=(.41*NWBUILD+.18*NWTONE+.26*peel);
    float pair=.5+.5*sin(.51*z-.48*GLIDE);
    float dt=max(upper*(1.-hinge*pair),lower*(1.-hinge*(1.-pair)));
    return mix(dt,length(q)*.94,.92*NWBREAK);
}
vec3 paint(vec2 p){
    // Intersect the actual twisted bore before shading in panel coordinates.
    float t=.32*T,fly=2.21*RUSH+.45*sin(.76*RUSH);
    vec2 origin=centerLine(fly);
    vec2 aim=(centerLine(fly+5.)-origin)*.55;
    vec2 ray=turn(.32*sin(.32*T))*p+aim;
    ray*=1.-.045*exp(-3.9*AGE)*sin(13.*AGE);
    float radius=.94+.069*B+.007*K;
    float prior=-radius,count=fly;
    vec2 prev=vec2(.0),hit=prev;
    for(int i=1;i<=13;i++){
        float k=floor(fly)+float(i),z=k-fly;
        vec2 q=prismSlice(k,z,origin+ray*(.317*z)-centerLine(k));
        float d=sectionRadius(q,z)-radius;
        float u=sat(-prior/max(.001,d-prior));
        hit=mix(prev,q,u);
        count=mix(max(fly,k-1.),k,u);
        if(d>=.0)break;
        prior=d;
        prev=q;
    }
    // Continue the furthest section analytically into its vanishing point.
    if(count-fly>11.){
        float k=fly+11.;
        vec2 q=prismSlice(k,11.,origin+ray*3.487-centerLine(k));
        float rho=sectionRadius(q,11.)/radius;
        float tail=-log(clamp(rho,.003,1.));
        float join=smoothstep(11.,12.,count-fly);
        hit=mix(hit,turn(tail*.86)*q,join);
        count=mix(count,k+tail*6.8,join);
    }
    float depth=(count-fly)*.23;
    float sector=atan(hit.y,hit.x+1e-7)*3./PI;
    float angle=(fract(sector+.5)-.5)*PI/3.;
    float side=mod(floor(sector+.5),6.);
    float u=tan(angle)*.8660254;
    float ring=floor(count);
    float offset=.33*NWBUILD*sin(PI*side+.68*ring-.55*T);
    float v=fract(count);
    v+=offset*sq(sin(PI*v))*(1.-abs(2.*u));
    float edgeDist=.5-abs(u);
    float heard=past((side+.5)/6.,sat(.24*depth+.02));
    float level=.79+.26*heard;
    float echo=exp(-1.59*AGE)*beam(depth-3.25+6.6*AGE,.48);
    float hue=.047*T+.26*depth+.13*sin(t+.41*depth)+.064*mod(side,2.);
    vec3 color=prismLight(hue);
    vec3 other=prismLight(hue+.152);
    float reflection=.5+.5*cos(9.*u+1.3*sin(t+side)+v*.74+.28*ring);
    float shard=abs(v-.5-.56*u*sign(mod(side,2.)-.5));
    float glint=pow(reflection,10.);
    // Hinged mirror facets redirect the strip light as the note rises.
    float lift=.19*heard+.087*STRIKE+.079*echo;
    float pane=v-.55+lift;
    float cut=.5*abs(u)+.12*abs(u*2.-.35);
    float blade=pane+cut;
    float hinge=(.61+.39*cos(.86*ring+.92*side-.74*GLIDE))*NWBUILD;
    blade-=.19*hinge*sign(u);
    float facetSide=sign(blade);
    float mirror=.5+.5*cos(7.3*u+side+2.13*facetSide+5.6*pane-1.23*SHIMMER);
    vec3 c=(.014+.056*reflection+.052*glint)*color;
    c+=other*(.034+.18*sq(mirror))*(.66+.57*heard);
    c+=vec3(.89,.94,1.)*beam(blade,.012)*(.08+sq(sq(mirror))*(.37+.69*H));
    c+=color*.11*beam(abs(blade)-.044,.012);
    c+=other*(.044*beam(shard,.15)+.087*beam(shard,.017))*(.32+M);
    c+=other*(.12*beam(edgeDist,.123)+.37*beam(edgeDist,.019));
    // Split the mirrored facets into inset prisms and chaser strips.
    vec2 cutCell=vec2(10.*u,7.*count+side);
    float seamLine=etch(cutCell.x+cutCell.y,.025)+etch(cutCell.x-cutCell.y,.023);
    c+=opal(hue+.29+v*.18)*(.36*inlay(cutCell,.54*T)+seamLine*(.074+.39*glint))*
        (1.-smoothstep(1.18,3.4,depth))*(.66+heard+echo);
    float rail=.104+.077*B+.022*K;
    float bar=min(v,1.-v);
    float aa=min(.084,.003+pixel()*depth*depth*1.8);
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
    float sweep=.52+.32*sin(side*1.05+ring*.87-SHIMMER);
    float lamps=beam(sin(PI*17.*u),.24+.27*H)*beam(v-.51+lift,.023+aa);
    lamps*=.31+1.47*beam(u+.5-sweep,.13);
    c+=vec3(.89,.96,1.)*lamps*(.42+.69*heard+.77*S);
    float iris=beam(depth-.46-2.64*NWDROP,.37)*smoothstep(.0,.23,NWDROP);
    float shutter=abs(v-.5)+.62*abs(u)-.257-.24*iris;
    c=mix(c,color*.064,.66*(1.-smoothstep(-.022,.02,shutter))*hinge);
    c+=opal(hue+.17)*beam(shutter,.017+aa*.6)*(hinge*.83+.55*iris);
    float corner=beam(edgeDist,.037)*beam(bar,.11);
    c+=vec3(1.)*corner*(.47+.88*H+1.43*STRIKE);
    c*=(1.-smoothstep(2.8,6.41,depth))*(.82+.29*heard+.62*echo);
    c+=vec3(.63,.84,1.)*smoothstep(4.24,7.3,depth)*(.95+.59*B);
    return c;
}
`,
        // 7. Jellyfish
        `// Each pulse narrows the bell and launches a wave down the oral arms.
vec3 medusa(vec2 p,float id,float depth){
    float t=.76*DRIVE+id;
    float frame=1.-smoothstep(1.28,1.85,abs(p.x));
    frame*=1.-smoothstep(1.69,2.14,-p.y);
    frame*=1.-smoothstep(.81,1.37,p.y);
    if(frame<=.0)return vec3(.0);
    float kick=exp(-3.77*AGE)*sin(11.5*AGE);
    float pump=.5-.5*cos(2.16*t+id+.64*sin(.81*t+id));
    float inhale=.54*pump+.37*B+.24*K+.41*kick;
    float view=.16+.23*sin(.55*t+id)+.057*STRIKE;
    p.y-=.05*sin(t+id);
    float gather=smoothstep(.12,.94,NWBUILD);
    float jet=smoothstep(.0,.19,NWDROP)*max(.0,sin(PI*NWDROP));
    float width=.568-.117*inhale+.123*NWBREAK-.082*gather+.129*jet;
    float height=.461+.111*inhale-.094*NWBREAK+.073*gather-.092*jet;
    p.y-=.11*pump+.054*B+.071*kick;
    vec2 q=p/vec2(width,height);
    float r=length(vec2(q.x,max(.0,q.y)));
    float x=asin(clamp(q.x,-1.,1.));
    float skirt=.087*sin(x*12.+.41*sin(4.*x+t)+t)+.05*cos(4.*x+t*1.5);
    float lens=sqrt(max(.0,1.-sq(q.x)));
    float rippleAudio=past(.19+.58*abs(q.x),sat(.24*max(.0,-p.y)));
    skirt+=.044*(M+.71*STRIKE)*sin(7.*x-2.21*t);
    float rim=q.y-skirt+(view+.066*rippleAudio)*lens;
    vec3 cyan=vec3(.031,.69,1.);
    vec3 lilac=mix(vec3(.51,.19,1.),vec3(.99,.13,.36),.5+.5*sin(3.4*id));
    vec3 pearl=vec3(.59,1.,.99);
    vec3 c=cyan*.048*beam(r,.94)*beam(q.y-.59,.68);
    c+=lilac*.15*beam(length(vec2(q.x*1.14,q.y-.12)),.46);
    if(q.y<.4&&abs(p.x)<1.62){
        float cap=1.-smoothstep(.245,.4,q.y);
        float z=max(.0,-p.y+.057);
        float flow=.15*sin(4.*z-2.36*t)+.053*sin(8.*z-1.36*t);
        float pulse=exp(-AGE*1.49)*beam(z-1.81*AGE,.19);
        float backbeat=past(.35,sat(z*.52));
        flow+=(.087*backbeat+.07*STRIKE)*sin(z*7.3-t);
        float stream=p.x-z*flow*(1.+M*.41);
        int hairs=depth>1.67?8:18;
        for(int j=0;j<hairs;j++){
            float i=float(j),k=hash(vec2(i,id+31.));
            float lane=sin(i*2.4);
            float inject=past(.23+.69*k,sat(z*.67));
            float phase=z*(5.+4.1*k)-1.61*t+i*2.4;
            float spread=(.87-.23*z)+.23*pulse+.12*backbeat;
            spread+=z*(.32*NWBREAK-.35*gather+.49*jet);
            phase+=.93*gather*sin(3.*z-t)+1.4*jet*lane;
            float path=lane*width*spread+z*(.065+.064*inject+.077*pulse)*sin(phase);
            float strand=stream-path-.023*sin(2.21*phase+2.6*z);
            float d=length(vec2(strand,max(.0,p.y-.046)));
            float taper=cap*(i<8.?1.:1.-smoothstep(1.36,1.67,depth))*(1.-smoothstep(.45+.41*k,1.6+.45*k,z));
            float thick=.0018+.0028*k+.0014*H;
            float shine=.5+.5*cos(16.*z+i*4.-2.79*SHIMMER);
            float light=beam(d,thick)*(.25+shine*.34+.94*pulse)+.119*beam(d,thick*4.);
            float carry=beam(z-.91*fract(.42*SHIMMER+k),.039)*beam(d,thick*2.9);
            light+=carry*(.47+.92*H)*smoothstep(.02,.21,z)*(1.-smoothstep(.62,.91,z));
            c+=mix(cyan,lilac,k)*taper*(.28+.7*k)*light;
            c+=pearl*beam(d,.005)*pow(shine,17.)*taper*(.34+.88*S);
        }
        for(int j=0;j<5;j++){
            float k=float(j);
            float u=7.3*z+sin(14.*z-t+k)-1.74*t+k*2.23;
            float curl=.088*sin(u)+.024*sin(3.*u+T);
            float y=stream-(k-2.)*(.081+.082*jet-.044*gather)-curl;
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
        float backEdge=q.y-abs(view)*lens+.042*sin(12.*x-t);
        c+=pearl*beam(backEdge,.033)*lens*(.21+.31*H);
        float shell=(1.-smoothstep(1.07,1.24,r))*smoothstep(-.43,-.27,q.y);
        float skin=1.-smoothstep(.984,1.012,r);
        float top=smoothstep(-.044,.038,rim);
        float azimuth=atan(q.x,sqrt(max(.001,1.-sq(r))));
        float veins=12.*azimuth+.61*sin(5.*q.y+2.*azimuth+t)+.38*M*sin(7.*q.y-t);
        float rib=beam(sin(veins),.16+.11*H);
        float fiber=beam(sin(4.*veins+1.81*cos(6.*q.y+t)),.18);
        float bulb=beam(length(vec2(q.x*1.1,q.y-.2)),.52);
        float heart=.5+.5*cos(8.*x+t);
        float organ=beam(q.y-.19-.19*heart-.113*kick,.095)*beam(x,.58);
        float energy=beam(q.y-.92+2.28*AGE,.123)*exp(-2.32*AGE);
        float canal=beam(sin(6.*azimuth+.51*cos(5.*q.y-t)),.131);
        float inner=beam(length(vec2(q.x,q.y-.31))-.18-.084*M,.047);
        float folds=.5+.5*sin(2.*veins);
        vec3 hood=mix(lilac,cyan,smoothstep(.0,.91,q.y));
        vec3 flesh=hood*(.071+.111*folds+.28*sq(r)+.15*bulb);
        flesh+=vec3(.69,.093,.32)*organ*(.47+folds+.87*STRIKE);
        flesh+=cyan*((.094+.56*energy)*canal+.25*energy);
        flesh+=vec3(1.,.51,.31)*inner*sq(heart)*(.34+.86*STRIKE);
        flesh+=pearl*(.17*rib+.083*fiber)*(.24+.81*sq(r));
        vec3 normal=vec3(q.x,max(.0,q.y),sqrt(max(.0,1.-r*r)));
        vec3 key=normalize(vec3(-.43+.26*sin(t),.63,.69));
        float glint=pow(sat(dot(normal,key)),28.);
        float caustic=beam(sin(12.*azimuth+1.36*cos(11.*q.y-1.86*t)+.67*sin(21.*q.x+T)),.23);
        flesh+=pearl*glint*(.56+.45*caustic+.51*H);
        flesh+=hood*caustic*sq(normal.z)*(.38+.52*STRIKE);
        float bells=plait(3.*q.y,veins/PI+.48*sin(3.*q.y),T+2.*x);
        float eggs=inlay(vec2(veins*1.27,11.*q.y+.41*folds),.19*T);
        flesh+=opal(.72+.43*azimuth+.13*q.y)*(bells*.42+eggs*.77)*(.44+energy+organ)*normal.z;
        flesh*=.67+.34*sat(dot(normal,key))+.31*r;
        float speck=stars(q-.041*vec2(sin(t),t),23.)*1.51;
        flesh+=pearl*(speck+.28*beam(r-.89,.035))*smoothstep(.25,.91,r);
        c*=1.-.45*skin*top;
        c+=flesh*skin*top;
        c+=pearl*shell*top*(.49*beam(r-.99,.016)+.33*beam(r-.969,.043));
        c+=skin*shell*(lilac*.54*beam(rim,.13)+pearl*beam(rim,.024)*(.32+.74*sq(folds)+.46*S));
    }
    // Capsules leave the bell in staggered bursts and drift down the wake.
    if(NWDROP>.001&&depth<2.04){
        float cascade=(1.-NWDROP);
        vec2 plumeCoord=vec2(p.x,p.y+.21+.54*cascade);
        float sweep=atan(plumeCoord.y,plumeCoord.x+1e-7);
        float sector=18.*sweep/TAU+.12*SHIMMER;
        float n=hash(vec2(mod(floor(sector),18.),id));
        float castOut=smoothstep(.043*n,.97,cascade)*(.52+.47*n);
        float signal=mix(.19+.09*n,.23+castOut,smoothstep(.0,.083,NWDROP));
        float radial=length(plumeCoord);
        vec2 globule=vec2((fract(sector)-.5)*radial*.349,radial-signal);
        float spark=beam(length(globule),.008+.012*n+.005*NWTONE);
        float halo=beam(length(globule),.057);
        float visible=smoothstep(.0,.34,NWDROP)*(1.-smoothstep(.73,1.,cascade));
        c+=opal(.74+.24*n)*(.94*spark+.19*halo)*visible*(1.-smoothstep(1.57,2.04,depth));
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
    // Swim through the shoal, passing alternate bells on either side.
    float flight=GLIDE*.174+.08*sin(.81*GLIDE);
    float currentWave=.39*GLIDE+.12*RUSH;
    float recoil=exp(-3.6*AGE)*sin(9.4*AGE);
    vec2 drift=vec2(.23*sin(t*1.33),.11*cos(t*1.71)-.041*recoil);
    float burst=smoothstep(.0,.18,NWDROP)*sin(PI*NWDROP);
    float current=.35*sin(currentWave+.31*T);
    p=turn(.12*sin(t*.78)+NWBUILD*current)*p;
    for(int j=4;j>=0;j--){
        float seed=float(j)+floor(flight),lane=float(j)-fract(flight);
        float z=.93+.82*lane;
        float n=hash(vec2(5.,seed));
        float side=1.-2.*mod(seed,2.);
        vec2 pos=vec2(side*(.47+.31*n),.14+.32*sin(seed*7.4+t*.87));
        pos+=drift+vec2(.12*sin(seed+t),.088*sin(1.68*T+seed));
        // The shoal forms a rising column, then the two ranks bank away.
        float gathering=NWBUILD*(.65+.32*sin(.9*seed+t));
        pos.x-=side*gathering*.45;
        pos.x+=side*burst*.43;
        pos.y+=(n-.5)*.52*gathering+.23*burst;
        float bank=side*(.46*gathering-.57*burst);
        vec2 q=turn(.32*sin(seed*3.14+.37*T)-side*.2+bank)*(p*z-pos);
        float transmission=smoothstep(.13,.54,z)*(1.-smoothstep(2.9,4.22,z));
        float glass=length((q-vec2(.0,.088))*vec2(1.87,1.91));
        float mask=(1.-smoothstep(.83,1.,glass))*smoothstep(-.23,.05,q.y);
        c*=1.-.65*mask*transmission;
        c+=medusa(q,seed,z)*transmission*min(1.14,1.31/z);
        vec2 plankton=p*z+seed*4.+vec2(-.06*T,-.093*T);
        c+=vec3(.31,.82,.91)*stars(plankton,8.3)*transmission*.64;
        // Rising air catches a bright crescent toward the illuminated surface.
        vec2 air=(p*z-vec2(.067*sin(t*2.+seed),.19*T+.11*SHIMMER))*3.8+seed;
        vec2 tile=floor(air);
        float choose=hash(tile+21.);
        if(choose>.76){
            vec2 bubble=fract(air)-.25-.5*vec2(hash(tile-8.),hash(tile+3.));
            float radius=.019+.095*sq(hash(tile+17.))+.012*H;
            float dist=length(bubble);
            float shine=beam(length(bubble-radius*vec2(-.48,.63)),.018);
            float line=beam(dist-radius,.008)*( .44+.42*bubble.y/max(radius,dist));
            float visibility=transmission*smoothstep(.76,.94,choose)*(.42+.56*H+.57*S);
            c+=vec3(.57,.89,1.)*(line+.93*shine)*visibility;
        }
    }
    return c;
}
`,
        // 8. Double Helix
        `// Analytic cylinders and spheres permit the two chains to occlude each other.
float yaw, lensScale, winding, waveCenter, tension;
float unbind(float x){
    float distanceToWave=abs(x)-waveCenter;
    return beam(distanceToWave,.32+.43*NWTONE)*tension;
}
// The replication fork travels with the midrange. A kick briefly opens adjacent bonds.
float forkAt(float x){
    float travel=.98*sin(.78*DRIVE)+.38*sin(.51*T);
    float burst=beam(abs(x)-2.26*AGE,.29)*exp(-1.72*AGE);
    float mouth=beam(x-travel,.31+.28*M+.22*NWBUILD);
    return sat((mouth*(.41+.49*M+.28*STRIKE)+.76*burst)*(1.-.84*NWBREAK)+.86*unbind(x));
}
float axisHeight(float x){
    float bend=.34*NWBUILD*sin(1.74*x-.59*GLIDE)+.23*unbind(x)*sin(3.*x+.48*T);
    return .157*sin(2.4*x+.68*T)+.081*sin(4.4*x-.84*DRIVE)*M+bend;
}
float coil(float x){
    return winding*x+1.91*DRIVE+.46*sin(2.8*x-.73*T)+.13*STRIKE*sin(4.*x+.42*T)+.78*unbind(x);
}
vec3 molecule(float x,float side){
    float twist=coil(x);
    float radius=.322+.081*B+.037*K+.043*M*cos(4.*x-T)+.189*forkAt(x);
    float axis=axisHeight(x);
    float z=max(.18,lensScale+yaw*x);
    return vec3(vec2(x,axis+side*radius*cos(twist))/z,side*radius*sin(twist));
}
void bond(inout vec4 surface,inout vec3 halo,vec2 p,vec3 a,vec3 b,float radius,vec3 pigment,float impulse){
    vec3 axis=b-a;
    float f=sat(dot(p-a.xy,axis.xy)/max(.000001,dot(axis.xy,axis.xy)));
    vec3 center=mix(a,b,f);
    vec2 v=p-center.xy;
    float r=radius*(1.+.44*center.z)*max(.07,(1.-yaw*center.x)/lensScale);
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
    float white=pow(sat(dot(normal,normalize(key+vec3(.0,.0,1.)))),34.);
    float rim=pow(sat(dot(normal,vec3(.86,-.32,.38))),14.);
    float fresnel=sq(1.-normal.z);
    vec3 c=pigment*(.082+.82*light+.76*fresnel+.163*impulse)+vec3(.79,.9,1.)*white*glisten*1.32;
    c+=pigment*beam(normal.y+.64,.133)*.52+vec3(.89,.94,1.)*fresnel*.34;
    c+=vec3(.34,.65,.98)*rim*(.67+.52*H);
    c*=.83+center.z*.98;
    float coverage=1.-smoothstep(r-.67*pixel(),r+.67*pixel(),d);
    surface=vec4(mix(surface.rgb,c,coverage),depth);
}
vec3 paint(vec2 p){
    // The ladder winds into a tight coil. A travelling fork unwinds both ends.
    tension=smoothstep(.0,.22,NWDROP);
    waveCenter=(1.-NWDROP)*2.78;
    winding=4.42+1.18*NWBUILD-1.37*NWBREAK-.87*tension*sin(PI*NWDROP);
    float portrait=smoothstep(.0,.91,res.y/res.x-.8);
    p=turn(-.24-.27*sin(.28*T)-portrait*1.06-.094*sin(.52*DRIVE))*p;
    yaw=.55+.29*sin(.38*T+.42*sin(.21*DRIVE));
    yaw=mix(yaw,.16,NWBREAK);
    yaw=mix(yaw,.84,.69*NWBUILD);
    float focus=.18*sin(.53*T);
    p.y-=focus;
    vec2 cloud=p+vec2(.048*T,.076*sin(.47*T));
    float mist=fbm(cloud*2.08);
    vec3 c=mix(vec3(.029,.16,.33),vec3(.39,.029,.123),sat(.5+.51*sin(p.x+T*.36)))*sq(mist);
    c+=vec3(.83,.72,1.)*(.48*stars(cloud,9.)+.52*stars(p-.036*T,21.));
    c+=vec3(.023,.084,.126)*beam(p.y-.16*sin(2.*p.x-.19*T),.42);
    // Follow the helix lengthwise. Successive rungs converge into the distance.
    vec2 vanishing=vec2(1./yaw,.0);
    vec2 ray=p-vanishing;
    float run=DRIVE*.26+RUSH*.42;
    for(int j=0;j<4;j++){
        float seed=floor(run)+float(j);
        float z=float(j)-fract(run);
        vec2 dust=ray*exp(.59*z-.72)+seed+vec2(.0,.06*SHIMMER);
        c+=vec3(.51,.81,.99)*stars(dust,11.)*smoothstep(-1.,.45,z)*(1.-smoothstep(2.,3.,z))*.91;
    }
    c+=vec3(.11,.47,.79)*beam(length(ray),.17)*.58;
    float invZ=1.-yaw*p.x;
    if(invZ<=.081)return c;
    vec3 fog=c;
    vec2 screen=p;
    lensScale=.91+.126*sin(.32*T)+.035*sin(11.*AGE)*exp(-3.5*AGE);
    p*=lensScale/invZ;
    if(abs(p.y)>1.66)return c;
    float scroll=.16*DRIVE+.33*GLIDE+.071*sin(1.4*DRIVE);
    float spacing=.124;
    float at=floor((p.x+scroll)/spacing);
    vec3 rose=vec3(1.,.046,.195);
    vec3 teal=vec3(.013,.71,.96);
    // Ionized gas streams off both chains. The bass wave travels along the axis.
    float shock=beam(abs(p.x)-1.94*AGE,.26)*exp(-AGE);
    float spin=coil(p.x);
    float y=p.y-axisHeight(p.x);
    float openAtRay=forkAt(p.x);
    for(int j=0;j<6;j++){
        float f=float(j)/5.;
        float az=spin+.72*f+.06*sin(T-5.3*p.x+2.*f);
        float rail=(.372+.19*f+.073*B+.067*shock+.16*openAtRay+.026*M*cos(3.*az))*cos(az);
        float nearSide=.43+.31*sin(az);
        float trail=beam(y-rail,.006+.005*f);
        float other=beam(y+rail,.006+.005*f);
        float glint=.5+.5*cos(2.*az-T+3.*f);
        float glow=(.116+.096*glint+.24*shock)*(1.-.81*f);
        c+=glow*(rose*nearSide*(trail+.16*beam(y-rail,.075))
            +teal*(1.-nearSide)*(other+.16*beam(y+rail,.075)));
    }
    c+=vec3(.42,.58,1.)*(shock+.42*openAtRay)*beam(y,.16)*.32;
    // Two paired tracing ions ride the opening like a moving clasp.
    float tracer=unbind(p.x);
    float race=sin(8.6*p.x-2.36*SHIMMER);
    float sep=(.123+.23*tracer)*race;
    float ions=beam(abs(y)-abs(sep),.012+.009*NWTONE);
    c+=opal(.38+.26*race)*tracer*(.56*ions+.19*beam(y,.22));
    if(abs(y)>.94)return mix(fog,c,smoothstep(.15,.53,invZ));
    vec4 surface=vec4(c,-1.5);
    vec3 halo=vec3(.0);
    vec3 first=molecule((at-2.)*spacing-scroll,1.);
    vec3 second=molecule((at-2.)*spacing-scroll,-1.);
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
        float split=forkAt(x);
        float pivot=.5+.053*sin(8.*x-T)+.041*STRIKE;
        vec3 mid=mix(a,b,pivot-.28*split);
        vec3 tip=mix(a,b,pivot+.28*split);
        float spark=sq(sq(.5+.5*cos(11.*x-4.62*SHIMMER)))*split;
        vec3 ion=mix(vec3(.96,.62,.19),vec3(.58,.96,1.),spark);
        // Two charged particles separate and run along the paired bonds.
        float cursor=.12+.37*(.5+.5*sin(2.7*SHIMMER+.76*idx));
        vec3 ionPos=mix(a,mid,cursor*1.87);
        vec3 negPos=mix(b,tip,cursor*1.87);
        halo+=opal(.36*seq+.19*x)*(.58+charge+spark)*
            (beam(length(screen-ionPos.xy),.011)+beam(length(screen-negPos.xy),.011));
        bond(surface,halo,screen,a,mid,thickness,mix(base,rose,.31),light);
        bond(surface,halo,screen,tip,b,thickness,mix(base,teal,.27),light);
        float size=.018+.01*charge+.01*H+.012*spark;
        bond(surface,halo,screen,mid,mid,size,ion,light+spark);
        if(split>.023){
            bond(surface,halo,screen,tip,tip,size,ion,light+spark);
            vec2 local=vec2(screen.x-mid.x,screen.y-clamp(screen.y,min(mid.y,tip.y),max(mid.y,tip.y)));
            local.x+=split*.012*sin(69.*screen.y-6.*SHIMMER+x);
            halo+=vec3(.19,.67,1.)*beam(length(local),.003+.006*H)*spark*(.56+1.38*S);
        }
        bond(surface,halo,screen,first,a,.022,rose,light);
        bond(surface,halo,screen,second,b,.022,teal,light);
        float bead=.041+.01*charge+.008*ripple+.007*split;
        bond(surface,halo,screen,a,a,bead,rose,light);
        bond(surface,halo,screen,b,b,bead,teal,light);
        first=a;second=b;
    }
    float clear=smoothstep(.15,.53,invZ);
    return mix(fog,surface.rgb+halo,clear);
}
`,
        // 9. Crystal Garden
        `// A drifting camera threads a geode. The near crystals hide the more distant rows.
vec3 paint(vec2 p){
    float travel=GLIDE*.74+RUSH*.37, aa=pixel();
    float heave=sin(.57*travel);
    float fold=smoothstep(.08,.91,NWBUILD)*(1.-.57*NWBREAK);
    float spin=.34*sin(.49*GLIDE+.21*T);
    float accent=sin(PI*sat(AGE*3.3))*exp(-3.*AGE);
    vec2 v=turn(.21*sin(T*.39)+.083*heave)*p+vec2(.31*sin(T*.43),.14*cos(T*.74));
    v.y+=.066*accent;
    vec2 sky=v*.76+vec2(.02*T,0.);
    float mist=fbm(2.*sky+vec2(0.,-.085*T));
    float shafts=noise2(vec2(8.*v.x-3.*v.y-T*.25,T*.11));
    vec3 c=space(sky)+mix(vec3(.19,.013,.24),vec3(.026,.37,.52),mist)*(.28+shafts)*beam(length(v),.92);
    c+=vec3(.48,.71,1.)*beam(length(v),.32)*(.4+.61*M);
    for(int i=6;i>=0;i--){
        float row=floor(travel)+float(i), z=float(i)+1.-fract(travel);
        float fade=smoothstep(.14,.65,z)*(1.-smoothstep(5.3,7.,z));
        // Delayed low bins lift each tier. A second crest races toward the camera.
        float bass=past(.075,.39-.054*z);
        float swell=beam(z-6.74+14.4*AGE,.81)*exp(-1.3*AGE);
        float pressure=.67*bass+.33*B+.39*swell;
        vec2 route=vec2(.48*sin(.74*row),.19*cos(.71*row));
        // As the music builds the two banks corkscrew into a crystal vault.
        // A travelling fracture frees double-terminated prisms on the drop.
        float split=beam(z-7.12*sq(NWDROP),1.34)*smoothstep(.0,.36,NWDROP);
        float orbit=spin+(.21+.67*fold)*sin(.77*row+.26*DRIVE);
        orbit+=.64*fold*cos(PI*row)+.47*split;
        vec2 q=turn(orbit-.19*heave)*(v*z-route);
        float side=q.y>0.?1.:-1.;
        float cant=(.19+.11*M)*sin(.73*row+.22*T+side*1.6);
        cant+=.047*side*(STRIKE+pressure);
        float g=(1.13+.18*sin(row))*(q.x+cant*abs(q.y))+row*3.17+side*4.;
        float rnd=hash(vec2(floor(g),row+side)), id=hash(vec2(row,floor(g)));
        float echo=past(.09+.83*rnd,z*.13);
        float lift=smoothstep(.3,2.9,abs(q.x));
        float release=smoothstep(.17,.83,NWDROP+.48*split)*(.54+.46*rnd);
        float tip=.87+1.41*id+.21*side-.46*lift-.19*echo-.46*pressure-.062*K;
        float treble=past(.74+.25*rnd,.02+.054*z);
        tip=max(.21,tip+.21*sin(1.13*T+17.*rnd)+.22*NWBREAK-.23*fold+.31*split);
        float base=.81+.74*id+2.12*sq(1.-release);
        float splitY=abs(q.y)-tip-base;
        float y=abs(q.y)-tip;
        float w=.153+.118*rnd+.045*M+.019*STRIKE;
        float x=(fract(g)-.5)*.746;
        x+=clamp(.33*y,0.,.52)*(.116*id-.061);
        float h=abs(x)-w, cut=abs(x)-.52*y;
        float crown=abs(x)+.57*splitY;
        float gap=(.14+.34*NWTONE)*release;
        float back=abs(x)-.52*(splitY-gap);
        float separated=max(h,min(max(cut,crown),back));
        float d=mix(max(h,cut),separated,smoothstep(.014,.38,release));
        float frost=sat(.54+.43*sin(rnd*8.+.39*T)+.12*side);
        vec3 tint=mix(vec3(.34,.067,.59),vec3(.013,.83,.94),frost);
        float star=pow(.5+.5*sin(21.*id+SHIMMER*2.8),5.)*(.42+treble+1.35*S);
        // Detached seed crystals refract the same wave just beyond the point.
        vec2 bud=vec2(x-.045*sin(id*40.+SHIMMER),y+.077+.12*treble+.11*swell);
        float point=abs(bud.x)+.46*abs(bud.y);
        float chip=.013+.034*treble+.017*S;
        vec3 seed=mix(tint,vec3(.83,1.,1.3),.19+.61*step(0.,bud.x*bud.y));
        c+=fade*smoothstep(.36,.89,id)*seed*(beam(point-chip,.006)+.51*beam(point,chip));
        float spark=beam(length(vec2(x,y)),.034)+.42*(beam(x,.006)*beam(y,.18)+beam(y,.006)*beam(x,.18));
        c+=fade*(star*spark*vec3(.82,1.,1.31)+.12*tint*beam(length(vec2(x,y)),.27));
        float blur=aa*z;
        c*=1.-.24*beam(d-.018,.064)*fade;
        if(d>blur)continue;
        float axis=x/w-.27*sin(8.*id+.57*T);
        float cap=y-2.74*w+.64*abs(x);
        float breakPlane=abs(splitY+.47*w)+.45*abs(x);
        float hinge=smoothstep(-.29,.14,splitY)*release;
        cap=mix(cap,abs(splitY)-2.2*w+.64*abs(x),hinge);
        float facet=step(.0,axis)+.49*step(.52,abs(axis))+.39*step(0.,cap);
        float shine=.5+.5*cos(4.6*facet+19.*rnd-.94*T);
        float plane=sign(axis)*(.46+.32*step(.52,abs(axis)));
        vec3 normal=normalize(vec3(plane,-.72*side*step(cap,0.)-.13*cant,.67));
        vec3 ref=reflect(normalize(vec3(v,1.72)),normal);
        float fire=beam(ref.x+.28*ref.y-.54*sin(.68*T+id),.069);
        float banding=beam(y-.12-.52*swell,.089)*(.14+.62*swell);
        float grain=beam(fract(9.1*y+1.42*abs(axis))-.5,.063);
        grain*=1.-smoothstep(.019,.053,blur);
        float flash=beam(sin(.79*y-1.11*DRIVE-3.14*id),.081+.09*M);
        float seam=beam(d,.008)+beam(cap,.012)+.72*beam(axis,.042);
        vec3 gem=tint*(.037+.45*sq(shine)+.21*flash+.067*grain);
        gem+=mix(tint,vec3(.95,.83,.54),.43)*(.53*fire+banding);
        gem+=vec3(.95,.68,.43)*beam(axis+.15-.28*ref.y,.044)*(.22+treble*fire);
        gem*=.71+.29*sat(normal.z+ref.y*.44);
        gem+=vec3(.61,.91,1.)*(seam*(.29+.41*echo)+.85*pow(shine,12.)*step(cap,0.)+.32*flash*shine);
        gem+=vec3(.38,.045,.25)*beam(y-.56,.33)*(.45+echo);
        gem+=vec3(.56,.88,1.27)*beam(1.2*axis+.32*y-.81*sin(T*.61+21.*rnd),.071)*(.17+.4*shine);
        float cleavage=etch(13.*y+4.*abs(axis)+.72*ref.y,.041);
        float fireline=etch(9.*axis-5.*y+.1*SHIMMER,.034);
        gem+=opal(.39*id+.25*ref.x+.24*y)*(cleavage*.43+fireline*.24)*(.41+.93*shine+.32*echo);
        gem+=opal(.18*row+.61*axis)*release*(beam(breakPlane,.069)+.57*beam(splitY-gap,.06));
        gem*=.94-.49*smoothstep(.26,1.93,y);
        c=mix(c,gem+.15*c,fade*(1.-smoothstep(-blur,blur,d)));
    }
    return c+vec3(.58,.9,1.)*stars(v-vec2(.015,.12)*SHIMMER,11.)*(.53+H);
}
`,
        // 10. Lava Lamp
        `// Pass between suspended pools of wax. Every droplet contributes its gradient to the meniscus.
vec3 paint(vec2 p){
    float travel=.42*DRIVE+.093*T, aa=pixel();
    float whirl=smoothstep(.07,.93,NWBUILD);
    float calm=smoothstep(.1,.88,NWBREAK);
    vec2 v=turn(.21*cos(.29*T))*p+vec2(.31*cos(.33*T),.17*sin(.65*T));
    vec3 direction=normalize(vec3(v,1.83));
    vec3 c=vec3(.036,.003,.063)+vec3(.154,.007,.142)*beam(length(v),.97);
    c+=vec3(.78,.108,.006)*beam(v.y+.64,.42)*beam(v.x,.86);
    for(int i=3;i>=0;i--){
        float z=float(i)+1.-fract(travel),row=floor(travel)+float(i);
        float fade=smoothstep(.26+.19*whirl,.81+.17*whirl,z)*(1.-smoothstep(3.,4.,z));
        float rise=sin(PI*sat(AGE*2.1))*exp(-1.21*AGE);
        float press=.61*past(.085,.152*z)+.39*B;
        float tug=.65*past(.43,.137*z)+.35*M;
        vec2 uv=v*(z*.81);
        uv+=vec2(.12*sin(uv.y*2.9+.81*T+row),.11*sin(uv.x*2.-.66*T));
        // Evaluate closest approach in each moving ellipsoid's own coordinates.
        // The transverse derivatives of this potential shape the air-wax interface.
        vec3 field=vec3(0.);
        vec3 sight=vec3(uv/max(.15,z),1.49);
        float twist=.24*sin(row+T*.52)+.25*(tug-.35)+.052*STRIKE;
        float eject=beam(z-4.3*NWDROP,.92)*smoothstep(.0,.33,NWDROP);
        float orbit=cos(row*PI)*(.57*GLIDE+.38*T);
        float gather=sat(whirl+.34*NWDROP);
        for(int j=0;j<7;j++){
            float n=float(j),seed=hash(vec2(row,n));
            float t=seed*TAU+T*(.41+.16*seed);
            float ang=2.4*n+.84*row+.39*sin(t)+twist;
            float wobble=sin(t*1.56+row);
            float wobbleZ=.34*sin(t+.67*n+row);
            vec2 center=vec2(cos(ang),sin(ang))*(.82+.69*seed+.23*cos(.66*t+row));
            center.y+=.54*sin(t*1.4+n)+(.21*rise+.14*press)*(.53+.47*seed);
            // Opposed currents gather the wax into a rotating torus. On release
            // alternating lobes pull apart, lifting drops out of the liquid.
            float arc=n*(TAU/7.)+orbit+.13*sin(2.*t+row);
            vec2 ring=vec2(cos(arc),sin(arc));
            float lift=sin(2.*arc+.58*row);
            vec2 funnel=ring*(1.018+.107*lift+.124*seed);
            funnel.y*=.78+.146*sin(.61*T+row);
            funnel=turn(.56*sin(.41*GLIDE+row))*funnel;
            center=mix(center,funnel,.93*gather);
            center+=eject*(.57*ring+.26*vec2(-ring.y,ring.x)*cos(PI*n));
            center.y+=calm*.35*sin(.51*GLIDE+seed*TAU);
            wobbleZ+=.37*gather*lift+.24*eject*cos(n*PI);
            center*=1.08-.11*press+.073*K;
            float size=.116+.238*sq(.5+.5*sin(2.3*n+row))+.067*press+.027*K;
            size*=.83+.37*past(.044+.91*seed,z*.215)+.13*cos(1.63*t);
            size=mix(size,.187+.063*seed+.026*tug,gather)*(1.-.23*eject+.083*calm);
            float squeeze=.15*wobble+.18*rise+.069*STRIKE+.12*calm-.17*eject;
            vec3 aspect=vec3(1.+squeeze,.94-.72*squeeze,1.2);
            vec3 pos=vec3(center,z*1.49+wobbleZ)*aspect;
            vec3 ray=sight*aspect;
            vec3 q=ray*max(.0,dot(ray,pos)/dot(ray,ray))-pos;
            float f=1./(.002+dot(q,q));
            field+=size*size*f*vec3(1.,q.xy*aspect.xy*f);
        }
        float m=field.x;
        c+=fade*vec3(.21,.019,.011)*beam(m-1.,.32);
        if(m>.68){
            float d=(1.-m)/max(2.*length(field.yz),.45);
            vec3 N=normalize(vec3(field.yz/max(1.,m*m),.21+1.82*sqrt(max(0.,m-1.))));
            vec2 q=uv+.21*N.xy;
            q+=.21*sin(q.yx*3.1+vec2(.55,-.4)*T);
            q+=.165*vec2(tug,-press)*sin(4.8*q.yx+vec2(.67,-.81)*T);
            float flow=.67*noise2(q*2.2+vec2(row,-.26*T))+.33*noise2(q*6.-T*.31);
            float veins=beam(sin(16.*flow+q.y*5.+T*.76),.14+.2*M+.11*STRIKE);
            float heat=sat(1.27*flow-.23*uv.y-.21+.19*M);
            vec3 mat=mix(vec3(.71,.004,.13),vec3(2.,.75,.018),heat*sqrt(N.z));
            mat+=vec3(.53,.17,.009)*veins*N.z;
            vec3 ref=reflect(direction*vec3(1.,1.,-1.),N);
            float caustic=beam(sin(4.2*q.x+2.3*q.y+8.*flow-.97*T),.089+.091*H);
            mat*=.68+.23*N.z+.21*heat;
            mat+=vec3(.68,.25,.021)*caustic*sq(N.z)*(.37+rise);
            mat+=vec3(.42,.051,.047)*beam(d+.045,.019)*(.47+.53*press);
            mat+=vec3(1.5,.63,.29)*pow(max(0.,dot(ref,normalize(vec3(-.67,.82,.27)))),19.);
            float stripe=beam(ref.x+.41+.19*ref.y,.046)*smoothstep(.09,.48,ref.y);
            mat+=vec3(1.43,.71,.54)*stripe;
            mat+=vec3(1.41,.64,.32)*beam(ref.y+.81,.039)*beam(ref.x-.17,.29);
            mat+=vec3(.67,.22,.067)*beam(N.z-.24,.076)*(.46+.46*press);
            mat+=vec3(.79,.45,.3)*beam(ref.x+.24,.018)*smoothstep(.1,.72,ref.y);
            mat+=vec3(.78,.061,.33)*sq(1.-N.z)+vec3(.51,.25,.02)*beam(ref.y+.66,.17);
            mat+=vec3(1.,.43,.23)*beam(d,.008+.006*H)*(.72+.73*S);
            // Convection currents follow the surface normal through each merge.
            float oil=plait(1.43*q.x+.34*ref.z,4.7*q.y+1.72*sin(2.4*q.x+ref.y),T*.81);
            float eddy=beam(sin((8.+4.*NWTONE)*length(q)-2.12*SHIMMER+2.*flow),.14);
            mat+=vec3(.68,.16,.078)*eddy*(.22*gather+.81*eject)*N.z;
            mat+=opal(.53+.42*N.x+.18*q.y)*oil*sq(N.z)*(.44+rise+.45*M);
            mat=mix(mat,mat.bgr*.53+vec3(.16,.004,.117),smoothstep(1.36,4.34,z));
            c=mix(c,mat,fade*(1.-smoothstep(-aa*z,aa*z,d)));
        }
        vec2 q=uv*3.9-vec2(0.,SHIMMER*.38);
        float rnd=hash(floor(q)+row);
        vec2 f=fract(q)-.31-.38*vec2(rnd,hash(floor(q)));
        float fizz=past(.75+.24*rnd,.19*z);
        float radius=.024+.066*sq(rnd)+.053*fizz+.021*S;
        f.x+=.044*sin(SHIMMER*2.8+12.*rnd);
        float bubble=beam(length(f)-radius,.016)*sat(.42-.46*f.y/radius)+.75*beam(length(f+vec2(.03,-.052)),.033);
        c*=1.-.31*fade*smoothstep(.63,.97,rnd)*(1.-smoothstep(.63*radius,radius,length(f)));
        c+=vec3(.99,.61,.26)*bubble*smoothstep(.63,.97,rnd)*(.41+H+1.4*S)*fade;
    }
    return c;
}
`,
        // 11. Arc Reactor
        `// Look down a live induction bore. Moving irises occlude the copper rails behind them.
float spoke(float a,float n){return abs(fract(a*n/TAU+.5)-.5);}
vec3 paint(vec2 p){
    float travel=RUSH*.83+.22*GLIDE, aa=pixel();
    float recoil=sin(PI*sat(AGE*3.))*exp(-1.7*AGE);
    float flight=.11*sin(.69*travel);
    vec2 v=turn(.2*sin(T*.39)+flight)*p+vec2(.26*sin(.48*T),.18*cos(.54*T));
    v*=1.-.073*recoil;
    float r=length(v),a=atan(v.y,v.x+.000001);
    vec3 ice=vec3(.039,.81,1.44),hot=vec3(1.2,.34,.046),steel=vec3(.26,.4,.53);
    float depth=1.72/max(.125,r), zrail=depth+travel;
    float rail=spoke(a+.15*zrail,24.);
    float scan=beam(fract(zrail*.48+SHIMMER*.39)-.5,.088);
    float sweep=beam(depth-1.12-11.3*AGE,.61)*exp(-2.*AGE);
    float rib=beam(rail-.31,.043);
    vec3 c=steel*(.085+.38*rib+.17*scan);
    c+=mix(ice,hot,step(.15,rail))*(.15+scan+sweep)*beam(rail,.072);
    c+=hot*beam(rail-.18,.022)*(.22+H)*scan;
    c+=ice*(.26*beam(r,.55)+.67*beam(r,.192));
    float flux=fbm(v*11.+vec2(T,0.));
    c+=vec3(.71,1.,1.3)*beam(r,.073+.035*B+.035*K)*(.4+3.*flux);
    for(int i=6;i>=0;i--){
        float row=floor(travel)+float(i),z=float(i)+1.-fract(travel);
        // The fore and aft lips project separately. Sequential pistons open at the kick front.
        float thrust=beam(z-6.45+14.1*AGE,.96)*exp(-1.23*AGE);
        float pump=past(.097,.061*z);
        float snare=past(.46,.041*z);
        float trip=beam(z-7.3*NWDROP,1.19)*smoothstep(.0,.29,NWDROP);
        float engage=smoothstep(.04,.88,NWBUILD)*(.73+.27*sin(.88*T+row));
        float yaw=(.139+.139*engage)*sin(.77*row+.32*T);
        float depthHere=(z+.103*(pump-.39)+.152*thrust)/max(.5,1.+yaw*v.x);
        vec2 axis=vec2(.23*sin(.77*row),.17*cos(.6*row));
        vec2 q=v*depthHere+axis;
        float rad=length(q),ang=atan(q.y,q.x+.000001);
        if(rad<.29||rad>2.65)continue;
        float phase=ang+.39*row+(.35*DRIVE+.11*snare+.044*STRIKE)*cos(PI*row);
        // A three-jaw magnetic chuck closes between the rotors. The surge trips
        // successive locks, retracting the jaws and exposing hot induction rails.
        float jaw=spoke(ang-.46*GLIDE+.57*row+.49*trip,3.);
        float mask=1.-smoothstep(.14,.36,jaw);
        float reach=(.12+.36*engage)*(1.-.87*trip)*(1.-.71*NWBREAK);
        float piston=mask*reach;
        float echo=past(2.*spoke(phase,1.),.124*z);
        float aperture=.93+.133*sin(.96*T+row)-.125*B-.148*pump+.174*thrust-.063*K;
        aperture=clamp(aperture+.21*NWBREAK+.29*trip-.56*piston,.46,1.21);
        float blade=spoke(phase+.79*rad+.23*M,11.);
        float inner=aperture+(.32+.114*snare)*blade;
        float farRad=length(q+(.096+.077*snare)*v);
        float thickness=max(inner-farRad,rad-inner);
        float shutter=beam(farRad-inner,.013);
        float plate=max(inner-rad,rad-1.42);
        float key=pow(.5+.5*cos(ang*4.+.79*T),4.);
        float f=beam(blade-.43,.052);
        float ribs=beam(fract((rad-inner)*38.)-.5,.166);
        float hotEdge=beam(blade-.39,.041)*beam(rad-inner-.17,.073);
        float vane=beam(blade-.22,.016)*beam(rad-1.28,.129);
        float notch=beam(rad-1.33,.023)*beam(blade-.31,.073);
        vec3 metal=steel*(.14+.31*key+f*(.26+key)+.24*beam(plate,.021));
        metal+=ice*(.31+.58*echo)*beam(plate,.011);
        metal*=1.-.69*vane;
        metal*=.66+.34*smoothstep(.13,.32,blade)+.069*ribs;
        metal+=mix(steel,ice,echo)*beam(blade-.047,.018)*(.32+.56*snare);
        metal+=hot*hotEdge*(.58+.8*S);
        metal+=hot*notch*(.72+.92*echo);
        metal+=steel*(.46+.37*key)*beam(rad-1.36,.012);
        metal+=ice*(.39+.8*H+.67*S)*beam(rad-inner-.073,.017)*smoothstep(.1,.16,blade);
        float coil=spoke(ang-.21*T+.22*row,14.);
        float cap=1.596+.089*(echo-.47)+.078*thrust;
        float block=max(abs(rad-cap)-.16,.59*(coil-.37));
        float wire=spoke(ang-.21*T+.22*row,112.);
        float gleam=beam(rad-cap-.064,.036)+.6*beam(rad-cap+.106,.033);
        vec3 copper=hot*(.18+gleam+.43*key)*(.18+.85*beam(wire-.33,.115));
        copper+=vec3(1.,.81,.54)*gleam*beam(wire,.054)+steel*beam(block,.015);
        float tick=spoke(phase,98.);
        float peaks=.156*echo+.079*past(.75+.24*spoke(phase,2.)*2.,.06*z);
        float meter=max(.17*(tick-.23),abs(rad-1.82-peaks)-peaks);
        float keyHead=beam(rad-1.82-2.*peaks,.014)*beam(tick,.084);
        float d=min(min(plate,block),meter);
        vec3 rotor=block<plate?copper:metal;
        if(meter<min(plate,block))rotor=mix(hot,ice,echo)*(.39+echo);
        vec2 pulseRail=vec2(phase*88./TAU,(rad-inner)*18.);
        rotor+=opal(.18*row+.41*rad)*inlay(pulseRail,.38*SHIMMER)*(.67+echo+thrust);
        rotor+=ice*.45*etch(pulseRail.x*.25,.051)*etch(pulseRail.y*.5,.13);
        float fade=(1.-smoothstep(5.,7.,z))*smoothstep(.11,.51,z);
        float jawD=max(max(.72-.71*piston-rad,rad-1.21),jaw-.188);
        float strip=beam(jaw-.124,.014);
        float grooves=etch(rad*18.+.2*trip,.067);
        float head=beam(rad-.75+.71*piston,.023);
        vec3 ram=steel*(.15+.34*key+.24*grooves+.46*beam(jawD,.018));
        ram+=hot*strip*(.32+snare+.77*trip)+ice*head*(.63+NWTONE);
        ram+=opal(.15*row+.64*rad)*beam(jaw,.041)*grooves;
        c=mix(c,ram,fade*sat(engage+trip)*(1.-smoothstep(-aa*z,aa*z,jawD)));
        vec3 lip=steel*(.086+.24*ribs+.36*key)+ice*(.42+.68*thrust)*shutter;
        lip+=ice*beam(blade-.36,.031)*(.21+.49*echo);
        c=mix(c,lip,fade*(1.-smoothstep(-aa*z,aa*z,thickness)));
        c=mix(c,rotor*(1.-.086*z),fade*(1.-smoothstep(-aa*z,aa*z,d)));
        c+=fade*(hot*(.43+S)*keyHead+ice*(.151+.46*thrust)*beam(rad-inner,.029));
        float crackle=.018*sin(ang*37.+T*5.)+.028*sin(ang*13.-T*3.);
        float arc=beam(rad-aperture+.054+crackle*(1.+M),.008+.015*STRIKE);
        c+=fade*hot*trip*beam(jaw-.16,.018)*beam(rad-.88,.47);
        c+=fade*vec3(.45,.89,1.)*thrust*beam(rad-aperture+.034,.069);
        c+=fade*ice*(.134*beam(rad-inner,.083)+arc*(.33+.71*M+.4*P)+.132*beam(rad-1.41,.036));
    }
    return c+ice*beam(v.y,.005+.005*H)*beam(v.x,.5)*(.24+.31*P);
}
`,
        // 12. Torus Knot
        `// Find both projected turns of a trefoil, then resolve their depth at the tube surfaces.
vec3 braidPoint(float u,float phase,vec2 tilt,float lens,out vec2 tangent,out vec2 curvature){
    vec2 dir=vec2(cos(u),sin(u));
    float a=1.5*u+phase;
    // The trefoil relaxes towards a cable ring, then ties itself again.
    float lobe=.209+.024*M-.106*NWBREAK+.019*NWBUILD;
    float r=.538+.047*B+.024*K+lobe*cos(a);
    float z=.38*sin(a);
    tangent=vec2(-dir.y,dir.x)*r-1.5*lobe*sin(a)*dir+.57*cos(a)*tilt;
    curvature=-(r+2.25*lobe*cos(a))*dir-3.*lobe*sin(a)*vec2(-dir.y,dir.x)-2.25*z*tilt;
    // Differentiate the perspective divide too, so the closest-point solver
    // follows the foreshortened strand around the front and rear crossings.
    float w=1.-lens*z, dw=-lens*.57*cos(a), ddw=2.25*lens*z;
    vec2 projected=(r*dir+z*tilt)/w;
    tangent=(tangent-projected*dw)/w;
    curvature=(curvature-projected*ddw-2.*dw*tangent)/w;
    return vec3(projected,z);
}
// The projected trefoils move through the camera plane in sequence.
vec3 weave(vec3 bg,vec2 p,float id,float depth,float aa){
    float hand=cos(PI*id), lens=.49/(1.+.54*depth);
    float surge=beam(depth-.21-8.8*AGE,.47)*exp(-1.3*AGE);
    float tension=past(.077,.16*depth);
    float release=beam(depth-4.15*NWDROP,.74)*smoothstep(.0,.36,NWDROP);
    float weaveOpen=sat(.67*NWBUILD+.76*release);
    float cant=past(.44,.11*depth);
    p+=.064*vec2(sin(.83*id),cos(.63*id));
    p=turn(.91*id+(.17*(cant-.42)+.69*release+.38*NWBREAK)*hand)*p;
    p*=1.05-.12*tension-.104*surge;

    vec2 v=turn(.26*DRIVE*hand)*p;
    v.y*=1.06+.14*sin(T*.48+id)+.071*STRIKE;
    vec2 tilt=.222*vec2(sin(T*.63+id),cos(T*.51-id));
    float phase=.51*T+id+.21*cant,a=atan(v.y,v.x+.000001),r=length(v);
    if(r>1.34)return bg;
    vec3 front=vec3(0.),rear=vec3(0.);
    float top=-2.,mask=0.,rearMask=0.;
    float occlusion=0.,caster=-2.;
    for(int j=0;j<2;j++){
        float u=a+float(j)*TAU;
        vec2 tanDir,curvature;
        for(int k=0;k<3;k++){
            vec3 ctr=braidPoint(u,phase,tilt,lens,tanDir,curvature);
            float speed=dot(tanDir,tanDir);
            float denom=max(.47*speed,speed-dot(v-ctr.xy,curvature));
            u+=clamp(dot(v-ctr.xy,tanDir)/denom,-.36,.36);
        }
        vec3 center=braidPoint(u,phase,tilt,lens,tanDir,curvature);
        vec2 d=v-center.xy;
        // A wave travels along both turns. Its crest widens the braid and lights the ferrule.
        float beat=beam(sin(.5*u-1.14*DRIVE+.74*id),.17);
        float pitch=.084+.748*(.5+.5*cos(u+.4*id));
        float spectrum=past(pitch,.151*depth);
        float wavelet=.5+.5*sin(2.*u-1.51*SHIMMER);
        float w=.071+.015*M+.007*K+.006*STRIKE+.008*sin(4.*u-T*2.)+.017*spectrum;
        w+=.017*beat+.018*surge*wavelet;
        w/=1.-lens*center.z;
        // Project two cable cores twisting around their common centerline.
        // Select the leading strand where their projected surfaces overlap.
        float spin=2.5*u-1.7*DRIVE+id;
        vec2 unit=vec2(-tanDir.y,tanDir.x)/max(length(tanDir),.0001);
        float apart=(.091+.019*NWTONE)*weaveOpen;
        float signWire=sin(spin)<0.?-1.:1.;
        float lateral=apart*cos(spin);
        float height=apart*sin(spin);
        float gap=abs(dot(d,unit)-signWire*lateral);
        float otherGap=abs(dot(d,unit)+signWire*lateral);
        if(gap>w*(1.-.43*weaveOpen) && otherGap<gap)signWire=-signWire;
        d-=unit*signWire*lateral;
        center.z+=signWire*height;
        w*=1.-.43*weaveOpen;
        float dist=length(d);
        vec3 hue=pal(.88+.45*sin(1.5*u-.38*T)+.082*cos(3.*u+phase));
        float falloff=(1.-smoothstep(.14,.28,dist))*smoothstep(.11,.24,r);
        bg+=hue*falloff*(.063*beam(dist-w,.059)+.13*beam(dist-w,.028));

        if(dist>w+aa){
            if(dist<w+.121){
                caster=center.z;
                occlusion=beam(dist-w,.039);
            }
            continue;
        }
        vec2 n=vec2(-tanDir.y,tanDir.x)/max(length(tanDir),.0001);
        float x=clamp(dot(d,n)/w,-1.,1.), z=sqrt(max(0.,1.-x*x));
        float phi=atan(x,z+.000001);
        float angle=phi+u*3.5-DRIVE*1.21+.65*(spectrum-.43)+.27*beat;
        float ridge=.18*sin(4.*angle);
        vec3 normal=normalize(vec3(n*sin(phi+ridge),cos(phi+ridge)));
        vec3 reflection=reflect(vec3(0.,0.,-1.),normal);
        hue=mix(hue,opal(.38*signWire+.21*id+.12*sin(u)),.4*weaveOpen);
        float strand=.5+.5*cos(angle*4.);
        float thread=beam(sin(angle*13.),.18+.16*H);
        float streak=beam(sin(3.*u-1.8*SHIMMER+angle+phi),.19);
        float runner=beam(sin(.5*u-SHIMMER*.95),.134+.067*H);
        float etched=beam(sin(u*47.+phi*2.+T*4.),.19);
        float spec=beam(reflection.x+.43*reflection.y+.3,.071)*smoothstep(.06,.79,reflection.y);
        float clasp=beam(sin(.5*u-1.14*DRIVE+.74*id)-.116,.034);
        vec3 coat=mix(hue,pal(.61+.28*sin(1.5*u-T*.38+angle)),strand);
        float diffuse=sat(.5+.5*dot(n*x,vec2(-.62,.78)));
        vec3 color=coat*(.089+.71*sq(strand)+.69*thread+.16*etched)*(.36+.85*diffuse);
        color+=mix(coat,vec3(1.),.48)*(.82*pow(strand,12.)+thread*.65)*streak*(.72+H+1.2*S);
        color+=vec3(.61,.91,1.)*(.42*beam(z-.25,.117)+.69*pow(diffuse,12.));
        color+=vec3(1.,.67,.38)*beam(strand-.92,.05)*beam(x+.31,.31);
        color+=vec3(.69,.89,1.)*runner*(.52+S)*(.25+strand);
        float braid=plait(4.*u/PI,9.*angle/PI,2.*phi+T);
        color+=opal(.29*strand+.33*id+.18*phi)*braid*(.37+.81*runner+.66*beat)*z;
        color*=.86+.84*center.z;
        vec3 polish=mix(vec3(.35,.46,.68),vec3(1.,.68,.24),wavelet);
        color+=mix(polish,vec3(.88,1.,1.23),.54)*spec*(.72+S);
        color+=polish*clasp*(.42+1.16*z)+coat*beat*(.22+.58*surge);
        color+=vec3(.39,.88,1.22)*surge*thread*(.51+wavelet);
        float cover=1.-smoothstep(w-aa,w+aa,dist);
        if(center.z+w*z>top){
            rear=front; rearMask=mask;
            top=center.z+w*z; front=color; mask=cover;
        }else{
            rear=color; rearMask=cover;
        }
    }
    front*=1.-.62*occlusion*smoothstep(.0,.33,caster-top);
    return mix(mix(bg,rear,rearMask),front,mask);
}

vec3 paint(vec2 p){
    float travel=.44*DRIVE+.091*T;
    vec2 v=turn(.21*cos(.31*T))*p+vec2(.256*sin(.56*T),.2*cos(.41*T));
    float mist=fbm(2.2*v+vec2(.12*T,-.06*T));
    vec3 c=space(v*.81)+vec3(.058,.124,.26)*sq(mist)+vec3(.173,.024,.16)*beam(length(v),.58);
    for(int j=3;j>=0;j--){
        float z=float(j)+1.-fract(travel), id=floor(travel)+float(j);
        float f=.73*z;
        float fade=smoothstep(.08,.37,z)*(1.-smoothstep(2.96,4.,z));
        c=mix(c,weave(c,v*f,id,z,pixel()*f),fade);
    }
    return c;
}
`,
        // 13. Spiral Galaxy
        `// Differential rotation carries the dust, clusters and young blue stars at different rates.
vec3 cluster(vec2 uv,float scale,float sparkle){
    vec2 g=uv*scale;
    g+=.31*sin(g.yx*.63+vec2(7.,3.));
    vec2 cell=floor(g);
    float seed=hash(cell+41.33);
    vec2 f=fract(g)-.184-.632*vec2(hash(cell+6.2),hash(cell-3.7));
    float size=.033+.054*seed*seed+.009*H;
    float d=length(f),fire=beam(d,size)+.086*beam(d,.24);
    float flash=smoothstep(.94,1.,seed)*sparkle;
    fire+=flash*(beam(f.x,.013)*beam(f.y,.17)+beam(f.y,.016)*beam(f.x,.23));
    vec3 c=mix(vec3(.29,.52,1.),vec3(1.,.72,.39),hash(cell*.32));
    float support=.479-max(abs(f.x-fract(g).x+.5),abs(f.y-fract(g).y+.5));
    fire*=1.-smoothstep(.48*support,support,d);
    return c*fire*sq(seed)*smoothstep(.21,.74,hash(cell-14.8))*(.72+.43*sin(seed*137.+SHIMMER*2.1)+.48*H+S);
}
// Intersect each tilted galactic plane. Near arms rush past before the far halo.
vec3 diskLight(vec2 p,float row,float z){
    float lift=smoothstep(.07,.89,NWBUILD);
    float lean=.71+.34*sin(.29*T+row)+.055*(M-.4)+.147*lift-.23*NWBREAK;

    vec2 sky=turn(-.28-.24*sin(T*.24)+.91*row)*p;
    vec2 disk=sky;
    float bend=cos(lean)-sky.y*sin(lean)*.59;
    if(bend<.096)return vec3(0.);
    disk=vec2(sky.x*cos(lean),sky.y)*z/bend;
    disk*=1./max(.51,1.+.077*B+.044*K);
    disk+=.098*vec2(sin(T*.34+row),cos(T*.31-row));
    // During a crescendo the galaxy forms a barred spiral. Two bright stellar
    // condensations circulate at the ends of the bar and launch a pair of jets.
    float split=.32*lift+.16*NWDROP;
    float turnBar=.59*GLIDE+.71*row;
    vec2 bar=turn(turnBar)*disk;
    float orbitX=abs(bar.x)-split;
    float core=length(vec2(orbitX,bar.y));
    float reach=length(bar);
    float quake=beam(reach-.094-1.96*(1.-NWDROP),.125)*smoothstep(.0,.36,NWDROP);
    float warp=beam(reach,.71)*lift;
    bar*=vec2(1.-.37*warp,1.+.73*warp);
    disk=turn(-turnBar)*bar;
    float r=length(disk),theta=atan(disk.y,disk.x+.000001);
    if(r>2.53)return vec3(0.);
    vec3 c=vec3(0.);
    // A wave propagates outward from the nucleus and bends the dust lanes in turn.
    float blast=beam(r-.058-2.48*AGE,.138)*exp(-1.69*AGE);
    float echo=past(.18+.5*sat(r*.65),sat(.62*r));
    float tide=past(.104,sat(.51*r));
    float sweep=(2.86+.77*lift-.42*NWBREAK)*log(.26+r)-.31*DRIVE+.91*row+.16*sin(T*.36+r*4.);
    sweep+=.48*quake;
    sweep+=.187*blast+.14*(tide-.36)+.069*STRIKE;
    vec2 armSpace=turn(sweep)*disk;
    float lane=fbm(armSpace*4.45+T*.033);
    vec2 points=turn(-.22*DRIVE)*disk*12.25+3.2;
    float knots=.57*noise2(points)+.3*noise2(points*2.13)+.13*noise2(points*4.3);
    vec2 filaments=turn(.14)*armSpace*6.1+vec2(.04*T,4.);
    float dust=.53*noise2(filaments)+.32*noise2(filaments*2.08)+.15*noise2(filaments*4.3);
    float spiral=theta+sweep+.63*(lane-.5);
    float mainArm=beam(sin(spiral*2.),.178+.142*M+.11*blast);
    float spur=beam(sin(3.*spiral+knots*1.73+.32+.27*STRIKE),.23);
    float arm=mainArm+.46*spur;
    float fade=exp(-1.17*r*r);
    float clumps=smoothstep(.19,.84,knots*.66+lane*.34);
    float density=fade*(.23+1.94*arm)*(.21+1.54*clumps)*(.68+.42*echo);
    vec3 azure=mix(vec3(.13,.18,.59),vec3(.36,.62,1.),knots);
    vec3 glow=mix(vec3(1.,.43,.16),azure,smoothstep(.17,.78,r));
    c+=glow*(.47*density+.05*fade);
    c+=vec3(.97,.32,.14)*blast*density*(.34+knots);
    c+=azure*beam(sin(spiral*2.+.39),.068)*fade*(.19+.45*tide);
    c+=vec3(.83,.043,.092)*density*smoothstep(.52,.88,knots)*(.94+1.6*M);
    vec2 orbit=turn(-.265*DRIVE-.23*sin(r*4.+T*.19)-.066*blast)*disk;
    c+=(cluster(orbit,39.,.48)+.79*cluster(orbit*1.06+7.5,83.,.23))*(.14+2.45*density);
    // Young star nurseries follow the spiral arms rather than the sky.
    vec2 nebula=orbit*(21.+5.*knots)+3.4*dust;
    float nursery=stars(nebula*.035,41.)+.65*stars(nebula*.028+11.,83.);
    c+=opal(.21*row+.31*r)*fade*(nursery*(.49+1.9*density)+
        .67*etch(.637*spiral+.28*dust,.042)*(.46+.65*tide));
    c+=vec3(.48,.23,.086)*exp(-4.8*r);
    float soot=smoothstep(.27,.68,dust)*beam(sin(spiral*2.+.69+1.26*(dust-.51)),.38);
    soot=max(soot,.83*smoothstep(.52,.84,dust)*fade);
    c*=1.-.92*soot*smoothstep(.105,.46,r);
    float heart=mix(length(disk*vec2(1.,.88)),core,smoothstep(.0,.22,split));
    float bridge=beam(bar.y,.037)*beam(orbitX,.17)*lift;
    c+=vec3(.91,.36,.071)*bridge*(.61+.87*knots);
    c+=opal(.31*row+.17*knots)*quake*(.17+.71*arm)*(.34+NWTONE);
    // Foreshortening puts the far plume behind the dark dust lane.
    vec2 origin=.098*vec2(sin(T*.34+row),cos(T*.31-row));
    float jetY=sky.y*z+origin.y*cos(lean);
    float jetX=sky.x*z+origin.x+.036*sin(7.*jetY+1.17*GLIDE)*abs(jetY);
    float jetRad=.014+abs(jetY)*(.046+.057*NWTONE);
    float jet=beam(jetX,jetRad)*beam(jetY,.56);
    float ribbon=beam(abs(jetX)-jetRad,.011)*beam(jetY,.48);
    float plume=sat(.42*lift+1.06*NWDROP)*smoothstep(.02,.19,abs(jetY));
    float knot=etch(4.8*abs(jetY)-1.14*DRIVE,.134);
    c+=vec3(.32,.61,1.27)*plume*(jet*(.38+.84*knot)+ribbon*.57)*(1.-.63*soot);
    c+=vec3(1.17,.68,.32)*beam(heart,.114+.029*B)*1.46;
    c+=vec3(1.4,1.2,.83)*beam(heart,.053+.035*K)*2.34;
    c+=vec3(1.,.61,.36)*beam(disk.y,.005+.011*H)*beam(disk.x,.46)*(.31+.45*P);
    return c*(1.-smoothstep(1.61,2.53,r))*smoothstep(.096,.26,bend);
}
// An unlit satellite crosses the near field. Its illuminated limb faces the nucleus.
vec3 satellite(vec3 under,vec2 v,float trip){
    float row=floor(trip),z=1.-fract(trip);
    float side=cos(row*PI);
    vec3 center=vec3(side*(.89+.24*sin(2.4*row)),.59*sin(3.89*row+.3*T),2.48*z);
    vec3 ray=normalize(vec3(v,1.43));
    float closeZ=dot(center,ray);
    if(closeZ<0.)return under;
    float radius=.292+.059*hash(vec2(row,7.));
    float delta=dot(center,center)-closeZ*closeZ;
    float d=sqrt(max(.0,delta))-radius;
    float fade=smoothstep(.08,.21,z)*(1.-smoothstep(.76,.994,z));
    float blur=pixel()*max(closeZ,.49)*.84;
    vec3 l=normalize(vec3(-center.xy,.38));
    vec3 n=(ray*(closeZ-sqrt(max(0.,radius*radius-delta)))-center)/radius;
    float sun=sat(dot(n,l));
    vec3 light=mix(vec3(.26,.49,.89),vec3(1.25,.54,.21),sun);
    float glancing=beam(d,.017+.014*H);
    vec3 air=light*glancing*(.063+sq(sun)*(.49+.59*H+.46*S));
    if(d>blur)return under+fade*air;
    vec2 uv=n.xy+vec2(.089*T+row,.53*n.z);
    float relief=.58*noise2(uv*7.)+.29*noise2(uv*19.)+.13*noise2(uv*61.);
    float ridge=beam(relief-.48,.061);
    vec3 basalt=mix(vec3(.023,.021,.057),vec3(.41,.113,.057),relief);
    basalt*=.036+sun*(.69+.86*ridge);
    basalt+=vec3(.08,.13,.21)*(.089+.19*ridge);
    basalt+=vec3(.96,.33,.062)*beam(relief-.558,.009)*(.19+.47*M)*sun;
    return mix(under,basalt,fade*(1.-smoothstep(-blur,blur,d)))+air*fade;
}
vec3 paint(vec2 p){
    float trip=.219*GLIDE;
    vec2 v=turn(.13*sin(.38*T))*p+vec2(.29*cos(T*.42),.16*sin(.53*T));
    vec3 c=space(v*.54)+vec3(.12,.067,.212)*sq(fbm(2.3*v+.06*T));
    for(int i=2;i>=0;i--){
        float row=floor(trip)+float(i),z=float(i)+1.-fract(trip);
        vec2 q=v+.17*vec2(cos(row*2.3),sin(row*1.6));
        vec3 g=diskLight(q,row,1.39*z);
        float f=smoothstep(.052,.35,z)*(1.-smoothstep(1.74,3.,z));
        c=mix(c,c*.77+g,f);
    }
    c=satellite(c,v,1.61*trip+.25);
    float sweep=2.74*trip;
    for(int i=0;i<3;i++){
        float z=float(i)+1.-fract(sweep), id=floor(sweep)+float(i);
        float wake=beam(z-.061-5.63*AGE,.48)*exp(-1.71*AGE);
        vec2 q=turn(id*1.923)*v*z*(1.-.092*wake)+vec2(id*.9,3.);
        c+=cluster(q,6.7,1.32)*(.57+.29*H+.37*wake)*smoothstep(.13,.52,z)*(1.-smoothstep(1.9,3.,z));
    }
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
    // Bank into a river bend. Keep the distant moon fixed to the view direction.
    float track=DRIVE*.68+.23*T;
    float eclipse=smoothstep(.09,.94,NWBUILD);
    float tide=sin(PI*sat(NWDROP));
    float yaw=.19*sin(.46*T);
    p=turn(.056*sin(.42*T))*p;
    p+=vec2(yaw,.027+.072*sin(T*.53)+.035*B);
    float bounce=sin(PI*sat(AGE*2.78))*exp(-2.23*AGE);
    float height=.46+.113*sin(.61*T)+.063*B+.059*bounce+.11*NWBREAK-.094*eclipse;
    float lake=max(-p.y,0.);
    float moonX=.26*sin(T*.23);
    vec2 uv=vec2(p.x,abs(p.y));
    float chop=0.,shock=0.,glints=0.;
    vec2 plane=vec2(0.);
    if(lake>0.){
        float hit=height/(.048+lake);
        float depth=.31+lake;
        plane=vec2(p.x*hit+.22*sin(.41*T),hit+track);
        vec2 water=plane*vec2(4.1,6.7);
        float damp=smoothstep(.0,.24,lake);
        chop=(noise2(water)-.5+.46*(noise2(water*vec2(2.7,4.3)-.86*T)-.5))*(.38+.62*damp);
        // A bass strike lands in world space. Its expanding rings flatten at the horizon.
        vec2 ripple=vec2(plane.x-moonX,hit-1.24+AGE*.91);
        float range=length(ripple);
        float pulse=range-2.74*AGE;
        shock=sin(26.*pulse)*beam(pulse,.213)*exp(-1.39*AGE);
        float slope=.62*cos(6.78*plane.y+2.1*plane.x-.23*T)+.38*sin(11.4*plane.x-4.27*plane.y+.64*T);
        slope+=.33*cos(2.47*water.y+2.3*chop)*(.33+H+S);
        glints=beam(slope+.68*chop-.42,.083)*damp;
        chop+=.18*slope*damp;
        float swell=beam(range-.27-3.48*(1.-NWDROP),.29)*smoothstep(.0,.32,NWDROP);
        shock+=swell*sin(range*19.-3.*T);
        float wake=.73*chop+shock*.37+.088*sin(2.6*water.y)*damp*(.17+H+.22*S);
        wake*=1.-.54*NWBREAK;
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
    float flutter=past(.29+.36*sq(sin(1.8*uv.x)),sat(.16+.22*uv.y));
    float curtain=.51+.129*sin(2.41*uv.x+.45*T)+.137*sin(5.*uv.x-.38*T);
    curtain+=.15*NWBREAK-.13*eclipse+.19*tide*cos(3.*uv.x);
    curtain+=.118*(flutter-.36)+.044*STRIKE*cos(3.9*uv.x+.57*T);
    float strand=uv.x-.23*uv.y+sin(uv.y*2.+.31*T)*.1-.16*T;
    float rays=noise2(vec2(strand*17.,T*.25))*.6+noise2(vec2(strand*61.,T*.52))*.4;
    float echo=past(.49+.41*sin(2.3*uv.x-.28*T),sat(.23+.41*uv.y));
    float veil=uv.y-curtain-.12*M-.16*echo-.082*noise2(vec2(strand*6.,0.));
    float lights=smoothstep(-.08,.054,veil)*exp(-max(veil,0.)*4.5);
    color+=mix(vec3(.21,.051,.34),vec3(.018,.63,.56),rays)*lights*(.19+1.07*M+STRIKE*.45)*(.36+sq(rays));
    color+=vec3(.18,.87,.76)*beam(veil-.031,.027)*sq(rays)*(.33+.74*flutter);
    color+=vec3(.29,.061,.12)*beam(veil-.21,.18)*rays*flutter;
    color+=vec3(1.,.42,.136)*beam(d,.25)*.65+vec3(1.,.34,.165)*beam(d-radius,.038)*.39;
    if(d<radius+pixel()){
        float seas=fbm(moon*20.+vec2(T*.08,1.9));
        float shade=1.-.49*seas+.19*moon.y/radius;
        vec3 lunar=mix(vec3(1.74,.74,.23),vec3(1.93,1.55,.94),shade);
        color=mix(color,lunar*shade,1.-smoothstep(radius-pixel(),radius+pixel(),d));
    }
    // A dark companion eclipses the moon. Its corona peels into the aurora,
    // with the same occultation visible in the moving water.
    float eclipsePhase=eclipse*(1.-.93*tide);
    vec2 orbit=turn(.35*sin(.37*GLIDE))*moon;
    float shadowD=length(orbit-vec2(radius*(2.67-2.51*eclipsePhase),.021*sin(.67*T)));
    float shadowR=radius*.918;
    float inside=1.-smoothstep(shadowR-pixel(),shadowR+pixel(),shadowD);
    float overMoon=1.-smoothstep(radius,radius+pixel()*1.6,d);
    float occult=smoothstep(.09,.31,eclipsePhase)*inside;
    vec3 umbra=mix(color,vec3(.019,.023,.053)+.023*opal(.37+moon.y),.31+.69*overMoon);
    color=mix(color,umbra,occult);
    color+=vec3(.77,.33,.113)*beam(shadowD-shadowR,.008)*occult*overMoon;
    float theta=atan(moon.y,moon.x+1.e-6);
    float streamer=.5+.5*cos(13.*theta-1.6*SHIMMER+2.*sin(5.*theta+.53*T));
    float halo=beam(d-radius,.014+.056*sq(streamer))*smoothstep(.76*radius,radius,d);
    color+=vec3(1.04,.59,.21)*halo*eclipsePhase*(.41+.61*NWTONE);
    color+=opal(.071*sin(theta)+.26)*beam(d-radius-.49*(1.-NWDROP),.017+.031*rays)*tide*(.46+.31*M);
    float cirrus=fbm(vec2(uv.x*1.25+T*.037,uv.y*9.1+2.));
    color=mix(color,vec3(.31,.112,.22)+vec3(.55,.18,.065)*beam(d,.35),
        smoothstep(.48,.78,cirrus)*beam(uv.y-.32,.17)*.72);

    for(int i=0;i<3;i++){
        float j=float(i);
        float y=snowRidge(uv.x+.036*track*(.35+j),j);
        float below=y-uv.y;
        if(below< -pixel())continue;
        float side=2.*smoothstep(-.21,.21,uv.x)-1.;
        vec2 rock=vec2(uv.x+.036*track*(.35+j)-.47*side*uv.y+.073*T*(.17+j*.23),uv.y);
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
    // Back-to-front silhouettes on each bank. The same projected rows appear in the water.
    for(int j=4;j>=0;j--){
        float row=floor(track)+float(j), z=1.+float(j)-fract(track);
        float drift=.47*sin(.94*row)-.37*sin(.94*track);
        float bankX=uv.x*z+drift;
        float shore=abs(bankX)-1.16-.38*cos(row*1.65);
        if(shore<-.1)continue;
        float bankY=uv.y*z;
        float lift=.72*past(.76+.16*hash(vec2(row,13.)),.089*z)+.28*H;
        // Fireflies hover between the eye and the trees on alternating banks.
        float lantern=bankX-sign(bankX)*(1.48+.36*sin(.57*row+SHIMMER*.47));
        float lanternY=.25+.17*cos(row*2.35+.94*SHIMMER)+.18*lift;
        float mote=length(vec2(lantern,bankY-lanternY));
        float luminous=.93*beam(mote,.011+.012*lift)+.147*beam(mote,.089);
        float grid=bankX*6.9+row;
        float seed=hash(vec2(floor(grid),row));
        float rise=smoothstep(-.08,.82,shore);
        float base=rise*(.27+.067*cos(row+.31*bankX)+.13*noise2(vec2(2.5*bankX,row)));
        float crown=(.17+.51*seed)*rise;
        float local=(bankY-base)/max(.012,crown);
        float trunk=abs(fract(grid)-.5);
        float bough=trunk*2.32+local-.994+.173*fract(local*6.3);
        bough+=.048*sin(103.*local+17.*seed)*smoothstep(.01,.19,trunk);
        float edgeY=bankY-base;
        float tree=max(bough*.095,-edgeY);
        float blur=pixel()*z;
        float opacity=smoothstep(-blur,blur,shore)*(1.-smoothstep(-blur,blur,min(edgeY,tree)));
        float fade=(1.-smoothstep(3.58,5.,z))*smoothstep(.24,1.,z);
        vec3 pine=mix(vec3(.003,.009,.022),vec3(.14,.071,.158),.14*z);
        pine*=.83+.24*seed+.13*noise2(vec2(grid*1.83,bankY*11.));
        pine+=vec3(.42,.11,.056)*beam(shore,.17)*beam(edgeY,.059);
        pine+=vec3(.156,.086,.13)*beam(bough,.104)*smoothstep(.05,.5,local);
        pine+=vec3(1.22,.53,.14)*beam(length(vec2(fract(grid)-.5,(edgeY-.009)*5.)),.076)*step(.85,seed);
        color=mix(color,pine,fade*opacity);
        color+=vec3(1.18,.56,.13)*luminous*fade*(.37+.82*lift+.73*S)*smoothstep(-.1,.12,shore);
    }
    if(lake>0.){
        float fresnel=.33+.67*pow(1.-sat(lake*.79),3.);
        color*=vec3(.67,.64,.91)*(.71+.36*fresnel-.22*chop);
        float path=beam(p.x-moonX+.31*chop,.085+.19*lake);
        float flecks=noise2(vec2(12.*p.x,53.*lake-2.3*T));
        path*=(.74+.51*flecks)*(1.-.61*eclipsePhase);
        color+=vec3(1.,.47,.19)*path*(.098+smoothstep(.22,.5,chop+.11*shock)*(.72+H+S));
        color+=vec3(.24,.47,.78)*sq(shock)*(.28+.75*B)+vec3(.009,.015,.034);
        color+=mix(vec3(.082,.19,.24),vec3(1.24,.52,.17),path)*glints*(.19+.53*H+.42*S);
        // Coloured capillary waves cross the reflected moon path.
        float falls=plait(1.7*plane.x+.5*chop,5.6*plane.y+.31*chop,.75*T);
        color+=opal(.6*chop+.39*path)*falls*sat(2.8*lake)*(.087+.48*shock+.29*path)*(.23+flecks);
        // Near rocks break the reflection and leave a narrow sunlit meniscus.
        vec2 cell=floor(plane*vec2(1.53,1.17));
        float seed=hash(cell+.46);
        vec2 center=cell+.4+.19*vec2(seed,hash(cell+21.2));
        vec2 rock=(plane*vec2(1.53,1.17)-center)*vec2(1.,1.32);
        float radius=(.073+.214*seed)*smoothstep(.83,1.78,abs(center.x));
        float d=length(rock);
        d*=1.+.148*sin(3.31*rock.x+14.*rock.y+seed*13.)+.047*cos(31.*rock.x+seed*21.);
        if(radius>.004&&d<.455){
            float surf=d-radius;
            float normalZ=sqrt(max(.0,1.-sq(d/radius)));
            float light=sat(normalZ*.62+dot(rock,vec2(-sign(p.x)*.71,.67))/radius);
            float alpha=smoothstep(.12,.37,lake);
            float grain=noise2(rock*39.);
            vec3 stone=vec3(.011,.019,.038)+vec3(.22,.086,.068)*light*(.31+.53*seed+.39*grain);
            stone+=vec3(.64,.27,.13)*pow(light,8.)*beam(normalZ-.65,.13);
            color=mix(color,stone,alpha*(1.-smoothstep(-pixel(),pixel(),surf)));
            color+=vec3(.39,.196,.124)*alpha*beam(surf-.012,.012)*(.21+glints);
        }
    }
    return color+vec3(.38,.12,.066)*beam(p.y,.005)*beam(p.x-moonX,.9);
}
`,
        // 15. Plasma Globe
        `// The globe is optically thick at grazing angles. Discharges terminate at
// different projected radii on the near and far sides of the glass.
vec3 discharge(vec2 p,float count,float spin,float layer,float delay){
    float r=length(p),a=atan(p.y,p.x+.000001)+spin;
    float wedge=TAU/count;
    float base=floor(a/wedge+.5);
    vec3 col=vec3(0.);
    for(int i=-1;i<=1;i++){
        float id=base+float(i);
        if(abs(a-id*wedge)>1.06*wedge)continue;
        float seed=hash(vec2(mod(id,count),layer+13.));
        float hz=.09+.86*seed;
        float charge=past(hz,.16*layer+delay);
        float snap=past(.73+.26*seed,delay+.12*layer);
        float t=1.17*T+seed*17.;
        float reach=.68+.19*sin(t*.89)+.11*charge;
        if(layer<.5)reach=.961+.018*sin(t);
        float u=r/reach;
        if(u>1.32)continue;
        float bend=sin(PI*sat(u));
        float pulse=beam(u+.49*delay-2.77*AGE,.152)*exp(-1.17*AGE);
        float branchPoint=.49+.13*sin(t*.67)-.13*snap;
        float f=noise2(vec2(9.*u-2.3*T,seed*78.))-.5;
        float fine=noise2(vec2(28.*u-T*3.,t*1.5))-.5;
        float hair=noise2(vec2(93.*u,t*3.1))-.5;
        float path=.29*sin(t+.52*u)+.12*sin(3.*u-t*.78);
        path+=.17*sin(2.*t+7.*u)*pulse+.083*STRIKE*bend;
        path+=bend*(.30*sin(7.*u+1.75*t)+.23*f+.102*fine+.054*hair)*(.84+.43*M);
        float offset=(a-id*wedge)-wedge*path;
        float x=offset*r;
        float endFade=1.-smoothstep(.96,1.014,u);
        float contact=length(vec2(x,reach-r));
        float plasmaHead=beam(x,.018+.013*pulse)*pulse;
        float current=(.12+.72*charge+.74*sq(.5+.5*sin(t*1.42))+.54*pulse)*(.92-.25*layer);
        float w=.0043+.0032*charge+.0017*B+.0013*STRIKE;
        float bolt=beam(x,w)+.37*beam(x,w*3.4)+.058*beam(x,.041);
        float split=max(0.,u-branchPoint);
        float branch=x+split*(.22*sin(seed*113.)+.23*f+.13*fine-.073*hair);
        bolt+=(.42+.64*snap)*beam(branch,w*.77)*smoothstep(.0,.11,split);
        float fork=x+split*(.17*cos(t)+.11*f-.24*fine+.14*hair);
        bolt+=beam(fork,w*.64)*smoothstep(.1,.21,split)*(.27+.56*H+.62*S);
        vec3 tint=mix(vec3(.049,.38,1.34),vec3(1.29,.014,.27),smoothstep(.26,.88,seed+.11*u));
        col+=current*endFade*(tint*bolt+vec3(.7,.4,.78)*beam(x,w*.69));
        col+=vec3(.83,.82,1.13)*plasmaHead*endFade*(.37+.68*charge);
        col+=current*vec3(1.,.108,.054)*(.59*beam(contact,.051)+1.61*beam(contact,.021));
        col+=current*vec3(1.,.71,.69)*beam(contact,.01+.011*H)*(.57+H+1.85*S);
    }
    return col;
}
// A slalom between spherical electrodes. Resolve the nearest positive ray hit,
// then use its normal to refract the rear discharges and reflect the soft boxes.
vec3 paint(vec2 p){
    float path=.49*DRIVE+.11*T;
    float chargeUp=smoothstep(.04,.89,NWBUILD);
    float settle=smoothstep(.04,.93,NWBREAK);
    float swing=.397*sin(.39*T)+.207*cos(.88*path)+.32*chargeUp;
    float recoil=sin(PI*sat(AGE*2.91))*exp(-1.71*AGE);
    vec2 view=turn(swing)*p+vec2(.19*cos(T*.57),.14*sin(.52*T));
    view*=1.-.051*recoil;
    vec3 ray=normalize(vec3(view,1.55));
    float haze=fbm(view*1.9+vec2(0.,T*.13));
    vec3 c=space(view*.82)+vec3(.27,.029,.36)*sq(haze)+vec3(.14,.017,.23)*beam(length(view),.59);
    vec3 edgeColor=vec3(.19,.29,1.);
    float radius=.89+.047*B+.029*K;
    float nearest=99., index=0., distanceToCenter=1.;
    vec3 center=vec3(0.);
    float blur=pixel(), coverage=0., lag=0.;
    vec2 last=vec2(0.);
    vec3 bridge=vec3(0.);
    for(int j=4;j>=-1;j--){
        float row=floor(path)+float(j),z=float(j)+1.-fract(path);
        float side=cos(PI*row);
        float delay=.113*sat(z*.26)*4.;
        float drive=past(.12,delay);
        vec2 motion=turn(.57*sin(.91*row+.26*T)+.16*(drive-.39))*vec2(1.16*side,.36*sin(2.5*row+.28*T));
        float relay=beam(z-5.42*NWDROP,1.11)*smoothstep(.0,.34,NWDROP);
        motion=turn((.69*chargeUp+.44*relay)*sin(.91*row-.26*GLIDE))*motion;
        vec3 ctr=vec3(motion+vec2(.11*sin(path*2.7),.057*recoil),1.97*z);
        // A leaping spark follows the gap between successive poles.
        vec2 here=ctr.xy*1.55/max(.17,ctr.z);
        if(j<4 && z>.25){
            vec2 span=last-here, delta=view-here;
            float f=sat(dot(span,delta)/max(.0001,dot(span,span)));
            vec2 base=here+span*f;
            float flicker=noise2(vec2(row+f*12.,SHIMMER*2.6))-.5;
            float barb=noise2(vec2(f*43.,row+.95*SHIMMER))-.5;
            float whip=sin(PI*f)*(.17*sin(T*1.57+row)+.17*flicker+.053*barb);
            vec2 sideAxis=vec2(-span.y,span.x)/max(.001,length(span));
            base+=sideAxis*whip;
            float split=sin(PI*f)*(.063*sin(f*17.-T*3.)+.091*flicker-.046*barb);
            float branch=beam(length(view-base+sideAxis*split),.004+.003*H);
            float spark=beam(length(view-base),.007+.003*H);
            float halo=beam(length(view-base),.039);
            float energy=past(.34+.57*f,delay)+.55*relay;
            float head=beam(f-.12-2.96*AGE+.23*delay,.14)*exp(-1.37*AGE);
            float light=.13+.59*pow(.5+.5*sin(row+2.1*T),4.)+.28*STRIKE+.64*head+.24*energy;
            bridge+=mix(vec3(.34,.53,1.45),vec3(1.11,.33,.41),f)*light*(spark*(1.+head)+.24*halo+(.49+S)*branch)*smoothstep(.25,.72,z)*(1.-smoothstep(2.93,4.,z));
        }
        last=here;
        float along=dot(ray,ctr);
        if(along<.0)continue;
        float d2=dot(ctr,ctr)-along*along;
        float disc=radius*radius-d2;
        float fade=(1.-smoothstep(3.68,5.,z))*smoothstep(.07,.54,z);
        c+=mix(edgeColor,vec3(.76,.05,.17),.5+.5*side)*fade*(.37*beam(disc,.18)+.098*beam(disc,.66));
        float aa=blur*max(.6,along);
        if(disc< -aa)continue;
        float hit=along-sqrt(max(.0,disc));
        if(hit<nearest&&hit>0.){
            nearest=hit;center=ctr;index=row;distanceToCenter=length(ctr);lag=delay;
            coverage=fade*smoothstep(-aa,aa,disc);
        }
    }
    if(nearest>90.)return c+bridge;
    vec3 N=normalize(ray*nearest-center);
    vec3 front=center/distanceToCenter;
    vec3 right=normalize(cross(vec3(0.,1.,0.),front)),up=cross(front,right);
    float z=sat(dot(-ray,N));
    vec3 reflected=reflect(ray,N);
    vec2 uv=vec2(dot(ray,right),dot(ray,up))*distanceToCenter/radius;
    float r=length(uv);
    // Grazing rays bend into a denser outer layer of the shell.
    vec3 refracted=refract(ray,N,.81);
    vec2 shift=vec2(dot(refracted,right),dot(refracted,up));
    vec2 q=uv*(1.+.054*(1.-z))+.096*z*shift;
    float energy=past(.36,lag);
    vec2 offset=(.084+.115*energy+.029*STRIKE)*vec2(sin(.63*T+index),cos(.56*T-index))*z;
    // The single electrode splits into orbiting poles. The arc jumps between
    // them as the release travels from the last globe to the first.
    float flashover=beam(lag-.45*NWDROP,.121)*smoothstep(.0,.38,NWDROP);
    float divide=sat(.94*chargeUp+.71*flashover)*(1.-.56*settle);
    float spin=.93*GLIDE+.76*index+.84*flashover;
    vec2 axis=vec2(cos(spin),sin(spin));
    vec2 tangent=vec2(-axis.y,axis.x);
    float gap=.359*divide;
    offset*=1.-.57*divide;
    vec2 pole=offset+gap*axis*z;
    vec2 other=offset-gap*axis*z;
    vec3 light=discharge(q-pole,11.,.27*DRIVE+index,0.,lag);
    vec2 source=mix(-offset*.87,other,divide);
    light+=discharge(q-source+.183*shift*z,7.,-.36*T-.73*index,1.,lag);
    vec3 glass=c*.65+light+vec3(.22,.017,.091)*beam(r,.36);
    float arcPhi=atan(q.y,q.x+.00001);
    float orbitWire=etch(6.*r+sin(3.*arcPhi+1.7*T)*(.23+energy*.38),.038);
    vec2 ionTube=vec2(24.*arcPhi/TAU+shift.x+.41*SHIMMER,9.*r+shift.y);
    glass+=opal(.23*index+.2*r)*z*(.38*orbitWire+.46*inlay(ionTube,SHIMMER*.19))*(.29+energy+K);
    float electrode=(.111+.031*B+.023*K+.037*recoil)*(1.-.27*divide);
    vec2 wire=vec2(dot(uv-offset,axis),dot(uv-offset,tangent));
    float s=sat(.5+.5*wire.x/max(.015,gap*z));
    float drift=sin(PI*s)*(.062*sin(15.*s+T*3.)+.113*(noise2(vec2(28.*s,SHIMMER*2.3))-.5));
    float channel=beam(wire.y-drift,.009+.008*NWTONE)+.38*beam(wire.y-drift,.034);
    float gate=1.-smoothstep(gap*z,gap*z+.02,abs(wire.x));
    glass+=vec3(.51,1.,1.35)*channel*gate*divide*(.58+.96*flashover+.47*S);
    float twinD=length(uv-other);
    float twinR=electrode*smoothstep(.04,.42,divide);
    float twin=1.-smoothstep(twinR-blur,twinR+blur,twinD);
    vec3 cathode=vec3(.036,.28,.67)+vec3(.43,.72,1.21)*beam(twinD,.044);
    glass=mix(glass,cathode,twin*divide);
    glass+=vec3(.23,.63,1.29)*divide*(beam(twinD-twinR,.017)+.34*beam(twinD,.147));
    offset=pole;
    vec3 copper=vec3(1.,.21,.046);
    float d=length(uv-offset);
    float shine=beam(length(uv-offset-vec2(-.052,.053)),.037);
    float shell=sqrt(max(.0,1.-sq(d/electrode)));
    vec3 orb=vec3((uv-offset)/electrode,shell);
    float specular=pow(sat(dot(orb,normalize(vec3(-.53,.63,.7)))),22.);
    vec3 core=copper*(.083+.65*beam(d-electrode,.032))+.36*shine+vec3(1.,.63,.23)*specular;
    core+=vec3(1.,.61,.19)*beam(d,.068+.018*B);
    glass=mix(glass,core,1.-smoothstep(electrode-blur,electrode+blur,d));
    glass+=copper*beam(d-electrode,.019)*1.36+vec3(1.,.64,.49)*beam(d-electrode,.006);
    glass+=vec3(.47,.055,.071)*beam(d-electrode,.13);
    float rim=beam(r-.992,.006)+.41*beam(r-.96,.016);
    glass+=mix(edgeColor,vec3(.99,.4,.69),sat(.5+.52*uv.y))*rim;
    float softbox=pow(max(dot(reflected,normalize(vec3(-.74,.84,-.13))),0.),41.);
    float strip=beam(reflected.x-.57,.036)*smoothstep(.16,.84,reflected.y)*smoothstep(.14,.66,r);
    float caustic=beam(reflected.y+.32,.039)*smoothstep(.46,.74,r);
    glass+=vec3(.68,.81,.98)*(.39*softbox+strip*.42+.36*pow(1.-z,3.));
    glass+=vec3(.23,.65,1.05)*caustic*sat(.45-reflected.x)*(.32+.54*energy);
    glass+=bridge*(.092+.23*sq(z));
    return mix(c+bridge,glass,coverage);
}
`,
        // 16. Kaleidoscope
        `// Looking through a cut-glass kaleidoscope. Each folded ray meets a polygonal
// wall and a nearer brass armature at different points along the sightline.
vec2 foldMirror(vec2 v,float count,float spin){
    float a=atan(v.y,v.x+.000001)+spin;
    float stepAngle=TAU/count;
    a=abs(mod(a+stepAngle*.5,stepAngle)-stepAngle*.5);
    return length(v)*vec2(cos(a),sin(a));
}
vec3 paint(vec2 p){
    float track=.68*RUSH+.24*GLIDE;
    float hinge=smoothstep(.06,.93,NWBUILD);
    float resting=smoothstep(.13,.86,NWBREAK);
    float swing=sin(PI*sat(AGE*2.3))*exp(-1.42*AGE);
    vec2 ray=p+vec2(.24*sin(.42*T),.17*cos(.57*T));
    ray*=1.-.067*swing;
    float radius=length(ray);
    float roll=.24*T+.18*sin(.7*T)+.093*swing;
    vec2 dir=foldMirror(ray,8.,roll);
    // A second set of mirrors turns on axes perpendicular to the first.
    // Each octagon folds into a quatrefoil as alternating petals lean inward.
    float azimuth=atan(ray.y,ray.x+.000001);
    float quatre=cos(4.*(azimuth+roll)-.61*GLIDE);
    dir.x*=1.+(.176*hinge+.049*NWDROP)*quatre;
    dir.y*=1.-.31*resting;
    float depth=1.31/max(dir.x,.047);
    float axis=track+depth;
    float lag=past(.21+.63*sat(2.16*dir.y/max(dir.x,.047)),sat(depth*.139));
    float yaw=.69*sin(.54*axis-.74*T)+.14*M+.051*STRIKE;
    float refraction=.21*sin(.93*axis-.61*T)+.11*lag;
    vec2 wall=vec2(dir.y*depth,axis);
    wall.y+=refraction*sin(wall.x*11.57);
    float stripe=abs(fract(wall.y*.52)-.5);
    vec2 u=vec2(wall.x-.269,(stripe-.25)*1.93);
    vec2 k=foldMirror(u,3.,yaw);
    k=turn(.43*DRIVE+.67*sin(.87*T))*k;
    k+=vec2(.11*sin(T*.89),.21*cos(.71*T));
    vec2 cell=k*vec2(3.91,3.62)/(1.+.18*B+.087*K+.13*lag);
    vec2 a=fract(cell)-.5,b=fract(cell+.5)-.5;
    vec2 v=dot(a,a)<dot(b,b)?a:b;
    float seed=hash(floor(2.*(cell-v)+.5));
    vec2 local=abs(v)*2.;
    float lead=1.-local.x-local.y;
    float cut=abs(local.x-local.y);
    float facet=step(local.x,local.y)+step(.48,local.x+local.y)+.51*sign(v.x*v.y);
    float shade=.5+.5*sin(facet*3.2+axis*1.55+seed*16.-T);
    vec2 bevelNormal=sign(v)*mix(vec2(.52,.19),vec2(.19,.52),step(local.x,local.y));
    float sun=beam(bevelNormal.x+.73*bevelNormal.y+.81*cos(axis+.65*T),.088);
    float hue=.52+.113*sin(.92*axis-.51*T)+.48*seed+.059*facet+.058*sin(T*.43);
    vec3 jewel=pal(hue);
    jewel*=jewel;
    vec3 gold=vec3(1.27,.62,.111);
    vec3 c=jewel*(.041+.58*sq(shade)+.31*lead);
    c+=mix(jewel,vec3(.93,.79,.58),.29)*sun*lead*(.21+.39*lag);
    c+=jewel*(.74+.51*lag)*beam(cut,.083)*lead;
    c+=vec3(.58,.94,1.18)*beam(length(local),.105+.041*H)*(.46+.69*H+.73*S);
    c+=gold*(beam(lead-.14,.032)*.37+beam(lead,.048)*(.19+.64*shade));
    c*=1.-.81*beam(lead-.073,.048);
    c+=vec3(1.,.87,.46)*beam(lead,.045)*beam(cut-.56,.09)*(.37+.81*H+.55*S);
    float mullion=abs(wall.x-.543);
    c*=.48+.59*beam(wall.x-.26,.21);
    c+=gold*(.6*beam(mullion,.008)+.39*beam(stripe,.021));
    float fog=smoothstep(2.7,9.,depth);
    float footprint=pixel()*depth*depth;
    c=mix(c,vec3(.159,.066,.215)+gold*.13*beam(stripe-.28,.26),smoothstep(.063,.58,footprint));
    c=mix(c,vec3(.14,.038,.178)+vec3(1.17,.48,.12)*beam(radius,.057+.046*K),fog);
    float point=length(dir-vec2(.121,.039))-.061;
    c+=gold*beam(point,.007)*(.38+.42*H)+vec3(.57,.86,1.)*beam(radius,.037)*(.63+.52*lag);
    for(int i=4;i>=0;i--){
        float z=float(i)+1.-fract(track), id=floor(track)+float(i);
        // Eight hinged crystal pendants slide inward as the bass reaches each aperture.
        float current=past(.081,.102*z);
        float chord=past(.44,.089*z);
        float chime=past(.87,.066*z);
        float surge=beam(z-5.28+10.97*AGE,.69)*exp(-1.56*AGE);
        float angle=roll+.31*id+.34*sin(.65*T+id)+.27*(chord-.37)*cos(PI*id);
        float tilt=.15*sin(.41*T+.91*id);
        float distanceZ=z/max(.54,1.+tilt*ray.x);
        float open=beam(z-5.37*NWDROP,.89)*smoothstep(.0,.36,NWDROP);
        float pedal=cos(4.*(azimuth+angle));
        float gate=hinge*(.51+.48*pedal);
        float fold=.19*gate-.16*open;
        vec2 q=foldMirror(ray*distanceZ,8.,angle+.27*open*cos(PI*id));
        q*=1.+fold;
        float ring=1.025+.103*sin(T+id)-.067*B-.124*current+.099*surge;
        ring+=.11*resting+.116*open-.084*gate;
        float d=length(q-vec2(ring,.41))-.367;
        float arch=max(abs(d)-.036,q.x-ring);
        float frame=min(arch,abs(q.x-ring)-.023);
        float f=.5+.5*sin(q.y*11.+SHIMMER*1.87+id);
        float polish=pow(.5+.5*cos(32.*q.x+8.4*q.y+T*2.17),9.);
        float fade=smoothstep(.17,.52,z)*(1.-smoothstep(3.39,5.,z));
        float aa=pixel()*distanceZ;
        vec2 rear=q*(1.+.089/max(.1,distanceZ));
        float backD=length(rear-vec2(ring,.41))-.367;
        // Cover the full interval between both annular faces instead of drawing two silhouettes.
        float sideD=max(min(backD,d)-.036,-max(backD,d)-.036);
        float shadow=min(max(sideD,q.x-ring),max(ring-rear.x-.024,q.x-ring-.024));
        vec3 side=vec3(.22,.084,.011)*(.48+.38*f);
        side+=vec3(.52,.21,.057)*beam(shadow,.008);
        side+=vec3(.29,.12,.039)*beam(backD+.031,.014)*(.38+.61*f);
        c=mix(c,side,fade*(1.-smoothstep(-aa,aa,shadow)));
        float bevel=beam(frame+.011,.007);
        vec3 brass=gold*(.081+.51*sq(f)+(.29+.83*f)*bevel);
        brass+=vec3(.81,.94,.98)*beam(frame,.004)*(.28+.62*f);
        brass+=vec3(.92,.81,.42)*polish*(.46+lag)*beam(frame+.02,.018);
        float curls=plait(4.2*q.y,16.*d,.9*T+id);
        brass+=opal(.32*id+.64*q.y)*(.43*curls+inlay(vec2(q.y*21.,d*24.),.31*T))*(.61+current);
        c*=1.-.59*beam(frame+.042,.066)*fade;
        c=mix(c,brass,fade*(1.-smoothstep(-aa,aa,frame)));
        float extent=.21+.102*current+.094*surge+.067*chord;
        extent+=.193*gate-.074*resting;
        // Two opal leaves fan out behind each pendant. Their edges sweep the
        // neighbouring bay, then disappear behind its lip on the next beat.
        vec2 leaf=q-vec2(ring,.0);
        float rake=.34+.61*gate+.42*open+.24*chime;
        leaf=turn(rake)*leaf;
        float len=.21+.27*gate+.159*open;
        float u=sat(-leaf.x/len);
        float bow=sin(PI*u);
        float sideY=leaf.y+.058*bow;
        float leafD=max(abs(sideY)-(.033+.045*NWTONE)*bow,max(leaf.x,-len-leaf.x));
        float vein=beam(sideY,.007)*bow;
        vec3 enamel=opal(.51*id+.13*u+.18*chime)*(.23+.62*vein+.26*bow);
        enamel+=gold*beam(leafD,.005)*(.33+.51*polish);
        c=mix(c,enamel,fade*sat(.16+.88*hinge+.71*open)*(1.-smoothstep(-aa,aa,leafD)));
        vec2 stone=q-vec2(ring-.41*extent,0.);
        float across=.068+.023*chime+.018*STRIKE+.023*gate;
        vec2 gem=stone/vec2(extent*.52,across);
        float outline=abs(gem.x)+gem.y-1.;
        float face=step(abs(gem.x),gem.y)+.61*step(.0,gem.x);
        float twinkle=.5+.5*cos(face*4.6+.71*T+id*2.);
        vec3 glass=mix(vec3(.018,.53,.75),vec3(.74,.018,.17),.5+.5*cos(id+T*.45));
        vec3 body=glass*(.154+.72*sq(twinkle)+.34*surge);
        body+=gold*beam(outline+.13,.111)+vec3(.84,.97,1.12)*beam(abs(gem.x)-gem.y,.079)*(.18+.56*chime);
        float edgeDist=outline*across;
        c=mix(c,body,fade*(1.-smoothstep(-aa,aa,edgeDist)));
        float setting=length(stone);
        c+=fade*vec3(.67,.89,1.23)*beam(setting,.024+.013*H)*(.44+.59*chime+1.07*S);
        c+=gold*beam(edgeDist,.004)*fade*(.37+.64*twinkle);
    }
    return c;
}
`,
        // 17. Neon City
        `// Fly low along a tidal avenue. Each block presents a front and a
// receding side wall. The reflected ray sees the same streets at water level.
vec3 paint(vec2 p){
    float travel=RUSH*1.52+GLIDE*.56;
    float recoil=sin(11.*AGE)*exp(-5.4*AGE);
    float bank=.076*sin(.55*T)+.042*sin(.89*T)+.023*recoil;
    float lift=.5+.5*sin(.241*T);
    float squeeze=NWBUILD*(1.-.76*NWBREAK);
    float escape=smoothstep(.04,.76,NWDROP);
    bank+=.124*sin(.68*GLIDE)*squeeze-.19*escape*sin(.47*GLIDE);
    lift=mix(lift,.08+.14*sin(.36*T),.65*NWBREAK);
    vec2 q=turn(bank)*p;
    q-=vec2(.21*sin(.47*T),.067+.102*sin(.56*T)+.18*lift-.15*squeeze+.087*escape);
    float lake=max(0.,-q.y);
    float chop=noise2(vec2(14.*q.x+T,212.*q.y+DRIVE*2.))-.5;
    float wake=noise2(vec2(28.*q.x,86.*q.y+T*3.))-.5;
    vec2 ray=q*mix(.71,.77,smoothstep(1.,1.8,res.y/res.x));
    ray.y=abs(ray.y);
    ray+=sqrt(lake)*(.044+.062*H)*vec2(2.*chop+wake,wake-.4*chop);
    float cam=.48*sin(.57*T)+.23*sin(.38*T);
    float height=.42+.77*lift+.13*sin(.69*T)+.12*B+.11*recoil+.23*squeeze+.42*escape;
    float slope=lake>0.?-ray.y:ray.y;
    vec2 d=ray-vec2(.053*sin(.7*T),.23+.035*sin(.96*T));
    float sun=length(d)-.191-.023*B-.012*K;
    float veil=noise2(vec2(4.*ray.x+.14*T,17.*ray.y));
    vec3 fog=vec3(.34,.075,.116);
    vec3 col=mix(vec3(.016,.009,.062),fog,beam(ray.y,.33));
    col+=vec3(1.,.172,.056)*beam(sun,.16)*(.26+.37*veil);
    col+=vec3(1.1,.42,.067)*beam(ray.y,.113);
    col+=space(ray+vec2(.01*T,0.))*smoothstep(.26,.65,ray.y);
    col+=mix(vec3(1.62,.13,.078),vec3(2.4,1.63,.53),sat(.5+2.8*d.y))*
        (1.-smoothstep(-.002,.002,sun))*(1.-.65*smoothstep(.67,.9,veil));
    float side=sign(ray.x),rd=max(.0003,abs(ray.x));
    for(int i=12;i>=0;i--){
        float row=floor(travel)+float(i);
        vec2 key=vec2(row,side);
        float n=hash(key),a=hash(key+11.),b=hash(key-8.);
        float level=past(.04+.9*b,.054*float(i));
        float z=row-travel;
        float surge=exp(-1.12*AGE)*beam(z-.41-14.*AGE,1.04);
        // The maglev crosses a bow truss. Mids raise its deck while each
        // bass impulse runs down the street, lighting the pylons in order.
        if(mod(row,6.)==2. && z>.08){
            float x=cam+z*ray.x;
            float y=abs(height+z*slope);
            float base=2.21+.29*sin(.63*row+.71*T)+.37*M+.16*STRIKE+.31*surge;
            float h=y-base;
            float arch=.61-.15*x*x;
            float rib=abs(fract(2.8*x+.5)-.5);
            float tie=beam(rib,.042+.019*H)*step(0.,h)*step(h,arch);
            float truss=beam(h-arch,.016)*step(0.,arch);
            float route=(mod(row,12.)==2.?1.:-1.)*(1.56*DRIVE+.92*SHIMMER);
            float car=mod(x-route+.39*row+4.,8.)-4.;
            float wagon=box(vec2(car,h-.106),vec2(.96,.041))-.045;
            float shape=min(wagon,abs(h)-.039);
            vec3 steel=vec3(.016,.029,.076)+vec3(.42,.043,.098)*beam(h,.021);
            float glass=beam(h-.115,.034)*smoothstep(.03,.12,abs(fract(car*7.)-.5));
            steel+=vec3(.22,.84,1.2)*glass*(.61+.64*H)*step(wagon,0.);
            float fade=smoothstep(.1,.64,z)*(1.-smoothstep(7.,12.,z))*(1.-smoothstep(1.93,2.39,abs(x)));
            col=mix(col,steel,fade*(1.-smoothstep(-.008,.012,shape)));
            col+=fade*(vec3(.057,.64,.86)*(.26*tie+.54*truss)*(.73+S+surge)
                +vec3(1.31,.16,.044)*(beam(h+.032,.017)+.82*beam(wagon,.012)));
        }
        // Hinged flood gates close in sequence over the water. A release
        // sends the two wings upright, starting at the nearest lock.
        float relay=.5+.5*sin(row*.91-.88*GLIDE);
        float unlock=smoothstep(.04,.53,NWDROP)*smoothstep(-.29,.19,.98-NWDROP-.052*z);
        if(mod(row,3.)==0. && z>.06){
            float x=cam+ray.x*z;
            float bankSide=sign(x);
            float hinge=1.75+.16*sin(.47*row);
            float deck=.63+.13*cos(row*.43);
            float fold=mix(1.17+.18*relay,.26+.18*relay,squeeze);
            fold+=.12*NWBREAK+.046*bankSide*sin(.92*T)+.13*surge;
            fold=mix(fold,1.53,unlock);
            fold=mix(1.5,fold,smoothstep(.67,2.48,z));
            vec2 leaf=turn(-fold)*vec2(hinge-abs(x),abs(height+slope*z)-deck);
            float u=leaf.x;
            float rib=etch(u*6.2,.084);
            float width=.058+.106*sat(1.-u/hinge);
            float body=box(leaf-vec2(.49*hinge,0.),vec2(.49*hinge,width));
            float rim=beam(abs(leaf.y)-width,.014)*smoothstep(-.04,.09,u)*(1.-smoothstep(.96*hinge,hinge,u));
            float pivot=length(leaf);
            float lamp=beam(length(leaf-vec2(.96*hinge,0.)),.064);
            float gate=smoothstep(.12,.72,z)*(1.-smoothstep(7.,12.,z));
            vec3 alloy=opal(.31*row+.13*bankSide+.25*NWTONE);
            float race=etch(.71*u-.72*SHIMMER+.13*row,.09);
            vec3 panel=vec3(.009,.018,.043)+alloy*(.059+.36*rib+.61*race*step(.01,leaf.y));
            col=mix(col,panel,gate*(1.-smoothstep(-.009,.011,body)));
            col+=gate*(alloy*(rim*(.96+.7*race)+beam(body,.015)+beam(pivot-.112,.024))+
                 vec3(1.62,.65,.14)*lamp*(1.4+S+unlock));
        }
        float nearX=1.33+.96*n+.39*sin(.51*row)-side*cam;
        nearX=max(.31,nearX-.28*squeeze*relay+.48*unlock);
        float hit=max(z,nearX/rd);
        if(hit>z+.94)continue;
        float y=abs(height+slope*hit);
        float roof=1.49+4.91*a*a+1.19*level+.31*M+.19*K*b+.49*surge;
        float front=step(nearX,z*rd);
        float u=mix(z+.94-hit,rd*hit-nearX,front);
        if(u>2.)continue;
        float v=roof-y;
        float top=min(u,.94-u);
        float aerial=length(vec2(u-.4,v+.62));
        vec3 lamp=mix(vec3(.023,.82,1.46),vec3(1.76,.026,.208),smoothstep(.36,.64,b));
        if(v<0. && !(top>.16 && v>-.14 || abs(u-.4)<.014 && v>-.62)){
            col+=lamp*beam(aerial,.035)*(.74+H+S);
            continue;
        }
        vec2 pane=vec2(u*9.,y*8.);
        vec2 g=abs(fract(pane)-.5);
        float win=hash(floor(pane)+key*79.);
        float glass=(1.-smoothstep(.29,.39,g.x))*(1.-smoothstep(.15,.26,g.y));
        float chase=beam(fract(floor(pane.y)*.037-.46*SHIMMER+n)-.5,.07+.07*H);
        vec3 wall=vec3(.004,.009,.026)+vec3(.026,.023,.062)*front;
        wall+=mix(lamp,vec3(1.3,.68,.2),step(.81,win))*glass*
             smoothstep(.34,.59,win+.14*level)*(.18+.21*front+chase*(.36+.62*H+.46*S));
        float strip=beam(u-.024,.009)+beam(v-.058,.012)+.54*beam(v-.142,.007);
        float panel=box(vec2(u-.49,y-1.74-.61*a),vec2(.197,.488));
        wall+=lamp*(.48+.59*level+.36*STRIKE)*(strip+.78*beam(panel,.014));
        wall+=lamp*step(.42,n)*step(panel,0.)*(.34+.27*sin(42.*y-6.*SHIMMER)+.55*M);
        float rush=beam(y-.23-2.81*surge,.039+.029*H);
        wall+=lamp*(1.31*beam(y-.52,.018)+.17*beam(y-.52,.23)+rush*(.23+1.76*surge));
        wall+=vec3(1.,.71,.32)*beam(u-.054,.016)*chase*(1.+1.33*S);
        wall+=vec3(.87,.054,.022)*beam(aerial,.053)*(1.1+S);
        // External lifts run up recessed shafts behind the facade.
        float shaftX=abs(fract(4.*u)-.5);
        float liftCar=beam(fract(y*.216+.149*SHIMMER+n)-.5,.036)*beam(shaftX,.084);
        wall+=opal(.32*row+.41*win)*(liftCar*(1.+2.*chase)+
            .31*beam(shaftX-.11,.036)*step(.44,n)+.16*glass*etch(3.*pane.y,.073)*win);
        col=mix(col,mix(wall,fog,.89*smoothstep(1.,14.,hit)),1.-smoothstep(10.,12.95,hit));
    }
    // A pair of moving light rails and opposing traffic run over the canal.
    float z=(height+(lake>0.?.19:.0))/max(.0001,ray.y);
    float x=ray.x*z+cam;
    float lane=abs(x)-1.07;
    float train=beam(fract((z+travel+sign(x)*2.46*DRIVE)*.31)-.5,.087+.047*M);
    vec3 rail=mix(vec3(.037,.69,1.32),vec3(1.42,.075,.035),step(0.,x));
    col+=smoothstep(0.,.043,lake)*rail*(beam(lane,.018)*(.72+train*3.)+.16*beam(lane,.087)+
        beam(lane+.09,.019)*train*(1.+STRIKE))*(1.-smoothstep(6.,15.,z));
    if(lake>0.){
        float track=beam(abs(x)-.32,.19)*beam(fract(z*2.+travel)-.5,.08);
        float bow=beam(abs(x-cam)-.41-.23*z-.75*AGE,.052+.08*abs(chop))*exp(-1.82*AGE);
        col+=rail*bow*(1.-smoothstep(2.,5.,z))*(.71+.77*H);
        col=col*vec3(.49,.61,.83)*(.83+.63*chop+.53*wake)+vec3(.034,.14,.19)*track;
    }
    return col;
}
`,
        // 18. Silk Waves
        `// Fly through a loom. Each sheet sits on a slanted plane whose intersection
// gives both perspective and a stable material coordinate for the threads.
vec3 paint(vec2 p){
    float t=.74*T,travel=.81*DRIVE+.36*clock.y;
    float spool=smoothstep(.12,.89,NWBUILD);
    float release=smoothstep(.01,.45,NWDROP);
    float roll=.53*sin(.41*T)+.22*cos(.67*T)+.18*sin(.193*DRIVE)+1.44*smoothstep(1.,1.62,res.y/res.x);
    vec2 ray=turn(roll)*p*.63;
    ray-=vec2(.136*sin(.83*t),.12*cos(.66*t));
    vec3 col=vec3(.005,.006,.024)+vec3(.115,.042,.08)*beam(length(ray),.36);
    col+=vec3(.49,.23,.16)*stars(ray+vec2(.016*T,0.),22.);
    for(int i=9;i>=0;i--){
        float n=floor(travel)+float(i);
        float depth=n-travel;
        float press=exp(-1.28*AGE)*beam(depth-6.8+11.*AGE,.91);
        float spring=.46*sin(2.38*n+.44*t)+.36*sin(.61*t-.72*n);
        float flutter=.5+.5*cos(2.07*n+.93*SHIMMER);
        float fan=release*smoothstep(-.36,.24,1.-NWDROP-depth*.099);
        float rotation=.84*sin(1.78*n+.27*t)+.28*sin(t*.56+n)+(.19*STRIKE+.31*press)*spring;
        rotation=mix(rotation,.22*spring+.23*sin(.49*GLIDE),.81*NWBREAK);
        rotation+=spool*(mod(n,3.)-1.)*.79+fan*1.28*spring;
        vec2 q=turn(rotation)*ray;
        float z=depth/max(.29,1.-.48*q.x*sin(n*1.9+.4*t)-.17*q.y*spring);
        if(z<.08)continue;
        float amp=past(.5+.48*sin(n*1.89),sat(depth*.088));
        float u=q.x*z+.42*sin(.94*t+n)+.12*B;
        float pull=exp(-1.68*AGE)*beam(abs(u)-3.83*AGE,.34);
        float angle=1.48*u-.98*t+n*2.39+.72*sin(u*.92+.35*t+.82*n)+.91*press;
        angle+=.23*STRIKE*sin(2.*u+n)+.47*M*spring+.19*pull;
        float bow=sin(.84*u+t+n*1.86);
        float y=sin(1.19*u-.63*t+n*2.04)*(.49+.27*B+.072*K+.32*press)+
           (.31+.17*M)*bow+.16*sin(2.52*u+n+.61*t)+.21*amp*cos(2.*u+t)+.096*pull*spring;
        float twist=sin(angle);
        float width=.033+(.33+.22*amp+.062*STRIKE+.16*press)*abs(twist);
        // The two halves of a woven sheet unzip around moving eyelets.
        // The spool winds them back into a single, continuous surface.
        float wave=sin(1.93*u+.73*n-1.25*GLIDE);
        float open=sat(.12+.78*spool+.77*fan-.3*NWBREAK);
        float gap=open*sq(wave)*(.79+.23*NWTONE);
        float across=q.y*z-y;
        float halfSide=sign(across);
        float throat=abs(across)-gap*width;
        float progress=throat/width;
        float lip=beam(progress,.019+.39*pixel()*z/width)*smoothstep(.025,.19,gap);
        float v=halfSide*max(0.,progress);
        float cord=gap*halfSide*cos(1.93*u+.73*n-1.25*GLIDE);
        angle+=.88*cord;
        float aa=clamp(pixel()*z/width,.003,.41);
        float edgeDist=abs(v)-1.;
        float mask=(1.-smoothstep(-aa,aa,edgeDist))*mix(1.,smoothstep(-aa,aa,progress),smoothstep(.0,.076,gap));
        float s=asin(clamp(v,-1.,1.))*.63662;
        float shuttle=beam(sin(.94*u-1.63*SHIMMER+n+.21*s),.19+.09*H);
        float curl=.22*bow*sin(4.2*s+2.*u+t)+.075*sin(8.*s+3.*u-1.36*t+n);
        float normal=cos(angle)+s*(.91+.23*twist)+curl+.18*press*sin(s*4.+u);
        float hem=beam(edgeDist+.054,.014+.19*aa);
        float scallop=beam(fract(u*5.3-.36*SHIMMER)-.5,.13);
        float pleat=beam(normal-.69,.033+.27*aa)+.41*beam(normal+.37,.053);
        float shade=.51+.49*sq(cos(normal*1.4+.37*spring));
        float reflection=beam(normal-.12,.081+.058*H)+.37*beam(normal+.53,.146);
        float w=(s+.16*curl)*17.+.74*sin(2.*u+t+n)+.28*SHIMMER;
        float thread=beam(fract(w)-.5,.083+.031*H)*(1.-smoothstep(.19,.92,aa*14.));
        float weave=beam(sin(39.*u-5.*SHIMMER+2.7*s),.22)*(1.-smoothstep(.01,.053,pixel()*z));
        float flick=beam(normal+.13,.036+.014*S)*beam(sin(4.*u-1.4*SHIMMER+n),.29);
        vec3 dye=mix(vec3(.008,.47,.86),vec3(1.23,.028,.246),.5+.48*sin(.56*u+n*2.38+.36*t));
        dye=mix(dye,vec3(1.15,.47,.095),smoothstep(.26,1.1,normal)*.86);
        vec3 cloth=dye*(.082+.55*sq(s)+.81*reflection+.41*thread+.17*weave*thread);
        cloth+=vec3(.83,.94,1.)*reflection*(.32+.47*thread+.27*S);
        cloth*=shade;
        cloth+=vec3(1.86,1.24,.67)*flick*(.72+S);
        cloth+=vec3(1.5,.83,.38)*hem*(.39+.81*scallop+.62*shuttle);
        cloth+=mix(dye,vec3(1.28,.84,.59),.62)*pleat*(.28+shuttle*(.42+H+.46*S));
        cloth+=dye*thread*(.41*press+.66*shuttle)*(.84+.43*flutter);
        float warpSilk=plait(6.*u,12.*s+curl,1.3*T+.64*n);
        cloth+=opal(.36*n+.28*s+.05*u)*warpSilk*(.14+.37*flutter+.61*shuttle)*shade;
        float fade=smoothstep(.09,.86,depth)*(1.-smoothstep(6.,9.,depth));
        float light=.27+.9*beam(z,3.71);
        cloth*=1.+.34*cord;
        float stitch=etch(u*(7.+4.*NWTONE)+.21*across-.51*SHIMMER,.058);
        float lace=stitch*step(progress,0.)*smoothstep(.013,.22,gap)*(.23+.49*shuttle);
        col+=fade*light*mix(dye,opal(.13*u+.27*n+.18*halfSide),.53)*(lace+lip*(.64+H+.76*fan));
        col=mix(col,cloth*light,mask*fade*(.78+.16*abs(twist)));
        float rim=beam(edgeDist,.017+.43*aa)+.074*beam(edgeDist,.22);
        // A row of filaments lifts off the hem under high-frequency tension.
        float lift=(.066+.17*flutter+.18*H+.086*S)*(.6+.4*cos(3.87*u+n-.82*SHIMMER));
        float loose=edgeDist-lift;
        float split=beam(loose,.011+.24*aa)+.56*beam(loose-.5*lift,.007+.19*aa);
        col+=fade*light*split*mix(dye,vec3(1.29,.83,.41),.53)*(.18+.53*shuttle+.34*S);
        col+=mix(dye,vec3(1.,.76,.42),.44)*rim*fade*light*(.65+.57*M+.43*STRIKE);
    }
    return col;
}
`,
        // 19. Gravity Well
        `// A free fall down a bent, rotating gravity sheet. Hyperbolic distance
// compresses the far grid. The camera banks toward the next bend.
vec3 paint(vec2 p){
    float t=RUSH*.58;
    float torque=smoothstep(.07,.92,NWBUILD);
    float burst=smoothstep(.035,.51,NWDROP);
    float settle=.5+.5*sin(.31*GLIDE);
    float yaw=.28*sin(.49*T)+.16*sin(.74*T);
    float pitch=.19+.37*cos(.42*T);
    vec3 rd=normalize(vec3(turn(.48*sin(.32*T))*p,1.38));
    rd.yz=turn(pitch)*rd.yz;
    rd.xz=turn(yaw)*rd.xz;
    // Resolve real sphere intersections before deflecting the mesh behind
    // each mass. Orbit, tidal torque and coronal arcs have separate clocks.
    vec3 field=vec3(0.),planet=vec3(0.);
    float occ=0.;
    vec3 force=vec3(0.);
    float flight=.75*RUSH;
    for(int i=4;i>=0;i--){
        float n=floor(flight)+float(i);
        float f=n-flight;
        float lag=sat(f*.19);
        float energy=past(.18+.14*mod(n,5.),lag);
        float beat=beam(f-3.48+6.3*AGE,.43)*exp(-1.92*AGE);
        float az=2.4*n+.66*t+.41*sin(.81*n+.52*T)+.37*energy+.33*beat;
        float lane=.57+.11*sin(1.53*n+.47*T)+.092*M-.072*K;
        float sling=burst*smoothstep(-.17,.18,1.-NWDROP-.17*f);
        az+=.87*torque*cos(n*2.18)+1.3*sling;
        lane*=1.-.42*torque+.63*sling+.17*NWBREAK;
        vec3 pos=vec3(lane*vec2(cos(az),sin(az)),1.55*f);
        float along=dot(pos,rd);
        if(along<=0.)continue;
        vec3 delta=rd*along-pos;
        float dist=length(delta);
        float radius=.106+.052*energy+.047*B+.036*beat;
        float edgeDist=dist-radius;
        float fade=smoothstep(.045,.38,along)*(1.-smoothstep(4.2,5.87,along));
        float fieldSize=radius*(1.29+.44*M+.19*STRIKE);
        force+=delta*beam(dist,fieldSize)*fade*(1.16+.36*B+.44*beat)/(.47+along);
        vec3 hue=mix(vec3(1.53,.37,.054),vec3(.064,.57,1.46),mod(n,2.));
        float w=pixel()*(.13+.48*along);
        float halo=beam(edgeDist,.006+w)+.17*beam(edgeDist,.078);
        float arc=beam(edgeDist-.039-.024*H,.002+.52*w);
        field+=fade*hue*(halo*(.83+.52*H)+arc*(.19+.43*S+.37*beat));
        // Intersect a precessing equatorial plane. The far half disappears
        // behind the body, the near half sweeps across its lit surface.
        if(dist<radius*3.45){
            float roll=az*.74+.4*GLIDE+.6*torque;
            vec3 pole=normalize(vec3(cos(roll),sin(roll),.31+.51*settle-.58*sling));
            float den=dot(rd,pole);
            float hit=dot(pos,pole)/((den<0.?-1.:1.)*max(.00001,abs(den)));
            vec3 local=rd*hit-pos;
            float bandR=length(local)/radius;
            float track=bandR-1.66-.63*torque-.61*sling;
            float dust=beam(track,.103)+.42*beam(track-.21,.039)+.79*beam(track+.27,.024);
            float shadow=step(0.,hit)*step(hit,along-sqrt(max(.0,radius*radius-dist*dist)));
            float show=mix(shadow,step(.0,hit),smoothstep(-w,w,edgeDist));
            vec3 rings=mix(hue,opal(.36*n+.07*bandR),.52);
            field+=rings*dust*fade*show*(.54+.81*NWTONE+.73*H);
        }
        if(edgeDist>w)continue;
        float entry=sqrt(max(.0,radius*radius-dist*dist));
        vec3 normal=(delta-entry*rd)/radius;
        float phase=sat(dot(normal,normalize(vec3(.53,.67,-.51))));
        float fresnel=1.-sat(entry/radius);
        float axis=normal.y*.8+normal.x*.43+normal.z*.23;
        float stripe=beam(sin(axis*23.+.53*SHIMMER+3.*normal.x),.21+.13*H);
        vec3 metal=hue*(.026+.41*phase*phase+.51*fresnel+.32*stripe*phase);
        metal+=vec3(1.35,1.,.68)*(pow(phase,19.)+.13*stripe+.43*sq(fresnel));
        float mask=fade*(1.-smoothstep(-w,w,edgeDist));
        planet=mix(planet,metal,mask);
        occ=occ+mask*(1.-occ);
    }
    rd=normalize(rd+force);
    float slope=length(rd.xy)+.0005;
    float z=rd.z/slope;
    vec2 dir=rd.xy/slope;
    float depth=log(max(.017,z+sqrt(z*z+1.)));
    float travel=depth+t;
    vec2 curve=vec2(.43*sin(1.9*travel-.74*t),.35*cos(1.38*travel-.29*t));
    dir=normalize(dir+curve*min(1.,z*.48+.28));
    float theta=atan(dir.y,dir.x+.00001);
    float e=past(.5+.49*cos(theta*2.+.34*T),sat(depth*.29));
    float sag=sin(theta*2.+travel*.93);
    float bend=.16*sag+.054*M*sin(5.*theta-1.26*T+depth)+.072*e;
    float compression=beam(depth-3.1+4.61*AGE,.27)*exp(-1.27*AGE);
    float buckle=cos(4.*theta+2.1*travel-.64*GLIDE);
    bend+=.22*torque*buckle+.13*burst*sin(7.*theta+4.*depth);
    float d=travel+bend+.18*compression+.083*B*sin(3.*depth+.61*t);
    float spoke=theta+.35*torque*sin(2.*theta+depth)+.21*burst*buckle+.41*t+.51*depth+.28*sin(d*.88)+.049*STRIKE*sag+.21*compression;
    float reach=1./(1.+.73*max(z,0.));
    float aa=clamp(pixel()*(1.8+max(z,0.)),.001,.22);
    vec3 col=space(p*.57+curve*.2+vec2(.07*t,0.))*.75;
    col+=vec3(.009,.062,.119)*beam(depth-.53,.93);
    float ringCoord=d*6.;
    float spokeCoord=spoke*36./TAU;
    vec2 cell=vec2(spokeCoord,ringCoord);
    float u=fract(cell.x)-.5,v=fract(cell.y)-.5;
    float radial=beam(v,min(.22,.026+aa*1.64));
    float wires=beam(u,min(.22,.022+1.42*aa));
    float major=beam(fract(ringCoord*.25+.375)-.5,.014+aa*.24);
    float lead=beam(fract(spokeCoord*.25+.375)-.5,.011+.23*aa);
    float swell=beam(sin(d*2.38-.89*t),.19+.18*B);
    float wavefront=beam(depth-.024-AGE*2.17,.106)*exp(-1.8*AGE);
    float sparks=beam(u,.077)*beam(v,.119)*(.55+1.4*H+S);
    float rivet=beam(abs(u)-.09,.034)*beam(abs(v)-.09,.032);
    vec3 base=mix(vec3(.012,.16,.62),vec3(.014,.91,.54),.5+.48*sin(spoke*3.-.79*T+d));
    vec3 gold=vec3(1.44,.42,.061);
    vec3 glow=mix(base,gold,.85*swell);
    float slopeLight=.48+.51*cos(2.*theta+.52*d+.79*T);
    float gain=(.34+.69*e+.38*K+.47*wavefront)*(.62+.62*reach);
    vec3 sheet=base*(.021+.079*slopeLight+.16*swell+.054*lead);
    sheet+=glow*(.48*radial+.55*wires+.59*major+.39*lead+wavefront*.43);
    sheet+=vec3(.58,1.,.91)*(sparks+.54*rivet+.38*major*lead);
    // Suspended lattice, visible through the main mesh as it curls away.
    vec2 under=cell*2.+vec2(.19*sin(t+d),.56-.12*cos(spoke));
    float truss=etch(under.x+under.y,.029)+etch(under.x-under.y,.026);
    sheet+=opal(.23*d+.54*sag)*(.14*truss+inlay(under,.28*SHIMMER)*.61)*reach*(.39+swell);
    // Thin orbiting bodies cast a short, bright wake across the wire.
    for(int i=0;i<3;i++){
        float f=float(i);
        float stream=spoke+f*TAU/3.-.64*SHIMMER+.24*sin(1.6*d+f);
        float head=fract(.36*d+.31*f-.58*DRIVE)-.5;
        float lane=beam(sin(.5*stream),.014+.008*H);
        float trail=beam(head,.099)*(.31+.69*smoothstep(-.01,.065,head));
        sheet+=mix(gold,vec3(1.45,.95,.47),f*.28)*lane*(3.4*trail+2.1*beam(head,.022));
    }
    col+=sheet*gain*(1.-smoothstep(2.65,4.35,depth));
    col+=vec3(.1,.78,.95)*beam(slope,.079+.019*K)*(.6+.88*B);
    col+=vec3(1.5,.65,.19)*beam(slope-.052,.024+.009*H);
    return col*(1.-occ)+planet+field;
}
`,
        // 20. Photon Rain
        `// Rain travels in world coordinates. Crossing a shower moves its glyphs,
// impact rings and their reflected light past the camera together.
vec3 paint(vec2 p){
    float travel=1.27*GLIDE;
    float curtain=smoothstep(.12,.92,NWBUILD);
    float launchWave=smoothstep(.02,.4,NWDROP);
    float sweep=.5+.5*cos(.284*T);
    float roll=.112*sin(.57*T)+.036*sin(.99*T);
    float gust=.29*sin(.47*T)+.091*cos(.81*T);
    vec3 ray=vec3(turn(roll)*p,1.4);
    ray.yz=turn(.028+.123*sin(.68*T)+.24*sweep-.21*curtain+.082*NWBREAK)*ray.yz;
    ray.xz=turn(.14*sin(.53*T))*ray.xz;
    vec2 uv=ray.xy/max(.21,ray.z);
    float height=.59+.81*sweep+.17*sin(.46*T)+.092*B+.046*K;
    float cam=.61*sin(.61*T);
    float wave=noise2(vec2(18.*uv.x,201.*uv.y+T*2.))-.5;
    float pool=height/max(.003,-uv.y);
    float shore=length(vec2(pool*uv.x,pool-2.67));
    float ripple=beam(shore-.23-AGE*6.4,.124+.067*B)*exp(-1.89*AGE);
    float second=beam(shore+.12-AGE*6.4,.048)*exp(-2.36*AGE);
    wave+=.31*ripple*sin(33.*shore);
    vec3 col=vec3(.001,.007,.016)+vec3(.006,.114,.104)*beam(uv.y,.29);
    col+=vec3(.014,.047,.058)*noise2(uv*vec2(6.,1.8)+.1*T);
    if(uv.y<0.){
        // Evaluate expanding impacts on the water surface.
        vec2 impact=vec2(pool*uv.x+cam,pool+travel)/1.8;
        vec2 cell=floor(impact);
        float seed=hash(cell);
        vec2 local=fract(impact)-.39-.22*vec2(seed,hash(cell+4.));
        float age=fract(.79*T+seed);
        float dist=length(local)+.022*wave;
        float front=dist-.46*sqrt(age);
        float width=.009+.0019*pool;
        float rings=beam(front,width)+.51*beam(front+.061,width*.61)+.26*beam(front+.112,width*.52);
        vec3 tint=mix(vec3(.018,.78,.57),vec3(.025,.37,.84),seed);
        col+=tint*(.28+.29*M+.31*STRIKE)*rings*sq(1.-age)*smoothstep(0.,.09,age)*
            (1.-smoothstep(.31,.39,dist))*(1.-smoothstep(7.,13.,pool));
        float reflected=beam(uv.x-.11*sin(.51*T+pool*.27)+.28*wave,.21);
        col+=tint*(ripple*.93+.48*second+(.076+.11*wave)*reflected)*beam(pool,6.);
        col+=vec3(.53,1.13,.89)*sq(ripple)*(.37+.62*H);
    }
    for(int i=11;i>=0;i--){
        float layer=floor(travel)+float(i);
        float z=layer-travel;
        if(z<.19)continue;
        float surge=exp(-1.59*AGE)*beam(z-.48-12.*AGE,.59);
        float draft=sin(1.18*layer+.79*T);
        float crest=launchWave*smoothstep(-.22,.23,1.-NWDROP-.069*z);
        float strain=curtain*(.69+.29*sin(.73*layer-.52*GLIDE));
        float y=height+uv.y*z-.092*surge;
        float wet=max(0.,-y);
        float x=cam+uv.x*z+wet*wave*.17;
        x+=abs(y)*(gust+(.053+.049*M)*draft);
        x+=.13*surge*sin(abs(y)*2.7+layer)+.052*STRIKE*sin(abs(y)*1.97+draft);
        // The streams bow together to make a vault. A travelling impact
        // sends their reflections above the surface in paired arcs.
        float bow=.43*sin(.89*abs(y)+.52*layer-.89*GLIDE);
        x+=(strain+.92*crest)*bow+.24*NWBREAK*sin(.48*layer+.81*T);
        float spacing=.38+.22*hash(vec2(layer,3.));
        float lane=x/spacing+12.73*layer;
        vec2 id=vec2(floor(lane),layer);
        float a=hash(id),b=hash(id+17.),c=hash(id-31.);
        float e=past(b,.066*z);
        float dx=fract(lane)-.29-.42*c;
        float time=(.48*T+.15*DRIVE)*(.48+.38*a)+b;
        float cycle=fract(time);
        float head=6.42-9.51*cycle*cycle+.27*surge+.075*M*cos(2.9*layer+T);
        float trail=mod(abs(y)-head+2.,9.51)-2.;
        float span=1.09+.81*M+.58*e+.46*a+.28*STRIKE;
        float alpha=smoothstep(-.036,.05,trail)*(1.-smoothstep(0.,span,trail));
        float blur=clamp(pixel()*z/spacing,.002,.13);
        float tip=length(vec2(dx,trail/spacing));
        vec2 glyph=vec2(dx*29.,(fract(7.1*trail+2.*cycle)-.5)*10.);
        vec2 cell=floor(glyph)+vec2(9.*floor(7.1*trail+2.*cycle),0.);
        vec2 grid=abs(fract(glyph)-.5);
        float bit=step(.49-.24*e,hash(cell+id*7.));
        float digits=step(abs(glyph.x),2.94)*step(abs(glyph.y),3.92)*bit*
              (1.-smoothstep(.28,.5,max(grid.x,grid.y)))*(1.-smoothstep(.052,.18,blur));
        vec3 light=mix(vec3(.024,1.12,.56),vec3(.024,.44,1.41),smoothstep(.36,.77,c));
        light=mix(light,vec3(1.36,.27,.033),smoothstep(.86,.93,c));
        float rayline=beam(dx,.011+.014*B+.45*blur);
        vec3 drop=light*alpha*(.39*rayline+.081*beam(dx,.15)+digits*(.52+.62*M+.53*STRIKE));
        drop+=mix(light,vec3(1.),.63)*beam(tip,.047+.028*H+blur*.45)*(2.21+S);
        drop+=light*(.33*beam(tip,.17)+beam(trail,.004+.006*S)*beam(dx,.24)*(.43+.73*H));
        float cable=abs(dx)-.127-.031*sin(7.*trail+layer+T);
        float drops=beam(cable,.011+blur*.3)*etch(5.3*trail-1.31*cycle,.12);
        drop+=opal(.51*b+.073*trail)*alpha*(.28*beam(cable,.012)+1.31*drops)*(.35+e+.45*H);
        if(y<0.)drop*=vec3(.58,.91,.86)*(.82+.66*wave)*beam(y,.64);
        float age=max(0.,-head);
        if(strain+crest>.01 && abs(cam+uv.x*z)<1.73){
            float foot=abs(cam+uv.x*z+.19*sin(layer+.38*T));
            float spread=.94+.53*e+.17*sin(.62*layer);
            float arch=1.-sq(foot/1.53);
            float jet=abs(y)-max(0.,arch)*(.34+1.53*strain+1.31*crest+.21*sin(layer+T));
            float tube=beam(jet,.018+blur*.53)+.38*beam(jet-.11,.016+blur*.32);
            float beads=etch(foot*6.3+1.91*SHIMMER+.37*layer,.084+.076*NWTONE);
            float fade=smoothstep(.19,.87,z)*(1.-smoothstep(5.,10.,z))*smoothstep(.0,.19,arch);
            vec3 spray=opal(layer*.17+.22*foot+.11*T);
            float foam=beam(jet,.092)*beads*(.34+H+S);
            col+=spray*(tube*(.33+.63*beads)+foam)*fade*(.62*strain+.86*crest)*spread*(y<0.?.49:1.);
        }
        float radius=sqrt(age)*.41;
        // Treble splits the splash into two bright ballistic ejecta.
        float splash=smoothstep(.0,.14,age)*(1.-smoothstep(.91,1.78,age));
        float launch=.54+.39*e+.21*M+.26*H+.37*strain+1.21*crest;
        float dx1=abs(dx)-.15*age;
        float y1=age*(launch-.78*age);
        float fragment=beam(dx1,.027+.37*blur)*beam(y-y1,.019+.014*H);
        float crown=beam(abs(dx)-.074*age,.018+.4*blur)*beam(y-.72*y1,.04);
        drop+=mix(light,vec3(.94,1.,.84),.34)*splash*(fragment*(1.1+1.4*S)+.88*crown);
        float d=length(vec2(dx,y*z*.97/spacing));
        float ring=beam(d-radius,.029+blur)+.5*beam(d-.62*radius,.018+blur);
        float spout=beam(abs(dx)-age*.41,.022+blur)*beam(y-age*(1.09-1.33*age),.031);
        drop+=light*(ring*(1.38+.48*B)+spout*1.57)*smoothstep(0.,.16,age)*(1.-smoothstep(.17,1.07,age));
        drop+=light*beam(dx,.036+.47*blur)*beam(y-.11,.26)*surge*(1.+.74*B);
        float fade=smoothstep(.19,.83,z)*(1.-smoothstep(7.,11.,z));
        col+=drop*(.31+1.17*beam(z,4.6))*fade*(1.-smoothstep(.22,.286,abs(dx)));
    }
    return col;
}
`,
        // 21. Sea Urchin
        `// A drifting colony. Pass each individual on alternating sides. Project
// tilted rings of tapered quills behind and in front of its enamel shell.
vec3 urchin(vec3 sea,vec2 q,float phase,float depth,float aa,float cold){
    float r=max(.0003,length(q));
    if(r>1.55)return sea;
    float a=atan(q.y,q.x+.00001);
    float recoil=sin(11.2*AGE)*exp(-4.13*AGE);
    float body=.312+.067*B+.026*K+.087*recoil;
    float spin=.39*DRIVE+phase;
    float gather=smoothstep(.11,.82,NWBUILD);
    float freeFall=smoothstep(.02,.39,NWDROP)*smoothstep(-.16,.21,1.-NWDROP-.083*depth);
    float rayPhase=5.*(a-spin)+.47*sin(.53*GLIDE+phase);
    float petal=.5+.5*cos(rayPhase);
    float bloom=sat(gather+.42*freeFall+.11*NWTONE-.16*NWBREAK);
    float lean=.36*sin(.52*T+phase)+.11*M*cos(.68*T-depth);
    vec3 col=sea+vec3(.153,.016,.092)*beam(r-body,.34)*(1.-smoothstep(.94,1.41,r));
    float charge=exp(-1.79*AGE)*beam(r-.25-1.86*AGE,.117);
    float viewDepth=1./(.83+depth);
    float flex=.23*M+.091*STRIKE;
    for(int i=0;i<10;i++){
        float layer=(float(i)+.5)*.1;
        if(i==5){
            float nz=sqrt(max(0.,1.-sq(r/body)));
            vec3 normal=vec3(q/body,nz);
            normal.yz=turn(lean)*normal.yz;
            float facing=sat(dot(normal,vec3(-.49,.67,.56)));
            vec2 cells=vec2((atan(normal.y,normal.x+.00001)-spin)*15./TAU,acos(clamp(normal.z,-1.,1.))*5.1);
            cells.x+=.5*mod(floor(cells.y),2.);
            float dotDist=length(fract(cells)-.5);
            vec3 shell=vec3(.044,.009,.079)+vec3(.45,.045,.19)*(sq(facing)+.92*sq(1.-nz));
            shell+=vec3(.74,.36,.13)*beam(dotDist-.31,.066)*(.52+.31*M);
            shell+=vec3(.13,.91,1.)*beam(dotDist,.13)*(.47+.52*H);
            shell+=vec3(.073,.61,.86)*pow(facing,14.);
            col=mix(col,shell,1.-smoothstep(body-aa,body+aa,r));
        }
        float theta=PI*layer;
        float impulse=exp(-2.71*AGE)*sin(12.8*AGE+theta*.83);
        float count=floor(7.+31.*sin(theta));
        float bend=sin(3.*a-.94*T+theta*4.);
        float delta=(r-body)*(.19+flex+.094*impulse)*bend+.047*sin(6.*r-.94*T+theta);
        // Five ambulacral sectors comb the quills into fans, then release
        // a crown of detached bioluminescent tips across the water.
        delta+=.126*bloom*sin(rayPhase)*smoothstep(.19,.74,r)+.39*freeFall*(r-body);
        float longitude=(a-spin-2.4*float(i)-delta-.31*sin(.61*T+theta))*count/TAU+.5;
        vec2 id=vec2(mod(floor(longitude),count),float(i));
        float seed=hash(id),hue=hash(id+8.);
        float u=fract(longitude)-.5;
        float side=r*u*TAU/count;
        float lat=theta+lean*sin(a+theta)*sin(theta);
        float scale=sin(lat)/(1.+.51*viewDepth*cos(lat));
        float energy=past(seed,sat(.13*(1.-layer)+.027*depth));
        float root=body*scale;
        float tip=scale*(.542+.139*seed+.279*energy+.132*B+.063*K+.076*bend+.082*STRIKE*hue+.137*impulse);
        tip=mix(tip,max(root+.07,tip*(.64+.72*petal)),bloom);
        tip+=scale*.14*freeFall*(1.-petal);
        float extension=max(.0,tip-1.22);
        tip=max(tip-extension*extension/(.18+extension),root+.028);
        float h=sat((r-root)/max(.002,tip-root));
        float width=(.004+.016*(1.-h))*(.79+.52*layer);
        float shaft=length(vec2(side,r-clamp(r,root,tip)));
        float flight=.32*freeFall*(.31+.69*seed)*smoothstep(.41,.9,petal);
        float bulb=length(vec2(side,r-min(1.435,tip+flight)));
        float tether=beam(side,.0035+.3*aa)*step(tip,r)*step(r,tip+flight);
        float radius=(.008+.011*hue+.006*H+.005*S)*(.61+.71*layer);
        float spec=beam(side+.38*width,.33*width+.12*aa);
        float electric=beam(h-fract(.59*DRIVE+.25*theta+.16*seed),.091);
        float bead=beam(h-.74-.14*sin(1.73*SHIMMER+theta+.51*hue),.043);
        float slope=side/max(.002,width);
        float detail=.58+.42*sat(.72*cos(theta)+.64*sin(a-spin)+.33);
        float ring=beam(fract(h*8.+.46*seed)-.42,.11);
        vec3 ink=mix(vec3(1.,.049,.18),vec3(.39,.051,.72),.5+.48*sin(3.*a+theta*2.+.53*T));
        vec3 lamp=mix(vec3(1.47,.39,.082),vec3(.06,.87,1.32),smoothstep(.51,.88,hue));
        vec3 quill=ink*(.16+.86*spec+.076*sq(sin(48.*h)))+lamp*(.47*electric+.38*beam(h-.86,.04)+.33*charge);
        quill*=detail;
        quill+=lamp*(.28*ring*spec+.37*charge+.065*ring+.74*bead*(H+.89*S));
        quill+=vec3(.91,.78,.97)*beam(slope+.53,.19)*(.19+.39*bead);
        float helix=etch(5.*h+.24*slope-.39*SHIMMER,.081);
        quill+=opal(.24*h+.32*hue+.28*layer)*helix*(.51+.42*electric+.63*charge);
        lamp=mix(lamp,lamp.zxy,cold);
        quill=mix(quill,quill.zxy,cold);
        float vis=(.18+.82*layer)*(1.-smoothstep(.29,.5,abs(u)))*smoothstep(.04,.28,scale);
        float alpha=1.-smoothstep(width-aa*.6,width+aa*.6,shaft);
        col=mix(col,quill*vis,alpha*.86);
        col+=lamp*vis*(.44*tether+beam(bulb,radius)*(.96+energy+.71*S)+.14*sq(beam(bulb,3.8*radius)));
        col+=vec3(1.,.9,.68)*vis*beam(bulb,.44*radius)*(.65+.81*H);
        col+=lamp*vis*beam(bulb-radius*1.26,.22*radius)*(.23+.56*charge);
    }
    return col;
}
vec3 paint(vec2 p){
    float t=.18*DRIVE+.073*clock.y;
    vec2 view=turn(.24*sin(.43*T))*p*.66;
    vec3 rd=normalize(vec3(view,1.));
    vec2 camera=vec2(.26*sin(.64*T),.29*cos(.59*T));
    float shafts=noise2(vec2(6.*view.x-2.1*view.y+.15*T,.26*view.y+.06*T));
    vec3 col=vec3(.002,.011,.029)+vec3(.008,.152,.193)*beam(view.y-.63,.65)*(.21+1.56*sq(shafts));
    if(view.y>.04){
        vec2 ceiling=vec2(view.x,.65)/view.y+vec2(camera.x*.32,t*.87);
        vec2 crest=ceiling+vec2(.16*sin(2.*ceiling.y+.53*T),.13*cos(3.*ceiling.x-.58*T));
        float caustic=abs(noise2(2.84*crest)-.51);
        col+=vec3(.022,.19,.23)*beam(caustic,.051)*smoothstep(.17,1.19,view.y);
    }
    if(view.y<-.09){
        vec2 floorUV=vec2(view.x,1.)/(-view.y)+vec2(camera.x,t*2.54);
        float reef=abs(noise2(1.21*floorUV+sin(floorUV.yx+.31*T)*.37)-.52);
        col+=vec3(.005,.081,.096)*smoothstep(.11,.92,-view.y)*beam(reef,.046);
    }
    for(int i=3;i>=0;i--){
        float f=float(i),n=floor(t)+f;
        float z=(n-t+.62)*2.54;
        if(z<.05)continue;
        vec2 center=vec2((mod(n,2.)-.5)*(1.29+.23*cos(n*2.+T*.39)),.31*sin(n*2.13+T*.52));
        float drift=.47*GLIDE+.71*n;
        center=turn(.83*NWBUILD*sin(drift)+.67*NWDROP*cos(drift))*center;
        center+=camera*(1.-.37*NWBREAK);
        // Project the shell on its own camera-facing tangent plane.
        vec3 axis=vec3(center,z);
        float depth=length(axis);
        axis/=depth;
        vec3 right=normalize(vec3(axis.z,0.,-axis.x));
        vec3 up=cross(axis,right);
        float cosine=dot(rd,axis);
        float size=1.025+.12*sin(n*2.31);
        vec2 q=vec2(dot(rd,right),dot(rd,up))*depth/(size*max(.19,cosine));
        float fade=smoothstep(.16,.92,z)*(1.-smoothstep(3.,9.05,z));
        // Smaller juveniles pass just above and below the main shoal.
        float side=2.*mod(n,2.)-1.;
        vec2 offset=vec2(-.84*center.x+.24*cos(.67*T+n),side*(1.33+.29*sin(.79*T+n)));
        vec2 young=(view*(z+.61)-offset)/.53;
        float school=fade*(1.-smoothstep(4.,6.8,z));
        if(school>.001 && dot(young,young)<2.4)
            col=mix(col,urchin(col,young,n*3.47+.88,z+.61,1.14*pixel()*(z+.61),.79),school*.87);
        float pass=smoothstep(.24,.63,cosine)*fade;
        if(pass>.001)col=mix(col,urchin(col,q,n*1.73,depth,.66*pixel()*depth,.04),pass);
        vec2 plankton=view*z+camera-vec2(.04,.11)*SHIMMER;
        col+=vec3(.23,.67,.72)*fade*stars(plankton,5.);
        vec2 cell=floor(plankton);
        float seed=hash(cell);
        vec2 local=fract(plankton)-.22-.56*vec2(seed,hash(cell-7.2));
        float d=length(local);
        float radius=.018+.044*seed+.007*H;
        float bubble=beam(d-radius,.003+.16*z*pixel())*(.37+.57*beam(local.y-radius*.68,.016));
        float glint=beam(length(local-radius*vec2(-.42,.68)),.009);
        col+=vec3(.21,.71,.83)*(bubble*.37+glint*.92)*fade*smoothstep(.58,.93,seed);
    }
    return col;
}
`,
        // 22. Vortex
        `// Look into a turning bore of liquid pigment. Trace the inner surface
// by inverse radius and read its relief in the frame of the moving current.
vec3 paint(vec2 p){
    float run=1.04*RUSH;
    float lunge=sin(9.73*AGE)*exp(-4.87*AGE);
    float bank=.18*T+.23*sin(.38*T)+.047*lunge;
    vec3 ray=normalize(vec3(turn(bank)*p,1.34+.24*sin(.28*T)+.19*lunge));
    ray.xz=turn(.31*sin(.49*T)+.11*sin(.91*T))*ray.xz;
    ray.yz=turn(.27*cos(.57*T))*ray.yz;
    // Multiply the outgoing direction by a moving conjugate focus.
    // The second eye enters the frame in counter-rotation, then the
    // two currents collide and merge as the release travels past.
    float charge=smoothstep(.08,.79,NWBUILD);
    float crossfade=smoothstep(.045,.44,NWDROP)*(.22+.78*smoothstep(.0,.36,1.-NWDROP));
    float split=sat(charge*(1.-.79*crossfade)+.15*NWTONE*(1.-NWBREAK));
    float axis=.36*sin(.37*GLIDE)+.76*crossfade;
    vec2 focus=turn(axis)*ray.xy+vec2(.284*split,0.);
    vec2 other=vec2(1.-.432*split,0.)-split*focus*vec2(1.,-1.);
    vec2 twin=mat2(other.x,other.y,-other.y,other.x)*focus;
    twin/=sqrt(.061+dot(other,other));
    ray=normalize(vec3(turn(-axis)*twin,ray.z*(1.-.18*split)));
    float radius=max(.0004,length(ray.xy));
    vec2 dir=ray.xy/radius;
    float z=ray.z/radius;
    float depth=log(.72+max(0.,z));
    float drift=depth+.38*run;
    vec2 center=vec2(.23*cos(drift*2.2+.31*T),.27*sin(drift*1.73+.21*T));
    dir=normalize(dir+center);
    float a=atan(dir.y,dir.x+.00001);
    float energy=past(.5+.48*sin(3.*a+.91*depth),sat(.3*depth));
    float surge=beam(depth-.14-AGE*2.4,.19)*exp(-2.2*AGE);
    float undertow=beam(depth-2.89+5.41*AGE,.31)*exp(-1.98*AGE);
    float tide=.21*sin(.48*T)+.14*cos(.29*DRIVE);
    float tension=.18*sin(2.*a+drift+T*.42)*M+.086*sin(3.*a-T)*STRIKE;
    float spin=a+depth*(1.84+tide-.54*NWBREAK+.37*crossfade)-.61*DRIVE+.39*sin(drift*2.36)+.19*B*sin(2.*a+drift);
    spin+=tension+.28*undertow-.31*surge;
    spin+=.17*sin(spin*3.-.91*T+1.6*depth)+.086*cos(5.*drift+spin*2.);
    float scallop=cos(5.*spin+.89*sin(2.*spin+drift));
    float relief=.132*scallop+.047*sin(9.*spin-2.14*drift);
    float path=drift+relief*(.87+.46*M+.19*STRIKE)+.096*surge+.11*undertow;
    vec2 flow=vec2(cos(spin),sin(spin))*(2.03+.19*sin(path*3.));
    vec2 knot=flow+vec2(.86*path,-.49*path);
    float curl=0.,foam=0.,weight=.49;
    for(int j=0;j<5;j++){
        knot+=.46*sin(1.37*knot.yx+vec2(.28,-.33)*T);
        float f=sin(knot.x-.67*knot.y+.23*T);
        curl+=weight*f;
        foam+=weight*abs(f);
        knot=mat2(1.58,1.16,-1.16,1.58)*knot+vec2(2.,-4.9);
        weight*=.51;
    }
    float phase=5.*spin+.79*sin(2.*spin+path)+curl*(.86+.71*M+.47*energy)+.53*path;
    phase+=.46*sin(3.*spin-.63*path)*(.52+.46*cos(.38*T));
    float crest=sin(phase)+.31*sin(phase*2.+curl);
    float ridge=beam(crest-.09,.16+.092*H);
    float vein=beam(sin(5.*phase+4.73*curl-.49*T),.16+.14*energy);
    float thread=beam(sin(13.*phase+6.2*curl+.66*SHIMMER),.19+.094*S);
    // A sequence of wave fronts travels outward over the ridged wall.
    float wave=6.6*(drift+.52*relief)+.61*curl+.56*sin(3.*spin+.48*drift);
    float ledge=sin(wave);
    float rim=beam(ledge-.69,.18)*smoothstep(-.19,.31,cos(wave));
    float height=.52*crest+.36*curl+.14*foam+.18*ridge+.031*vein+.29*ledge+.09*rim;
    vec3 normal=normalize(vec3(vec2(dFdx(height),dFdy(height))*radius*.092/pixel(),1.));
    vec2 key=turn(.33*SHIMMER)*vec2(-.44,.544);
    float gleam=pow(sat(dot(normal,vec3(key,.714))),11.);
    float bounce=pow(sat(dot(normal,vec3(.66,-.52,.54))),6.);
    float shade=(.39+.61*sat(dot(normal,vec3(.21,.67,.71))))*(.67+.33*ledge);
    vec3 ink=mix(vec3(.004,.042,.17),vec3(.022,.72,.56),.5+.49*cos(phase+.58));
    ink=mix(ink,vec3(1.48,.174,.028),smoothstep(-.07,.89,sin(2.*spin+path+.79*curl)));
    vec3 pearl=mix(ink,vec3(1.2,.85,.48),.67);
    float lace=(.41*vein+.22*thread+.33*foam)*(.21+.79*sq(cos(phase)));
    vec3 col=ink*shade*(.056+.18*sq(crest)+lace+.84*ridge)*(.65+.65*energy);
    col+=pearl*(.39*ridge+.92*gleam+.26*bounce+.41*rim)*(.51+.54*H+.35*B+.48*surge)*(.69+.31*ledge);
    float tendrils=plait(12.*spin/TAU,4.1*path+.61*curl,2.*spin-.74*SHIMMER);
    float whirl=etch(.82*path+5.*spin/TAU+.13*curl,.053);
    col+=opal(.15*path+.22*ridge)*(tendrils*.22+whirl*.49)*shade*(.37+energy+.49*surge);
    vec2 cell=vec2(spin*72./TAU,path*8.);
    float fleck=hash(vec2(mod(floor(cell.x),72.),floor(cell.y)));
    vec2 spark=fract(cell)-.5;
    col+=vec3(1.38,.91,.52)*beam(spark.x,.087)*beam(spark.y,.17)*smoothstep(.78,1.,fleck)*(1.39+S);
    // A broken wave peels away from the wall. Its near lip occludes the
    // farther folds, and casts a shadow into the receding trough.
    float angle=a+.28*sin(.31*T)+.23*sin(drift*1.42+a*3.);
    float lip=3.*angle+crossfade*1.23+3.27*drift-.34*SHIMMER+.13*foam+.79*surge;
    float curlZ=.19*sin(2.*angle+.56*run)+.09*energy;
    float ridgeZ=sin(lip)-curlZ;
    float foldMask=smoothstep(-.14,.52,cos(lip))*smoothstep(-.62,.18,sin(4.*drift+angle));
    float shadow=beam(ridgeZ+.21,.22)*foldMask;
    float edgeLight=beam(ridgeZ,.031+.029*H);
    float twinkle=beam(sin(30.*drift+15.*angle+.92*SHIMMER),.19+.17*S);
    col*=1.-shadow*.61;
    col+=foldMask*pearl*(edgeLight*(.58+twinkle*(.73+1.46*S)+.62*undertow)+.12*beam(ridgeZ,.14));
    col+=foldMask*ink*beam(ridgeZ-.056,.022)*(.48+H);
    col*=smoothstep(.051,.32,radius)*(.57+.72*beam(depth-.91,.88));
    col+=vec3(.023,.48,.82)*beam(radius,.15)*(.19+.23*B);
    col+=vec3(1.4,.46,.09)*beam(radius-.087-.028*K,.049)*(.23+.91*ridge+.42*vein);
    return col;
}
`,
        // 23. Beat Blocks
        `// Traverse the equalizer as a height field. Each cell is visited in ray
// order, so taller pistons hide the pads and LED strips behind them.
float piston(vec2 cell,float travel){
    vec2 q=cell+.5-vec2(1.39*sin(.24*(cell.y+.5)),travel+4.);
    float r=length(q);
    float f=.026+.94*fract(.122*abs(q.x)+.19);
    float pressure=past(f,min(.96,r*.063));
    float ring=.5+.5*sin(1.37*r-3.21*DRIVE);
    float chord=.5+.5*cos(1.27*cell.x+.83*cell.y-1.12*T);
    float drum=beam(r-.6-10.6*AGE,.96)*exp(-1.84*AGE);
    float rise=.5+.5*cos(.31*T);
    float banks=smoothstep(.72,2.42,abs(q.x));
    float hit=pressure*(.79+.56*M)+sq(ring)*(.58+.53*B)+.62*chord;
    hit+=.97*drum+.53*STRIKE*chord+.22*K*beam(q.x,3.);
    // The central trench stays clear, including for horizontal camera rays.
    return .15+hit*(.42+.55*banks)+banks*(.29+1.49*rise*(.27+.73*chord)+.76*sq(chord));
}
vec3 paint(vec2 p){
    float travel=1.94*RUSH;
    float close=smoothstep(.11,.56,NWBUILD)*(1.-.24*NWBREAK);
    float eject=smoothstep(.02,.46,NWDROP);
    float high=.5-.5*cos(.31*T);
    high=mix(high,.11+.074*sin(.49*GLIDE),close);
    high=mix(high,.71,eject*.84);
    float pitch=.227+.743*high+.113*sin(.67*T)-.31*close+.079*eject;
    vec3 rd=normalize(vec3(turn(.149*sin(.57*T)+.063*sin(.71*DRIVE))*p,1.61));
    rd.yz=turn(pitch)*rd.yz;
    rd.xz=turn(.31*sin(.37*T)-.27*cos(.24*travel))*rd.xz;
    vec3 ro=vec3(1.39*sin(.24*travel),2.83+2.6*high+.15*B+.091*sin(.73*T),travel);
    vec3 fog=vec3(.021,.12,.18);
    vec3 col=mix(vec3(.006,.009,.037),fog,beam(rd.y,.26));
    col+=vec3(.96,.19,.042)*beam(rd.y-.018,.073)*beam(rd.x+.24,.46);
    col+=space(rd.xy*.68+vec2(.021*T,0.))*smoothstep(.037,.19,rd.y);
    vec3 sky=col;
    vec2 origin=ro.xz;
    vec2 cell=floor(origin);
    vec2 direction=sign(rd.xz);
    vec2 inv=1./max(abs(rd.xz),vec2(.00001));
    vec2 nextT=(.5+direction*(cell+.5-origin))*inv;
    float nearT=0.;
    vec2 face=vec2(0.);
    for(int i=0;i<19;i++){
        float farT=min(nextT.x,nextT.y);
        // The two banks of pistons grow toward each other, opening from
        // the far end on the drop. One traversal resolves both surfaces.
        float relay=smoothstep(-.12,.18,1.-NWDROP-.074*max(0.,11.-(cell.y-travel)));
        float canopy=close*(1.-eject*relay);
        float span=mix(19.,6.81,canopy)+.47*cos(.63*cell.y-.86*GLIDE);
        span=max(span,ro.y+2.74);
        float height=min(.472*span,piston(cell,travel));
        float cap=rd.y<-.00001 ? (ro.y-height)/(-rd.y) :
            (ro.y+nearT*rd.y<height ? nearT-1. : farT+1.);
        float upper=rd.y>.00001 ? (span-height-ro.y)/rd.y :
            (ro.y+nearT*rd.y>span-height ? nearT-1. : farT+1.);
        bool overhead=upper<cap;
        cap=min(upper,cap);
        if(cap<farT){
            float hit=max(cap,nearT);
            vec3 at=ro+hit*rd;
            if(overhead)at.y=span-at.y;
            vec2 uv=at.xz-cell-.5;
            vec2 inset=.5-abs(uv);
            float border=min(inset.x,inset.y);
            float corner=length(max(abs(uv)-.41,0.));
            float elev=height-at.y;
            float side=dot(face,vec2(.42,.88));
            float n=hash(cell);
            float strength=sat((height-.38)*.41);
            float signal=beam(length(cell+.5-vec2(ro.x,travel+4.))-.6-10.6*AGE,.96)*exp(-1.84*AGE);
            signal+=eject*beam(cell.y-travel-11.*NWDROP,1.39);
            float chase=beam(fract(.137*cell.y+.079*cell.x-.56*SHIMMER)-.5,.14);
            float hue=.5+.47*cos(.43*cell.x-.15*cell.y+.43*T);
            vec3 neon=mix(vec3(.015,.19,1.12),vec3(.016,1.11,.62),hue);
            neon=mix(neon,vec3(1.46,.196,.022),smoothstep(.48,.91,strength+.074*n));
            if(overhead)neon=mix(neon.zxy,opal(.19*cell.y+.14*cell.x),.23+.24*NWTONE);
            vec3 glint=mix(neon,vec3(1.33,.97,.62),.6);
            float aa=min(.054,pixel()*hit*.42);
            if(cap>=nearT){
                float nx=piston(cell+vec2(sign(uv.x),0.),travel);
                float nz=piston(cell+vec2(0.,sign(uv.y)),travel);
                vec2 shade=clamp((vec2(nx,nz)-height)*1.54,0.,1.)*(1.-smoothstep(vec2(0.),vec2(.49),inset));
                float occlusion=1.-(1.-shade.x)*(1.-shade.y);
                float rim=beam(border-.066,.012+.48*aa);
                float groove=beam(border-.119,.016+.27*aa);
                float bevel=beam(border-.023,.011+.32*aa);
                float shine=beam(.17*at.x+.083*at.z-.083*travel-.81*sin(.77*T),.28);
                float pad=1.-smoothstep(.226,.254,max(abs(uv.x),abs(uv.y)));
                col=neon*(.136+.74*strength+.24*n)*(.84+.24*uv.y);
                col+=glint*(.43*bevel+rim*(.42+.57*H)+.54*shine);
                float keycap=max(abs(uv.x),abs(uv.y));
                float trace=beam(keycap-.121-.19*signal,.011+aa*.27);
                col+=neon*pad*(.11+.47*H+.53*S*n)*strength;
                col+=glint*(trace*(.1+.59*chase+.93*signal)+.21*pad*signal);
                vec2 matrix=uv*13.;
                float bit=step(abs(uv.y),strength*.23+.027)*step(abs(uv.x),.23);
                col+=opal(.18*cell.x+.31*cell.y)*bit*(.17+.82*signal+.42*chase)*
                    inlay(matrix,.27*SHIMMER);
                // Light travels around the contact pads, charging the next bank.
                float litEdge=etch(.47*(uv.x-uv.y)+.18*cell.y-.42*SHIMMER,.138);
                float circuit=beam(keycap-.31,.008+aa*.42);
                float nodes=etch((uv.x+uv.y)*5.,.161)*beam(keycap-.36,.019+aa*.22);
                col+=opal(.135*cell.x+.31*n+.12*signal)*(circuit+.73*nodes)*(.27+.47*strength+1.71*litEdge);
                col*=1.-.73*groove;
                col*=smoothstep(-.004,.021+aa,border)*(1.-.73*occlusion);
                col*=1.-.59*smoothstep(.081,.108,corner);
            }else{
                float u=dot(uv,face.yx);
                float h=sat(elev/height);
                float bevel=beam(abs(u)-.46,.014+aa*.32);
                float rib=beam(fract(8.*elev)-.5,.103+aa);
                float stripe=beam(elev-.085,.026+.007*H);
                float rail=beam(abs(u)-.367,.016+.23*aa);
                col=neon*(.024+.26*side)*(.41+.59*beam(elev,.46)+.13*rib);
                col+=neon*(.31*bevel+.14*beam(elev-.17,.054)+.25*beam(elev,.17));
                col+=glint*stripe*(.74+.64*M+.36*STRIKE);
                col+=neon*rail*step(.52,n)*(.29+.63*S)*rib;
                float meter=beam(fract(6.*at.y)-.5,.19);
                float sweep=beam(h-.18-.72*chase,.09);
                col+=neon*meter*(.13+.65*sweep+.81*signal)*(.24+.76*H+.35*S);
                col+=glint*rail*.57*sweep;
                col*=1.-.61*h;
            }
            float haze=smoothstep(5.4,14.6,hit);
            col=mix(col,sky,haze);
            break;
        }
        face=nextT.x<nextT.y ? vec2(1.,0.) : vec2(0.,1.);
        cell+=face*direction;
        nearT=farT;
        nextT+=face*inv;
        if(farT>14.6 || (close<.01 && ro.y+farT*rd.y>7.7))break;
    }
    return col;
}
`,
        // 24. Oscilloscope
        `// A three-dimensional phase portrait on phosphor glass. Each sweep lives
// at its own depth and tilt. Solve the perspective projection of a sinusoidal 3D loop.
float voltage(float u){
    float k=floor(95.*sat(u)),x=fract(95.*sat(u));
    float a=sampleAt((k-1.)/95.),b=sampleAt(k/95.);
    float c=sampleAt((k+1.)/95.),d=sampleAt((k+2.)/95.);
    return mix(b,c,x)+.5*x*(1.-x)*mix(2.*b-a-c,2.*c-b-d,x);
}
vec3 paint(vec2 p){
    float tune=smoothstep(.08,.89,NWBUILD);
    float quiet=smoothstep(.08,.91,NWBREAK);
    float flip=smoothstep(.023,.42,NWDROP);
    float roll=.31*sin(.51*T)+.15*sin(.21*DRIVE)+1.51*smoothstep(1.,1.61,res.y/res.x);
    vec2 ray=turn(roll)*p*.64;
    float travel=.88*DRIVE+.66*clock.y;
    vec3 green=vec3(.049,1.14,.64),blue=vec3(.024,.52,1.34),amber=vec3(1.65,.38,.056);
    vec2 drift=vec2(.17*sin(.51*T),.11*cos(.62*T));
    ray-=drift;
    float r=length(ray);
    float d=1./max(r,.021);
    float theta=atan(ray.y,ray.x+.00001);
    float surge=exp(-1.56*AGE)*beam(d-.52-11.*AGE,.53);
    float phi=theta+.29*sin(d*.58+.21*T)+.087*surge;
    vec2 grid=vec2(phi*24./TAU,d+travel);
    vec2 g=abs(fract(grid+.5)-.5);
    float wire=beam(g.x,.022)+beam(g.y,.013);
    float tick=beam(fract(grid.x*5.+.5)-.5,.062)*step(g.y,.064);
    vec3 col=vec3(.001,.011,.019)+green*(.079*wire+.18*tick+.061*beam(r,.36)+.49*wire*surge)*
         (1.-smoothstep(4.,12.,d));
    col+=green*.12*beam(r,.093);
    for(int i=11;i>=0;i--){
        float n=floor(travel)+float(i);
        float z=n-travel;
        if(z<.16)continue;
        float e=past(.5+.46*sin(.71*n),.077*z);
        float shock=beam(z-6.32+10.8*AGE,.86)*exp(-1.51*AGE);
        // Turn a single quadrature ellipse into crossed Lissajous cages.
        // Change harmonics in depth order so neighbouring sweeps interlock.
        float flood=flip*smoothstep(-.17,.22,1.-NWDROP-.072*z);
        float pair=mod(n,2.)*2.-1.;
        float harmony=tune*(.65+.29*cos(.72*n-.4*GLIDE));
        float phase=.46*n-.73*T+.43*shock+flood*pair*1.31;
        float tilt=.52*sin(.58*n+.38*T)+.19*sin(.41*T)+.17*STRIKE*sin(n+.46*T);
        tilt=mix(tilt,.31*sin(.39*T)+.084*n,.81*quiet);
        tilt+=pair*(.72*harmony+1.32*flood)+.37*tune*sin(.42*n+.56*GLIDE);
        vec2 q=turn(tilt)*ray;
        vec2 origin=vec2(.32*sin(.8*n-.29*T),.29*cos(.61*n-.46*T));
        float span=1.43+.39*B+.116*K+.24*sin(.52*n+.64*T)+.26*shock;
        float stretch=.59+.32*M+.29*e+.18*shock;
        float lean=.31*cos(phase);
        float arc=.74+.36*cos(.52*n-.29*T)+.16*M;
        arc*=1.+.46*tune-.51*quiet;
        span*=1.-.21*quiet-.24*harmony;
        stretch*=1.+.29*flood+.28*quiet;
        // x = span sin(u), z = z0 + lean*x + arc cos(u).
        // Invert the ray equation A sin(u) + C cos(u) = D.
        float A=span*(1.-q.x*lean);
        float C=-q.x*arc;
        float D=q.x*z-origin.x;
        float amp=max(.0001,length(vec2(A,C)));
        float scan=asin(clamp(D/amp,-1.,1.));
        float bias=atan(C,A+.00001);
        vec3 ink=mix(green,blue,.5+.49*sin(.64*n+.41*T));
        for(int j=0;j<2;j++){
            float u=(j==0?scan:PI-scan)-bias;
            float sn=sin(u),cs=cos(u);
            float dz=z+span*lean*sn+arc*cs;
            float fade=smoothstep(.16,1.28,dz)*(1.-smoothstep(7.,11.,z))*smoothstep(.16,.94,z);
            float a=2.*u+phase+.26*B;
            float b=3.*u-.71*T+.24*n;
            float c=5.*u+.56*T;
            float osc=.057+.11*e+.054*STRIKE;
            float carrier=stretch*(1.-.8*quiet-.51*harmony);
            float third=.23*(1.-.7*quiet)+.55*harmony;
            float fundamental=quiet*.97+.19*flood;
            osc*=1.-.62*quiet+.51*NWTONE;
            float y=carrier*sin(a)+third*cos(b)+osc*sin(c)+fundamental*cs;
            float dx=A*cs-C*sn;
            float dy=2.*carrier*cos(a)-3.*third*sin(b)+5.*osc*cos(c)-fundamental*sn-q.y*(span*lean*cs-arc*sn);
            float yError=origin.y+y-q.y*dz;
            float stepT=clamp(-yError*dy/(dx*dx+dy*dy+.0001),-.16,.16);
            float xError=clamp(D,-amp,amp)*(1.-.5*sq(stepT))+dx*stepT-D;
            float dist=length(vec2(xError,yError+dy*stepT));
            float spot=beam(sin(.5*(u-1.72*SHIMMER+.27*n)),.063+.044*H);
            float aa=pixel()*.36*max(.17,dz);
            float radius=.011+.006*H+.019*spot+.026*shock;
            float core=beam(dist,.004+.002*H+aa);
            float wall=beam(dist-radius,.003+.61*aa);
            float halo=beam(dist,.052+aa+.012*S);
            float gain=(.39+.79*e+.29*STRIKE+.42*spot)*fade*(.27+1.24*beam(dz,3.82));
            float spark=beam(sin(13.*u-.83*SHIMMER+1.4*n),.31);
            vec3 glow=mix(ink,vec3(.59,1.21,.84),.43*spot);
            col*=1.-.45*fade*(1.-smoothstep(.0,.026+aa,dist));
            col+=glow*gain*(core+.12*halo+.026*beam(dist,.133)+wall*(.36+.63*spark*(H+S)+shock));
            col+=vec3(.71,1.34,.97)*gain*(.48+1.64*spot+.26*S)*core;
            // Draw the two lower-intensity sidebands separately from the carrier.
            float deltaF=.047+.029*e+.014*sin(9.*u+1.73*T);
            deltaF+=.119*harmony*sq(sin(4.*u+.51*T))+.11*flood;
            float sideband=beam(dist-deltaF,.0027+aa);
            col+=opal(.24*n+.14*cos(u))*gain*sideband*(.23+.64*spot+.43*spark);
        }
    }
    vec2 uv=turn(roll)*p;
    float aspect=max(res.x,res.y)/min(res.x,res.y);
    float pos=.5+.47*uv.x/aspect;
    float sampleY=voltage(pos);
    float y=uv.y-.16*sin(.91*T+uv.x*1.37)-(.66+.68*B)*sampleY;
    float width=max(1.,length(vec2(dFdx(y),dFdy(y)))/pixel());
    float dist=y/width;
    float scan=beam(fract(pos-.41*SHIMMER)-.5,.059);
    col+=amber*(.61+.71*V+.67*STRIKE+scan)*(beam(dist,.0025+.32*pixel())+.13*beam(dist,.029));
    return col;
}
`,
        // 25. Quicksilver
        `// Dive between rotating beads. The reflected environment and the camera
// share one horizon, even as the near meniscus crosses the lens.
vec3 chromeRoom(vec3 ray,float t,float heat){
    float a=atan(ray.x,ray.z+1e-6);
    float y=ray.y+.25*sin(2.*a+.66*t)+.093*sin(5.*a-t);
    float key=ray.x-.41*ray.z+.12*sin(7.*ray.y+SHIMMER);
    vec3 ice=vec3(.022,.5,.78), flame=vec3(1.13,.09,.049);
    vec3 sky=mix(flame,ice,smoothstep(-.22,.1,y));
    vec3 metal=sky*(.046+.4*beam(abs(y)-.36,.22)+.31*beam(key,.21));
    metal+=vec3(1.18,1.62,1.7)*(beam(y-.47,.09)+.86*beam(y-.61,.014));
    metal+=vec3(1.48,.59,.16)*(beam(y+.28,.045)+.69*beam(y+.39,.018));
    metal+=vec3(.49,.86,1.)*(beam(key+.56,.044)+.78*beam(key-.69,.13))*(.46+heat);
    return metal;
}
// Project each centre on a normalized viewing ray. Smooth the radial
// fields in that plane, keeping depth for a spherical outer silhouette.
vec4 mercury(vec3 v,vec3 ray,float radius){
    vec3 perpendicular=v-ray*dot(v,ray);
    return vec4(perpendicular,radius*radius-dot(perpendicular,perpendicular));
}
vec4 fuse(vec4 a,vec4 b,float k){
    float j=sat(.5+.5*(b.w-a.w)/k);
    return mix(a,b,j)+vec4(0.,0.,0.,k*j*(1.-j));
}
// The silver flows from one bead to the next in the plane perpendicular
// to the view. A release breaks each filament into a train of pearls.
vec3 silverCenter(float f,float id,float t,vec2 aim){
    float z=.79*f;
    float seed=hash(vec2(id,23.));
    float surge=beam(z-3.7*AGE,.58)*exp(-1.22*AGE);
    float wound=smoothstep(.07,.94,NWBUILD);
    float release=beam(z-.38-5.7*(1.-NWDROP),1.43)*NWDROP;
    float a=id*2.4+t*(.48+.29*seed)+.55*sin(t+id);
    float spiral=id*2.67+.89*GLIDE+.51*sin(.47*t);
    vec2 radial=mix(vec2(cos(a),sin(a)),vec2(cos(spiral),sin(spiral)),.77*wound*(1.-NWDROP));
    vec2 center=turn(.67*release+.11*NWTONE)*radial;
    center*=.87+.19*sin(t*1.23+id)+.093*B+.072*K+.17*surge+.42*release+.16*NWBREAK;
    return vec3(center+aim*min(1.,f*.57),z);
}
vec3 paint(vec2 p){
    float t=.51*DRIVE+.41*T,travel=.51*DRIVE+.24*T+.31*GLIDE+.17*RUSH;
    vec2 aim=.27*vec2(cos(.59*t),sin(.78*t));
    vec3 ray=normalize(vec3(turn(.39*sin(t*.56))*p-aim,1.54));
    // Ribbons of reflected light stream past both sides of the flight path.
    float tube=1.6/max(.049,length(ray.xy));
    float angle=atan(ray.y,ray.x+.00001);
    float zRoom=tube*ray.z+.79*travel;
    float slope=sin(3.*angle+.96*zRoom+.63*sin(zRoom*.71+t));
    float rail=beam(slope,.074)+.26*beam(abs(slope)-.24,.044);
    vec3 col=chromeRoom(ray,t,M)*.16+space(ray.xy+.04*t)*.57;
    vec3 strip=mix(vec3(.026,.48,.66),vec3(.91,.104,.023),.5+.5*cos(angle+.46*t));
    float beacon=beam(sin(1.65*zRoom+.6*SHIMMER),.31);
    col+=strip*(.44*rail+.23*beam(slope,.33))*(.43+beacon+H*.44)*(1.-smoothstep(4.,12.,tube));
    col+=vec3(.063,.52,.63)*beam(length(ray.xy),.136)*(.31+M);
    vec3 previous=silverCenter(9.-fract(travel),floor(travel)+8.,t,aim);
    for(int i=7;i>=0;i--){
        float f=float(i)+1.-fract(travel),id=floor(travel)+float(i);
        float z=.79*f,seed=hash(vec2(id,23.));
        float note=past(seed,.113*f);
        float surge=beam(z-3.7*AGE,.58)*exp(-1.22*AGE);
        float a=id*2.4+t*(.48+.29*seed)+.55*sin(t+id);
        vec3 core=silverCenter(f,id,t,aim);
        vec3 stem=previous-core;
        previous=core;
        float release=NWDROP*(.43+.64*beam(z-.38-5.7*(1.-NWDROP),1.43));
        float radius=.266+.15*seed+.097*note+.043*B+.046*surge;
        float twist=a+1.31*t+id;
        vec3 axis=vec3(cos(twist),sin(twist),.67*sin(.97*t+id));
        axis=normalize(axis);
        vec3 wing=vec3(-axis.y,axis.x,.41*cos(t+id));
        float gap=radius*(.78+.52*sin(1.81*t+id)+.38*STRIKE+.42*surge+.64*release-.29*NWBUILD);
        vec4 fluid=fuse(mercury(-core+.43*gap*axis,ray,radius),
                        mercury(-core-gap*axis,ray,radius*.7),.67*radius*radius);
        vec3 spine=stem-ray*dot(stem,ray);
        float u=sat(-dot(core,spine)/max(.0001,dot(spine,spine)));
        float node=(5.+floor(3.*seed))*u-.48*SHIMMER;
        float stretch=sin(PI*u);
        float width=(.046+.108*NWBUILD+.022*note)*(1.-.46*stretch);
        float chain=smoothstep(.02,.6,NWDROP+.6*NWBREAK);
        float pearls=width*mix(1.,.036+1.23*beam(fract(node)-.5,.26),chain);
        vec4 link=mercury(-core-u*stem,ray,pearls);
        if(link.w>fluid.w-.041)fluid=fuse(fluid,link,.029);
        float reach=.42+.14*sin(1.37*t+id)+.16*H+.092*S+.23*release;
        vec3 bud=core+wing*reach;
        fluid=fuse(fluid,mercury(-bud,ray,.053+.064*note+.027*H),.028);
        vec4 bead=mercury(-core+wing*(reach+.13)+axis*.17,ray,.035+.033*note+.021*S);
        if(bead.w>fluid.w)fluid=bead;
        float fade=smoothstep(.07,.43,z)*(1.-smoothstep(4.1,6.29,z));
        float aa=max(.00004,pixel()*z*length(fluid.xyz)*1.1);
        col+=vec3(.064,.46,.52)*beam(fluid.w,.023)*.21*fade;
        if(fluid.w < -aa)continue;
        vec3 n=normalize(fluid.xyz-ray*sqrt(max(.00001,fluid.w)));
        float wave=dot(n,axis)*9.-4.*t;
        float amp=.016+.038*note+.083*surge+.043*K;
        n=normalize(n+amp*(axis*cos(wave)+wing*sin(12.*dot(n,wing)+2.*t)));
        vec3 r=reflect(ray,n);
        float rim=sq(sq(1.-abs(dot(ray,n))));
        vec3 metal=chromeRoom(r,t,H+.56*S+note*.31);
        float glint=sin(3.*atan(r.y,r.x+.00001)+.96*(z+.79*travel+1.7*r.z));
        metal+=strip*beam(glint,.094)*(.48+note);
        metal+=opal(seed+.18*u)*stretch*etch(node,.103)*(.23+.67*NWTONE);
        metal+=vec3(1.1,.84,.56)*rim*(1.16+.6*H);
        metal+=vec3(.05,.34,.45)*beam(r.z-.94,.042)*(.38+STRIKE);
        // A ribbed gallery reflected in the changing metal normal.
        vec2 gallery=vec2(12.*atan(r.x,r.z+.0001)/PI,5.*r.y-.17*SHIMMER);
        float slot=etch(gallery.x+.39*sin(4.1*r.y+T),.049);
        metal+=opal(.12*gallery.y+.28*r.x)*(.74*slot+.92*inlay(gallery,.43*T))*(.31+note+.67*rim);
        col=mix(col,metal*(1.-.057*z),smoothstep(-aa,aa,fluid.w)*fade);
    }
    return col;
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
    float travel=.76*GLIDE+.62*RUSH;
    float swing=.91*sin(.39*travel);
    float procession=.53*T+.34*GLIDE;
    float choir=smoothstep(.1,.85,NWBUILD);
    float hinged=choir*(1.-.88*NWDROP);
    float lift=.076*sin(.52*travel)+.025*B;
    p=turn((.095+.093*hinged)*sin(.51*travel))*p;
    p.y+=.086+.102*cos(.63*travel);
    p.x+=.117*swing;
    p*=.87-.025*B-.014*K;
    vec2 q=vec2(abs(p.x),p.y);
    float tiles=noise2(vec2(14.*q.x,169.*q.y)+.27*T);
    q.x+=.008*tiles*smoothstep(.0,.35,-q.y);
    float side=sign(p.x);
    float zWall=(.91-.17*side*swing)/max(.007,q.x);
    vec2 wall=vec2(fract(zWall/.87+travel)-.5,q.y*zWall+lift);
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
    // Longitudinal vault ribs intersect the overhead roof independently
    // of the passing arches. Use the same world position for the floor inlay.
    float roof=(1.19-lift)/max(.01,p.y);
    vec2 vault=vec2(abs(p.x*roof+.17*swing),roof/.87+travel);
    float ribbing=abs(fract(vault.y)-.5);
    float ridge=abs(vault.x-.61*ribbing);
    float ribMask=(1.-smoothstep(.56,.82,vault.x))*(1.-smoothstep(3.,6.,roof));
    float copper=beam(ridge,.013)+.43*beam(ridge-.042,.011)+.67*beam(vault.x,.024);
    col+=ribMask*(gilt*copper*(.32+.67*H+.62*S)+cobalt*beam(ridge,.14)*.31);
    float floorDepth=(.56+lift)/max(.01,-p.y);
    vec2 stone=vec2((p.x*floorDepth+.17*swing)*4.,(floorDepth/.87+travel)*2.);
    vec2 cut=abs(fract(stone)-.5);
    float path=step(.1,-p.y)*(1.-smoothstep(.83,.94,abs(stone.x*.25)));
    float runners=beam(abs(stone.x)-2.24,.037)+.38*beam(abs(stone.x)-2.,.06);
    float slab=hash(floor(stone));
    col=mix(col,vec3(.006,.011,.037)+cobalt*(.021+.068*slab)
        +gilt*(.12*beam(max(cut.x,cut.y)-.49,.022)+.61*runners),path*.91);
    float wave=beam(floorDepth-4.3*AGE,.45)*exp(-1.01*AGE);
    float paneRef=abs(sin(stone.x*2.1+1.6*sin(3.14*stone.y)+.21*SHIMMER));
    col+=path*(.08+.44*wave)*beam(paneRef-.64,.17)*mix(cobalt,gilt,.5+.5*cos(3.14*stone.y));
    vec2 rose=(p-vec2(-.025*swing,.061-.16*lift))/(.114+.016*B+.012*STRIKE);
    float r=length(rose);
    col+=vec3(.076,.085,.21)*beam(r,3.3);
    col+=glass(turn(-.09*T)*rose,.86)*(1.-smoothstep(.974,1.01,r))*(1.3+.83*M);
    col+=gilt*(1.56*beam(r-1.06,.033)+.38*beam(r-1.,.32));
    for(int i=7;i>=0;i--){
        float j=float(i);
        float z=.87*(j+1.-fract(travel));
        float note=past(.18+.47*hash(vec2(j+floor(travel),14.)),min(.94,z*.147));
        float chase=beam(z-.49-4.6*AGE,.48)*exp(-1.27*AGE);
        vec2 v=vec2(abs(p.x*z+.17*swing),q.y*z+lift);
        float toll=NWDROP*beam(z-.38-5.1*(1.-NWDROP),1.21);
        float archStep=.042*chase+.021*K+.018*B+.15*toll-.103*hinged;
        v.x*=1.-archStep;
        float roseBay=mod(j+floor(travel),4.);
        if(roseBay<.5){
            vec2 petal=vec2(p.x*z+.17*swing,v.y-.34);
            float rad=length(petal);
            float petals=cos(12.*atan(petal.y,petal.x+.00001)+.74*SHIMMER);
            float opening=.391+.041*B+.048*chase+.029*(.48+M)*petals;
            opening+=.139*toll-.135*hinged+.055*NWBREAK;
            float gate=atan(petal.y,petal.x+.00001);
            float flower=cos(6.*gate-.81*procession);
            opening+=.103*hinged*flower;
            petal=turn(.39*flower*hinged+.55*toll)*petal;
            float arch=smoothstep(-.13,.06,petal.y+.31)*smoothstep(opening,opening+.016,rad)
                *(1.-smoothstep(.741,.766,rad))*smoothstep(.23,.62,z)*(1.-smoothstep(4.,6.,z));
            vec3 mosaic=glass(turn(.22*T+.11*sin(.84*DRIVE))*petal/.79,note);
            mosaic+=gilt*(beam(rad-opening-.023,.009)+beam(rad-.733,.009));
            float tracery=plait(8.*rad,3.1*petals+.57*SHIMMER,.4*T);
            mosaic+=opal(.39*petals+.14*rad)*tracery*(.46+note+.5*chase);
            col=mix(col,mosaic,arch);
        }
        float reflected=step(v.y,-.56);
        v.y=abs(v.y+.56)-.56;
        float relief=ogive(v-vec2(0.,.19),.85)-.023*note;
        float edgeLight=beam(relief-.028,.013)*(.54+.45*sin(2.14*z-.84*T));
        vec2 backWall=v+.092*vec2(p.x*sign(p.x*z+.17*swing),p.y*(1.-2.*reflected));
        float inside=ogive(backWall-vec2(0.,.19),.85)-.023*note;
        float soffit=smoothstep(-.006,.006,inside)*(1.-smoothstep(-.006,.006,relief));
        float archTiles=beam(sin(51.*atan(v.y-.19,v.x+.047)),.18);
        vec3 masonry=mix(vec3(.014,.013,.036),cobalt,.093+.16*archTiles);
        masonry+=gilt*(.39*beam(inside,.009)+.021+.047*note);
        float front=smoothstep(.26,.65,z)*(1.-smoothstep(4.6,6.,z));
        col=mix(col,masonry,soffit*front*(1.-.77*reflected));
        float width=.005+pixel()*z*.38;

        float light=.24+.62*note+.42*M+.26*STRIKE+1.3*chase;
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
        float fade=front;
        float occlusion=beam(relief-.061,.11)*fade;
        col*=1.-occlusion*.97;
        float nave=beam(v.x-.876,.17)*beam(v.y+.072,.39);
        rib+=vec3(.18,.41,1.01)*edgeLight+cobalt*nave*.29+gilt*beam(v.x-.76,.009)*nave*(.78+note);
        // The two banks of censers swing inward in sequence. Their
        // chains pivot from the vault and the glass lanterns cast fans.
        float pendPhase=1.84*procession+.92*(j+floor(travel));
        float angle=.13+(.16+.35*hinged+.37*toll)*sin(pendPhase);
        float chainLen=.63+.12*NWBREAK-.12*note+.11*hinged;
        vec2 local=turn(angle)*vec2(v.x-.597,v.y-.836);
        float pendant=length(local+vec2(0.,chainLen));
        float lineOfLight=beam(local.x,.003+width*.42)*smoothstep(-chainLen-.009,-chainLen+.013,local.y)*(1.-smoothstep(.0,.02,local.y));
        float lantern=length((local+vec2(0.,chainLen))*vec2(1.52,.81));
        float widthLamp=.046+.027*choir+.039*toll;
        float prism=beam(lantern-widthLamp,.009)+beam(lantern,.042);
        rib+=gilt*prism*(.46+.91*NWTONE)+opal(.26*roseBay+.31*note)*beam(lantern,.12)*.47;
        float shaft=local.y+chainLen;
        rib+=bronze*beam(abs(local.x)+.21*shaft,.009+.06*abs(shaft))*
            smoothstep(.0,.08,-shaft)*beam(shaft,.26)*(.26+.39*hinged+.54*toll);
        rib+=opal(.17*roseBay+.08*v.y)*(lineOfLight*.69+
            beam(pendant-.029,.008)*1.37+.39*beam(pendant,.082))*(.43+note+chase);
        // Polished pipes rise from the aisle in stepped choirs. Every
        // second bay repeats the chord with its own spectrogram delay.
        float pipeX=(v.x-.68)*32.;
        float pipeId=floor(pipeX);
        if(pipeX>=0.&&pipeX<5.){
            float tone=past(.21+.085*pipeId,.126*z);
            float u=fract(pipeX)*2.-1.;
            float top=-.42+.078*pipeId+.34*tone+.14*M+.088*STRIKE+.086*chase+.16*choir+.17*toll;
            float mask=fade*smoothstep(-.54,-.48,v.y)*(1.-smoothstep(-.005,.006,v.y-top));
            float polish=beam(u+.33,.24)+.57*beam(u-.53,.09);
            vec3 tube=mix(vec3(.022,.016,.045),bronze,.14+.74*polish);
            tube+=gilt*(beam(v.y-top+.029,.008)+.46*beam(v.y+.48,.007));
            tube+=cobalt*beam(v.y-top+.076,.018)*beam(u,.4)*(.37+H+.52*S);
            col=mix(col,tube,mask*(1.-smoothstep(.81,1.,abs(u)))*mix(1.,.31,reflected));
        }
        col+=rib*fade*mix(1.,.19+.31*tiles,reflected);
    }
    float spokes=atan(q.y-.06,q.x+.0001);
    float rays=.3+sq(.5+.5*cos(33.*spokes+.35*T))*.44+.22*cos(63.*spokes-.18*T);
    col+=gilt*beam(r,.86)*(.37+rays*(.71+1.54*H))*(1.+.69*P);
    float floorFade=smoothstep(.088,.47,-p.y);
    col+=floorFade*gilt*(.18+.47*tiles)*beam(p.x,.097-.28*p.y);
    return col+vec3(.87,.58,.32)*stars(p+vec2(.032,-.058)*SHIMMER,14.)*(.5+H);
}
`,
        // 27. Star Forge
        `// Threads of hot gas orbit a line of protostars. Travel from one
// accretion plane to the next beneath the twin jets.
vec3 paint(vec2 p){
    float t=.39*T+.44*DRIVE;
    float travel=.15*T+.22*DRIVE+.18*GLIDE+.067*RUSH;
    vec2 v=turn(.41*sin(t*.32)-.21)*p*.77;
    vec2 gaze=.21*vec2(sin(.84*t),cos(.53*t));
    v+=gaze;
    vec3 cobalt=vec3(.051,.29,.86),rust=vec3(.91,.068,.014),gold=vec3(1.32,.53,.091);
    vec3 pearl=vec3(1.41,1.14,.74);
    vec2 gas=turn(.26*t-1.1*log(.14+length(v)))*v;
    float mist=fbm(gas*2.9+.24*t);
    vec3 col=space(p+.013*t)+mix(cobalt,rust,mist)*sq(mist)*.47;
    col+=cobalt*beam(length(v),.18)*(.22+M);
    for(int i=4;i>=0;i--){
        float id=floor(travel)+float(i);
        float z=1.+float(i)-fract(travel);
        float seed=hash(vec2(id,5.51));
        float note=past(.083+.77*seed,.183*z);
        // A binary system closes its orbit, transfers hot plasma, then
        // throws off a stellar shell. The nearer disc eclipses the other.
        float blast=NWDROP*(.56+.47*beam(z-.31-4.*(1.-NWDROP),.81));
        float attract=NWBUILD*(1.-.86*blast);
        float lean=.59*sin(id*4.72+t*.57)+.39*attract*sin(id+.67*GLIDE);
        float phaseB=1.27*DRIVE+.74*GLIDE+id*2.49+.67*attract;
        float radiusB=.37+.13*NWBREAK-.21*attract+.36*blast;
        vec3 pair=radiusB*vec3(cos(phaseB),.51*sin(phaseB),.86*sin(phaseB));
        vec2 center=(.51+.21*seed)*vec2(cos(id*2.4+.27*t),sin(id*2.4+.27*t));
        vec2 q=turn(lean)*(v*z-center)+.31*pair.xy;
        float d=length(q);
        float fade=smoothstep(.11,.58,z)*(1.-smoothstep(3.5,4.99,z));
        float burst=beam(z-.37-3.57*AGE,.43)*exp(-1.19*AGE);
        float h=q.y+.072*sin(2.7*q.x+1.07*t+id);
        h+=.041*(M+STRIKE)*sin(4.*q.x+1.33*t)*smoothstep(.07,.64,d);
        float neck=sat(dot(q,pair.xy)/max(.003,dot(pair.xy,pair.xy)));
        vec2 tether=q-neck*pair.xy;
        tether+=vec2(-pair.y,pair.x)*sin(PI*neck)*(.44-.29*attract);
        h+=.14*attract*beam(length(tether),.19)*sin(PI*neck);
        vec2 disc=vec2(q.x,h*(2.15+1.03*sin(.42*t+id)));
        float r=length(disc),a=atan(disc.y,disc.x+.00001);
        float phase=1.3*t-1.31*log(.16+r)+.17*sin(5.*r+1.6*t)+id;
        phase+=.41*(note-.33)+.26*burst+.15*STRIKE*sin(4.6*r+t);
        vec2 uv=turn(phase)*disc;
        float f=noise2(uv*3.13+seed*7.);
        float eddy=noise2(uv*8.74+f*3.+t*.23);
        float fil=noise2(uv*19.2+eddy*2.1);
        float arms=.5+.5*sin(3.*(a+phase)+3.2*f+2.3*eddy);
        float whirl=beam(r-.54-.19*B-.09*K-.25*burst,.39+.24*eddy);
        float heat=arms*.43+.39*eddy+.42*fil;
        float flame=beam(heat-.79,.049+.024*note)+.46*beam(heat-.695,.014);
        vec3 dust=mix(cobalt,rust,smoothstep(.27,.66,f+.14*arms));
        float opacity=whirl*fade*(.21+.69*heat)*(.51+.49*smoothstep(.2,1.5,z));
        col*=1.-.47*opacity;
        col+=opacity*(dust*(.064+.57*sq(heat)+.83*flame)+gold*sq(flame)*(.23+note+.48*STRIKE));
        float y=abs(q.y);
        float stream=q.x+.054*sin(8.*y-2.6*t+id)*y;
        float outflow=noise2(vec2(stream*28.,y*7.-3.9*DRIVE));
        float helix=.016+(.062+.057*note+.063*STRIKE+.088*blast)*y;
        float cork=sin(12.*y-5.2*SHIMMER+id)*helix;
        float filament=beam(abs(stream)-abs(cork),.007+.012*y);
        float jet=(.58*filament+beam(stream,.009+.053*y))*beam(y,.57+.23*M+.31*burst);
        col+=vec3(.41,.83,1.22)*jet*beam(y-.13-1.64*AGE,.07)*fade*exp(-1.46*AGE);
        col+=vec3(.22,.55,1.2)*jet*fade*(.29+2.26*sq(outflow))*(.63+M+.51*STRIKE);
        float core=(.106+.036*B+.029*K+.024*seed+.035*burst)*(.72+.28*smoothstep(.26,1.1,z));
        float shock=beam(d-core-.97*AGE,.027+.062*AGE)*exp(-2.7*AGE);
        float ring=beam(d-core*(.91+.23*eddy),.022);
        float shellAngle=atan(q.y,q.x+.0001);
        float braid=plait(9.*shellAngle/TAU,4.*d+.19*eddy,T+id);
        col+=fade*opal(.24*id+.26*d)*braid*beam(d-core-.17,.13)*(.41+note+.93*shock);
        float stellar=fade*(.62+.38*smoothstep(.38,1.46,z));
        float shell=d-.27-1.33*(1.-NWDROP)-.069*sin(4.*shellAngle+.6*t)-.13*eddy;
        float ejecta=beam(shell,.041+.039*fil)+.35*beam(shell-.086,.017);
        col+=opal(.26*id+.41*fil)*stellar*ejecta*blast*(.42+.52*NWTONE);
        float bridge=beam(length(tether),.012+.028*attract)*sin(PI*neck);
        col+=mix(gold,cobalt,neck)*bridge*stellar*(.48+1.5*attract+note);
        vec2 blueUV=q-pair.xy;
        float blueD=length(blueUV);
        float blueR=(.061+.046*NWBREAK+.022*NWTONE+.041*blast)*(1.+.36*pair.z);
        float occult=smoothstep(-.023,.02,d-core)+smoothstep(-.12,.12,pair.z);
        vec3 dwarf=mix(cobalt,opal(.61+.17*id),.31)+pearl*(.17+.53*eddy);
        float blueMask=stellar*sat(occult)*(1.-smoothstep(.93,1.05,blueD/blueR));
        col+=cobalt*stellar*(beam(blueD,.11)+beam(blueD-blueR,.018));
        float streak=beam(abs(h)-.026,.018)*beam(q.x,.48);
        col+=stellar*(gold*(.82*ring+.56*shock+beam(d,.32)*.22)+pearl*beam(d,core)*.53);
        if(d<core*1.14){
            vec2 discUV=q/core;
            vec3 n=vec3(discUV,sqrt(max(.0,1.-dot(discUV,discUV))));
            n.xz=turn(.93*DRIVE+id)*n.xz;
            float lava=noise2(n.xy*6.7+n.z*2.3+t*.46);
            float cell=noise2(n.yz*13.2+lava*3.2-t*.62);
            float fissure=beam(lava+.57*cell-.74,.092);
            vec3 sun=mix(rust,gold,.19+.76*lava)+pearl*(.16+.84*fissure+.34*cell);
            sun+=gold*beam(d-core,.009)*(.67+H+S);
            col=mix(col,sun,fade*(1.-smoothstep(.98,1.06,d/core)));
        }
        col=mix(col,dwarf+pearl*beam(blueD-blueR,.011),blueMask);
        col+=gold*streak*(.29+.31*H)*stellar*smoothstep(-.04,.0,-h);
        col+=fade*gold*stars(uv+.011*SHIMMER,18.)*whirl*(1.1+H+S);
    }
    vec2 sparks=vec2(atan(v.y,v.x+.00001)*9.55,log(.07+length(v))*6.-2.11*SHIMMER);
    return col+vec3(1.12,.68,.37)*stars(sparks,1.)*(.57+H+S);
}
`,
        // 28. Bioluminescence
        `// A colony of sea pens filters a current of luminous plankton.
vec3 seaPen(vec2 p,float seed,float tint,float size){
    float y=p.y;
    if(y<-.04||y>1.36)return vec3(0.);
    float t=.54*T+.32*DRIVE+seed;
    float wake=beam(y-1.52*AGE,.136)*exp(-1.17*AGE);
    float current=beam(y-.14-1.28*(1.-NWDROP),.31)*NWDROP;
    float sway=sin(1.87*y-t)+.39*sin(5.*y-t*.71)+.39*wake*cos(seed)+.81*current;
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
    float up=beam(sin(PI*(f-.37*SHIMMER-.089*seed)),.396)+wake*.83;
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
    span*=(1.-.61*smoothstep(.57,1.,u))*(1.+.31*wake+.17*STRIKE);
    span*=1.-.24*NWBUILD+.17*NWBREAK+.23*current;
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
    float light=1.61*beam(tip,.007+aa+.005*H+.004*S)+.19*beam(tip,.023);
    col+=pearl*light*reach*(.47+.87*H+sparkle*(.29+.73*S));
    col+=cyan*sq(taper)*.043*beam(end,.061);
    col+=mint*beam(off,.016)*barb*reach*sq(pulse)*.63;
    return col*smoothstep(-.036,.036,y)*(1.-smoothstep(1.19,1.359,y));
}
// A gliding ribbon ray passes over the colony. Intersect its banked
// swimming plane first, then bend the wing tips and the whip tail.
vec4 swimmer(vec2 pos,vec2 direction,float phase,float z){
    mat2 bank=turn(.39*sin(phase*.73)+.12*cos(.54*DRIVE));
    vec2 ray=bank*direction;
    vec2 anchor=bank*pos;
    float pitch=.44+.26*sin(.68*phase);
    float dist=anchor.y/max(.4,1.-pitch*ray.y);
    float x=(anchor.x+pitch*dist*ray.x)*1.31;
    float span=abs(x);
    if(span>1.09)return vec4(0.);
    float flap=sin(phase*2.1-2.82*span+.37*STRIKE);
    float y=dist*1.31-(.21+.15*B+.11*K+.16*NWBUILD)*flap*span;
    y+=.19*NWBREAK*span*span;
    float sweep=.26*span+.094*sin(phase-4.*span)*span;
    float leading=.192-.36*span+.036*sin(PI*span)+sweep;
    float trailing=-.27+.42*span-.32*span*span+sweep;
    float width=max(.001,leading-trailing);
    float wing=sat((y-trailing)/width);
    float aa=.76*pixel()*z;
    float d=max(y-leading,trailing-y);
    float body=length(vec2(x*1.56,y*.77))-.191;
    float fin=length(vec2((span-.117)*1.61,(y-.189)*.57))-.043;
    float skin=min(min(d,body),fin);
    float tail=abs(x-.114*sin(5.3*y+phase)*smoothstep(.21,.95,-y));
    float tailD=max(max(tail-.014*sat(1.23+y),y+.17),-1.15-y);
    float mask=1.-smoothstep(-aa,aa,min(skin,tailD));
    float vein=beam(sin(37.*span+3.*wing),.34);
    float swell=beam(span-.11-1.12*AGE,.117)*exp(-1.86*AGE);
    float row=beam(sin(9.3*wing+1.2*span),.37);
    vec3 jade=vec3(.016,.68,.51),blue=vec3(.019,.14,.44);
    vec3 shell=mix(blue,jade,.48+.42*flap)*(.14+.34*wing+.19*vein);
    shell+=vec3(.31,1.05,.94)*row*vein*(.52+H+1.6*swell);
    shell+=jade*beam(skin,.014+aa)*(.81+M+.47*STRIKE);
    shell+=vec3(.98,.58,.23)*beam(length(vec2(span-.097,y-.129)),.024)*2.1;
    shell+=jade*beam(tailD,.008+aa)*(.64+H);
    return vec4(shell,mask);
}
// Drift between staggered colonies. The same moving light caustic
// sweeps the sloping seabed and the roots of each translucent fan.
vec3 paint(vec2 p){
    float t=.41*T+.21*DRIVE, travel=.23*T+.29*DRIVE+.32*GLIDE;
    vec2 cam=vec2(.24*sin(.74*t),.105*cos(.52*t)+.05*B);
    vec2 ray=turn(.112*sin(.72*t))*p*.79;
    ray+=vec2(-.13*cos(.69*t),.056+.069*sin(t));
    vec2 water=vec2((ray.x-.34)/max(.49,2.7-ray.y*.61),ray.y*.047);
    float rays=fbm(water*vec2(18.,1.)-vec2(t*.64,t*.09));
    vec3 col=mix(vec3(.002,.011,.042),vec3(.013,.31,.37),sat(.52+.64*ray.y)*sq(rays+.33));
    col+=vec3(.012,.29,.34)*beam(ray.y-.96,.44)*rays;
    float depth=(.87+cam.y)/max(.031,-ray.y);
    vec2 floorUV=vec2(ray.x*depth+cam.x,depth+.84*travel);
    float rock=fbm(floorUV*2.4);
    float ripple=noise2(floorUV*3.5+vec2(t,rock));
    float caustic=beam(rock+.54*ripple-.84,.064);
    vec3 bed=vec3(.013,.073,.068)*rock+vec3(.048,.42,.36)*(caustic*.31+.64*sq(rock));
    bed+=vec3(.27,.96,.62)*stars(floorUV,8.)*(.51+H);
    col=mix(col,bed,1.-smoothstep(1.7,5.6,depth));
    for(int i=7;i>=0;i--){
        float id=floor(travel)+float(i);
        float z=(float(i)+1.-fract(travel))*.84;
        vec2 pos=ray*z+cam;
        float signX=mod(id,2.)*2.-1.;
        float seed=hash(vec2(id,7.3));
        float size=1.22+.73*seed+.16*past(.13+.77*seed,.14*z);
        float x=signX*(.69+.54*hash(vec2(id,2.))+.16*sin(id+.7*t));
        vec2 base=vec2(x,-.874+.14*seed);
        vec2 uv=(pos-base)/size;
        float tide=NWDROP*beam(z-.51-4.79*(1.-NWDROP),1.34);
        float lean=.21*sin(t+id)+.091*sin(id+1.4*t);
        lean+=signX*(.28*NWBUILD-.39*tide-.14*NWBREAK);
        uv=turn(lean)*uv;
        uv.x*=1.1+.31*cos(.96*t+id);
        float fade=smoothstep(.19,.62,z)*(1.-smoothstep(4.28,6.71,z));
        float tint=smoothstep(.43,.74,hash(vec2(id,18.)));
        if(mod(id,3.)<.5){
            float phase=.77*T+.42*DRIVE+id*3.4;
            vec2 center=vec2(.49*sin(.74*phase),.46+.19*cos(phase*.63));
            center.y+=.22*tide-.23*NWBUILD;
            center.x+=.31*NWBREAK*cos(.72*phase);
            // Two smaller rays tuck in, then bank out in opposite directions.
            // Each one swims a little deeper, lagging the lead wing stroke.
            float open=.61+.36*NWBREAK-.29*NWBUILD+.68*NWDROP;
            for(int side=0;side<2;side++){
                float signF=float(side)*2.-1.;
                float delay=.47+.21*signF;
                float stroke=phase-delay;
                vec2 formation=vec2(signF*open,.14+.26*cos(stroke*.74)+.11*signF);
                formation=turn(.34*sin(.67*phase)+.42*tide)*formation;
                vec2 rel=pos+ray*delay-center-formation;
                vec4 smallRay=swimmer(turn(signF*(.21+.57*tide))*rel*1.86,ray,stroke,(z+delay)*1.86);
                vec3 wing=mix(smallRay.rgb,smallRay.brg,.18+.32*NWTONE);
                col=mix(col,wing/(.98+.31*z),smallRay.a*fade);
            }
            vec4 fish=swimmer(pos-center,ray,phase,z);
            col=mix(col,fish.rgb/(.65+.27*z),fish.a*fade);
        }
        vec3 fern=seaPen(uv,7.2*seed,tint,size/max(.07,z));
        col*=1.-.63*fade*sat(fern.g+.64*fern.r);
        float shadow=beam(pos.x-base.x,.46)*beam(pos.y-base.y,.12);
        col*=1.-.59*fade*shadow;
        col+=fern*fade/(.66+.18*z);
        // Spiralling bioluminescent pods carried up each fern's stem.
        float shoot=uv.x-.12*sin(9.*uv.y+.71*SHIMMER+id);
        float bud=beam(shoot,.018)*etch(19.*uv.y+.36*T,.097);
        col+=opal(tint+.31*uv.y)*fade*beam(uv.y-.36,.33)*
            (bud*(.47+H+S)+.28*beam(shoot,.007))*(1.-smoothstep(.62,.81,uv.y));
        col+=mix(vec3(.003,.28,.25),vec3(.42,.029,.074),tint)*fade*beam(length(uv-vec2(0.,.36)),.23)*.46;
        vec2 speck=pos*2.86+vec2(seed*16.+.26*sin(.64*t+id)+signX*.76*tide,-.45*SHIMMER+.63*tide);
        float n=hash(floor(speck));
        float dist=length(fract(speck)-.5-.22*sin(t+vec2(12.,28.)*n));
        float light=beam(dist,.027)+.27*beam(dist-.064-.023*S,.017)+.23*beam(dist,.13);
        vec3 spore=mix(vec3(.061,.83,.76),vec3(1.,.51,.054),n*n);
        col+=spore*light*fade*smoothstep(.76,.94,n)*(.48+.73*H+.69*S)/(1.+z*.46);
    }
    return col;
}
`,
        // 29. Saffron Dunes
        `// A continuous wind-scoured height field. Return height and both slopes
// together so a glancing ray and the sun see exactly the same dune.
float sandHeight(vec2 p,float t,float force,float chord,float swell){
    float u=1.47*p.x+.66*p.y+.29*t;
    float v=1.73*p.y-.63*p.x-.14*t;
    float w=.66*p.x+1.21*p.y;
    float a=v+1.14*sin(u)+.47*cos(w);
    float b=2.*a+.37*sin(v+.6*t);
    float c=2.53*p.x+.74*p.y+.24*t;
    return force*(sin(a)+.27*sin(b)+.46*cos(c)+chord*sin(w))+.092*beam(p.y-swell,.48);
}
vec3 sandField(vec2 p,float t,float force,float chord,float swell){
    float u=1.47*p.x+.66*p.y+.29*t;
    float v=1.73*p.y-.63*p.x-.14*t;
    float w=.66*p.x+1.21*p.y;
    float a=v+1.14*sin(u)+.47*cos(w);
    float b=2.*a+.37*sin(v+.6*t);
    float c=2.53*p.x+.74*p.y+.24*t;
    float h=sin(a)+.27*sin(b)+.46*cos(c)+chord*sin(w);
    vec2 du=vec2(1.47,.66),dv=vec2(-.63,1.73),dw=vec2(.66,1.21);
    vec2 da=dv+1.14*cos(u)*du-.47*sin(w)*dw;
    vec2 db=2.*da+.37*cos(v+.6*t)*dv;
    vec2 grad=cos(a)*da+.27*cos(b)*db-.46*sin(c)*vec2(2.53,.74)+chord*cos(w)*dw;
    float pulse=beam(p.y-swell,.48);
    return vec3(h*force+.092*pulse,grad*force-vec2(0.,.799*(p.y-swell)*pulse*pulse));
}
// Windward ripples turn into luminous sheet music along the dune crests.
vec3 paint(vec2 p){
    float travel=1.74*GLIDE;
    float t=.23*T+.127*DRIVE;
    float eclipse=smoothstep(.14,.98,NWBUILD)*(1.-NWDROP);
    float windfall=NWDROP*(.55+.45*cos(3.14*(1.-NWDROP)));
    p=turn(.092*sin(.42*travel))*p;
    p+=vec2(.29*sin(.77*t),-.124+.083*cos(.38*travel));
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
    sky=mix(dust,sky,smoothstep(-.029,.59,height+.12*vapor));
    float curtain=beam(vapor+.28*aurora-.72,.079)*smoothstep(.11,.59,height);
    sky+=vec3(.037,.51,1.03)*curtain*(.18+.61*M+.21*cos(33.*p.x+vapor*27.+SHIMMER));
    sky+=sunlit*beam(height-.075,.119)*(.43+.31*vapor);
    vec2 solar=p-vec2(.31+.091*sin(.57*t),.327+.071*cos(.27*t));
    float disc=length(solar)-.273-.037*B-.016*K;
    float crackle=fbm(solar*7.+drift*2.);
    vec3 col=sky+sunlit*(.71*beam(max(disc,0.),.216)+.37*beam(disc,.027));
    col+=vec3(1.5,.967,.36)*(1.-smoothstep(-.004,.003,disc))*(1.19+.69*crackle);
    float azimuth=atan(solar.y,solar.x+.00001);
    float sunspot=.5+.5*cos(azimuth*29.+6.*crackle+.46*t);
    float burst=beam(disc-.037-.015*sunspot,.004+.009*M);
    float rays=beam(disc,.117+.059*STRIKE)*sq(sunspot);
    col+=sunlit*(.43*burst+.51*rays)*(.33+M+.52*STRIKE);
    // Curved interference arcs, cut by the tips of the dunes below.
    float bow=disc-.19-.043*sin(6.*azimuth+.81*SHIMMER);
    col+=opal(.23+.33*crackle)*(beam(bow,.007)+.44*beam(bow-.052,.003))*(.26+vapor+.48*H);
    vec2 orbit=turn(-.37+.42*eclipse-.58*windfall)*solar;
    float ring=length(orbit*vec2(1.,4.3+.8*sin(.61*t)+.71*M));
    float lanes=beam(ring-.493,.006)+.48*beam(ring-.537,.011)+.13*beam(ring-.58,.04);
    col+=sunlit*lanes*(.57+H+S)*smoothstep(-.05,.054,max(disc,-orbit.y));
    vec2 track=vec2(-.57*cos(.47*t),.127+.14*sin(.47*t));
    vec2 satellite=solar-mix(track,vec2(.017,.023),eclipse)-vec2(.27,-.13)*windfall;
    float moon=length(satellite)-.097-.024*sin(.47*t)-.158*eclipse;
    col+=opal(.16+.21*azimuth/PI)*beam(disc,.047)*eclipse*(.72+NWTONE);
    col=mix(col,vec3(.075,.05,.084)*(.84+.63*vapor),1.-smoothstep(-.003,.002,moon));
    col+=sunlit*sat(.59+6.*satellite.x-2.*satellite.y)*beam(moon,.004);
    float rock=fbm(vec2(3.*p.x+t*.09,4.37));
    float skyline=-.118+.24*rock+.098*smoothstep(.55,.58,rock);
    float farSand=.12*noise2(vec2(.92*p.x+.06*travel,7.))-.108;
    skyline=max(skyline,farSand);
    col=mix(col,vec3(.72,.16,.066)+.47*sunlit*beam(solar.x,.62),1.-smoothstep(-.004,.004,p.y-skyline));
    float distant=.061*sin(3.71*p.x+.093*travel)+.029*sin(8.73*p.x-.16*travel)-.097;
    vec3 ridgeShade=mix(vec3(.81,.16,.038),sunlit,.28+.16*cos(4.47*p.x+.21*travel));
    col=mix(col,ridgeShade+sunlit*beam(p.y-distant,.017)*.28,1.-smoothstep(-.009,.007,p.y-distant));
    float cam=.83*sin(.73*t)+.27*cos(1.76*t);
    float eye=.76+.127*cos(.47*travel)-.091*B-.042*K;
    vec2 ray=vec2(.79*p.x,1.);
    float tone=past(.41,.12);
    float force=.208+.043*B+.021*K;
    float chord=.21+.35*tone+.27*M+.18*STRIKE;
    float swell=travel+4.37*AGE;
    float ground=14.;
    if(p.y<.02){
        // Conservative advance in eye space followed by a local correction
        // using the ray derivative. The crest folds over the previous valley.
        float z=.09;
        vec2 uv=vec2(0.);
        vec3 field=vec3(0.);
        float air=1.;
        float descent=.93+.63*abs(ray.x)-p.y;
        for(int i=0;i<17;i++){
            uv=vec2(cam,travel)+ray*z;
            air=eye+p.y*z-sandHeight(uv,t,force,chord,swell);
            if(air<.004||z>13.)break;
            z+=max(.012,.89*air/descent);
        }
        field=sandField(uv,t,force,chord,swell);
        float corr=air/max(.15,dot(ray,field.yz)-p.y);
        z+=clamp(corr,-.09,.24);
        uv=vec2(cam,travel)+ray*z;
        field=sandField(uv,t,force,chord,swell);
        air=eye+p.y*z-field.x;
        vec2 normal=field.yz;
        float grit=hash(floor(uv*337.));
        float ripple=uv.x*42.+uv.y*26.+11.*field.x+4.7*sin(3.4*uv.x+uv.y)-2.4*SHIMMER;
        float ribs=sin(ripple)+.43*sin(ripple*2.);
        normal+=vec2(.09,.057)*ribs*(1.-smoothstep(1.3,5.7,z));
        vec3 n=normalize(vec3(-normal.x,1.,-normal.y));
        vec3 sun=normalize(vec3(.47,.33,1.));
        float facing=dot(n,sun);
        float lee=smoothstep(-.22,.19,facing);
        float amber=.31+.7*sat(facing);
        vec3 shade=mix(indigo,vec3(.39,.046,.021),.38+.34*field.x);
        vec3 sand=mix(shade+vec3(.021,.062,.21)*sat(.71+field.x),mix(dust,sunlit,amber)*amber,lee*lee);
        float rim=1.-sat(dot(n,normalize(vec3(-ray.x,-p.y,-1.))));
        float spark=sq(sq(rim));
        float note=past(.55+.36*sin(uv.x*1.7),sat(z*.09));
        sand*=.89+.16*grit+.11*note;
        // Cool light between warm ridges; the shadow ripples bend
        // around the changing gradient of the dune in world space.
        float seam=beam(ribs-.14,.26)*(1.-smoothstep(1.4,6.,z));
        float trough=smoothstep(-.09,.41,field.x-.24*grit);
        sand=mix(sand,sand.bgr*.54+vec3(.008,.021,.071),.79*trough);
        sand*=1.-.34*seam;
        sand+=sunlit*(spark*(.42+.77*H)+sq(beam(z-4.37*AGE,.32))*(.17+.19*lee));
        sand+=sunlit*pow(grit,13.)*lee*(.073+.41*S+.21*H);
        float contour=13.*field.x+.22*grit+.31*sin(4.1*uv.x+.23*T);
        sand+=opal(.14+.36*lee+.071*uv.x)*etch(contour,.076)*
            (.12+.49*note+.51*spark)*(1.-smoothstep(1.1,5.9,z));
        sand=mix(sand,dust+sunlit*.44,smoothstep(1.4,12.,z)*.92);
        float fade=1.-smoothstep(.006,.128,air);
        ground=mix(14.,z,fade);
        sand+=sunlit*beam(facing,.094)*(.075+.147*H+.19*S)*smoothstep(.14,.81,rim);
        col=mix(col,sand,fade*(1.-smoothstep(10.,13.,z)));
    }
    // Weathered bridges straddle the route. A second, offset section
    // exposes the sandstone underneath as the camera banks through.
    float route=travel*.227;
    for(int i=2;i>=0;i--){
        float id=floor(route)+float(i);
        float z=(1.+float(i)-fract(route))/.227;
        if(z>ground+.19)continue;
        float seed=hash(vec2(id,8.2));
        float scatter=NWDROP*beam(z-.51-7.1*(1.-NWDROP),2.);
        float split=.12+.19*NWBREAK+.41*scatter;
        vec2 rockUV=vec2(cam+ray.x*z-.42*sin(id*2.6),eye+p.y*z);
        float x=abs(rockUV.x), y=rockUV.y;
        float range=1.69+.54*seed-.37*eclipse+.38*scatter;
        float wall=x/range;
        float drift=.11*sin(3.6*rockUV.x+id)+.049*sin(9.*rockUV.x+id);
        float top=2.06+.48*seed+drift-.19*wall;
        float bottom=1.77+.34*seed-1.41*wall*wall+.51*drift+.23*scatter;
        float gap=max(split-x,.0);
        top-=gap*gap*(2.+7.*windfall);
        float d=max(max(y-top,bottom-y),x-range-.61-.09*sin(4.*y+id));
        float side=bottom-y-.35*(p.y+2.81*wall*ray.x*sign(rockUV.x)/range);
        float edgeD=min(d,max(side,max(y-top,x-range-.58)));
        float falloff=smoothstep(.19,.85,z)*(1.-smoothstep(7.7,12.9,z))*smoothstep(-.18,.02,ground-z);
        float shape=smoothstep(-.28,.13,y)*(1.-smoothstep(-.01,.01,edgeD))*falloff;
        float strata=y*13.+.81*sin(x*3.+seed)+.56*seed;
        float sediment=.42+.25*cos(strata)+.14*sin(strata*3.2)+.11*hash(floor(rockUV*147.));
        vec3 rockCol=mix(indigo,dust,.11+.31*sediment+.13*wall);
        rockCol*=.44+.56*(1.-smoothstep(-.01,.01,d));
        rockCol+=sunlit*(.58*beam(d,.021)+.15*beam(edgeD,.038))*(.54+.46*NWTONE);
        float fossil=etch(strata*.47+.13*sin(4.*x),.051);
        rockCol+=opal(seed+.064*x)*fossil*(.061+.36*eclipse+.59*scatter);
        rockCol=mix(rockCol,dust+.13*sunlit,smoothstep(1.5,12.,z)*.71);
        col=mix(col,rockCol,shape);
    }
    vec2 windUV=vec2(p.x-.31*SHIMMER,p.y+.057*sin(3.2*p.x-t));
    return col+sunlit*stars(windUV*vec2(.51,2.7),21.)*beam(p.y+.32,.52)*(.16+H+.74*S);
}
`,
        // 30. Moiré
        `// Interference between counter-rotating, slightly detuned pleats of silk.
float filament(float phase,float width){
    float aa=max(.03,fwidth(phase));
    float x=abs(fract(phase/TAU+.5)-.5)*TAU;
    return (1.-smoothstep(width-.51*aa,width+.51*aa,x))*(1.-smoothstep(2.,5.9,aa));
}
// Interference from two offset cylindrical silk screens. A ray exits the
// weave at different depths. Successive pleats catch a raking light.
vec3 paint(vec2 p){
    float t=.29*T+.41*DRIVE;
    float travel=.46*GLIDE+1.36*RUSH;
    vec2 cam=.32*vec2(sin(t*.86),cos(1.09*t));
    vec2 aim=.19*vec2(sin(.79*t+.7),cos(.89*t));
    float spindle=smoothstep(.07,.96,NWBUILD)*(1.-NWDROP);
    float release=NWDROP*sqrt(max(.0,1.-NWDROP)) * 2.52;
    float braid=.39*GLIDE+.36*SHIMMER;
    vec2 ray=turn(.34*t+.21*sin(t*.42)+.41*spindle)*p+aim;
    vec2 bend=.13*vec2(sin(.67*t),cos(.84*t));
    float r=max(.001,length(ray));
    vec2 dir=ray/r;

    vec3 jade=vec3(.008,.86,.64),silk=vec3(1.34,.19,.023),blue=vec3(.056,.11,.74);
    vec3 col=vec3(.018,.026,.049);
    for(int i=1;i>=0;i--){
        float layer=float(i);
        vec2 offset=cam*(1.-1.7*layer);
        float proj=dot(dir,offset);
        float rad=1.05+.44*layer+.088*B+.051*K;
        float cutAngle=atan(dir.y,dir.x+.00001);
        float warpTone=past(.51+.44*cos(cutAngle*3.+.39*t),.056*layer);
        float waist=4.*cutAngle+1.15*travel+1.27*layer;
        rad+=(.097+.14*warpTone+.063*M)*sin(waist)+.043*cos(2.*waist);
        // The cloth is laid over two rotating looms. They fold from
        // round sleeves into opposing square pleats under tension.
        vec2 lathe=turn(braid*(1.-2.*layer)+layer*.7854)*dir;
        float shoulder=max(abs(lathe.x),abs(lathe.y));
        rad*=mix(1.,.88/max(.6,shoulder),spindle);
        rad*=1.+.22*NWBREAK*sin(2.*cutAngle+.69*braid);
        float path=sqrt(max(.003,rad*rad-dot(offset,offset)+proj*proj))-proj;
        float z=1.39*path/r;
        float dist=min(z,15.);
        float surge=beam(dist-.79-4.84*AGE,.47)*exp(-1.09*AGE);
        float unzip=beam(dist-.65-5.48*(1.-NWDROP),1.14)*NWDROP;
        float world=dist+travel-.27*surge+.46*unzip*(1.-2.*layer);
        vec2 wall=offset+dir*path+bend*sin(.84*world);
        float a=atan(wall.y,wall.x+.000001);
        float curl=5.*a+1.43*world+.72*sin(1.9*world+t)+1.7*layer;
        curl+=spindle*2.41*sin(a*4.-.83*world)+release*1.9*cos(a*2.+world);
        curl+=.43*STRIKE*sin(2.*a+world)+.7*surge;
        float fold=cos(curl);
        float u=world+.16*fold+.076*sin(3.*a-2.1*world-t);
        float note=past(.51+.43*cos(a*3.+.67*t),.079*dist);
        float width=.29+.16*H+.084*note+.11*S;
        float warp=34.*a+17.*u+2.4*sin(curl)+.61*SHIMMER;
        float weft=36.*a+18.64*u+3.2*cos(curl)-.47*SHIMMER;
        weft+=sin(6.*a-1.72*world)*(.81+M+.34*STRIKE);
        float fringe=filament(warp-weft,.63+.47*note);
        float lace=filament(14.*a-4.1*u+.74*sin(curl),.082+.064*note);
        float piping=beam(cos(curl)-.84,.052);
        float threads=filament(warp,width)+.74*filament(weft,width);
        float crossing=filament(2.*warp-weft,.25);
        float key=.5+.5*sin(curl+1.07*sin(world*.9));
        float glint=beam(cos(curl+.27*STRIKE)-.54,.15);
        float stripe=.5+.5*cos(a*2.+world*.86-.73*t);
        vec3 side=normalize(vec3(wall,.29*fold));
        vec3 normal=normalize(side+vec3(-side.y,side.x,.27)*(.76+.28*note)*sin(curl));
        float silkRim=beam(dot(normal,normalize(vec3(ray,1.39)))-.46,.09);
        float flame=beam(cos(curl+2.01*layer)-.34,.37);
        vec3 tint=mix(mix(blue,jade,smoothstep(.06,.57,stripe)),silk,smoothstep(.53,.93,stripe));
        float visibility=1.-smoothstep(3.1,11.,dist);
        float luster=beam(sin(1.41*u),.19);
        vec3 cloth=tint*(.053+.14*key+.41*fringe+.38*luster);
        cloth+=tint*threads*(.41+.86*key+.37*note);
        cloth+=vec3(.83,1.,.91)*(threads*glint*(.41+.53*H)+crossing*fringe*(.39+.54*S));
        cloth+=mix(jade,silk,key)*filament(u*11.,.17)*(.16+.48*glint);
        cloth+=mix(tint,vec3(.81,.96,.74),.26)*(.37*lace+.36*piping)*(.67+H);
        cloth*=.62+.51*flame+.26*key;
        cloth+=tint*silkRim*(.26+.46*note+.37*surge);
        cloth+=vec3(.65,.78,.86)*silkRim*threads*(.13+.43*H+.3*S);
        float crossLoom=plait(1.61*world,u*2.67+world,.42*SHIMMER);
        cloth+=opal(.083*world+.16*layer)*crossLoom*(.21+.46*note+.72*surge)*(.31+fringe);
        float density=.43+.47*key;
        col=mix(col,cloth*visibility,density*(.52+.29*fringe));
    }
    // Fluted silk diaphragms pass the camera, each pleat opening from
    // the low note it heard when the wave travelled down the tunnel.
    for(int j=4;j>=0;j--){
        float id=floor(.61*travel)+float(j);
        float z=(1.+float(j)-fract(.61*travel))/.61;
        vec2 xy=cam+ray*z/1.39+bend*sin(1.39*id);
        float a=atan(xy.y,xy.x+.00001);
        float tone=past(.5+.39*cos(3.*a-id),.11*z);
        float phase=5.*a+1.41*id+.69*T;
        float alternate=mod(id,2.)*2.-1.;
        float fan=2.*a+alternate*braid+id;
        float zip=beam(z-.41-6.2*(1.-NWDROP),1.6)*NWDROP;
        float gate=sin(fan)*(.14+.67*spindle+.36*zip);
        phase+=gate*2.6+alternate*release;
        float zKick=beam(z-.44-4.43*AGE,.53)*exp(-1.2*AGE);
        float side=sin(phase);
        float aperture=.81+.072*B+.12*tone+.13*zKick+.146*side;
        aperture+=.31*gate-.14*spindle+.16*NWBREAK;
        float d=length(xy)-aperture;
        float thick=.073+.059*(.5+.5*cos(phase+.64*STRIKE))+.054*M;
        float fade=smoothstep(.19,.54,z)*(1.-smoothstep(4.1,8.,z));
        float rip=smoothstep(.14,.79,release+.41*NWTONE);
        float fork=(.043+.18*rip)*cos(3.*a+.64*id+alternate*braid);
        float slit=abs(d-fork)-thick*.39;
        float seam=1.-smoothstep(-.009,.009,slit);
        float ribbon=(1.-smoothstep(thick-.009,thick+.009,abs(d)))*(1.-seam*rip);
        float ridge=beam(abs(d)-thick,.009+.003*H);
        float twist=beam(d-.054*cos(phase),.031);
        float fiber=beam(sin(64.*d+14.*a+.72*SHIMMER),.23);
        vec3 pigment=mix(jade,silk,.5+.5*cos(a*2.+id));
        vec3 satin=pigment*(.065+.33*twist+.27*fiber+.13*tone);
        satin+=vec3(.61,.78,.66)*ridge*(.39+.46*S+.41*H);
        satin+=opal(.12*id+.21*gate)*beam(slit,.009)*(.38+.49*NWTONE)*rip;
        float flap=beam(d+fork*.94,.023)*rip;
        col+=pigment*flap*fade*(.32+.33*zip);
        col=mix(col,satin,.71*ribbon*fade);
        col+=pigment*fade*(.104*beam(d,.17)+ridge*(.29+.41*zKick));
    }
    float recede=1.12/max(.08,r);
    float throat=beam(sin(3.1*recede+travel),.34)*smoothstep(.081,.36,r);
    col+=vec3(.047,.43,.47)*beam(r,.24)*(.08+.38*throat);
    return col+vec3(.09,.46,.51)*beam(r,.084)*(.32+P);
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
    // Orbit the pickup and descend to grazing incidence. Intersect the
    // deck, cylindrical platter wall, vinyl and cantilever separately.
    float path=.23*DRIVE+.16*T+.071*GLIDE;
    float dive=smoothstep(.02,.96,.5+.5*sin(path-2.4));
    float wind=smoothstep(.04,.95,NWBUILD);
    float cue=wind*(1.-NWDROP);
    float scratch=.58*cue*sin(2.27*SHIMMER)+.47*NWDROP*sin(6.18*(1.-NWDROP));
    t+=scratch;
    float az=.74*sin(path*.83)-.13+1.571*portrait+.18*cue;
    dive=mix(dive,.16,.63*NWBREAK);
    mat2 orbit=turn(az);
    float pitch=.32+.71*dive+.054*sin(T*.46);
    float sn=sin(pitch),cs=cos(pitch);
    vec2 focus=mix(vec2(.22,-.025),vec2(.53,-.31),dive);
    float dist=1.96-1.17*dive-.061*B-.027*K;
    float spring=sin(23.*AGE)*exp(-6.7*AGE);
    float lift=.074+.009*M+.013*STRIKE+.014*spring;
    float armAngle=.573+.034*sin(T*.47)+.019*M+.013*spring;
    armAngle+=.114*cue-.076*NWBREAK+.036*scratch;
    mat2 hinge=turn(armAngle);
    vec3 eye=vec3(focus+orbit*vec2(0.,-dist*sn),.098+dist*cs);
    vec3 ray=vec3(orbit*vec2(p.x,1.71*sn+p.y*cs),p.y*sn-1.71*cs);
    float facing=max(.03,-ray.z);
    vec2 stepUV=ray.xy/facing;
    vec2 deck=eye.xy+eye.z*stepUV;
    vec2 q=deck-.098*stepUV;
    float r=length(q),a=atan(q.y,q.x+.00001);
    float spin=a+t;
    float grain=hash(floor(gl_FragCoord.xy));
    float brush=noise2(vec2(3.61*deck.x,deck.y*273.));
    vec3 copper=vec3(1.28,.399,.065);
    vec3 ice=vec3(.045,.56,.71);
    vec3 dark=vec3(.014,.015,.021);
    vec3 col=dark*(1.13+.74*brush+.22*grain)+vec3(.106,.056,.026)*beam(q.x-1.37,.49);
    col+=copper*.13*beam(r-1.18,.173)+ice*.061*beam(r-1.23,.28);
    float seam=box(deck-vec2(.25,0.),vec2(1.669,1.36));
    col+=steel(.51*q.y)*beam(seam,.009);
    vec2 panel=deck-vec2(1.46,-.36);
    col=mix(col,dark*.29,plate(box(panel,vec2(.213,.588))-.032));
    col+=steel(panel.y*1.67)*beam(box(panel,vec2(.213,.588))-.032,.005);
    vec2 meter=vec2(panel.x,fract(panel.y*21.)-.5);
    float lamp=plate(box(vec2(abs(meter.x)-.083,meter.y*.04),vec2(.064,.012)));
    float gain=panel.x<0.?B+.21*K:M+.31*H;
    float lit=1.-smoothstep(.04,.14,panel.y+.48-1.18*gain);
    vec3 led=mix(ice,copper,smoothstep(.18,.39,panel.y));
    col+=led*step(abs(panel.y),.545)*(.067+lit)*(1.46*lamp+.083*beam(panel.x,.116));
    vec2 farLamp=vec2(fract(deck.x*7.)-.5,deck.y-1.18);
    float buf=hash(vec2(floor(deck.x*7.),3.));
    float light=past(buf,.31)*(.83+.37*STRIKE);
    col+=mix(ice,copper,buf)*beam(farLamp.y,.039)*beam(farLamp.x,.24)*light*1.6;
    vec3 haze=mix(vec3(.007,.021,.042),vec3(.082,.034,.018),.5+.47*sin(p.x*2.));
    vec2 city=vec2(4.6*atan(ray.x,ray.y+.0001),.7*ray.z);
    vec2 tile=fract(city*vec2(3.,11.))-.5;
    float seed=hash(floor(city*vec2(3.,11.)));
    float bokeh=beam(length(tile),.17)+.38*beam(length(tile)-.26,.061);
    haze+=mix(ice,copper,seed)*bokeh*sq(seed)*(.44+H+.53*S);
    float background=smoothstep(.0,.6,seam);
    col=mix(col,haze,background*.76+(1.-.76*background)*(1.-smoothstep(.047,.23,-ray.z)));
    float head=cos(a+.93-az*.8+.093*sin(.31*T));
    float shine=sq(sq(sq(head)));
    float flash=beam(cos(a-.63),.113);
    float dots=abs(fract((a+.13*t)*124./TAU)-.5);
    float l2=max(.000001,dot(stepUV,stepUV));
    float pr=dot(q,stepUV);
    float det=pr*pr-l2*(r*r-1.128*1.128);
    float hit=(-pr-sqrt(max(.0,det)))/l2;
    if(det>0.&&hit>.0&&hit<.098){
        vec2 wall=q+hit*stepUV;
        float ang=atan(wall.y,wall.x+.00001);
        float grip=beam(sin(61.*ang+6.*t),.5)*beam(sin(109.*hit),.64);
        col=steel(cos(ang-az))*(.18+.62*grip)+copper*beam(hit-.078,.003)*(.19+B);
    }
    float steps=abs(fract((r-1.062)*43.)-.5);
    float studs=(1.-smoothstep(.21,.46,dots))*(1.-smoothstep(.21,.48,steps));
    vec3 rim=steel(head)*(.44+.56*brush)+copper*(.084+.73*beam(head+.46,.34));
    rim*=.21+.74*studs;
    rim+=steel(head)*(beam(r-1.121,.005)+beam(r-1.063,.004));
    col*=.39+.61*smoothstep(1.113,1.23,r);
    col=mix(col,rim,plate(r-1.128));
    float hat=H+.38*S;
    float arc=.5+.5*cos(3.*spin+1.09*GLIDE);
    float drag=beam(r-.48-.56*(1.-NWDROP),.059)*NWDROP;
    float groove=305.*r+.49*sin(7.*spin+26.*r);
    groove+=1.06*sampleAt(.5+.49*cos(spin*2.))+.66*STRIKE*beam(r-.7,.11)+2.1*drag*arc;
    float cut=beam(r-.63-.68*AGE,.038)*exp(-2.3*AGE);
    float lip=beam(sin(groove),.19)*smoothstep(.47,1.,dive);
    float engraved=.68+.25*cos(groove)+.12*sin(63.*r+1.42*sin(3.*spin));
    vec3 reflected=mix(ice,copper,.5+.45*head);
    vec3 vinyl=dark*(.39+.76*grain);
    vinyl+=engraved*(vec3(.34,.405,.444)*shine+vec3(.65,.54,.47)*flash)*(.68+.61*H);
    vinyl+=reflected*engraved*(.076+.23*sq(shine))*(.61+.57*hat);
    vinyl+=reflected*(lip*.092+.49*cut*(.31+shine));
    vinyl*=1.-.62*beam(sin(21.72*r+.49),.089);
    float sector=acos(clamp(cos(spin),-1.,1.))/PI;
    float history=trace(sector,.076);
    float signal=trace(sector,0.);
    float outer=r-.76-.163*signal-.045*B-.029*K-.022*sin(4.*spin);
    float inner=r-.63-.093*history-.033*M-.017*sin(6.*spin+t);
    float chatter=beam(fract(a*146./TAU)-.5,.113);
    float fan=plate(max(outer,-inner));
    // The captured spectrum becomes a band of radial cuts in the record.
    float sectorAge=sat((r-.34)*2.12);
    float recorded=past(sector,sectorAge);
    float teeth=beam(fract(112.*spin/TAU)-.5,.094)*beam(r-.36-.23*recorded,.081);
    vinyl+=opal(.58*sector+sectorAge*.29)*(teeth*(.32+.59*hat)+
        .37*beam(r-.36-.23*recorded,.004))*(.61+.41*cut);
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
    // A spiral of etched lacquer peels away from the spindle. Alternate
    // strips counter-rotate. The release seats the inner strip first.
    for(int level=0;level<3;level++){
        float tier=float(level),hand=mod(tier,2.)*2.-1.;
        float bloom=smoothstep(.0,.69,wind+.17*(1.-tier));
        float seat=smoothstep(.04,.53,NWDROP+.14*(1.-tier));
        float peel=(.14+.63*bloom+.21*B)*(1.-.97*seat);
        float h=(.062+.067*tier)*peel;
        vec2 track=q-h*stepUV;
        float theta=atan(track.y,track.x+.0001)+hand*(.36*DRIVE+.83*scratch);
        float note=past(.5+.47*cos(2.*theta),.18*tier+.046);
        float offset=length(track)-.286-.134*tier;
        float pitch=.049*sin(3.*theta+tier+SHIMMER*.44);
        float d=offset-pitch*(.44+.63*peel)-.063*note;
        float w=.016+.029*note+.011*NWBUILD;
        float ribbon=plate(abs(d)-w)*smoothstep(.06,.63,peel);
        float rimLight=beam(abs(d)-w,.004);
        float bars=etch(theta*73./TAU,.21);
        vec3 spectrum=opal(.26*tier+.23*note+.13*cos(theta));
        vec3 lacquer=spectrum*(.064+.46*bars)+steel(cos(theta+az))*.19;
        col=mix(col,lacquer,ribbon*.84);
        col+=spectrum*rimLight*(.36+.71*NWTONE+.33*S)*peel;
        col+=spectrum*beam(d,.036)*peel*.21;
    }
    // Intersect both sides of the raised spectral ring from back to
    // front. The gaps and top caps remain visible as the camera dives.
    float wall=.993;
    float delta=pr*pr-l2*(r*r-wall*wall);
    if(delta>.0){
        for(int i=0;i<2;i++){
            float signZ=float(i)*2.-1.;
            float h=(pr+signZ*sqrt(delta))/l2;
            if(h<-.008||h>.42)continue;
            vec2 point=q-h*stepUV;
            float theta=atan(point.y,point.x+.00001);
            float slot=(theta+.084*DRIVE)*92./TAU;
            float key=floor(slot);
            float u=fract(slot)-.5;
            float freq=.5+.48*cos((key+.5)*TAU/92.);
            float bandPower=past(freq,.057+.037*cos(theta+.57*T));
            float crest=.026+.136*sq(bandPower)+.035*B+.034*K;
            crest+=.039*STRIKE*sq(sin(3.*theta+T));
            crest+=.115*wind*sq(.5+.5*cos(4.*theta+1.9*SHIMMER))+.052*NWDROP;
            crest*=1.-.81*smoothstep(.82,.96,point.x);
            float side=1.-smoothstep(.32,.47,abs(u));
            float occlusion=smoothstep(-.005,.004,h)*(1.-smoothstep(crest-.003,crest+.003,h));
            float slat=beam(sin(235.*h),.36);
            float cap=beam(h-crest,.0038);
            vec3 tint=mix(ice,copper,freq);
            vec3 face=tint*(.13+.36*bandPower+.32*slat)+steel(u*2.)*.14;
            col=mix(col,face,side*occlusion*.79);
            col+=tint*beam(h-crest,.013)*side*(.32+.31*H);
            col+=vec3(.89,.91,.81)*cap*side*(.68+.51*S+.34*H);
        }
    }
    vec2 raised=q-lift*stepUV;
    vec2 pivot=raised-vec2(1.197,.573);
    vec2 arm=hinge*pivot;
    float bearing=length(pivot);
    vec2 headPos=turn(-.28)*(arm+vec2(0.,1.045));
    float rail=box(arm+vec2(0.,.482),vec2(.031,.495));
    float pickup=box(headPos,vec2(.058,.117))-.008;
    vec2 shadowUV=hinge*(q-vec2(1.255,.539));
    float shadow=min(box(shadowUV+vec2(0.,.49),vec2(.065,.55)),box(shadowUV+vec2(0.,1.045),vec2(.086,.15)));
    col*=.29+.71*smoothstep(-.04,.054,shadow);
    vec2 needle=turn(-.28)*hinge*(lift*stepUV);
    float h=sat(-dot(headPos+vec2(0.,.131),needle)/max(.00001,dot(needle,needle)));
    float wire=length(headPos+vec2(0.,.131)+needle*h);
    col+=vec3(.99,.76,.47)*beam(wire,.004);
    col=mix(col,steel(bearing*29.-4.2)*(.53+.53*brush),plate(bearing-.211));
    col=mix(col,steel(pivot.x*7.),plate(bearing-.127));
    col=mix(col,steel(arm.x*32.)*(.72+.25*grain),plate(rail));
    col=mix(col,steel(arm.x*15.),plate(box(arm-vec2(0.,.129),vec2(.082,.16))));
    col=mix(col,vec3(.052,.037,.03)+.27*steel(headPos.x*19.),plate(pickup));
    col+=steel(headPos.x*15.)*.62*beam(pickup,.004);
    col+=copper*beam(headPos.y+.067,.006)*plate(pickup);
    float stylus=length(headPos+vec2(0.,.131)+needle);
    vec2 stylusUV=headPos+vec2(0.,.131)+needle;
    float ripple=beam(stylus-.76*AGE,.008)*exp(-3.84*AGE);
    float shavings=stars((stylusUV+vec2(.19,-.07)*SHIMMER)*vec2(1.,1.71),27.);
    col+=copper*shavings*beam(stylus,.114)*(.72+H+1.27*S);
    col+=ice*ripple*(.63+.72*B)*plate(r-1.048);
    return col+vec3(1.74,.126,.018)*(beam(stylus,.013)*1.55+.154*beam(stylus,.053))*(1.+S+K);
}
`,
        // 32. Splinter
        `// Ray intersections against four pairs of opposing crystal faces.
// The entry and exit normals split the image of the axial light.
vec4 facets(vec3 p){
    return vec4(p.x+p.y+p.z,p.x+p.y-p.z,p.x-p.y+p.z,p.x-p.y-p.z);
}
vec3 planeNormal(vec4 d){
    vec3 n=d.x>d.y?vec3(1.,1.,1.):vec3(1.,1.,-1.);
    vec3 m=d.z>d.w?vec3(1.,-1.,1.):vec3(1.,-1.,-1.);
    return max(d.x,d.y)>max(d.z,d.w)?n:m;
}
vec3 paint(vec2 p){
    float t=.27*T+.39*DRIVE,travel=1.4*RUSH;
    float align=smoothstep(.08,.9,NWBUILD)*(1.-NWDROP);
    float bloom=NWDROP*smoothstep(.01,.23,1.-NWDROP);
    float orbitTime=.52*GLIDE+.28*SHIMMER;
    vec2 pursuit=.23*vec2(sin(.64*t),cos(.89*t));
    vec2 uv=turn(.22*t+.37*sin(.53*t))*p-pursuit;
    uv.x+=.23*sin(.49*t)*uv.y;
    uv.y*=.94+.093*sin(.89*t);
    float r=length(uv);
    float a=atan(uv.y,uv.x+.00001);
    vec3 pearl=vec3(.83,1.11,1.46),cyan=vec3(.018,.6,1.14);
    vec3 red=vec3(1.23,.033,.13),violet=vec3(.31,.074,.89);
    vec3 col=space(uv+.014*SHIMMER)*.78;
    vec2 dir=uv/max(.0001,r);
    float plume=noise2(dir*16.+.47*t);
    float rays=noise2(dir*55.+t*.17);
    col+=mix(cyan,violet,plume)*beam(r,.66)*(.11+.84*sq(plume)*rays);
    float frontWave=beam(r-.12-1.84*AGE,.084)*exp(-2.9*AGE);
    float eclipse=.101+.026*B+.013*K+.016*sin(7.*a+.85*t);
    float core=beam(r-eclipse,.031);
    float halo=beam(r,.26)*(.087+.24*plume);
    col+=cyan*halo+pearl*(core*.83+.46*beam(uv.y,.006)*beam(r,.76));
    col+=mix(red,cyan,plume)*frontWave*(.42+.71*sq(rays));
    col+=pearl*beam(r,.087+.024*K)*1.17;
    vec3 ray=vec3(uv*.72,1.);
    for(int i=8;i>=0;i--){
        float id=floor(travel)+float(i),z=.85*(1.+float(i)-fract(travel));
        float burst=beam(z-.47-4.52*AGE,.65)*exp(-1.23*AGE);
        // The rings lock into two opposed fans. As each ring lets go
        // the tips pitch forward and the cleaved faces tumble apart.
        float delay=beam(z-.57-5.84*(1.-NWDROP),1.04)*NWDROP;
        float hand=mod(id,2.)*2.-1.;
        float dial=orbitTime+hand*.18*sin(1.39*orbitTime)+.043*z;
        float freeSpin=1.26*sin(.74*t+id*1.19)+.81*cos(.38*t+id*4.27);
        float roll=dial+(1.-align)*freeSpin+.22*burst+hand*(.74*delay+.41*bloom);
        float count=5.+floor(4.*hash(vec2(id,7.)));
        float da=TAU/count;
        float index=floor((a-roll)/da+.5);
        float seed=hash(vec2(mod(index,count),id));
        float pitch=hash(vec2(id,mod(index,count)+6.1));
        float note=past(seed,.113*z);
        float sweep=sin(da*index+roll+.79*t+.42*id);
        float jaw=cos(2.*(da*index+roll-orbitTime));
        float orbit=.87+.76*seed+.18*cos(t*1.8+id)+.099*B+.11*K+.12*note;
        orbit+=.21*sweep+.29*burst;
        orbit=mix(orbit,.92-.29*jaw+.093*hand,align);
        orbit+=.43*delay+.26*bloom+.31*NWBREAK;
        z+=.29*hand*jaw*align*smoothstep(.45,1.09,z)*(1.-smoothstep(5.,7.,z));
        float lengthX=orbit*(.27+.26*pitch+.079*M+.046*STRIKE);
        lengthX=mix(lengthX,orbit*(.48+.19*jaw),align);
        float thick=orbit*da*(.11+.12*seed+.032*note+.021*H+.061*align);
        thick*=1.-.24*NWBREAK;
        vec3 dims=vec3(lengthX,thick,.73*thick);
        mat2 spin=turn(-da*index-roll);
        float angle=.57*sin(t*1.23+seed*26.)+.23*STRIKE+.21*burst;
        mat2 tilt=turn(mix(angle,.51*hand*jaw,align)+.91*delay*hand);
        mat2 twist=turn(.58*t+.54*SHIMMER+seed*36.+.33*burst+1.83*delay);
        vec3 o=vec3(-orbit,0.,-z);
        vec3 d=vec3(spin*ray.xy,1.);
        o.xz=tilt*o.xz; d.xz=tilt*d.xz;
        o.yz=twist*o.yz; d.yz=twist*d.yz;
        o/=dims; d/=dims;
        vec4 ro=facets(o),rd=facets(d);
        vec4 safe=(2.*step(vec4(0.),rd)-1.)*max(vec4(.00001),abs(rd));
        vec4 lo=(-sign(safe)-ro)/safe,hi=(sign(safe)-ro)/safe;
        float front=max(max(lo.x,lo.y),max(lo.z,lo.w));
        float back=min(min(hi.x,hi.y),min(hi.z,hi.w));
        if(front<=.0||back<=front)continue;
        // The onset opens a wedge through the solid. If the ray first
        // enters the gap, intersect its inner cleavage plane instead.
        vec3 fracture=vec3(1.,.32*cos(17.*pitch),.19*sin(id));
        float split=dot(fracture,o)+.17*sin(seed*35.);
        float speed=dot(fracture,d);
        float aperture=(.009+.067*note+.081*K+.21*burst+.047*STRIKE)*(1.-.89*align)+.21*delay+.062*bloom;
        float localX=split+front*speed;
        float isCap=0.;
        if(abs(localX)<aperture){
            if(abs(speed)<.00001)continue;
            front=(sign(speed)*aperture-split)/speed;
            if(front>=back)continue;
            isCap=1.;
        }
        vec3 n=mix(planeNormal(lo),fracture,isCap)/dims;
        n=normalize(n)*sign(-dot(n,d*dims));
        vec3 exitN=planeNormal(-hi)/dims;
        exitN=normalize(exitN)*sign(dot(exitN,d*dims));
        vec3 rdN=normalize(d*dims);
        vec3 refl=reflect(rdN,n);
        vec3 inside=refract(rdN,n,.653);
        vec3 through=reflect(inside,exitN);
        vec3 pos=o+front*d;
        float ridge=min(abs(pos.x),min(abs(pos.y),abs(pos.z)));
        float rim=beam(ridge,.013+.009*z);
        float fresnel=sq(1.-abs(dot(rdN,n)));
        float strip=refl.x+.43*refl.y+.19*sin(5.*refl.z+t+pos.x);
        float spec=beam(strip-.42,.082)+.47*beam(strip+.61,.16);
        float fire=beam(through.y-.28*pos.x+.34*pos.y,.11);
        float hue=.5+.5*cos(11.*seed+id+.38*t);
        vec3 gem=mix(mix(cyan,violet,smoothstep(.24,.78,hue)),red,smoothstep(.68,.98,hue));
        vec3 pane=gem*(.043+.73*spec+.36*fire+.24*abs(n.y))*(.42+note+.26*M);
        float edgeF=beam(abs(split+front*speed)-aperture,.017);
        pane+=mix(gem,pearl,.64)*edgeF*(.42+H+.74*S);
        pane+=gem*beam(sin(31.*pos.y+11.*pos.z),.43)*isCap*(.39+H);
        pane+=pearl*(.24*rim+.55*sq(spec)+.44*fresnel)*(.41+H+.83*S);
        pane+=mix(red,cyan,pitch)*beam(abs(strip)-.52,.023)*(.48+H);
        vec3 farPos=o+back*d;
        float caustic=beam(abs(farPos.y)-.38*abs(farPos.z),.038);
        float band=beam(strip+.66*pos.z-.14*pos.y,.11);
        float striping=beam(sin(21.*pos.x+8.*pos.y),.17);
        float facetsShade=.57+.41*sin(13.*n.x-7.*n.y+3.*n.z+id);
        pane*=facetsShade;
        pane+=gem*(.36*caustic+.13*striping*band);
        pane+=pearl*(.57*band+.31*caustic)*(.41+note+.31*S);
        float fade=smoothstep(.11,.51,z)*(1.-smoothstep(5.41,7.63,z));
        float glass=1.-exp(-8.*(back-front));
        float diffraction=through.x+.31*through.z+.41*pos.x;
        pane+=vec3(beam(diffraction+.24,.047),beam(diffraction+.17,.038),beam(diffraction+.11,.044))*(.31+.49*H+.37*burst);
        vec2 cleavage=vec2(9.*pos.y-3.*pos.z,6.*farPos.x+1.2*through.y);
        float fissures=etch(cleavage.x+abs(cleavage.y),.036)+.42*etch(cleavage.x-cleavage.y,.024);
        pane+=opal(.27*id+.28*through.z)*fissures*(.23+.49*rim+.59*note+.43*NWTONE);
        col=mix(col,mix(col*.47,pane,.71*glass+.27),fade);
        col+=mix(gem,pearl,.46)*sq(1.-glass)*fade*(.87+H+.53*S);
    }
    vec2 dust=vec2(a*12.7324,log(.06+r)*9.-SHIMMER*3.);
    return col+pearl*stars(dust,1.)*(.47+H+S);
}
`,
        // 33. Midnight Rain
        `// Cross streets, elevated rails and cantilevered signs sail past the camera.
// The mirrored ray starts below the road so reflections meet every support.
vec3 paint(vec2 p){
    float t=1.72*RUSH+.99*GLIDE+.23*sin(.87*GLIDE);
    float thrust=exp(-6.*AGE)*sin(9.*AGE);
    float corridor=NWBUILD*(1.-.68*NWBREAK);
    float release=smoothstep(.0,.14,NWDROP)*(1.-smoothstep(.92,1.,NWDROP));
    float cam=.68*sin(.37*T)+.18*cos(.62*T), eye=.77+.21*sin(.56*T)+.14*thrust;
    eye+=.38*NWBREAK-.23*corridor;
    cam*=1.-.41*corridor;
    vec2 v=turn(.143*sin(.55*T)+.031*M*cos(.67*T))*(p*1.02);
    v+=vec2(.19*cos(.37*T),.045+.07*sin(.41*T));
    v/=1.44+.07*K;
    bool wet=v.y<0.;
    float zfloor=eye/max(.002,abs(v.y));
    float gloss=1.,crown=0.,wake=0.;
    wet=wet&&zfloor*abs(v.x)<2.55-cam*sign(v.x);
    if(wet){
        vec2 st=vec2(cam+v.x*zfloor,t+zfloor);
        float n=noise2(st*vec2(7.,51.))+.54*noise2(st*vec2(23.,129.))-.77;
        // A bass front runs down both puddles. Treble animates rain crowns.
        wake=beam(zfloor-1.1-16.*AGE,.34+.47*AGE)*exp(-2.*AGE);
        vec2 pool=st*1.92;
        float seed=hash(floor(pool));
        float life=fract(1.73*SHIMMER+seed*9.);
        vec2 drop=fract(pool)-.5;
        float d=length(drop)-.43*sqrt(life);
        crown=beam(d,.025+.014*S)*(1.-life)*smoothstep(.27,.78,seed);
        n+=.44*wake*cos(7.5*zfloor)+.37*crown;
        gloss=.41+.31*n+.24*noise2(st*2.);
        v+=abs(v.y)*n*vec2(.166,.31+.15*B);
        eye=-eye; v.y=-v.y;
    }
    vec3 red=vec3(1.56,.017,.105),ice=vec3(.005,.52,1.31),lamp=vec3(1.58,.6,.22);
    vec2 sky=v-vec2(.045*cos(.15*T),.305);
    float luna=length(sky)-.126-.012*B;
    float fog=beam(v.x,.205)*beam(v.y,.59);
    vec3 skyColor=vec3(.016,.023,.061)+vec3(.38,.049,.138)*fog;
    skyColor+=lamp*(.12*beam(luna,.095)+.51*(1.-smoothstep(-.002,.002,luna)));
    skyColor*=.42+.85*noise2(v*5.+vec2(.12*T,0.))+.21*noise2(v*29.);
    skyColor+=lamp*beam(length(v),.061+.023*K);
    float side=sign(v.x+1e-6);
    float depth=(2.55-cam*side)/max(.001,abs(v.x));
    float y=v.y*depth+eye,road=t+depth;
    vec2 wall=vec2(.296*road,.43*y),cell=floor(wall);
    float n=hash(vec2(cell.x,side+10.)),power=past(n,depth*.027);
    vec2 g=fract(wall);
    vec3 tint=mix(ice,red,smoothstep(.27,.74,n));
    vec2 windows=wall*vec2(7.,5.);
    vec2 pane=fract(windows)-.5;
    float glass=step(.4,hash(floor(windows)+side*23.))*(1.-smoothstep(.31,.43,max(abs(pane.x),abs(pane.y))));
    float blind=beam(fract(windows.y*5.)-.5,.33);
    vec3 city=vec3(.009,.014,.038)+tint*.023+mix(tint,vec3(.65,.8,1.),.48)*glass*(.04+.28*power+.083*blind);
    city*=smoothstep(.0,.12,g.x);
    city+=tint*(beam(g.x-.048,.009)+.22*beam(g.x-.048,.051))*(.45+power);
    city+=tint*beam(g.y-.09,.012)*(.7+.61*STRIKE);
    float bridges=beam(g.y-.77-.06*cos(6.28*g.x),.009);
    city+=opal(.26*cell.x+.41*side)*(bridges*(.39+power)+
        inlay(windows,.32*SHIMMER)*glass*.48)*(1.-smoothstep(8.,22.,depth));
    float rail=beam(y-.45,.038)+.27*beam(y-.45,.16)+.45*beam(y-.24,.018);
    city+=mix(ice,red,step(0.,side))*rail*(.89+.61*sin(road*1.45+3.*T));
    float tower=smoothstep(-.08,.015,3.7+11.*n-y)*smoothstep(-.04,.01,y);
    vec3 col=mix(skyColor,city,tower*(1.-smoothstep(9.,32.,depth)));
    for(int i=6;i>=0;i--){
        float id=floor(t*.296)+1.+float(i), z=id/.296-t;
        vec2 hit=v*z+vec2(cam,eye);
        float x=abs(hit.x),s=sign(hit.x),h=abs(hit.y);
        float seed=hash(vec2(id,s+11.)),amp=past(seed,z*.045);
        vec3 neon=mix(ice,red,smoothstep(.28,.68,seed));
        float ripple=beam(z-14.*AGE,.92)*exp(-1.6*AGE);
        float span=1.96-.42*seed-.18*M+.09*cos(2.3*T+id)+.24*NWBREAK;
        vec2 plate=vec2(x-span,h-2.16-.73*seed+.28*ripple);
        plate=turn((.07+.187*STRIKE)*sin(id*3.2+2.*T))*plate;
        float d=box(plate,vec2(.26,.83+.19*amp))-.04;
        float post=box(vec2(x-2.19,h-1.67),vec2(.055,1.67));
        float girder=abs(h-3.72+.44*max(x-1.46,0.))-.106;
        float bridge=mod(id,3.)<1.?girder:5.;
        float vis=smoothstep(0.,.51,z)*(1.-smoothstep(13.,23.,z))*(1.-smoothstep(2.54,2.61,x));
        float aa=min(.067,.008+pixel()*z*.55);
        vec3 metal=vec3(.014,.019,.041)+neon*.037;
        float geo=min(post,bridge);
        col=mix(col,metal,vis*(1.-smoothstep(-aa,aa,geo)));
        col+=vis*(neon*beam(geo,.017+.35*aa)+lamp*beam(bridge+.07,.018)*beam(fract(x*5.)-.5,.18))*(.5+.54*H);
        // A lit train crosses the sky on every third span. Its windows
        // and running gear share one coordinate in the wet reflection.
        if(mod(id,3.)<1.){
            float u=hit.x+mix(-1.,1.,mod(id,2.))*(3.1*DRIVE+.61*T)+id*12.;
            float car=fract(u*.218)-.5;
            float height=h-4.13;
            float shell=box(vec2(car*4.59,height),vec2(2.11,.31))-.057;
            float sideLight=beam(height+.277,.018+.44*aa);
            float glass=box(vec2((fract(u*1.96)-.5)*.51,height-.05),vec2(.166,.123))-.036;
            float index=hash(vec2(id,floor(u*1.96)));
            vec3 train=vec3(.024,.041,.074)+ice*.09*(.5+.5*cos(16.*height));
            train+=mix(ice,lamp,index)*(.44+.41*index+.26*STRIKE)*(1.-smoothstep(-aa,aa,glass));
            train+=red*sideLight*(.83+M)+lamp*beam(shell,.018+.34*aa)*.51;
            col=mix(col,train,vis*(1.-smoothstep(-aa,aa,shell)));
            float rail=beam(h-3.683,.024+.19*aa);
            col+=vis*rail*ice*(.34+ripple+step(.55,fract(x*3.7))*.41);
        }
        // The elevated railway alternates with pairs of hinged road spans.
        // The pins lift in sequence, making a wave of open bridges ahead.
        if(mod(id,3.)>=1.){
            float cue=.5+.5*sin(.79*GLIDE-id*1.17+.89*s);
            float front=beam(z-19.*(1.-NWDROP),3.27)*release;
            float open=sat(.23+.71*NWBREAK+.39*cue-.39*corridor+front*1.23+.26*release);
            float angle=.217+open*1.15;
            vec2 pivot=vec2(2.23-x,h-1.49-.37*mod(id,2.));
            vec2 arm=turn(-angle)*pivot;
            float spanLen=1.99+.18*corridor;
            float along=arm.x/spanLen;
            float taper=mix(.16,.054,sat(along));
            float beamD=box(vec2(arm.x-spanLen*.5,arm.y),vec2(spanLen*.5,taper));
            float hole=abs(fract(along*8.)-.5);
            float brace=beam(abs(arm.y)-taper*(1.-2.*hole),.018+.27*aa);
            float hub=length(pivot)-.188;
            float cap=length(arm-vec2(spanLen,0.));
            vec3 stripe=opal(.17*id+.43*s+.19*NWTONE);
            vec3 deck=metal+stripe*(.051+.34*brace+.51*beam(arm.y+taper*.72,.016));
            float cover=min(beamD,hub);
            col=mix(col,deck,vis*(1.-smoothstep(-aa,aa,cover)));
            col+=vis*(stripe*beam(cover,.017+.29*aa)*(.64+amp)+lamp*beam(hub+.048,.018));
            col+=vis*lamp*(beam(cap,.053)+.23*beam(cap,.19))*(.73+1.53*front+.33*H);
        }
        vec2 ink=vec2(plate.x*2.48,plate.y*2.31);
        vec2 glyph=vec2(ink.x,fract(ink.y)-.5);
        float mark=hash(vec2(floor(ink.y)+17.*s,id));
        float stroke=abs(box(glyph,vec2(.29,.26)));
        if(mark<.31)stroke=abs(length(glyph)-.302);
        else if(mark<.63)stroke=abs(abs(glyph.x)+abs(glyph.y)-.36)*.707;
        float pen=mix(abs(glyph.x),abs(glyph.y),step(.5,mark));
        stroke=min(stroke,pen+max(.0,max(abs(glyph.x),abs(glyph.y))-.28));
        vec3 ad=metal+neon*(beam(d+.07,.016+.4*aa)+.17*amp);
        ad+=mix(neon,vec3(1.),.48)*beam(stroke,.081)*smoothstep(.05,.17,-d)*(.61+amp+.45*STRIKE)*(.83+.17*sin(3.*SHIMMER+TAU*mark));
        ad+=opal(.19*id+.47*mark)*inlay(ink*vec2(7.,9.),SHIMMER*.27)*(.56+amp);
        col=mix(col,ad,vis*(1.-smoothstep(-aa,aa,d)));
        col+=vis*neon*(beam(d,.028)+.21*beam(d,.21))*(.62+amp+.35*S+.64*ripple);
    }
    if(wet){
        float x=abs(cam+v.x*zfloor);
        col=col*gloss+vec3(.012,.019,.035);
        col+=mix(ice,red,smoothstep(-.3,.3,v.x))*wake*(.13+.29*beam(x-1.14,.28));
        col+=vec3(.52,.76,1.)*crown*(.31+.71*H+.84*S);
        col+=lamp*beam(x-.91,.027)*smoothstep(.08,.16,v.y)*step(.43,fract(.41*(zfloor+t)));
    }
    for(int i=0;i<3;i++){
        float f=float(i);
        vec2 rain=vec2(p.x-(.15+.077*sin(.63*T))*p.y,p.y)*vec2(61.-21.*f,8.-2.8*f);
        float n=hash(vec2(floor(rain.x),f+3.));
        rain.y+=SHIMMER*(3.8+3.*n)+17.*n;
        vec2 drop=fract(rain)-.5;
        float streak=beam(drop.x,.044+.023*S)*edge(drop.y,.28+.11*H-.133*NWBREAK);
        col+=vec3(.54,.74,1.)*streak*smoothstep(.53,.93,hash(floor(rain)))*(.38+.81*S);
    }
    return col;
}
`,
        // 34. Nautilus
        `// Follow a logarithmic coil down its hollow axis. A conical cut changes the
// apparent pitch across the frame as the camera leans over the pearl chambers.
vec3 paint(vec2 p){
    float puff=exp(-4.8*AGE)*sin(10.2*AGE);
    float dive=.224*RUSH+.2*GLIDE;
    float tide=.71*sin(.31*T);
    float tilt=.38+.31*sin(.38*T)+.066*puff;
    vec2 center=vec2(.36*sin(.42*T),.23*cos(.51*T));
    vec2 ray=turn(.31*sin(.37*T))*(p-center);
    ray.y/=cos(tilt);
    float r=max(.0003,length(ray));
    vec2 q=turn(-.24*T)*ray/(1.+.24*r+.11*ray.y*sin(tilt));
    float a=atan(q.y,q.x+1e-6);
    float z=log(length(q)+.0001)-dive-.049*B;
    float spiral=z*.91-a/TAU;
    // The chamber doors open in a helical procession. A second, reverse
    // spiral of smaller pearls is visible under the curled outer lips.
    float release=NWDROP*(1.-NWDROP)*4.;
    float wind=3.*a+3.1*z-.89*GLIDE;
    float unfold=sat(.13+.31*NWBUILD+.47*release+.19*sin(wind)-.28*NWBREAK);
    spiral+=.169*unfold*sin(3.*a-GLIDE+.9*z);
    a+=.24*unfold*sin(2.*a+.73*z+.31*T);
    // Advect a pressure front through the chambers from the narrow end.
    float wavefront=beam(log(r+.02)+2.65-6.3*AGE,.53)*exp(-1.2*AGE);
    float pulse=past(.49+.42*cos(4.*a),sat(.42*r));
    spiral-=.058*wavefront+.034*(pulse-.36);
    float u=fract(spiral),arc=sin(PI*u);
    float oldArc=arc;
    u+=.088*arc*sin(a+.81*T)*sin(tilt);
    arc=sin(PI*u);
    float phase=16.*a/TAU+.66*arc+.37*u+.073*M*cos(9.*u)+.039*STRIKE+.12*wavefront+.29*sin(a+.54*T)*arc;
    float v=fract(phase);
    float warp=sin(v*PI);
    v+=warp*arc*(.13*sin(a+.4*T)+.045*tide);
    float rib=sin(PI*v);
    float f=past(.48+.46*cos((floor(phase)+.5)*PI*.125),sat(.85-r*.56));
    float shell=sqrt(max(.0,arc*rib));
    float edgeR=min(u,1.-u),edgeV=min(v,1.-v);
    float wall=min(edgeR,.34*edgeV);
    float h=cos(u*PI),j=cos(v*PI);
    float curve=1.+.49*cos(PI*u)+.28*M+.21*wavefront;
    vec3 n=normalize(vec3(h*rib+curve*j*arc,j*arc*1.77-.19*h*rib,.11+shell));
    n.xy=turn(a+.24*T)*n.xy;
    n.yz=turn(-tilt)*n.yz;
    vec3 ref=reflect(normalize(vec3(ray*.47,-1.)),n);
    float grain=sin(94.*u+12.*v+4.*sin(9.*v+SHIMMER));
    float foil=5.*ref.x+2.4*ref.z+1.4*cos(8.*u+T)+.15*grain;
    vec3 nacre=mix(vec3(.002,.098,.19),vec3(.23,.82,.68),.5+.49*sin(foil));
    nacre=mix(nacre,vec3(.94,.46,.19),.42*sq(.5+.5*cos(3.7*ref.y+foil*.74)));
    vec3 gold=vec3(1.27,.57,.12),milk=vec3(.68,1.,.94);
    float lamp=ref.y-.42*ref.x+.2*sin(ref.z*6.+T);
    float spot=beam(lamp-.37,.095)+.41*beam(lamp-.58,.024);
    vec3 col=nacre*(.087+shell*(.47+.57*f+.11*grain))*(.63+.37*n.y);
    col+=milk*spot*(.32+shell+.39*H)*(.42+.58*shell);
    // Light leaks under the lip opposite the moving key light.
    float shadow=mix(v,1.-v,smoothstep(-.3,.3,sin(a+.24*T)));
    col*=.27+.73*smoothstep(.003,.066,wall);
    col*=.51+.49*smoothstep(.0,.24,shadow);
    col+=vec3(.021,.51,.45)*beam(shadow-.89,.06)*arc*(.24+.49*wavefront);
    col+=milk*wavefront*.19*shell;
    float throat=beam(r,.34);
    col+=gold*beam(sin(44.*oldArc+19.*v-3.*SHIMMER),.106)*arc*shell*(.035+.13*H+.17*S)*(1.-throat);
    float aa=clamp(pixel()*.37/r,.003,.046);
    col+=gold*(beam(wall,.006+aa)+.44*beam(wall-.022,.003+aa*.47))*(.51+.35*n.x+.42*S);
    col+=milk*beam(edgeR-.047,.007)*(.67+.67*sin(25.*v+SHIMMER));
    float ribs=plait(5.*u,9.*v+.34*f,.71*T+spiral);
    float pearlRow=inlay(vec2(27.*v,u*5.),.28*SHIMMER);
    col+=opal(.39*u+.21*v+.16*f)*(ribs*.29+pearlRow*.54)*(.44+wavefront+.37*H)*shell;
    vec2 pearl=(vec2(u,v)-vec2(.67,.47))*vec2(2.68,1.);
    float size=.121+.057*f+.024*K+.044*wavefront;
    vec2 pt=pearl/size;
    float d=length(pt),height=sqrt(max(.0,1.-dot(pt,pt)));
    vec3 gem=mix(vec3(.009,.066,.124),vec3(.4,.86,.8),sat(.39+.36*pt.y+.31*height));
    gem+=gold*beam(d-.88,.075)+milk*beam(length(pt-vec2(-.39,.41)),.18)*2.;
    col=mix(col,gem,1.-smoothstep(.92,1.08,d));
    col+=gold*beam(d-1.,.11)*(.71+.58*STRIKE);
    float lit=beam(sin(PI*(spiral+.44*DRIVE)),.1);
    col+=gold*lit*shell*(.073+.14*B);
    float gap=unfold*(.19+.21*arc);
    float lip=gap-min(v,1.-v);
    float spiralB=.81*z+a/TAU+.16*sin(2.*a+.38*GLIDE);
    float along=fract(spiralB),arch=sin(PI*along);
    float bead=fract(24.*a/TAU+arch+.37*GLIDE);
    float seam=beam(min(bead,1.-bead),.047+.61*aa);
    float ridges=sin(PI*bead)*arch;
    vec3 recess=vec3(.008,.031,.052)+opal(.15+.51*along+.23*NWTONE)*(.12+.36*sq(ridges));
    recess+=gold*(seam*.53+.33*beam(arch,.064))*(.32+.75*f);
    recess+=milk*beam(length(vec2(bead-.51,2.16*(along-.54))),.113)*(.43+.67*H);
    float cutaway=smoothstep(.0,.057,gap);
    col=mix(col,recess*(.27+.73*smoothstep(.02,.15,lip)),cutaway*smoothstep(-aa,aa,lip));
    col+=cutaway*beam(lip,.013+aa)*mix(gold,milk,.34+.32*cos(wind))*(.47+.49*arc);
    col*=smoothstep(.012,.27,r)*(.59+.41*smoothstep(.0,.84,r));
    col+=vec3(.014,.46,.46)*beam(r,.17)+gold*beam(r,.045+.017*K);
    // Unseated pearls follow the helix in free space above the chambers.
    for(int i=4;i>=0;i--){
        float id=floor(1.35*dive)+1.+float(i),depth=id-1.35*dive;
        float pressure=beam(depth-7.7*AGE,.79)*exp(-1.35*AGE);
        float phi=id*2.4-.41*T+.34*sin(.74*T+id)+.09*STRIKE+.9*release*sin(id+.72*depth);
        vec2 place=(.91-.21*pressure-.29*NWBUILD+.41*release)*vec2(cos(phi),sin(phi));
        vec2 x=(ray*depth*.72-place+.26*center)/(.095+.028*B+.022*pressure);
        float radius=length(x);
        float vis=smoothstep(.19,.67,depth)*(1.-smoothstep(3.4,5.,depth));
        if(radius<2.){
            vec2 local=x;
            local.y*=cos(tilt);
            radius=length(local);
            vec3 normal=vec3(local,sqrt(max(.0,1.-dot(local,local))));
            vec3 env=reflect(vec3(0.,0.,-1.),normal);
            float strip=beam(env.y+.46*env.x-.28,.11);
            vec3 tint=mix(vec3(.003,.043,.069),vec3(.32,.78,.64),sat(.27+.51*local.y+.34*normal.z));
            tint+=gold*beam(radius-.88,.059)*(.42+.52*H)+milk*(strip*.49+beam(length(local-vec2(-.38,.41)),.137)*1.34);
            tint+=gold*beam(env.y+.46*env.x+.64,.16)*.52;
            col*=1.-vis*.47*beam(length(local+vec2(.23,-.24)),.73);
            col=mix(col,tint,vis*(1.-smoothstep(.96,1.04,radius)));
            col+=milk*beam(radius-1.,.075)*(.34+.61*S)*vis;
        }
    }
    return col+milk*stars(p*.82+center*.5-vec2(.021,.064)*T,9.)*(.23+.37*S);
}
`,
        // 35. Photosphere
        `// Skim the sun. The apparent horizon is the tangent of the photosphere,
// and erupting loops pass in front of the distant eclipsing moon.
vec3 paint(vec2 p){
    float run=1.81*GLIDE+.17*sin(.71*GLIDE);
    float leap=exp(-4.7*AGE)*sin(8.2*AGE);
    // A transit pulls the magnetic field into twin polar jets.
    float surge=4.*NWDROP*(1.-NWDROP);
    float eclipse=sat(NWBUILD*.83+surge*.34+.19*sin(.61*GLIDE)-.39*NWBREAK);
    float altitude=.82+.52*sin(.55*T)+.14*B+.14*leap+.69*NWBREAK;
    vec2 uv=turn(.317*sin(.34*T)+.049*M*cos(.48*T))*(p*.88);
    vec3 ray=normalize(vec3(uv.x,uv.y-.58-.12*cos(.55*T),1.49));
    vec3 eye=vec3(0.,7.5+altitude,0.);
    float front=-dot(eye,ray),disc=front*front+56.25-dot(eye,eye);
    float dist=disc>0.&&front>0.?front-sqrt(disc):50.;
    float horizon=ray.y+sqrt(1.-56.25/dot(eye,eye));
    vec3 coal=vec3(.27,.009,.013),fire=vec3(1.4,.119,.007),honey=vec3(1.53,.66,.069);
    // Deep chromospheric shadow, hot limb and a cooler ionised return loop.
    coal=mix(coal,vec3(.081,.018,.21),.71);
    vec3 ions=vec3(.057,.47,1.43);
    vec3 col=space(uv+.025*T)+coal*(.093+.37*beam(horizon,.33));
    float firestorm=noise2(vec2(13.*ray.x-run,.41*T+5.*ray.y));
    col+=fire*beam(horizon,.173)*(.13+.64*firestorm);
    vec2 orb=uv-vec2(.48*sin(.31*T+.5),.71+.105*sin(.49*T));
    orb+=vec2(.22*sin(.31*T+.5)*eclipse,.286*eclipse);
    float moonR=.227+.027*B+.162*eclipse;
    float moon=length(orb)-moonR;
    float theta=atan(orb.y,orb.x+1e-6);
    float knot=sin(5.*theta-.53*SHIMMER+1.2*sin(theta*3.+T));
    float limb=beam(moon-.029-.011*knot,.006);
    col+=honey*limb*sq(.46+.54*knot)*(.24+.42*S);
    col+=fire*beam(moon,.096)*.36;
    col=mix(vec3(.009,.003,.016),col,smoothstep(-.005,.005,moon));
    col+=honey*beam(moon,.007)*(.36+.7*sat(-orb.y*5.)+.48*S);
    vec2 magnet=turn(.58*sin(.32*GLIDE)+.18*cos(.43*T))*orb;
    float lat=abs(magnet.y)-moonR;
    float fan=magnet.x-.085*sin(9.*lat-1.73*GLIDE)*lat;
    float fine=.5+.5*cos(92.*fan+1.92*sin(13.*lat-1.23*SHIMMER));
    float beamWidth=.009+.23*max(.0,lat)*(.31+.69*surge);
    float jet=beam(fan,beamWidth)*smoothstep(-.013,.036,lat)*exp(-3.1*max(.0,lat));
    col+=mix(ions,honey,smoothstep(-.27,.27,magnet.y))*jet*(.49+fine)*(eclipse+surge);
    float corona=moon-.037-.22*surge-.028*sin(7.*theta-.73*T);
    col+=opal(.47+.11*NWTONE)*beam(corona,.007+.014*H)*(.27+.72*surge)*(.51+.49*cos(15.*theta+2.3*GLIDE));
    if(dist<20.){
        vec3 loc=eye+ray*dist;
        vec2 slab=vec2(loc.x,7.5*atan(loc.z,loc.y)+run);
        vec2 drift=vec2(noise2(slab*1.6-.18*T),noise2(slab.yx*2.+.14*T));
        vec2 bed=slab*3.3+drift*(2.6+.53*M);
        float boil=fbm(bed),spots=noise2(bed*3.2+3.7*boil);
        float flow=sin(19.*boil+3.2*spots-SHIMMER);
        float grain=noise2(bed*10.6+spots*2.2);
        // A compressive front leaves a darker wake as it runs down the surface.
        float front=length(vec2(loc.x,slab.y-run))-.14-7.22*AGE;
        float crest=beam(front,.113+.19*AGE)*exp(-1.2*AGE);
        float wake=beam(front+.35,.23)*exp(-1.01*AGE);
        float e=smoothstep(.31,.87,boil+.18*spots+.106*grain);
        float amp=past(.51+.45*sin(slab.x*1.2),sat(dist*.22));
        col=coal*(.12+.38*e)+fire*e*e*(.37+amp+.27*flow);
        col+=honey*sq(sq(e))*(.06+.45*spots+.37*grain+.23*H);
        col+=honey*(beam(flow,.24)*sq(e)*(.37+.33*S)+crest*(.28+.73*grain));
        col*=1.-.51*wake;
        float magnetic=beam(sin(16.7*boil+1.34*spots+.76*flow-.62*SHIMMER),.158);
        col+=opal(.43+.61*boil)*magnetic*(.31+amp+.92*crest)*(.28+.51*e);
    }
    col+=honey*beam(horizon,.017+.025*firestorm)*(.76+.57*K);
    for(int i=5;i>=0;i--){
        float id=floor(run)+1.+float(i),z=id-run;
        vec2 q=ray.xy*z/max(.18,ray.z)+vec2(.27*sin(.52*T),altitude+.06667*z*z);
        float n=hash(vec2(id,23.)),power=past(n,z*.15);
        float width=.85+1.1*n;
        float x=(q.x+.41*sin(id*2.74)+q.y*.23*cos(id))/width;
        float key=floor(x+.5);
        float ignition=beam(z-7.1*AGE,.63)*exp(-1.58*AGE);
        float lift=.32+.83*hash(vec2(key,id))+.42*power+.17*STRIKE+.43*ignition;
        vec2 arc=vec2((fract(x+.5)-.5)*2.62,q.y/lift);
        float flicker=noise2(q*3.7+vec2(id,-1.16*T));
        float d=length(arc)-.97+.24*(flicker-.5);
        float spark=sin(d*53.+flicker*9.-SHIMMER*2.);
        float vis=(1.-smoothstep(.38,.5,abs(fract(x+.5)-.5)))*smoothstep(.0,.46,z)*(1.-smoothstep(4.3,6.,z))*smoothstep(-.19,.19,q.y);
        vis*=1.-smoothstep(dist-.14,dist+.14,z/ray.z);
        vec3 flame=fire*(.32*beam(d,.24)+beam(d,.075)*(.27+.6*flicker));
        flame+=honey*(beam(d,.023)+beam(spark,.25)*beam(d,.166)*.57)*(.5+H);
        float thread=beam(d-.069-.034*cos(arc.x*11.+2.1*SHIMMER),.014);
        flame+=honey*thread*(.21+.64*S);
        flame+=ions*beam(d+.096+.05*flicker,.024)*(.47+.82*power);
        col+=flame*vis*(.19+.31*power+.22*ignition);
    }
    // Tilted flux ropes cross the flight path. Each bright knot travels
    // over the apex into the opposite footpoint before the next one forms.
    for(int i=2;i>=0;i--){
        float id=floor(run*.39)+1.+float(i);
        float z=id/.39-run,skew=.59*sin(3.71*id+.31*T);
        float hit=z/max(.13,ray.z-skew*ray.x);
        vec2 x=ray.xy*hit;
        x.y+=altitude+.0667*sq(ray.z*hit);
        x.x+=.61*sin(2.17*id)+.14*cos(.77*T);
        float bass=past(.094,hit*.13);
        float wake=beam(hit-7.22*AGE,.84)*exp(-1.31*AGE);
        // Each rope divides around the growing magnetic null, then reconnects.
        float split=smoothstep(.1,1.29,x.y)*(.51*eclipse+.61*surge);
        x.x-=split*sin(id*1.58+.71*T);
        x.y/=1.+.46*surge+.17*sin(id)*eclipse;
        vec2 loop=x/vec2(1.19+.36*sin(id*2.53)+.18*bass,1.28+.37*bass+.33*wake+.21*M);
        float a=atan(loop.y,loop.x+1e-6),r=length(loop);
        float twist=9.*a+3.11*SHIMMER+id;
        float depth=hit*ray.z;
        float limit=smoothstep(.1,.71,depth)*(1.-smoothstep(3.8,5.13,depth));
        limit*=smoothstep(-.14,.18,x.y)*(1.-smoothstep(dist-.11,dist+.11,hit));
        float d=r-1.-.042*sin(3.*a+T+id);
        float chord=abs(d)-(.037+.139*split)*cos(twist);
        float stream=beam(sin(2.*a+SHIMMER*1.69+id),.123+.13*H);
        vec3 plasma=fire*beam(d,.083)*(.33+.52*bass);
        plasma+=honey*(beam(chord,.008)+beam(d,.019)*.36)*(.56+.22*STRIKE);
        plasma+=vec3(1.5,.98,.53)*beam(d,.047)*stream*(.87+S)+fire*wake*beam(d,.18);
        float reverse=beam(d-.14-.038*sin(1.44*twist),.019+.021*fwidth(a));
        plasma+=ions*(reverse+.28*beam(d-.13,.078))*(.66+.71*bass+.76*H);
        plasma+=opal(.37+.16*id)*beam(d,.15)*etch(2.*a/PI-.75*SHIMMER,.08)*(.54+.73*S);
        plasma+=ions*beam(d+.32*split,.023)*split*(.39+.61*stream);
        col+=plasma*limit*.76;
    }
    return col+fire*stars(uv-vec2(.069,.14)*SHIMMER,9.)*(.82+.74*S);
}
`,
        // 36. Gyroid
        `// A continuous positive channel runs through the gyroid along (pi/2,t,0).
// The field gradient supplies normals, including the edges of the side passages.
vec3 paint(vec2 p){
    float travel=1.38*RUSH+.81*GLIDE;
    vec3 pos=vec3(PI*.5+.215*sin(.78*T),travel,.198*cos(.93*T));
    vec2 uv=turn(.32*DRIVE+.45*sin(.61*T))*p;
    vec3 rd=normalize(vec3(uv.x+.32*cos(.56*T),1.28+.08*B,uv.y+.3*sin(.47*T)));
    float dist=.0,f=.0;
    float cut=.11+.12*B+.048*STRIKE;
    // Couple the two transverse modes of the lattice. This term vanishes
    // on the flight axis, even when the side branches pinch into saddles.
    float split=4.*NWDROP*(1.-NWDROP);
    float coupling=.61*NWBUILD-.69*split-.34*NWBREAK;
    float force=.0,lip=.0;
    float compression=.167*exp(-1.48*AGE);
    vec3 q=pos,s=sin(q),c=cos(q);
    for(int i=0;i<31;i++){
        // The pressure front narrows each side passage as it goes by.
        lip=q.y-travel-7.21*AGE;
        force=compression*beam(lip,.79);
        f=dot(s,c.zxy)+coupling*c.x*s.z-cut-force-.097*sin(q.y*2.16-.79*SHIMMER);
        if(f<.002+.0008*dist||dist>14.)break;
        dist+=f*(.48-.108*abs(coupling));
        q=pos+rd*dist;
        s=sin(q);c=cos(q);
    }
    vec3 ice=vec3(.008,.75,.97),hot=vec3(1.52,.25,.025),white=vec3(.71,1.07,1.22);
    float haze=beam(length(uv),.53);
    vec3 air=mix(vec3(.015,.075,.135),vec3(.28,.051,.018),haze)+hot*beam(length(rd.xz),.093)*(.47+.37*K);
    vec3 grad=c*c.zxy-s*s.yzx;
    grad.xz+=coupling*vec2(-s.x*s.z,c.x*c.z);
    grad.y+=2.*lip*force/(.6241+lip*lip)-.20952*cos(q.y*2.16-.79*SHIMMER);
    vec3 n=normalize(grad+vec3(1e-6)),ref=reflect(rd,n);
    vec3 samplePoint=q+n*.48;
    vec3 probeC=cos(samplePoint),probeS=sin(samplePoint);
    float occlusion=sat((dot(probeS,probeC.zxy)+coupling*probeC.x*probeS.z-cut-force)*1.37);
    float facing=sat(dot(n,-rd));
    float throat=dot(s,c.yzx);
    float note=past(.5+.48*sin(q.x+q.z),dist*.102);
    float seam=dot(sin(q*2.),cos(q.yzx*2.));
    float pitch=2.11*q.y+1.48*seam+1.16*sin(q.z*2.7)+1.43*M;
    float rib=abs(sin(pitch));
    float plate=beam(rib-.18,.026)+.5*beam(rib-.25,.014);
    float conduit=beam(seam,.063)+.34*beam(abs(seam)-.19,.032);
    float fine=sin(21.*seam+1.17*sin(q.y*3.-T));
    float pulse=beam(sin(.81*q.y-.87*SHIMMER),.19+.13*K);
    float lamp=.69*ref.z-.51*ref.x+.26*cos(4.*ref.y+T);
    float spec=beam(lamp-.42,.073)+.47*beam(lamp-.63,.018);
    float glint=beam(lamp+.58,.061)+.35*beam(lamp+.38,.19);
    float cavity=.34+.56*sq(.5+.5*sin(q.x-q.z+q.y*.62));
    vec3 skin=mix(vec3(.007,.018,.049),vec3(.03,.23,.34),sq(.51+.49*ref.x));
    skin*=.76+.14*fine+.44*note;
    skin*=.57+.43*occlusion;
    skin*=.16+.84*smoothstep(.017,.23,rib);
    skin+=white*(spec*(.73+.59*H)+sq(1.-facing)*.47);
    skin+=hot*(glint*(.84+.52*S)+.071*beam(throat,.37));
    skin+=mix(ice,hot,smoothstep(-.57,.63,throat))*conduit*(.27+.84*note+pulse*(1.15+M));
    skin+=ice*beam(fine,.21)*beam(seam,.36)*.24;
    skin+=mix(ice,hot,.5+.48*sin(2.6*q.y))*plate*(.15+.38*note+force*2.4);
    float train=beam(sin(7.1*throat+1.2*q.z-3.*SHIMMER),.18+.13*S);
    skin+=white*train*beam(rib,.095)*(.38+.39*H);
    skin+=hot*force*(.59+.81*pulse+1.66*sq(1.-facing));
    // Use the actual ray hit for the contours, so they fold around openings.
    vec2 topo=vec2((q.x+q.z)*2.3,3.1*q.y)+s.xy*.72;
    float loops=etch(2.7*throat+.46*sin(4.3*topo.x-T),.043);
    skin+=opal(.21*ref.y+.14*q.y)*(.42*loops+.57*inlay(topo,.18*SHIMMER))*(.44+note+force)*occlusion;
    skin*=cavity*(.33+.81*beam(dist-1.4,3.1));
    float fog=max(smoothstep(1.5,9.6,dist),smoothstep(.035,.26,f));
    float spark=beam(abs(dot(s,c.yzx))-.46,.068);
    skin+=ice*spark*(.075+.13*H)*beam(seam,.72);
    skin+=hot*pulse*sq(1.-facing)*.19;
    vec3 col=mix(skin,air,fog)+hot*haze*(.046+.083*P);
    // Glass motes orbit the hollow axis. Test the ray depth so each one can
    // disappear around the side of a branch rather than shine through it.
    for(int i=3;i>=0;i--){
        float id=floor(travel*.61)+1.+float(i),z=id/.61-travel;
        if(z>dist+1.13)continue;
        float phase=id*2.32+.64*T+.26*sin(.83*T+id)+1.38*split*cos(id*PI);
        vec2 orbit=vec2(cos(phase),sin(phase))*(.48+.14*M-.186*NWBUILD+.23*split);
        vec3 point=vec3(PI*.5+orbit.x,travel+z,orbit.y);
        vec3 delta=point-pos;
        float ahead=dot(rd,delta);
        float power=past(.49+.44*sin(id),.132*z);
        float radius=.093+.069*power+.026*K;
        vec3 local=(rd*ahead-delta)/radius;
        float r=length(local);
        float vis=smoothstep(.12,.56,z)*(1.-smoothstep(4.1,6.52,z));
        vis*=1.-smoothstep(dist-.09,dist+.09,ahead-radius);
        vec3 tint=mix(ice,hot,mod(id,2.));
        // Each orb carries a curved electrode. The pairs unfold in opposite
        // directions, sweeping adjacent tunnels as the charge dissipates.
        vec2 plane=pos.xz-vec2(PI*.5,0.)+rd.xz*z/max(.091,rd.y);
        vec2 dial=turn(-phase)*plane;
        float ring=length(dial)-length(orbit);
        float arc=atan(dial.y,dial.x+1e-6)*cos(id*PI);
        float reach=.21+.91*NWBUILD+1.86*split+.17*NWTONE;
        float gate=smoothstep(-.043,.018,arc)*(1.-smoothstep(reach-.08,reach,arc));
        float front=smoothstep(.17,.59,z)*(1.-smoothstep(4.1,6.53,z));
        front*=1.-smoothstep(dist-.07,dist+.07,z/max(.091,rd.y));
        float track=beam(ring,.013+.002*z)+.37*beam(ring+.051,.007);
        float nodes=etch(3.8*arc-.34*SHIMMER,.071);
        col+=front*gate*(tint*track*(.39+.31*note)+opal(.23*id+.31*NWTONE)*nodes*beam(ring,.033)*(.42+H));
        col+=tint*beam(r,.98)*.26*vis;
        if(r<1.4){
            vec3 bn=local-rd*sqrt(max(.0,1.-r*r));
            vec3 br=reflect(rd,bn);
            float shine=beam(br.x-.43*br.z-.29,.12);
            vec3 ball=tint*(.09+.13*br.z+.67*beam(r-.83,.064));
            ball+=white*(shine+beam(length(bn.xz-vec2(-.31,.38)),.18));
            col=mix(col,ball,vis*(1.-smoothstep(.93,1.05,r)));
            col+=tint*beam(r-1.,.094)*vis*(.57+.51*S);
        }
    }
    return col;
}
`,
        // 37. Ripple Tank
        `// Glide over the interference tank. Each silver drop and its reflection
// use the same trajectory as the point driving the caustic below.
float bounce(float id){
    return fract(BEAT*.5-.27*id);
}
vec2 dropAt(float id){
    float braid=.96*sin(id*2.48+.4*T);
    float sweep=4.*NWDROP*(1.-NWDROP);
    float side=cos(id*PI);
    return vec2(mix(braid,.51*side,.79*NWBUILD)+side*.46*sweep,1.94*id);
}
vec3 paint(vec2 p){
    float run=.76*GLIDE+.32*RUSH+.17*DRIVE;
    float burst=4.*NWDROP*(1.-NWDROP);
    vec3 eye=vec3(.49*sin(.48*T),.91+.43*sin(.38*T)+.084*B,run);
    vec2 q=turn(.124*cos(.32*T))*p;
    vec3 ray=normalize(vec3(q.x+.17*cos(.48*T),q.y-.52-.25*sin(.38*T),1.52));
    vec3 pool=vec3(.006,.074,.15),sea=vec3(.008,.57,.43),gold=vec3(1.39,.51,.064),ice=vec3(.59,1.,1.18);
    float sky=beam(ray.y,.22);
    vec3 fog=pool*(.34+sky)+sea*.28*sky+gold*.54*beam(length(ray.xy-vec2(.2,.055)),.154);
    vec3 col=fog+ice*stars(ray.xy+vec2(.04*T,0.),23.)*.42;
    float t=eye.y/max(.01,-ray.y);
    vec2 st=eye.xz+t*ray.xz,sl=vec2(0.);
    vec3 hess=vec3(0.);
    float crest=0.,knot=0.;
    if(t<14.){
        for(int i=-1;i<=1;i++){
            float id=floor(st.y/1.94+.5)+float(i);
            vec2 delta=st-dropAt(id);
            float r=max(.001,length(delta)),s=hash(vec2(id,17.));
            vec2 n=delta/r;
            float note=past(s,.32*r);
            float freq=15.+7.*s;
            float age=bounce(id);
            float phase=r*freq-TAU*(BEAT*.5-.27*id);
            float front=beam(r-.21-age*1.86,.095+.096*age)*sq(1.-age)*smoothstep(.0,.047,age);
            float amp=(.24+.16*B+.18*note+.11*STRIKE)*sq(sat(1.-r*.348));
            float pulse=beam(r-1.97*AGE,.18)*exp(-1.3*AGE);
            float slope=amp*(sin(phase)+.28*sin(phase*2.3+SHIMMER))+.23*pulse+.24*front;
            sl+=n*slope;
            float curv=amp*freq*(cos(phase)+.644*cos(phase*2.3+SHIMMER));
            float tang=slope/max(.06,r);
            hess+=(curv-tang)*vec3(n.x*n.x,n.y*n.y,n.x*n.y)+vec3(tang,tang,0.);
            crest+=pulse*.31+front*(.39+.28*note)+beam(r-.29,.033)*(.13+.27*note);
            knot+=beam(r,.31);
        }
        float det=(1.+.194*hess.x)*(1.+.194*hess.y)-.03764*sq(hess.z);
        vec2 bed=st+.34*sl+ray.xz*.31;
        vec2 tiles=abs(fract(bed*1.64)-.5);
        float grout=beam(max(tiles.x,tiles.y)-.49,.014+.002*t);
        float depth=noise2(2.3*bed)+.17*noise2(bed*19.);
        vec3 n=normalize(vec3(sl.x,1.,sl.y)),ref=reflect(ray,n);
        float lamp=ref.y+.34*ref.x-.21*cos(4.*ref.z+.53*T);
        vec3 lit=mix(pool,sea,depth*.53)*(.34+.69*depth+.38*grout);
        lit+=sea*beam(det,.146)*(.67+depth);
        lit+=vec3(.021,.25,.84)*beam(lamp-.34,.21)*.47;
        lit+=ice*(beam(lamp-.47,.052)+.37*beam(lamp-.62,.021))*(.44+.48*H);
        lit+=gold*beam(lamp-.91,.047)*(.71+.71*S);
        lit+=ice*crest*(.69+K);
        // A second caustic network converges in the troughs of the lens.
        float focus=det+.39*sin(14.*bed.x+5.*bed.y+SHIMMER);
        lit+=opal(.28*depth+.11*lamp)*beam(focus-.52,.087)*(.19+.51*crest+.23*M)*smoothstep(.13,.69,-ray.y);
        lit*=1.-.48*knot;
        col=mix(lit,fog,smoothstep(3.5,13.,t));
    }
    for(int i=5;i>=0;i--){
        float id=floor(run/1.94)+1.+float(i),s=hash(vec2(id,17.));
        float age=bounce(id);
        float lift=4.*age*(1.-age);
        float recoil=exp(-5.9*AGE)*sin(9.3*AGE);
        vec2 loc=dropAt(id);
        float r=.149+.112*past(s,.13)+.036*B;
        float envelope=.5+.5*cos(.53*GLIDE-1.37*id);
        float levitate=.083+.69*NWBUILD+.59*burst*envelope;
        float hop=r*.79+(.34+.21*M-.18*NWBREAK)*lift+.26*recoil+.43*levitate;
        vec3 rel=vec3(loc.x,hop,loc.y)-eye;
        float center=dot(ray,rel);
        vec3 v=(ray*center-rel)/r;
        float d=length(v);
        float vis=smoothstep(.19,.67,rel.z)*(1.-smoothstep(6.,10.,rel.z));
        // Crown expands on contact. The camera sees the rear lip through
        // the falling beads until the next drop lands in front of it.
        float life=sat(age*2.1);
        float crownR=r*.84+.461*life;
        float rise=4.*life*(1.-life);
        vec2 cover=eye.xz+ray.xz*t-loc;
        float angle=atan(cover.y,cover.x+1e-6);
        float teeth=.51+.48*sin(9.*angle+id);
        float crestHeight=(.055+.14*teeth+.093*M)*rise;
        float crownT=(eye.y-crestHeight)/max(.051,-ray.y);
        vec2 lip=eye.xz+crownT*ray.xz-loc;
        float border=length(lip)-crownR;
        col+=ice*beam(border,.019+.003*crownT)*rise*vis*step(.0,-ray.y)*(.53+.43*H);
        if(age<.62&&d<8.1){
            float a=sat(age/.62),flight=4.*a*(1.-a);
            vec2 base=(ray*center-rel).xy+vec2(0.,hop-(.29+.17*H+.051*S)*flight);
            float spin=atan(base.y/.61,base.x+1e-6);
            float key=floor(spin*9./TAU+.5);
            float phi=key*TAU/9.;
            vec2 dir=vec2(cos(phi),sin(phi));
            float travel=(r+.37*a)*(.84+.22*cos(3.*phi+id));
            vec2 pos=base-travel*dir*vec2(1.,.61);
            float drop=length(pos)-(.019+.019*H)*flight;
            col+=(ice*beam(drop,.013)+gold*beam(drop,.035)*.38)*vis*flight*(1.-smoothstep(6.6,8.1,d));
        }
        // Suspended drops peel off a rotating crown. Their circular path
        // tilts through the waterline, then breaks apart on the downbeat.
        float orbit=(.32+.18*NWBUILD+.42*burst)*(.78+.22*lift);
        vec2 base=(ray*rel.z/max(.06,ray.z)-rel).xy;
        if(vis>.001 && dot(base,base)<sq(orbit+.41)){
            float lean=.41*sin(id+.72*GLIDE);
            vec2 track=turn(lean)*base;
            float aspect=.34+.19*cos(1.83*id+.38*GLIDE);
            track.y/=aspect;
            float phi=atan(track.y,track.x+1e-6);
            float spin=1.41*GLIDE+.52*id+1.2*burst*cos(id*PI);
            float stepA=TAU/7.;
            float theta=floor((phi-spin)/stepA+.5)*stepA+spin;
            float beadPhase=.5+.5*cos(theta*3.-GLIDE);
            float launch=.19*burst*beadPhase;
            vec2 toBead=track-(orbit+launch)*vec2(cos(theta),sin(theta));
            toBead.y*=aspect;
            float size=(.026+.028*NWTONE+.016*beadPhase)*(.59+.62*lift);
            float rad=length(toBead);
            float mask=vis*sat(levitate*1.5);
            vec3 oil=opal(.17*id+.19*sin(theta));
            col+=mask*oil*beam(length(track)-orbit,.016)*(.29+.21*H)*(1.-.82*burst);
            if(rad<size*2.2){
                vec2 l=toBead/size;
                vec3 pearl=oil*(.14+.41*sat(.56+l.y))+.58*ice*beam(length(l)-.86,.146);
                pearl+=vec3(1.4)*beam(length(l-vec2(-.31,.38)),.26);
                col=mix(col,pearl,mask*(1.-smoothstep(.86,1.16,length(l))));
            }
        }
        if(d<1.38&&center<t+r){
            float dry=1.-smoothstep(t-.016,t+r,center);
            vec3 n=v-ray*sqrt(max(0.,1.-d*d));
            vec3 ref=reflect(ray,n);
            float rim=1.-sat(dot(n,-ray));
            float strip=ref.y-.29*ref.x;
            vec3 glass=mix(pool,sea,.34+.32*ref.y)+ice*sq(rim);
            // The curved surface compresses the pattern on the tank floor.
            vec2 image=(loc+ref.xz*.47+vec2(.16*ref.y,0.))*3.7;
            vec2 cell=abs(fract(image)-.5);
            float grille=beam(max(cell.x,cell.y)-.47,.03);
            glass+=sea*grille*.29*sat(-ref.y+.16);
            glass+=ice*beam(d-.76-.046*cos(5.*ref.z+T),.016)*.18*lift;
            glass+=ice*(beam(strip-.31,.12)+.43*beam(strip-.57,.047))*(1.+.48*H);
            glass+=gold*(beam(strip+.7,.17)+beam(d-.92,.036)*sat(-2.*n.y));
            glass+=ice*beam(length(n.xy-vec2(-.28,.45)),.119)*1.61;
            float fringe=sin(16.*strip+5.*ref.z);
            glass+=opal(.4*fringe+.38*s)*beam(d-.68-.13*fringe,.043)*(.41+.72*lift);
            col=mix(col,glass,dry*vis*(1.-smoothstep(.95,1.02,d)));
            col+=ice*beam(d-1.,.071)*.16*vis*dry;
        }
        rel.y-=2.*hop;
        float reflected=length(ray*dot(ray,rel)-rel+vec3(.26*sl.x,.17*sl.y,0.));
        col+=sea*beam(reflected-r,.061)*.61*vis*step(0.,-ray.y);
    }
    return col;
}
`,
        // 38. Circuit Run
        `// Intersect all four pairs of octagonal walls from an off-axis camera.
// The copper ribs and their hinged teeth sit in front of the circuit boards.
vec3 paint(vec2 p){
    float run=2.76*RUSH;
    float release=4.*NWDROP*(1.-NWDROP);
    float bank=.315*DRIVE+.44*sin(.56*T)+.17*sin(.21*T+1.63);
    bank+=.19*NWBUILD*sin(.67*GLIDE)+.21*release;
    vec2 eye=.357*vec2(sin(.61*T),cos(.48*T));
    vec2 ray=turn(bank)*p/(1.19+.093*B)-eye*.34;
    vec2 normal=vec2(1.,0.),axis=normal;
    float depth=50.,face=0.;
    for(int i=0;i<4;i++){
        float side=sign(dot(ray,axis)+1e-7);
        float z=(1.43-side*dot(eye,axis))/max(.00001,abs(dot(ray,axis)));
        if(z<depth){
            depth=z;normal=axis*side;face=float(i)+(side<0.?4.:0.);
        }
        axis=.70710678*vec2(axis.x-axis.y,axis.x+axis.y);
    }
    vec3 jade=vec3(.014,.92,.67),gold=vec3(1.34,.349,.027),pearl=vec3(.61,.99,1.);
    vec3 hue=mix(jade,gold,mod(face,2.));
    vec2 tangent=vec2(-normal.y,normal.x);
    float x=dot(eye+ray*depth,tangent)/1.18466;
    float z=depth+run;
    float aa=min(.05,pixel()*depth*.44);
    float side=.5-abs(x),seed=hash(vec2(face,floor(z*.59)));
    float note=past(seed,depth*.057);
    float bend=clamp(abs(fract(z*.59)-.5)-.23,-.07,.07);
    float u=abs(x)+bend*.68;
    float copper=beam(fract(u*13.)-.5,.083+aa*2.2);
    float wavefront=beam(fract(z*.59+.63*SHIMMER+.077*floor(u*13.))-.5,.039+.034*K);
    vec3 col=vec3(.008,.017,.028)+hue*(.02+.013*cos(145.*x));
    col+=hue*copper*(.23+.32*note+wavefront*(.92+H));
    col+=pearl*copper*wavefront*(.43+.67*S);
    col+=hue*(beam(side-.029,.009+aa*.35)+.42*beam(side-.062,.004))*(.71+note);
    col+=gold*beam(fract(z*7.)-.5,.24)*beam(side-.093,.012);
    // Light packets travel from opposing rails to the pins.
    float path=abs(x)-.06*abs(fract(z*1.77)-.5);
    float pad=etch(15.*path,.085+min(.1,aa*2.));
    float signal=etch(.59*z+1.6*path+.34*SHIMMER,.117);
    col+=opal(.73*path+.057*z)*pad*(.19+signal*(.74+1.37*note))*(1.-smoothstep(4.,9.,depth));
    // The microprocessors rise above the tracks on a second octagon.
    float stand=.071+.048*M+.046*STRIKE;
    float nearZ=max(.0,depth-stand/max(.002,dot(ray,normal)));
    float nearX=dot(eye+ray*nearZ,tangent)/1.18466;
    vec2 chip=vec2(nearX,fract((nearZ+run)*.59)-.5);
    float sdf=box(chip,vec2(.206,.225))-.037;
    float pin=beam(fract(chip.y*24.)-.5,.19)*edge(abs(nearX)-.275,.071)*step(abs(chip.y),.22);
    float contact=box(vec2(x,fract(z*.59)-.5),vec2(.197,.236))-.049;
    col*=.23+.77*smoothstep(.0,.093,min(sdf,contact));
    float sidewall=smoothstep(-.01,.017,sdf)*(1.-smoothstep(-.02,.05,contact));
    col+=hue*sidewall*(.061+.13*beam(fract(x*26.)-.5,.21));
    col+=gold*pin*(.77+.53*S);
    vec3 packageColor=vec3(.017,.033,.051)+hue*.055;
    packageColor+=pearl*beam(sdf+.012,.007+.42*aa)*sat(.4-2.*x+chip.y);
    packageColor+=hue*(beam(sdf+.064,.007+aa)+beam(sdf+.089,.004))*(.69+note);
    packageColor+=hue*step(.59,fract(nearX*31.))*step(sdf,-.118)*.34;
    packageColor+=gold*beam(length(chip),.067+.048*K)*(.73+.76*STRIKE);
    packageColor+=opal(.31+.13*note)*inlay(chip*37.,SHIMMER*.33)*smoothstep(.02,.13,-sdf)*(.31+H);
    col=mix(col,packageColor,1.-smoothstep(-aa,.004,sdf));
    float r=length(ray);
    vec3 core=jade*beam(r,.159)*.49+vec3(1.,.78,.36)*beam(r,.057+.032*K);
    col=mix(col,core,smoothstep(4.7,19.,depth));
    for(int i=5;i>=0;i--){
        float id=floor(run*.47)+1.+float(i),d=id/.47-run;
        vec2 q=eye+ray*d;
        float a=atan(q.y,q.x+1e-6);
        float sector=floor(4.*a/PI+.5);
        vec2 v=turn(-sector*PI*.25)*q;
        float pulse=past(.48+.47*cos(sector*PI*.25),d*.069);
        float t=abs(v.y)/max(.1,v.x);
        float shock=beam(d-16.*AGE,.92)*exp(-1.51*AGE);
        float hinge=.5+.5*sin(.34*BEAT*PI-id*1.33+sector*PI*.5);
        float lip=1.23-.142*pulse-.086*B-.21*shock+.09*NWBREAK;
        float tooth=.088+.181*hinge+.116*M+.093*STRIKE;
        tooth+=.13*NWBUILD*sq(sin(.61*GLIDE+sector*PI*.5));
        float edgeD=v.x-lip+tooth*(1.-smoothstep(.106,.237,t));
        float vis=smoothstep(.0,.27,d)*(1.-smoothstep(8.,12.7,d))*step(d,depth);
        if(vis<=.0)continue;
        float aaR=.005+.44*pixel()*d;
        vec3 trim=mix(gold,jade,mod(sector+id,2.));
        // An iris lives inside every other chassis. Its leaves stack behind
        // the jaw. The unlocking wave races away from the camera.
        if(mod(id,2.)<1.&&dot(q,q)<2.02){
            float releaseZ=beam(d-13.*(1.-NWDROP),2.06)*release;
            float close=sat(.23+.74*NWBUILD-.45*NWBREAK+.19*sin(1.42*GLIDE-id)-.84*releaseZ-.36*release);
            float angle=a+.36*id+.31*GLIDE+1.17*close;
            float radius=length(q);
            float pitch=angle*6./TAU+.67*radius;
            float plaquette=fract(pitch);
            float bevel=min(plaquette,1.-plaquette);
            float bladeR=.978-.57*close+.083*plaquette-.074*sin(6.*angle+1.57);
            bladeR=mix(1.17,bladeR,smoothstep(.18,1.59,d));
            float cut=radius-bladeR;
            vec3 panel=mix(vec3(.009,.032,.051),trim*.36,sq(plaquette));
            float etching=beam(fract(8.*radius+.13*plaquette)-.5,.067);
            panel+=trim*(.081*etching+.36*beam(bevel,.013));
            panel+=pearl*beam(cut-.048,.012+.17*aaR)*(.41+.37*plaquette);
            panel+=opal(.323*id+.28*plaquette)*beam(plaquette-.72,.04)*beam(cut-.147,.14)*(.68+NWTONE);
            float motor=beam(length(vec2(plaquette-.38,cut-.116)),.037);
            panel+=motor*pearl*(.59+H+.73*releaseZ);
            col=mix(col,panel,vis*smoothstep(-aaR,aaR,cut));
            col+=vis*trim*beam(cut,.022+.24*aaR)*(.79+.63*releaseZ);
        }
        // Resolve the underside of the jaw as a separate, recessed rim.
        vec2 farV=turn(-sector*PI*.25)*(q+ray*.172);
        float farT=abs(farV.y)/max(.1,farV.x);
        float farEdge=farV.x-lip+tooth*(1.-smoothstep(.106,.237,farT));
        float under=vis*smoothstep(-aaR,aaR,farEdge);
        vec3 into=vec3(.009,.018,.026)+trim*(.081+.066*cos(83.*edgeD));
        into+=trim*beam(farEdge,.012+.26*aaR)*(.66+.33*S);
        col=mix(col,into,under);
        vec3 metal=vec3(.017,.029,.041)+trim*.062;
        vec2 rotor=vec2(edgeD-.115,v.y);
        float socket=length(rotor);
        metal+=pearl*beam(socket-.065,.009+.26*aaR)*.62;
        metal+=trim*beam(socket,.043+.019*shock)*(.79+.64*S);
        float bevel=.49+.46*cos(5.*a+id);
        metal+=mix(trim,pearl,.49)*beam(edgeD-.046,.014+.24*aaR)*bevel;
        metal+=trim*.14*beam(sin(edgeD*104.),.26)*smoothstep(.08,.27,edgeD);
        metal+=trim*beam(edgeD-.087,.021)*beam(fract(t*24.)-.5,.26)*(.7+.84*STRIKE);
        metal+=pearl*beam(edgeD-.028,.008+aaR*.21)*(.41+.33*sin(3.*a+T));
        col=mix(col,metal,vis*smoothstep(-aaR,aaR,edgeD));
        col+=vis*trim*(beam(edgeD,.015+aaR*.28)+.16*beam(edgeD,.09))*(.82+pulse+.63*S);
        // A kick releases a travelling ring of data through each aperture.
        float slot=beam(sin(a*14.-SHIMMER*3.2),.23+.073*S);
        float packet=beam(length(q)-(.61+.064*sin(4.*a+id+T)),.014+.37*aaR);
        col+=vis*packet*shock*(trim+pearl*slot*(1.+H))*(1.-smoothstep(-.064,.0,edgeD));
    }
    return col;
}
`,
        // 39. Incense
        `// Steer between hanging incense bowls. Every plume winds around its own
// rising vortex, occluding the plumes and sparks further down the passage.
vec3 paint(vec2 p){
    vec3 rose=vec3(1.18,.077,.281),mint=vec3(.011,.74,.81),gold=vec3(1.52,.43,.059);
    float rise=.48*T+.32*DRIVE;
    float run=.51*GLIDE+.176*RUSH+.073*DRIVE;
    float unfurl=4.*NWDROP*(1.-NWDROP);
    float kick=sin(9.4*AGE)*exp(-4.6*AGE);
    vec2 eye=vec2(.43*sin(.67*T),.23*cos(.58*T)+.073*kick);
    vec2 ray=turn(.227*sin(.39*T))*p/1.52-eye*.26;
    vec3 col=vec3(.017,.004,.023)+rose*.058*beam(length(ray),.62);
    col+=gold*beam(length(ray),.084)*(.39+.33*K);
    for(int i=6;i>=0;i--){
        float id=floor(run*.61)+1.+float(i),z=id/.61-run;
        float seed=hash(vec2(id,23.));
        float side=mod(id,2.)*2.-1.;
        float vis=smoothstep(.07,.69,z)*(1.-smoothstep(5.4,11.4,z));
        float swing=.26*sin(1.13*T+id)+.12*M*cos(2.2*T+id);
        vec2 bowlAt=vec2(side*(.46+.64*seed)+swing,-1.07-.28*cos(id*3.41)+.23*swing*swing);
        // Choirs of paired censers exchange sides, one pair after the next.
        float exchange=.5+.5*sin(.72*GLIDE-.81*floor(.5*id));
        float braid=sat(.16+.67*NWBUILD+.21*exchange-.37*NWBREAK);
        float scatter=unfurl*beam(z-8.*(1.-NWDROP),2.76);
        bowlAt.x+=side*(.27*scatter-.16*braid);
        bowlAt.y+=.34*braid*sin(1.51*id+.84*GLIDE)+.29*scatter;
        vec2 q=eye+ray*z-bowlAt;
        float h=q.y, height=clamp(h,0.,2.9);
        vec3 tint=mix(rose,mint,.5+.44*side);
        float ember=length(q);
        float hot=beam(ember,.173)*.53+beam(ember,.042+.021*K)*2.;
        // The censer hangs from two linked chains. Its polished lip,
        // pierced brass body and finial all swing around the suspension point.
        vec2 vessel=turn(-swing*.32)*q;
        vec2 dishUV=vec2(vessel.x,(vessel.y+.052)*1.49);
        float dish=length(dishUV)-.346;
        float bowl=max(dish,vessel.y+.047);
        float aa=.006+.35*z*pixel();
        float hAngle=atan(dishUV.y,dishUV.x+1e-6);
        float ridge=beam(sin(15.*hAngle),.28);
        float highlight=beam(vessel.x-.09-.083*sin(2.*T+id),.042);
        float hole=beam(dish+.071,.027)*ridge;
        float groove=beam(dish+.039,.011+.21*aa)+beam(vessel.y+.147,.012);
        vec3 metal=vec3(.033,.007,.017)+gold*(.051+.126*ridge+.28*highlight+.27*groove);
        metal+=gold*hole*(.67+.84*H);
        col=mix(col,metal,vis*(1.-smoothstep(-aa,aa,bowl)));
        float lip=length(vec2(vessel.x,4.73*(vessel.y+.046)))-.331;
        float finial=length(vec2(vessel.x,1.46*(vessel.y+.322)))-.053;
        col+=gold*vis*(hot+beam(bowl,.009+.18*aa)*.37+beam(lip,.016+.26*aa)*.61+beam(finial,.017)*.46);
        float chain=abs(vessel.x)-max(.003,.336-.086*(h+.055));
        float links=beam(chain,.006+.18*aa)*(.32+.27*cos(99.*h));
        col+=gold*vis*links*smoothstep(-.13,-.038,h)*(1.-smoothstep(1.9,3.17,h))*.46;
        // Distant rings expand with the pressure wave travelling up the plume.
        float plume=beam(h-4.23*AGE,.32)*exp(-1.61*AGE);
        float veil=smoothstep(.0,.16,h)*(1.-smoothstep(2.65,4.3,h));
        if(veil>0.){
            float drift=rise+seed*13.;
            float root=sqrt(height);
            vec2 origin=q;
            q.x-=height*(.23*sin(1.54*h-drift)+.14*cos(3.47*h-.63*drift)-.19*side);
            float bridge=smoothstep(.06,1.63,height);
            float coil=height*3.86-1.13*rise+.91*floor(.5*id);
            float bend=side*(1.18+.29*sin(coil))+.31*ray.x*cos(coil);
            q.x+=bridge*(braid*bend-side*scatter*.94);
            vec2 st=vec2(q.x,h-.69*rise);
            float flow=noise2(3.1*st+id)-.5;
            vec2 swirl=q-vec2(.24*sin(drift),1.48+.62*sin(.8*drift));
            float angle=(3.44+1.36*B+.42*K+.67*plume)*exp(-2.76*dot(swirl,swirl))*side;
            q+=smoothstep(.0,.53,h)*(turn(angle)*swirl-swirl);
            q.x+=root*flow*(.41+.31*M);
            float note=past(seed,sat(.26*h));
            float spin=4.46*q.y-1.46*drift+flow;
            float radius=(.204+.19*note+.084*STRIKE+.124*plume+.19*unfurl-.069*NWBREAK)*root;
            float body=0.;
            vec3 smoke=vec3(0.);
            for(int k=0;k<3;k++){
                float f=float(k),phase=spin+1.78*f;
                float depth=radius*cos(phase);
                float line=q.x+radius*sin(phase)+depth*ray.x;
                line+=.052*root*sin(8.1*h+4.1*flow+.81*depth-1.7*SHIMMER);
                float layer=.58+.38*cos(phase);
                float w=.028+.083*root;
                float grain=sin(91.*line+13.*flow+1.6*f);
                float density=beam(line,w)*(.29+.27*note+.12*grain+.13*plume);
                float silk=beam(line,.014+.007*root)*(.53+.43*grain+.19*H);
                vec3 dye=mix(tint,vec3(.83,.59,1.),.33*layer);
                smoke+=dye*layer*(density+silk);
                smoke+=gold*beam(line+.027,.009)*sq(layer)*(.26+.42*S);
                // The hot centre branches into two fine, curling vapour trails.
                float split=.93*w*(1.2+.64*sin(phase+flow*3.+h*7.));
                float thread=beam(abs(line)-split,.009+.009*root);
                smoke+=opal(f*.17+.081*h+.14*flow)*thread*layer*(.19+.73*note+.18*plume);
                body+=density;
            }
            float spark=beam(sin(6.*h-3.1*SHIMMER),.14);
            smoke+=gold*beam(q.x+1.26*radius*cos(spin),.019)*(.13+spark*(.67+H));
            float ringAge=fract(.33*rise+.57*seed);
            float ringHeight=.091+3.32*ringAge;
            float ringRadius=.15+.67*sqrt(ringAge)+.071*M+.082*plume;
            vec2 ring=origin;
            ring.x-=ringHeight*(.23*sin(1.54*ringHeight-drift)+.14*cos(3.47*ringHeight-.63*drift)-.19*side);
            float ringCoil=ringHeight*3.86-1.13*rise+.91*floor(.5*id);
            float ringBend=side*(1.18+.29*sin(ringCoil))+.31*ray.x*cos(ringCoil);
            ring.x+=smoothstep(.06,1.63,ringHeight)*(braid*ringBend-side*scatter*.94);
            ring.y-=ringHeight;
            ring=turn(.35*sin(2.*ringHeight+drift))*ring;
            ring.y/=.34+.18*sin(drift+id);
            float az=atan(ring.y,ring.x+1e-6);
            float dist=length(ring)-ringRadius-.031*sin(6.*az+.81*T);
            float front=.51+.43*sin(az);
            // Trapped smoke rolls over the lip in lobes before dispersing.
            float fan=sin(5.*az-.63*SHIMMER+id);
            dist+=ringRadius*fan*(.16*braid+.29*unfurl);
            float hem=beam(dist-.106-.049*cos(3.*az+T),.018);
            smoke+=opal(.21*id+.19*fan)*hem*sat(1.4*ringAge)*sin(PI*ringAge)*(.51*braid+unfurl)*(.32+.74*NWTONE);
            float life=sin(PI*ringAge);
            float roll=beam(dist,.059)+.39*beam(dist+.068,.022);
            smoke+=mix(tint,gold,.27*front)*life*roll*(.29+front+.57*plume);
            smoke+=gold*life*beam(dist,.021)*beam(sin(4.*az-1.86*SHIMMER),.14)*(.33+.82*S);
            col=col*(1.-vis*veil*sat(body+.16*roll*life)*.72)+vis*veil*smoke*(.62+.47*note);
        }
        col+=gold*stars((eye+ray*z)*.72-vec2(.036,.31)*SHIMMER+id,6.)*vis*(.24+.58*S);
    }
    return col;
}
`,
        // 40. Cinder Wings
        `// Bank through a migrating swarm. Intersect each of the two hinged wing
// planes separately so its tip moves in depth as it closes on the downstroke.
vec3 paint(vec2 p){
    vec3 fire=vec3(1.42,.139,.019),gold=vec3(1.42,.58,.107),blue=vec3(.019,.43,1.33);
    float leap=exp(-5.02*AGE)*sin(9.8*AGE);
    float fly=.39*GLIDE+.24*RUSH+.095*DRIVE;
    float release=4.*NWDROP*(1.-NWDROP);
    vec2 ray=turn(.18*sin(.37*T))*p/1.64;
    vec2 eye=.31*vec2(sin(.57*T),cos(.41*T));
    float dust=fbm(ray*3.1+vec2(.21,-.19)*T);
    vec3 mist=mix(fire,blue,smoothstep(-.52,.68,ray.y));
    vec3 col=vec3(.012,.005,.022)+mist*(.044+.29*dust*dust)*beam(length(ray),1.);
    col+=gold*beam(length(ray-vec2(.06,.04)),.24)*.18;
    for(int i=6;i>=0;i--){
        float id=floor(.4*fly)+1.+float(i),z=id*2.5-fly;
        float seed=hash(vec2(id,47.)),side=2.*mod(id,2.)-1.;
        float attack=beam(z-16.*AGE,.97)*exp(-1.46*AGE);
        float turnZ=.72*sin(.58*T+id*2.86)+.17*side*attack;
        float beat=PI*BEAT+.53*sin(.9*T+id)+id*1.15;
        vec2 at=vec2(side*(.49+.49*seed)+.38*sin(T*.71+id),.52*sin(.87*T+id*2.21));
        at+=vec2(.16*side*leap,.14*sin(beat-.61)+.19*attack);
        // The flock wheels into a corkscrew. When the song opens out, each
        // pair peels off on a tangent, revealing the next pair behind it.
        float orbit=.62*GLIDE+id*2.4+.17*sin(.44*T+id);
        float pass=beam(z-14.*(1.-NWDROP),3.6)*release;
        float formation=sat(.18+.89*NWBUILD-.31*NWBREAK-.48*pass);
        vec2 radial=vec2(cos(orbit),sin(orbit));
        vec2 tangent=vec2(-radial.y,radial.x);
        at=mix(at,radial*(.39+.147*z),formation);
        at+=tangent*side*(1.22*pass+.33*release);
        turnZ+=formation*.79*sin(orbit)+side*.74*pass;
        float vis=smoothstep(.33,1.84,z)*(1.-smoothstep(9.,17.5,z));
        float scale=1.02+.39*seed+.14*B+.067*NWBREAK-.126*formation;
        vec2 q=(eye+ray*z-at)/scale;
        vec2 air=q-vec2(.073,.214)*SHIMMER;
        col+=gold*stars(air+id,4.7)*vis*(.57+H+.64*S);
        float dist=length(q);
        col+=mix(fire,blue,seed)*beam(dist,.81)*vis*.18;
        if(dist>2.64+length(ray)*1.46)continue;
        // Transform a ray into the thorax frame, then intersect a curled
        // wing. A delayed change of curvature carries the flap to its tip.
        mat2 roll=turn(turnZ);
        vec3 local=vec3(roll*q,0.),dir3=vec3(roll*ray,1.);
        mat2 yaw=turn(.28*sin(.79*T+id*1.39));
        mat2 pitch=turn(.23*cos(.61*T+id)+.074*sin(beat));
        local.xz=yaw*local.xz;dir3.xz=yaw*dir3.xz;
        local.yz=pitch*local.yz;dir3.yz=pitch*dir3.yz;
        float denom=max(.26,dir3.z);
        vec2 dir=dir3.xy/denom;
        q=local.xy-local.z*dir;
        float signX=sign(q.x+1e-6);
        float flap=.44+(.42-.23*NWBREAK)*sin(beat)+.143*sin(2.*beat)+.126*attack;
        flap+=.19*formation-.29*pass;
        flap+=.084*signX*cos(.63*T+id)+.084*K;
        float co=cos(flap),si=sin(flap),slope=co+signX*dir.x*si;
        float span=abs(q.x)/max(.099,slope);
        float bend=.18*cos(beat-.21)+.089*attack;
        span=abs(q.x)/max(.099,slope-signX*dir.x*bend*min(1.33,span));
        float drop=span*(si-bend*span);
        float depth=z-(drop+local.z)*scale/denom;
        vis*=smoothstep(.0,.39,depth)*smoothstep(.04,.28,dir3.z);
        vec2 uv=vec2(span,q.y-dir.y*drop);
        uv.y+=.093*span*span*cos(beat)+.061*span*sin(3.*uv.y+T);
        float a=atan(uv.y,uv.x+.00001),r=length(uv);
        float fore=1.02*exp(-sq((a-.62)*1.94));
        float hind=.76*exp(-sq((a+.72)*1.83));
        float tail=(.29+.16*M+.093*STRIKE+.22*release)*beam(a+1.02+.047*sin(beat-.74),.062);
        float radius=.13+fore+hind+tail+.019*cos(29.*a)+.026*M*sin(7.*a+T);
        float d=r-radius,u=r/radius;
        float aa=.004+.43*pixel()*z/scale;
        float release=beam(u-1.72*AGE,.086)*exp(-1.28*AGE);
        float note=past(.48+.3*a,sat(.72*u));
        vec3 tint=mix(fire,blue,smoothstep(-.29,.21,a));
        col+=tint*beam(d,.073)*vis*(.34+.31*S);
        // Sparks leave the scallops in the slipstream of a downstroke.
        float sparkPhase=fract(1.13*SHIMMER+.39*id+.14*floor(a*24.));
        float spark=length(vec2(fract(a*24.)-.5,(d-.021-.37*sparkPhase)*8.));
        col+=gold*beam(spark,.079+.043*H)*vis*(1.-sparkPhase)*(.44+.83*S);
        // Streamers of ash trail from the two swallowtails. A delayed
        // crosswind fans each one into three ribbons as the wings unfurl.
        float plume=-uv.y-.69;
        if(plume>.0&&plume<1.39){
            float extent=.48+.39*formation+.42*release;
            float t=plume/extent;
            float sway=.19*t*sin(5.*plume-1.64*GLIDE+id)+.093*t*sin(beat-2.8*t);
            float lx=uv.x-.427-.18*plume-sway;
            float width=(.049+.17*NWTONE)*t*(.39+release);
            float feather=beam(lx,.011+.013*t)+.59*beam(abs(lx)-width,.009);
            float flame=smoothstep(.0,.21,t)*(1.-smoothstep(.31,1.,t));
            col+=vis*flame*(opal(.09*id+.29*t)*feather*(.44+.73*H)+gold*beam(lx,.066)*.34);
        }
        if(d<aa){
            float vein=abs(sin(11.*a-1.3*u+.43*sin(8.*a+2.1*u)+.12*M));
            float branch=abs(sin(23.*a-1.97*u+.77*sin(a*8.+2.1*u)));
            float membrane=sin(17.*u-1.73*T+3.7*cos(a*6.));
            float glint=sin(136.*u+7.*branch+4.*membrane);
            float sheen=.5+.5*sin(5.*u+5.*si+2.1*a+1.18*vein);
            float cell=smoothstep(.05,.27,vein)*(.65+.35*smoothstep(.02,.28,branch));
            vec3 dye=mix(mix(fire,gold,.68*sheen),mix(blue,vec3(.029,1.,.74),sheen),smoothstep(-.28,.21,a));
            float flash=release+.31*attack;
            float shine=.31+.19*membrane+.097*glint+.51*flash+.51*note;
            vec3 wing=dye*shine*(.14+.86*cell)*smoothstep(.07,.39,u)*(.49+.68*co);
            float arch=sin(PI*u);
            vec3 normal=normalize(vec3(-signX*(si-2.*bend*span),.17*cos(8.*a+3.*u)+.11*glint,co+.19*arch));
            vec3 reflected=reflect(normalize(dir3),normal);
            float glimmer=beam(reflected.y+.43*reflected.x+.21*reflected.z,.083);
            wing+=mix(tint,vec3(.83,.96,1.),.62)*glimmer*cell*arch*(.31+.46*H);
            wing+=gold*beam(vein-.051,.043)*(.16+.19*note)*arch;
            wing+=vec3(.62,.89,1.)*beam(vein-.14,.086)*(.31+.53*H)*beam(u-.62,.31);
            wing+=gold*beam(u-.87-.018*branch,.018)*(.47+.63*STRIKE);
            vec2 mark=uv-(uv.y<0.?vec2(.371,-.421):vec2(.58,.455));
            float ring=length(mark*vec2(1.,1.14)),size=.112+.017*B+.013*STRIKE;
            wing*=.04+.96*smoothstep(size,size+.041,ring);
            wing+=gold*(beam(ring-size,.011)+.53*beam(ring-size-.033,.009));
            wing+=blue*beam(ring-size*(.54+.13*M),.017)*(.77+H);
            wing+=tint*beam(ring-size*(.81+.07*H),.008)*sq(.5+.5*sin(17.*atan(mark.y,mark.x+1e-6)+SHIMMER));
            wing+=vec3(1.,.91,.64)*beam(length(mark+vec2(.023,-.024)),.017);
            // Opalescent scales, with a travelling flare on the outer wing.
            float barb=etch(16.*u+2.3*abs(vein)+.21*branch,.089);
            float rayLight=etch(u-.25*SHIMMER+.09*vein,.13);
            wing+=opal(.54*u+.11*branch+.27*signX)*cell*arch*barb*smoothstep(size+.03,size+.13,ring)*(.21+.41*note+rayLight);
            wing+=opal(.72+.19*vein)*beam(u-.806,.04)*etch(1.6*vein,.121)*(.44+H);
            wing+=gold*beam(length(vec2(vein*.11,u-.937)),.023)*(1.+S);
            col=mix(col,wing,vis*(1.-smoothstep(-aa,aa,d)));
        }
        col+=gold*beam(d,.006+.43*aa)*vis*(.76+.61*S);
        float body=length(q*vec2(24.,3.54));
        float armor=sqrt(max(.0,1.-body*body));
        float chitin=.39+.47*sq(cos(q.y*61.));
        vec3 thorax=vec3(.013,.008,.021)+gold*chitin*(.071+.47*armor);
        thorax+=vec3(.91,.89,.74)*beam(q.x+.012,.005)*armor;
        col=mix(col,thorax,vis*(1.-smoothstep(.94,1.04,body)));
        col+=gold*vis*(.75*beam(body-1.,.16)+beam(length(q-vec2(0.,.231)),.031));
        float tip=.472+.053*cos(T*1.54)+.029*S;
        float t=(q.y-.214)/(tip-.214);
        col+=gold*vis*beam(abs(q.x)-.115*t*t-.014,.006)*edge(t-.5,.59);
        col+=gold*vis*beam(length(vec2(abs(q.x)-.129,q.y-tip)),.013)*(1.+H);
    }
    return col;
}
`,
        // 41. Monolith
        `// Sun road. The same rays trace the suspended stones above and below the waterline.
vec3 paint(vec2 p){
    vec3 coal=vec3(.018,.006,.035),sun=vec3(1.52,.67,.16),rust=vec3(.92,.092,.026);
    float beat=.67*B+.33*K, ride=1.65*GLIDE;
    float march=sin(TAU*(.25*BEAT));
    float seal=NWBUILD*(1.-.79*NWDROP);
    float release=smoothstep(.0,.84,NWDROP);
    float eye=.89+.27*sin(T*.56)+.086*beat+.22*seal-.11*NWBREAK;
    float chord=.53*M+.31*STRIKE+.16*band(.38);
    vec2 q=turn(.086*sin(.4*T)+.018*V*march)*p;
    q.y+=.18+.06*sin(.29*T);
    vec2 direct=q/1.46;
    float water=max(-q.y,0.),fizz=0.,rip=0.,lakeZ=eye/max(.0001,-direct.y);
    float wake=beam(lakeZ-1.-AGE*13.,.36+.03*lakeZ)*smoothstep(.0,.11,water);
    if(q.y<0.){
        float dist=eye/max(.022,water);
        vec2 lake=vec2(q.x*dist,dist*1.46+ride);
        fizz=noise2(lake*vec2(3.,17.)+T*.71)-.5;
        rip=noise2(lake*vec2(1.9,5.)-T*.57)-.5;
        q+=vec2(fizz*.34,rip*.137+fizz*.094+.071*wake)*min(1.,water*2.2);
    }
    vec2 rd=vec2(q.x,abs(q.y))/1.46;
    float drift=.39*sin(.64*T);
    rd.x+=.118*cos(.64*T);
    direct.x+=.118*cos(.64*T);
    vec2 sky=rd-vec2(.11*sin(.23*T),.204+.018*sin(.39*T));
    float d=length(sky)-.175-.021*beat;
    float cloud=fbm(rd*vec2(2.6,11.)+vec2(.1*T,0.));
    float haze=fbm(rd*vec2(6.,24.)+vec2(-.06*T,cloud));
    vec3 col=mix(rust,vec3(.034,.014,.094),smoothstep(.02,.79,rd.y+.19*cloud));
    col+=sun*(.49*beam(d,.091)+1.54*(1.-smoothstep(-.002,.0,d))+.36*beam(d-.019,.0016));
    col*=.52+.71*cloud+.24*haze;
    col+=sun*stars(rd+vec2(.013*T,0.),24.)*smoothstep(.16,.53,rd.y);
    float corona=beam(d-.044-.033*chord,.0024);
    col+=sun*corona*(.35+.44*H+.49*S)*(.75+.25*sin(48.*atan(sky.y,sky.x+.00001)+SHIMMER));
    // An eclipse closes over the lake during the build. The drop breaks the seal.
    vec2 moon=sky-vec2(.44-.437*seal-.063*NWBREAK,.042*sin(.33*T));
    float eclipse=length(moon)-.161;
    col=mix(col,coal+rust*.16*beam(eclipse,.051),smoothstep(.06,.39,seal)*(1.-smoothstep(-.001,.002,eclipse)));
    col+=sun*beam(eclipse,.003)*seal*beam(d,.137);
    float ridge=.031+.28*min(1.,abs(rd.x))+.21*(fbm(vec2(rd.x*6.,9.))-.45);
    col=mix(vec3(.13,.021,.056)+rust*haze*.18,col,smoothstep(ridge-.003,ridge,rd.y));
    col+=sun*.54*beam(rd.y,.027);
    vec3 ro=vec3(drift,water>0.?-eye:eye,0.);
    // Reflections leave the virtual eye below the lake.
    vec3 ray=vec3(rd,1.);
    float path=ride/2.44;
    float wet=step(.0,water-.00001);
    float side=direct.x*3.+drift>0.?1.:-1.;
    for(int i=8;i>=0;i--){
        float row=floor(path)+float(i), z=(row-path)*2.44;
        if(z<-.71)continue;
        float seed=hash(vec2(row,side)),sound=past(.06+.69*seed,.049*max(z,0.));
        float wavefront=beam(z-AGE*15.,1.24);
        float liftOff=wavefront*(.26+.51*B)+.16*beat;
        float opening=release*(.53+.47*cos(.91*row+.64*T+NWDROP*4.));
        float high=1.86+1.12*seed+.62*sound+.39*M;
        float lift=.18+.13*sin(row*.89+T*1.4)+.11*beat+.1*sound+liftOff;
        vec3 center=vec3(side*(1.79+.31*cos(row*.67+side)+.18*seed+.41*liftOff+.46*opening+.17*NWBREAK),lift+high*.5+.68*opening,z);
        vec3 extent=vec3(.397+.097*seed,high*.5,.51);
        mat2 spin=turn(.27*sin(row*1.04+.37*T)+side*.31);
        bool reflected=z>lakeZ;
        vec3 o=vec3(drift,reflected?-eye:eye,0.)-center,v=reflected?ray:vec3(direct,1.);
        mat2 lean=turn(side*((.09+.15*chord)*sin(.87*row-.64*T)+.26*seal-.34*opening));
        o.xy=lean*o.xy;v.xy=lean*v.xy;
        o.xz=spin*o.xz;v.xz=spin*v.xz;
        vec3 inv=1./(v+vec3(.000001));
        vec3 near=-o*inv-extent*abs(inv),far=-o*inv+extent*abs(inv);
        float t=max(near.x,max(near.y,near.z)),exitT=min(far.x,min(far.y,far.z));
        float mist=smoothstep(4.,19.5,z);
        // A bronze astrolabe spans every third pair of piers. Its twelve locks fly apart in sequence.
        if(mod(row,3.)<.5&&z>0.){
            vec2 dial=vec2(drift,reflected?-eye:eye)+(reflected?rd:direct)*z-vec2(.0,.92);
            float rr=length(dial);
            float a=atan(dial.y,dial.x+.00001)+.19*GLIDE+.73*row;
            float unlock=release*(.5+.5*sin(3.*a+.41*T+4.*NWDROP));
            float radius=1.49-.35*seal+.74*unlock+.14*NWBREAK;
            float gap=rr-radius;
            float slot=abs(fract(12.*a/TAU)-.5);
            float lock=max(abs(gap)-.093-.051*seal,(slot-.42+.14*release)*.69);
            float edgeW=.008+.0014*z;
            vec3 bronze=coal+rust*(.14+.18*cos(7.*a))+sun*.41*beam(gap+.06,.032);
            bronze+=sun*beam(lock,edgeW)*(.59+NWTONE);
            bronze+=opal(.18*row+.21*gap)*beam(gap,.031)*beam(slot,.13)*(.61+H+S);
            float mask=(1.-mist)*smoothstep(.18,.74,z);
            col=mix(col,bronze,(1.-smoothstep(-edgeW,edgeW,lock))*mask);
            col+=sun*mask*(.45*beam(gap+.18,.009)+.21*beam(gap-.13,.007));
        }
        float shaft=beam(ro.x+rd.x*z-center.x,.19+.21*liftOff)*beam(ro.y+rd.y*z-lift,.28+.23*liftOff);
        col+=sun*shaft*(.54+sound+STRIKE)*(1.-mist);
        if(exitT<=max(0.,t))continue;
        vec3 pos=o+v*t;
        vec3 f=extent-abs(pos);
        float seam=min(max(f.x,f.z),max(f.y,min(f.x,f.z)));
        float x=t==near.x?pos.z:pos.x,y=pos.y+extent.y;
        wet=reflected?1.:0.;
        float grain=noise2(vec2(x*47.,y*2.7)+seed*36.);
        float rim=beam(seam,.009+.0018*t);
        vec2 emblem=turn(side*(.49*SHIMMER+row))*(vec2(x,y-high*.65)*vec2(1.,.75));
        float inlay=length(emblem);
        float rotor=atan(emblem.y,emblem.x+.00001);
        float key=beam(inlay-.231-.027*H,.013)*smoothstep(-.31,.43,cos(12.*rotor));
        float drum=beam(fract(y/high*4.-.5)-.5,.022+.044*liftOff);
        float glyph=beam(inlay-.192,.009)+beam(inlay-.121,.006)+beam(x,.009)*smoothstep(.11,.17,inlay);
        float stroke=beam(abs(x)-.243,.009)*smoothstep(.55,.84,fract(y*6.+seed));
        float spark=beam(fract(y/high-.39*SHIMMER+.27*row)-.5,.043);
        vec3 slab=coal+rust*(.026+.12*grain)*(t==near.x?1.:.21);
        slab+=sun*(.61*rim+glyph*(.31+.41*sound)+stroke*(.18+.5*H+.72*S));
        slab*=1.-.84*drum;
        slab+=sun*(key*(.59+H+S)+.59*beam(inlay-.081-.07*liftOff,.009)+drum*(.07+.8*liftOff));
        slab+=rust*(.23+.46*M+.64*STRIKE)*spark*(.28+.85*grain);
        slab+=sun*(beam(y-.05,.027)+.53*beam(y-high+.094,.012))*(.46+H+S);
        // An orrery cut into each pillar, with moving luminous hands.
        float hand=rotor+row+.67*SHIMMER;
        float orbit=beam(inlay-.152-.056*cos(3.*hand),.008+.0016*t);
        float spokes=etch(24.*rotor/TAU,.086)*beam(inlay-.27,.032);
        slab+=opal(.103*row+.49*inlay)*(.54*orbit+.62*spokes+beam(sin(hand),.08)*beam(inlay-.111,.054))*(.57+sound+H);
        if(t==near.y)slab=coal+sun*(.18+.75*beam(length(pos.xz)-.27,.035)+rim);
        col=mix(slab,vec3(.64,.132,.067),mist*.81);
    }
    if(wet>.5)col=col*vec3(.72,.59,.69)*(.74+.69*fizz+.21*rip)+vec3(.022,.011,.051)
                      +sun*wake*(.27+.47*B)*(.46+fizz)+sun*(.34+.75*H+.84*S)*smoothstep(.24,.55,fizz+.43*rip)*beam(rd.x,.49);
    return col+sun*.54*stars(q-vec2(.09*T,.13*SHIMMER),7.)*(.35+H+S);
}
`,
        // 42. Pop Art
        `// Die-cut comic speakers. A moving lens dives through each recessed cone.
float inkDot(vec2 tile,float size,float aa){
    return 1.-smoothstep(size-aa,size+aa,length(fract(tile)-.5));
}
vec3 paint(vec2 p){
    vec3 ink=vec3(.006,.001,.023),red=vec3(1.26,.013,.044),yellow=vec3(1.62,.81,.009);
    vec3 paper=vec3(2.09,1.86,1.18),cyan=vec3(.012,.74,1.38);
    float beat=.57*B+.43*K,travel=.37*DRIVE+.11*T;
    float press=.34*K+.22*P+.44*B;
    float drive=smoothstep(.0,1.,.5-.5*cos(PI*BEAT*.5));
    float voice=.58*M+.24*STRIKE+.18*band(.39);
    float fold=NWBUILD*(1.-.81*NWDROP);
    float smash=smoothstep(.0,.94,NWDROP);
    vec2 v=turn(.22*sin(.47*T)-.14+.048*drive*V)*p/(1.31+.084*sin(.43*T));
    vec2 eye=.091*vec2(sin(.86*T),cos(.69*T));
    v-=eye*.37;
    float th=atan(v.y,v.x+.00001),r=length(v);
    vec3 col=mix(red,yellow,step(.1,sin(19.*th+T)));
    col=mix(col,ink,.71*inkDot(turn(.6)*p*13.,.26+.074*M,.055));
    col=mix(col,paper,.81*edge(sin(16.*th+.36*T),.15)*smoothstep(.12,.4,r));
    for(int i=4;i>=0;i--){
        float n=floor(travel)+float(i),z=(n-travel)*1.94+.48;
        float odd=mod(n,2.),sg=odd*2.-1.;
        float note=past(.15+.42*odd,.124*max(z,0.));
        float amp=.9+.074*beat+.12*note;
        vec2 origin=(eye+.062*vec2(sin(4.*n+.59*T),cos(n*7.-T*.66)))/amp;
        // Fold the entire cone into a six-pointed cutout. Each successive speaker turns the other way.
        float axis=th+sg*(.18*DRIVE+.46*fold)+n*2.39;
        float facets=abs(fract(6.*axis/TAU)-.5)*2.;
        vec2 ray=v/amp*(1.+(.29*fold+.044*NWTONE)*(facets-.41));
        ray=turn(-axis)*ray;
        ray.y*=1.+.16*NWBREAK+.071*sin(.37*T+n);
        ray=turn(axis)*ray;
        vec2 q=origin+ray*z;
        float swing=sg*(.18*T+.087*STRIKE+.23*drive*V)+n*2.39;
        float a=atan(q.y,q.x+.00001)+swing;
        float u=length(q);
        vec3 warm=mix(red,yellow,odd),cool=mix(cyan,red,odd);
        if(z>0.){
            float burst=abs(fract(13.*a/TAU+.14*sin(5.*a+.57*T))-.5)*2.;
            float cut=u-1.22-burst*(.43+.19*M+.17*STRIKE+.18*cos(8.*a+.74*T));
            float aa=clamp(.48*pixel()*z,.003,.042);
            float dots=inkDot(turn(.47)*q*12.4,.27+.073*sin(3.*a+T),min(.16,.014+aa*6.));
            float flash=pow(sat(.5+.5*sin(11.*a+1.42*n)),7.);
            float zig=abs(fract(3.37*u-.57*SHIMMER)-.5);
            float lightning=abs(sin(3.*a+.74*zig+voice*.41))-.091-.079*H-.082*S;
            float pop=smoothstep(1.04,1.21,u);
            vec3 printCol=mix(cool,ink,.63*dots);
            printCol=mix(printCol,paper,.79*flash);
            printCol=mix(printCol,ink,pop*step(lightning,.087));
            printCol=mix(printCol,yellow,pop*step(lightning,.0));
            printCol=mix(printCol,ink,step(-.005,cut));
            printCol=mix(printCol,paper,edge(cut+.061,.019));
            if(u>1.){
                col=mix(col,printCol,1.-smoothstep(.049-aa,.05+aa,cut));
                float b=mod(a+.785,1.571)-.785;
                vec2 spark=vec2(cos(b)*u-1.44-.091*sin(1.5*T+n),sin(b)*u);
                float star=sq(sqrt(abs(spark.x))+sqrt(abs(spark.y)))-.13-.14*H-.135*S;
                col=mix(col,ink,1.-smoothstep(.05-aa,.05+aa,star));
                col=mix(col,paper,1.-smoothstep(-aa,aa,star));
                continue;
            }
        }
        float depth=.74-.21*press+.16*note+.09*sin(.5*T+n)+.27*fold-.21*smash;
        vec2 end=origin+ray*(z+depth);
        float hub=.294+.086*voice+.041*note+.13*smash-.041*fold;
        if(z+depth<0.||length(end)<hub)continue;
        // Positive root for the recessed cone in camera space, stable even at a glancing angle.
        vec2 wall=ray*depth;
        float slope=1.-hub;
        float A=dot(wall,wall)-slope*slope,b=dot(q,wall)+slope,c=dot(q,q)-1.;
        float h=sat(-c/max(.0001,b+sqrt(max(0.,b*b-A*c))));
        if(z+h*depth<0.)continue;
        vec2 at=q+wall*h;
        float radius=length(at);
        a=atan(at.y,at.x+.00001)+sg*.29*DRIVE+.16*V*drive;
        float lit=.5+.5*cos(a-.74-.47*sin(T*.41));
        float aa=clamp(pixel()*max(.1,z+depth*h)*.6,.002,.028);
        float dots=inkDot(turn(.42)*at*17.,.32-.15*lit,min(.15,.015+aa*7.));
        vec3 cone=mix(ink,cool,(.13+.86*lit)*(.93-.64*dots))*(.31+.7*(1.-h));
        float pleat=abs(fract(9.*a/TAU+sg*.38*h)-.5);
        float rib=sin(35.*h-.19*DRIVE+press*2.87+7.*pleat*fold);
        cone*=1.-.64*fold*smoothstep(.17,.24,pleat);
        cone*=.74+.27*lit+.22*rib;
        cone+=paper*.41*edge(rib-.81,.23)*sq(lit);
        float slit=sin(12.*a+sg*.74*h);
        float eq=abs(slit)-.23-.31*H;
        float spoke=step(eq,0.)*smoothstep(.61,.68,radius)*(1.-smoothstep(.697+.061*voice,.709+.061*voice,radius));
        cone=mix(cone,paper,spoke*(.54+.31*S));
        // Alternating process inks in the paper speaker rosette.
        float rosette=radius+.036*sin(18.*a+sg*SHIMMER)+.029*cos(9.*a-DRIVE);
        float plate=edge(rosette-.47-.04*press,.015)*(.5+.45*lit);
        cone=mix(cone,mix(yellow,warm,step(0.,sin(9.*a+.47*T))),plate);
        cone=mix(cone,ink,edge(rosette-.43-.04*press,.011)*.77);
        cone=mix(cone,ink,step(.797,radius));
        if(radius>.851&&radius<.969){
            cone=mix(warm,paper,step(.2,sin(2.*a+.6)));
            float bolt=length(vec2((radius-.909)*19.,sin(6.*a)*3.));
            cone=mix(cone,ink,1.-smoothstep(.58,.71,bolt));
            cone=mix(cone,paper,1.-smoothstep(.22,.37,bolt));
        }
        float pop=hub+.127+.099*press+.052*voice*sin(7.*a+T);
        cone=mix(cone,yellow,edge(radius-pop,.021+.017*H+.019*S));
        cone=mix(cone,paper,edge(radius-hub-.056-AGE*.63,.016)*beat*step(.0,cos(4.*a+T)));
        cone=mix(cone,ink,1.-smoothstep(hub+.091-aa,hub+.091+aa,radius));
        cone=mix(cone,warm,1.-smoothstep(hub+.055-aa,hub+.055+aa,radius));
        cone=mix(cone,paper,edge(radius-hub-.022,.013)*step(.41,lit));
        col=mix(cone,ink,.72*smoothstep(1.8,7.,z));
    }
    // Two sheets of punched-out lightning launch past the lens as the bellows open.
    for(int j=0;j<2;j++){
        float f=float(j),spin=th+.24*DRIVE*(1.-2.*f)+.41*f;
        float a=mod(spin+.524,TAU/6.)-.524;
        float lag=.53+.47*cos(3.*spin+.27*T);
        float fire=smash*(.57+.43*lag);
        float z=1.79+.34*f-.92*(1.-NWDROP)*smash;
        vec2 sheet=r*z*vec2(cos(a),sin(a));
        sheet.x-=.68+.24*f+.83*(1.-NWDROP);
        float zig=abs(fract(sheet.x*4.74+.34)-.5)-.23;
        float bolt=max(abs(sheet.y-.33*zig)-.077-.051*NWTONE,abs(sheet.x)-.31);
        float alpha=smoothstep(.07,.51,fire);
        col=mix(col,ink,alpha*(1.-smoothstep(.04,.056,bolt)));
        col=mix(col,mix(yellow,paper,step(.0,sheet.y-.31*zig)),alpha*(1.-smoothstep(-.005,.006,bolt)));
    }
    return col;
}
`,
        // 43. Crystal Vault
        `// A mine shaft lined with double-ended beryl. Clip the sightline against eight crystal faces.
vec3 paint(vec2 p){
    vec3 sea=vec3(.014,.94,.69),blush=vec3(1.24,.072,.258),ice=vec3(.67,1.22,1.42);
    float pulse=.65*B+.35*K, travel=1.03*RUSH+.4*GLIDE;
    float mood=.5+.5*cos(.174*T);
    float wind=NWBUILD*(1.-.82*NWDROP);
    float unfold=smoothstep(.02,.87,NWDROP);
    float note=.58*M+.27*STRIKE+.15*band(.54);
    float downbeat=.5-.5*cos(.5*PI*BEAT);
    vec2 eye=.21*vec2(sin(.48*T),cos(.56*T));
    vec2 view=(turn(.12*DRIVE+.34*sin(T*.33))*p)/(1.31+.37*mood)-eye*.28;
    view+=.094*vec2(cos(.42*T),sin(.38*T));
    float r=length(view);
    vec3 col=vec3(.009,.024,.086)+sea*.32*beam(r,.36)+space(view+.05*T)*.49;
    col+=ice*beam(r,.067+.027*pulse)*(1.1+M)+sea*beam(sin(6.*atan(view.y,view.x+.00001)+T),.074)*beam(r,.26)*(.46+H);
    float best=1000.;
    for(int i=0;i<10;i++){
        float n=floor(travel)+float(i),z=(n-travel)*1.13;
        if(z>best+1.12)break;
        vec2 axis=.21*vec2(sin(n*.56+.49*T),cos(n*.43-.39*T));
        vec2 rel=eye-axis,at=rel+view*z;
        float dist=length(at);
        if(z<-.89||dist<.14||dist>3.8)continue;
        float odd=mod(n,2.),count=7.+3.*odd;
        float response=beam(z-AGE*11.,1.12)*(.27+.73*B);
        float twist=n*2.4+.19*T+.24*sin(.69*n+.41*T)+(.06*STRIKE+.09*downbeat*V)*(2.*odd-1.);
        twist+=(2.*odd-1.)*(.48*wind+.24*NWBREAK*sin(.37*T+n*.46));
        float id=floor((atan(at.y,at.x+.00001)-twist)*count/TAU+.5);
        float seed=hash(vec2(mod(id,count),n));
        float amp=past(.08+.81*seed,.074*max(z,0.));
        mat2 rot=turn(-twist-id*TAU/count);
        float len=.81+.36*seed+.21*amp+.23*note+.21*wind-.26*NWBREAK;
        float cleave=unfold*(.77+.23*cos(3.3*n+seed*7.+NWDROP*4.));
        float throat=1.94+.091*odd-.087*pulse+.29*response+.24*NWBREAK+.26*cleave-.14*wind;
        // Keep the inner tips outside the swept camera path as the shaft bends.
        float clearance=(rot*rel).x+.19+len;
        throat+=max(0.,clearance-throat)*(1.-smoothstep(.8,2.9,abs(z)));
        vec3 o=vec3(rot*rel-vec2(throat,0.),-z),v=vec3(rot*view,1.);
        mat2 tilt=turn(.46*sin(n*1.9+.61*T)+.27*(seed-.5)+(.23*note+.31*wind-.27*cleave)*(2.*odd-1.));
        o.xz=tilt*o.xz;v.xz=tilt*v.xz;
        vec3 scale=1./vec3(len,(4.6+.55*amp-.72*NWBREAK+.36*wind)/count,.44+.11*seed);
        vec3 a=o*scale,b=v*scale;
        vec4 qa=vec4(a.x+a.y,a.x-a.y,a.x+a.y,a.x-a.y)+a.z*vec4(1.,1.,-1.,-1.);
        vec4 qb=vec4(b.x+b.y,b.x-b.y,b.x+b.y,b.x-b.y)+b.z*vec4(1.,1.,-1.,-1.);
        vec4 inv=1./(qb+.000001);
        vec4 near=-qa*inv-abs(inv),far=-qa*inv+abs(inv);
        float t=max(max(near.x,near.y),max(near.z,near.w));
        float end=min(min(far.x,far.y),min(far.z,far.w));
        if(end<t||t<0.||t>=best)continue;
        // Split along the local cleavage plane. The two caps occlude a pearl released at the seam.
        float gap=.42*cleave;
        bool sliced=false;
        if(gap>.002){
            float front=a.x+b.x*t;
            if(abs(front)<gap){
                float rimT=(sign(b.x)*gap-a.x)/(b.x+.000001);
                t=max(t,rimT);
                sliced=true;
            }else if(front*b.x<0.){
                end=min(end,(sign(front)*gap-a.x)/(b.x+.000001));
            }
            float size=gap*(.53+.18*NWTONE);
            float q=dot(v,v),middle=-dot(o,v)/q;
            vec3 delta=o+middle*v;
            float d2=dot(delta,delta);
            if(d2<size*size&&middle>0.){
                float hit=middle-sqrt((size*size-d2)/q);
                if(hit<best&&(hit<t||t>end)){
                    vec3 normal=(o+hit*v)/size;
                    float key=sat(dot(normal,vec3(-.47,.64,-.57)));
                    float rim=pow(sat(1.+dot(normal,normalize(v))),2.);
                    vec3 pearl=opal(.21*seed+.13*normal.y+.08*SHIMMER);
                    col=pearl*(.14+.85*key)+ice*(.67*rim+1.21*pow(key,14.));
                    best=hit;continue;
                }
            }
            if(t>=best||t>end)continue;
        }
        best=t;
        vec3 pt=a+b*t;
        vec3 norm=normalize(clamp(pt*43.,-1.,1.)*scale);
        if(sliced)norm=vec3(-sign(b.x),0.,0.);
        vec3 through=refract(normalize(v),norm,.641);
        vec3 exitFace=normalize(sign(a+b*end)*scale);
        vec3 bounce=reflect(through,exitFace);
        float depth=min(1.,(end-t)*length(v));
        float inner=dot(bounce,vec3(.53,-.67,.42))+dot(pt,vec3(.31,.19,.73));
        float vein=abs(fract(inner*1.43+.14*SHIMMER)-.5);
        float flame=beam(vein-.24,.027)+.31*beam(vein-.11,.023);
        vec3 light=reflect(normalize(v),norm);
        vec3 refr=pt+.49*(end-t)*b;
        float facet=min(abs(pt.x),min(abs(pt.y),abs(pt.z)));
        float cut=abs(refr.y)+abs(refr.z)-.41*abs(pt.x);
        float plane=light.y+.57*light.z+.53*pt.z+.49*refr.x+.17*sin(T*.69+seed);
        float sparkle=beam(sin(plane*4.1+pt.x*3.-.29*SHIMMER),.077);
        float sky=sat(.5+.42*light.y+.25*light.x);
        vec3 hue=mix(vec3(.036,.21,.91),sea,.53+.45*cos(4.7*seed+n*.81+.39*T));
        hue=mix(hue,blush,smoothstep(.48,.97,sin(n*1.43+.37*T+seed)));
        vec3 gem=hue*(.053+.29*sky+.71*sq(sky)+.21*amp)*(.41+.48*step(0.,cut)+.36*beam(plane,.31));
        gem*=.48+.49*sat(.58+.47*inner)+.18*depth;
        gem+=mix(blush,sea,sat(.52+.48*inner))*sq(depth)*(.26+.73*flame);
        gem+=ice*flame*(.27+.38*H+.34*S)*sat(.39+bounce.y);
        float small=beam(abs(pt.y)+abs(pt.z)-.14-.54*response,.027);
        gem+=hue*(.28+.85*response)*small;
        float iridescent=beam(plane-.21,.034)*sq(depth);
        gem+=vec3(.96,.54,.21)*iridescent*(.41+.87*note);
        gem+=ice*(.52*beam(plane+.28,.058)+.29*beam(cut,.027)+.88*beam(facet,.013));
        gem+=mix(blush,ice,seed)*sparkle*(.26+.83*H+.72*S)*(.35+sky);
        gem+=ice*beam(end-t,.032)*(.41+H)+hue*.43*beam(abs(pt.x)-.67,.038);
        if(sliced){
            float face=abs(pt.y)+abs(pt.z);
            float stria=etch(face*5.-.37*SHIMMER,.11);
            gem=gem*.52+opal(.33*seed+.17*face)*(.19+.49*stria+.51*beam(face+gap-1.,.046));
        }
        gem+=ice*cleave*beam(abs(pt.x)-gap,.017)*(.47+.49*NWTONE);
        float glint=beam(pt.x+1.,.049)*(.51+.49*cos(seed*33.+SHIMMER*2.));
        gem+=ice*glint*(1.37+S+STRIKE)+hue*response*beam(pt.x+.41,.23)*.59;
        // The crystal reflects an inclusion through the back facet.
        float fold=abs(refr.y-.38*refr.z)+.61*abs(refr.x+.27*refr.y);
        float shards=etch(fold*9.+seed,.064)*beam(cut-.23,.29);
        float caustic=beam(fold-.26-.15*cos(plane*3.+SHIMMER),.027);
        gem+=opal(.19*seed+.43*fold-.16*inner)*(shards*(.29+.77*response)+caustic*(.62+H))*(1.-smoothstep(4.,9.,t));
        col=mix(gem,sea*.18+vec3(.04,.14,.23),smoothstep(2.,10.,t)*.72);
    }
    return col;
}
`,
        // 44. Ion Storm
        `// A storm front over flooded cliffs. Each flash grows from its own charged cloud to the valley below.
float fissure(float s,float r){
    float i=floor(s);
    return mix(hash(vec2(i,r)),hash(vec2(i+1.,r)),fract(s))-.5;
}
float leader(float y,float seed,float wind){
    float h=y+1.31;
    float n=seed*41.57;
    float curl=.22*sin(3.41*h+.41*SHIMMER+n)+.34*sin(1.37*h-.72*T+n);
    float fork=.48*fissure(h*3.42,n)+.17*fissure(h*11.21,n)+.059*fissure(h*31.37,n);
    return h*wind+(curl+fork)*smoothstep(.0,.71,h);
}
vec3 paint(vec2 p){
    vec3 indigo=vec3(.044,.013,.147),blue=vec3(.029,.34,1.27),violet=vec3(.71,.078,1.07),ice=vec3(.76,1.25,1.64);
    float pulse=.56*B+.44*K,travel=.57*DRIVE+.16*T;
    float charge=NWBUILD*(1.-.67*NWDROP);
    float burst=smoothstep(.0,.91,NWDROP);
    float wind=.18*sin(.34*DRIVE)+.12*charge*sin(.47*T);
    vec2 rd=turn(.23*sin(.48*T)+.056*sin(.89*T))*p/1.53;
    vec2 eye=.47*vec2(sin(.72*T),.67*cos(.51*T));
    rd-=eye*.22;
    rd.y-=.043;
    float veil=fbm(rd*vec2(2.,5.)+vec2(-T*.21,0.));
    vec3 col=indigo+mix(violet,blue,veil)*(.27+veil)*beam(rd.y,.47);
    col+=ice*(.49+.57*M)*beam(length(rd),.19);
    float lake=(eye.y+1.31)/max(.001,-rd.y);
    float chop=0.;
    if(lake<31.){
        vec2 hit=vec2(eye.x+rd.x*lake,lake+travel*2.91);
        float ripple=noise2(hit*vec2(4.41,13.3)+T*.74)-.5;
        float ripple2=noise2(hit*vec2(1.86,5.19)-.31*T)-.5;
        chop=.43*ripple+.21*ripple2;
        float echo=beam(lake-AGE*12.,.24+.066*lake);
        vec3 water=indigo*.42+blue*(.16+.14*echo+.31*ripple)*beam(hit.x,.93);
        water+=mix(blue,ice,sat(.59+ripple))*beam(hit.x-ripple*.64,.47)*(.13+.51*echo+.23*H);
        water+=violet*(.23+.58*S)*sq(ripple2+.46);
        col=mix(water,col,smoothstep(9.,31.,lake));
    }
    for(int i=5;i>=0;i--){
        float n=floor(travel)+float(i),z=(n-travel+1.)*2.91;
        float seed=hash(vec2(n,23.1)),sg=mod(n,2.)*2.-1.;
        vec2 q=eye+rd*z;
        q.x+=.59*sin(n*1.37+.37*T);
        float amp=past(.14+.73*seed,.052*z);
        float front=beam(z-.71-AGE*19.,1.71);
        float energy=.34+.39*amp+.18*pulse+.24*STRIKE+.43*front;
        float slope=.54*min(4.1,abs(q.x))-2.01-.19*seed;
        float rough=noise2(vec2(q.x*1.74,n*15.))+.42*noise2(vec2(q.x*9.1,n*4.));
        slope+=.69*(rough-.73);
        vec2 g=q*vec2(.66,1.17)+vec2(n*13.2-.15*T,n*6.11);
        float cloud=noise2(g);
        cloud+=.48*noise2(g*2.21+cloud*1.41)+.21*noise2(g*6.43+.6*T);
        float ceiling=q.y+.18*abs(q.x)+1.41*(cloud-.75)-1.52+.21*M+.13*front;
        float fog=smoothstep(-.76,.53,ceiling);
        float fade=smoothstep(.41,1.49,z)*(1.-smoothstep(13.8,17.4,z));
        float x0=sg*(.63+1.08*seed+.64*NWBREAK-.42*charge)+.31*sin(n+.48*T);
        float core=1.-step(.5,mod(n,2.));
        x0=mix(x0,.41*sin(n+.44*T),core*(.52*charge+.84*burst));
        float lean=-sg*(.19+.15*NWBREAK)+wind;
        float dx=q.x-x0-leader(q.y,seed,lean);
        float alpha=1.-smoothstep(1.12,2.39,q.y);
        float stroke=.62+.27*cos(n*4.13+T*2.2)+.79*beam(q.y-1.6+AGE*6.,.46);
        float corona=beam(dx,.41+.21*pulse)*energy*alpha;
        vec3 sky=mix(indigo*.26,violet*.52,sq(sat(.41*cloud)))*(.56+.78*veil);
        sky+=mix(blue,violet,seed)*beam(ceiling+.25,.46)*(.16+.69*corona+.21*M);
        sky+=blue*corona*(.39+.37*cloud)+ice*sq(corona)*.26;
        sky+=ice*beam(ceiling+.23,.074)*sq(corona)*(.39+.71*front);
        float w=clamp(pixel()*.42*z,.009,.047);
        float bolt=beam(dx,w+.01*energy)+.29*beam(dx,.061);
        for(int j=0;j<2;j++){
            float f=float(j),start=.71-.83*f+.31*seed;
            float root=leader(start,seed,lean),span=start-q.y;
            float branch=q.x-x0-root-(1.-2.*f)*span*(.61+.58*amp+.41*STRIKE);
            branch+=smoothstep(.0,.37,span)*(.31*fissure(q.y*11.,n+41.*f)+.142*sin(7.*span+.4*T+n));
            float reach=step(0.,span)*(1.-smoothstep(.21,1.12+.51*amp+.37*H,span));
            bolt+=reach*(.68*beam(branch,w*.71)+.17*beam(branch,.061));
            bolt+=(.34+.44*S)*reach*step(.31,span)*beam(branch+sg*(span-.31)*1.27,w*.54);
        }
        float tint=beam(length((q-vec2(x0,-1.31))*vec2(.61,1.)),.19+.12*front);
        sky+=ice*bolt*energy*stroke*alpha*(1.62+H+S)*(1.-.47*fog);
        sky+=mix(violet,ice,.49)*tint*energy*(.84+front);
        float opacity=sat(fog*.93+.071+.41*corona+bolt+tint);
        float clear=fade*(1.-smoothstep(lake-.19,lake+.18,z));
        col=mix(col,sky,clear*opacity);
        col+=clear*blue*corona*.29;
        // A rotating water column picks up successive bolts. The charged skin peels away in helices.
        if(core>.5&&q.y<2.73&&q.y> -1.41){
            float h=sat((q.y+1.31)*.276);
            float spin=.81*SHIMMER+.57*DRIVE+.74*n;
            float bend=h*(.46*sin(4.8*h+spin*.53)+lean*2.34);
            float x=q.x-x0-bend;
            float width=(.136+1.19*h*h+.11*cloud)*(.43+.69*charge+.77*burst);
            float u=clamp(x/max(.024,width),-1.,1.);
            float roundness=sqrt(max(.0,1.-u*u));
            float radius=abs(x)-width;
            float helix=5.8*h-.51*spin+.51*u+.17*roundness+.11*cloud;
            float rope=etch(helix,.106),mist=etch(3.13*helix+.73*cloud,.21);
            float surface=(1.-smoothstep(-w,w,radius))*(1.-smoothstep(.67,1.,h));
            float strength=clear*sat(.07+.97*charge+.92*burst)*(1.-.74*NWBREAK)*(1.-smoothstep(1.28,2.62,q.y));
            vec3 water=indigo*(.41+cloud)+blue*(.16+.39*mist+.37*roundness)*(.31+.49*cloud);
            water+=mix(violet,ice,NWTONE)*rope*(.29+.79*roundness)*(.63+.49*NWTONE);
            water+=ice*beam(radius,.024)*(.33+.23*H);
            col=mix(col,water,strength*surface*.77);
            float band=sin(32.*h+.46*spin);
            float arc=radius-burst*(.18+.71*(1.-h))*(.79+.36*band);
            float lightning=beam(arc,w+.011)*(.52+.48*cos(4.*helix+spin));
            col+=mix(blue,ice,.57)*lightning*strength*(.37+1.24*burst+.44*S);
            col+=ice*strength*beam(radius,.14)*beam(q.y+1.31,.11)*(.46+.64*burst);
        }
        // The reflected leader starts at the same shore contact, then breaks across the chop.
        vec2 image=vec2(q.x-x0+chop*.21*z,-2.62-q.y);
        float reflected=abs(image.x-(image.y+1.31)*lean);
        float shine=beam(reflected,.039+.031*abs(image.y))*sat(.67+chop)*beam(image.y+1.31,1.87);
        col+=mix(blue,ice,.23)*shine*fade*energy*(.44+.47*H)*smoothstep(lake-.16,lake+.24,z);
        // Concentric shock fronts where the bolt strikes the lake.
        vec2 spread=vec2(image.x,.52*(image.y+1.31));
        float wake=length(spread)+chop*.093;
        float ring=etch(4.3*wake-AGE*2.1,.089)*beam(wake-.34-AGE*1.4,.36);
        col+=opal(.23*wake+.16*chop)*ring*fade*energy*sat(.67+chop)*smoothstep(lake-.09,lake+.27,z)*(.58+.75*H);
        float edgeD=q.y-slope;
        vec3 rock=vec3(.009,.007,.043)+blue*.21*beam(edgeD+.13,.15)*rough*(.21+corona);
        rock+=violet*sq(rough)*.086*beam(edgeD,.43)+blue*beam(dx,.54)*(.13+.27*front)*cloud;
        rock=mix(rock,indigo+blue*.26,smoothstep(1.,16.,z));
        col=mix(col,rock,clear*(1.-smoothstep(-w,w,edgeD)));
        col+=clear*ice*beam(edgeD,w*.57)*(.17+corona*.61+.14*H);
    }
    vec2 rain=turn(wind+.18)*p*vec2(3.1,.31);
    return col+ice*stars(rain-vec2(0.,.74*SHIMMER),8.)*(.25+.61*H+.82*S);
}
`,
        // 45. Gas Giant
        `// An orbital slingshot down a chain of ring systems. Solve the eclipses in planet space.
vec3 paint(vec2 p){
    vec3 amber=vec3(1.17,.43,.099),aqua=vec3(.071,.54,1.17),ivory=vec3(1.49,1.2,.86);
    float beat=.72*B+.28*K,travel=.136*DRIVE+.042*T;
    float theta=PI*travel,roll=.46*sin(theta*.73)+.18;
    float drum=.48*K+.52*B;
    float windup=.59*M+.25*STRIKE+.16*band(.37);
    float crossing=sq(sin(theta));
    float tides=smoothstep(.06,.95,NWBUILD);
    float breakout=smoothstep(.01,.95,NWDROP);
    float shear=tides*(1.-breakout);
    vec2 q=turn(roll)*p/(1.68+.23*crossing-.091*drum);
    vec3 rd=normalize(vec3(q+vec2(-.32*cos(theta)+.083*sin(theta*2.),.17*sin(theta*1.27)),1.));
    vec3 light=normalize(vec3(-.78,.57,-.41+.24*sin(.27*T)));
    vec2 uv=turn(.79)*rd.xy;
    float neb=fbm(uv*vec2(3.1,7.)+.31*fbm(uv*3.1));
    vec3 col=space(uv*1.73)+mix(aqua,amber,neb)*sq(neb)*.41*beam(uv.y-.12,.36);
    float best=1e3;
    for(int i=3;i>=0;i--){
        float n=floor(travel)+float(i),z=(n-travel)*6.37;
        float sg=1.-2.*mod(n,2.),seed=hash(vec2(n,1.7));
        vec3 c=vec3(sg*(1.93+.26*seed),.39*sin(n*4.13+T*.39),z);
        float rad=1.41+.13*seed+.076*beat;
        if(z< -4.)continue;
        vec3 axis=normalize(vec3(.29*sg+.21*sin(.31*T+n),1.,.28+.33*sin(.29*T+1.43*n)+.12*windup));
        axis.xy=turn(sg*(.26*shear-.24*NWBREAK))*axis.xy;
        float t=dot(c,rd),disc=length(c-rd*t)-rad;
        vec3 sky=mix(aqua,vec3(.13,.89,.74),seed*.55);
        vec3 rust=mix(amber,vec3(1.23,.19,.066),.67*seed);
        float fade=(1.-smoothstep(9.2,19.,z))*smoothstep(-4.,-1.68,z);
        float halo=sat(.46+dot(normalize(rd*t-c),light));
        if(t>0.){
            col+=sky*beam(disc,.151)*(.28+.52*H+.23*S)*halo*fade;
            col+=ivory*beam(disc,.017)*sq(halo)*fade;
        }
        if(disc<0.&&t>0.){
            float t0=t-sqrt(max(.0,-disc*(2.*rad+disc)));
            vec3 norm=(rd*t0-c)/rad;
            float lat=dot(norm,axis);
            vec3 north=normalize(cross(axis,vec3(.01,.02,1.)));
            float lng=dot(norm,north);
            vec2 storm=vec2(lng+.17-.54*sin(.43*DRIVE+n),lat-.124)*vec2(2.45,5.76);
            storm.x+=.76*shear*sin(n+.17*T);
            float vortex=beam(length(storm),.86+.19*drum+.61*breakout);
            vec2 drift=turn(-vortex*(4.31+1.58*windup+.64*sin(T)))*storm-storm;
            vec2 belt=vec2(lng,lat)+drift/vec2(2.45,5.76);
            float wind=.27*DRIVE+.68*sin(6.7*belt.y+.31*T);
            belt.y+=.087*shear*lng*sin(9.*lat+.31*DRIVE)+.083*breakout*cos(5.*lng-.42*T)*vortex;
            float jetstream=beam(abs(lat)-.11-.94*AGE,.138);
            belt.x+=jetstream*.11*(.49+B)*sin(7.*belt.y+.53*T);
            vec2 map=vec2(2.3*belt.x+wind,14.7*belt.y);
            float eddy=fbm(map);
            float cirrus=fbm(map*2.69+vec2(2.1,3.78)*eddy);
            float jet=map.y*2.19+4.*eddy+1.93*cirrus;
            float stripe=.49+.29*sin(jet)+.23*cos(2.1*jet+1.74*cirrus);
            float amp=past(.13+.74*abs(lat),.5+.47*lng);
            vec3 gas=mix(vec3(.021,.059,.144),sky*.79,smoothstep(.0,.66,stripe));
            gas=mix(gas,ivory,smoothstep(.51,.92,stripe));
            gas=mix(gas,rust,.61*beam(lat-.114,.17)+.27*vortex);
            gas+=rust*beam(length(storm)-.61-.073*beat,.16)*(.51+.62*M+.82*amp);
            gas*=.32+.93*cirrus+.19*eddy;
            float cyclone=beam(length(storm)-.22-.059*drum,.081);
            gas+=ivory*(.57*cyclone+.36*jetstream)*(.34+.69*amp);
            gas*=1.-.61*beam(length(storm),.18);
            float l=dot(norm,light),sunY=dot(light,axis);
            float hit=-lat/(sunY+.00001);
            float shade=length(norm+light*hit);
            float shadow=step(.0,hit)*smoothstep(1.14,1.32,shade)*(1.-smoothstep(2.04,2.23,shade));
            float noon=smoothstep(-.16,.79,l)*(1.-.76*shadow*smoothstep(.0,.14,abs(sunY)));
            float limb=pow(sat(1.+dot(norm,rd)),3.);
            vec3 lit=gas*(.068+1.17*noon)+sky*limb*(.42+sat(l))+.82*ivory*limb*sat(l);
            lit+=vec3(.034,.98,.76)*beam(abs(lat)-.76-.07*B-.044*eddy,.023)*(.19+.46*H+S)*sq(cirrus)*(1.-noon);
            // Solar wind catches the storm bands along the terminator.
            float curtain=abs(lat)-.71-.092*eddy-.059*amp-.018*cos(37.*lng+SHIMMER);
            float aurora=beam(curtain,.12)*(.16+.53*sq(cirrus))+beam(curtain+.026,.021);
            lit+=opal(.19*eddy+.21*lng+.4*lat)*aurora*(.19+.66*amp+.43*H)*(1.-noon);
            col=mix(col,lit,fade);best=t0;
        }
        float denom=dot(axis,rd);
        float ring=dot(axis,c)/(denom+.000001);
        if(ring>0.&&ring<best){
            vec3 rock=rd*ring-c;
            float rho=length(rock)/rad;
            if(rho>1.08&&rho<2.54){
                float kickArc=beam(rho-1.19-AGE*2.13,.098);
                float line=rho-.017*beat-.058*kickArc*(.54+.46*B);
                float crisp=1.-smoothstep(.009,.041,pixel()*ring/(.21+abs(denom)));
                float grain=mix(.5,noise2(vec2(line*181.,n)),.26+.74*crisp);
                float amp=past(sat((line-1.12)*.77),.043*ring);
                float arc=atan(rock.z,rock.x+.00001);
                float dust=noise2(vec2(line*223.,arc*44.-2.*SHIMMER));
                float opacity=beam(line-1.43,.173)+.86*beam(line-1.89,.16)+.64*beam(line-2.21,.074);
                opacity*=smoothstep(1.14,1.29,line)*(1.-smoothstep(2.3,2.48,line));
                opacity*=1.-.97*beam(line-1.65,.043)-.74*beam(line-2.07,.027);
                float eclipse=smoothstep(rad-.08,rad+.047,length(rock-light*min(0.,dot(light,rock))));
                float glow=beam(line-1.19-1.12*fract(.34*DRIVE),.039);
                float gap=beam(line-1.97,.027)+.74*beam(line-1.47,.036);
                opacity*=1.-.59*gap;
                opacity*=1.-smoothstep(1.61,2.1,line)*(.51*shear+.84*breakout);
                vec3 belt=mix(rust,ivory,.21+.77*grain)*(.23+.87*eclipse)*(.29+.62*grain+.26*dust);
                belt+=sky*(.14+.68*glow+.32*STRIKE+.26*amp+.61*kickArc);
                belt+=ivory*(.68*beam(line-1.27,.009)+beam(line-1.79,.006)+.43*beam(line-2.24,.012))*(.46+.74*H);
                belt+=ivory*pow(dust,6.)*(1.24+2.74*S)*(.23+.77*crisp);
                belt+=opal(.37*line+.26*cos(arc))*etch(line*23.+dust*.27,.101)*crisp*(.21+.69*kickArc+.46*amp);
                col=mix(col,belt,sat(opacity*(.92+.28*M))*fade*smoothstep(.0,.32,ring));
                // Close to the ring the dust resolves into individual spinning ice boulders.
                if(ring<5.4&&abs(denom)>.063){
                    vec3 u=normalize(cross(axis,vec3(0.,0.,1.))),v=cross(axis,u);
                    mat2 orbit=turn(.13*DRIVE+.37*n);
                    vec2 cell=floor(orbit*vec2(dot(rock,u),dot(rock,v))*4.2);
                    float ice=hash(cell);
                    vec2 center=transpose(orbit)*(cell+.33+.34*vec2(ice,hash(cell+31.)))/4.2;
                    vec3 locus=c+u*center.x+v*center.y;
                    float radius=.021+.058*sq(ice);
                    float b=dot(locus,rd),d2=dot(rd*b-locus,rd*b-locus);
                    if(d2<radius*radius&&b>0.){
                        vec3 norm=(rd*(b-sqrt(max(.0,radius*radius-d2)))-locus)/radius;
                        float diffuse=sat(dot(norm,light));
                        vec3 pebble=mix(sky*.17,ivory,.11+.82*diffuse)*(.29+.69*ice);
                        float edgeLight=pow(sat(1.+dot(norm,rd)),3.);
                        pebble+=ivory*(.28+H+S)*edgeLight;
                        float blend=smoothstep(.19,.94,abs(denom))*(1.-smoothstep(2.6,5.4,ring));
                        col=mix(col,pebble,blend*sat(1.41*opacity)*smoothstep(.27,.88,ring));
                    }
                }
            }
        }
        // The outer ice belts precess in opposite directions, then separate from the main plane.
        float split=.43*shear+.97*breakout;
        if(split>.004&&z<10.3){
            for(int j=0;j<2;j++){
                float side=1.-2.*float(j);
                vec3 pole=axis;
                pole.xy=turn(side*split*(.91+.19*cos(n+.39*T)))*pole.xy;
                pole.yz=turn(side*split*.47*sin(.33*T+n))*pole.yz;
                float facing=dot(rd,pole);
                float plane=dot(c,pole)/(facing+.000001);
                if(plane<=0.||plane>best)continue;
                vec3 rock=rd*plane-c;
                float rho=length(rock)/rad;
                float lane=rho-1.96-.21*side-.15*breakout;
                if(abs(lane)>.28)continue;
                float grains=noise2(vec2(lane*113.,n+side));
                float thin=beam(lane,.079)+.54*beam(abs(lane)-.143,.021);
                float block=smoothstep(rad-.06,rad+.06,length(rock-light*min(.0,dot(rock,light))));
                float sharp=1.-smoothstep(.023,.073,pixel()*plane/(.18+abs(facing)));
                vec3 pebble=mix(sky,ivory,.38+.23*side)*(.51+grains)*(.31+.73*block);
                pebble+=opal(lane+.14*side)*etch(39.*lane+.14*grains,.13)*sharp*(.38+.62*NWTONE);
                float mask=thin*split*smoothstep(.0,.4,plane)*(1.-smoothstep(7.,10.3,z));
                col=mix(col,pebble,sat(mask*fade));
            }
        }
        float orbit=.43*DRIVE+n+.41*shear;
        vec3 moon=c+vec3(-sg*(2.69-.47*NWBREAK),.98*sin(orbit),1.87*cos(orbit));
        float along=dot(moon,rd),d=length(rd*along-moon);
        if(along>0.&&along<best&&d<.246){
            vec3 mn=(rd*(along-sqrt(max(.0,sq(.246)-d*d)))-moon)/.246;
            vec3 lunar=ivory*(.036+.96*sat(dot(mn,light)))*(.28+.88*fbm(mn.xy*4.6+.18*DRIVE));
            col=mix(col,lunar+.32*sky*beam(dot(rd,mn),.27),fade);
        }
    }
    return col;
}
`,
        // 46. Infinity Loom
        `// Two mirrored cylindrical sheds meet at the shuttle. The sightline hits a second weave through the gaps.
vec3 yarn(vec2 grid,float which,float radius,float light,float zoom,float aa){
    float id=mod(floor(grid.x),14.);
    float seed=hash(vec2(id,which));
    float level=past(.09+.81*seed,.034*zoom);
    float u=(fract(grid.x)-.5)/radius;
    float curve=sqrt(max(.0,1.-u*u));
    float f=grid.y+floor(grid.x)+which-.5;
    float lift=cos(PI*f),slope=sin(PI*f);
    float opening=beam(zoom-1.09-8.3*AGE,1.32);
    float ripple=sin(PI*f+seed*TAU+SHIMMER);
    u+=.053*ripple*(.43+level)+.061*slope*opening;
    float normal=.69*curve+.27*light*u+.21*slope+.09*ripple*level;
    float braid=.5+.5*cos(17.*u+1.12*slope);
    float strand=cos(61.*u+1.47*lift+.37*braid);
    float fibre=.76+(.27*braid+.11*strand)*(1.-smoothstep(.043,.21,aa));
    float dye=.5+.5*cos(id*TAU/7.+T*.35+which+.37*level);
    vec3 silk=mix(mix(vec3(1.09,.18,.037),vec3(.54,.012,.133),dye),
        mix(vec3(.021,.77,.72),vec3(.032,.15,.39),dye),which);
    vec3 gleam=mix(vec3(1.45,.79,.29),vec3(.37,1.04,1.21),which);
    float gloss=beam(u-.41*light-.26*slope,.138);
    float loop=beam(abs(u)-.82,.064);
    float chase=beam(fract(grid.y/7.-SHIMMER*.32+seed)-.5,.056);
    float picot=beam(sin(PI*4.*grid.y-.26*cos(PI*f)),.18)*beam(abs(u)-.71,.12);
    vec3 thread=silk*fibre*(.11+sq(max(0.,normal)))*(.58+.79*level);
    thread+=gleam*(.41*gloss+.43*loop*(.49+level+.44*S)+.23*beam(u+.42,.24))*fibre;
    thread+=silk*chase*(.5+.63*H+.79*S)*(.47+.68*curve);
    thread+=gleam*picot*(.27+.61*H+.79*S)*(.81+.51*opening);
    thread+=gleam*beam(u-.23*ripple,.046)*(.31+.91*opening)*level;
    return thread*(.68+.37*lift+.12*light);
}
vec3 paint(vec2 p){
    float kick=.61*B+.39*K;
    float push=.53*M+.33*STRIKE+.14*band(.41);
    float dive=sin(.31*DRIVE);
    float pull=NWBUILD*(1.-.91*NWDROP);
    float unravel=smoothstep(.01,.93,NWDROP);
    float beat=.5-.5*cos(.5*PI*BEAT);
    vec2 q=turn(.37*sin(.43*T)+.24)*p;
    q.x+=(.41-.24*pull+.14*unravel)*dive*(.73+.27*sq(dive));
    q.y+=.13*sin(.74*T)+.13*q.x*sin(.46*T);
    float side=smoothstep(-.33,.33,q.x)*2.-1.;
    float focus=.54+.12*sin(.47*DRIVE)+.041*kick-.19*pull+.23*unravel;
    q.y+=.24*side*pull*sin(.47*GLIDE);
    float bend=sqrt(q.x*q.x+.0043);
    vec2 v=vec2(bend-focus,q.y)/(1.53+.37*dive*side+.068*beat*V);
    vec2 eye=vec2(-1.09+.14*sin(.54*T),.24*sin(.43*T)+.11*side*sin(.61*T));
    float r2=max(.000002,dot(v,v)),b=dot(eye,v);
    vec3 hot=vec3(1.22,.35,.042),cold=vec3(.035,.79,1.13);
    vec3 accent=mix(hot,cold,smoothstep(-.26,.26,q.x));
    vec3 col=vec3(.008,.012,.033)+accent*.67*beam(sqrt(r2),.11);
    for(int i=1;i>=0;i--){
        float layer=float(i);
        float tube=1.54+.66*layer+.09*kick+.058*M;
        float z=(sqrt(b*b+r2*(tube*tube-dot(eye,eye)))-b)/r2;
        if(z>54.)continue;
        vec2 at=(eye+v*z)/tube;
        float a=atan(at.y,at.x+.00001);
        float run=z+.91*RUSH+.29*GLIDE+3.*layer;
        float pulse=beam(z-1.21-AGE*7.2,.87)*(.36+.46*B);
        float turnAngle=2.7*layer+.49*sin(.53*run+.47*T)+.14*sin(2.*a-.53*T)+.043*STRIKE;
        turnAngle+=.13*dive*side+.091*pulse*cos(2.*a-.67*T);
        turnAngle+=.26*pull*sin(2.*a+.23*run)+.23*NWBREAK*cos(.31*z+.57*T);
        float theta=(a+turnAngle)*14./TAU;
        float path=.87*run+.19*sin(2.*a+.67*T)+.29*push*sin(run*.84-T)+.14*pulse;
        float loose=unravel*(.67+.33*sin(1.39*z+2.*a-.71*T));
        vec2 grid=vec2(theta+path,theta-path);
        grid+=vec2(1.,-.81)*loose*sin(.92*z+.84*SHIMMER+3.*a);
        vec2 dist=abs(fract(grid)-.5);
        float radius=.312+.042*kick+.031*M-.083*pulse;
        radius=clamp(radius+.064*pull-.19*loose-.081*NWBREAK,.104,.45);
        float aa=clamp(pixel()*(1.4+.52*z*z),.005,.35);
        vec2 opacity=1.-smoothstep(vec2(radius-.51*aa),vec2(radius+.51*aa),dist);
        opacity.y*=1.-loose*.83*(1.-layer);
        float top=mod(floor(grid.x)+floor(grid.y),2.);
        float light=sin(2.*a+.32*run+T*.43);
        float loft=.054*cos(PI*(grid.x+grid.y));
        grid+=vec2(loft,-loft)*(.59+.41*light)*(1.-smoothstep(.18,.49,max(dist.x,dist.y)));
        vec3 warp=yarn(grid,0.,radius,light,z,aa),weft=yarn(grid.yx,1.,radius,-light,z,aa);
        float shadow=.18+.82*smoothstep(radius-.061,.51,mix(dist.x,dist.y,top));
        float fog=1.-smoothstep(6.,25.,z);
        float shade=(.63+.37*sat(dot(normalize(v),at)))*(.91-.57*layer);
        vec3 fire=accent*.23*pulse*(.51+kick);
        // Fine contrasting threads dive under one another at each crossing.
        float detail=(1.-smoothstep(.051,.154,aa))*(.36+.38*M+.72*pulse);
        vec3 silk=opal(.084*run+.23*layer+.11*light)*detail;
        warp+=silk*plait(grid.y,2.*grid.x,SHIMMER);
        weft+=silk.brg*plait(grid.x,2.*grid.y,-SHIMMER);
        col=mix(col,(mix(weft,warp,top)*shadow+fire)*shade,mix(opacity.y,opacity.x,top)*fog);
        col=mix(col,(mix(warp,weft,top)+fire)*shade,mix(opacity.x,opacity.y,top)*fog);
    }
    // A gilded shuttle casts a moving shadow across the crossing threads.
    float shuttle=.57*SHIMMER+.19*DRIVE;
    for(int j=0;j<3;j++){
        float n=float(j)+1.-fract(shuttle/3.);
        float z=.66+3.*n;
        float angle=1.93*float(j)+.81*T+.27*DRIVE+.51*side;
        angle+=1.93*floor(shuttle/3.);
        vec2 axis=vec2(cos(angle),sin(angle));
        vec2 where=eye+v*z-axis*(.92+.14*sin(.72*T+n));
        float rad=.092+.053*H+.039*S+.073*unravel;
        vec2 pos=turn(-angle)*where/vec2(rad,1.61*rad);
        float d=length(pos),fade=smoothstep(.79,2.,z)*(1.-smoothstep(7.,9.6,z));
        float face=sqrt(max(.0,1.-d*d));
        float l=sat(.52*face-.51*pos.x+.62*pos.y);
        vec3 bead=mix(accent,vec3(1.47,.91,.43),.54)*(.12+.91*l);
        bead+=vec3(1.61,1.33,1.09)*beam(l-.93,.047)*(.38+.76*H+.49*S);
        bead+=accent*beam(pos.y,.12)*.67;
        col*=1.-.49*beam(length(pos-vec2(.74,-.49)),.77)*fade;
        col=mix(col,bead,(1.-smoothstep(.91,1.04,d))*fade);
        col+=vec3(1.27,.74,.31)*beam(d-1.,.067)*fade;
    }
    // A gold heddle travels around a continuous figure eight. One branch crosses in front.
    float size=1.47*focus+.23;
    vec2 local=q/vec2(size,.77+.31*focus);
    float weave=(.21+.77*pull+.49*unravel)*(1.-.63*NWBREAK);
    float x=local.x;
    float h=local.y;
    float x2=x*x;
    float dist=h*h-x2*(1.-x2);
    float sdf=dist/max(.067,length(vec2(4.*x*x2-2.*x,2.*h)));
    float depth=.5+.5*clamp(2.6*x*h,-1.,1.);
    float rim=.014+.017*depth;
    vec3 wire=mix(vec3(1.27,.53,.09),vec3(.27,.91,1.24),depth);
    col*=1.-.48*weave*beam(sdf-.019,rim*1.69);
    col+=wire*weave*(.27*beam(sdf,.064)+.91*beam(abs(sdf)-rim,.006));
    float phase=.76*GLIDE+.33*SHIMMER;
    vec2 pos=vec2(sin(phase),.5*sin(2.*phase));
    vec2 tangent=normalize(vec2(cos(phase),cos(2.*phase)));
    vec2 rel=local-pos;
    vec2 shuttlePos=vec2(dot(rel,tangent),dot(rel,vec2(-tangent.y,tangent.x)));
    shuttlePos/=vec2(.14+.13*pull,.057+.027*NWTONE);
    float shell=length(shuttlePos);
    float crown=sqrt(max(.0,1.-shell*shell));
    vec3 metal=vec3(1.41,.71,.24)*(.18+.81*crown);
    metal+=vec3(1.47,1.23,.74)*beam(shuttlePos.y-.41,.17);
    metal*=1.-.86*beam(length(shuttlePos-vec2(.53,.0)),.27);
    col=mix(col,metal,sat(weave+.13)*(1.-smoothstep(.91,1.04,shell)));
    return col+accent*beam(sqrt(r2),.054+.017*kick)*(.71+.54*H)+.17*accent*beam(q.x,.017);
}
`,
        // 47. Disco Ball
        `// Mirrored dance hall. The floor reflects the spinning heads with the same facet normals.
// Closest point on a sweeping spotlight. The expanding cone shares the camera and reflection rays.
vec3 spot(vec3 origin,vec3 axis,vec3 rd,vec3 dye,float power){
    float b=dot(axis,rd);
    float along=clamp((b*dot(rd,origin)-dot(axis,origin))/max(.001,1.-b*b),.0,6.);
    vec3 at=origin+axis*along;
    float depth=dot(at,rd);
    float dist=length(at-rd*depth);
    float width=.026+along*(.029+.022*M);
    float fan=beam(dist,width)*(1.-smoothstep(3.,6.,along));
    float shaft=beam(dist,width*.23);
    float bulb=beam(length(origin-rd*dot(origin,rd)),.076);
    return (dye*(.21+.33*power+.51*shaft)*fan+vec3(1.29,1.07,.93)*bulb)*smoothstep(.0,.61,depth);
}
vec3 paint(vec2 p){
    vec3 pink=vec3(1.28,.022,.291),blue=vec3(.013,.51,1.24),gold=vec3(1.41,.72,.11);
    vec3 white=vec3(1.23,1.32,1.49);
    float kick=.62*B+.38*K,travel=.233*DRIVE+.082*T;
    float swing=.5-.5*cos(.5*PI*BEAT);
    float lift=NWBUILD*(1.-.74*NWDROP);
    float split=smoothstep(.01,.89,NWDROP);
    float staccato=.51*M+.32*STRIKE+.17*band(.42);
    vec2 q=turn(.193*sin(.47*T)+.031*V*swing)*p/(1.61+.12*sin(.37*T));
    float height=.74+.134*cos(.83*T)+.037*kick;
    q.y+=.06+.048*sin(.5*T);
    vec3 eye=vec3(.39*sin(.63*T),height,0.);
    float floorZ=q.y<0.?-height/q.y:1e3;
    vec3 rd=normalize(vec3(q.x-.18*eye.x+.148*sin(PI*travel),abs(q.y),1.));
    if(q.y<0.)eye.y=-height;
    vec2 uv=rd.xy;
    float smoke=fbm(uv*vec2(2.1,4.21)+vec2(.21*T,-.12*T));
    vec3 col=vec3(.014,.004,.049)+mix(pink,blue,sat(.5+uv.x))*sq(smoke)*.44;
    float sweep=.57*sin(.63*DRIVE)+.27;
    col+=mix(pink,blue,sat(.52+uv.x))*beam(abs(uv.x)-.74+(.87-uv.y)*sweep,.063)*smoke*(.42+M);
    col+=white*stars(uv+.017*SHIMMER,18.)*(.28+.64*H);
    float best=1e3;
    vec3 norm=vec3(0.),center=vec3(0.);
    float row=0.,pole=0.,aperture=0.;
    for(int i=4;i>=0;i--){
        float n=floor(travel)+float(i),z=(n-travel)*4.31;
        if(z< -1.14)continue;
        float side=1.-2.*mod(n,2.),seed=hash(vec2(n,2.2));
        float amp=past(.13+.7*seed,.053*max(z,0.));
        float launch=beam(z-AGE*17.,1.84)*(.29+.71*B);
        float arc=.61*cos(.68*T+n)+.17*sin(.31*DRIVE+n)+.13*staccato;
        float gap=.12*lift+.46*split*(.81+.19*cos(n*2.13+1.11*DRIVE));
        arc+=.43*NWBREAK-.36*lift;
        vec3 c=vec3(side*(1.07+arc),2.08+.086*sin(.62*T+n)+.14*kick+.36*launch+.17*arc*arc,z);
        float radius=.79+.16*seed+.096*kick+.084*amp;
        c.y+=gap*.73;
        vec3 ray=c-eye;
        float t=dot(ray,rd);
        if(t<0.)continue;
        vec3 v=rd*t-ray;
        float d=length(v)-radius;
        float a=atan(v.y,v.x+.000001);
        float fade=(1.-smoothstep(10.,17.1,z))*smoothstep(-1.14,-.26,z);
        if(z>.01&&z<11.){
            float sweep=.64*sin(.57*DRIVE+1.21*n)+.39*staccato-.39*lift+.29*split;
            vec3 org=vec3(side*2.84,3.14,z)-eye;
            vec3 axis=normalize(vec3(-side*(.79+sweep),-1.,-.18+.41*sin(.67*T+n)));
            vec3 beamCol=mix(pink,blue,.5+.49*sin(.69*T+1.32*n));
            vec3 shaft=spot(org,axis,rd,beamCol,amp+launch);
            axis.xz=turn(side*(.26+.21*swing*V+.44*split))*axis.xz;
            shaft+=spot(org,axis,rd,mix(beamCol,gold,.49),.67*amp);
            col+=shaft*(.31+smoke)*smoothstep(.16,1.,z)*(1.-smoothstep(7.,11.,z));
        }
        float flash=beam(1.-cos(17.*a+.71*DRIVE*side+.53*sin(4.*a+T)),.053+.077*staccato);
        float chasing=sq(.54+.46*cos(5.*a-.71*T+n));
        vec3 tint=mix(pink,blue,.5+.48*sin(a*3.+n+.53*T));
        col+=tint*fade*beam(d,.81)*(.21+.73*flash*chasing)*(smoke+.34+STRIKE);
        col+=white*beam(d,.019)*fade*(.26+.33*H);
        if(rd.y*max(.0,z)+eye.y>c.y)col+=blue*fade*.36*beam(eye.x+rd.x*z/max(rd.z,.01)-c.x,.01);
        // The two mirror shells separate along a tilted shaft. The core is visible between them.
        if(d<gap){
            vec3 axis=normalize(vec3(.49*sin(T*.47+n),1.,.17*cos(.34*T+n)));
            for(int j=0;j<2;j++){
                float halfSign=float(j)*2.-1.;
                vec3 ball=ray+axis*(halfSign*gap);
                float axial=dot(ball,rd);
                vec3 sideRay=rd*axial-ball;
                float depth=radius*radius-dot(sideRay,sideRay);
                if(depth<=.0)continue;
                float dist=axial-sqrt(depth);
                vec3 point=(rd*dist-ball)/radius;
                if(dist>0.&&dist<best&&halfSign*dot(point,axis)>=0.){
                    best=dist;norm=point;center=c;row=n;pole=halfSign;aperture=gap;
                }
            }
            float rotor=length(v)/radius;
            if(gap>.001&&rotor<1.){
                float field=beam(dot(v,axis),gap*.81);
                float core=beam(rotor,.21+.081*NWTONE);
                float rays=beam(sin(11.*a+.67*SHIMMER),.19)*beam(rotor-.48,.27);
                float band=beam(rotor-.49-.12*amp,.026);
                vec3 lamp=mix(pink,gold,.49+.42*sin(3.*a+.73*DRIVE));
                col+=fade*field*(lamp*(.32+.47*rays+.71*band)+white*core*.91);
                // The inner rotor carries a second set of mirrors behind the opening.
                float rotorSize=gap*.69;
                if(rotorSize>.047&&length(v)<rotorSize){
                    float hit=t-sqrt(max(.0,sq(rotorSize)-dot(v,v)));
                    if(hit>.0&&hit<best){
                        best=hit;norm=(rd*hit-ray)/rotorSize;
                        center=c;row=n;pole=0.;aperture=gap;
                    }
                }
            }
        }
    }
    if(best<1e3){
        float tilt=.32*sin(.41*T+row)+.18+.094*staccato;
        vec3 n=norm;
        n.yz=turn(tilt)*n.yz;
        float spin=(pole==0.?-.87*SHIMMER:.52*DRIVE)+.67*row+.079*V*swing+pole*aperture*2.43;
        float y=asin(clamp(n.y,-1.,1.))*19./PI;
        float phi=(floor(y)+.5)*PI/19.;
        float count=max(4.,floor(38.*cos(phi)+.5));
        float x=(atan(n.x,-n.z+.000001)+spin)*count/TAU;
        vec2 cell=fract(vec2(x,y))-.5;
        float seed=hash(vec2(mod(floor(x),count),floor(y)));
        float amp=past(seed,.43*(1.+norm.y));
        float lon=(floor(x)+.5)*TAU/count-spin;
        vec3 facet=vec3(sin(lon)*cos(phi),sin(phi),-cos(lon)*cos(phi));
        facet.yz=turn(-tilt)*facet.yz;
        float ridge=beam(fract(.21*y-.49*SHIMMER+row)-.5,.12);
        facet.xz=turn((seed-.5)*(.023+.18*ridge*amp+.051*S))*facet.xz;
        vec3 light=reflect(rd,facet);
        float lr=light.x+.51*light.z+.31*sin(.74*T);
        float ud=light.y-.32*light.x+.47*cos(.63*T);
        float edgeD=max(abs(cell.x),abs(cell.y));
        float seam=1.-smoothstep(.398-.036*ridge,.487,edgeD);
        vec3 mirror=mix(vec3(.016,.019,.064),blue*.29,.5+.5*light.y);
        mirror+=pink*beam(ud-.44,.17)+blue*beam(lr-.36,.19)+gold*beam(ud+lr*.74+.39,.136);
        mirror+=white*(1.17*beam(light.y-.11-.24*M,.057)+1.65*beam(ud+.51,.21)*beam(lr+.58,.37));
        mirror*=.19+.62*seed+.84*amp+.34*STRIKE;
        mirror+=gold*ridge*beam(light.x-.17*sin(T),.21)*(.24+.69*H+S);
        mirror+=blue*beam(ud-.31*lr,.083)*sq(.54+.46*cos(18.*lr+1.43*T))*(.34+M);
        // Prismatic moving stripes from the ceiling lights in individual mirrors.
        float scan=etch(1.61*lr+.43*ud-.26*SHIMMER,.106);
        mirror+=opal(.24*lr+.23*ud+.31*seed)*scan*(.26+.74*amp+.52*S)*beam(cell.x-.43*cell.y,.29);
        mirror*=.06+.94*seam;
        mirror+=white*beam(edgeD-.413,.038)*(.11+.31*sat(cell.y-cell.x));
        float shine=pow(sat(.5+.5*cos(seed*17.+1.62*SHIMMER)),15.);
        mirror+=white*shine*beam(length(cell+.27),.141)*(.43+1.55*H+2.11*S);
        float rim=pow(sat(1.+dot(norm,rd)),3.);
        vec3 ball=mirror*(.91-.41*rim)+rim*mix(pink,blue,.5+.47*norm.x);
        if(pole==0.)ball+=opal(.31*norm.y+.17*SHIMMER)*(.38+.71*rim)*(.71+.89*seam);
        for(int i=0;i<3;i++){
            float a=float(i)*2.094+.63*sin(T*.86+float(i));
            vec2 star=norm.xy-.59*vec2(cos(a),sin(a));
            ball+=white*(beam(star.x,.009)+beam(star.y,.009))*beam(length(star),.159)*(.76+S);
        }
        col=mix(col,ball,(1.-smoothstep(8.,16.,center.z))*smoothstep(-1.14,-.41,center.z));
    }
    if(q.y<0.){
        vec2 floorPos=vec2(eye.x+floorZ*rd.x/rd.z,floorZ);
        float shock=beam(length(floorPos)-1.61-(1.-NWDROP)*9.,.63)*split;
        floorPos=turn(.27*shock+.091*lift*cos(.97*length(floorPos)+T*.57))*floorPos;
        float push=beam(length(floorPos)-1.11-AGE*13.61,.43+.053*floorZ)*(.41+.59*B);
        vec2 uv2=(floorPos*(1.-.081*push)+vec2(.0,travel*4.31))*1.42;
        vec2 cell=abs(fract(uv2)-.5);
        vec2 id=floor(uv2);
        float seed=hash(id),edgeD=max(cell.x,cell.y);
        float amp=past(seed,floorZ*.069);
        vec3 dye=mix(blue,pink,.5+.49*cos(.69*id.x+.39*id.y+.73*T));
        dye=mix(dye,gold,smoothstep(.76,.98,seed));
        float power=pow(.5+.5*sin(seed*14.+1.72*T+.6*id.y),3.)*(.21+.61*amp+.27*kick);
        float rim=beam(edgeD-.416,.029);
        float chase=beam(fract(.113*id.x+.17*id.y-.44*DRIVE)-.5,.147);
        vec3 tile=dye*(.033+power+.54*push+.16*chase)*(1.-smoothstep(.42,.48,edgeD));
        tile+=mix(dye,white,.48)*rim*(.08+.17*push+.23*chase)*sat(.5+fract(uv2.y)-fract(uv2.x));
        tile+=dye*beam(edgeD-.47,.017)*(.18+.31*H);
        tile+=mix(gold,white,.34)*shock*(.13+.61*rim);
        float sequins=etch(.24*length(id)-.4*SHIMMER,.21);
        tile+=opal(.42*seed+.063*length(id))*sequins*beam(edgeD-.32,.029)*(.44+.76*push+.51*H);
        col=mix(col,tile+col*(.49+.27*amp),1.-smoothstep(4.,18.,floorZ));
    }
    return col;
}
`,
        // 48. Lotus Engine
        `// A clockwork flower opens in successive whorls. Each blade has a hinged root, a curved back and a gold spine.
vec3 paint(vec2 p){
    vec3 ruby=vec3(1.21,.021,.116),jade=vec3(.013,.69,.59);
    vec3 brass=vec3(1.37,.58,.094),pearl=vec3(1.59,1.21,.68);
    float beat=.57*B+.43*K,travel=.72*DRIVE+.22*T;
    float accent=.51*M+.27*STRIKE+.22*band(.39);
    float ratchet=.5-.5*cos(.5*PI*BEAT);
    float close=NWBUILD*(1.-NWDROP);
    float bloom=smoothstep(.03,.9,NWDROP);
    vec2 view=turn(.29*sin(.37*T)+.043*V*ratchet)*p/(1.59+.21*sin(.29*T));
    vec2 eye=.17*vec2(sin(.73*T),cos(.54*T));
    view-=eye*.28;
    float r=length(view),angle=atan(view.y,view.x+.00001);
    vec3 col=vec3(.022,.004,.018)+brass*beam(r,.19)*.42;
    col+=pearl*beam(r,.047+.015*beat)*(1.51+M);
    col+=brass*beam(sin(9.*angle+.37*T),.091)*beam(r,.23)*(.34+.52*H);
    for(int i=7;i>=0;i--){
        float n=floor(travel)+float(i),z=(n-travel+.38)*1.62;
        float odd=mod(n,2.),side=odd*2.-1.;
        vec2 offset=eye+.13*vec2(cos(n*.87-.52*T),sin(n*1.13+.57*T));
        float seed=hash(vec2(n,1.47));
        float count=8.+2.*mod(n,4.);
        float opening=beam(z-AGE*12.,1.49)*(.34+.66*B);
        float order=.5+.5*cos(1.71*n+.61*GLIDE+NWDROP*4.6);
        float furl=close*(.67+.33*order);
        float spread=bloom*(.51+.49*order);
        float spin=.71*n+side*(.21*DRIVE+.22*sin(.62*T+.73*n)+.091*V*ratchet+.39*furl-.47*spread);
        float fade=(1.-smoothstep(7.,11.8,z))*smoothstep(.0,.23,z);
        float hinge=.83+.14*cos(.73*T+.83*n)+.16*beat+.23*opening-.16*furl+.29*spread;
        float span=1.49+.49*seed+.31*accent-.27*NWBREAK+.32*spread;
        float tilt=.57+.29*sin(.64*T+.89*n)+.29*beat+.28*opening+.55*furl-.22*spread;
        if(z<=0.)continue;
        // A crown of articulated stamens curls across the iris, then retracts between the petals.
        if(z>1.41&&z<7.9){
            vec2 base=offset+view*(z-.23-.29*furl);
            float radius=length(base);
            float socket=.71*furl+.24*NWBREAK+.14*(1.-spread);
            float extent=hinge*(1.-.69*socket);
            float along=sat((hinge-radius)/max(.01,hinge-extent));
            float curl=side*(.21+.43*furl)*along*along;
            float phase=atan(base.y,base.x+.00001)+spin+curl+.21*ratchet;
            float lateral=(fract(phase*count/TAU+.5)-.5)*TAU*radius/count;
            float stem=max(abs(lateral)-.016,max(radius-hinge,extent-radius));
            float bud=.044+.047*NWTONE+.021*socket;
            float tip=length(vec2(lateral,radius-extent));
            float layer=fade*smoothstep(1.41,2.21,z)*(1.-smoothstep(5.,7.9,z));
            vec3 metal=brass*(.46+.41*cos(7.*along+.61*SHIMMER));
            col=mix(col,metal,(1.-smoothstep(.0,.016,stem))*layer);
            float crown=sqrt(max(.0,1.-sq(tip/bud)));
            vec3 pollen=opal(.21*n+.11*along)*(.19+.94*crown)+pearl*beam(tip-bud,.013);
            col=mix(col,pollen,layer*(1.-smoothstep(bud-.013,bud+.013,tip)));
        }
        if(length(offset+view*z)<hinge-.32)continue;
        vec2 plate=offset+view*(z+.081);
        float rotor=atan(plate.y,plate.x+.00001)+spin-side*(.21*DRIVE+.18*V*ratchet);
        float gear=length(plate)-hinge;
        float teeth=.043*smoothstep(-.27,.27,cos(4.*count*rotor));
        float aa=clamp(pixel()*.41*z,.003,.033);
        float trim=abs(gear)-.087-teeth;
        float axle=beam(gear+.173,.016)*(.42+.35*cos(rotor*count*2.));
        float pin=length(vec2(gear+.17,sin(rotor*count)*.17));
        float cap=.042+.011*H+.014*S;
        float jewel=sqrt(max(.0,1.-sq(pin/cap)));
        vec3 stone=mix(jade,ruby,odd)*(.31+1.32*jewel);
        stone+=pearl*beam(pin-.77*cap,.007)*(.43+H+S);
        col+=brass*axle*fade;
        col=mix(col,stone,fade*(1.-smoothstep(cap-aa,cap+aa,pin)));
        vec3 ring=vec3(.057,.012,.032)+brass*(.19+.23*cos(3.*rotor+.43*T));
        ring+=pearl*(.57*beam(trim+.039,.014)+.35*beam(gear-.046,.008));
        ring*=.49+.51*sq(cos(2.*count*rotor));
        ring+=brass*beam(gear+.059,.011)*(.31+.53*opening);
        ring+=jade*beam(sin(count*rotor),.21)*beam(gear,.043)*(.64+H+.73*S);
        col=mix(col,ring,fade*(1.-smoothstep(-aa,aa,trim)));
        col+=brass*beam(trim,.012)*fade*(.51+.53*H);
        // Solve the folded radial surface in depth, then rotate the sector with its curl.
        float u=sat((length(offset+view*z)-hinge)/(span+length(view)*tilt));
        float height=0.;
        vec2 pos=vec2(0.);
        for(int j=0;j<2;j++){
            height=tilt*u+.19*sin(PI*u);
            pos=offset+view*(z-height);
            float slope=tilt+.19*PI*cos(PI*u);
            float error=length(pos)-hinge-span*u;
            u=sat(u+error/max(.31,span+dot(normalize(pos+.00001),view)*slope));
        }
        height=tilt*u+.19*sin(PI*u);
        if(z<height)continue;
        pos=offset+view*(z-height);
        float x=(length(pos)-hinge)/span;
        if(x<-.093||x>1.17)continue;
        float twist=side*(.36+.26*sin(.42*T+.63*n)+.18*accent+.12*opening+.47*furl-.28*spread);
        float a=atan(pos.y,pos.x+.00001)+spin+twist*x;
        float coord=a*count/TAU;
        float slot=mod(floor(coord+.5),count);
        float h=hash(vec2(slot,n));
        float amp=past(.12+.71*h,.079*z);
        x/=.91+.126*amp+.056*STRIKE;
        float y=(fract(coord+.5)-.5)*2.;
        float arch=sin(PI*sat(x));
        float width=sqrt(max(.0,arch))*(.64+.17*x+.16*amp+.07*accent-.18*NWBREAK);
        // The outer part of each blade unzips into two curled lobes.
        float cleft=spread*smoothstep(.27,.81,x);
        float twin=(abs(y)-.46*cleft)/max(.39,1.-.61*cleft);
        y=mix(y,sign(y)*twin,smoothstep(.0,.62,cleft));
        float wide=length(pos)*PI/count;
        float d=max((abs(y)-width)*wide,max(-x,x-1.)*span);
        float f=clamp(y/max(.061,width),-1.,1.);
        float roof=sqrt(max(.0,1.-f*f));
        float vein=23.*f+.81*sin(11.*x)+6.*x;
        float rib=sin(vein);
        float cord=abs(f)-.47-.14*cos(6.*x+.31*T);
        float foil=beam(cord,.034)*sq(arch)*(.43+.52*H+.64*S);
        float lace=beam(cos(7.*vein),.29)*(1.-smoothstep(.003,.029,aa));
        float groove=beam(sin(11.*f+side*4.2*x),.106);
        float slope=(tilt+.19*PI*cos(PI*x))/span;
        vec3 normal=normalize(vec3(slope,f*.76,.43+roof*.79));
        vec2 local=turn(spin+twist*x-a)*view;
        vec3 refl=reflect(normalize(vec3(local,1.)),normal);
        float lamp=sin(2.*a+.53*T);
        float light=sat(.51+.42*refl.y*lamp+.37*refl.x);
        float gloss=beam(refl.y+.37*lamp+.17*refl.z,.167);
        vec3 pigment=mix(jade,ruby,smoothstep(.26,.78,odd+.34*sin(.68*n+T*.42+.91*x)));
        pigment=mix(pigment,brass,.36*sq(sat(x)));
        vec3 blade=pigment*(.059+.47*light+.31*roof+.067*rib)*(.51+.54*x);
        blade+=pearl*foil*.61+pigment*lace*.11;
        blade*=.48+.49*smoothstep(.0,.47,x)+.16*opening;
        blade+=mix(pigment,pearl,.49)*(gloss*.55+.31*groove+.47*beam(abs(f)-.82,.061))*(.44+.73*amp);
        blade+=pearl*beam(f,.033)*(.39+.46*amp)*arch;
        blade+=pigment*beam(x-fract(.54*SHIMMER-.18*n),.056)*(.29+.61*H+.44*STRIKE)*(.7+.26*rib);
        // Split the ribs into scallops, then sweep light out to the tip.
        float flute=abs(f)-.15*sin(x*31.+.27*n);
        float scale=etch(3.4*flute-2.1*x,.069)*arch*roof;
        float streak=etch(x-.33*SHIMMER+.12*abs(f),.108);
        blade+=opal(.63*x+.14*abs(f)+.16*odd)*scale*(.21+.5*amp+.81*streak)*(1.-smoothstep(.016,.044,aa));
        blade*=.59+.49*roof+.23*side*f;
        float tip=length(vec2((x-.81)*span,f*wide));
        float gem=.082+.023*H+.017*S;
        float depth=sqrt(max(.0,1.-sq(tip/gem)));
        blade=mix(blade,mix(ruby,jade,odd)*(.23+1.31*depth)+pearl*beam(depth-.79,.11),
                  1.-smoothstep(gem-aa,gem+aa,tip));
        blade+=pearl*(.76*beam(tip-gem,.012)+.41*beam(tip,.026))*(.59+H+.71*S);
        col*=1.-.53*beam(d-.024,.056)*fade;
        col=mix(col,blade,fade*(1.-smoothstep(-aa,aa,d)));
        col+=brass*(.61*beam(d,.011)+.16*beam(d,.037))*(.57+M)*fade;
    }
    return col;
}
`
    ];
}
