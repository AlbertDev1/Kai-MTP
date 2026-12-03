/*
 * Kai-MTP - High-speed HTTP / WebUI / Multi-Stream Turbo server.
 * SPDX-License-Identifier: ISC
 */
#include "net_server.h"
#include "ringio.h"
#include "shared_file.h"
#include "status.h"

#include <arpa/inet.h>
#include <ctype.h>
#include <dirent.h>
#include <errno.h>
#include <fcntl.h>
#include <netinet/in.h>
#include <netinet/tcp.h>
#include <poll.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <strings.h>
#include <sys/socket.h>
#include <sys/stat.h>
#include <sys/statvfs.h>
#include <sys/time.h>
#include <unistd.h>

#ifdef __SWITCH__
#include <switch.h>
#else
#include <pthread.h>
#endif

#define NET_MAX_WORKERS     6
#define NET_PATH_MAX        1024
#define NET_HDR_MAX         8192
#define NET_SOCK_BUF_SZ     (1 * 1024 * 1024)
#define NET_CHUNK_IO_SZ     (2u << 20)   /* 2 MiB staging: halves SD lock contention with USB 3.0 */
#define NET_DISCOVERY_PORT  8081u

/* ---- portable mutex/thread wrappers ------------------------------------- */

#ifdef __SWITCH__
typedef Mutex net_mutex_t;
static void nm_init(net_mutex_t *m)   { mutexInit(m); }
static void nm_lock(net_mutex_t *m)   { mutexLock(m); }
static void nm_unlock(net_mutex_t *m) { mutexUnlock(m); }
#else
typedef pthread_mutex_t net_mutex_t;
static void nm_init(net_mutex_t *m)   { pthread_mutex_init(m, NULL); }
static void nm_lock(net_mutex_t *m)   { pthread_mutex_lock(m); }
static void nm_unlock(net_mutex_t *m) { pthread_mutex_unlock(m); }
#endif

static net_config_t  g_cfg;
static char          g_root[NET_PATH_MAX];
static int           g_listen_fd = -1;
static int           g_udp_fd    = -1;

typedef struct {
    int  fd;
    bool busy;
#ifdef __SWITCH__
    Thread thread;
#else
    pthread_t thread;
#endif
    bool joinable;
} worker_slot_t;

static net_mutex_t   g_wk_lock;
static worker_slot_t g_workers[NET_MAX_WORKERS];

static bool stop_requested(void) { return g_cfg.stop && *g_cfg.stop; }

/* ---- embedded dark-mode WebUI ------------------------------------------- */

static const char k_webui_html[] =
"<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\">"
"<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">"
"<title>Kai-MTP — Switch 2 Web Transfer</title><style>"
":root{--bg:#080c14;--bg2:#0f172a;--card:#131c2e;--card2:#182338;--bd:#24324a;--tx:#f1f5f9;--dim:#94a3b8;--ac:#38bdf8;--gr:#10b981;--rd:#ef4444}"
"*{box-sizing:border-box}body{margin:0;min-height:100vh;font-family:system-ui,-apple-system,Segoe UI,sans-serif;background:linear-gradient(180deg,var(--bg),var(--bg2));color:var(--tx);padding:24px}"
".wrap{max-width:980px;margin:0 auto}header{display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:12px;margin-bottom:20px}"
".brand{display:flex;align-items:center;gap:12px}.logo{width:34px;height:34px;border-radius:9px;background:linear-gradient(135deg,var(--ac),var(--gr));display:grid;place-items:center;font-weight:900;color:#06101c;font-size:18px;box-shadow:0 0 18px rgba(56,189,248,.3)}"
"h1{margin:0;font-size:23px;letter-spacing:-.3px;color:var(--tx)}h1 span{display:inline-block;margin-left:8px;padding:3px 9px;border-radius:999px;background:rgba(56,189,248,.14);border:1px solid rgba(56,189,248,.35);color:var(--ac);font-size:11px;font-weight:700;vertical-align:middle}"
".pill{background:var(--card);border:1px solid var(--bd);border-radius:999px;padding:7px 15px;font-size:13px;color:var(--dim)}"
".pill b{color:var(--gr)}"
".drop{border:2px dashed var(--bd);border-radius:14px;padding:30px;text-align:center;background:var(--card);cursor:pointer;transition:.18s;margin-bottom:18px}"
".drop:hover,.drop.over{border-color:var(--ac);background:var(--card2);box-shadow:0 0 0 4px rgba(56,189,248,.08)}.drop b{color:var(--ac)}"
".bar-row{display:flex;gap:8px;align-items:center;margin-bottom:12px;flex-wrap:wrap}"
".crumbs{flex:1;font-size:14px;color:var(--dim);background:var(--card);border:1px solid var(--bd);border-radius:9px;padding:8px 12px}.crumbs a{color:var(--ac);text-decoration:none;cursor:pointer;font-weight:500}.crumbs a:hover{text-decoration:underline}"
"button{background:var(--card);color:var(--tx);border:1px solid var(--bd);border-radius:9px;padding:8px 14px;cursor:pointer;font-size:13px;font-weight:600;transition:.15s}"
"button:hover{border-color:var(--ac);background:var(--card2)}button.pri{background:linear-gradient(135deg,var(--ac),var(--gr));color:#06101c;border:0}"
"button.del:hover{border-color:var(--rd);color:var(--rd);background:rgba(239,68,68,.08)}"
"#prog{display:none;background:var(--card);border:1px solid rgba(56,189,248,.4);border-radius:12px;padding:14px 16px;margin-bottom:16px}"
".pbar{height:10px;background:#0b1220;border-radius:999px;overflow:hidden;margin:9px 0}"
".pfill{height:100%;width:0%;background:linear-gradient(90deg,var(--ac),var(--gr));border-radius:999px;transition:width .1s}"
".pmeta{display:flex;justify-content:space-between;font-size:12px;color:var(--dim)}#pspd{color:var(--ac);font-weight:700}"
"table{width:100%;border-collapse:collapse;background:var(--card);border:1px solid var(--bd);border-radius:12px;overflow:hidden}"
"th,td{padding:11px 15px;text-align:left;border-bottom:1px solid var(--bd);font-size:14px}th{color:var(--dim);font-weight:600;font-size:11px;letter-spacing:.06em;text-transform:uppercase;background:#0f1728}"
"tr:last-child td{border-bottom:0}tr:hover td{background:var(--card2)}"
"a.nm{color:var(--tx);text-decoration:none;cursor:pointer}a.nm:hover{color:var(--ac)}"
".sz{color:var(--dim);white-space:nowrap;width:115px;text-align:right;font-variant-numeric:tabular-nums}.act{white-space:nowrap;width:136px;text-align:right}"
"</style></head><body><div class=\"wrap\">"
"<header><div class=\"brand\"><div class=\"logo\">K</div><h1>Kai-MTP<span>v3.0 TURBO</span></h1></div><div class=\"pill\" id=\"info\">Loading...</div></header>"
"<div class=\"drop\" id=\"drop\"><b>Drop files or folders here</b> or click to browse<br>"
"<span style=\"font-size:12px;color:var(--dim)\">Direct high-speed Wi-Fi 6 / Gigabit LAN transfer &bull; Supports &gt;4 GiB files</span>"
"<input type=\"file\" id=\"pick\" multiple style=\"display:none\"></div>"
"<div id=\"prog\"><div class=\"pmeta\"><span id=\"pname\">Uploading...</span><span id=\"pspd\">0 MiB/s</span></div>"
"<div class=\"pbar\"><div class=\"pfill\" id=\"pfill\"></div></div>"
"<div class=\"pmeta\"><span id=\"pbytes\">0 / 0</span><span id=\"peta\"></span></div></div>"
"<div class=\"bar-row\"><div class=\"crumbs\" id=\"crumbs\"></div>"
"<button class=\"pri\" onclick=\"mkDir()\">+ New Folder</button><button onclick=\"loadDir(cur)\">Refresh</button></div>"
"<table><thead><tr><th>Name</th><th class=\"sz\">Size</th><th class=\"act\">Actions</th></tr></thead>"
"<tbody id=\"list\"></tbody></table></div><script>"
"let cur='/';const $=id=>document.getElementById(id);"
"function fmt(b){if(b>=1073741824)return(b/1073741824).toFixed(2)+' GiB';if(b>=1048576)return(b/1048576).toFixed(1)+' MiB';if(b>=1024)return(b/1024).toFixed(1)+' KiB';return b+' B';}"
"function join(a,b){return(a==='/'?'':a)+'/'+b;}"
"async function loadInfo(){try{const r=await fetch('/api/info');const j=await r.json();$('info').innerHTML='SD Free: <b>'+fmt(j.sd_free)+'</b> / '+fmt(j.sd_total);}catch(e){}}"
"async function loadDir(p){cur=decodeURIComponent(p||'/');let parts=cur.split('/').filter(Boolean);let h='<a onclick=\"loadDir(\\'/\\')\">sdmc:</a> / ';let acc='';"
"for(let s of parts){acc+='/'+s;let t=acc;let es=s.replace(/[&<>\"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','\"':'&quot;',\"'\":'&#39;'}[c]));h+='<a onclick=\"loadDir(\\''+encodeURIComponent(t)+'\\')\">'+es+'</a> / ';}"
"$('crumbs').innerHTML=h;"
"const r=await fetch('/api/list?path='+encodeURIComponent(cur));const arr=await r.json();"
"arr.sort((a,b)=>(b.is_dir-a.is_dir)||a.name.localeCompare(b.name));let rows='';"
"if(cur!=='/'){let up=cur.replace(/\\/[^\\/]+$/,'')||'/';rows+='<tr><td colspan=\"3\"><a class=\"nm\" onclick=\"loadDir(\\''+encodeURIComponent(up)+'\\')\">.. (parent)</a></td></tr>';}"
"for(let e of arr){let full=join(cur,e.name);let esc=e.name.replace(/[&<>\"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','\"':'&quot;',\"'\":'&#39;'}[c]));"
"let nm=e.is_dir?'<a class=\"nm\" onclick=\"loadDir(\\''+encodeURIComponent(full)+'\\')\">&#128193; '+esc+'</a>':'<a class=\"nm\" href=\"/dl'+full.split('/').map(encodeURIComponent).join('/')+'\">&#128196; '+esc+'</a>';"
"let act=(e.is_dir?'':'<a href=\"/dl'+full.split('/').map(encodeURIComponent).join('/')+'\"><button>Get</button></a> ')+'<button class=\"del\" onclick=\"delItem(\\''+encodeURIComponent(full)+'\\')\">Del</button>';"
"rows+='<tr><td>'+nm+'</td><td class=\"sz\">'+(e.is_dir?'Folder':fmt(e.size))+'</td><td class=\"act\">'+act+'</td></tr>';}"
"$('list').innerHTML=rows||'<tr><td colspan=\"3\" style=\"color:var(--dim);text-align:center\">Empty folder</td></tr>';loadInfo();}"
"async function mkDir(){let n=prompt('Folder name:');if(!n)return;await fetch('/api/mkdir?path='+encodeURIComponent(join(cur,n)),{method:'POST'});loadDir(cur);}"
"async function delItem(p){p=decodeURIComponent(p);if(!confirm('Delete '+p+'?'))return;await fetch('/api/delete?path='+encodeURIComponent(p),{method:'DELETE'});loadDir(cur);}"
"function uploadOne(file,relPath){return new Promise((res,rej)=>{const x=new XMLHttpRequest();const t0=performance.now();"
"$('prog').style.display='block';$('pname').textContent=relPath;$('pfill').style.width='0%';"
"x.upload.onprogress=e=>{if(!e.lengthComputable)return;const dt=(performance.now()-t0)/1000;const spd=dt>0?e.loaded/dt:0;"
"const pct=e.total?e.loaded*100/e.total:100;$('pfill').style.width=pct.toFixed(1)+'%';"
"$('pspd').textContent=(spd/1048576).toFixed(1)+' MiB/s';$('pbytes').textContent=fmt(e.loaded)+' / '+fmt(e.total);"
"const rem=spd>0?Math.round((e.total-e.loaded)/spd):0;$('peta').textContent='ETA '+Math.floor(rem/60)+':'+String(rem%60).padStart(2,'0');};"
"x.onload=()=>x.status>=200&&x.status<300?res():rej(new Error('HTTP '+x.status));x.onerror=()=>rej(new Error('Network error'));"
"x.open('PUT','/api/upload?path='+encodeURIComponent(join(cur,relPath)));x.send(file);});}"
"async function handleQueue(items){try{for(const it of items)await uploadOne(it.file,it.rel);}catch(e){alert('Upload failed: '+e.message);}$('prog').style.display='none';loadDir(cur);}"
"async function walkEntry(ent,pfx,out){if(ent.isFile){const f=await new Promise((r,j)=>ent.file(r,j));out.push({file:f,rel:pfx+ent.name});}"
"else if(ent.isDirectory){const rd=ent.createReader();let batch;do{batch=await new Promise((r,j)=>rd.readEntries(r,j));for(const c of batch)await walkEntry(c,pfx+ent.name+'/',out);}while(batch.length);}}"
"const drop=$('drop');drop.onclick=()=>$('pick').click();$('pick').onchange=e=>{const q=[...e.target.files].map(f=>({file:f,rel:f.name}));e.target.value='';if(q.length)handleQueue(q);};"
"drop.ondragover=e=>{e.preventDefault();drop.classList.add('over');};drop.ondragleave=()=>drop.classList.remove('over');"
"drop.ondrop=async e=>{e.preventDefault();drop.classList.remove('over');const out=[];const items=[...e.dataTransfer.items];"
"for(const it of items){const ent=it.webkitGetAsEntry&&it.webkitGetAsEntry();if(ent)await walkEntry(ent,'',out);else if(it.kind==='file'){const f=it.getAsFile();if(f)out.push({file:f,rel:f.name});}}"
"if(out.length)handleQueue(out);};loadDir('/');</script></body></html>";

/* ---- small helpers ------------------------------------------------------ */

static void fmt_size_str(uint64_t n, char *out, size_t sz)
{
    if (n >= (1ull << 30))      snprintf(out, sz, "%.2f GiB", (double)n / (1ull << 30));
    else if (n >= (1ull << 20)) snprintf(out, sz, "%.1f MiB", (double)n / (1ull << 20));
    else if (n >= 1024)         snprintf(out, sz, "%.1f KiB", (double)n / 1024);
    else                        snprintf(out, sz, "%llu B", (unsigned long long)n);
}

static const char *path_basename(const char *p)
{
    const char *s = strrchr(p, '/');
    return (s && s[1]) ? s + 1 : p;
}

static int hex_val(int c)
{
    if (c >= '0' && c <= '9') return c - '0';
    if (c >= 'a' && c <= 'f') return c - 'a' + 10;
    if (c >= 'A' && c <= 'F') return c - 'A' + 10;
    return -1;
}

static void url_decode(const char *in, size_t in_len, char *out, size_t out_sz)
{
    size_t o = 0;
    for (size_t i = 0; i < in_len && o + 1 < out_sz; i++) {
        if (in[i] == '%' && i + 2 < in_len) {
            int hi = hex_val((unsigned char)in[i + 1]);
            int lo = hex_val((unsigned char)in[i + 2]);
            if (hi >= 0 && lo >= 0) {
                out[o++] = (char)((hi << 4) | lo);
                i += 2;
                continue;
            }
        }
        out[o++] = in[i];
    }
    out[o] = 0;
}

/* Extracts query parameter `key` from `query` (everything after '?'). */
static bool query_param(const char *query, const char *key, char *out, size_t out_sz)
{
    if (!query) return false;
    size_t klen = strlen(key);
    const char *p = query;
    while (*p) {
        const char *amp = strchr(p, '&');
        size_t len = amp ? (size_t)(amp - p) : strlen(p);
        if (len > klen && strncmp(p, key, klen) == 0 && p[klen] == '=') {
            url_decode(p + klen + 1, len - klen - 1, out, out_sz);
            return true;
        }
        if (!amp) break;
        p = amp + 1;
    }
    return false;
}

/* Sanitizes a relative SD path and builds an absolute path under g_root.
 * Rejects any ".." traversal component. */
static bool resolve_sd_path(const char *rel, char *out, size_t out_sz, bool sanitize_chars)
{
    char clean[NET_PATH_MAX];
    size_t co = 0;
    const char *p = rel ? rel : "";
    while (*p == '/' || *p == '\\') p++;

    while (*p) {
        const char *end = p;
        while (*end && *end != '/' && *end != '\\') end++;
        size_t clen = (size_t)(end - p);
        if (clen > 0) {
            if (clen == 2 && p[0] == '.' && p[1] == '.') return false; /* traversal! */
            if (!(clen == 1 && p[0] == '.')) {
                if (co + 1 + clen + 1 >= sizeof(clean)) return false;
                clean[co++] = '/';
                size_t seg_start = co;
                for (size_t i = 0; i < clen; i++) {
                    unsigned char c = (unsigned char)p[i];
                    if (sanitize_chars && (c == ':' || c == '*' || c == '?' ||
                        c == '"' || c == '<' || c == '>' || c == '|' || c < 0x20))
                        c = '_';
                    clean[co++] = (char)c;
                }
                if (sanitize_chars) {
                    while (co > seg_start && (clean[co - 1] == '.' || clean[co - 1] == ' '))
                        co--;
                    if (co == seg_start) return false;
                }
            }
        }
        p = *end ? end + 1 : end;
    }
    clean[co] = 0;

    int w = snprintf(out, out_sz, "%s%s", g_root, co ? clean : "/");
    return w > 0 && (size_t)w < out_sz;
}

static void mkdir_parents(const char *full_path)
{
    char tmp[NET_PATH_MAX];
    size_t root_len = strlen(g_root);
    snprintf(tmp, sizeof(tmp), "%s", full_path);
    for (char *p = tmp + root_len + 1; *p; p++) {
        if (*p == '/') {
            *p = 0;
            mkdir(tmp, 0777);
            *p = '/';
        }
    }
}

static int rm_rf_net(const char *path)
{
    struct stat st;
    if (stat(path, &st) != 0) return -1;
    if (!S_ISDIR(st.st_mode)) return unlink(path);
    DIR *d = opendir(path);
    if (!d) return -1;
    int rc = 0;
    char *child = malloc(NET_PATH_MAX);
    if (!child) { closedir(d); return -1; }
    struct dirent *e;
    while ((e = readdir(d)) != NULL) {
        if (!strcmp(e->d_name, ".") || !strcmp(e->d_name, "..")) continue;
        snprintf(child, NET_PATH_MAX, "%s/%s", path, e->d_name);
        if (rm_rf_net(child) != 0) rc = -1;
    }
    closedir(d);
    free(child);
    if (rmdir(path) != 0) rc = -1;
    return rc;
}

/* ---- socket helpers ----------------------------------------------------- */

static void tune_socket(int fd)
{
    int one = 1;
    setsockopt(fd, IPPROTO_TCP, TCP_NODELAY, &one, sizeof(one));
    int bsz = NET_SOCK_BUF_SZ;
    setsockopt(fd, SOL_SOCKET, SO_RCVBUF, &bsz, sizeof(bsz));
    setsockopt(fd, SOL_SOCKET, SO_SNDBUF, &bsz, sizeof(bsz));
    struct timeval tv = { 30, 0 };
    setsockopt(fd, SOL_SOCKET, SO_RCVTIMEO, &tv, sizeof(tv));
    setsockopt(fd, SOL_SOCKET, SO_SNDTIMEO, &tv, sizeof(tv));
}

static bool send_all(int fd, const void *buf, size_t n)
{
    const uint8_t *p = (const uint8_t *)buf;
    while (n) {
        if (stop_requested()) return false;
        ssize_t w = send(fd, p, n, 0);
        if (w <= 0) {
            if (w < 0 && errno == EINTR) continue;
            return false;
        }
        p += w;
        n -= (size_t)w;
    }
    return true;
}

static void send_status(int fd, int code, const char *reason, const char *ctype, const void *body, size_t blen)
{
    char hdr[512];
    int n = snprintf(hdr, sizeof(hdr),
        "HTTP/1.1 %d %s\r\n"
        "Content-Type: %s\r\n"
        "Content-Length: %zu\r\n"
        "Connection: close\r\n"
        "Access-Control-Allow-Origin: *\r\n\r\n",
        code, reason, ctype, blen);
    if (n > 0 && send_all(fd, hdr, (size_t)n) && blen > 0)
        send_all(fd, body, blen);
}

static void send_json_ok(int fd, const char *json)
{
    send_status(fd, 200, "OK", "application/json", json, strlen(json));
}

static void send_err(int fd, int code, const char *reason, const char *msg)
{
    send_status(fd, code, reason, "text/plain", msg, strlen(msg));
}

static ssize_t recv_some(int fd, uint8_t *buf, size_t max_len)
{
    for (;;) {
        if (stop_requested()) return -1;
        ssize_t r = recv(fd, buf, max_len, 0);
        if (r < 0 && errno == EINTR) continue;
        return r;
    }
}

/* ---- JSON string escape helper ------------------------------------------ */

static size_t json_escape(const char *s, char *out, size_t out_sz)
{
    size_t o = 0;
    for (; *s && o + 6 < out_sz; s++) {
        unsigned char c = (unsigned char)*s;
        if (c == '"' || c == '\\') { out[o++] = '\\'; out[o++] = (char)c; }
        else if (c == '\n') { out[o++] = '\\'; out[o++] = 'n'; }
        else if (c == '\r') { out[o++] = '\\'; out[o++] = 'r'; }
        else if (c == '\t') { out[o++] = '\\'; out[o++] = 't'; }
        else if (c < 0x20)  { o += (size_t)snprintf(out + o, out_sz - o, "\\u%04x", c); }
        else                { out[o++] = (char)c; }
    }
    out[o] = 0;
    return o;
}

/* ---- HTTP request handlers ---------------------------------------------- */

/* POST /api/open?path=/foo.bin&total=12345&mode=w|r
 * Opens a shared file slot so both Wi-Fi/LAN TCP workers and the USB MTP
 * worker (OP_TurboWriteChunk 0x9F01 / OP_TurboReadChunk 0x9F02) can transfer
 * chunks of the exact same file simultaneously! */
static void handle_open(int cfd, const char *query)
{
    char rel[NET_PATH_MAX], tot_s[32], mode_s[8] = "w";
    if (!query_param(query, "path", rel, sizeof(rel))) {
        send_err(cfd, 400, "Bad Request", "Missing path");
        return;
    }
    query_param(query, "mode", mode_s, sizeof(mode_s));
    bool read_only = (mode_s[0] == 'r' || mode_s[0] == 'R');
    uint64_t total = query_param(query, "total", tot_s, sizeof(tot_s)) ? strtoull(tot_s, NULL, 10) : UINT64_MAX;

    char full[NET_PATH_MAX];
    if (!resolve_sd_path(rel, full, sizeof(full), !read_only)) {
        send_err(cfd, 400, "Bad Request", "Invalid path");
        return;
    }
    if (!read_only) mkdir_parents(full);

    uint64_t fsize = 0;
    int slot = sf_open(full, total, read_only, &fsize);
    if (slot < 0) {
        send_err(cfd, read_only ? 404 : 503, read_only ? "Not Found" : "Service Unavailable",
                 "Could not open shared file slot");
        return;
    }
    char resp[128];
    snprintf(resp, sizeof(resp), "{\"ok\":true,\"slot\":%d,\"size\":%llu}",
             slot, (unsigned long long)fsize);
    send_json_ok(cfd, resp);
}

static void handle_info(int cfd)
{
    struct statvfs v;
    uint64_t total = 0, avail = 0;
    char root_slash[NET_PATH_MAX + 2];
    snprintf(root_slash, sizeof(root_slash), "%s/", g_root);
    if (statvfs(root_slash, &v) == 0) {
        total = (uint64_t)v.f_blocks * v.f_frsize;
        avail = (uint64_t)v.f_bavail * v.f_frsize;
    }
    app_status_t st;
    status_snapshot(&st);
    char body[512], tcp_esc[64];
    json_escape(st.tcp_profile, tcp_esc, sizeof(tcp_esc));
    snprintf(body, sizeof(body),
        "{\"version\":\"3.0.0\",\"sd_free\":%llu,\"sd_total\":%llu,\"usb_mps\":%u,\"mode\":%u,\"tcp_profile\":\"%s\"}",
        (unsigned long long)avail, (unsigned long long)total,
        (unsigned)st.usb_speed_mps, (unsigned)st.mode, tcp_esc);
    send_json_ok(cfd, body);
}

static void handle_list(int cfd, const char *query)
{
    char rel[NET_PATH_MAX] = "/";
    query_param(query, "path", rel, sizeof(rel));
    char full[NET_PATH_MAX];
    if (!resolve_sd_path(rel, full, sizeof(full), false)) {
        send_err(cfd, 400, "Bad Request", "Invalid path");
        return;
    }
    DIR *d = opendir(full);
    if (!d) {
        send_err(cfd, 404, "Not Found", "Cannot open directory");
        return;
    }

    size_t cap = 4096, len = 0;
    char *buf = malloc(cap);
    if (!buf) { closedir(d); send_err(cfd, 500, "Internal Server Error", "OOM"); return; }
    buf[len++] = '[';

    struct dirent *e;
    bool first = true;
    char *cp = malloc(NET_PATH_MAX);
    char esc[1024];
    while (cp && (e = readdir(d)) != NULL) {
        if (!strcmp(e->d_name, ".") || !strcmp(e->d_name, "..")) continue;
        size_t fl = strlen(full);
        int cw = snprintf(cp, NET_PATH_MAX, "%s%s%s", full, (fl && full[fl - 1] == '/') ? "" : "/", e->d_name);
        if (cw <= 0 || cw >= NET_PATH_MAX) continue;
        struct stat st;
        if (stat(cp, &st) != 0) continue;
        bool is_dir = S_ISDIR(st.st_mode);
        uint64_t sz = is_dir ? 0 : (uint64_t)st.st_size;
        json_escape(e->d_name, esc, sizeof(esc));
        size_t need = strlen(esc) + 96;
        if (len + need + 4 > cap) {
            cap *= 2;
            char *nb = realloc(buf, cap);
            if (!nb) break;
            buf = nb;
        }
        len += (size_t)snprintf(buf + len, cap - len,
            "%s{\"name\":\"%s\",\"is_dir\":%s,\"size\":%llu,\"mtime\":%lld}",
            first ? "" : ",", esc, is_dir ? "true" : "false",
            (unsigned long long)sz, (long long)st.st_mtime);
        first = false;
    }
    free(cp);
    closedir(d);
    buf[len++] = ']';
    buf[len] = 0;
    send_status(cfd, 200, "OK", "application/json", buf, len);
    free(buf);
}

static void handle_download(int cfd, const char *raw_path, const char *range_hdr)
{
    char rel[NET_PATH_MAX];
    url_decode(raw_path, strlen(raw_path), rel, sizeof(rel));
    char full[NET_PATH_MAX];
    if (!resolve_sd_path(rel, full, sizeof(full), false)) {
        send_err(cfd, 400, "Bad Request", "Invalid path");
        return;
    }

    uint64_t fsize = 0;
    int fd = -1;
#ifdef __SWITCH__
    bool use_fs = false;
    FsFile fs_file;
    memset(&fs_file, 0, sizeof(fs_file));
    FsFileSystem *fs = fsdevGetDeviceFileSystem("sdmc");
    const char *fp = (strncmp(full, "sdmc:", 5) == 0) ? full + 5 : full;
    if (fs && fp[0] == '/' && strlen(fp) < FS_MAX_PATH) {
        char fs_path[FS_MAX_PATH];
        snprintf(fs_path, sizeof(fs_path), "%s", fp);
        FsDirEntryType etype;
        if (R_FAILED(fsFsGetEntryType(fs, fs_path, &etype)) || etype == FsDirEntryType_Dir) {
            send_err(cfd, 404, "Not Found", "File not found");
            return;
        }
        if (R_SUCCEEDED(fsFsOpenFile(fs, fs_path, FsOpenMode_Read, &fs_file))) {
            s64 sz64 = 0;
            if (R_SUCCEEDED(fsFileGetSize(&fs_file, &sz64))) {
                fsize = (uint64_t)sz64;
                use_fs = true;
            } else {
                fsFileClose(&fs_file);
            }
        }
    }
    if (!use_fs)
#endif
    {
        fd = open(full, O_RDONLY);
        struct stat st;
        if (fd < 0 || fstat(fd, &st) != 0 || S_ISDIR(st.st_mode)) {
            if (fd >= 0) close(fd);
            send_err(cfd, 404, "Not Found", "File not found");
            return;
        }
        fsize = (uint64_t)st.st_size;
    }

    uint64_t start = 0, end = fsize > 0 ? fsize - 1 : 0;
    bool partial = false;
    if (range_hdr && strncasecmp(range_hdr, "bytes=", 6) == 0) {
        const char *r = range_hdr + 6;
        char *ep = NULL;
        unsigned long long s = strtoull(r, &ep, 10);
        if (ep && *ep == '-') {
            start = s;
            if (ep[1] >= '0' && ep[1] <= '9') {
                unsigned long long e = strtoull(ep + 1, NULL, 10);
                if (e < fsize) end = e;
            }
            if (start >= fsize) {
#ifdef __SWITCH__
                if (use_fs) fsFileClose(&fs_file);
#endif
                if (fd >= 0) close(fd);
                char hdr[128];
                int n = snprintf(hdr, sizeof(hdr),
                    "HTTP/1.1 416 Range Not Satisfiable\r\nContent-Range: bytes */%llu\r\nContent-Length: 0\r\nConnection: close\r\n\r\n",
                    (unsigned long long)fsize);
                send_all(cfd, hdr, (size_t)n);
                return;
            }
            if (end < start) end = fsize - 1;
            partial = true;
        }
    }

    uint64_t send_len = fsize == 0 ? 0 : (end - start + 1);
    if (fd >= 0 && start && lseek(fd, (off_t)start, SEEK_SET) < 0) {
        close(fd);
        send_err(cfd, 500, "Internal Server Error", "Seek failed");
        return;
    }

    const char *base = path_basename(full);
    char safe_base[256];
    size_t sb = 0;
    for (const char *p = base; *p && sb + 1 < sizeof(safe_base); p++) {
        unsigned char c = (unsigned char)*p;
        safe_base[sb++] = (c == '"' || c == '\\' || c < 0x20) ? '_' : (char)c;
    }
    safe_base[sb] = 0;
    char hdr[768];
    int hn;
    if (partial) {
        hn = snprintf(hdr, sizeof(hdr),
            "HTTP/1.1 206 Partial Content\r\n"
            "Content-Type: application/octet-stream\r\n"
            "Accept-Ranges: bytes\r\n"
            "Content-Range: bytes %llu-%llu/%llu\r\n"
            "Content-Length: %llu\r\n"
            "Connection: close\r\n\r\n",
            (unsigned long long)start, (unsigned long long)end, (unsigned long long)fsize,
            (unsigned long long)send_len);
    } else {
        hn = snprintf(hdr, sizeof(hdr),
            "HTTP/1.1 200 OK\r\n"
            "Content-Type: application/octet-stream\r\n"
            "Accept-Ranges: bytes\r\n"
            "Content-Disposition: attachment; filename=\"%s\"\r\n"
            "Content-Length: %llu\r\n"
            "Connection: close\r\n\r\n",
            safe_base, (unsigned long long)send_len);
    }
    if (!send_all(cfd, hdr, (size_t)hn) || send_len == 0) {
#ifdef __SWITCH__
        if (use_fs) fsFileClose(&fs_file);
#endif
        if (fd >= 0) close(fd);
        return;
    }

    bool ok = true;
    status_net_begin(DIR_TO_PC, base, partial ? fsize : send_len);
#ifdef __SWITCH__
    if (use_fs) {
        /* Direct Horizon OS FsFile reads: bypasses newlib fs_dev completely
         * with zero lock contention against concurrent USB 3.0 reads! */
        const uint32_t bsz = 1u << 20;
        uint8_t *buf = aligned_alloc(0x1000, bsz);
        uint64_t cur_off = start, rem = send_len;
        if (!buf) ok = false;
        while (ok && rem > 0) {
            uint32_t want = rem < bsz ? (uint32_t)rem : bsz;
            u64 got64 = 0;
            if (R_FAILED(fsFileRead(&fs_file, (s64)cur_off, buf, want, FsReadOption_None, &got64)) || got64 == 0) {
                ok = false;
                break;
            }
            if (!send_all(cfd, buf, (size_t)got64)) { ok = false; break; }
            cur_off += got64;
            rem -= got64;
            status_net_add_bytes(DIR_TO_PC, got64);
        }
        free(buf);
        fsFileClose(&fs_file);
    } else
#endif
    {
        ringio_t ring;
        if (!partial && send_len >= (256u << 10) && ring_reader_start(&ring, fd, send_len)) {
            uint32_t n;
            const uint8_t *p;
            while ((p = ring_reader_acquire(&ring, &n)) != NULL) {
                if (!send_all(cfd, p, n)) { ok = false; ring_reader_release(&ring); break; }
                status_net_add_bytes(DIR_TO_PC, n);
                ring_reader_release(&ring);
            }
            if (ring_reader_finish(&ring) != 0) ok = false;
        } else {
            const uint32_t bsz = 1u << 20;
            uint8_t *buf = aligned_alloc(0x1000, bsz);
            uint64_t rem = send_len;
            if (!buf) ok = false;
            while (ok && rem > 0) {
                uint32_t want = rem < bsz ? (uint32_t)rem : bsz;
                ssize_t n = read(fd, buf, want);
                if (n <= 0) { ok = false; break; }
                if (!send_all(cfd, buf, (size_t)n)) { ok = false; break; }
                rem -= (uint64_t)n;
                status_net_add_bytes(DIR_TO_PC, (uint64_t)n);
            }
            free(buf);
        }
        close(fd);
    }
    status_net_end(DIR_TO_PC, ok, !partial);
    if (!partial && ok) {
        char sz[32];
        fmt_size_str(send_len, sz, sizeof(sz));
        status_log("NET ->  %s (%s)", base, sz);
    }
}

static void handle_upload(int cfd, const char *query, uint64_t content_len, bool has_len,
                          const uint8_t *initial, size_t init_len)
{
    char rel[NET_PATH_MAX];
    if (!query_param(query, "path", rel, sizeof(rel)) || !has_len) {
        send_err(cfd, 400, "Bad Request", "Missing path or Content-Length");
        return;
    }
    char full[NET_PATH_MAX];
    if (!resolve_sd_path(rel, full, sizeof(full), true)) {
        send_err(cfd, 400, "Bad Request", "Invalid path");
        return;
    }
    mkdir_parents(full);
    int fd = open(full, O_WRONLY | O_CREAT | O_TRUNC, 0666);
    if (fd < 0) {
        send_err(cfd, 500, "Internal Server Error", "Cannot open file for write");
        return;
    }

    const char *base = path_basename(full);
    status_net_begin(DIR_TO_SWITCH, base, content_len);

    uint64_t rem = content_len;
    bool ok = true;
    int sd_err = 0;

    ringio_t ring;
    if (content_len >= (256u << 10) && ring_writer_start(&ring, fd)) {
        size_t init_off = 0;
        while (rem > 0 && ok) {
            uint8_t *slot = ring_writer_acquire(&ring);
            if (!slot) { ok = false; break; }
            uint32_t filled = 0;
            uint32_t target = rem < RING_SLOT_SZ ? (uint32_t)rem : RING_SLOT_SZ;

            if (init_off < init_len) {
                size_t take = init_len - init_off;
                if (take > target) take = target;
                memcpy(slot, initial + init_off, take);
                init_off += take;
                filled += (uint32_t)take;
                rem -= take;
                status_net_add_bytes(DIR_TO_SWITCH, take);
            }
            while (filled < target) {
                ssize_t r = recv_some(cfd, slot + filled, target - filled);
                if (r <= 0) { ok = false; break; }
                filled += (uint32_t)r;
                rem -= (uint64_t)r;
                status_net_add_bytes(DIR_TO_SWITCH, (uint64_t)r);
            }
            if (filled > 0) ring_writer_commit(&ring, filled);
        }
        sd_err = ring_writer_finish(&ring, !ok);
        if (sd_err != 0) ok = false;
    } else {
        uint8_t *buf = malloc(256u << 10);
        if (!buf) ok = false;
        size_t init_off = 0;
        while (ok && rem > 0) {
            uint32_t want = rem < (256u << 10) ? (uint32_t)rem : (256u << 10);
            uint32_t got = 0;
            if (init_off < init_len) {
                size_t take = init_len - init_off;
                if (take > want) take = want;
                memcpy(buf, initial + init_off, take);
                init_off += take;
                got = (uint32_t)take;
            } else {
                ssize_t r = recv_some(cfd, buf, want);
                if (r <= 0) { ok = false; break; }
                got = (uint32_t)r;
            }
            uint32_t off = 0;
            while (off < got) {
                ssize_t w = write(fd, buf + off, got - off);
                if (w <= 0) { sd_err = errno ? errno : ENOSPC; ok = false; break; }
                off += (uint32_t)w;
            }
            rem -= got;
            status_net_add_bytes(DIR_TO_SWITCH, got);
        }
        free(buf);
    }

    if (close(fd) != 0) ok = false;
    status_net_end(DIR_TO_SWITCH, ok, true);

    if (!ok) {
        unlink(full);
        status_log("!! NET  %s: upload failed", base);
        if (sd_err == ENOSPC) send_err(cfd, 507, "Insufficient Storage", "SD card full");
        else if (sd_err == EFBIG) send_err(cfd, 413, "Payload Too Large", "File > 4 GiB on FAT32");
        else send_err(cfd, 500, "Internal Server Error", "Upload failed");
        return;
    }

    char sz[32];
    fmt_size_str(content_len, sz, sizeof(sz));
    status_log("NET <-  %s (%s)", base, sz);
    send_json_ok(cfd, "{\"ok\":true}");
}

/* Parallel multi-stream chunk upload:
 * PUT /api/chunk?path=/foo.bin&offset=4194304&total=1073741824
 * (or PUT /api/chunk?slot=0&offset=4194304&total=1073741824)
 * Each TCP worker receives its chunk over the network WITHOUT holding any SD
 * lock, then writes it at `offset` via shared_file (concurrent with USB MTP!). */
static void handle_chunk(int cfd, const char *query, uint64_t content_len, bool has_len,
                         const uint8_t *initial, size_t init_len)
{
    char rel[NET_PATH_MAX], off_s[32], tot_s[32], slot_s[16];
    if (!query_param(query, "offset", off_s, sizeof(off_s)) || !has_len) {
        send_err(cfd, 400, "Bad Request", "Missing offset or Content-Length");
        return;
    }
    uint64_t offset = strtoull(off_s, NULL, 10);
    uint64_t total = query_param(query, "total", tot_s, sizeof(tot_s)) ? strtoull(tot_s, NULL, 10) : UINT64_MAX;

    int slot = -1;
    if (query_param(query, "slot", slot_s, sizeof(slot_s))) {
        slot = atoi(slot_s);
    } else if (query_param(query, "path", rel, sizeof(rel))) {
        char full[NET_PATH_MAX];
        if (!resolve_sd_path(rel, full, sizeof(full), true)) {
            send_err(cfd, 400, "Bad Request", "Invalid path");
            return;
        }
        mkdir_parents(full);
        slot = sf_open(full, total, false, NULL);
    } else {
        send_err(cfd, 400, "Bad Request", "Missing path or slot");
        return;
    }

    char name[STATUS_LINE_LEN] = {0};
    if (!sf_info(slot, NULL, NULL, name, sizeof(name))) {
        send_err(cfd, 503, "Service Unavailable", "Invalid or unavailable shared file slot");
        return;
    }

    uint8_t *buf = aligned_alloc(0x1000, NET_CHUNK_IO_SZ);
    if (!buf) {
        send_err(cfd, 500, "Internal Server Error", "OOM");
        return;
    }

    status_net_begin(DIR_TO_SWITCH, name, total);
    uint64_t rem = content_len;
    uint64_t cur_off = offset;
    size_t init_off = 0;
    bool ok = true;
    int sd_err = 0;

    while (rem > 0 && ok) {
        uint32_t want = rem < NET_CHUNK_IO_SZ ? (uint32_t)rem : NET_CHUNK_IO_SZ;
        uint32_t got = 0;
        if (init_off < init_len) {
            size_t take = init_len - init_off;
            if (take > want) take = want;
            memcpy(buf, initial + init_off, take);
            init_off += take;
            got += (uint32_t)take;
        }
        while (got < want) {
            ssize_t r = recv_some(cfd, buf + got, want - got);
            if (r <= 0) { ok = false; break; }
            got += (uint32_t)r;
        }
        if (!ok) break;

        sd_err = sf_write_at(slot, cur_off, buf, got);
        if (sd_err != 0) { ok = false; break; }

        cur_off += got;
        rem -= got;
        status_net_add_bytes(DIR_TO_SWITCH, got);
    }

    free(buf);
    status_net_end(DIR_TO_SWITCH, ok, false);

    if (!ok) {
        if (sd_err == ENOSPC) send_err(cfd, 507, "Insufficient Storage", "SD card full");
        else if (sd_err == EFBIG) send_err(cfd, 413, "Payload Too Large", "File > 4 GiB on FAT32");
        else send_err(cfd, 500, "Internal Server Error", "Chunk write failed");
        return;
    }
    send_json_ok(cfd, "{\"ok\":true}");
}

static void handle_commit(int cfd, const char *query)
{
    char rel[NET_PATH_MAX], slot_s[16];
    uint64_t done_bytes = 0;
    char name[STATUS_LINE_LEN] = {0};
    bool is_ro = false;
    bool ok = false;

    if (query_param(query, "slot", slot_s, sizeof(slot_s))) {
        int slot = atoi(slot_s);
        sf_info(slot, &is_ro, NULL, NULL, 0);
        ok = sf_commit_slot(slot, &done_bytes, name, sizeof(name));
    } else if (query_param(query, "path", rel, sizeof(rel))) {
        char full[NET_PATH_MAX];
        if (!resolve_sd_path(rel, full, sizeof(full), true)) {
            send_err(cfd, 400, "Bad Request", "Invalid path");
            return;
        }
        ok = sf_commit_path(full, &done_bytes, name, sizeof(name));
    } else {
        send_err(cfd, 400, "Bad Request", "Missing path or slot");
        return;
    }

    if (ok) {
        char sz[32];
        fmt_size_str(done_bytes, sz, sizeof(sz));
        xfer_dir_t dir = is_ro ? DIR_TO_PC : DIR_TO_SWITCH;
        status_net_begin(dir, name, 0);
        status_net_end(dir, true, true);
        status_log(is_ro ? "TURBO-> %s (%s)" : "TURBO<- %s (%s)", name, sz);
        send_json_ok(cfd, "{\"ok\":true}");
    } else {
        send_err(cfd, 404, "Not Found", "No open shared file slot");
    }
}

static void handle_abort(int cfd, const char *query)
{
    char slot_s[16];
    if (!query_param(query, "slot", slot_s, sizeof(slot_s))) {
        send_err(cfd, 400, "Bad Request", "Missing slot");
        return;
    }
    sf_abort_slot(atoi(slot_s));
    send_json_ok(cfd, "{\"ok\":true}");
}

/* Streaming POSIX USTAR .tar extractor: POST /api/tar?path=/target_dir */
typedef struct {
    int            cfd;
    uint64_t       rem;
    const uint8_t *init;
    size_t         init_len;
    size_t         init_off;
    uint8_t       *rbuf;
    size_t         rpos;
    size_t         rlen;
} tar_stream_t;

static bool tar_read_exact(tar_stream_t *ts, uint8_t *dst, size_t n)
{
    while (n > 0) {
        if (ts->rpos < ts->rlen) {
            size_t avail = ts->rlen - ts->rpos;
            size_t take = n < avail ? n : avail;
            memcpy(dst, ts->rbuf + ts->rpos, take);
            ts->rpos += take;
            dst += take;
            n -= take;
            continue;
        }
        if (ts->rem == 0) return false;
        size_t want = ts->rem < NET_CHUNK_IO_SZ ? (size_t)ts->rem : NET_CHUNK_IO_SZ;
        size_t got = 0;
        if (ts->init_off < ts->init_len) {
            size_t take = ts->init_len - ts->init_off;
            if (take > want) take = want;
            memcpy(ts->rbuf, ts->init + ts->init_off, take);
            ts->init_off += take;
            got = take;
        } else {
            ssize_t r = recv_some(ts->cfd, ts->rbuf, want);
            if (r <= 0) return false;
            got = (size_t)r;
        }
        ts->rem -= got;
        ts->rpos = 0;
        ts->rlen = got;
        status_net_add_bytes(DIR_TO_SWITCH, got);
    }
    return true;
}

static uint64_t tar_parse_octal(const uint8_t *p, size_t n)
{
    uint64_t v = 0;
    size_t i = 0;
    while (i < n && (p[i] == ' ' || p[i] == 0)) i++;
    for (; i < n && p[i] >= '0' && p[i] <= '7'; i++)
        v = (v << 3) | (uint64_t)(p[i] - '0');
    return v;
}

static void handle_tar(int cfd, const char *query, uint64_t content_len, bool has_len,
                       const uint8_t *initial, size_t init_len)
{
    char base_rel[NET_PATH_MAX] = "/";
    query_param(query, "path", base_rel, sizeof(base_rel));
    if (!has_len) { send_err(cfd, 400, "Bad Request", "Missing Content-Length"); return; }

    char base_full[NET_PATH_MAX];
    if (!resolve_sd_path(base_rel, base_full, sizeof(base_full), false)) {
        send_err(cfd, 400, "Bad Request", "Invalid target path");
        return;
    }

    uint8_t *rbuf = malloc(NET_CHUNK_IO_SZ);
    uint8_t *wbuf = malloc(256u << 10);
    if (!rbuf || !wbuf) { free(rbuf); free(wbuf); send_err(cfd, 500, "Internal Server Error", "OOM"); return; }

    tar_stream_t ts = { cfd, content_len, initial, init_len, 0, rbuf, 0, 0 };
    status_net_begin(DIR_TO_SWITCH, "tar stream", content_len);

    uint8_t hdr[512];
    uint32_t files = 0;
    bool ok = true;
    char long_name[NET_PATH_MAX] = {0};

    while (ok && (ts.rem > 0 || ts.rpos < ts.rlen)) {
        if (!tar_read_exact(&ts, hdr, 512)) { ok = false; break; }
        bool all_zero = true;
        for (int i = 0; i < 512; i++) if (hdr[i]) { all_zero = false; break; }
        if (all_zero) {
            /* Drain any trailing zero padding blocks cleanly */
            while (ts.rem > 0 || ts.rpos < ts.rlen) {
                size_t left = (ts.rlen - ts.rpos) + (size_t)(ts.rem < 512 ? ts.rem : 512);
                if (!tar_read_exact(&ts, hdr, left < 512 ? left : 512)) break;
            }
            break;
        }

        uint64_t fsize = tar_parse_octal(hdr + 124, 12);
        char type = (char)hdr[156];
        uint64_t pad = (512 - (fsize & 511)) & 511;

        if (type == 'L') {
            /* GNU tar LongLink filename */
            size_t ln = fsize < sizeof(long_name) - 1 ? (size_t)fsize : sizeof(long_name) - 1;
            if (!tar_read_exact(&ts, (uint8_t *)long_name, ln)) { ok = false; break; }
            long_name[ln] = 0;
            uint64_t skip = (fsize - ln) + pad;
            while (skip > 0 && ok) {
                size_t k = skip < 512 ? (size_t)skip : 512;
                ok = tar_read_exact(&ts, hdr, k);
                skip -= k;
            }
            continue;
        }

        char ent_name[NET_PATH_MAX];
        if (long_name[0]) {
            snprintf(ent_name, sizeof(ent_name), "%s", long_name);
            long_name[0] = 0;
        } else if (hdr[345]) {
            snprintf(ent_name, sizeof(ent_name), "%.155s/%.100s", (const char *)(hdr + 345), (const char *)hdr);
        } else {
            snprintf(ent_name, sizeof(ent_name), "%.100s", (const char *)hdr);
        }

        char rel_combined[NET_PATH_MAX * 2 + 2], full[NET_PATH_MAX];
        snprintf(rel_combined, sizeof(rel_combined), "%s/%s", base_rel, ent_name);

        if (type == '5') {
            if (resolve_sd_path(rel_combined, full, sizeof(full), true)) {
                mkdir_parents(full);
                mkdir(full, 0777);
            }
        } else if (type == '0' || type == 0) {
            int fd = -1;
            if (resolve_sd_path(rel_combined, full, sizeof(full), true)) {
                mkdir_parents(full);
                fd = open(full, O_WRONLY | O_CREAT | O_TRUNC, 0666);
            }
            uint64_t rem = fsize;
            while (rem > 0 && ok) {
                size_t k = rem < (256u << 10) ? (size_t)rem : (256u << 10);
                if (!tar_read_exact(&ts, wbuf, k)) { ok = false; break; }
                if (fd >= 0) {
                    size_t off = 0;
                    while (off < k) {
                        ssize_t w = write(fd, wbuf + off, k - off);
                        if (w <= 0) { ok = false; break; }
                        off += (size_t)w;
                    }
                }
                rem -= k;
            }
            if (fd >= 0) {
                if (close(fd) != 0) ok = false;
                else files++;
            } else {
                ok = false;
            }
        } else {
            /* Skip unsupported tar entry (e.g. PAX extended header 'x') */
            uint64_t rem = fsize;
            while (rem > 0 && ok) {
                size_t k = rem < 512 ? (size_t)rem : 512;
                ok = tar_read_exact(&ts, hdr, k);
                rem -= k;
            }
        }

        if (ok && pad > 0) ok = tar_read_exact(&ts, hdr, (size_t)pad);
    }

    free(rbuf);
    free(wbuf);
    status_net_end(DIR_TO_SWITCH, ok, files > 0);

    if (!ok) {
        status_log("!! TAR  extract failed");
        send_err(cfd, 500, "Internal Server Error", "Tar stream failed");
        return;
    }
    char resp[128], sz[32];
    fmt_size_str(content_len, sz, sizeof(sz));
    status_log("TAR <-  %u files (%s)", (unsigned)files, sz);
    snprintf(resp, sizeof(resp), "{\"ok\":true,\"files\":%u}", (unsigned)files);
    send_json_ok(cfd, resp);
}

static void handle_mkdir(int cfd, const char *query)
{
    char rel[NET_PATH_MAX], full[NET_PATH_MAX];
    if (!query_param(query, "path", rel, sizeof(rel)) ||
        !resolve_sd_path(rel, full, sizeof(full), true)) {
        send_err(cfd, 400, "Bad Request", "Invalid path");
        return;
    }
    mkdir_parents(full);
    if (mkdir(full, 0777) != 0 && errno != EEXIST) {
        send_err(cfd, 500, "Internal Server Error", "mkdir failed");
        return;
    }
    send_json_ok(cfd, "{\"ok\":true}");
}

static void handle_delete(int cfd, const char *query)
{
    char rel[NET_PATH_MAX], full[NET_PATH_MAX];
    if (!query_param(query, "path", rel, sizeof(rel)) ||
        !resolve_sd_path(rel, full, sizeof(full), false)) {
        send_err(cfd, 400, "Bad Request", "Invalid path");
        return;
    }
    /* Refuse deleting root */
    size_t rl = strlen(g_root);
    if (strlen(full) <= rl + 1) {
        send_err(cfd, 403, "Forbidden", "Cannot delete root");
        return;
    }
    if (rm_rf_net(full) != 0) {
        send_err(cfd, 500, "Internal Server Error", "Delete failed");
        return;
    }
    status_log("NET del %s", path_basename(full));
    send_json_ok(cfd, "{\"ok\":true}");
}

static void handle_rename(int cfd, const char *query)
{
    char rfrom[NET_PATH_MAX], rto[NET_PATH_MAX], from[NET_PATH_MAX], to[NET_PATH_MAX];
    if (!query_param(query, "from", rfrom, sizeof(rfrom)) ||
        !query_param(query, "to", rto, sizeof(rto)) ||
        !resolve_sd_path(rfrom, from, sizeof(from), false) ||
        !resolve_sd_path(rto, to, sizeof(to), true)) {
        send_err(cfd, 400, "Bad Request", "Invalid path");
        return;
    }
    if (rename(from, to) != 0) {
        send_err(cfd, 500, "Internal Server Error", "Rename failed");
        return;
    }
    send_json_ok(cfd, "{\"ok\":true}");
}

/* ---- HTTP parser & per-connection dispatcher ---------------------------- */

static void handle_client(int cfd)
{
    tune_socket(cfd);
    uint8_t *hbuf = malloc(NET_HDR_MAX + 1);
    if (!hbuf) { close(cfd); return; }

    size_t have = 0;
    char *hdr_end = NULL;
    while (have < NET_HDR_MAX) {
        ssize_t r = recv_some(cfd, hbuf + have, NET_HDR_MAX - have);
        if (r <= 0) break;
        have += (size_t)r;
        hbuf[have] = 0;
        hdr_end = strstr((char *)hbuf, "\r\n\r\n");
        if (hdr_end) break;
    }
    if (!hdr_end) {
        free(hbuf);
        close(cfd);
        return;
    }

    size_t hdr_bytes = (size_t)(hdr_end + 4 - (char *)hbuf);
    const uint8_t *body_init = hbuf + hdr_bytes;
    size_t body_init_len = have - hdr_bytes;
    *hdr_end = 0;

    /* Parse request line: METHOD TARGET HTTP/1.x */
    char method[16] = {0}, target[NET_PATH_MAX] = {0};
    if (sscanf((char *)hbuf, "%15s %1023s", method, target) != 2) {
        send_err(cfd, 400, "Bad Request", "Malformed request");
        free(hbuf);
        close(cfd);
        return;
    }

    /* Parse needed headers */
    bool has_len = false;
    uint64_t content_len = 0;
    char range_hdr[128] = {0};
    bool expect_100 = false;

    char *line = strstr((char *)hbuf, "\r\n");
    while (line) {
        line += 2;
        char *next = strstr(line, "\r\n");
        if (next) *next = 0;
        if (strncasecmp(line, "Content-Length:", 15) == 0) {
            const char *v = line + 15;
            while (*v == ' ' || *v == '\t') v++;
            content_len = strtoull(v, NULL, 10);
            has_len = true;
        } else if (strncasecmp(line, "Range:", 6) == 0) {
            const char *v = line + 6;
            while (*v == ' ' || *v == '\t') v++;
            snprintf(range_hdr, sizeof(range_hdr), "%s", v);
        } else if (strncasecmp(line, "Expect:", 7) == 0 && strstr(line, "100-continue")) {
            expect_100 = true;
        }
        line = next;
    }

    if (expect_100) {
        static const char k100[] = "HTTP/1.1 100 Continue\r\n\r\n";
        send_all(cfd, k100, sizeof(k100) - 1);
    }

    char *q = strchr(target, '?');
    const char *query = NULL;
    if (q) { *q = 0; query = q + 1; }

    if (strcmp(method, "OPTIONS") == 0) {
        static const char kopt[] =
            "HTTP/1.1 204 No Content\r\n"
            "Access-Control-Allow-Origin: *\r\n"
            "Access-Control-Allow-Methods: GET, PUT, POST, DELETE, OPTIONS\r\n"
            "Access-Control-Allow-Headers: Content-Type, Range\r\n"
            "Connection: close\r\n\r\n";
        send_all(cfd, kopt, sizeof(kopt) - 1);
    } else if (strcmp(method, "GET") == 0 && strcmp(target, "/") == 0) {
        send_status(cfd, 200, "OK", "text/html; charset=utf-8", k_webui_html, sizeof(k_webui_html) - 1);
    } else if (strcmp(method, "GET") == 0 && strcmp(target, "/api/info") == 0) {
        handle_info(cfd);
    } else if (strcmp(method, "GET") == 0 && strcmp(target, "/api/list") == 0) {
        handle_list(cfd, query);
    } else if (strcmp(method, "GET") == 0 && strncmp(target, "/dl/", 4) == 0) {
        handle_download(cfd, target + 4, range_hdr[0] ? range_hdr : NULL);
    } else if (strcmp(method, "PUT") == 0 && strcmp(target, "/api/upload") == 0) {
        handle_upload(cfd, query, content_len, has_len, body_init, body_init_len);
    } else if (strcmp(method, "POST") == 0 && strcmp(target, "/api/open") == 0) {
        handle_open(cfd, query);
    } else if (strcmp(method, "PUT") == 0 && strcmp(target, "/api/chunk") == 0) {
        handle_chunk(cfd, query, content_len, has_len, body_init, body_init_len);
    } else if (strcmp(method, "POST") == 0 && strcmp(target, "/api/commit") == 0) {
        handle_commit(cfd, query);
    } else if (strcmp(method, "POST") == 0 && strcmp(target, "/api/abort") == 0) {
        handle_abort(cfd, query);
    } else if (strcmp(method, "POST") == 0 && strcmp(target, "/api/tar") == 0) {
        handle_tar(cfd, query, content_len, has_len, body_init, body_init_len);
    } else if (strcmp(method, "POST") == 0 && strcmp(target, "/api/mkdir") == 0) {
        handle_mkdir(cfd, query);
    } else if (strcmp(method, "POST") == 0 && strcmp(target, "/api/rename") == 0) {
        handle_rename(cfd, query);
    } else if (strcmp(method, "DELETE") == 0 && strcmp(target, "/api/delete") == 0) {
        handle_delete(cfd, query);
    } else {
        send_err(cfd, 404, "Not Found", "Unknown endpoint");
    }

    free(hbuf);
    close(cfd);
}

/* ---- worker pool -------------------------------------------------------- */

static void worker_run(worker_slot_t *w)
{
    handle_client(w->fd);
    nm_lock(&g_wk_lock);
    w->fd = -1;
    w->busy = false;
    nm_unlock(&g_wk_lock);
}

#ifdef __SWITCH__
static void worker_entry(void *arg) { worker_run((worker_slot_t *)arg); }
#else
static void *worker_entry(void *arg) { worker_run((worker_slot_t *)arg); return NULL; }
#endif

static void join_finished_workers(bool wait_all)
{
    for (int i = 0; i < NET_MAX_WORKERS; i++) {
        nm_lock(&g_wk_lock);
        bool do_join = g_workers[i].joinable && (wait_all || !g_workers[i].busy);
        nm_unlock(&g_wk_lock);
        if (!do_join) continue;
#ifdef __SWITCH__
        threadWaitForExit(&g_workers[i].thread);
        threadClose(&g_workers[i].thread);
#else
        pthread_join(g_workers[i].thread, NULL);
#endif
        nm_lock(&g_wk_lock);
        g_workers[i].joinable = false;
        nm_unlock(&g_wk_lock);
    }
}

/* ---- public lifecycle --------------------------------------------------- */

bool net_server_init(const net_config_t *cfg)
{
    g_cfg = *cfg;
    if (g_cfg.port == 0) g_cfg.port = NET_DEFAULT_PORT;
    snprintf(g_root, sizeof(g_root), "%s", cfg->root_path);
    size_t n = strlen(g_root);
    while (n > 0 && g_root[n - 1] == '/') g_root[--n] = 0;

    sf_init();
    nm_init(&g_wk_lock);
    memset(g_workers, 0, sizeof(g_workers));
    for (int i = 0; i < NET_MAX_WORKERS; i++) g_workers[i].fd = -1;

    int fd = socket(AF_INET, SOCK_STREAM, 0);
    if (fd < 0) return false;

    int one = 1;
    setsockopt(fd, SOL_SOCKET, SO_REUSEADDR, &one, sizeof(one));
    int bsz = NET_SOCK_BUF_SZ;
    setsockopt(fd, SOL_SOCKET, SO_RCVBUF, &bsz, sizeof(bsz));
    setsockopt(fd, SOL_SOCKET, SO_SNDBUF, &bsz, sizeof(bsz));

    struct sockaddr_in addr;
    memset(&addr, 0, sizeof(addr));
    addr.sin_family = AF_INET;
    addr.sin_port = htons(g_cfg.port);
    addr.sin_addr.s_addr = htonl(INADDR_ANY);

    if (bind(fd, (struct sockaddr *)&addr, sizeof(addr)) != 0 || listen(fd, 16) != 0) {
        close(fd);
        return false;
    }
    g_listen_fd = fd;

    /* Optional UDP discovery responder on port 8081 (best-effort; skipped if busy). */
    int ufd = socket(AF_INET, SOCK_DGRAM, 0);
    if (ufd >= 0) {
        int uone = 1;
        setsockopt(ufd, SOL_SOCKET, SO_REUSEADDR, &uone, sizeof(uone));
        struct sockaddr_in uaddr;
        memset(&uaddr, 0, sizeof(uaddr));
        uaddr.sin_family = AF_INET;
        uaddr.sin_port = htons(NET_DISCOVERY_PORT);
        uaddr.sin_addr.s_addr = htonl(INADDR_ANY);
        if (bind(ufd, (struct sockaddr *)&uaddr, sizeof(uaddr)) == 0) {
            g_udp_fd = ufd;
        } else {
            close(ufd);
        }
    }
    return true;
}

static void handle_udp_discovery(void)
{
    if (g_udp_fd < 0) return;
    char buf[64];
    struct sockaddr_in from;
    socklen_t flen = sizeof(from);
    ssize_t n = recvfrom(g_udp_fd, buf, sizeof(buf) - 1, 0, (struct sockaddr *)&from, &flen);
    if (n <= 0) return;
    buf[n] = 0;
    if (strncmp(buf, "KAIMTP_DISCOVER", 15) == 0 || strncmp(buf, "OUNCEMTP_DISCOVER", 17) == 0) {
        char reply[96];
        int rn = snprintf(reply, sizeof(reply), "KAIMTP_HERE %u 3.0.0", (unsigned)g_cfg.port);
        if (rn > 0) sendto(g_udp_fd, reply, (size_t)rn, 0, (struct sockaddr *)&from, flen);
    }
}

void net_server_run(void)
{
    while (!stop_requested() && g_listen_fd >= 0) {
        join_finished_workers(false);
        struct pollfd pfds[2];
        nfds_t nfds = 1;
        pfds[0].fd = g_listen_fd;
        pfds[0].events = POLLIN;
        pfds[0].revents = 0;
        if (g_udp_fd >= 0) {
            pfds[1].fd = g_udp_fd;
            pfds[1].events = POLLIN;
            pfds[1].revents = 0;
            nfds = 2;
        }
        int pr = poll(pfds, nfds, 200);
        if (pr <= 0) continue;

        if (nfds == 2 && (pfds[1].revents & POLLIN)) {
            handle_udp_discovery();
        }
        if (!(pfds[0].revents & POLLIN)) continue;

        int cfd = accept(g_listen_fd, NULL, NULL);
        if (cfd < 0) continue;

        /* Find a free worker slot */
        int slot = -1;
        for (int tries = 0; tries < 25 && !stop_requested(); tries++) {
            join_finished_workers(false);
            nm_lock(&g_wk_lock);
            for (int i = 0; i < NET_MAX_WORKERS; i++) {
                if (!g_workers[i].busy && !g_workers[i].joinable) {
                    slot = i;
                    g_workers[i].busy = true;
                    g_workers[i].fd = cfd;
                    break;
                }
            }
            nm_unlock(&g_wk_lock);
            if (slot >= 0) break;
            usleep(20000);
        }

        if (slot < 0) {
            send_err(cfd, 503, "Service Unavailable", "Server busy");
            close(cfd);
            continue;
        }

        bool started = false;
#ifdef __SWITCH__
        if (R_SUCCEEDED(threadCreate(&g_workers[slot].thread, worker_entry, &g_workers[slot], NULL, 0x20000, 0x2B, -2)) &&
            R_SUCCEEDED(threadStart(&g_workers[slot].thread)))
            started = true;
#else
        if (pthread_create(&g_workers[slot].thread, NULL, worker_entry, &g_workers[slot]) == 0)
            started = true;
#endif
        if (started) {
            nm_lock(&g_wk_lock);
            g_workers[slot].joinable = true;
            nm_unlock(&g_wk_lock);
        } else {
            nm_lock(&g_wk_lock);
            g_workers[slot].busy = false;
            g_workers[slot].fd = -1;
            nm_unlock(&g_wk_lock);
            close(cfd);
        }
    }

    join_finished_workers(true);
    sf_close_all();
}

void net_server_exit(void)
{
    if (g_listen_fd >= 0) {
        close(g_listen_fd);
        g_listen_fd = -1;
    }
    if (g_udp_fd >= 0) {
        close(g_udp_fd);
        g_udp_fd = -1;
    }
    sf_close_all();
}
