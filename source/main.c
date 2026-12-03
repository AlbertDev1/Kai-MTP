/*
 * Kai-MTP v3.0 Turbo - USB 3.0 MTP + Wi-Fi 6 / LAN Hybrid file transfer for Switch 2.
 * SPDX-License-Identifier: ISC
 *
 * Threads:
 *   main       - 1280x720 HD GUI (Framebuffer RGBA8888), touch + gamepad input
 *   usb_worker - USB MTP responder + Hybrid Turbo vendor opcodes (mtp.c)
 *   net_worker - High-speed HTTP/WebUI/Chunk/Tar server + UDP discovery (net_server.c)
 */
#include <arpa/inet.h>
#include <stdio.h>
#include <string.h>
#include <sys/socket.h>
#include <sys/statvfs.h>
#include <switch.h>

#include "mtp.h"
#include "net_server.h"
#include "status.h"
#include "transport.h"
#include "ui_gfx.h"

#define APP_VERSION "3.0.0"

static volatile int g_stop;
static Thread       g_worker;
static Thread       g_net_worker;

static uint64_t g_sd_free, g_sd_total, g_sd_checked_ms;

static void refresh_sd_space(bool force)
{
    uint64_t now = status_now_ms();
    if (!force && g_sd_checked_ms && now - g_sd_checked_ms < 4000) return;
    g_sd_checked_ms = now;
    struct statvfs v;
    if (statvfs("sdmc:/", &v) == 0) {
        g_sd_total = (uint64_t)v.f_blocks * v.f_frsize;
        g_sd_free  = (uint64_t)v.f_bavail * v.f_frsize;
    }
}

static void worker_main(void *arg)
{
    (void)arg;
    mtp_run();
}

static void net_worker_main(void *arg)
{
    (void)arg;
    net_server_run();
}

static bool query_net_url(char *out, size_t sz)
{
    u32 ip = 0;
    if (R_SUCCEEDED(nifmInitialize(NifmServiceType_User))) {
        Result rc = nifmGetCurrentIpAddress(&ip);
        nifmExit();
        if (R_SUCCEEDED(rc) && ip != 0) {
            char ipstr[32];
            if (inet_ntop(AF_INET, &ip, ipstr, sizeof(ipstr))) {
                snprintf(out, sz, "http://%s:%u", ipstr, (unsigned)NET_DEFAULT_PORT);
                return true;
            }
        }
    }
    return false;
}

/* Tiered TCP buffer configuration: fits easily in Applet Mode (~8 MiB / ~4 MiB)
 * while still giving 1 MiB socket windows to saturate Wi-Fi 6 & Gigabit LAN! */
static bool init_highspeed_sockets(void)
{
    static const SocketInitConfig k_tier1 = {
        .tcp_tx_buf_size     = 0x80000,    /* 512 KiB initial */
        .tcp_rx_buf_size     = 0x80000,
        .tcp_tx_buf_max_size = 0x100000,   /* 1 MiB max (~8 MiB total pool) */
        .tcp_rx_buf_max_size = 0x100000,
        .udp_tx_buf_size     = 0x2400,
        .udp_rx_buf_size     = 0xA500,
        .sb_efficiency       = 4,
        .num_bsd_sessions    = 3,
        .bsd_service_type    = BsdServiceType_User,
    };
    if (R_SUCCEEDED(socketInitialize(&k_tier1))) {
        status_set_tcp_profile("Turbo 1 MiB");
        status_log("NET: TCP buffers = Turbo 1 MiB");
        return true;
    }

    static const SocketInitConfig k_tier2 = {
        .tcp_tx_buf_size     = 0x40000,    /* 256 KiB initial */
        .tcp_rx_buf_size     = 0x40000,
        .tcp_tx_buf_max_size = 0x80000,    /* 512 KiB max (~4 MiB total pool) */
        .tcp_rx_buf_max_size = 0x80000,
        .udp_tx_buf_size     = 0x2400,
        .udp_rx_buf_size     = 0xA500,
        .sb_efficiency       = 4,
        .num_bsd_sessions    = 3,
        .bsd_service_type    = BsdServiceType_User,
    };
    if (R_SUCCEEDED(socketInitialize(&k_tier2))) {
        status_set_tcp_profile("Turbo 512 KiB");
        status_log("NET: TCP buffers = Turbo 512 KiB");
        return true;
    }

    if (R_SUCCEEDED(socketInitializeDefault())) {
        status_set_tcp_profile("Default");
        status_log("NET: TCP buffers = Default (fallback)");
        return true;
    }
    status_set_tcp_profile("Offline");
    return false;
}

static void read_serial(char *out, size_t sz)
{
    /* Use a clean, fixed ASCII USB serial: avoids invalid Switch 2 serial
     * characters that make Windows reject iSerialNumber and avoids exposing
     * the console's hardware serial over USB. */
    snprintf(out, sz, "KAIMTP3000");
}

static void select_mode(xfer_mode_t m)
{
    if (status_get_mode() == m) return;
    status_set_mode(m);
    bool it = (status_get_lang() == UI_LANG_IT);
    const char *nm = m == XFER_MODE_HYBRID ? (it ? "USB + Rete (Hybrid)" : "USB + Net (Hybrid)")
                   : m == XFER_MODE_NET    ? (it ? "Solo Rete" : "Network Only")
                                           : (it ? "Solo USB" : "USB Only");
    status_log(it ? "Modalita: %s" : "Mode: %s", nm);
}

static void toggle_lang(void)
{
    ui_lang_t next = (status_get_lang() == UI_LANG_EN) ? UI_LANG_IT : UI_LANG_EN;
    status_set_lang(next);
    status_log(next == UI_LANG_IT ? "Lingua: Italiano" : "Language: English");
}

int main(int argc, char **argv)
{
    (void)argc; (void)argv;
    status_init();
    status_set_mode(XFER_MODE_HYBRID);
    status_set_lang(UI_LANG_EN);

    /* Init 1280x720 linear RGBA8888 framebuffer (required linear on Switch 2). */
    NWindow *win = nwindowGetDefault();
    Framebuffer fb;
    bool fb_ok = R_SUCCEEDED(framebufferCreate(&fb, win, UI_W, UI_H, PIXEL_FORMAT_RGBA_8888, 2)) &&
                 R_SUCCEEDED(framebufferMakeLinear(&fb));

    padConfigureInput(1, HidNpadStyleSet_NpadStandard);
    PadState pad;
    padInitializeDefault(&pad);
    hidInitializeTouchScreen();

    /* Prevent auto-sleep mid-transfer and boost CPU clocks for max throughput. */
    appletSetMediaPlaybackState(true);
    appletSetCpuBoostMode(ApmCpuBoostMode_FastLoad);

    char serial[32];
    read_serial(serial, sizeof(serial));
    tp_set_serial(serial);
    tp_set_stop_flag(&g_stop);

    /* Start High-Speed Network Server + UDP Discovery (:8080 / :8081). */
    bool sock_ok = init_highspeed_sockets();
    bool net_running = false;
    if (sock_ok) {
        net_config_t ncfg = {
            .root_path = "sdmc:/",
            .port      = NET_DEFAULT_PORT,
            .stop      = &g_stop,
        };
        if (net_server_init(&ncfg) &&
            R_SUCCEEDED(threadCreate(&g_net_worker, net_worker_main, NULL, NULL, 0x20000, 0x2B, -2)) &&
            R_SUCCEEDED(threadStart(&g_net_worker))) {
            net_running = true;
            char url[64] = {0};
            query_net_url(url, sizeof(url));
            status_set_net(url, true);
            if (url[0]) status_log("NET: %s", url);
            else        status_log("NET: listening on :%u", (unsigned)NET_DEFAULT_PORT);
        } else {
            net_server_exit();
            status_log("!! NET: server start failed");
        }
    } else {
        status_log("!! NET: socket init failed");
    }

    /* Start USB MTP + Hybrid Vendor Opcode Responder. */
    static const char version[] = "Kai-MTP " APP_VERSION;
    mtp_config_t cfg = {
        .root_path     = "sdmc:/",
        .storage_desc  = "SD Card",
        .manufacturer  = "Nintendo",
        .model         = "Switch 2",
        .friendly_name = "Nintendo Switch 2",
        .version       = version,
        .serial        = serial,
        .stop          = &g_stop,
    };

    bool worker_running = false;
    Result trc = 0;
    if (!mtp_init(&cfg)) {
        status_set_error("Out of memory allocating transfer buffers.");
    } else if (tp_init() != TP_OK) {
        u32 rc = tp_last_result();
        status_log("!! USB %s: %04u-%04u", tp_last_step(), 2000 + R_MODULE(rc), R_DESCRIPTION(rc));
        if (!net_running) {
            status_set_error("USB setup failed at \"%s\": %04u-%04u (0x%X).",
                             tp_last_step(), 2000 + R_MODULE(rc), R_DESCRIPTION(rc), rc);
        } else {
            status_set_state(ST_WAITING_CABLE);
        }
    } else if (R_FAILED(trc = threadCreate(&g_worker, worker_main, NULL, NULL, 0x20000, 0x2B, -2)) ||
               R_FAILED(trc = threadStart(&g_worker))) {
        status_set_error("Could not start USB thread: %04u-%04u.",
                         2000 + R_MODULE(trc), R_DESCRIPTION(trc));
        tp_exit();
    } else {
        worker_running = true;
    }

    refresh_sd_space(true);
    uint64_t last_draw = 0, last_ip_check = 0;
    bool prev_touched = false;

    while (appletMainLoop()) {
        padUpdate(&pad);
        u64 kdown = padGetButtonsDown(&pad);
        if (kdown & HidNpadButton_Plus) break;

        if (kdown & (HidNpadButton_Left | HidNpadButton_L)) {
            int m = (int)status_get_mode();
            select_mode((xfer_mode_t)((m + 2) % 3));
        }
        if (kdown & (HidNpadButton_Right | HidNpadButton_R)) {
            int m = (int)status_get_mode();
            select_mode((xfer_mode_t)((m + 1) % 3));
        }
        if (kdown & HidNpadButton_Y) {
            toggle_lang();
        }
        if (kdown & HidNpadButton_X) {
            char url[64] = {0};
            if (net_running && query_net_url(url, sizeof(url))) {
                status_set_net(url, true);
                status_log("NET: IP %s", url);
            }
            refresh_sd_space(true);
        }

        /* Touchscreen tap handling */
        HidTouchScreenState touch = {0};
        bool exit_tap = false;
        if (hidGetTouchScreenStates(&touch, 1) > 0 && touch.count > 0) {
            if (!prev_touched) {
                ui_hit_t hit = ui_hit_test((int)touch.touches[0].x, (int)touch.touches[0].y);
                if (hit == UI_HIT_MODE_HYBRID)      select_mode(XFER_MODE_HYBRID);
                else if (hit == UI_HIT_MODE_NET)    select_mode(XFER_MODE_NET);
                else if (hit == UI_HIT_MODE_USB)    select_mode(XFER_MODE_USB);
                else if (hit == UI_HIT_LANG)        toggle_lang();
                else if (hit == UI_HIT_REFRESH) {
                    char url[64] = {0};
                    if (net_running && query_net_url(url, sizeof(url))) {
                        status_set_net(url, true);
                        status_log("NET: IP %s", url);
                    }
                    refresh_sd_space(true);
                } else if (hit == UI_HIT_EXIT) {
                    exit_tap = true;
                }
            }
            prev_touched = true;
        } else {
            prev_touched = false;
        }
        if (exit_tap) break;

        uint64_t now = status_now_ms();
        if (now - last_draw >= 66) {   /* ~15 Hz UI redraw: smooth & low CPU overhead */
            last_draw = now;
            app_status_t st;
            status_snapshot(&st);
            bool busy = (st.state == ST_TRANSFER || st.net_clients > 0);
            if (!busy || g_sd_checked_ms == 0) refresh_sd_space(false);
            if (net_running && !busy && now - last_ip_check >= 5000) {
                last_ip_check = now;
                char url[64] = {0};
                if (query_net_url(url, sizeof(url))) status_set_net(url, true);
            }
            if (fb_ok) {
                u32 stride = 0;
                uint32_t *pix = (uint32_t *)framebufferBegin(&fb, &stride);
                if (pix) {
                    ui_render(pix, stride, &st, g_sd_free, g_sd_total, APP_VERSION);
                    framebufferEnd(&fb);
                }
            }
        }
        svcSleepThread(16000000ull);
    }

    /* Clean shutdown */
    g_stop = 1;
    if (net_running) {
        threadWaitForExit(&g_net_worker);
        threadClose(&g_net_worker);
        net_server_exit();
    }
    if (sock_ok) socketExit();
    if (worker_running) {
        threadWaitForExit(&g_worker);
        threadClose(&g_worker);
        tp_exit();
    }
    mtp_exit();
    if (fb_ok) framebufferClose(&fb);
    appletSetCpuBoostMode(ApmCpuBoostMode_Normal);
    appletSetMediaPlaybackState(false);
    return 0;
}
