/*
 * OunceMTP - 1280x720 HD Software 2D GUI for Switch 2 (Framebuffer RGBA8888).
 * SPDX-License-Identifier: ISC
 */
#ifndef OUNCEMTP_UI_GFX_H
#define OUNCEMTP_UI_GFX_H

#include "status.h"
#include <stdbool.h>
#include <stdint.h>

#define UI_W 1280
#define UI_H 720

/* Hit-test actions returned when the user taps the touchscreen. */
typedef enum {
    UI_HIT_NONE        = 0,
    UI_HIT_MODE_HYBRID = 1,
    UI_HIT_MODE_NET    = 2,
    UI_HIT_MODE_USB    = 3,
    UI_HIT_REFRESH     = 4,
    UI_HIT_EXIT        = 5,
    UI_HIT_LANG        = 6,
} ui_hit_t;

/* Renders the full 1280x720 RGBA8888 GUI into `fb` (row stride in bytes). */
void     ui_render(uint32_t *fb, uint32_t stride_bytes, const app_status_t *st,
                   uint64_t sd_free, uint64_t sd_total, const char *version);

/* Maps a touchscreen tap (x, y in 0..1279 x 0..719) to a UI button/card. */
ui_hit_t ui_hit_test(int x, int y);

#endif
