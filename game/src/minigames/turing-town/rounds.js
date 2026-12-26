// The words both the TV and the phones need for a round, and what a round did for one player. Pure, so game/test can
// check it. `data` is the server's stage data (Services/Games/TuringTown/TuringTownData.cs).

/** "Round 3 of 4: 500 points", or without the points when no `value` is given. The first round does not talk about points yet. */
export const roundTitle = ({round, rounds, value} = {}) => `Round ${round} of ${rounds}${round > 1 && value != null ? `: ${value} points` : ''}`;

/** The TV's line under the prompt while everyone writes: what decides the last round, else why a round was skipped. */
export function writingNote({round, rounds, skipped} = {}) {
    if (round === rounds) return 'If the most-picked card is an AI\'s, the humans win. If not, the AI does.';
    if (skipped) return 'Too few answers last round. Here\'s the next one.';
    return 'Nobody sees who wrote what until the end. No real names.';
}

/** The title over the phone's answer box. The round before the last pays double, as on the server. */
export function writingTitle({round, rounds} = {}) {
    if (round === rounds) return 'This one decides it';
    if (round === 2) return 'Write like an AI. Fool people.';
    return round > 1 && round === rounds - 1 ? 'Double points' : 'Type a short answer';
}

/** With this little time left, what is in the answer box is sent as it is. */
export const SEND_DRAFT_MS = 2000;

/** The unsent words to send because time is nearly up, or null. `sent` is the answer the server already has. */
export function draftToSend(msLeft, draft, sent) {
    const text = (draft ?? '').trim();
    return msLeft !== null && msLeft > 0 && msLeft <= SEND_DRAFT_MS && text && text !== sent ? text : null;
}

/** The TV's line over the cards when no cue is being taught. */
export function lineupInstruction({round, rounds} = {}) {
    if (round === rounds) return 'Tap the AI. Most picks on an AI, and humans win.';
    return round === 2 ? 'Keep your phone hidden. Nobody has to tell the truth.' : 'Tap the AI\'s answer on your phone.';
}

/** Whether a chat line was said this round. The cards are numbered afresh each round, so older talk would mislead. */
export const saidThisRound = (message, state) => message.round === state?.round;

/** The phone's line over the cards. */
export function pickHint({round, rounds, chat, aiCards} = {}) {
    if (round === rounds) return 'This one decides it. Tap the AI\'s answer.';
    if (chat && round === 2) return 'Tap the AI\'s answer. Then bluff in the chat.';
    return aiCards > 1 ? `The AI wrote ${aiCards} of these. Tap one.` : 'Tap the AI\'s answer.';
}

/**
 * What the Reveal means for one player: `picked` and `own` are cards (or null), `points` what they earned this round.
 * `yours` is what the server told only this phone: its pick and its own card.
 */
export function roundFor({cards = [], value = 0} = {}, yours) {
    const find = id => (id == null ? null : cards.find(card => card.id === id) ?? null);
    const picked = find(yours?.choice);
    const own = find(yours?.answers?.[0]);
    return {picked, own, points: (picked?.wasAi ? value : 0) + (own?.picks ?? 0) * value};
}

// The Reveal, staged the same for every card so the timing says nothing: how many picked each, a beat, who wrote them,
// and what it means. The phones wait for the same moment, so they never give the TV's away. All settled within REVEAL_MS.
export const PICKS_AT_MS = 300;
export const TRUTH_AT_MS = 1400;
export const LINE_AT_MS = 1700;
// The server's RevealSeconds, only for a screen that opens in the middle of a Reveal.
const REVEAL_STAGE_MS = 12000;

/**
 * How far into the Reveal a screen opens: `msInto` when it saw the stage begin, else worked out from the time left. A
 * refreshed screen that is past a moment shows it at once.
 */
export function revealElapsed(msInto, msLeft) {
    if (msInto !== null) return msInto;
    return msLeft === null ? 0 : Math.max(0, REVEAL_STAGE_MS - msLeft);
}

/** 1 -> "1st", 12 -> "12th", 22 -> "22nd". */
export function ordinal(n) {
    const teen = n % 100 >= 11 && n % 100 <= 13;
    return `${n}${(!teen && ['', 'st', 'nd', 'rd'][n % 10]) || 'th'}`;
}

/**
 * The phone's words for the Reveal: nothing before the cards have turned, or before the phone knows its own part. `yours`
 * carries the player's `total` and `place` so far, and `data.nextValue` what a right pick is worth in the next round.
 */
export function revealLines(data, yours, turned) {
    if (!turned || !yours) return {title: 'Look at the TV'};
    const {picked, own, points} = roundFor(data, yours);
    const believers = own?.picks ? `${own.picks} ${own.picks === 1 ? 'person' : 'people'}` : 'Nobody';
    const {total, place} = yours;
    const score = total == null ? '' : ` You have ${total}${place == null ? '' : `, ${ordinal(place)} place`}.`;
    const next = data?.round === data?.rounds - 1 && data?.nextValue != null ? `One round left, worth ${data.nextValue} a pick.` : '';
    return {
        title: !picked ? 'No pick' : picked.wasAi ? 'You caught the AI!' : 'You got fooled!',
        body: [picked && !picked.wasAi ? 'A human wrote that one.' : '', own ? `${believers} thought your answer was the AI's.` : ''].filter(Boolean).join('\n'),
        detail: [`+${points} points.${score}`, next].filter(Boolean).join('\n'),
    };
}

/** Whether the last round's accused is an AI's card that only tied with a human's (a tie counts for the humans). */
export function caughtByTie({cards = [], accused} = {}) {
    const card = cards.find(c => c.id === accused);
    return !!card?.wasAi && cards.some(other => !other.wasAi && other.picks === card.picks);
}

/** "Best liar: Red Apple, 2 picks.": whose own answers were taken for the AI's most, or '' when nobody's were. */
export function bestLiar(rounds = []) {
    const liars = new Map();
    for (const card of rounds.flatMap(round => round.cards ?? [])) {
        if (card.wasAi || !card.picks) continue;
        liars.set(card.playerId, {alias: card.alias, picks: (liars.get(card.playerId)?.picks ?? 0) + card.picks});
    }
    const most = Math.max(0, ...[...liars.values()].map(liar => liar.picks));
    if (most === 0) return '';
    const names = [...liars.values()].filter(liar => liar.picks === most).map(liar => liar.alias);
    const picks = `${most} ${most === 1 ? 'pick' : 'picks'}`;
    if (names.length === 1) return `Best liar: ${names[0]}, ${picks}.`;
    return `Best liars: ${names.slice(0, -1).join(', ')} and ${names.at(-1)}, ${picks} each.`;
}
