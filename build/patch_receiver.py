"""Apply the HAKOKI adapter selection changes to a disposable UxPlay build tree."""
from pathlib import Path
import sys

# Resolve socket calls against Winsock 2 so the option IDs match ws2tcpip.h.
link = Path(sys.argv[1]) / 'lib/CMakeLists.txt'
link.write_text(link.read_text(encoding='utf-8').replace('wsock32',''),encoding='utf-8')
target = Path(sys.argv[1]) / 'lib/mdnsd/mdnsd.c'
s = target.read_text(encoding='utf-8')
assert s.count('    ULONG buflen = 15000;')==1
s=s.replace('    ULONG buflen = 15000;', '''    /* Modified by HAKOKI: use the selected local adapter on multi-homed Windows. */
    const char *requested = getenv("HAKOKI_AIRPLAY_IPV4");
    if (requested && inet_pton(AF_INET, requested, &addr)==1) return addr;
    ULONG buflen = 15000;''')
s=s.replace('    unsigned char ttl = 255;\n    unsigned char loop = 1;', '''    /* Windows multicast options require DWORD values. */
    DWORD ttl = 255;
    DWORD loop = 1;''')
s=s.replace('    sendto(mdnsd->sock_fd4,', '    int written = sendto(mdnsd->sock_fd4,',1)
s=s.replace('''           (struct sockaddr *) &addr, sizeof(addr));
}

static void mdns_send_packet6''','''           (struct sockaddr *) &addr, sizeof(addr));
    if (!to && mdnsd->airplay.registered && getenv("HAKOKI_DIAG")) {
        char local[INET_ADDRSTRLEN] = {0};
        inet_ntop(AF_INET, &mdnsd->ipv4_addr, local, sizeof(local));
        fprintf(stderr, "HAKOKI_MDNS %s %d %d\\n", local, written, written < 0 ? WSAGetLastError() : 0);
        fflush(stderr);
    }
}

static void mdns_send_packet6''')
s=s.replace("    memset(&mreq, 0, sizeof(mreq));", """    if (iface_addr) {
        setsockopt(fd, IPPROTO_IP, IP_MULTICAST_IF, (const char *)&iface_addr, sizeof(iface_addr));
    }
    memset(&mreq, 0, sizeof(mreq));""",1)
s=s.replace('    int written = sendto(mdnsd->sock_fd4,', """    if (!to && getenv("HAKOKI_DIAG")) {
        struct in_addr outif;
        int n = sizeof(outif);
        int rc = getsockopt(mdnsd->sock_fd4, IPPROTO_IP, IP_MULTICAST_IF, (char *)&outif, &n);
        fprintf(stderr, "HAKOKI_MDNS iface=%08x target=%08x size=%d rc=%d\\n", (int)outif.s_addr, (int)addr.sin_addr.s_addr, (int)packet->length,rc);
    }
    int written = sendto(mdnsd->sock_fd4,""")
assert 'HAKOKI_MDNS' in s and 'DWORD ttl' in s
target.write_text(s,encoding='utf-8')

# The GStreamer sink hands decoded BGRA frames to a session-local mapping.
src = Path(sys.argv[1])
renderer = src/'renderers/video_renderer.c'
(src/'renderers/viewer_sink.h').write_bytes(Path(__file__).with_name('viewer_sink.h').read_bytes())
s = renderer.read_text(encoding='utf-8')
anchor = '            g_assert (renderer_type[i]->pipeline);'
assert s.count(anchor)==1 and 'viewer_sink.h' not in s
s=s.replace('#include <gst/video/videooverlay.h>', '#include <gst/video/videooverlay.h>\n#include "viewer_sink.h"')
s=s.replace(anchor,anchor+'\n            if (getenv("HAKOKI_VIEW")) hk_attach(renderer_type[i]->pipeline);')
s+='\nvoid hakoki_view_end(void) { hk_clear(); }\n'
renderer.write_text(s,encoding='utf-8')
main = src/'uxplay.cpp'
s=main.read_text(encoding='utf-8')
at='extern "C" void conn_destroy (void *cls) {'
assert at in s
s=s.replace(at,'extern "C" void hakoki_view_end(void);\n'+at)
at='    if (open_connections == 0) {\n        remote_clock_offset = 0;'
assert at in s
s=s.replace(at,at+'\n        hakoki_view_end();')
main.write_text(s,encoding='utf-8')

# Ask the Windows main loop to take the same teardown path as Ctrl+C.
s=main.read_text(encoding='utf-8')
anchor='static gboolean reset_callback(gpointer loop) {'
assert s.count(anchor)==1
s=s.replace(anchor,anchor+'''
#ifdef _WIN32
    static HANDLE finish = NULL;
    const char *key = getenv("HAKOKI_STOP");
    if (key && !finish) finish = OpenEventA(SYNCHRONIZE, FALSE, key);
    if (finish && WaitForSingleObject(finish, 0) == WAIT_OBJECT_0) {
        relaunch_video = false;
        reset_loop = false;
        g_main_loop_quit((GMainLoop *) loop);
        return TRUE;
    }
#endif
''')
main.write_text(s,encoding='utf-8')
