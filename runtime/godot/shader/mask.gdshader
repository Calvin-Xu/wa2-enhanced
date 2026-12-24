// SPDX-License-Identifier: Apache-2.0
// Modified 2026-09-29: measured channel color and independent object opacity.
shader_type canvas_item;
uniform sampler2D cur_texture;
uniform sampler2D mask_texture;
uniform sampler2D next_texture;
// Original texture dimensions still define geometry; SR is a sampling override.
uniform bool enhanced_rendering = false;
uniform sampler2D enhanced_cur_texture : filter_linear, repeat_disable;
uniform sampler2D enhanced_next_texture : filter_linear, repeat_disable;
uniform bool enhanced_cur_ready = false;
uniform bool enhanced_next_ready = false;
uniform bool enhanced_cur_lanczos = false;
uniform bool enhanced_next_lanczos = false;
uniform vec2 cur_scale=vec2(1.0,1.0);
uniform vec2 cur_offset=vec2(0.0,0.0);
uniform vec2 next_scale=vec2(1.0,1.0);
uniform vec2 next_offset=vec2(0.0,0.0);
uniform float blend:hint_range(0.0, 1.0, 0.01)=0;
uniform float fead_weight:hint_range(0,50)=1;
uniform vec2 canvas_size=vec2(1280,720);
uniform bool center=false;
uniform vec2 cur_pivot=vec2(640.0,360.0);
uniform vec2 next_pivot=vec2(640.0,360.0);
global uniform vec3 fb;
uniform bool apply_screen_color = true;
varying vec2 cur_texture_size;
varying vec2 mask_texture_size;
varying vec2 next_texture_size;
varying float wa2_object_alpha;
void vertex() {
    // Vertex COLOR contains object modulation before texture sampling.
    wa2_object_alpha = COLOR.a;
    // 获取纹理大小，Godot 返回 vec2
    cur_texture_size = vec2(textureSize(cur_texture, 0));
	mask_texture_size = vec2(textureSize(mask_texture, 0));
	next_texture_size = vec2(textureSize(next_texture, 0));
}
// Original setter emits independent diffuse and specular channels.
// Quantize the existing normalized uniform to its measured byte input.
vec3 wa2_screen_color(vec3 rgb) {
    vec3 value = floor(clamp(fb, vec3(0.0), vec3(1.0))*255.0+vec3(0.5));
    vec3 diffuse = min(value*2.0, vec3(255.0))/255.0;
    vec3 specular = clamp(value*2.0-vec3(256.0),vec3(0.0),vec3(255.0))/255.0;
    return clamp(rgb*diffuse+specular,vec3(0.0),vec3(1.0));
}
vec4 fb_color(vec4 tex_color){
    return vec4(wa2_screen_color(tex_color.rgb), tex_color.a);
}
float sinc3(float x) {
    x = abs(x);
    if (x < 0.0001) return 1.0;
    if (x >= 3.0) return 0.0;
    float p = 3.14159265359*x;
    return (sin(p)/p)*(sin(p/3.0)/(p/3.0));
}
vec4 lanczos_art(sampler2D image, vec2 uv) {
    ivec2 dimensions = textureSize(image,0);
    vec2 pixel = uv*vec2(dimensions)-vec2(0.5);
    ivec2 base = ivec2(floor(pixel));
    vec2 fraction = pixel-vec2(base);
    vec4 sum = vec4(0.0); float weight = 0.0;
    // Premultiplied sampling keeps transparent sprite borders from acquiring
    // opaque RGB fringes. Only registered artwork takes this path, never text.
    for(int y=-2;y<=3;y++) {
        float wy=sinc3(float(y)-fraction.y);
        for(int x=-2;x<=3;x++) {
            float w=wy*sinc3(float(x)-fraction.x);
            vec4 p=texelFetch(image,clamp(base+ivec2(x,y),ivec2(0),dimensions-ivec2(1)),0);
            sum+=vec4(p.rgb*p.a,p.a)*w; weight+=w;
        }
    }
    sum/=max(weight,0.00001);
    return vec4(sum.a>0.00001 ? clamp(sum.rgb/sum.a,vec3(0.0),vec3(1.0)) : vec3(0.0),clamp(sum.a,0.0,1.0));
}
vec4 sample_art(sampler2D input_texture,sampler2D enhanced_texture,vec2 uv,bool ready,bool lanczos){
    if(enhanced_rendering && ready) return texture(enhanced_texture,uv);
    if(enhanced_rendering && lanczos) return lanczos_art(input_texture,uv);
    return texture(input_texture,uv);
}
vec4 get_color(sampler2D input_texture,sampler2D enhanced_texture,bool ready,bool lanczos,vec2 input_size,vec2 uv,vec2 scale,vec2 offset,vec2 pivot){
	if(input_size==vec2(4,4)){
		return vec4(0);
	}

    // Measured background body: clip before pivot/scale, preserving source UV.
    // Character centering retains its separate upstream path below.
    if (!center) {
        if (any(equal(scale, vec2(0.0)))) return vec4(0.0);
        vec2 crop=trunc((canvas_size-input_size)*0.5);
        float correction=min(0.0,offset.x+crop.x)*(scale.x-scale.y);
        vec2 pixel=enhanced_rendering ? uv*canvas_size : floor(uv*canvas_size)+vec2(0.5);
        vec2 clipped_start=max(crop,-offset);
        vec2 clipped_end=min(crop+input_size,input_size-offset);
        if (any(lessThanEqual(clipped_end,clipped_start))) return vec4(0.0);
        vec2 start=(clipped_start-pivot)*scale+pivot+vec2(correction,0.0);
        vec2 end=(clipped_end-pivot)*scale+pivot+vec2(correction,0.0);
        // Test coverage in destination space; inverse divisions can put an
        // exactly covered boundary sample just below zero after float rounding.
        if (any(lessThan(pixel,min(start,end))) || any(greaterThanEqual(pixel,max(start,end)))) return vec4(0.0);
        vec2 unscaled=(pixel-vec2(correction,0.0)-pivot)/scale+pivot;
        vec2 source_pixel=unscaled+offset;
        return sample_art(input_texture,enhanced_texture,source_pixel/input_size,ready,lanczos);
    }
	vec2 size=vec2(input_size)/canvas_size;
	vec2 scaled_uv = (uv /scale);
	if(!center){
		offset-=vec2(0,0);
	}else{
		offset-=vec2((canvas_size.x-input_size.x)*0.5,canvas_size.y-input_size.y);
	}

    vec2 bg_offset = ((vec2(1.0)-scale)*0.5/scale)-(offset/canvas_size);
    vec2 centered_uv = (scaled_uv - bg_offset)/size;

	if (centered_uv.x > 1.0 || centered_uv.y > 1.0 || centered_uv.x < 0.0 ||centered_uv.y < 0.0) {
		return vec4(0.0);
	}
	vec4 bg_color=sample_art(input_texture,enhanced_texture,centered_uv,ready,lanczos);
	return bg_color;
}
void fragment() {
	bool finite_weight=!isnan(fead_weight) && !isinf(fead_weight);
	// The data mask is normalized RGBA8. At blend1 and weight>=1 its
	// overlap weight is1; a nonzero incoming alpha also makes the original
	// current-empty branch equal the incoming color. Transparent next keeps
	// the original current RGB even though its resulting alpha is zero.
	if(blend==1.0 && finite_weight && fead_weight>=1.0){
		vec4 next_color=get_color(next_texture,enhanced_next_texture,enhanced_next_ready,enhanced_next_lanczos,next_texture_size,UV,next_scale,next_offset,next_pivot);
		if(next_color.a==0.0) next_color=vec4(0.0);
		if(next_color.a!=0.0){
			COLOR=next_color;
		}else{
			vec4 cur_color=get_color(cur_texture,enhanced_cur_texture,enhanced_cur_ready,enhanced_cur_lanczos,cur_texture_size,UV,cur_scale,cur_offset,cur_pivot);
			COLOR=cur_color.a==0.0 ? next_color*vec4(1.0,1.0,1.0,blend) : cur_color*vec4(1.0,1.0,1.0,1.0-blend);
		}
	}else{
		vec4 cur_color=get_color(cur_texture,enhanced_cur_texture,enhanced_cur_ready,enhanced_cur_lanczos,cur_texture_size,UV,cur_scale,cur_offset,cur_pivot);
		if(cur_color.a==0.0){
			vec4 next_color=get_color(next_texture,enhanced_next_texture,enhanced_next_ready,enhanced_next_lanczos,next_texture_size,UV,next_scale,next_offset,next_pivot);
			if(next_color.a==0.0) next_color=vec4(0.0);
			COLOR=next_color*vec4(1.0,1.0,1.0,blend);
		}else if(blend==0.0 && finite_weight && fead_weight>=0.0){
			// Both original next-alpha branches reduce to this exact RGBA.
			COLOR=cur_color;
		}else{
			vec4 next_color=get_color(next_texture,enhanced_next_texture,enhanced_next_ready,enhanced_next_lanczos,next_texture_size,UV,next_scale,next_offset,next_pivot);
			if(next_color.a==0.0){
				next_color=vec4(0.0);
				COLOR=cur_color*vec4(1.0,1.0,1.0,1.0-blend);
			}else if(fead_weight==0.0 && blend>=0.0 && blend<=1.0){
				COLOR=cur_color;
			}else{
				// Only the actual overlap branch consumes the transition mask.
				vec4 mask_color=texture(mask_texture,UV);
				float result=(blend*2.0-(1.0-mask_color.r))*fead_weight;
				float final=clamp(result,0.0,1.0);
				COLOR=mix(cur_color,next_color,final);
			}
		}
	}
	if (apply_screen_color) COLOR=fb_color(COLOR);
    COLOR.a *= wa2_object_alpha;
}
