/*
 * Kai-MTP - 1280x720 HD Software 2D GUI for Switch 2 (Framebuffer RGBA8888).
 * SPDX-License-Identifier: ISC
 *
 * Zero external library dependencies: midnight-obsidian vertical gradient canvas,
 * elevated rounded cards with themed mode borders, built-in crisp 8x8 ASCII
 * bitmap font scaled 2x/3x/4x, rounded gradient progress bar, interactive mode
 * cards (touch + controller), and live USB + NET hybrid telemetry.
 */
#include "ui_gfx.h"

#include <stdio.h>
#include <string.h>

/* RGBA8888 on little-endian AArch64: R is byte 0, G byte 1, B byte 2, A byte 3. */
#define RGB(r, g, b) ((uint32_t)(0xFF000000u | ((uint32_t)(b) << 16) | ((uint32_t)(g) << 8) | (uint32_t)(r)))

#define COL_BG_TOP      RGB(8, 12, 20)
#define COL_BG_BOT      RGB(15, 22, 38)
#define COL_HEADER      RGB(12, 18, 31)
#define COL_CARD        RGB(19, 28, 46)
#define COL_CARD_SUB    RGB(13, 20, 34)
#define COL_ROW_ALT     RGB(16, 24, 40)
#define COL_BORDER      RGB(38, 52, 76)
#define COL_BORDER_HI   RGB(56, 74, 104)

#define COL_CYAN        RGB(56, 189, 248)
#define COL_CYAN_DIM    RGB(20, 62, 92)
#define COL_CYAN_BG     RGB(19, 36, 56)

#define COL_EMERALD     RGB(16, 185, 129)
#define COL_EMERALD_DIM RGB(16, 68, 56)
#define COL_EMERALD_BG  RGB(16, 38, 44)

#define COL_INDIGO      RGB(139, 92, 246)
#define COL_INDIGO_DIM  RGB(52, 36, 92)
#define COL_INDIGO_BG   RGB(28, 26, 54)

#define COL_AMBER       RGB(245, 158, 11)
#define COL_AMBER_DIM   RGB(78, 52, 16)
#define COL_RED         RGB(239, 68, 68)
#define COL_RED_BG      RGB(56, 20, 28)

#define COL_TEXT        RGB(241, 245, 249)
#define COL_TEXT_DIM    RGB(148, 163, 184)
#define COL_TEXT_MUTE   RGB(100, 116, 139)

/* ---- Compact 8x8 public-domain ASCII font (32..126, MSB = left pixel) --- */
static const uint8_t k_font[95][8] = {
    {0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00}, /*   */
    {0x18,0x3C,0x3C,0x18,0x18,0x00,0x18,0x00}, /* ! */
    {0x66,0x66,0x24,0x00,0x00,0x00,0x00,0x00}, /* " */
    {0x36,0x36,0x7F,0x36,0x7F,0x36,0x36,0x00}, /* # */
    {0x0C,0x3E,0x60,0x3C,0x06,0x7C,0x18,0x00}, /* $ */
    {0x62,0x64,0x08,0x10,0x26,0x46,0x00,0x00}, /* % */
    {0x38,0x6C,0x38,0x76,0xDC,0xCC,0x76,0x00}, /* & */
    {0x18,0x18,0x30,0x00,0x00,0x00,0x00,0x00}, /* ' */
    {0x0C,0x18,0x30,0x30,0x30,0x18,0x0C,0x00}, /* ( */
    {0x30,0x18,0x0C,0x0C,0x0C,0x18,0x30,0x00}, /* ) */
    {0x00,0x66,0x3C,0xFF,0x3C,0x66,0x00,0x00}, /* * */
    {0x00,0x18,0x18,0x7E,0x18,0x18,0x00,0x00}, /* + */
    {0x00,0x00,0x00,0x00,0x00,0x18,0x18,0x30}, /* , */
    {0x00,0x00,0x00,0x7E,0x00,0x00,0x00,0x00}, /* - */
    {0x00,0x00,0x00,0x00,0x00,0x18,0x18,0x00}, /* . */
    {0x06,0x0C,0x18,0x30,0x60,0x40,0x00,0x00}, /* / */
    {0x3C,0x66,0x6E,0x76,0x66,0x66,0x3C,0x00}, /* 0 */
    {0x18,0x38,0x18,0x18,0x18,0x18,0x7E,0x00}, /* 1 */
    {0x3C,0x66,0x06,0x1C,0x30,0x60,0x7E,0x00}, /* 2 */
    {0x3C,0x66,0x06,0x1C,0x06,0x66,0x3C,0x00}, /* 3 */
    {0x0C,0x1C,0x3C,0x6C,0x7E,0x0C,0x0C,0x00}, /* 4 */
    {0x7E,0x60,0x7C,0x06,0x06,0x66,0x3C,0x00}, /* 5 */
    {0x3C,0x60,0x7C,0x66,0x66,0x66,0x3C,0x00}, /* 6 */
    {0x7E,0x66,0x0C,0x18,0x18,0x18,0x18,0x00}, /* 7 */
    {0x3C,0x66,0x66,0x3C,0x66,0x66,0x3C,0x00}, /* 8 */
    {0x3C,0x66,0x66,0x3E,0x06,0x0C,0x38,0x00}, /* 9 */
    {0x00,0x18,0x18,0x00,0x18,0x18,0x00,0x00}, /* : */
    {0x00,0x18,0x18,0x00,0x18,0x18,0x30,0x00}, /* ; */
    {0x0C,0x18,0x30,0x60,0x30,0x18,0x0C,0x00}, /* < */
    {0x00,0x00,0x7E,0x00,0x7E,0x00,0x00,0x00}, /* = */
    {0x30,0x18,0x0C,0x06,0x0C,0x18,0x30,0x00}, /* > */
    {0x3C,0x66,0x06,0x1C,0x18,0x00,0x18,0x00}, /* ? */
    {0x3C,0x66,0x6E,0x6E,0x60,0x62,0x3C,0x00}, /* @ */
    {0x18,0x3C,0x66,0x66,0x7E,0x66,0x66,0x00}, /* A */
    {0x7C,0x66,0x66,0x7C,0x66,0x66,0x7C,0x00}, /* B */
    {0x3C,0x66,0x60,0x60,0x60,0x66,0x3C,0x00}, /* C */
    {0x78,0x6C,0x66,0x66,0x66,0x6C,0x78,0x00}, /* D */
    {0x7E,0x60,0x60,0x78,0x60,0x60,0x7E,0x00}, /* E */
    {0x7E,0x60,0x60,0x78,0x60,0x60,0x60,0x00}, /* F */
    {0x3C,0x66,0x60,0x6E,0x66,0x66,0x3E,0x00}, /* G */
    {0x66,0x66,0x66,0x7E,0x66,0x66,0x66,0x00}, /* H */
    {0x3C,0x18,0x18,0x18,0x18,0x18,0x3C,0x00}, /* I */
    {0x1E,0x0C,0x0C,0x0C,0x6C,0x6C,0x38,0x00}, /* J */
    {0x66,0x6C,0x78,0x70,0x78,0x6C,0x66,0x00}, /* K */
    {0x60,0x60,0x60,0x60,0x60,0x60,0x7E,0x00}, /* L */
    {0x63,0x77,0x7F,0x6B,0x63,0x63,0x63,0x00}, /* M */
    {0x66,0x76,0x7E,0x7E,0x6E,0x66,0x66,0x00}, /* N */
    {0x3C,0x66,0x66,0x66,0x66,0x66,0x3C,0x00}, /* O */
    {0x7C,0x66,0x66,0x7C,0x60,0x60,0x60,0x00}, /* P */
    {0x3C,0x66,0x66,0x66,0x6A,0x6C,0x36,0x00}, /* Q */
    {0x7C,0x66,0x66,0x7C,0x6C,0x66,0x66,0x00}, /* R */
    {0x3C,0x66,0x60,0x3C,0x06,0x66,0x3C,0x00}, /* S */
    {0x7E,0x18,0x18,0x18,0x18,0x18,0x18,0x00}, /* T */
    {0x66,0x66,0x66,0x66,0x66,0x66,0x3C,0x00}, /* U */
    {0x66,0x66,0x66,0x66,0x66,0x3C,0x18,0x00}, /* V */
    {0x63,0x63,0x63,0x6B,0x7F,0x77,0x63,0x00}, /* W */
    {0x66,0x66,0x3C,0x18,0x3C,0x66,0x66,0x00}, /* X */
    {0x66,0x66,0x66,0x3C,0x18,0x18,0x18,0x00}, /* Y */
    {0x7E,0x06,0x0C,0x18,0x30,0x60,0x7E,0x00}, /* Z */
    {0x3C,0x30,0x30,0x30,0x30,0x30,0x3C,0x00}, /* [ */
    {0x40,0x60,0x30,0x18,0x0C,0x06,0x00,0x00}, /* \ */
    {0x3C,0x0C,0x0C,0x0C,0x0C,0x0C,0x3C,0x00}, /* ] */
    {0x18,0x3C,0x66,0x00,0x00,0x00,0x00,0x00}, /* ^ */
    {0x00,0x00,0x00,0x00,0x00,0x00,0x7E,0x00}, /* _ */
    {0x30,0x18,0x0C,0x00,0x00,0x00,0x00,0x00}, /* ` */
    {0x00,0x00,0x3C,0x06,0x3E,0x66,0x3E,0x00}, /* a */
    {0x60,0x60,0x7C,0x66,0x66,0x66,0x7C,0x00}, /* b */
    {0x00,0x00,0x3C,0x60,0x60,0x60,0x3C,0x00}, /* c */
    {0x06,0x06,0x3E,0x66,0x66,0x66,0x3E,0x00}, /* d */
    {0x00,0x00,0x3C,0x66,0x7E,0x60,0x3C,0x00}, /* e */
    {0x1C,0x30,0x7C,0x30,0x30,0x30,0x30,0x00}, /* f */
    {0x00,0x00,0x3E,0x66,0x66,0x3E,0x06,0x3C}, /* g */
    {0x60,0x60,0x7C,0x66,0x66,0x66,0x66,0x00}, /* h */
    {0x18,0x00,0x38,0x18,0x18,0x18,0x3C,0x00}, /* i */
    {0x0C,0x00,0x1C,0x0C,0x0C,0x0C,0x6C,0x38}, /* j */
    {0x60,0x60,0x66,0x6C,0x78,0x6C,0x66,0x00}, /* k */
    {0x38,0x18,0x18,0x18,0x18,0x18,0x3C,0x00}, /* l */
    {0x00,0x00,0x66,0x7F,0x7F,0x6B,0x63,0x00}, /* m */
    {0x00,0x00,0x7C,0x66,0x66,0x66,0x66,0x00}, /* n */
    {0x00,0x00,0x3C,0x66,0x66,0x66,0x3C,0x00}, /* o */
    {0x00,0x00,0x7C,0x66,0x66,0x7C,0x60,0x60}, /* p */
    {0x00,0x00,0x3E,0x66,0x66,0x3E,0x06,0x06}, /* q */
    {0x00,0x00,0x7C,0x66,0x60,0x60,0x60,0x00}, /* r */
    {0x00,0x00,0x3E,0x60,0x3C,0x06,0x7C,0x00}, /* s */
    {0x30,0x30,0x7C,0x30,0x30,0x30,0x1C,0x00}, /* t */
    {0x00,0x00,0x66,0x66,0x66,0x66,0x3E,0x00}, /* u */
    {0x00,0x00,0x66,0x66,0x66,0x3C,0x18,0x00}, /* v */
    {0x00,0x00,0x63,0x6B,0x7F,0x3E,0x36,0x00}, /* w */
    {0x00,0x00,0x66,0x3C,0x18,0x3C,0x66,0x00}, /* x */
    {0x00,0x00,0x66,0x66,0x66,0x3E,0x06,0x3C}, /* y */
    {0x00,0x00,0x7E,0x0C,0x18,0x30,0x7E,0x00}, /* z */
    {0x0E,0x18,0x18,0x70,0x18,0x18,0x0E,0x00}, /* { */
    {0x18,0x18,0x18,0x18,0x18,0x18,0x18,0x00}, /* | */
    {0x70,0x18,0x18,0x0E,0x18,0x18,0x70,0x00}, /* } */
    {0x32,0x4C,0x00,0x00,0x00,0x00,0x00,0x00}, /* ~ */
};

/* ---- 2D drawing primitives ---------------------------------------------- */

typedef struct {
    uint32_t *pix;
    uint32_t  stride_px;
} canvas_t;

static uint32_t lerp_col(uint32_t a, uint32_t b, double t)
{
    if (t <= 0.0) return a;
    if (t >= 1.0) return b;
    int ra = (int)(a & 0xFFu),         rb = (int)(b & 0xFFu);
    int ga = (int)((a >> 8) & 0xFFu),  gb = (int)((b >> 8) & 0xFFu);
    int ba = (int)((a >> 16) & 0xFFu), bb = (int)((b >> 16) & 0xFFu);
    return RGB((uint8_t)(ra + (rb - ra) * t),
               (uint8_t)(ga + (gb - ga) * t),
               (uint8_t)(ba + (bb - ba) * t));
}

static void fill_rect(canvas_t *c, int x, int y, int w, int h, uint32_t col)
{
    if (x < 0) { w += x; x = 0; }
    if (y < 0) { h += y; y = 0; }
    if (x + w > UI_W) w = UI_W - x;
    if (y + h > UI_H) h = UI_H - y;
    if (w <= 0 || h <= 0) return;
    for (int j = y; j < y + h; j++) {
        uint32_t *row = c->pix + (uint32_t)j * c->stride_px + x;
        for (int i = 0; i < w; i++) row[i] = col;
    }
}

static void fill_vgrad(canvas_t *c, int x, int y, int w, int h, uint32_t top, uint32_t bot)
{
    if (h <= 0 || w <= 0) return;
    for (int j = 0; j < h; j++) {
        int yy = y + j;
        if (yy < 0 || yy >= UI_H) continue;
        uint32_t col = lerp_col(top, bot, h > 1 ? (double)j / (double)(h - 1) : 0.0);
        uint32_t *row = c->pix + (uint32_t)yy * c->stride_px + x;
        for (int i = 0; i < w && x + i < UI_W; i++) {
            if (x + i >= 0) row[i] = col;
        }
    }
}

static void fill_hgrad(canvas_t *c, int x, int y, int w, int h, uint32_t left, uint32_t right)
{
    if (w <= 0 || h <= 0) return;
    for (int i = 0; i < w; i++) {
        int xx = x + i;
        if (xx < 0 || xx >= UI_W) continue;
        uint32_t col = lerp_col(left, right, w > 1 ? (double)i / (double)(w - 1) : 0.0);
        for (int j = y; j < y + h; j++) {
            if (j >= 0 && j < UI_H) c->pix[(uint32_t)j * c->stride_px + xx] = col;
        }
    }
}

static void fill_rrect(canvas_t *c, int x, int y, int w, int h, int r, uint32_t col)
{
    if (r <= 0) { fill_rect(c, x, y, w, h, col); return; }
    if (r * 2 > w) r = w / 2;
    if (r * 2 > h) r = h / 2;
    fill_rect(c, x + r, y, w - 2 * r, h, col);
    fill_rect(c, x, y + r, r, h - 2 * r, col);
    fill_rect(c, x + w - r, y + r, r, h - 2 * r, col);
    int r2 = r * r;
    for (int dy = 0; dy < r; dy++) {
        for (int dx = 0; dx < r; dx++) {
            int ox = r - 1 - dx, oy = r - 1 - dy;
            if (ox * ox + oy * oy <= r2) {
                int x1 = x + dx, x2 = x + w - 1 - dx;
                int y1 = y + dy, y2 = y + h - 1 - dy;
                if (y1 >= 0 && y1 < UI_H) {
                    if (x1 >= 0 && x1 < UI_W) c->pix[(uint32_t)y1 * c->stride_px + x1] = col;
                    if (x2 >= 0 && x2 < UI_W) c->pix[(uint32_t)y1 * c->stride_px + x2] = col;
                }
                if (y2 >= 0 && y2 < UI_H) {
                    if (x1 >= 0 && x1 < UI_W) c->pix[(uint32_t)y2 * c->stride_px + x1] = col;
                    if (x2 >= 0 && x2 < UI_W) c->pix[(uint32_t)y2 * c->stride_px + x2] = col;
                }
            }
        }
    }
}

static void draw_card(canvas_t *c, int x, int y, int w, int h, int r, uint32_t fill, uint32_t border, int bw)
{
    fill_rrect(c, x, y, w, h, r, border);
    fill_rrect(c, x + bw, y + bw, w - 2 * bw, h - 2 * bw, r > bw ? r - bw : 0, fill);
}

static void fill_circle(canvas_t *c, int cx, int cy, int r, uint32_t col)
{
    int r2 = r * r;
    for (int dy = -r; dy <= r; dy++) {
        int yy = cy + dy;
        if (yy < 0 || yy >= UI_H) continue;
        for (int dx = -r; dx <= r; dx++) {
            int xx = cx + dx;
            if (xx >= 0 && xx < UI_W && dx * dx + dy * dy <= r2)
                c->pix[(uint32_t)yy * c->stride_px + xx] = col;
        }
    }
}

static void draw_led(canvas_t *c, int cx, int cy, int r, uint32_t core, uint32_t halo)
{
    fill_circle(c, cx, cy, r + 4, halo);
    fill_circle(c, cx, cy, r, core);
}

static void draw_text(canvas_t *c, int x, int y, int scale, uint32_t col, const char *s)
{
    int cx = x;
    for (const unsigned char *p = (const unsigned char *)s; *p; ) {
        unsigned char ch = *p++;
        if (ch >= 0x80) {
            while ((*p & 0xC0) == 0x80) p++;
            ch = '?';
        }
        if (ch < 32 || ch > 126) ch = '?';
        const uint8_t *g = k_font[ch - 32];
        for (int row = 0; row < 8; row++) {
            uint8_t bits = g[row];
            if (!bits) continue;
            for (int col_i = 0; col_i < 8; col_i++) {
                if (bits & (0x80u >> col_i)) {
                    fill_rect(c, cx + col_i * scale, y + row * scale, scale, scale, col);
                }
            }
        }
        cx += 8 * scale;
        if (cx >= UI_W) break;
    }
}

static void draw_text_fit(canvas_t *c, int x, int y, int scale, int max_px, uint32_t col, const char *s)
{
    int max_chars = max_px / (8 * scale);
    if (max_chars <= 0) return;
    char tmp[160];
    if (max_chars >= (int)sizeof(tmp)) max_chars = (int)sizeof(tmp) - 1;
    size_t len = strlen(s);
    if ((int)len <= max_chars) {
        draw_text(c, x, y, scale, col, s);
    } else {
        int keep = max_chars > 3 ? max_chars - 3 : max_chars;
        memcpy(tmp, s, (size_t)keep);
        if (max_chars > 3) { tmp[keep] = '.'; tmp[keep + 1] = '.'; tmp[keep + 2] = '.'; tmp[keep + 3] = 0; }
        else tmp[keep] = 0;
        draw_text(c, x, y, scale, col, tmp);
    }
}

static void draw_pill(canvas_t *c, int x, int y, int w, int h, uint32_t bg, uint32_t fg, int scale, const char *txt)
{
    fill_rrect(c, x, y, w, h, h / 2, bg);
    int tw = (int)strlen(txt) * 8 * scale;
    int tx = x + (w - tw) / 2;
    int ty = y + (h - 8 * scale) / 2;
    draw_text(c, tx, ty, scale, fg, txt);
}

static void draw_kai_badge(canvas_t *c, int x, int y, int sz)
{
    /* Rounded diagonal cyan -> emerald gradient emblem with bold dark 'K'. */
    int r = 10;
    int r2 = r * r;
    for (int dy = 0; dy < sz; dy++) {
        int yy = y + dy;
        if (yy < 0 || yy >= UI_H) continue;
        for (int dx = 0; dx < sz; dx++) {
            int xx = x + dx;
            if (xx < 0 || xx >= UI_W) continue;
            int ox = 0, oy = 0;
            if (dx < r) ox = r - 1 - dx;
            else if (dx >= sz - r) ox = dx - (sz - r);
            if (dy < r) oy = r - 1 - dy;
            else if (dy >= sz - r) oy = dy - (sz - r);
            if (ox > 0 && oy > 0 && ox * ox + oy * oy > r2) continue;
            double t = (double)(dx + dy) / (double)(2 * sz - 2);
            c->pix[(uint32_t)yy * c->stride_px + xx] = lerp_col(COL_CYAN, COL_EMERALD, t);
        }
    }
    draw_text(c, x + (sz - 24) / 2 + 1, y + (sz - 24) / 2 + 1, 3, COL_BG_TOP, "K");
}

static void draw_gradient_bar(canvas_t *c, int x, int y, int w, int h, double frac)
{
    int r = h / 2;
    fill_rrect(c, x, y, w, h, r, RGB(24, 35, 56));
    if (frac < 0.0) frac = 0.0;
    if (frac > 1.0) frac = 1.0;
    int fw = (int)(frac * w + 0.5);
    if (fw > 0 && fw < h) fw = h;
    if (fw > w) fw = w;
    if (fw <= 0) return;

    int ih = h - 4;
    if (ih < 2) ih = h;
    int iy = y + (h - ih) / 2;
    int ir = ih / 2;
    int ir2 = ir * ir;
    int fx = x + 2;
    int fiw = fw - 4;
    if (fiw < ih) fiw = ih;
    if (fx + fiw > x + w - 2) fiw = (x + w - 2) - fx;
    if (fiw <= 0) return;

    /* Rounded-cap Cyan (#38BDF8) -> Emerald (#10B981) gradient bar */
    for (int dx = 0; dx < fiw; dx++) {
        double t = w > 1 ? (double)dx / (double)(w - 1) : 0.0;
        uint32_t col = lerp_col(COL_CYAN, COL_EMERALD, t);
        for (int dy = 0; dy < ih; dy++) {
            int ox = 0, oy = 0;
            if (dx < ir) ox = ir - 1 - dx;
            else if (dx >= fiw - ir) ox = dx - (fiw - ir);
            if (dy < ir) oy = ir - 1 - dy;
            else if (dy >= ih - ir) oy = dy - (ih - ir);
            if (ox > 0 && oy > 0 && ox * ox + oy * oy > ir2) continue;
            int xx = fx + dx, yy = iy + dy;
            if (xx >= 0 && xx < UI_W && yy >= 0 && yy < UI_H)
                c->pix[(uint32_t)yy * c->stride_px + xx] = col;
        }
    }
}

static void fmt_human(uint64_t n, char *out, size_t sz)
{
    if (n >= (1ull << 30))      snprintf(out, sz, "%.2f GiB", (double)n / (1ull << 30));
    else if (n >= (1ull << 20)) snprintf(out, sz, "%.1f MiB", (double)n / (1ull << 20));
    else if (n >= 1024)         snprintf(out, sz, "%.1f KiB", (double)n / 1024);
    else                        snprintf(out, sz, "%u B", (unsigned)n);
}

/* ---- Layout coordinates (shared by render + touchscreen hit-test) ------- */
#define CARD_Y       94
#define CARD_H       138
#define CARD_W       392
#define CARD1_X      32
#define CARD2_X      444
#define CARD3_X      856
#define BTN_LANG_X   812
#define BTN_LANG_W   124
#define BTN_REF_X    948
#define BTN_REF_W    132
#define BTN_EXIT_X   1092
#define BTN_EXIT_W   156
#define BTN_TOP_Y    18
#define BTN_TOP_H    40

static bool in_rect(int px, int py, int x, int y, int w, int h)
{
    return px >= x && px < x + w && py >= y && py < y + h;
}

ui_hit_t ui_hit_test(int x, int y)
{
    if (in_rect(x, y, CARD1_X, CARD_Y, CARD_W, CARD_H)) return UI_HIT_MODE_HYBRID;
    if (in_rect(x, y, CARD2_X, CARD_Y, CARD_W, CARD_H)) return UI_HIT_MODE_NET;
    if (in_rect(x, y, CARD3_X, CARD_Y, CARD_W, CARD_H)) return UI_HIT_MODE_USB;
    if (in_rect(x, y, BTN_LANG_X, BTN_TOP_Y, BTN_LANG_W, BTN_TOP_H)) return UI_HIT_LANG;
    if (in_rect(x, y, BTN_REF_X, BTN_TOP_Y, BTN_REF_W, BTN_TOP_H)) return UI_HIT_REFRESH;
    if (in_rect(x, y, BTN_EXIT_X, BTN_TOP_Y, BTN_EXIT_W, BTN_TOP_H)) return UI_HIT_EXIT;
    return UI_HIT_NONE;
}

static void draw_mode_card(canvas_t *c, int x, bool selected,
                           uint32_t accent, uint32_t sel_bg,
                           const char *title, const char *badge,
                           bool link_ok, const char *line1, uint32_t l1_col, const char *line2)
{
    draw_card(c, x, CARD_Y, CARD_W, CARD_H, 16,
              selected ? sel_bg : COL_CARD,
              selected ? accent : COL_BORDER,
              selected ? 2 : 1);

    /* Subtle top accent strip when selected */
    if (selected) {
        fill_rrect(c, x + 22, CARD_Y + 2, CARD_W - 44, 4, 2, accent);
    }

    fill_circle(c, x + 26, CARD_Y + 30, 5, link_ok ? accent : COL_TEXT_MUTE);
    draw_text(c, x + 42, CARD_Y + 22, 2, selected ? COL_TEXT : COL_TEXT_DIM, title);

    draw_pill(c, x + CARD_W - 122, CARD_Y + 18, 104, 24,
              selected ? accent : RGB(28, 39, 60),
              selected ? COL_BG_TOP : COL_TEXT_DIM, 1, badge);

    draw_text_fit(c, x + 20, CARD_Y + 64, 2, CARD_W - 40, l1_col, line1);
    draw_text_fit(c, x + 20, CARD_Y + 98, 2, CARD_W - 40, selected ? COL_TEXT_DIM : COL_TEXT_MUTE, line2);
}

void ui_render(uint32_t *fb, uint32_t stride_bytes, const app_status_t *st,
               uint64_t sd_free, uint64_t sd_total, const char *version)
{
    canvas_t cv = { fb, stride_bytes / 4 };
    const bool it = (st->lang == UI_LANG_IT);
    char a[64], b[64], cstr[64], tmp[256];

    /* Subtle obsidian vertical gradient background */
    fill_vgrad(&cv, 0, 0, UI_W, UI_H, COL_BG_TOP, COL_BG_BOT);

    /* ---- Top Header Bar ---- */
    fill_rect(&cv, 0, 0, UI_W, 76, COL_HEADER);
    fill_hgrad(&cv, 0, 75, UI_W, 2, COL_CYAN_DIM, COL_EMERALD_DIM);

    draw_kai_badge(&cv, 32, 18, 40);
    draw_text(&cv, 84, 26, 3, COL_TEXT, "Kai-MTP");
    snprintf(tmp, sizeof(tmp), "v%s TURBO", version);
    draw_pill(&cv, 264, 24, 118, 28, COL_CYAN_DIM, COL_CYAN, 1, tmp);

    /* SD space bar in header */
    fmt_human(sd_free, a, sizeof(a));
    fmt_human(sd_total, b, sizeof(b));
    snprintf(tmp, sizeof(tmp), it ? "SD: %s liberi / %s" : "SD: %s free / %s", a, b);
    draw_text_fit(&cv, 408, 19, 2, 384, COL_TEXT_DIM, tmp);
    double used_frac = (sd_total > 0 && sd_total >= sd_free) ? (double)(sd_total - sd_free) / (double)sd_total : 0.0;
    draw_gradient_bar(&cv, 408, 48, 380, 12, used_frac);

    /* Top touch buttons: Language, Refresh IP, Exit */
    draw_card(&cv, BTN_LANG_X, BTN_TOP_Y, BTN_LANG_W, BTN_TOP_H, 10, COL_CARD, COL_CYAN_DIM, 1);
    draw_text(&cv, BTN_LANG_X + 14, BTN_TOP_Y + 12, 2, COL_TEXT, it ? "[Y] IT" : "[Y] EN");

    draw_card(&cv, BTN_REF_X, BTN_TOP_Y, BTN_REF_W, BTN_TOP_H, 10, COL_CARD, COL_BORDER_HI, 1);
    draw_text(&cv, BTN_REF_X + 16, BTN_TOP_Y + 12, 2, COL_CYAN, "[X] IP");

    draw_card(&cv, BTN_EXIT_X, BTN_TOP_Y, BTN_EXIT_W, BTN_TOP_H, 10, COL_RED_BG, COL_RED, 1);
    draw_text(&cv, BTN_EXIT_X + 16, BTN_TOP_Y + 12, 2, COL_TEXT, it ? "[+] Esci" : "[+] Exit");

    /* ---- 3 Interactive Mode Cards ---- */
    const bool usb_ok = (st->usb_speed_mps > 0);
    const bool net_ok = (st->net_active && st->net_url[0] != 0);
    const char *usb_lbl = st->usb_speed_mps >= 1024 ? "USB 3.0 SuperSpeed"
                        : st->usb_speed_mps >= 512  ? "USB 2.0 High-Speed"
                        : st->usb_speed_mps > 0     ? "USB 1.1 Full-Speed"
                                                    : (it ? "Cavo non connesso" : "Cable not connected");
    const char *net_lbl = net_ok ? st->net_url
                        : st->net_active ? (it ? "In attesa di IP..." : "Waiting for IP...")
                                         : (it ? "Rete offline" : "Network offline");

    snprintf(tmp, sizeof(tmp), "TCP: %s", st->tcp_profile[0] ? st->tcp_profile : "Standard");

    draw_mode_card(&cv, CARD1_X, st->mode == XFER_MODE_HYBRID,
                   COL_EMERALD, COL_EMERALD_BG,
                   it ? "USB + Rete" : "USB + Net", "MAX SPEED",
                   usb_ok && net_ok,
                   (usb_ok && net_ok) ? (it ? "Entrambi attivi!" : "Both links active!")
                                      : (it ? "Collega USB + Wi-Fi" : "Plug USB + Wi-Fi"),
                   (usb_ok && net_ok) ? COL_EMERALD : COL_AMBER,
                   it ? "Fino a 220+ MiB/s" : "Up to 220+ MiB/s");

    draw_mode_card(&cv, CARD2_X, st->mode == XFER_MODE_NET,
                   COL_CYAN, COL_CYAN_BG,
                   it ? "Solo Rete" : "Net Only", "WI-FI / LAN",
                   net_ok,
                   net_lbl,
                   net_ok ? COL_CYAN : COL_AMBER,
                   tmp);

    draw_mode_card(&cv, CARD3_X, st->mode == XFER_MODE_USB,
                   COL_INDIGO, COL_INDIGO_BG,
                   it ? "Solo USB" : "USB Only", "CABLE DIRECT",
                   usb_ok,
                   usb_lbl,
                   usb_ok ? COL_EMERALD : COL_TEXT_DIM,
                   it ? "Kai-MTP PC & Explorer" : "Kai-MTP PC & Explorer");

    /* ---- Left Main Panel: Status & Live Transfer Dashboard ---- */
    const int LP_X = 32, LP_Y = 248, LP_W = 760, LP_H = 408;
    draw_card(&cv, LP_X, LP_Y, LP_W, LP_H, 16, COL_CARD, COL_BORDER, 1);

    const bool transferring = (st->state == ST_TRANSFER || st->net_clients > 0 || st->turbo_active) && st->dir != DIR_NONE;
    uint32_t dot_col = COL_EMERALD;
    uint32_t halo_col = COL_EMERALD_DIM;
    const char *st_label = it ? "Pronto" : "Ready";
    const char *st_hint = it ? "Apri Kai-MTP_PC.exe sul PC per iniziare."
                             : "Open Kai-MTP_PC.exe on your PC to start.";

    if (st->state == ST_ERROR) {
        dot_col = COL_RED;
        halo_col = COL_RED_BG;
        st_label = it ? "Errore" : "Error";
        st_hint = st->error;
    } else if (transferring) {
        dot_col = COL_CYAN;
        halo_col = COL_CYAN_DIM;
        st_label = it ? "Trasferimento attivo" : "Transferring";
        st_hint = it ? "Tieni Kai-MTP aperto fino al completamento."
                     : "Keep Kai-MTP open until transfer completes.";
    } else if (!usb_ok && !st->net_active) {
        dot_col = COL_AMBER;
        halo_col = COL_AMBER_DIM;
        st_label = it ? "In attesa di connessione" : "Waiting for connection";
        st_hint = it ? "Collega un cavo USB-C 3.0 o connetti il Wi-Fi / LAN."
                     : "Plug a USB-C 3.0 cable or connect to Wi-Fi / LAN.";
    } else if (st->mode == XFER_MODE_HYBRID) {
        dot_col = COL_EMERALD;
        halo_col = COL_EMERALD_DIM;
        st_label = it ? "Pronto (Modalita Hybrid)" : "Ready (Hybrid Mode)";
        st_hint = it ? "Avvia Kai-MTP_PC.exe: somma USB 3.0 + Wi-Fi/LAN!"
                     : "Launch Kai-MTP_PC.exe to combine USB 3.0 + Wi-Fi/LAN!";
    } else if (st->mode == XFER_MODE_NET) {
        dot_col = COL_CYAN;
        halo_col = COL_CYAN_DIM;
        st_label = it ? "Pronto (Solo Rete)" : "Ready (Network Only)";
        st_hint = it ? "Usa Kai-MTP_PC.exe o apri l'URL nel browser."
                     : "Use Kai-MTP_PC.exe or open the URL in a browser.";
    } else {
        dot_col = COL_INDIGO;
        halo_col = COL_INDIGO_DIM;
        st_label = it ? "Pronto (Solo USB)" : "Ready (USB Only)";
        st_hint = it ? "Usa Kai-MTP_PC.exe (Solo USB) o Esplora Risorse."
                     : "Use Kai-MTP_PC.exe (USB Only) or File Explorer.";
    }

    draw_led(&cv, LP_X + 36, LP_Y + 34, 7, dot_col, halo_col);
    draw_text(&cv, LP_X + 60, LP_Y + 22, 3, COL_TEXT, st_label);
    draw_text_fit(&cv, LP_X + 26, LP_Y + 62, 2, LP_W - 52, st->state == ST_ERROR ? COL_AMBER : COL_TEXT_DIM, st_hint);

    /* Telemetry Box inside Left Panel */
    const int TB_X = LP_X + 24, TB_Y = LP_Y + 100, TB_W = LP_W - 48, TB_H = 186;
    draw_card(&cv, TB_X, TB_Y, TB_W, TB_H, 14, COL_CARD_SUB, transferring ? COL_CYAN : COL_BORDER, transferring ? 2 : 1);

    if (transferring) {
        const char *dir_txt = st->dir == DIR_TO_PC ? "SWITCH -> PC"
                            : st->dir == DIR_TO_SWITCH ? "PC -> SWITCH"
                                                       : (it ? "COPIA SD" : "SD COPY");
        uint32_t dir_col = st->dir == DIR_TO_PC ? COL_CYAN : st->dir == DIR_TO_SWITCH ? COL_EMERALD : COL_AMBER;
        draw_pill(&cv, TB_X + 18, TB_Y + 16, 148, 28, dir_col, COL_BG_TOP, 1, dir_txt);
        draw_text_fit(&cv, TB_X + 180, TB_Y + 22, 2, TB_W - 200, COL_TEXT, st->name);

        uint64_t el = status_now_ms() - st->start_ms;
        double rate = el > 0 ? (double)st->done * 1000.0 / (double)el : 0.0;
        snprintf(cstr, sizeof(cstr), "%.1f MiB/s", rate / (double)(1u << 20));
        draw_text(&cv, TB_X + 18, TB_Y + 60, 4, COL_CYAN, cstr);

        if (st->done_net > 0 && st->done_usb > 0 && el > 0) {
            double r_net = (double)st->done_net * 1000.0 / (double)el / (double)(1u << 20);
            double r_usb = (double)st->done_usb * 1000.0 / (double)el / (double)(1u << 20);
            snprintf(tmp, sizeof(tmp), "USB %.1f + NET %.1f", r_usb, r_net);
            draw_pill(&cv, TB_X + TB_W - 238, TB_Y + 64, 220, 30, COL_EMERALD_DIM, COL_EMERALD, 1, tmp);
        }

        double frac = (st->total != UINT64_MAX && st->total > 0) ? (double)st->done / (double)st->total : 0.0;
        draw_gradient_bar(&cv, TB_X + 18, TB_Y + 114, TB_W - 36, 22, frac);

        fmt_human(st->done, a, sizeof(a));
        if (st->total != UINT64_MAX && st->total > 0) {
            fmt_human(st->total, b, sizeof(b));
            uint64_t rem = st->done < st->total ? st->total - st->done : 0;
            uint64_t eta = rate > 1.0 ? (uint64_t)((double)rem / rate) : 0;
            snprintf(tmp, sizeof(tmp), "%s / %s  (%d%%)   ETA %llu:%02llu",
                     a, b, (int)(frac * 100.0),
                     (unsigned long long)(eta / 60), (unsigned long long)(eta % 60));
        } else {
            snprintf(tmp, sizeof(tmp), it ? "%s trasferiti" : "%s transferred", a);
        }
        draw_text_fit(&cv, TB_X + 18, TB_Y + 150, 2, TB_W - 36, COL_TEXT_DIM, tmp);
    } else {
        draw_text(&cv, TB_X + 20, TB_Y + 20, 2, COL_TEXT_MUTE,
                  it ? "STATO CONNESSIONI" : "CONNECTION READINESS");

        /* Row 1: USB link */
        fill_circle(&cv, TB_X + 28, TB_Y + 66, 5, usb_ok ? COL_EMERALD : COL_AMBER);
        snprintf(tmp, sizeof(tmp), it ? "Cavo USB:    %s" : "USB Link:    %s", usb_lbl);
        draw_text_fit(&cv, TB_X + 46, TB_Y + 58, 2, TB_W - 64, usb_ok ? COL_EMERALD : COL_TEXT_DIM, tmp);

        /* Row 2: Network URL + TCP buffer profile */
        fill_circle(&cv, TB_X + 28, TB_Y + 104, 5, net_ok ? COL_CYAN : COL_AMBER);
        snprintf(tmp, sizeof(tmp), it ? "Rete / Web:  %s  [%s]" : "Net / Web:   %s  [%s]",
                 net_lbl, st->tcp_profile[0] ? st->tcp_profile : "-");
        draw_text_fit(&cv, TB_X + 46, TB_Y + 96, 2, TB_W - 64, net_ok ? COL_CYAN : COL_TEXT_DIM, tmp);

        /* Row 3: Companion app hint */
        fill_circle(&cv, TB_X + 28, TB_Y + 142, 5, COL_INDIGO);
        draw_text_fit(&cv, TB_X + 46, TB_Y + 134, 2, TB_W - 64, COL_TEXT_DIM,
                      it ? "App PC:      Kai-MTP_PC.exe  (Auto-Find :8081)"
                         : "PC App:      Kai-MTP_PC.exe  (Auto-Find :8081)");
    }

    /* Bottom Session Stats Row inside Left Panel */
    const int SB_Y = LP_Y + 300, SB_W = (TB_W - 16) / 2, SB_H = 84;
    fmt_human(st->bytes_to_switch, a, sizeof(a));
    draw_card(&cv, TB_X, SB_Y, SB_W, SB_H, 12, COL_CARD_SUB, COL_BORDER, 1);
    fill_rrect(&cv, TB_X + 10, SB_Y + 14, 4, SB_H - 28, 2, COL_EMERALD);
    draw_text(&cv, TB_X + 24, SB_Y + 14, 2, COL_EMERALD, "PC -> Switch");
    snprintf(tmp, sizeof(tmp), it ? "%u file, %s" : "%u file(s), %s", st->files_to_switch, a);
    draw_text_fit(&cv, TB_X + 24, SB_Y + 46, 2, SB_W - 38, COL_TEXT, tmp);

    fmt_human(st->bytes_to_pc, b, sizeof(b));
    draw_card(&cv, TB_X + SB_W + 16, SB_Y, SB_W, SB_H, 12, COL_CARD_SUB, COL_BORDER, 1);
    fill_rrect(&cv, TB_X + SB_W + 26, SB_Y + 14, 4, SB_H - 28, 2, COL_CYAN);
    draw_text(&cv, TB_X + SB_W + 40, SB_Y + 14, 2, COL_CYAN, "Switch -> PC");
    snprintf(tmp, sizeof(tmp), it ? "%u file, %s" : "%u file(s), %s", st->files_to_pc, b);
    draw_text_fit(&cv, TB_X + SB_W + 40, SB_Y + 46, 2, SB_W - 38, COL_TEXT, tmp);

    /* ---- Right Panel: Live Activity Log ---- */
    const int RP_X = 812, RP_Y = 248, RP_W = 436, RP_H = 408;
    draw_card(&cv, RP_X, RP_Y, RP_W, RP_H, 16, COL_CARD, COL_BORDER, 1);
    draw_text(&cv, RP_X + 20, RP_Y + 20, 2, COL_TEXT, it ? "Attivita live" : "Live activity");
    fill_rect(&cv, RP_X + 20, RP_Y + 48, RP_W - 40, 1, COL_BORDER);

    uint32_t max_show = 12;
    uint32_t first = st->log_head > max_show ? st->log_head - max_show : 0;
    int ly = RP_Y + 58;
    int row_idx = 0;
    for (uint32_t i = st->log_head; i > first; i--, ly += 28, row_idx++) {
        if ((row_idx & 1) == 0) {
            fill_rrect(&cv, RP_X + 12, ly - 3, RP_W - 24, 24, 6, COL_ROW_ALT);
        }
        const char *line = st->log[(i - 1) % STATUS_LOG_LINES];
        uint32_t lcol = (i == st->log_head) ? COL_TEXT : COL_TEXT_DIM;
        if (line[0] == '!') lcol = COL_RED;
        else if (strstr(line, "<-")) lcol = COL_EMERALD;
        else if (strstr(line, "->")) lcol = COL_CYAN;
        draw_text_fit(&cv, RP_X + 20, ly + 1, 2, RP_W - 40, lcol, line);
    }

    /* ---- Bottom Footer ---- */
    fill_rect(&cv, 0, 674, UI_W, 46, COL_HEADER);
    fill_rect(&cv, 0, 672, UI_W, 2, COL_BORDER);
    draw_text(&cv, 32, 689, 2, COL_TEXT_DIM,
              it ? "Touch/[L/R] Modalita  [Y] Lingua  [X] IP  [+] Esci"
                 : "Touch/[L/R] Mode  [Y] Language  [X] IP  [+] Exit");
    draw_text(&cv, 896, 689, 2, COL_TEXT_MUTE, "Kai-MTP v3.0  *  Switch 2");
}
