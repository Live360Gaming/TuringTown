import * as Phaser from 'phaser';
import {HEX} from '../theme.js';
import {stackPositions} from './playerMetrics.js';

// A tap that moves less than this is a tap; more is a drag that scrolls.
const DRAG_SLOP = 8;

/**
 * A clipped box that stacks a screen's objects top to bottom. When everything fits, the stack is centred in the box
 * (so a short screen does not leave its text floating at the top of an empty card); when it does not, the box
 * scrolls by drag or mouse wheel and shows a thin scroll bar. Phaser objects only: HTML inputs stay outside it.
 *
 * Masks clip drawing but not input, so taps on objects inside go through `tap()`, which ignores a tap that ended a
 * drag or landed outside the visible box.
 */
export class ScrollArea {
    constructor(scene) {
        this.scene = scene;
        this.container = scene.add.container(0, 0);
        this.clip = scene.make.graphics({}, false);
        this.container.setMask(this.clip.createGeometryMask());
        this.bar = scene.add.graphics().setDepth(5);
        this.box = {x: 0, y: 0, w: 1, h: 1};
        this.scroll = 0;
        this.maxScroll = 0;
        this.drag = null;
        this.dragged = false;

        scene.input.on('pointerdown', this.onDown, this);
        scene.input.on('pointermove', this.onMove, this);
        scene.input.on('pointerup', this.onUp, this);
        scene.input.on('wheel', this.onWheel, this);
        scene.events.once('shutdown', () => this.destroy());
    }

    /** Puts objects inside the clipped box (they move with the scroll). */
    add(...objects) {
        this.container.add(objects.flat().filter(Boolean));
        return this;
    }

    /**
     * Lays `items` out down the middle of `box`. An item is a game object, or {obj, height?, x?, gapBefore?} where
     * `x` is a left edge (for origin-0 objects) and `height` overrides the measured one. Hidden items take no room.
     * Returns the stack's total height.
     */
    layout(items, box, {gap = 12, align = 'center'} = {}) {
        this.box = box;
        const list = items.filter(Boolean).map(item => (item.obj ? item : {obj: item}))
            .filter(item => item.obj.visible !== false && !(item.obj.text === '' && item.height == null));
        const heights = list.map(item => item.height ?? measureHeight(item.obj));
        const {centres, total, maxScroll} = stackPositions(heights, gap, box, {align});
        list.forEach((item, i) => {
            const obj = item.obj;
            const originY = obj.originY ?? 0.5;
            const isContainer = obj.type === 'Container';
            const y = isContainer ? centres[i] : centres[i] - heights[i] / 2 + heights[i] * originY;
            obj.setPosition(item.x ?? box.x + box.w / 2, y);
        });
        this.maxScroll = maxScroll;
        this.clip.clear().fillStyle(0xffffff).fillRect(box.x - 6, box.y, box.w + 12, box.h);
        this.setScroll(this.scroll);
        return total;
    }

    setScroll(value) {
        this.scroll = Phaser.Math.Clamp(value, 0, this.maxScroll);
        this.container.y = -this.scroll;
        this.drawBar();
    }

    drawBar() {
        this.bar.clear();
        if (this.maxScroll <= 0) return;
        const {x, y, w, h} = this.box;
        const length = Math.max(28, h * (h / (h + this.maxScroll)));
        const top = y + (h - length) * (this.scroll / this.maxScroll);
        this.bar.fillStyle(HEX.cyan, 0.55).fillRoundedRect(x + w + 2, top, 4, length, 2);
    }

    contains(pointer) {
        const {x, y, w, h} = this.box;
        return pointer.x >= x - 6 && pointer.x <= x + w + 12 && pointer.y >= y && pointer.y <= y + h;
    }

    /** Calls `handler` when `obj` is tapped inside the visible box, not when a scroll drag ends on it. */
    tap(obj, handler) {
        obj.on('pointerup', pointer => {
            if (!this.dragged && this.contains(pointer)) handler(pointer);
        });
        return obj;
    }

    onDown(pointer) {
        this.dragged = false;
        if (this.maxScroll <= 0 || !this.contains(pointer)) return;
        this.fling?.stop();
        this.drag = {startY: pointer.y, startScroll: this.scroll, lastY: pointer.y, lastT: pointer.time ?? 0, v: 0};
    }

    onMove(pointer) {
        const drag = this.drag;
        if (!drag || !pointer.isDown) return;
        const dy = pointer.y - drag.startY;
        if (Math.abs(dy) > DRAG_SLOP) this.dragged = true;
        if (!this.dragged) return;
        const now = pointer.time ?? 0;
        const dt = Math.max(1, now - drag.lastT);
        drag.v = (pointer.y - drag.lastY) / dt;
        drag.lastY = pointer.y;
        drag.lastT = now;
        this.setScroll(drag.startScroll - dy);
    }

    onUp() {
        const drag = this.drag;
        this.drag = null;
        if (!drag || !this.dragged) return;
        // A flick keeps going for a moment.
        const fling = -drag.v * 220;
        if (Math.abs(fling) > 4) {
            this.fling = this.scene.tweens.addCounter({
                from: this.scroll, to: this.scroll + fling, duration: 380, ease: 'Cubic.easeOut',
                onUpdate: tween => this.setScroll(tween.getValue()),
            });
        }
        // Let the tap handlers of this same pointerup see `dragged`, then reset it.
        this.scene.time.delayedCall(0, () => { this.dragged = false; });
    }

    onWheel(pointer, objects, dx, dy) {
        if (this.maxScroll <= 0 || !this.contains(pointer)) return;
        this.setScroll(this.scroll + dy);
    }

    destroy() {
        const input = this.scene.input;
        input?.off('pointerdown', this.onDown, this);
        input?.off('pointermove', this.onMove, this);
        input?.off('pointerup', this.onUp, this);
        input?.off('wheel', this.onWheel, this);
        this.clip.destroy();
    }
}

/** The on-screen height of a text, image, shape or container. */
export function measureHeight(obj) {
    if (obj.layoutHeight != null) return obj.layoutHeight;
    if (obj.type === 'Container') return obj.getBounds().height;
    return obj.displayHeight ?? obj.height ?? 0;
}
