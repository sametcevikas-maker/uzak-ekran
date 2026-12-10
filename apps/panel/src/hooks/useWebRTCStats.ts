import { useEffect, useRef, useState, useCallback } from 'react';

/**
 * WebRTC statistics hook for monitoring connection quality.
 * Provides real-time stats: bitrate, fps, latency, packet loss, etc.
 */

export interface WebRTCStats {
  // Video stats
  videoBitrate: number;        // kbps
  videoFps: number;            // frames per second
  videoWidth: number;          // pixels
  videoHeight: number;         // pixels
  videoCodec: string;          // codec name

  // Audio stats (if applicable)
  audioBitrate: number;        // kbps
  audioCodec: string;          // codec name

  // Connection stats
  rtt: number;                 // round-trip time in ms
  packetLoss: number;          // fraction 0-1
  jitter: number;              // ms

  // ICE stats
  iceState: string;            // ICE connection state
  candidateType: string;       // local/remote candidate type

  // Connection quality
  quality: 'excellent' | 'good' | 'fair' | 'poor';

  // Timestamp
  timestamp: number;           // Unix timestamp ms
}

interface UseWebRTCStatsOptions {
  peerConnection: RTCPeerConnection | null;
  enabled?: boolean;
  interval?: number;           // Stats collection interval in ms
}

export function useWebRTCStats({
  peerConnection,
  enabled = true,
  interval = 1000
}: UseWebRTCStatsOptions) {
  const [stats, setStats] = useState<WebRTCStats | null>(null);
  const [isCollecting, setIsCollecting] = useState(false);
  const intervalRef = useRef<NodeJS.Timeout | null>(null);
  const prevBytesRef = useRef<number>(0);
  const prevTimeRef = useRef<number>(0);
  const prevFramesRef = useRef<number>(0);

  const collectStats = useCallback(async () => {
    if (!peerConnection || !enabled) return;

    try {
      const report = await peerConnection.getStats();
      const now = Date.now();

      let videoBitrate = 0;
      let videoFps = 0;
      let videoWidth = 0;
      let videoHeight = 0;
      let videoCodec = '';
      let audioBitrate = 0;
      let audioCodec = '';
      let rtt = 0;
      let packetLoss = 0;
      let jitter = 0;
      let iceState = '';
      let candidateType = '';

      report.forEach((stat) => {
        switch (stat.type) {
          case 'outbound-rtp':
            if (stat.kind === 'video') {
              videoWidth = stat.frameWidth || 0;
              videoHeight = stat.frameHeight || 0;
              videoCodec = stat.codecId ? stat.codecId.split('/')[0] : '';

              // Calculate bitrate
              if (prevBytesRef.current > 0 && prevTimeRef.current > 0) {
                const bytesDelta = (stat.bytesSent || 0) - prevBytesRef.current;
                const timeDelta = (now - prevTimeRef.current) / 1000; // seconds
                if (timeDelta > 0) {
                  videoBitrate = Math.round((bytesDelta * 8) / timeDelta / 1000); // kbps
                }
              }
              prevBytesRef.current = stat.bytesSent || 0;
              prevTimeRef.current = now;

              // Calculate FPS
              if (prevFramesRef.current > 0 && prevTimeRef.current > 0) {
                const framesDelta = (stat.framesEncoded || 0) - prevFramesRef.current;
                const timeDelta = (now - prevTimeRef.current) / 1000;
                if (timeDelta > 0) {
                  videoFps = Math.round(framesDelta / timeDelta);
                }
              }
              prevFramesRef.current = stat.framesEncoded || 0;
            } else if (stat.kind === 'audio') {
              audioBitrate = stat.bitrate ? Math.round(stat.bitrate / 1000) : 0;
              audioCodec = stat.codecId ? stat.codecId.split('/')[0] : '';
            }
            break;

          case 'candidate-pair':
            if (stat.nominated) {
              rtt = stat.currentRoundTripTime ? stat.currentRoundTripTime * 1000 : 0;
              packetLoss = stat.packetsLost || 0;
            }
            break;

          case 'local-candidate':
            if (stat.candidateType) {
              candidateType = stat.candidateType;
            }
            break;

          case 'remote-inbound-rtp':
            if (stat.roundTripTime) {
              rtt = stat.roundTripTime * 1000;
            }
            if (stat.fractionLost !== undefined) {
              packetLoss = stat.fractionLost;
            }
            if (stat.jitter !== undefined) {
              jitter = stat.jitter * 1000;
            }
            break;

          case 'transport':
            iceState = stat.dtlsState || stat.iceState || '';
            break;
        }
      });

      // Determine quality
      let quality: WebRTCStats['quality'] = 'excellent';
      if (rtt > 200 || packetLoss > 0.05 || videoFps < 15) {
        quality = 'poor';
      } else if (rtt > 100 || packetLoss > 0.01 || videoFps < 30) {
        quality = 'fair';
      } else if (rtt > 50 || packetLoss > 0.005 || videoFps < 45) {
        quality = 'good';
      }

      setStats({
        videoBitrate,
        videoFps,
        videoWidth,
        videoHeight,
        videoCodec,
        audioBitrate,
        audioCodec,
        rtt: Math.round(rtt),
        packetLoss: Math.round(packetLoss * 10000) / 10000,
        jitter: Math.round(jitter * 1000) / 1000,
        iceState,
        candidateType,
        quality,
        timestamp: now
      });
    } catch (error) {
      console.error('Error collecting WebRTC stats:', error);
    }
  }, [peerConnection, enabled]);

  useEffect(() => {
    if (!enabled || !peerConnection) {
      setStats(null);
      return;
    }

    setIsCollecting(true);
    collectStats(); // Initial collection

    intervalRef.current = setInterval(collectStats, interval);

    return () => {
      setIsCollecting(false);
      if (intervalRef.current) {
        clearInterval(intervalRef.current);
        intervalRef.current = null;
      }
    };
  }, [enabled, peerConnection, collectStats, interval]);

  return {
    stats,
    isCollecting,
    collectStats
  };
}

export default useWebRTCStats;