// What the phone's buzzer is doing right now. Pure, so it is tested without a screen (game/test/buzzer.test.js).
export const BUZZER = {WAIT: 'wait', FROZEN: 'frozen', OPEN: 'open'};

/**
 * `early` is true once this phone pressed before the buzzer opened: it then stays frozen until `freezeMs` after the
 * opening, as on the server (ShoutOutEngine.TryBuzz). The opening is read from the state each time, since a pause moves it.
 */
export function buzzerState({buzzOpensAtUtcMs = 0, freezeMs = 0} = {}, now, early) {
    if (early && now < buzzOpensAtUtcMs + freezeMs) return BUZZER.FROZEN;
    return now >= buzzOpensAtUtcMs ? BUZZER.OPEN : BUZZER.WAIT;
}

/** The line under the buzzer. A question that reopened after a wrong answer (someone is out) only needs a "get ready". */
export function buzzerHint(state, {double = false, out = []} = {}) {
    if (state === BUZZER.FROZEN) return "Too early! You're frozen.";
    if (state === BUZZER.OPEN) return double ? 'Double points. BUZZ!' : 'Know it? BUZZ!';
    return out.length ? 'Your chance! Wait for red...' : 'Wait for red, then BUZZ.';
}
