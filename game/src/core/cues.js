// Cues: how a game teaches its rules while it is played. A cue is one short line shown in the TV's header at the moment
// its rule first matters (HostStage.teach). Each game keeps its own in minigames/<id>/data/cues.js:
//   tv     the words, twelve at most, verb first
//   voice  optional: the narration key of the same words. The TV says it until it has been heard once on this device;
//          from then on the words are only shown.
// The phones have no cues of their own: a phone screen's title or status line already says what to do.
// game/test/cues.test.js checks the words against the narration.

const KEY = 'turingtown.cues';

/** Which cues this device has said, kept in `storage` (missing or refusing storage just means they are said again). */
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
    };
}
