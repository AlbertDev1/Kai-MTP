/*
 * Host harness for testing OunceMTP's HTTP / Turbo network server + ringio
 * with ASan/UBSan on Linux/macOS.
 * SPDX-License-Identifier: ISC
 *
 * usage: host_net <root_dir> <port>
 */
#include "../source/net_server.h"
#include "../source/status.h"

#include <signal.h>
#include <stdio.h>
#include <stdlib.h>

static volatile int g_stop;
static void on_sig(int s) { (void)s; g_stop = 1; }

int main(int argc, char **argv)
{
    if (argc < 3) {
        fprintf(stderr, "usage: %s <root_dir> <port>\n", argv[0]);
        return 2;
    }
    signal(SIGINT, on_sig);
    signal(SIGTERM, on_sig);
    signal(SIGPIPE, SIG_IGN);

    status_init();
    net_config_t cfg = {
        .root_path = argv[1],
        .port      = (uint16_t)atoi(argv[2]),
        .stop      = &g_stop,
    };
    if (!net_server_init(&cfg)) {
        fprintf(stderr, "net_server_init failed\n");
        return 1;
    }
    fprintf(stderr, "READY\n");
    fflush(stderr);
    net_server_run();
    net_server_exit();
    return 0;
}
