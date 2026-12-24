// SPDX-License-Identifier: MIT
// One original final scene descriptor: source alpha is ignored, vertex alpha
// supplies both alpha operands. Geometry/filtering are measured separately.
shader_type canvas_item;
render_mode unshaded;
uniform sampler2D source_nearest : filter_nearest, repeat_disable;
uniform sampler2D source_linear : filter_linear, repeat_disable;
uniform bool linear_sample = false;
uniform vec2 canvas_size = vec2(1280.0,720.0);
uniform float zoom = 1.0;
uniform float shift_y = 0.0;
uniform float vertex_alpha = 1.0;
uniform bool apply_screen_color = true;
uniform bool enhanced_rendering = false;
global uniform vec3 fb;

void fragment() {
    vec2 pixel=enhanced_rendering ? UV*canvas_size : floor(UV*canvas_size)+vec2(0.5);
    vec2 pivot=canvas_size*0.5;
    vec2 source=(pixel-vec2(0.0,shift_y)-pivot)/zoom+pivot;
    if(zoom<=0.0 || any(lessThan(source,vec2(0.0))) ||
            any(greaterThanEqual(source,canvas_size))) {
        COLOR=vec4(0.0);
    } else {
        vec2 uv=source/canvas_size;
        vec3 rgb=linear_sample?texture(source_linear,uv).rgb:texture(source_nearest,uv).rgb;
        if(apply_screen_color) {
            vec3 value=floor(clamp(fb,vec3(0.0),vec3(1.0))*255.0+vec3(0.5));
            vec3 diffuse=min(value*2.0,vec3(255.0))/255.0;
            vec3 specular=clamp(value*2.0-vec3(256.0),vec3(0.0),vec3(255.0))/255.0;
            rgb=clamp(rgb*diffuse+specular,vec3(0.0),vec3(1.0));
        }
        COLOR=vec4(rgb,vertex_alpha*vertex_alpha);
    }
}
