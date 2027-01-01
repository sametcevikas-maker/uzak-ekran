// Arka plan bulanıklaştırmanın (ADR-010) tarayıcıda çalışan parçası: MediaPipe'ın WebAssembly
// dosyaları paketten panelin public klasörüne kopyalanır, böylece panel onları kendisi verir
// (internete ya da başka bir sunucuya gitmez). `npm run dev` ve `npm run build` önce bunu çalıştırır.
import { cpSync, mkdirSync } from 'node:fs';
import { createRequire } from 'node:module';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const from = join(dirname(createRequire(import.meta.url).resolve('@mediapipe/tasks-vision')), 'wasm');
const to = fileURLToPath(new URL('../public/mediapipe/wasm', import.meta.url));

mkdirSync(to, { recursive: true });
cpSync(from, to, { recursive: true });
