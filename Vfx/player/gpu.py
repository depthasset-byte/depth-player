"""GPU preview only; exports retain the independently tested CPU reference.

The GL context and its resources belong to exactly one persistent thread.
Source textures use a bounded LRU with file-version keys supplied by Decoder.
"""
from __future__ import annotations

import queue
import threading
from collections import OrderedDict
from concurrent.futures import Future
from pathlib import Path

import moderngl
import numpy as np

from .media import rgb_channels
from .render import CubeLUT

VERTEX = '''#version 330
void main() {
    vec2 p = vec2((gl_VertexID << 1) & 2, gl_VertexID & 2);
    gl_Position = vec4(p * 2.0 - 1.0, 0.0, 1.0);
}
'''

LAYER_FRAGMENT = '''#version 330
uniform sampler2D bottom_tex;
uniform sampler2D source_tex;
uniform sampler3D lut_tex;
uniform vec2 canvas_size, image_size, origin, draw_size;
uniform vec4 crop;
uniform bool flip_x, flip_y, linear_input, premultiplied, lut_enabled;
uniform float opacity, exposure, gain, lift, gamma_value, contrast, saturation;
uniform int blend_mode;
uniform vec3 lut_min, lut_max;
uniform float lut_size;
out vec4 color;
vec3 linearize(vec3 x) {
    return mix(pow(max((x + .055) / 1.055, vec3(0)), vec3(2.4)), x / 12.92, lessThanEqual(x, vec3(.04045)));
}
vec3 apply_lut(vec3 rgb) {
    vec3 at=clamp((rgb-lut_min)/(lut_max-lut_min),0.0,1.0)*(lut_size-1.0);
    ivec3 lo=ivec3(floor(at)), hi=min(lo+1,ivec3(int(lut_size)-1));
    vec3 w=at-vec3(lo);
    // Fixed-function filtering may quantize weights. Explicit float mixing
    // keeps the reference trilinear LUT arithmetic instead.
    vec3 c00=mix(texelFetch(lut_tex,ivec3(lo.x,lo.y,lo.z),0).rgb,texelFetch(lut_tex,ivec3(hi.x,lo.y,lo.z),0).rgb,w.x);
    vec3 c10=mix(texelFetch(lut_tex,ivec3(lo.x,hi.y,lo.z),0).rgb,texelFetch(lut_tex,ivec3(hi.x,hi.y,lo.z),0).rgb,w.x);
    vec3 c01=mix(texelFetch(lut_tex,ivec3(lo.x,lo.y,hi.z),0).rgb,texelFetch(lut_tex,ivec3(hi.x,lo.y,hi.z),0).rgb,w.x);
    vec3 c11=mix(texelFetch(lut_tex,ivec3(lo.x,hi.y,hi.z),0).rgb,texelFetch(lut_tex,ivec3(hi.x,hi.y,hi.z),0).rgb,w.x);
    return mix(mix(c00,c10,w.y),mix(c01,c11,w.y),w.z);
}
void main() {
    vec2 p = gl_FragCoord.xy;
    vec4 b = texture(bottom_tex, p / canvas_size);
    vec2 uv = (p - origin) / draw_size;
    if (uv.x < 0.0 || uv.y < 0.0 || uv.x >= 1.0 || uv.y >= 1.0) { color = b; return; }
    if (flip_x) uv.x = 1.0 - uv.x;
    if (flip_y) uv.y = 1.0 - uv.y;
    uv = (crop.xy + uv * crop.zw) / image_size;
    vec4 t = texture(source_tex, uv);
    if (premultiplied) t.rgb = t.a > 1e-8 ? t.rgb / t.a : vec3(0);
    if (!linear_input) t.rgb = linearize(t.rgb);
    if(exposure!=0.0 || gain!=1.0 || lift!=0.0) t.rgb = t.rgb * exp2(exposure) * gain + lift;
    if(gamma_value!=1.0) t.rgb = sign(t.rgb) * pow(abs(t.rgb), vec3(1.0 / gamma_value));
    if(contrast!=1.0) t.rgb = (t.rgb - .18) * contrast + .18;
    if(saturation!=1.0) {float luma = dot(t.rgb, vec3(.2126, .7152, .0722)); t.rgb = vec3(luma) + (t.rgb - luma) * saturation;}
    if (lut_enabled) {
        t.rgb = apply_lut(t.rgb);
    }
    t.a = clamp(t.a * opacity, 0.0, 1.0);
    if(t.a<=0.0) {color=b; return;}
    if(b.a==0.0) {color=vec4(t.a>1e-8?t.rgb:vec3(0),t.a);return;}
    vec3 blended = t.rgb;
    if (blend_mode==1) blended = b.rgb + t.rgb;
    else if (blend_mode==2) blended = b.rgb * t.rgb;
    else if (blend_mode==3) blended = 1.0-(1.0-b.rgb)*(1.0-t.rgb);
    else if (blend_mode==4) blended = abs(b.rgb-t.rgb);
    float a = t.a + b.a * (1.0-t.a);
    vec3 premul = t.a*(1.0-b.a)*t.rgb + t.a*b.a*blended + (1.0-t.a)*b.a*b.rgb;
    color = vec4(a>1e-8 ? premul/a : vec3(0), a);
}
'''

COMPARE_FRAGMENT = '''#version 330
uniform sampler2D a_tex, b_tex;
uniform vec2 base_size;
uniform int mode;
uniform float wipe;
out vec4 color;
void main() {
    vec2 p = gl_FragCoord.xy;
    if (mode==3) {
        color = p.x < base_size.x ? texture(a_tex,p/base_size) : texture(b_tex,(p-vec2(base_size.x,0))/base_size);
        return;
    }
    vec2 uv=p/base_size;
    vec4 a=texture(a_tex,uv), b=texture(b_tex,uv);
    if(mode==0) color=a;
    else if(mode==1) color=b;
    else if(mode==4) color=vec4(abs(a.rgb-b.rgb),1);
    else color=p.x < round(wipe*base_size.x) ? a : b;
}
'''

DISPLAY_FRAGMENT = '''#version 330
uniform sampler2D scene_tex;
uniform vec2 size;
uniform int channel;
uniform bool srgb;
uniform float exposure, gamma_value;
out vec4 color;
float clean(float v) { if(isnan(v)) return 0.0; if(isinf(v)) return v>0.0?65504.0:-65504.0; return v; }
void main() {
    vec4 p=texture(scene_tex,gl_FragCoord.xy/size);
    vec3 c=vec3(clean(p.r),clean(p.g),clean(p.b))*exp2(exposure);
    if(channel==1)c=vec3(c.r);
    else if(channel==2)c=vec3(c.g);
    else if(channel==3)c=vec3(c.b);
    else if(channel==4)c=vec3(p.a);
    else if(channel==5)c=vec3(dot(c,vec3(.2126,.7152,.0722)));
    if(srgb && channel!=4) c=mix(1.055*pow(max(c,vec3(0)),vec3(1.0/2.4))-.055,c*12.92,lessThanEqual(c,vec3(.0031308)));
    c=pow(max(c,vec3(0)),vec3(1.0/gamma_value));
    // Match the CPU reference's round-to-nearest before 8-bit storage.
    color=vec4(floor(clamp(c,0.0,1.0)*255.0+.5)/255.0,1);
}
'''


def fallback_reason(view,layers=()):
    if view.ocio_config:return 'OCIO'
    if view.channel not in {'RGB','R','G','B','A','L'}:return '추가 채널'
    if view.compare in {'가로 와이프','4분할','스테레오 적색·청록'}:return '비교 모드'
    # The CPU reference grades before Pillow's resize filter. Sampling graded
    # source pixels in one shader would change nonlinear filtering results.
    if any(l.visible and (l.scale!=1 or l.pixel_aspect!=1) for l in layers):return '정확한 레이어 리샘플링'
    return ''


def eligible(view,layers=()):
    return not fallback_reason(view,layers)


class GpuBackend:
    """Must only be accessed from its creating thread."""
    def __init__(self, decoder, limit_mb=512):
        self.decoder=decoder
        self.owner=threading.get_ident()
        self.ctx=moderngl.create_standalone_context(require=330)
        self.program=self.ctx.program(vertex_shader=VERTEX,fragment_shader=LAYER_FRAGMENT)
        self.compare_program=self.ctx.program(vertex_shader=VERTEX,fragment_shader=COMPARE_FRAGMENT)
        self.display_program=self.ctx.program(vertex_shader=VERTEX,fragment_shader=DISPLAY_FRAGMENT)
        self.vao=self.ctx.vertex_array(self.program,[])
        self.compare_vao=self.ctx.vertex_array(self.compare_program,[])
        self.display_vao=self.ctx.vertex_array(self.display_program,[])
        self.zero=self.ctx.texture((1,1),4,data=np.zeros(4,np.float32).tobytes(),dtype='f4')
        self.zero.filter=(moderngl.NEAREST,moderngl.NEAREST)
        self.identity=self.ctx.texture3d((2,2,2),3,np.zeros(24,np.float32).tobytes(),dtype='f4')
        self.cache=OrderedDict()
        self.bytes=0
        self.limit=int(limit_mb*1024**2)
        self.hits=0
        self.uploads=0
        self.targets={}
        self.luts={}
        self.transients=[]
        self.current=None
        self.token=None
        self.renderer=self.ctx.info.get('GL_RENDERER','OpenGL')

    def check_thread(self):
        if threading.get_ident()!=self.owner:raise RuntimeError('OpenGL 컨텍스트 소유 스레드가 다릅니다.')

    def target(self,name,size,dtype='f4'):
        old=self.targets.get(name)
        if old and (old[0].size!=size or old[0].dtype!=dtype):
            old[1].release();old[0].release();del self.targets[name];old=None
        if not old:
            tex=self.ctx.texture(size,4 if dtype=='f4' else 3,dtype=dtype)
            tex.filter=(moderngl.NEAREST,moderngl.NEAREST)
            tex.repeat_x=tex.repeat_y=False
            old=(tex,self.ctx.framebuffer(color_attachments=[tex]))
            self.targets[name]=old
        return old

    def texture(self,pixels,group):
        key=(pixels.key or ('array',id(pixels)),group)
        if key in self.cache:
            self.hits+=1;self.cache.move_to_end(key);return self.cache[key][0]
        dtype='f4'
        if pixels.data_window != pixels.display_window:
            data=pixels.in_display_window(rgb_channels(pixels,group))
        elif not group and pixels.names in (['R','G','B'],['R','G','B','A']):
            if pixels.peak in (255,65535) and pixels.raw.dtype in (np.uint8,np.uint16):
                # 정수 원본은 정규화 텍스처로 올린다. 셰이더가 읽는 값은 raw/peak와 같고 전송량은 1/4~1/2이다.
                dtype='f1' if pixels.raw.dtype==np.uint8 else 'nu2'
                data=np.ascontiguousarray(pixels.raw)
            elif pixels.raw.dtype==np.float16:
                # half EXR은 half 텍스처로 올린다. 셰이더가 읽는 값은 float32 변환값과 같다.
                dtype='f2';data=np.ascontiguousarray(pixels.raw)
            else:data=pixels.data
        else:data=rgb_channels(pixels,group)
        if dtype=='f4':data=np.ascontiguousarray(data,np.float32)
        h,w,components=data.shape
        tex=self.ctx.texture((w,h),components,data,dtype=dtype,alignment=1)
        tex.filter=(moderngl.LINEAR,moderngl.LINEAR)
        tex.repeat_x=tex.repeat_y=False
        self.uploads+=1
        size=data.nbytes
        if size>self.limit:self.transients.append(tex)
        else:
            while self.cache and self.bytes+size>self.limit:
                _,(old,amount)=self.cache.popitem(last=False);old.release();self.bytes-=amount
            self.cache[key]=(tex,size);self.bytes+=size
        return tex

    def lut_texture(self,filename):
        path=Path(filename);key=(str(path),path.stat().st_mtime_ns)
        if key not in self.luts:
            value=CubeLUT(path)
            tex=self.ctx.texture3d((value.size,)*3,3,np.ascontiguousarray(value.table).tobytes(),dtype='f4')
            tex.filter=(moderngl.LINEAR,moderngl.LINEAR)
            tex.repeat_x=tex.repeat_y=tex.repeat_z=False
            self.luts[key]=(tex,value)
        return self.luts[key]

    def draw_layer(self,layer,frame,bottom,target,size):
        source_frame=frame-layer.offset
        if not layer.visible or not layer.in_frame<=source_frame<=layer.out_frame:return False
        pixels=self.decoder.get(layer.source,source_frame,layer.part)
        if pixels is None:return False
        h,w=pixels.raw.shape[:2]
        if pixels.display_window is not None:
            _,_,w,h=pixels.display_window
        crop=layer.crop or [0,0,w,h]
        x,y,cw,ch=crop
        if x<0 or y<0 or cw<=0 or ch<=0 or x+cw>w or y+ch>h:raise ValueError('크롭 영역이 이미지 범위를 벗어났습니다.')
        tw,th=max(1,int(cw*layer.scale*layer.pixel_aspect)),max(1,int(ch*layer.scale))
        origin=(int((size[0]-tw)/2+layer.x),int((size[1]-th)/2+layer.y))
        tex=self.texture(pixels,layer.group)
        bottom.use(0);tex.use(1);self.identity.use(2)
        grade=layer.color_correction
        values={'bottom_tex':0,'source_tex':1,'lut_tex':2,'canvas_size':size,'image_size':(w,h),
                'origin':origin,'draw_size':(tw,th),'crop':crop,'flip_x':layer.flip_x,'flip_y':layer.flip_y,
                'linear_input':pixels.linear if layer.input_space=='자동' else layer.input_space=='Linear',
                'premultiplied':layer.premultiplied,'opacity':layer.opacity,'exposure':layer.exposure if grade else 0,
                'gain':layer.gain if grade else 1,'lift':layer.lift if grade else 0,
                'gamma_value':max(.01,layer.gamma) if grade else 1,'contrast':layer.contrast if grade else 1,
                'saturation':layer.saturation if grade else 1,'blend_mode':['normal','add','multiply','screen','difference'].index(layer.blend),
                'lut_enabled':bool(grade and layer.lut),'lut_min':(0,0,0),'lut_max':(1,1,1),'lut_size':2.0}
        if grade and layer.lut:
            lt,lut=self.lut_texture(layer.lut);lt.use(2)
            values.update(lut_min=tuple(lut.low),lut_max=tuple(lut.high),lut_size=float(lut.size))
        for key,value in values.items():self.program[key].value=value
        target[1].use();self.ctx.viewport=(0,0,*size);self.vao.render(vertices=3)
        return True

    def compose(self,layers,frame,view,token=None):
        self.check_thread()
        if not eligible(view,layers):raise ValueError('이 표시 변환은 CPU 참조 경로를 사용해야 합니다.')
        for tex in self.transients:tex.release()
        self.transients.clear()
        size=(layers[0].source.width,layers[0].source.height) if layers else (640,360)
        if view.compare=='합성':
            bottom=self.zero;result=None;index=0
            for layer in layers:
                target=self.target('ping'+str(index),size)
                if self.draw_layer(layer,frame,bottom,target,size):
                    bottom=target[0];result=target;index=1-index
            if result is None:
                result=self.target('ping0',size);result[1].clear(0,0,0,0)
        else:
            def single(index,name):
                target=self.target(name,size)
                if not 0<=index<len(layers) or not self.draw_layer(layers[index],frame,self.zero,target,size):target[1].clear(0,0,0,0)
                return target
            a,b=single(view.a,'a'),single(view.b,'b')
            outsize=(size[0]*2,size[1]) if view.compare=='나란히' else size
            result=self.target('compare',outsize)
            a[0].use(0);b[0].use(1)
            for key,value in {'a_tex':0,'b_tex':1,'base_size':size,'mode':['A만','B만','와이프','나란히','차이'].index(view.compare),'wipe':view.wipe}.items():self.compare_program[key].value=value
            result[1].use();self.ctx.viewport=(0,0,*outsize);self.compare_vao.render(vertices=3)
        self.current=result;self.token=token
        return result

    def preview(self,layers,frame,view,token=None):
        scene=self.compose(layers,frame,view,token)
        size=scene[0].size
        target=self.target('display',size,'f1')
        scene[0].use(0)
        values={'scene_tex':0,'size':size,'channel':['RGB','R','G','B','A','L'].index(view.channel),
                'srgb':view.display=='sRGB','exposure':view.exposure,'gamma_value':max(.01,view.gamma)}
        for key,value in values.items():self.display_program[key].value=value
        target[1].use();self.ctx.viewport=(0,0,*size);self.display_vao.render(vertices=3)
        rgb=np.frombuffer(target[1].read(components=3,alignment=1),np.uint8).reshape(size[1],size[0],3).copy()
        return {'rgb':rgb,'token':token,'renderer':self.renderer,'cache_bytes':self.bytes,'hits':self.hits,'uploads':self.uploads}

    def read_scene(self):
        self.check_thread()
        size=self.current[0].size
        return np.frombuffer(self.current[1].read(components=4,dtype='f4',alignment=1),np.float32).reshape(size[1],size[0],4).copy()

    def pixel(self,x,y,token):
        self.check_thread()
        if self.current is None or token!=self.token:return None
        w,h=self.current[0].size
        if not 0<=x<w or not 0<=y<h:return None
        return np.frombuffer(self.current[1].read(viewport=(x,y,1,1),components=4,dtype='f4',alignment=1),np.float32).copy()

    def clear(self):
        self.check_thread()
        for tex,_ in self.cache.values():tex.release()
        self.cache.clear();self.bytes=0
        for tex,_ in self.luts.values():tex.release()
        self.luts.clear()

    def set_limit(self,limit_mb):
        self.check_thread();self.limit=int(limit_mb*1024**2)
        while self.cache and self.bytes>self.limit:
            _,(tex,amount)=self.cache.popitem(last=False);tex.release();self.bytes-=amount

    def close(self):
        self.check_thread();self.clear()
        for tex,fbo in self.targets.values():fbo.release();tex.release()
        for tex in self.transients:tex.release()
        self.zero.release();self.identity.release()
        self.vao.release();self.compare_vao.release();self.display_vao.release()
        self.program.release();self.compare_program.release();self.display_program.release();self.ctx.release()


class GpuService:
    def __init__(self,decoder,limit_mb=512):
        self.decoder=decoder;self.limit_mb=limit_mb;self.tasks=queue.Queue()
        self.thread=None;self.error=None;self.closed=False
        self.guard=threading.Lock()

    def _run(self):
        backend=None
        try:
            try:backend=GpuBackend(self.decoder,self.limit_mb)
            except Exception as exc:self.error=str(exc)
            while True:
                entry=self.tasks.get()
                if entry is None:break
                method,args,future=entry
                if not future.set_running_or_notify_cancel():continue
                try:
                    if backend is None:raise RuntimeError('GPU 초기화 실패: '+str(self.error))
                    future.set_result(getattr(backend,method)(*args))
                except Exception as exc:future.set_exception(exc)
        finally:
            if backend is not None:backend.close()

    def call(self,method,*args,timeout=60):
        with self.guard:
            if self.closed:raise RuntimeError('GPU 서비스가 종료되었습니다.')
            if self.thread is None:
                self.thread=threading.Thread(target=self._run,name='DepthPlayer-OpenGL',daemon=True);self.thread.start()
            future=Future();self.tasks.put((method,args,future))
        return future.result(timeout=timeout)

    def close(self):
        with self.guard:
            if self.closed:return
            self.closed=True
            self.tasks.put(None)
        if self.thread:self.thread.join(timeout=10)
