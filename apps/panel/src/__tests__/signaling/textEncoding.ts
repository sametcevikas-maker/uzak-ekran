// jsdom has no TextEncoder/TextDecoder; the panel's protocol modules create
// them when loaded, so import this before them.
import { TextDecoder, TextEncoder } from 'util';

const g = globalThis as any;
if (typeof g.TextEncoder === 'undefined') g.TextEncoder = TextEncoder;
if (typeof g.TextDecoder === 'undefined') g.TextDecoder = TextDecoder;
