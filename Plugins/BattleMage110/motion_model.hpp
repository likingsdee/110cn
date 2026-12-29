#pragma once
#include <stdint.h>

// Partial reconstruction of 110CN 47.0.16.0 gameplay decisions. Names are local.
// These are value types for offline tests, not the game's object layouts.
namespace bm110 {

struct FormEffect {
    bool hasLink;
    bool linkAlive;
    bool hasObject;
    uint8_t flag;

    // 0x1685620. The input handler checks this even without a level lookup.
    constexpr bool active() const {
        return hasLink && linkAlive && hasObject && flag != 0;
    }
};

// 0x4f69b00. Motion selection adds two conditions to the effect check.
constexpr bool useFormMotion(bool foundPair, int32_t levelResult, FormEffect effect) {
    return foundPair && levelResult > 0 && effect.active();
}

struct CastChecks {
    uint8_t stateResult;
    int32_t inputResult;
    uint8_t castResult;
};

// 0x16844d0. Return the requested action, or zero for the rejection branch.
// A successful request carries a single integer zero. No action is applied here.
constexpr int precenciaRequest(CastChecks checks, FormEffect effect) {
    if (!checks.stateResult || checks.inputResult == -1 || effect.active())
        return 0;
    return checks.castResult == 1 ? 182 : 0;
}

struct SmashRequest {
    int action;
    uint8_t nextMarker;
};

// 0x2a3cad0. The actor's additional effect check is separate from FormEffect.
// This is 117's own input path. It does not authorize 397 during 117.
constexpr SmashRequest twinkleSmashRequest(CastChecks checks, bool hasMage,
                                           bool otherEffectActive, uint8_t marker) {
    if ((hasMage && otherEffectActive) || (!marker && !checks.stateResult) ||
        checks.inputResult == -1 || !checks.castResult)
        return {0, marker};
    return {105, 0};
}

// 0x2a3d4f0. Selection stops before the client resolves the animation reference.
constexpr int twinkleSmashMotion(bool hasMage, bool form) {
    return hasMage && form ? 369 : 63;
}

// Distinguish the missing-argument branch from a phase with no motion selection.
enum : int { MissingArgument = -2, NoMotion = -1 };

struct FormMotion {
    int index;
    uint8_t flagBeforeMotion;
};

// 0x1686260. Snapshot at the motion call, before the rest of the update.
constexpr FormMotion precenciaMotion(const int32_t* args, unsigned count, uint8_t previous) {
    if (!count) return {MissingArgument, previous};
    switch (args[0]) {
    case 0: return {331, previous};
    case 1: return {412, previous};
    case 2:
        if (count < 2) return {MissingArgument, previous};
        return {413, static_cast<uint8_t>(args[1] > 0)};
    default: return {NoMotion, previous};
    }
}

// 0x23cd1c0. The low and high bytes are distinct. Phase 1 clears only the low byte.
struct ClusterMotion {
    int index;
    uint16_t markers;
};

constexpr ClusterMotion clusterMotion(const int32_t* args, unsigned count, bool form,
                                      uint16_t markers) {
    if (!count) return {MissingArgument, markers};
    switch (args[0]) {
    case 0: return {form ? 381 : 190, 1};
    case 1: return {form ? 382 : 191, static_cast<uint16_t>(markers & 0xff00u)};
    default: return {NoMotion, markers};
    }
}

// 0x4fa6b60. The caller owns the loop selector. A human start leaves it alone.
struct PierceMotion {
    int index;
    uint32_t nextLoop;
};

constexpr PierceMotion pierceMotion(int32_t phase, bool form, uint32_t loop) {
    switch (phase) {
    case 0: return form ? PierceMotion{373, 0} : PierceMotion{12, loop};
    case 1:
        if (!form) return {56, loop};
        switch (loop) {
        case 0: return {374, 1};
        case 1: return {433, 2};
        case 2: return {434, 0};
        default: return {374, loop};
        }
    case 2: return {57, loop};
    case 3: return {form ? 375 : 58, loop};
    default: return {NoMotion, loop};
    }
}

// 0x4f7d69b and 0x4f7d9ac. The timing of these requests belongs to the caller.
constexpr int pierceFinishArgument(bool form) { return form ? 3 : 2; }

} // namespace bm110
