// Writes a line's durationMs back into its list without re-serialising the file: the lists keep one entry per line
// and CRLF endings, so only the number on that key's line changes.

/** The index of `key`'s line in `lines`. Throws unless exactly one line matches. */
function lineOf(lines, key) {
    const needle = `"key": ${JSON.stringify(key)}`;
    const hits = lines.map((line, i) => (line.includes(needle) ? i : -1)).filter(i => i >= 0);
    if (hits.length !== 1) throw new Error(`Expected one line with ${needle}, found ${hits.length}`);
    return hits[0];
}

/** Returns `text` with the durationMs on `key`'s line set to `durationMs`. Throws unless exactly one line matches. */
export function setDuration(text, key, durationMs) {
    const lines = text.split('\n');
    const i = lineOf(lines, key);
    const updated = lines[i].replace(/("durationMs":\s*)\d+/, `$1${Math.round(durationMs)}`);
    if (updated === lines[i] && !/"durationMs":\s*\d+/.test(lines[i])) throw new Error(`The line for "${key}" has no durationMs`);
    lines[i] = updated;
    return lines.join('\n');
}

/** Returns `text` with the number `field` on `key`'s line set to `value`, added just before durationMs when missing. */
export function setNumber(text, key, field, value) {
    if (!Number.isFinite(value)) throw new Error(`${field} must be a number`);
    const lines = text.split('\n');
    const i = lineOf(lines, key);
    const own = new RegExp(`("${field}":\\s*)-?[\\d.]+`);
    if (own.test(lines[i])) lines[i] = lines[i].replace(own, `$1${value}`);
    else if (lines[i].includes('"durationMs"')) lines[i] = lines[i].replace('"durationMs"', `"${field}": ${value}, "durationMs"`);
    else throw new Error(`The line for "${key}" has no durationMs`);
    return lines.join('\n');
}
