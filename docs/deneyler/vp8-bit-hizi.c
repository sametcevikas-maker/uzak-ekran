/*
 * VP8 bit hızı deneyi (19 Aralık 2026): ajanın libvpx ayarlarıyla (SoftwareVp8Encoder.Initialize:
 * CBR, qmin 2, tampon 500/600/1000 ms, ekran içeriği modu, static threshold 1, max intra %900)
 * 720p30 kare kodlar; 3 sn 4000 kbps, 3 sn 500 kbps, 3 sn 4000 kbps ve her yarım saniyenin
 * kbps değerini yazar. Kareler gerçek zamanda değil, simüle saatle verilir (pts 33 ms adımlı).
 *
 *   sudo apt install libvpx-dev gcc
 *   gcc -O2 -o rc docs/deneyler/vp8-bit-hizi.c -lvpx -lm
 *   ./rc <içerik 0|1> <qmax>      # 0: gri +-3 gren (CI testi), 1: sabit ekran + 160x120 rastgele bölge
 *
 * Sonuçlar PROJE_YOL_HARITASI.md "Bilinen sorunlar" 1'de.
 */
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <vpx/vpx_encoder.h>
#include <vpx/vp8cx.h>

#define W 1280
#define H 720
static unsigned rng=12345;
static unsigned rnd(void){ rng=rng*1664525u+1013904223u; return rng>>8; }

static void fill(vpx_image_t *img, int content, int frame){
  unsigned char *y=img->planes[0]; int ys=img->stride[0];
  unsigned char *u=img->planes[1], *v=img->planes[2]; int cs=img->stride[1];
  if(content==0){ /* gray +-3 grain on every pixel, new each frame */
    for(int j=0;j<H;j++) for(int i=0;i<W;i++) y[j*ys+i]=128+(int)(rnd()%7)-3;
  } else { /* screen-like: static text-ish blocks, one 160x120 region changes each frame */
    if(frame==0){ for(int j=0;j<H;j++) for(int i=0;i<W;i++) y[j*ys+i]=((i/6+j/10)%7==0)?40:(((i*j)%97<3)?200:235); }
    int rx=(frame*8)%(W-160), ry=300;
    for(int j=0;j<120;j++) for(int i=0;i<160;i++) y[(ry+j)*ys+rx+i]=(unsigned char)(rnd()&0xff);
  }
  memset(u,128,cs*(H/2)); memset(v,128,cs*(H/2));
}

int main(int argc,char**argv){
  int content=atoi(argv[1]); int qmax=atoi(argv[2]);
  vpx_codec_iface_t *iface=vpx_codec_vp8_cx();
  vpx_codec_enc_cfg_t cfg; vpx_codec_enc_config_default(iface,&cfg,0);
  cfg.g_w=W; cfg.g_h=H; cfg.g_timebase.num=1; cfg.g_timebase.den=1000; cfg.g_threads=2;
  cfg.g_pass=VPX_RC_ONE_PASS; cfg.g_lag_in_frames=0; cfg.g_error_resilient=0;
  cfg.rc_end_usage=VPX_CBR; cfg.rc_target_bitrate=4000; cfg.rc_min_quantizer=2; cfg.rc_max_quantizer=qmax;
  cfg.rc_undershoot_pct=100; cfg.rc_overshoot_pct=15; cfg.rc_buf_initial_sz=500; cfg.rc_buf_optimal_sz=600; cfg.rc_buf_sz=1000;
  cfg.rc_dropframe_thresh=0; cfg.rc_resize_allowed=0; cfg.kf_mode=VPX_KF_AUTO; cfg.kf_min_dist=0; cfg.kf_max_dist=3000;
  vpx_codec_ctx_t c; if(vpx_codec_enc_init(&c,iface,&cfg,0)){fprintf(stderr,"init fail\n");return 1;}
  vpx_codec_control(&c,VP8E_SET_CPUUSED,-6); vpx_codec_control(&c,VP8E_SET_SCREEN_CONTENT_MODE,1);
  vpx_codec_control(&c,VP8E_SET_STATIC_THRESHOLD,1); vpx_codec_control(&c,VP8E_SET_NOISE_SENSITIVITY,0);
  vpx_codec_control(&c,VP8E_SET_MAX_INTRA_BITRATE_PCT,900);
  vpx_image_t img; vpx_img_alloc(&img,VPX_IMG_FMT_I420,W,H,1);
  int fps=30; long pts=0; int total=fps*9; /* 3s@4000, 3s@500, 3s@4000 */
  long bytes[64]={0}; /* per half-second */
  for(int f=0; f<total; f++){
    if(f==fps*3){ cfg.rc_target_bitrate=500; vpx_codec_enc_config_set(&c,&cfg); }
    if(f==fps*6){ cfg.rc_target_bitrate=4000; vpx_codec_enc_config_set(&c,&cfg); }
    fill(&img,content,f);
    vpx_codec_encode(&c,&img,pts,1000/fps,0,VPX_DL_REALTIME);
    vpx_codec_iter_t it=NULL; const vpx_codec_cx_pkt_t *pk;
    while((pk=vpx_codec_get_cx_data(&c,&it))) if(pk->kind==VPX_CODEC_CX_FRAME_PKT) bytes[f/(fps/2)]+=pk->data.frame.sz;
    pts+=1000/fps;
  }
  printf("content=%d qmax=%d  kbps per 0.5s: ",content,qmax);
  for(int s=0;s<18;s++) printf("%ld%s",bytes[s]*8/500, s==5?" | ":(s==11?" | ":" "));
  printf("\n");
  return 0;
}
