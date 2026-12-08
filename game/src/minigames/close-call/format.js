// How Close Call writes numbers: thousands separated, at most three decimals ("8,849", "42.195").

export const formatNumber = value => value == null ? '' : Number(value).toLocaleString('en-US', {maximumFractionDigits: 3});

/** "8,849 metres", or "1969" for a year (a year reads wrong with a separator). */
export function withUnit(value, unit) {
    if (value == null) return '';
    return unit === 'year' ? `${Math.round(value)}` : `${formatNumber(value)} ${unit}`;
}

/**
 * The number a player typed, or null: spaces and thousands separators are ignored, and a comma alone is taken as the
 * decimal point ("42,2").
 */
export function parseGuess(text) {
    let t = (text ?? '').trim().replace(/\s+/g, '');
    if (!t) return null;
    if (t.includes('.') || (t.match(/,/g) ?? []).length > 1 || /,\d{3}$/.test(t)) t = t.replace(/,/g, '');
    else t = t.replace(',', '.');
    if (!/^-?\d*\.?\d+$/.test(t)) return null;
    const value = Number(t);
    return Number.isFinite(value) ? value : null;
}
