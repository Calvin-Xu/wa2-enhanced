// SPDX-License-Identifier: Apache-2.0
// Modified Title startup adapter: Native JP Base Title only.
// Presentation maps integer source corners to the centered mesh and byte alpha.
// Uses controlled bias=0.5; broad ordinary pixel and cadence parity remain OPEN.
// Modified from wa2-godot shader/weather_mode3.gdshader; upstream commit
// 4fc5a89274d9d0dcfcb2e39ead92353ef1422c4c; retain runtime/godot NOTICE.
// Title low600 integer reset sampling, with a native per-reset seed adapter.
// Retains count200 startup:160 field flakes, then40 births at7 logical ticks.
// Original global RNG/seed, exact float operations and draw/cadence parity OPEN.
// No keep_data, age fade, lifetime extension, preprocess or gameplay change.
// Full per-Open lifecycle, live bias and ordinary canvas transfer remain OPEN.
// NOTE: Shader automatically converted from Godot Engine 4.5.1.stable's ParticleProcessMaterial.

shader_type particles;
render_mode disable_velocity;
uniform float speed_x;
uniform float speed_y;
uniform int mask;
uniform bool disable;
uniform int thrbulence;
uniform int large_layer_mode = 0;
const int drift_table[256] =int[256](
		0, 100, 200, 301, 401, 501, 601, 700, 799, 897, 995, 1092, 1189, 1284, 1379, 1474,
		1567, 1659, 1751, 1841, 1930, 2018, 2105, 2191, 2275, 2358, 2439, 2519, 2598, 2675, 2750, 2824,
		2896, 2966, 3034, 3101, 3166, 3229, 3289, 3348, 3405, 3460, 3513, 3563, 3612, 3658, 3702, 3744,
		3784, 3821, 3856, 3889, 3919, 3947, 3973, 3996, 4017, 4035, 4051, 4065, 4076, 4084, 4091, 4094,
		4096, 4094, 4091, 4084, 4076, 4065, 4051, 4035, 4017, 3996, 3973, 3947, 3919, 3889, 3856, 3821,
		3784, 3744, 3702, 3658, 3612, 3563, 3513, 3460, 3405, 3348, 3289, 3229, 3166, 3101, 3034, 2966,
		2896, 2824, 2750, 2675, 2598, 2519, 2439, 2358, 2275, 2191, 2105, 2018, 1930, 1841, 1751, 1659,
		1567, 1474, 1379, 1284, 1189, 1092, 995, 897, 799, 700, 601, 501, 401, 301, 200, 100,
		0,-100,-200,-301,-401,-501,-601,-700,-799,-897,-995,-1092,-1189,-1284,-1379,-1474,
		-1567,-1659,-1751,-1841,-1930,-2018,-2105,-2191,-2275,-2358,-2439,-2519,-2598,-2675,-2750,-2824,
		-2896,-2966,-3034,-3101,-3166,-3229,-3289,-3348,-3405,-3460,-3513,-3563,-3612,-3658,-3702,-3744,
		-3784,-3821,-3856,-3889,-3919,-3947,-3973,-3996,-4017,-4035,-4051,-4065,-4076,-4084,-4091,-4094,
		-4096,-4094,-4091,-4084,-4076,-4065,-4051,-4035,-4017,-3996,-3973,-3947,-3919,-3889,-3856,-3821,
		-3784,-3744,-3702,-3658,-3612,-3563,-3513,-3460,-3405,-3348,-3289,-3229,-3166,-3101,-3034,-2966,
		-2896,-2824,-2750,-2675,-2598,-2519,-2439,-2358,-2275,-2191,-2105,-2018,-1930,-1841,-1751,-1659,
		-1567,-1474,-1379,-1284,-1189,-1092,-995,-897,-799,-700,-601,-501,-401,-301,-200,-100
	   );
// Native per-reset seed adapter; this is not the original thread/global stream.
uint native_seed(uint seed) {
	seed = (seed << 13u) ^ seed;
	return (seed * (seed * seed * 15731u + 789221u) + 1376312589u) & 0x7fffffffu;
}
// Original CRT recurrence/output, evaluated with wrapping uint32 arithmetic.
uint next_rand(inout uint state) {
	state = state * 214013u + 2531011u;
	return (state >> 16u) & 32767u;
}
void reset(uint seed,bool initial_field,inout vec4 custom, inout vec4 userdata1,inout vec4 userdata2,inout vec4 userdata3){
	// Fixed Title domain: normal mode3, mask0x600, extra0, speed0/5.
	// The earlier selector branches overwrite their values but consume RNG calls.
	uint state = native_seed(seed);
	uint selector = next_rand(state) % 32u;
	int discarded = selector == 0u ? 8 : (selector < 3u ? 3 : 0);
	for (int i=0; i<discarded; i++) {
		next_rand(state);
	}
	int depth = 248 + int(next_rand(state) % 8u);
	int distance = 256 - depth;
	uint velocity_modulus = uint(100 * distance);
	float ssx = (float(next_rand(state) % velocity_modulus) / 100.0 + 1.0) * 0.5;
	float ssy = (float(next_rand(state) % velocity_modulus) / 100.0 + 1.0) * 0.5;
	float start_x = float(int(next_rand(state) % uint(4 * (576 - depth))) - 2 * distance);
	float start_y;
	if (initial_field) {
		start_y = float(int(next_rand(state) % uint(4 * (436 - depth))) - 2 * distance);
	} else {
		start_y = float(-int(next_rand(state) % 100u) - 2 * distance);
	}
	userdata2 = vec4(start_x, start_y, 256.0, float(depth));
	userdata1.x = float(next_rand(state) % 256u);
	userdata1.y = float(distance * 8 + 32) / 256.0;
	userdata1.z = 0.0;
	custom.xy = vec2(start_x, start_y); // 坐标
	custom.zw = vec2(ssx, ssy);         // 速度缩放系数 (持久化存储)
	userdata3.y = float((257 - depth) * 4) / 32.0;
}
// Pure parameterized presentation: never quantize or offset simulation state.
// Original corner is integer_xy - bias; centered GL drawing adds S/2 + 0.5.
// With controlled/file-initial bias=0.5 this reduces to integer_xy + S/2.
vec2 title_candidate_center(vec2 simulation_xy, float depth) {
	return vec2(ivec2(simulation_xy)) + vec2(2.0 * (257.0 - depth));
}
float title_candidate_alpha(float depth) {
	return float(8 * (256 - int(depth)) + 32) / 255.0;
}
void start(){
	// clear resets CUSTOM in the pinned GLES/RD kernels. In this fixed low-
	// preset domain both initialized speed factors are strictly positive.
	// Do not read USERDATA as an initialization sentinel on a clear callback.
	if (CUSTOM.z==0.0 && CUSTOM.w==0.0){
		USERDATA1=vec4(0.0);
		USERDATA2=vec4(0.0);
		USERDATA3=vec4(0.0);
		if (INDEX<160u){
			reset(NUMBER + uint(TIME * 100.0),true,CUSTOM,USERDATA1,USERDATA2,USERDATA3);
			USERDATA3.x=1.0;
		}else{
			// Remain GPU-active but visually dormant so logical ticks continue.
			// Positive z/w mark initialization; they are not used until admission.
			CUSTOM=vec4(0.0,0.0,1.0,1.0);
		}
	}
	// Natural lifetime start callbacks preserve both admitted and dormant state.
	if (USERDATA3.x==0.0){
		COLOR.a=0.0;
	}else{
		TRANSFORM[3].xy = CUSTOM.xy;
		TRANSFORM[0].xy = normalize(TRANSFORM[0].xy) * USERDATA3.y;
		TRANSFORM[1].xy = normalize(TRANSFORM[1].xy) * USERDATA3.y;
		COLOR.a=USERDATA1.y;
	}
	// Presentation only; CUSTOM/USERDATA and all simulation decisions unchanged.
	if (USERDATA3.x!=0.0){
		TRANSFORM[3].xy=title_candidate_center(CUSTOM.xy,USERDATA2.w);
		COLOR.a=title_candidate_alpha(USERDATA2.w);
	}
}
void process() {
	// All200 slots must be activated together by Title Explosiveness=1.
	// For slots160..199 this counts logical updates7,14,...,280, not seconds.
	if (USERDATA3.x==0.0){
		USERDATA3.w+=1.0;
		if (USERDATA3.w>=float((INDEX-159u)*7u)){
			reset(NUMBER + uint(TIME * 100.0),false,CUSTOM,USERDATA1,USERDATA2,USERDATA3);
			USERDATA3.x=1.0;
			TRANSFORM[3].xy = CUSTOM.xy;
			TRANSFORM[0].xy = normalize(TRANSFORM[0].xy) * USERDATA3.y;
			TRANSFORM[1].xy = normalize(TRANSFORM[1].xy) * USERDATA3.y;
			COLOR.a=USERDATA1.y;
		}else{
			COLOR.a=0.0;
		}
	}
	// Pending slots skip motion but still reach the engine flags/transform commit.
	if (USERDATA3.x!=0.0){
		uint seed = NUMBER;
	    // 垂直下落，并使用 mod 实现超出屏幕底部后自动回到顶部
		float ssx = CUSTOM.z;
		float ssy = CUSTOM.w;
		float my_speed_x = speed_x * ssx;
		float my_speed_y = speed_y * ssy;
		USERDATA1.x++;
		// 更新 y 坐标 (匀速下落示例)
		float v69;
		float v70;
		float v71;
		bool mask800_flag=((mask&0x800)!=0);
		if (mask800_flag){
			v69=0.000244140625*float(drift_table[(int(USERDATA1.x)+64)%256])*speed_y*ssx;
			v70=(USERDATA2.x-640.0)/(5120.0/((USERDATA2.z+1.0)-USERDATA2.w));
			v71=v69/40.0+my_speed_x/10.0;
		}else{
			v70=0.000244140625*float(drift_table[(int(USERDATA1.x)+64)%256])*speed_y*ssx/40.0;
			v71=my_speed_x/10.0;
		}
		CUSTOM.x += v70+v71;
		CUSTOM.y+=my_speed_y/10.0;
		if(CUSTOM.y>720.0
			|| ((CUSTOM.x<(4.0*USERDATA2.w-1024.0)||CUSTOM.x>(2.0*(896.0-USERDATA2.w)))&&mask800_flag)){
			reset(NUMBER,false,CUSTOM,USERDATA1,USERDATA2,USERDATA3);
			TRANSFORM[3].xy = CUSTOM.xy;
			TRANSFORM[0].xy = normalize(TRANSFORM[0].xy) * USERDATA3.y;
			TRANSFORM[1].xy = normalize(TRANSFORM[1].xy) * USERDATA3.y;
			COLOR.a=USERDATA1.y;
		}
		else if(CUSTOM.x>(2.0*(896.0-USERDATA2.w))&&!mask800_flag){
			CUSTOM.x-=2.0*(896.0-USERDATA2.w);
			TRANSFORM[3].xy = vec2(CUSTOM.x, CUSTOM.y);
		}else if(CUSTOM.x<(4.0*USERDATA2.w-1024.0)&&!mask800_flag){
			CUSTOM.x+=2.0*(896.0-USERDATA2.w);
			TRANSFORM[3].xy = vec2(CUSTOM.x, CUSTOM.y);
		}else{
			TRANSFORM[3].xy = vec2(CUSTOM.x, CUSTOM.y);
		}
	}
	// Presentation only; CUSTOM/USERDATA and all simulation decisions unchanged.
	if (USERDATA3.x!=0.0){
		TRANSFORM[3].xy=title_candidate_center(CUSTOM.xy,USERDATA2.w);
		COLOR.a=title_candidate_alpha(USERDATA2.w);
	}
}
