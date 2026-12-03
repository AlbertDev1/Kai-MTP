/*
 * OunceMTP - High-speed HTTP / WebUI / Multi-Stream Turbo server.
 * SPDX-License-Identifier: ISC
 *
 * Runs alongside USB MTP over Switch 2's Wi-Fi 6 or Gigabit Ethernet (port 8080):
 *  - GET  /                                 Embedded dark-mode WebUI (drag & drop)
 *  - GET  /api/info                         Device & SD status JSON
 *  - GET  /api/list?path=/...               Directory listing JSON
 *  - GET  /dl/<path>                        High-speed download (8 MiB ring + Range)
 *  - PUT  /api/upload?path=/...             Streaming upload (8 MiB async ring)
 *  - PUT  /api/chunk?path=/...&offset=N     Parallel multi-stream chunk upload
 *  - POST /api/commit?path=/...&size=N      Finalize multi-stream chunked file
 *  - POST /api/tar?path=/...                Streaming USTAR .tar extractor
 *  - POST /api/mkdir?path=/...              Create directory
 *  - POST /api/rename?from=/...&to=/...     Rename / move
 *  - DELETE /api/delete?path=/...           Recursive delete
 */
#ifndef OUNCEMTP_NET_SERVER_H
#define OUNCEMTP_NET_SERVER_H

#include <stdbool.h>
#include <stdint.h>

#define NET_DEFAULT_PORT 8080u

typedef struct {
    const char   *root_path;   /* e.g. "sdmc:/" (with or without trailing /) */
    uint16_t      port;        /* 0 -> NET_DEFAULT_PORT (8080)               */
    volatile int *stop;        /* server exits when *stop != 0               */
} net_config_t;

bool net_server_init(const net_config_t *cfg);
void net_server_run(void);
void net_server_exit(void);

#endif
