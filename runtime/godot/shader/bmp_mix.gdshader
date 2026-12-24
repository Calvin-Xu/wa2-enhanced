// SPDX-License-Identifier: Apache-2.0
// Modified 2026-09-29: measured channel color and independent object opacity.
shader_type canvas_item;
render_mode blend_mix;
global uniform  vec3 fb;
uniform bool apply_screen_color = true;
varying float wa2_object_alpha;
void vertex() {
    wa2_object_alpha = COLOR.a;
}
// Original setter emits independent diffuse and specular channels.
// Quantize the existing normalized uniform to its measured byte input.
vec3 wa2_screen_color(vec3 rgb) {
    vec3 value = floor(clamp(fb, vec3(0.0), vec3(1.0))*255.0+vec3(0.5));
    vec3 diffuse = min(value*2.0, vec3(255.0))/255.0;
    vec3 specular = clamp(value*2.0-vec3(256.0),vec3(0.0),vec3(255.0))/255.0;
    return clamp(rgb*diffuse+specular,vec3(0.0),vec3(1.0));
}
void fragment() {
    vec4 tex_color = texture(TEXTURE, UV);
    vec3 final_color = apply_screen_color ? wa2_screen_color(tex_color.rgb) : tex_color.rgb;
    COLOR = vec4(final_color, tex_color.a*wa2_object_alpha);
}
