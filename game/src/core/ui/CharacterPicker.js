import * as Phaser from 'phaser';
import {CHARACTER_KEYS} from '../../constants.js';
import {MIN_TOUCH} from '../stage/playerMetrics.js';
import {HEX} from '../theme.js';
import {createTextButton} from './Button.js';
import * as motion from './motion.js';

const PICK_SIZE = 76;
// A tap that moves less than this is a pick; more is a drag of the picker strip.
const DRAG_SLOP = 8;

/**
 * The phone lobby's row of characters to wear. Up to two rows it is a grid; with more characters than two rows hold it
 * becomes one row that scrolls (drag, wheel or the arrows), so it never pushes the buttons off the card however many
 * characters there are. Yours is outlined; tapping another calls `onPick(key)`. Two players may wear the same face:
 * the lobby does not say who has which, because the bots pick theirs from the same faces when the game starts.
 *
 * The tiles live in one container so the strip can scroll and be clipped; a single zone over the picker takes the taps
 * and drags, so a tile hidden behind the clip can never be picked. It cleans up after itself when the scene shuts down.
 */
export class CharacterPicker {
    constructor(scene, {onPick, keys = CHARACTER_KEYS} = {}) {
        this.scene = scene;
        this.onPick = onPick;
        this.keys = keys;
        this.tiles = [];
        this.selected = null;
        this.mode = 'grid';
        this.scroll = 0;
        this.maxScroll = 0;
        this.cell = 0;
        this.view = null;
        this.drag = null;
        this.centred = false;

        this.strip = scene.add.container(0, 0);
        this.clip = scene.make.graphics({}, false);
        this.zone = scene.add.zone(0, 0, 1, 1).setOrigin(0, 0).setInteractive({useHandCursor: true});
        this.zone.on('pointerdown', this.down, this);
        scene.input.on('pointermove', this.move, this);
        scene.input.on('pointerup', this.up, this);
        scene.input.on('wheel', this.wheel, this);
        const arrow = (label, direction) => createTextButton(scene, 0, 0, label, () => this.step(direction),
            {width: MIN_TOUCH, height: 70, fontSize: '40px', variant: 'ghost'}).setVisible(false);
        this.prev = arrow('‹', -1);
        this.next = arrow('›', 1);
        scene.events.once('shutdown', () => this.destroy());
    }

    destroy() {
        this.scene.input.off('pointermove', this.move, this);
        this.scene.input.off('pointerup', this.up, this);
        this.scene.input.off('wheel', this.wheel, this);
        this.clip.destroy();
    }

    /** Outlines `key` (the character you wear now). The tiles are made the first time. */
    refresh(key) {
        if (this.tiles.length === 0) this.build();
        this.selected = key;
        for (const tile of this.tiles) {
            const mine = tile.key === key;
            tile.mine = mine;
            tile.ring.clear()
                .lineStyle(mine ? 5 : 2, mine ? HEX.cyan : HEX.border, 1)
                .strokeRoundedRect(-PICK_SIZE / 2, -PICK_SIZE / 2, PICK_SIZE, PICK_SIZE, 10);
        }
    }

    build() {
        const scene = this.scene;
        for (const key of this.keys) {
            const img = scene.add.image(0, 0, key).setDisplaySize(PICK_SIZE, PICK_SIZE);
            const ring = scene.add.graphics();
            const tile = scene.add.container(0, 0, [img, ring]).setSize(PICK_SIZE, PICK_SIZE);
            tile.key = key;
            tile.ring = ring;
            this.strip.add(tile);
            this.tiles.push(tile);
        }
    }

    /** How many rows the picker takes in a column `width` wide with tiles `cell` px. */
    rows(width, cell) {
        const count = this.tiles.length || this.keys.length;
        const maxCols = Math.max(3, Math.floor(width / cell));
        if (count > maxCols * 2) return 1;
        return count <= maxCols ? 1 : 2;
    }

    /** Places the picker in a column `width` wide centred on `cx`, its first row's top at `top`. Returns its bottom. */
    layout(cx, top, width, cell) {
        const count = this.tiles.length;
        if (count === 0) return top;
        const maxCols = Math.max(3, Math.floor(width / cell));
        const grid = count <= maxCols * 2;
        this.mode = grid ? 'grid' : 'strip';
        const y = top + cell / 2;
        const scale = (cell - 8) / PICK_SIZE;
        this.cell = cell;

        if (grid) {
            // One row if they fit, else two balanced rows (7 is 4 + 3); a short last row is centred.
            const cols = count <= maxCols ? count : Math.ceil(count / 2);
            const rows = Math.ceil(count / cols);
            this.tiles.forEach((tile, i) => {
                const row = Math.floor(i / cols);
                const inRow = Math.min(cols, count - row * cols);
                tile.setPosition(cx + ((i % cols) - (inRow - 1) / 2) * cell, y + row * cell).setScale(scale);
            });
            this.view = null;
            this.maxScroll = 0;
            this.strip.clearMask();
            this.placeZone(cx - (cols * cell) / 2, top, cols * cell, rows * cell);
            this.setScroll(0);
            return top + rows * cell;
        }

        // The arrows are touch targets: never under MIN_TOUCH either way.
        const arrowW = MIN_TOUCH;
        const arrowH = Math.max(MIN_TOUCH, Math.min(70, cell));
        const view = {x: cx - width / 2 + arrowW, w: width - 2 * arrowW};
        // Show whole tiles: the view is a whole number of cells wide, centred between the arrows.
        const visible = Math.max(1, Math.floor(view.w / cell));
        view.x += (view.w - visible * cell) / 2;
        view.w = visible * cell;
        this.tiles.forEach((tile, i) => tile.setPosition(view.x + cell / 2 + i * cell, y).setScale(scale));

        this.view = view;
        this.maxScroll = Math.max(0, count * cell - view.w);
        this.clip.clear().fillStyle(0xffffff).fillRect(view.x, top, view.w, cell);
        this.strip.setMask(this.clip.createGeometryMask());
        this.placeZone(view.x, top, view.w, cell);
        this.prev.resize(arrowW, arrowH, 32).setPosition(view.x - arrowW / 2 - 4, y);
        this.next.resize(arrowW, arrowH, 32).setPosition(view.x + view.w + arrowW / 2 + 4, y);

        // The first time, bring your own character into view.
        let scroll = this.scroll;
        if (!this.centred && this.selected) {
            const mine = this.tiles.findIndex(t => t.key === this.selected);
            if (mine >= 0) {
                scroll = mine * cell - (view.w - cell) / 2;
                this.centred = true;
            }
        }
        this.setScroll(scroll);
        return top + cell;
    }

    placeZone(x, y, w, h) {
        this.zone.setPosition(x, y).setSize(w, h);
        this.zone.input.hitArea.setTo(0, 0, w, h);
    }

    /** The tile under a screen point, or null (also null for a point the strip's clip hides). */
    tileAt(x, y) {
        const {cell, view} = this;
        if (view && (x < view.x || x > view.x + view.w)) return null;
        return this.tiles.find(t => Math.abs(x - (this.strip.x + t.x)) <= cell / 2 && Math.abs(y - t.y) <= cell / 2) ?? null;
    }

    down(pointer) {
        this.drag = {startX: pointer.x, startScroll: this.scroll, moved: false};
    }

    move(pointer) {
        const drag = this.drag;
        if (!drag || !pointer.isDown) return;
        const dx = pointer.x - drag.startX;
        if (Math.abs(dx) > DRAG_SLOP) drag.moved = true;
        if (drag.moved && this.mode === 'strip') this.setScroll(drag.startScroll - dx);
    }

    up(pointer) {
        const drag = this.drag;
        this.drag = null;
        if (!drag || drag.moved) return;
        const tile = this.tileAt(pointer.x, pointer.y);
        if (tile && !tile.mine) this.onPick?.(tile.key);
    }

    wheel(pointer, objects, dx, dy) {
        if (this.mode !== 'strip') return;
        this.setScroll(this.scroll + (Math.abs(dx) > Math.abs(dy) ? dx : dy));
    }

    /** The arrows move the strip by a view's width less one tile, so one tile stays in sight. */
    step(direction) {
        const {view, cell} = this;
        if (!view) return;
        this.setScroll(this.scroll + direction * Math.max(cell, view.w - cell), true);
    }

    setScroll(value, animate = false) {
        const scroll = Phaser.Math.Clamp(value, 0, this.maxScroll);
        this.scroll = scroll;
        const x = this.view ? -scroll : 0;
        this.scene.tweens.killTweensOf(this.strip);
        const place = () => { this.strip.x = x; };
        if (animate) motion.animate(this.scene, {targets: this.strip, x, duration: 220, ease: 'Cubic.easeOut'}, {final: place});
        else place();
        const strip = this.mode === 'strip';
        this.prev.setVisible(strip).setEnabled(this.scroll > 0);
        this.next.setVisible(strip).setEnabled(this.scroll < this.maxScroll);
    }
}
