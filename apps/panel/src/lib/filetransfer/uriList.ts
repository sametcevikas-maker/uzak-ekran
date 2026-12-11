/**
 * Files copied on the agent arrive on the shared clipboard as text/uri-list
 * (file:/// URIs, one per line). These turn them back into Windows paths the
 * agent accepts in a Download request.
 */

export interface RemoteFileRef {
  name: string;
  path: string;
}

export function parseUriList(text: string): RemoteFileRef[] {
  const files: RemoteFileRef[] = [];
  for (const raw of text.split(/\r?\n/)) {
    const line = raw.trim();
    if (!line || line.startsWith('#')) continue;
    let url: URL;
    try {
      url = new URL(line);
    } catch {
      continue;
    }
    if (url.protocol !== 'file:') continue;
    let path: string;
    try {
      path = decodeURIComponent(url.pathname);
    } catch {
      continue;
    }
    // file:///C:/a/b.txt → C:\a\b.txt ; file://server/share/x → \\server\share\x
    if (url.host) path = `\\\\${url.host}${path.replace(/\//g, '\\')}`;
    else path = path.replace(/^\/(?=[A-Za-z]:)/, '').replace(/\//g, '\\');
    const name = path.split('\\').filter(Boolean).pop() ?? path;
    files.push({ name, path });
  }
  return files;
}
