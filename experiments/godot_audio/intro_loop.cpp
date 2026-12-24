// Independently authored experimental Godot stream composition. No game code.
// The intro extent is explicit; short decoder output is counted, never hidden.
#include <godot_cpp/godot.hpp>
#include <godot_cpp/classes/audio_frame.hpp>
#include <godot_cpp/classes/audio_server.hpp>
#include <godot_cpp/classes/audio_stream.hpp>
#include <godot_cpp/classes/audio_stream_playback.hpp>
#include <godot_cpp/classes/audio_stream_player.hpp>
#include <godot_cpp/classes/node.hpp>
#include <godot_cpp/classes/os.hpp>
#include <godot_cpp/variant/dictionary.hpp>
#include <godot_cpp/variant/packed_int64_array.hpp>
#include <godot_cpp/variant/utility_functions.hpp>
#include <algorithm>
#include <cmath>
#include <atomic>
#include <cstdio>

using namespace godot;

static bool lifetime_audit=false;
static std::atomic<int> audit_count{0};
static void audit(const char *event, const Object *owner, Ref<RefCounted> a={}, Ref<RefCounted> b={}) {
    if(!lifetime_audit || audit_count.fetch_add(1)>=1024)return;
    // Temporary Ref arguments add one reference; report the preceding count.
    std::fprintf(stderr,"WA2_AUDIO_LIFETIME %s owner=%llu a=%llu ar=%d b=%llu br=%d\n",event,
        owner?(unsigned long long)owner->get_instance_id():0,
        a.is_valid()?(unsigned long long)a->get_instance_id():0,a.is_valid()?a->get_reference_count()-1:0,
        b.is_valid()?(unsigned long long)b->get_instance_id():0,b.is_valid()?b->get_reference_count()-1:0);
}

class WA2IntroLoopPlayback : public AudioStreamPlayback {
    GDCLASS(WA2IntroLoopPlayback, AudioStreamPlayback)
    Ref<AudioStreamPlayback> intro, loop;
    int64_t intro_frames=0;
    std::atomic<int64_t> cursor{0}, shortfall{0};
    double rate=48000;
    std::atomic<bool> active{false}, loop_started{false};
    std::atomic<int> failure{0};
    int priming=0;
protected:
    static void _bind_methods() {
        ClassDB::bind_method(D_METHOD("diagnostics"), &WA2IntroLoopPlayback::diagnostics);
    }
public:
    void configure(Ref<AudioStream> a, Ref<AudioStream> b, int64_t frames, double sample_rate, int prime) {
        intro=a->instantiate_playback();loop=b->instantiate_playback();intro_frames=frames;rate=sample_rate;priming=prime;
        audit("playback_configure",this,intro,loop);
    }
    ~WA2IntroLoopPlayback() {audit("playback_destroy",this,intro,loop);}
    Dictionary diagnostics() const {
        Dictionary d;d["intro_shortfall_frames"]=shortfall.load();d["failure"]=failure.load();
        d["cursor_frames"]=cursor.load();d["loop_started"]=loop_started.load();d["priming_frames"]=priming;return d;
    }
    void _start(double from) override {
        _stop();cursor=0;shortfall=0;failure=0;
        // This diagnostic version deliberately refuses unmeasured seeking.
        if(from!=0 || intro.is_null() || loop.is_null() || intro_frames<=0 ||
           rate!=AudioServer::get_singleton()->get_mix_rate()) {failure=1;return;}
        intro->start();active=true;loop_started=false;
        if(priming && intro->mix_audio(1.0,priming).size()!=priming){failure=5;_stop();}
    }
    void _stop() override {
        audit("playback_stop",this,intro,loop);
        if(intro.is_valid())intro->stop();if(loop.is_valid())loop->stop();active=false;
    }
    bool _is_playing() const override {return active;}
    double _get_playback_position() const override {return cursor.load()/rate;}
    int32_t _get_loop_count() const override {return loop_started?loop->get_loop_count():0;}
    void _seek(double position) override {_start(position);}
    int32_t _mix(AudioFrame *buffer, float scale, int32_t frames) override {
        if(!active)return 0;
        if(scale!=1 || frames<0 || frames>65536){failure=2;_stop();return 0;}
        int written=0;
        while(written<frames) {
            if(!loop_started && cursor>=intro_frames) {
                intro->stop();loop->start();loop_started=true;
                if(priming && loop->mix_audio(1.0,priming).size()!=priming){failure=6;_stop();return written;}
            }
            int count=loop_started?frames-written:std::min<int64_t>(frames-written,intro_frames-cursor.load());
            auto mixed=(loop_started?loop:intro)->mix_audio(scale,count);
            int available=mixed.size();
            if(available>count){failure=3;_stop();return written;}
            for(int i=0;i<available;i++){buffer[written+i].left=mixed[i].x;buffer[written+i].right=mixed[i].y;}
            if(available<count) {
                if(loop_started){failure=4;_stop();return written+available;}
                shortfall+=count-available;
                for(int i=available;i<count;i++)buffer[written+i]={0,0};
            }
            written+=count;cursor+=count;
        }
        return written;
    }
};

class WA2IntroLoopStream : public AudioStream {
    GDCLASS(WA2IntroLoopStream, AudioStream)
    Ref<AudioStream> intro,loop;
    int64_t intro_frames=0;
    int priming=0;
    double rate=48000;
protected:
    static void _bind_methods() {
        ClassDB::bind_method(D_METHOD("configure","intro","loop","intro_frames","sample_rate"), &WA2IntroLoopStream::configure);
        ClassDB::bind_method(D_METHOD("set_priming","frames"), &WA2IntroLoopStream::set_priming);
        ClassDB::bind_static_method("WA2IntroLoopStream",D_METHOD("playback_ids","root"), &WA2IntroLoopStream::playback_ids);
        ClassDB::bind_static_method("WA2IntroLoopStream",D_METHOD("remaining_ids","ids"), &WA2IntroLoopStream::remaining_ids);
    }
public:
    static PackedInt64Array remaining_ids(PackedInt64Array ids) {
        PackedInt64Array result;
        for(int64_t i=0;i<ids.size();i++)if(UtilityFunctions::is_instance_id_valid(ids[i]))result.append(ids[i]);
        return result;
    }
    static PackedInt64Array playback_ids(Node *root) {
        PackedInt64Array result;
        if(!root)return result;
        if(auto player=Object::cast_to<AudioStreamPlayer>(root)) {
            if(player->has_stream_playback()) {
                Ref<AudioStreamPlayback> playback=player->get_stream_playback();
                if(playback.is_valid())result.append(playback->get_instance_id());
            }
        }
        // WMVPlayer owns an INTERNAL_MODE_BACK AudioStreamPlayer child.
        for(int i=0;i<root->get_child_count(true);i++)result.append_array(playback_ids(root->get_child(i,true)));
        return result;
    }
    void configure(Ref<AudioStream> a, Ref<AudioStream> b, int64_t frames, double sample_rate) {
        intro=a;loop=b;intro_frames=frames;rate=sample_rate;
        audit("stream_configure",this,intro,loop);
    }
    ~WA2IntroLoopStream() {audit("stream_destroy",this,intro,loop);}
    void set_priming(int frames) {priming=(frames==2)?2:0;}
    Ref<AudioStreamPlayback> _instantiate_playback() const override {
        if(intro.is_null() || loop.is_null() || intro_frames<=0 || intro_frames>int64_t(rate*3600) ||
           rate!=48000 || (priming!=0 && priming!=2))return {};
        Ref<WA2IntroLoopPlayback> p;p.instantiate();p->configure(intro,loop,intro_frames,rate,priming);return p;
    }
    double _get_length() const override {return 0;}
    bool _has_loop() const override {return true;}
};

static void initialize(ModuleInitializationLevel level) {
    if(level!=MODULE_INITIALIZATION_LEVEL_SCENE)return;
    lifetime_audit=OS::get_singleton()->get_environment("WA2_TRIAL_AUDIO_NATIVE_LIFETIME")=="1";
    ClassDB::register_class<WA2IntroLoopPlayback>();ClassDB::register_class<WA2IntroLoopStream>();
}
static void terminate(ModuleInitializationLevel level) {
    if(level==MODULE_INITIALIZATION_LEVEL_SCENE)audit("extension_terminate",nullptr);
}
extern "C" GDExtensionBool GDE_EXPORT wa2_intro_loop_init(GDExtensionInterfaceGetProcAddress get_proc,
        GDExtensionClassLibraryPtr library,GDExtensionInitialization *initialization) {
    GDExtensionBinding::InitObject init(get_proc,library,initialization);
    init.register_initializer(initialize);init.register_terminator(terminate);
    init.set_minimum_library_initialization_level(MODULE_INITIALIZATION_LEVEL_SCENE);return init.init();
}
