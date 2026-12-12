import * as Phaser from 'phaser';
import {createAvatar} from '../characters.js';
import {COLORS, HEX, readableOn, textResolution} from '../theme.js';

// A tap that moves less than this is a tap; more is a drag that scrolls.
const DRAG_SLOP = 8;

// The most messages the feed keeps (the server keeps up to 300). Each is a few objects, and every scroll step walks them,
// so a long chat on a phone stays light; older lines drop off the top.
const MAX_MESSAGES = 120;

/**
 * A chat log in a rectangle, newest at the bottom. It follows new messages while you are at the bottom; drag or
 * scroll up to read older ones, and a "New messages" pill brings you back down. Long words break instead of running
 * out of the box. Size and position can change (see `resize`).
 *
 * A message is {alias, color, characterId, text, mentions: [playerId]} as sent by the server.
 */
export class ChatFeed {
    /** `highlightPlayerId`: messages that @mention this player are shown in gold, so they stand out. */
    constructor(scene, {x = 0, y = 0, width = 400, height = 400, fontSize = 22, avatarSize = 44, highlightPlayerId = null} = {}) {
        this.scene = scene;
        this.messages = [];
        this.typingAliases = [];
        this.rows = [];
        this.highlightPlayerId = highlightPlayerId;
        this.box = {x, y, width, height, fontSize, avatarSize};
        // Distance scrolled up from the newest message (0 = following the chat).
        this.fromBottom = 0;
        this.unseen = 0;

        this.container = scene.add.container(0, 0);
        this.clip = scene.make.graphics({}, false);
        this.container.setMask(this.clip.createGeometryMask());
        this.typing = scene.add.text(0, 0, '', {fontSize: `${fontSize * 0.85}px`, fontStyle: 'italic', color: COLORS.textMuted})
            .setResolution(textResolution());
        this.bar = scene.add.graphics();
        this.pill = scene.add.container(0, 0).setVisible(false).setDepth(6);
        this.pillBg = scene.add.graphics();
        this.pillText = scene.add.text(0, 0, '', {fontSize: '15px', fontStyle: '800', color: COLORS.bgDeep}).setOrigin(0.5)
            .setResolution(textResolution());
        this.pillZone = scene.add.zone(0, 0, 10, 10).setInteractive({useHandCursor: true})
            .on('pointerup', () => this.scrollToBottom());
        this.pill.add([this.pillBg, this.pillText, this.pillZone]);

        this.drag = null;
        scene.input.on('pointerdown', this.onDown, this);
        scene.input.on('pointermove', this.onMove, this);
        scene.input.on('pointerup', this.onUp, this);
        scene.input.on('wheel', this.onWheel, this);
    }

    resize(box) {
        const before = this.box;
        this.box = {...this.box, ...box};
        // A new width or font size means every row must be wrapped again.
        if (before.width !== this.box.width || before.fontSize !== this.box.fontSize || before.avatarSize !== this.box.avatarSize) {
            this.clearRows();
        }
        this.render();
    }

    setMessages(messages) {
        this.messages = messages.slice(-MAX_MESSAGES);
        this.clearRows();
        this.render();
    }

    /** Aliases of who is typing right now; shown as a line under the chat. */
    setTyping(aliases) {
        this.typingAliases = aliases;
        this.render();
    }

    add(message) {
        this.messages.push(message);
        if (this.messages.length > MAX_MESSAGES) {
            this.messages.shift();
            // The oldest row goes with its message (it may not have been made yet if nothing has rendered since).
            if (this.rows.length > 0) this.rows.shift().items.forEach(item => item.destroy());
        }
        if (this.fromBottom > 0) this.unseen++;
        this.render();
    }

    scrollToBottom() {
        this.fromBottom = 0;
        this.unseen = 0;
        this.render();
    }

    clearRows() {
        this.rows.forEach(row => row.items.forEach(item => item.destroy()));
        this.rows = [];
    }

    /** The objects for one message, made once and reused while the width and font stay the same. */
    makeRow(message) {
        const {fontSize, avatarSize, width} = this.box;
        const gap = fontSize * 0.5;
        const textWidth = Math.max(40, width - avatarSize - gap - 8);
        const alias = this.scene.add.text(0, 0, message.alias, {fontSize: `${fontSize}px`, fontStyle: '800', color: readableOn(message.color, COLORS.surface)})
            .setResolution(textResolution());
        if (alias.width > textWidth) alias.setWordWrapWidth(textWidth, true);
        const toMe = this.highlightPlayerId != null && message.mentions?.includes(this.highlightPlayerId);
        const body = this.scene.add.text(0, 0, message.text, {
            fontSize: `${fontSize}px`, color: toMe ? '#ffd54a' : '#ffffff', fontStyle: toMe ? '800' : '600',
            wordWrap: {width: textWidth, useAdvancedWrap: true},
        }).setResolution(textResolution());
        const avatar = createAvatar(this.scene, 0, 0, avatarSize, message);
        const height = Math.max(avatarSize, alias.height + body.height) + gap;
        const items = [avatar, alias, body];
        this.container.add(items);
        return {message, alias, body, avatar, items, height};
    }

    render() {
        const {x, y, width, height, fontSize, avatarSize} = this.box;
        const gap = fontSize * 0.5;

        // The typing line sits under the log and takes its room from the bottom.
        let logH = height;
        if (this.typingAliases.length > 0) {
            const names = this.typingAliases.length > 2 ? 'Several people' : this.typingAliases.join(' and ');
            const verb = this.typingAliases.length > 1 ? 'are' : 'is';
            // Phaser redraws a text on every size or wrap call, and render runs on every message: set only changes.
            const typingSize = `${Math.round(fontSize * 0.85)}px`;
            if (this.typing.style.fontSize !== typingSize) this.typing.setFontSize(typingSize);
            if (this.typing.style.wordWrapWidth !== width) this.typing.setWordWrapWidth(width, true);
            this.typing.setText(`${names} ${verb} typing...`).setVisible(true);
            logH -= this.typing.height + gap * 0.5;
            this.typing.setPosition(x, y + logH + gap * 0.25);
        } else {
            this.typing.setVisible(false);
        }

        // Make the rows for new messages (rows for older ones are kept).
        while (this.rows.length < this.messages.length) this.rows.push(this.makeRow(this.messages[this.rows.length]));

        const total = this.rows.reduce((sum, row) => sum + row.height, 0);
        this.maxScroll = Math.max(0, total - logH);
        this.fromBottom = Phaser.Math.Clamp(this.fromBottom, 0, this.maxScroll);
        if (this.fromBottom === 0) this.unseen = 0;

        // Bottom-up from the newest message, offset by how far the reader scrolled up.
        let bottom = y + logH + this.fromBottom;
        const textX = x + avatarSize + gap;
        for (let i = this.rows.length - 1; i >= 0; i--) {
            const row = this.rows[i];
            const top = bottom - row.height;
            const visible = bottom > y && top < y + logH;
            row.items.forEach(item => item.setVisible(visible));
            if (visible) {
                row.avatar.setPosition(x + avatarSize / 2, top + avatarSize / 2);
                row.alias.setPosition(textX, top);
                row.body.setPosition(textX, top + row.alias.height);
            }
            bottom = top;
        }

        this.clip.clear().fillStyle(0xffffff).fillRect(x - 4, y, width + 8, logH);
        this.logBox = {x, y, w: width, h: logH};
        this.drawBar();
        this.drawPill();
    }

    drawBar() {
        this.bar.clear();
        if (this.maxScroll <= 0) return;
        const {x, y, w, h} = this.logBox;
        const length = Math.max(24, h * (h / (h + this.maxScroll)));
        const top = y + (h - length) * (1 - this.fromBottom / this.maxScroll);
        this.bar.fillStyle(HEX.cyan, 0.5).fillRoundedRect(x + w + 2, top, 4, length, 2);
    }

    drawPill() {
        const show = this.fromBottom > 0 && this.unseen > 0;
        this.pill.setVisible(show);
        if (!show) return;
        const {x, y, w, h} = this.logBox;
        this.pillText.setText(this.unseen === 1 ? '1 new message ↓' : `${this.unseen} new messages ↓`);
        const pw = this.pillText.width + 28;
        const ph = Math.max(36, this.pillText.height + 14);
        this.pillBg.clear().fillStyle(HEX.cyan, 1).fillRoundedRect(-pw / 2, -ph / 2, pw, ph, ph / 2);
        this.pillZone.setSize(pw, ph);
        this.pillZone.input.hitArea.setTo(0, 0, pw, ph);
        this.pill.setPosition(x + w / 2, y + h - ph / 2 - 6);
    }

    contains(pointer) {
        const b = this.logBox;
        return b && pointer.x >= b.x && pointer.x <= b.x + b.w && pointer.y >= b.y && pointer.y <= b.y + b.h;
    }

    onDown(pointer) {
        if (this.maxScroll <= 0 || !this.contains(pointer)) return;
        this.drag = {startY: pointer.y, start: this.fromBottom, moved: false};
    }

    onMove(pointer) {
        const drag = this.drag;
        if (!drag || !pointer.isDown) return;
        const dy = pointer.y - drag.startY;
        if (Math.abs(dy) > DRAG_SLOP) drag.moved = true;
        if (!drag.moved) return;
        this.fromBottom = Phaser.Math.Clamp(drag.start + dy, 0, this.maxScroll);
        this.render();
    }

    onUp() {
        this.drag = null;
    }

    onWheel(pointer, objects, dx, dy) {
        if (this.maxScroll <= 0 || !this.contains(pointer)) return;
        this.fromBottom = Phaser.Math.Clamp(this.fromBottom - dy, 0, this.maxScroll);
        this.render();
    }

    destroy() {
        const input = this.scene.input;
        input?.off('pointerdown', this.onDown, this);
        input?.off('pointermove', this.onMove, this);
        input?.off('pointerup', this.onUp, this);
        input?.off('wheel', this.onWheel, this);
        this.clearRows();
        [this.container, this.clip, this.typing, this.bar, this.pill].forEach(item => item.destroy());
    }
}
