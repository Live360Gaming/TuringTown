import * as Phaser from 'phaser';
import {HOST_CENTER_X, HOST_WIDTH} from '../../../../constants.js';
import {createAvatar} from '../../../../core/characters.js';
import {textStyle} from '../../../../core/theme.js';
import {animate, popIn, pulse} from '../../../../core/ui/motion.js';
import {addNameplate} from '../../../../core/ui/Nameplate.js';

// The TV's game screen: everyone sits in a random order along a long table, and what they say pops up in a
// speech bubble above their character. Used by the discussion and the vote.

// Layout on the 1280x720 TV. The table (assets/table.png, cropped to its edges) is scaled to TABLE_WIDTH and sits
// on the bottom of the screen. Its polished counter top starts about 63px below its top edge and the front lip is
// about 114px down, so a character centred at AVATAR_Y is hidden below the counter's back edge, and NAME_Y is the
// middle of the counter top.
const TABLE_WIDTH = 1200;
const TABLE_BOTTOM = 712;
const AVATAR_Y = 410;
const NAME_Y = 490;
const BUBBLE_MAX_WIDTH = 280;
// How far a bubble is lifted above its neighbour's when seats are close.
const STAGGER = 70;
const BUBBLE_MIN_WIDTH = 96;
const BUBBLE_SECONDS = 7;

/**
 * Draws the table and the seated characters (redrawn as the roster changes) and returns
 * `{showBubble(message), showRecent(transcript)}`. `scene` must be a HostStage.
 *
 * With `drift: true` the living characters slowly shuffle a little left and right at random, like people
 * talking round a table. They never stray far from their seat, so neighbours do not pile up.
 *
 * `ceiling()` returns the highest y a bubble may reach, so bubbles never cover what the screen shows above the table
 * (the hot seat question). A message too long for the room left is cut with "…": the phones have the full chat.
 */
export function createTable(scene, {drift = false, ceiling = () => 140} = {}) {
    const session = scene.session;
    const seats = new Map(); // player id -> {x, size, index, avatar, plate, look}
    const bubbles = new Map(); // player id -> container
    const typingBubbles = new Map(); // player id -> container with animated dots
    const drifts = new Map(); // player id -> the wander tween running now
    let seatGap = HOST_WIDTH;
    let layoutKey = '';

    // Each character keeps wandering to a new random spot near its seat, at its own pace.
    const startDrift = (id, avatar, seatX, range) => {
        const step = () => {
            if (!avatar.active) return;
            // A wander that never ends (each step starts the next); none at all under reduced motion.
            const {tween} = animate(scene, {
                targets: avatar,
                x: seatX + Phaser.Math.Between(-range, range),
                duration: Phaser.Math.Between(1200, 3200),
                delay: Phaser.Math.Between(0, 600),
                ease: 'Sine.easeInOut',
                onComplete: step,
            }, {loop: true});
            if (tween) drifts.set(id, tween);
        };
        step();
    };

    const removeSeat = id => {
        const seat = seats.get(id);
        if (!seat) return;
        drifts.get(id)?.remove();
        drifts.delete(id);
        seat.avatar.destroy();
        seat.plate.destroy();
        seats.delete(id);
    };

    // What a seat draws: a change to any of these redraws that seat alone.
    const lookOf = player => `${session.spriteKey(player)}|${player.alive}|${player.alias}`;

    // Behind the table: the characters. In front of it: the table, then the name cards on top.
    const addSeat = (player, index, x, size) => {
        const avatar = createAvatar(scene, x, AVATAR_Y, size, player, {dim: !player.alive}).setDepth(0);
        // The name cards sit on the polished counter top, clear of the sign on the front of the table.
        const plate = addNameplate(scene, x, NAME_Y, player, {maxWidth: seatGap - 6, fontSize: 22})
            .setDepth(2).setAlpha(player.alive ? 1 : 0.4);
        seats.set(player.id, {x, size, index, avatar, plate, look: lookOf(player)});
        if (drift && player.alive) startDrift(player.id, avatar, x, seatGap * 0.15);
    };

    // The table image is cropped to its edges, so it can be placed by its bottom centre. It never changes.
    const table = scene.add.image(HOST_CENTER_X, TABLE_BOTTOM, 'table').setOrigin(0.5, 1).setDepth(1);
    table.setScale(TABLE_WIDTH / table.width);

    // Roster events come often (ready, presence, a vote); only the seats that look different are redrawn, and the
    // whole row only when someone sits down or leaves.
    const draw = () => {
        const players = session.seatedRoster();
        const key = players.map(player => player.id).join(',');
        if (key !== layoutKey) {
            layoutKey = key;
            [...seats.keys()].forEach(removeSeat);
            const gap = (HOST_WIDTH - 220) / Math.max(players.length, 1);
            seatGap = gap;
            const size = Math.min(150, gap * 0.95);
            const startX = HOST_CENTER_X - ((players.length - 1) * gap) / 2;
            players.forEach((player, i) => addSeat(player, i, startX + i * gap, size));
            return;
        }
        players.forEach((player, i) => {
            const seat = seats.get(player.id);
            if (seat.look === lookOf(player)) return;
            removeSeat(player.id);
            addSeat(player, i, seat.x, seat.size);
        });
    };

    scene.listen(session, 'roster', draw);
    draw();

    // A bubble above the speaker. When seats are close, odd seats lift their bubble so neighbours do not overlap; when
    // there is no room to lift (a tall card under the header), bubbles stay level and narrower than the seat gap.
    const showBubble = message => {
        const seat = seats.get(message.playerId);
        if (!seat) return;

        bubbles.get(message.playerId)?.destroy();
        hideTyping(message.playerId);

        const text = scene.add.text(0, 0, message.text, textStyle('bubble', {
            align: 'center', wordWrap: {width: 200, useAdvancedWrap: true},
        })).setOrigin(0.5, 1);
        const lineHeight = text.height / Math.max(1, text.getWrappedText().length);
        const base = AVATAR_Y - seat.size / 2 - 14;
        const roomAt = bottom => bottom - 10 - ceiling() - 24;
        // Lifting only helps if a lifted bubble still has room for two lines.
        const close = seatGap < BUBBLE_MAX_WIDTH + 12;
        const canLift = roomAt(base - STAGGER) >= 2 * lineHeight;
        const stagger = close && canLift && seat.index % 2 === 1 ? STAGGER : 0;
        // Level neighbours must fit side by side; lifted ones may reach past the gap.
        const limit = close && !canLift ? seatGap - 12 : seatGap * 1.6;
        const maxWidth = Math.max(BUBBLE_MIN_WIDTH, Math.min(BUBBLE_MAX_WIDTH, limit));
        // As wide as the words need, so a short "lol no" is a small bubble.
        text.setWordWrapWidth(maxWidth - 24, true);
        const width = Math.max(BUBBLE_MIN_WIDTH, Math.min(maxWidth, text.width + 28));

        const bottom = base - stagger;
        // At least two lines always show, even when the card above leaves little room.
        fitLines(text, Math.max(2 * lineHeight, roomAt(bottom)));
        const height = text.height + 24;

        const background = scene.add.graphics();
        // A message that @mentions someone gets a golden bubble, so the room sees who is being spoken to.
        const bubbleColor = message.mentions?.length ? 0xffe082 : 0xffffff;
        background.fillStyle(bubbleColor, 1).fillRoundedRect(-width / 2, -height - 10, width, height, 18);
        background.fillTriangle(-12, -10, 12, -10, 0, 6);
        text.setPosition(0, -22);

        // Above wherever the character is standing right now (they drift during the discussion).
        const x = Math.min(HOST_WIDTH - width / 2 - 10, Math.max(width / 2 + 10, seat.avatar.x));
        const bubble = scene.add.container(x, bottom, [background, text]).setDepth(3);
        bubbles.set(message.playerId, bubble);
        // The bubble grows out of its tail and the speaker gives a small nod: the same for every seat, bot or human.
        popIn(scene, bubble, {from: 0.7, duration: 200});
        pulse(scene, seat.avatar, {scale: 1.06, duration: 140});

        scene.time.delayedCall(BUBBLE_SECONDS * 1000, () => {
            if (bubbles.get(message.playerId) !== bubble) return;
            animate(scene, {targets: bubble, alpha: 0, duration: 400}, {
                final: () => {
                    bubble.destroy();
                    if (bubbles.get(message.playerId) === bubble) bubbles.delete(message.playerId);
                },
            });
        });
    };

    scene.listen(session, 'chat', showBubble);

    // Three bouncing dots above whoever is typing. A bot that is thinking looks exactly like a person at the keyboard.
    function hideTyping(playerId) {
        const bubble = typingBubbles.get(playerId);
        if (!bubble) return;
        scene.tweens.killTweensOf(bubble.list);
        bubble.destroy();
        typingBubbles.delete(playerId);
    }

    const showTyping = playerId => {
        const seat = seats.get(playerId);
        if (!seat || typingBubbles.has(playerId)) return;

        const background = scene.add.graphics();
        background.fillStyle(0xffffff, 1).fillRoundedRect(-44, -56, 88, 46, 23);
        background.fillTriangle(-10, -10, 10, -10, 0, 4);
        const dots = [-22, 0, 22].map((dx, i) => {
            const dot = scene.add.circle(dx, -33, 7, 0x6b7280);
            animate(scene, {targets: dot, y: -41, duration: 350, yoyo: true, repeat: -1, delay: i * 140, ease: 'Sine.easeInOut'}, {loop: true});
            return dot;
        });
        const x = Math.min(HOST_WIDTH - 54, Math.max(54, seat.avatar.x));
        const bubble = scene.add.container(x, AVATAR_Y - seat.size / 2 - 14, [background, ...dots]).setDepth(3);
        typingBubbles.set(playerId, bubble);
    };

    scene.listen(session, 'typing', typing => {
        [...typingBubbles.keys()].filter(id => !typing.has(id)).forEach(hideTyping);
        typing.forEach(showTyping);
    });

    // The TV may open mid-discussion (a refresh): show what was said in the last few seconds.
    const showRecent = transcript => {
        const cutoff = session.serverNow() - BUBBLE_SECONDS * 1000;
        const latest = new Map();
        transcript.forEach(message => latest.set(message.playerId, message));
        latest.forEach(message => {
            if (message.sentAtUtcMs >= cutoff) showBubble(message);
        });
    };

    return {showBubble, showRecent};
}

/** Cuts a wrapped text to the lines that fit in `maxHeight` px, ending the last one with "…". */
function fitLines(text, maxHeight) {
    if (text.height <= maxHeight) return;
    const lines = text.getWrappedText();
    const lineHeight = text.height / Math.max(1, lines.length);
    const keep = Math.max(1, Math.floor(maxHeight / lineHeight));
    if (keep >= lines.length) return;
    const kept = lines.slice(0, keep);
    kept[keep - 1] = `${kept[keep - 1].replace(/\s*\S{0,3}$/, '')}…`;
    text.setText(kept.join(' '));
    // Re-wrapping can add a line back; trim the end until it fits.
    while (text.height > maxHeight && text.text.length > 2) text.setText(`${text.text.slice(0, -2).trimEnd()}…`);
}
