import * as Phaser from 'phaser';
import {HOST_CENTER_X, HOST_WIDTH} from '../../../../constants.js';
import {createAvatar} from '../../../../core/characters.js';
import {animate} from '../../../../core/ui/motion.js';
import {addNameplate} from '../../../../core/ui/Nameplate.js';

// Everyone sits in a random order along a long table on the TV while they write.

// Layout on the 1280x720 TV. The table (assets/table.png, cropped to its edges) is scaled to TABLE_WIDTH and sits
// on the bottom of the screen. Its polished counter top starts about 63px below its top edge and the front lip is
// about 114px down, so a character centred at AVATAR_Y is hidden below the counter's back edge, and NAME_Y is the
// middle of the counter top.
const TABLE_WIDTH = 1200;
const TABLE_BOTTOM = 712;
const AVATAR_Y = 410;
const NAME_Y = 490;

/**
 * Draws the table and the seated characters, redrawn as the roster changes. The characters slowly shuffle a little left
 * and right at random, like people round a table, never far from their seat. `scene` must be a HostStage.
 */
export function createTable(scene) {
    const session = scene.session;
    const seats = new Map(); // player id -> {x, size, avatar, plate, look}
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
    const addSeat = (player, x, size) => {
        const avatar = createAvatar(scene, x, AVATAR_Y, size, player, {dim: !player.alive}).setDepth(0);
        // The name cards sit on the polished counter top, clear of the sign on the front of the table.
        const plate = addNameplate(scene, x, NAME_Y, player, {maxWidth: seatGap - 6, fontSize: 22})
            .setDepth(2).setAlpha(player.alive ? 1 : 0.4);
        seats.set(player.id, {x, size, avatar, plate, look: lookOf(player)});
        if (player.alive) startDrift(player.id, avatar, x, seatGap * 0.15);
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
            players.forEach((player, i) => addSeat(player, startX + i * gap, size));
            return;
        }
        players.forEach((player, i) => {
            const seat = seats.get(player.id);
            if (seat.look === lookOf(player)) return;
            removeSeat(player.id);
            addSeat(player, seat.x, seat.size);
        });
    };

    scene.listen(session, 'roster', draw);
    draw();
}
