// SPDX-License-Identifier: MIT
// Original descriptor 1033 colors the composed RGB and uses vertex-only alpha.
shader_type canvas_item;
render_mode unshaded, blend_disabled;
global uniform vec3 fb;
void fragment() {
    vec3 value = floor(clamp(fb, vec3(0.0), vec3(1.0))*255.0+vec3(0.5));
    vec3 diffuse = min(value*2.0,vec3(255.0))/255.0;
    vec3 specular = clamp(value*2.0-vec3(256.0),vec3(0.0),vec3(255.0))/255.0;
    COLOR = vec4(clamp(texture(TEXTURE,UV).rgb*diffuse+specular,vec3(0.0),vec3(1.0)),1.0);
}
