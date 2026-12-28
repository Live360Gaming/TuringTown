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
    return round > 1 && round === rounds - 1 ? 'Double points' : 'Type a short answer';
}

/** With this little time left, what is in the answer box is sent as it is. */
export const SEND_DRAFT_MS = 2000;

/** The unsent words to send because time is nearly up, or null. `sent` is the answer the server already has. */
export function draftToSend(msLeft, draft, sent) {
    const text = (draft ?? '').trim();
    return msLeft !== null && msLeft > 0 && msLeft <= SEND_DRAFT_MS && text && text !== sent ? text : null;
}

/** The TV's line over the cards when no cue is being taught. It never says how many are the AI's: nobody is told. */
export const lineupInstruction = ({round, rounds} = {}) => round === rounds
    ? 'Tap every AI. Most picks on an AI, and humans win.'
    : 'One or two are the AI\'s. Tap them, then lock in.';

/**
 * What a right pick locked in now pays: the round's `value` at first, then less every second down to `scoring.least`. The
 * same sum as the server's CardScoring.Speed, in tens. `msLeft` is the stage's own time, so a pause costs nobody.
 */
export function worthNow({value = 0, scoring} = {}, msLeft) {
    if (!scoring || msLeft == null) return value;
    const {durationMs, fullMs, least} = scoring;
    const took = durationMs - msLeft;
    if (took <= fullMs) return value;
    if (took >= durationMs) return least;
    return Math.round((value - (value - least) * (took - fullMs) / (durationMs - fullMs)) / 10) * 10;
}

/**
 * Whether `count` picks are too many to be a vote in the last round (the server's CardScoring.Votes): more than there can
 * be AIs, or every card that is not the player's own.
 */
export const tooManyForAVote = ({round, rounds, cards = []} = {}, own, count) => round === rounds
    && (count > 2 || (count > 1 && count === cards.filter(card => card.id !== own).length));

/** Whether a chat line was said this round. The cards are numbered afresh each round, so older talk would mislead. */
export const saidThisRound = (message, state) => message.round === state?.round;

/** The phone's line over the cards. */
export function pickHint({round, rounds, chat} = {}) {
    if (round === rounds) return 'This one decides it. Tap every AI.';
    if (chat && round === 2) return 'One or two are the AI\'s. Ask around in the chat.';
    return 'One or two are the AI\'s. Tap them.';
}

/**
 * What the Reveal means for one player: the cards they `picked`, how many of those were an AI's (`found`) of how many there
 * were (`ais`), and their `own` card (or null). `yours` is what the server told only this phone.
 */
export function roundFor({cards = []} = {}, yours) {
    const picked = cards.filter(card => yours?.choices?.includes(card.id));
    return {
        picked,
        own: cards.find(card => card.id === yours?.answers?.[0]) ?? null,
        found: picked.filter(card => card.wasAi).length,
        ais: cards.filter(card => card.wasAi).length,
    };
}

/** 12380 -> "12.4 s". */
export const seconds = ms => `${(ms / 1000).toFixed(1)} s`;

/** The TV's line under the turned cards. The quickest catch has no name: only a human can have one. */
export const revealSummary = ({spotted = 0, players = 0, fastestMs = null} = {}) =>
    `${spotted} of ${players} caught an AI.${fastestMs == null ? '' : ` Fastest: ${seconds(fastestMs)}.`}`;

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
 * carries what the round paid (`points`), how long the player took (`tookMs`, null when the time ran out), and their
 * `total` and `place` so far; `data.nextValue` is what a right pick is worth in the next round.
 */
export function revealLines(data, yours, turned) {
    if (!turned || !yours) return {title: 'Look at the TV'};
    const {picked, own, found, ais} = roundFor(data, yours);
    const wrong = picked.length - found;
    const {total, place, tookMs, points = 0} = yours;
    const believers = own?.picks ? `${own.picks} ${own.picks === 1 ? 'person' : 'people'}` : 'Nobody';
    const time = !picked.length ? '' : tookMs == null ? 'Not locked in, so it paid the least.' : `Locked in after ${seconds(tookMs)}.`;
    const score = total == null ? '' : ` You have ${total}${place == null ? '' : `, ${ordinal(place)} place`}.`;
    const next = data?.round === data?.rounds - 1 && data?.nextValue != null ? `One round left, worth ${data.nextValue} a pick.` : '';
    return {
        title: !picked.length ? 'No pick' : !found ? 'You got fooled!' : ais === 1 ? 'You caught the AI!' : found === ais ? 'You caught them both!' : 'You caught one of two!',
        body: [
            wrong ? `${wrong === 1 ? 'A human' : 'Humans'} wrote ${wrong} of your picks.` : '',
            own ? `${believers} thought your answer was the AI's.` : '',
        ].filter(Boolean).join('\n'),
        detail: [time, `+${points} points.${score}`, next].filter(Boolean).join('\n'),
    };
}

/** Whether the last round's accused is an AI's card that only tied with a human's (a tie counts for the humans). */
export function caughtByTie({cards = [], accused} = {}) {
    const card = cards.find(c => c.id === accused);
    return !!card?.wasAi && cards.some(other => !other.wasAi && other.picks === card.picks);
}

/** "Most robotic human: Red Apple, 2 picks.": whose own answers were taken for the AI's most, or '' when nobody's were. */
export function mostRobotic(rounds = []) {
    const suspects = new Map();
    for (const card of rounds.flatMap(round => round.cards ?? [])) {
        if (card.wasAi || !card.picks) continue;
        suspects.set(card.playerId, {alias: card.alias, picks: (suspects.get(card.playerId)?.picks ?? 0) + card.picks});
    }
    const most = Math.max(0, ...[...suspects.values()].map(suspect => suspect.picks));
    if (most === 0) return '';
    const names = [...suspects.values()].filter(suspect => suspect.picks === most).map(suspect => suspect.alias);
    const picks = `${most} ${most === 1 ? 'pick' : 'picks'}`;
    if (names.length === 1) return `Most robotic human: ${names[0]}, ${picks}.`;
    return `Most robotic humans: ${names.slice(0, -1).join(', ')} and ${names.at(-1)}, ${picks} each.`;
}
