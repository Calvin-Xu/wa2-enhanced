// SPDX-License-Identifier: MIT
// Keep the validated 48 kHz intro/loop boundary in SOURCE frames, and let one
// Godot resampler convert the continuous composition to the actual mixer rate.
// Original streams, PCM, loop extents and the measured two-source-frame decoder
// priming are unchanged. No audio device or AudioServer rate is modified.
#include <godot_cpp/godot.hpp>
#include <godot_cpp/classes/audio_frame.hpp>
#include <godot_cpp/classes/audio_server.hpp>
#include <godot_cpp/classes/audio_stream.hpp>
#include <godot_cpp/classes/audio_stream_playback.hpp>
#include <godot_cpp/classes/audio_stream_playback_resampled.hpp>
#include <godot_cpp/variant/dictionary.hpp>
#include <godot_cpp/variant/utility_functions.hpp>
#include <algorithm>
#include <atomic>
#include <cmath>
#include <limits>

using namespace godot;

namespace {
constexpr float SOURCE_RATE = 48000.0f;
constexpr uint64_t GODOT_FP_LEN = 65536;

// Godot 4.5.1 AudioStreamPlaybackResampled::mix multiplies these two floats
// before promoting to double for division by the mixer rate. Requiring an
// exactly equal float product gives a fixed-point increment of exactly 65536:
// each child emits one ORIGINAL source frame per requested canonical frame.
// A rounded ratio alone is insufficient; search only adjacent float values,
// and refuse a rate that cannot meet the exact condition.
bool child_scale_for(float mix_rate, float speed, float &scale) {
    if (!std::isfinite(mix_rate) || mix_rate <= 0 || speed != 1.0f) return false;
    const float center = mix_rate / SOURCE_RATE;
    float lower = center, upper = center;
    for (int i = 0; i <= 4; ++i) {
        for (float candidate : {lower, upper}) {
            const float numerator = SOURCE_RATE * candidate;
            if (std::isfinite(candidate) && candidate > 0 && numerator == mix_rate &&
                uint64_t((double(numerator) / double(mix_rate)) * double(GODOT_FP_LEN)) == GODOT_FP_LEN) {
                scale = candidate;
                return true;
            }
        }
        lower = std::nextafter(lower, 0.0f);
        upper = std::nextafter(upper, std::numeric_limits<float>::infinity());
    }
    return false;
}

Dictionary output_validation() {
    const float mix_rate = AudioServer::get_singleton()->get_mix_rate();
    const float speed = AudioServer::get_singleton()->get_playback_speed_scale();
    float scale = 0;
    const bool valid = child_scale_for(mix_rate, speed, scale);
    Dictionary result;
    result["valid"] = valid;
    result["mix_rate"] = mix_rate;
    result["source_rate"] = SOURCE_RATE;
    result["playback_speed_scale"] = speed;
    result["child_rate_scale"] = scale;
    result["child_increment"] = valid ? int64_t(GODOT_FP_LEN) : int64_t(0);
    result["reason"] = valid ? "" : "Output rate cannot preserve canonical 48 kHz child frames, or playback speed is not 1";
    return result;
}
} // namespace

// This is the original frame-counted composition in a canonical source-rate
// domain. Only the child mix scale differs at a non-48 kHz output rate. The old
// production 48 kHz extension is retained separately and continues to be used.
class WA2RateCanonicalPlayback : public AudioStreamPlayback {
    GDCLASS(WA2RateCanonicalPlayback, AudioStreamPlayback)
    Ref<AudioStreamPlayback> intro, loop;
    int64_t intro_frames = 0;
    int priming = 0;
    float output_rate = 0, child_rate_scale = 0;
    std::atomic<int64_t> cursor{0}, shortfall{0};
    std::atomic<bool> active{false}, loop_started{false};
    std::atomic<int> failure{0};

    void fail(int code, const char *message) {
        failure = code;
        _stop();
        UtilityFunctions::push_error(message);
    }
    bool output_unchanged() const {
        auto server = AudioServer::get_singleton();
        return server->get_mix_rate() == output_rate && server->get_playback_speed_scale() == 1.0f;
    }
protected:
    static void _bind_methods() {
        ClassDB::bind_method(D_METHOD("diagnostics"), &WA2RateCanonicalPlayback::diagnostics);
    }
public:
    void configure(Ref<AudioStream> a, Ref<AudioStream> b, int64_t frames, int prime) {
        intro = a->instantiate_playback();
        loop = b->instantiate_playback();
        intro_frames = frames;
        priming = prime;
    }
    Dictionary diagnostics() const {
        Dictionary d;
        d["intro_shortfall_frames"] = shortfall.load();
        d["failure"] = failure.load();
        d["cursor_frames"] = cursor.load(); // Canonical SOURCE frames.
        d["source_cursor_frames"] = cursor.load();
        d["loop_started"] = loop_started.load();
        d["priming_frames"] = priming;
        d["source_rate"] = SOURCE_RATE;
        d["output_rate"] = output_rate;
        d["child_rate_scale"] = child_rate_scale;
        d["resampled"] = false;
        return d;
    }
    void _start(double from) override {
        _stop();
        cursor = 0; shortfall = 0; failure = 0; loop_started = false;
        output_rate = AudioServer::get_singleton()->get_mix_rate();
        if (from != 0 || intro.is_null() || loop.is_null() || intro_frames <= 0 ||
            !child_scale_for(output_rate, AudioServer::get_singleton()->get_playback_speed_scale(), child_rate_scale)) {
            fail(1, "WA2 BGM canonical source start refused: unsupported output rate, speed, seek, or source");
            return;
        }
        intro->start(); active = true;
        if (priming && intro->mix_audio(child_rate_scale, priming).size() != priming)
            fail(5, "WA2 BGM intro decoder priming failed");
    }
    void _stop() override {
        if (intro.is_valid()) intro->stop();
        if (loop.is_valid()) loop->stop();
        active = false;
    }
    bool _is_playing() const override { return active; }
    double _get_playback_position() const override { return cursor.load() / double(SOURCE_RATE); }
    int32_t _get_loop_count() const override { return loop_started ? loop->get_loop_count() : 0; }
    void _seek(double position) override { _start(position); }
    int32_t _mix(AudioFrame *buffer, float scale, int32_t frames) override {
        if (!active) return 0;
        if (scale != 1 || frames < 0 || frames > 65536 || !output_unchanged()) {
            fail(2, "WA2 BGM canonical source mix refused: scale, frame bound, or output changed");
            return 0;
        }
        int written = 0;
        while (written < frames) {
            if (!loop_started && cursor >= intro_frames) {
                intro->stop(); loop->start(); loop_started = true;
                if (priming && loop->mix_audio(child_rate_scale, priming).size() != priming) {
                    fail(6, "WA2 BGM loop decoder priming failed"); return written;
                }
            }
            const int count = loop_started ? frames - written :
                std::min<int64_t>(frames - written, intro_frames - cursor.load());
            const auto mixed = (loop_started ? loop : intro)->mix_audio(child_rate_scale, count);
            const int available = mixed.size();
            if (available > count) { fail(3, "WA2 BGM decoder exceeded requested frames"); return written; }
            for (int i = 0; i < available; ++i) {
                buffer[written + i].left = mixed[i].x;
                buffer[written + i].right = mixed[i].y;
            }
            if (available < count) {
                if (loop_started) { fail(4, "WA2 BGM loop decoder stopped early"); return written + available; }
                shortfall += count - available;
                for (int i = available; i < count; ++i) buffer[written + i] = {0, 0};
            }
            written += count; cursor += count;
        }
        return written;
    }
};

// One resampler retains interpolation history across the source intro/loop
// boundary. Resampling the two children independently would reset that history
// and round the boundary in output frames.
class WA2RateResampledPlayback : public AudioStreamPlaybackResampled {
    GDCLASS(WA2RateResampledPlayback, AudioStreamPlaybackResampled)
    Ref<WA2RateCanonicalPlayback> canonical;
protected:
    static void _bind_methods() {
        ClassDB::bind_method(D_METHOD("diagnostics"), &WA2RateResampledPlayback::diagnostics);
    }
public:
    void configure(Ref<WA2RateCanonicalPlayback> source) { canonical = source; }
    Dictionary diagnostics() const {
        Dictionary d = canonical->diagnostics();
        d["resampled"] = true;
        d["position_is_source_read_head"] = true;
        d["resampler_lookahead_source_frames"] = 128;
        return d;
    }
    void _start(double from) override {
        canonical->_start(from);
        // begin_resample pulls its first 128 source frames immediately. The
        // canonical decoder must already be active, as with Godot's Vorbis.
        if (canonical->_is_playing()) begin_resample();
    }
    void _stop() override { if (canonical.is_valid()) canonical->_stop(); }
    bool _is_playing() const override { return canonical.is_valid() && canonical->_is_playing(); }
    double _get_playback_position() const override { return canonical->_get_playback_position(); }
    int32_t _get_loop_count() const override { return canonical->_get_loop_count(); }
    void _seek(double position) override { _start(position); }
    int32_t _mix_resampled(AudioFrame *buffer, int32_t frames) override {
        return canonical->_mix(buffer, 1.0f, frames);
    }
    float _get_stream_sampling_rate() const override { return SOURCE_RATE; }
};

class WA2RateIntroLoopStream : public AudioStream {
    GDCLASS(WA2RateIntroLoopStream, AudioStream)
    Ref<AudioStream> intro, loop;
    int64_t intro_frames = 0;
    int priming = 0;
    double source_rate = SOURCE_RATE;
protected:
    static void _bind_methods() {
        ClassDB::bind_method(D_METHOD("configure", "intro", "loop", "intro_frames", "sample_rate"), &WA2RateIntroLoopStream::configure);
        ClassDB::bind_method(D_METHOD("set_priming", "frames"), &WA2RateIntroLoopStream::set_priming);
        ClassDB::bind_method(D_METHOD("validate_output"), &WA2RateIntroLoopStream::validate_output);
    }
public:
    void configure(Ref<AudioStream> a, Ref<AudioStream> b, int64_t frames, double rate) {
        intro = a; loop = b; intro_frames = frames; source_rate = rate;
    }
    void set_priming(int frames) { priming = frames; }
    Dictionary validate_output() const { return output_validation(); }
    Ref<AudioStreamPlayback> _instantiate_playback() const override {
        if (intro.is_null() || loop.is_null() || intro_frames <= 0 ||
            intro_frames > int64_t(SOURCE_RATE * 3600.0) || source_rate != SOURCE_RATE ||
            (priming != 0 && priming != 2) || !bool(output_validation()["valid"])) {
            UtilityFunctions::push_error("WA2 BGM rate adapter configuration refused");
            return {};
        }
        Ref<WA2RateCanonicalPlayback> canonical;
        canonical.instantiate(); canonical->configure(intro, loop, intro_frames, priming);
        // Bounded fixtures compare this branch byte-for-byte with the frozen
        // original adapter. Ordinary 48 kHz play still uses that old adapter.
        if (AudioServer::get_singleton()->get_mix_rate() == SOURCE_RATE) return canonical;
        Ref<WA2RateResampledPlayback> converted;
        converted.instantiate(); converted->configure(canonical);
        return converted;
    }
    double _get_length() const override { return 0; }
    bool _has_loop() const override { return true; }
};

static void initialize(ModuleInitializationLevel level) {
    if (level != MODULE_INITIALIZATION_LEVEL_SCENE) return;
    ClassDB::register_class<WA2RateCanonicalPlayback>();
    ClassDB::register_class<WA2RateResampledPlayback>();
    ClassDB::register_class<WA2RateIntroLoopStream>();
}
static void terminate(ModuleInitializationLevel) {}
extern "C" GDExtensionBool GDE_EXPORT wa2_intro_loop_rate_init(
    GDExtensionInterfaceGetProcAddress get_proc, GDExtensionClassLibraryPtr library,
    GDExtensionInitialization *initialization) {
    GDExtensionBinding::InitObject init(get_proc, library, initialization);
    init.register_initializer(initialize); init.register_terminator(terminate);
    init.set_minimum_library_initialization_level(MODULE_INITIALIZATION_LEVEL_SCENE);
    return init.init();
}
