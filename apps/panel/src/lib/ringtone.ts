/** Notes of a ring: [start, length] in seconds and the frequency. */
const RINGS = {
  /** Somebody calls. */
  incoming: { every: 3000, volume: 0.12, notes: [[0, 0.18, 660], [0.2, 0.18, 880], [0.4, 0.3, 990], [0.9, 0.18, 660], [1.1, 0.18, 880], [1.3, 0.3, 990]] },
  /** What the caller hears meanwhile. */
  outgoing: { every: 5000, volume: 0.05, notes: [[0, 1.6, 450]] },
} as const;

/** Rings until the returned function is called. A browser keeps a page silent that nobody has touched yet. */
export function ring(kind: keyof typeof RINGS): () => void {
  if (typeof AudioContext === 'undefined') return () => {};
  const { every, volume, notes } = RINGS[kind];
  const context = new AudioContext();

  const play = () => {
    if (kind === 'incoming') navigator.vibrate?.([400, 200, 400]);
    if (context.state !== 'running') return;
    for (const [start, length, frequency] of notes) {
      const from = context.currentTime + start;
      const tone = context.createOscillator();
      const gain = context.createGain();
      tone.frequency.value = frequency;
      gain.gain.setValueAtTime(0, from);
      gain.gain.linearRampToValueAtTime(volume, from + 0.02);
      gain.gain.setValueAtTime(volume, from + length - 0.05);
      gain.gain.linearRampToValueAtTime(0, from + length);
      tone.connect(gain).connect(context.destination);
      tone.start(from);
      tone.stop(from + length);
    }
  };
  void context.resume().then(play, () => undefined);
  const timer = setInterval(() => {
    void context.resume().catch(() => undefined);
    play();
  }, every);

  return () => {
    clearInterval(timer);
    navigator.vibrate?.(0);
    void context.close();
  };
}
