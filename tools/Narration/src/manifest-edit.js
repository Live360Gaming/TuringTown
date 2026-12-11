// Writes a line's durationMs back into its list without re-serialising the file: the lists keep one entry per line
// and CRLF endings, so only the number on that key's line changes.

/** Returns `text` with the durationMs on `key`'s line set to `durationMs`. Throws unless exactly one line matches. */
export function setDuration(text, key, durationMs) {
    const lines = text.split('\n');
    const needle = `"key": ${JSON.stringify(key)}`;
    const hits = lines.map((line, i) => (line.includes(needle) ? i : -1)).filter(i => i >= 0);
    if (hits.length !== 1) throw new Error(`Expected one line with ${needle}, found ${hits.length}`);
    const i = hits[0];
    const updated = lines[i].replace(/("durationMs":\s*)\d+/, `$1${Math.round(durationMs)}`);
    if (updated === lines[i] && !/"durationMs":\s*\d+/.test(lines[i])) throw new Error(`The line for "${key}" has no durationMs`);
    lines[i] = updated;
    return lines.join('\n');
}
