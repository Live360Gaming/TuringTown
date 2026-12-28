// Cues: how a game teaches its rules while it is played. A cue is one short line shown in the TV's header at the moment
// its rule first matters (HostStage.teach). Each game keeps its own in minigames/<id>/data/cues.js:
//   tv     the words, twelve at most, verb first
//   voice  optional: the narration key of the same words. The TV says it once a night: most rooms have someone new in
//          them. After that the words are only shown.
// The phones have no cues of their own: a phone screen's title or status line already says what to do.
// game/test/cues.test.js checks the words against the narration.

const KEY = 'turingtown.cues';

/** Which cues were said tonight, kept in `storage` for a refreshed TV (missing or refusing storage only means they are said again). */
export function createCueBook(storage) {
    const said = new Set();
    try {
        const saved = JSON.parse(storage?.getItem(KEY) ?? '[]');
        if (Array.isArray(saved)) saved.forEach(key => said.add(key));
    } catch {
        // Nothing readable: start afresh.
    }
    return {
        heard: key => said.has(key),
        markHeard(key) {
            said.add(key);
            try {
                storage?.setItem(KEY, JSON.stringify([...said]));
            } catch {
                // Remembered for this visit only.
            }
        },
        /** A new night: every cue is said again. */
        forget() {
            if (said.size === 0) return;
            said.clear();
            try {
                storage?.removeItem(KEY);
            } catch {
                // Nothing was kept.
            }
        },
    };
}

let tonight = null;

/** This TV's own book, opened on first use and kept for its tab. The narration forgets it in the lobby (followNarration). */
export function nightCues() {
    if (tonight) return tonight;
    let storage = null;
    try {
        storage = window.sessionStorage;
    } catch {
        // Storage is off.
    }
    return tonight = createCueBook(storage);
}
