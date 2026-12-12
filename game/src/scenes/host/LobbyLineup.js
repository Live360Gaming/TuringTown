import * as Phaser from "phaser";
import {HOST_CENTER_X, HOST_WIDTH} from "../../constants.js";
import {createPlaceholderAvatar} from "../../core/characters.js";
import {COLORS, HEX, textStyle} from "../../core/theme.js";
import {popIn, pulse} from "../../core/ui/motion.js";

// Where the lineup stands on the TV lobby's floor.
const FEET_Y = 640;

/**
 * The TV lobby's lineup on the floor: one slot for each seat the room allows, filled by the players who have joined
 * as anonymous silhouettes (the lobby does not say who is who). Seats still open show a dashed circle, so everyone can
 * see how many are expected. Make one per visit (the scene object is reused).
 */
export class LobbyLineup {
    constructor(scene) {
        this.scene = scene;
        this.items = [];
        this.placeholderOf = new Map();
        this.drawnKey = null;
        // The seats, and the ready seats, last drawn: only a change animates (null: the first drawing stays still).
        this.shownIds = null;
        this.shownReady = null;
    }

    /** Draws `roster` in `maxPlayers` slots. Roster events come often, so nothing is redrawn unless the lineup changed. */
    draw(roster, maxPlayers) {
        const slots = Math.max(maxPlayers ?? 0, roster.length, 1);
        const key = `${slots}|${roster.map(p => `${p.id}:${p.ready}:${p.connected}`).join(',')}`;
        if (key === this.drawnKey) return;
        this.drawnKey = key;
        const scene = this.scene;
        this.items.forEach(item => item.destroy());
        this.items = [];
        // Forget silhouettes of players who are gone, so their pick can be reused.
        const ids = new Set(roster.map(p => p.id));
        for (const id of this.placeholderOf.keys()) if (!ids.has(id)) this.placeholderOf.delete(id);

        const gap = Math.min(250, (HOST_WIDTH - 180) / slots);
        const size = Math.min(180, gap * 0.82);
        const startX = HOST_CENTER_X - ((slots - 1) * gap) / 2;
        const y = FEET_Y - size / 2;

        const shown = this.shownIds;
        const shownReady = this.shownReady;
        this.shownIds = ids;
        this.shownReady = new Set(roster.filter(p => p.ready).map(p => p.id));

        for (let i = 0; i < slots; i++) {
            const x = startX + i * gap;
            const player = roster[i];
            if (!player) {
                this.items.push(this.drawEmptySeat(x, y, size));
                continue;
            }
            const avatar = createPlaceholderAvatar(scene, x, y, size, this.placeholderIndex(player), {dim: !player.connected});
            this.items.push(avatar);
            // Ready players are covered in green and cut to the ring drawn around them.
            if (player.ready) this.items.push(...this.drawReadyOverlay(avatar, x, y, size));
            const badge = this.drawReadyBadge(x, FEET_Y + 28, player.ready);
            this.items.push(badge);
            if (shown && !shown.has(player.id)) popIn(scene, avatar);
            else if (shownReady && player.ready && !shownReady.has(player.id)) pulse(scene, badge, {scale: 1.15, duration: 180});
            if (!player.connected) {
                this.items.push(scene.add.text(x, FEET_Y + 56, 'Reconnecting…',
                    textStyle('bodyOnArt', {fontSize: '16px', color: COLORS.pink})).setOrigin(0.5));
            }
        }
    }

    /** Each player keeps the same silhouette for as long as they are in the lobby (the roster is sorted by name). */
    placeholderIndex(player) {
        if (!this.placeholderOf.has(player.id)) {
            const used = new Set(this.placeholderOf.values());
            let index = 0;
            while (used.has(index)) index++;
            this.placeholderOf.set(player.id, index);
        }
        return this.placeholderOf.get(player.id);
    }

    /**
     * A green wash over the character's shape (same art, tinted and added on top), a glowing ring around it, and the
     * character clipped to that ring so nothing pokes out past it. Returns the ring and the mask shape, which are
     * destroyed along with the avatar.
     */
    drawReadyOverlay(avatar, x, y, size) {
        const scene = this.scene;
        const wash = scene.add.image(0, 0, avatar.list[0].texture.key).setDisplaySize(size, size)
            .setTintFill(HEX.green).setBlendMode(Phaser.BlendModes.ADD).setAlpha(0.4);
        avatar.add(wash);
        const radius = size * 0.44;
        const clip = scene.make.graphics({x, y}, false).fillStyle(0xffffff).fillCircle(0, 0, radius);
        avatar.setMask(clip.createGeometryMask());
        const ring = scene.add.graphics().setPosition(x, y).setAlpha(avatar.alpha)
            .lineStyle(12, HEX.green, 0.18).strokeCircle(0, 0, radius)
            .lineStyle(4, HEX.green, 0.95).strokeCircle(0, 0, radius);
        return [ring, clip];
    }

    /** "READY" in a solid green pill, or "NOT READY" in a dark pill with a gold edge: distinct by color and shape. */
    drawReadyBadge(x, y, ready) {
        const scene = this.scene;
        const label = scene.add.text(0, 0, ready ? 'READY ✓' : 'NOT READY', textStyle('meta', {fontSize: '18px', color: ready ? COLORS.bgDeep : COLORS.gold})).setOrigin(0.5);
        const w = label.width + 28, h = 30;
        const bg = scene.add.graphics();
        if (ready) bg.fillStyle(HEX.green, 1).fillRoundedRect(-w / 2, -h / 2, w, h, h / 2);
        else bg.fillStyle(HEX.bgDeep, 0.9).fillRoundedRect(-w / 2, -h / 2, w, h, h / 2).lineStyle(2, HEX.gold, 0.9).strokeRoundedRect(-w / 2, -h / 2, w, h, h / 2);
        return scene.add.container(x, y, [bg, label]);
    }

    /** A dashed circle with "Waiting..." for a seat nobody has taken. */
    drawEmptySeat(x, y, size) {
        const scene = this.scene;
        const radius = size * 0.36;
        const ring = scene.add.graphics();
        ring.fillStyle(HEX.bgDeep, 0.35).fillCircle(0, 0, radius);
        ring.lineStyle(3, HEX.cyan, 0.7);
        const segments = 20;
        for (let k = 0; k < segments; k += 2) {
            ring.beginPath();
            ring.arc(0, 0, radius, (k / segments) * Math.PI * 2, ((k + 1) / segments) * Math.PI * 2);
            ring.strokePath();
        }
        const label = scene.add.text(0, 0, 'Waiting…', textStyle('bodyOnArt', {fontSize: '18px'})).setOrigin(0.5);
        if (label.width > radius * 1.8) label.setScale(radius * 1.8 / label.width);
        // The ring and its label are drawn around (0, 0) and the container puts them on the seat.
        return scene.add.container(x, y, [ring, label]);
    }
}
