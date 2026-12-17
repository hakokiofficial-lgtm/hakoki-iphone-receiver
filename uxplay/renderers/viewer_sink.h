/* SPDX-License-Identifier: GPL-3.0-or-later
 * HAKOKI, 2026-12-16. Local, CPU-only display for the modified UxPlay build.
 * 64-byte header: latest slot (1..3), pinned slot, frame count, reserved,
 * then width and height per slot. No socket, recording or GPU presentation. */
#include <windows.h>
#include <stdio.h>
#include <gst/video/video.h>
#define HK_SLOT (4096u*2160u*4u)
static HANDLE hk_file, hk_ready;
static volatile LONG *hk_head;
static GMutex hk_writer;
static gboolean hk_open(void) {
    if (hk_head) return TRUE;
    const char *name = getenv("HAKOKI_VIEW");
    if (!name || !*name) return FALSE;
    char *wake = g_strconcat(name, "-frame", NULL);
    hk_ready = OpenEventA(EVENT_MODIFY_STATE, FALSE, wake);
    g_free(wake);
    if (!hk_ready) return FALSE;
    hk_file = OpenFileMappingA(FILE_MAP_WRITE, FALSE, name);
    if (hk_file) hk_head = MapViewOfFile(hk_file, FILE_MAP_WRITE, 0,0,64+3*HK_SLOT);
    if (hk_head) return TRUE;
    if (hk_file) CloseHandle(hk_file);
    CloseHandle(hk_ready);
    return FALSE;
}
static void hk_frame(GstElement *sink, GstBuffer *buf, GstPad *pad, gpointer arg) {
    GstCaps *caps = gst_pad_get_current_caps(pad);
    if (!caps) return;
    GstVideoInfo info;
    gboolean ok = gst_video_info_from_caps(&info, caps);
    gst_caps_unref(caps);
    if (!ok || GST_VIDEO_INFO_FORMAT(&info)!=GST_VIDEO_FORMAT_BGRx ||
        info.width<=0 || info.height<=0 || info.width>4096 || info.height>4096 ||
        (guint64)info.width*info.height*4>HK_SLOT) return;
    GstVideoFrame f;
    if (!gst_video_frame_map(&f,&info,buf,GST_MAP_READ)) return;
    g_mutex_lock(&hk_writer);
    if (hk_open()) {
        LONG last=InterlockedCompareExchange(hk_head,0,0);
        LONG pinned=InterlockedCompareExchange(hk_head+1,0,0);
        LONG n=1;
        while (n==last || n==pinned) ++n;
        unsigned char *dst=(unsigned char*)hk_head+64+(n-1)*HK_SLOT;
        const unsigned char *src=GST_VIDEO_FRAME_PLANE_DATA(&f,0);
        int pitch=GST_VIDEO_FRAME_PLANE_STRIDE(&f,0);
        int row=info.width*4;
        if (pitch==row) memcpy(dst,src,row*info.height);
        else for (int y=0;y<info.height;y++) memcpy(dst+y*row,src+y*pitch,row);
        hk_head[4+2*n]=info.width;
        hk_head[5+2*n]=info.height;
        InterlockedExchange(hk_head,n);
        InterlockedIncrement(hk_head+2);
        SetEvent(hk_ready);
    }
    g_mutex_unlock(&hk_writer);
    gst_video_frame_unmap(&f);
}
static void hk_attach(GstElement *pipeline) {
    GstElement *sink=gst_bin_get_by_name(GST_BIN(pipeline),"fakesink_h264");
    if (!sink) sink=gst_bin_get_by_name(GST_BIN(pipeline),"fakesink_h265");
    if (!sink) return;
    g_object_set(sink,"signal-handoffs",TRUE,"enable-last-sample",FALSE,NULL);
    g_signal_connect(sink,"handoff",G_CALLBACK(hk_frame),NULL);
    gst_object_unref(sink);
    if (getenv("HAKOKI_DIAG")) {
        fprintf(stderr,"HAKOKI_VIEW ATTACHED\n");
        fflush(stderr);
    }
}
static void hk_clear(void) {
    g_mutex_lock(&hk_writer);
    if (hk_head) {
        InterlockedExchange(hk_head,0);
        InterlockedIncrement(hk_head+2);
        SetEvent(hk_ready);
    }
    g_mutex_unlock(&hk_writer);
}
