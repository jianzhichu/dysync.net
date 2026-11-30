type ParsedVersion = { family: string; numbers: string[]; prerelease: string[] };

function parseVersion(tag: string): ParsedVersion | null {
  const match = tag.trim().match(/^(?:(fn|docker|beta|arm)[_-])?v?(\d+(?:\.\d+)*)(?:-([0-9a-z.-]+))?(?:\+[0-9a-z.-]+)?$/i);
  if (!match) return null;
  return { family: match[1]?.toLowerCase() || 'docker', numbers: match[2].split('.'), prerelease: match[3]?.split('.') || [] };
}

function compareNumber(left: string, right: string): number {
  left = left.replace(/^0+(?=\d)/, '');
  right = right.replace(/^0+(?=\d)/, '');
  return left.length === right.length ? (left === right ? 0 : left > right ? 1 : -1) : left.length > right.length ? 1 : -1;
}

// Named channels such as latest/dev do not identify the installed build's age.
export function compareVersionTags(left: string, right: string): number | null {
  const a = parseVersion(left), b = parseVersion(right);
  if (!a || !b || a.family !== b.family) return null;
  for (let i = 0; i < Math.max(a.numbers.length, b.numbers.length); i++) {
    const difference = compareNumber(a.numbers[i] || '0', b.numbers[i] || '0');
    if (difference) return difference;
  }
  if (!a.prerelease.length || !b.prerelease.length)
    return a.prerelease.length === b.prerelease.length ? 0 : a.prerelease.length ? -1 : 1;
  for (let i = 0; i < Math.max(a.prerelease.length, b.prerelease.length); i++) {
    const x = a.prerelease[i], y = b.prerelease[i];
    if (x === undefined || y === undefined) return x === y ? 0 : x === undefined ? -1 : 1;
    if (x === y) continue;
    const xNumeric = /^\d+$/.test(x), yNumeric = /^\d+$/.test(y);
    if (xNumeric && yNumeric) { const difference = compareNumber(x, y); if (difference) return difference; }
    else return xNumeric !== yNumeric ? xNumeric ? -1 : 1 : x > y ? 1 : -1;
  }
  return 0;
}

export function buildVersionDisplay(rawData: string[], currentTag?: string, channelUpdate?: { canCompare: boolean; hasUpdate: boolean }) {
  const tags = [...new Set(rawData.filter(tag => typeof tag === 'string').map(tag => tag.trim()).filter(Boolean))];
  const current = currentTag?.trim() || tags[0];
  if (!current) return { versions: [], hasNewVersion: false };
  const others = tags.filter(tag => tag !== current);
  let latest = current;
  for (const tag of others) if ((compareVersionTags(tag, latest) ?? -1) > 0) latest = tag;
  const hasNewVersion = current.toLowerCase() === 'latest'
    ? channelUpdate?.canCompare === true && channelUpdate.hasUpdate === true
    : (compareVersionTags(latest, current) ?? 0) > 0;
  const versions = [latest].map(tag => {
    const markers: string[] = [];
    if (tag === current) markers.push('当前版本');
    if (tag === latest && compareVersionTags(current, current) !== null) markers.push('最新版');
    return tag + markers.map(marker => `（${marker}）`).join('');
  });
  return { versions, hasNewVersion };
}
