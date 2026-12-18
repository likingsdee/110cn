#ifndef QT110_UI_LOG_H
#define QT110_UI_LOG_H
#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>
#include <string.h>

enum {
    QT110_UI_LOG_CAPACITY = 32,
    QT110_UI_TEXT_UNITS   = 512,
    QT110_UI_PREFIX_UNITS = 7,
    QT110_UI_BATCH        = 4,
    QT110_UI_INTERVAL_MS  = 250
};

typedef struct {
    uint16_t text[QT110_UI_LOG_CAPACITY][QT110_UI_TEXT_UNITS];
    unsigned head;
    unsigned count;
    uint64_t dropped;
} Qt110UiLogs;

static inline void qt110_ui_log_clear(Qt110UiLogs *logs) {
    if (logs) {
        logs->head = 0;
        logs->count = 0;
        logs->dropped = 0;
    }
}

/* Convert sanitized UTF-8 message into NUL-terminated UTF-16 with fixed prefix "[测试插件] ".
 * Rejects malformed UTF-8 (allowing only a valid multibyte prefix truncated right at NUL),
 * strips ASCII control chars, collapses whitespace, and evicts oldest entry on overflow. */
static inline bool qt110_ui_log_push(Qt110UiLogs *logs, const char *utf8) {
    uint16_t text[QT110_UI_TEXT_UNITS] = {
        '[', 0x6d4b, 0x8bd5, 0x63d2, 0x4ef6, ']', ' '
    };
    size_t used = QT110_UI_PREFIX_UNITS;
    bool pending_space = false, clipped = false;
    const unsigned char *cursor = (const unsigned char *)utf8;
    if (!logs || !utf8) return false;
    while (*cursor) {
        uint32_t scalar = *cursor;
        unsigned bytes = 1;
        if (scalar >= 0x80) {
            if (scalar >= 0xc2 && scalar <= 0xdf) { bytes = 2; scalar &= 0x1f; }
            else if (scalar >= 0xe0 && scalar <= 0xef) { bytes = 3; scalar &= 0x0f; }
            else if (scalar >= 0xf0 && scalar <= 0xf4) { bytes = 4; scalar &= 0x07; }
            else return false;
            for (unsigned i = 1; i < bytes; i++) {
                unsigned c = cursor[i];
                if (!c) goto trailing_character;
                if (c < 0x80 || c > 0xbf) return false;
                if (i == 1 && ((*cursor == 0xe0 && c < 0xa0) ||
                               (*cursor == 0xed && c > 0x9f) ||
                               (*cursor == 0xf0 && c < 0x90) ||
                               (*cursor == 0xf4 && c > 0x8f))) return false;
                scalar = (scalar << 6) | (c & 0x3f);
            }
        }
        cursor += bytes;
        if (scalar == '\r' || scalar == '\n' || scalar == '\t') scalar = ' ';
        if (scalar < 0x20 || scalar == 0x7f) continue;
        if (scalar == ' ') {
            if (used > QT110_UI_PREFIX_UNITS) pending_space = true;
            continue;
        }
        if (clipped) continue;
        size_t needed = (scalar > 0xffff ? 2u : 1u) + (pending_space ? 1u : 0u);
        if (needed > QT110_UI_TEXT_UNITS - 1 - used) { clipped = true; continue; }
        if (pending_space) { text[used++] = ' '; pending_space = false; }
        if (scalar <= 0xffff) {
            text[used++] = (uint16_t)scalar;
        } else {
            scalar -= 0x10000;
            text[used++] = (uint16_t)(0xd800 + (scalar >> 10));
            text[used++] = (uint16_t)(0xdc00 + (scalar & 0x3ff));
        }
    }
trailing_character:
    if (used == QT110_UI_PREFIX_UNITS) return false;
    text[used] = 0;
    if (logs->count == QT110_UI_LOG_CAPACITY) {
        logs->head = (logs->head + 1) % QT110_UI_LOG_CAPACITY;
        logs->count--;
        if (logs->dropped < UINT64_MAX) logs->dropped++;
    }
    unsigned tail = (logs->head + logs->count) % QT110_UI_LOG_CAPACITY;
    memcpy(logs->text[tail], text, sizeof(text));
    logs->count++;
    return true;
}

static inline bool qt110_ui_log_pop(Qt110UiLogs *logs, uint16_t out[QT110_UI_TEXT_UNITS]) {
    if (out) out[0] = 0;
    if (!logs || !out || !logs->count) return false;
    memcpy(out, logs->text[logs->head], sizeof(logs->text[0]));
    logs->head = (logs->head + 1) % QT110_UI_LOG_CAPACITY;
    logs->count--;
    return true;
}

#endif
