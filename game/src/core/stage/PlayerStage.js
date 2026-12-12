import * as Phaser from 'phaser';
import {Scene} from 'phaser';
import {enterFullWindow, safeInsets} from '../scaling.js';
import {createTextButton} from '../ui/Button.js';
import {drawPanel} from '../ui/Panel.js';
import {listen} from './listen.js';
import {beginVisit} from './visit.js';
import {getSession, leaveToMenu} from '../session.js';
import {attachCountdown, urgency} from '../countdown.js';
import {pulse} from '../ui/motion.js';
import {createAvatar} from '../characters.js';
import {COLORS, HEX, textStyle, textResolution} from '../theme.js';
import {measure, regions} from './playerMetrics.js';
import {ScrollArea} from './ScrollArea.js';
import {visibleArea, watchViewport} from '../viewport.js';
import {gameFor, NIGHT_ID} from '../../minigames/games.js';
import {hubErrorMessage} from '../gameHub.js';

/** What a phone says after an answer or a vote that may still be changed. */
export const CAN_CHANGE = 'You can change it until time is up.';

/**
 * Base for a screen on a player's phone, tablet or laptop during a game. It fills the window and draws the card every
 * screen sits on, with a header (the player's avatar and alias, the stage countdown and Quit), a content area and a
 * footer for the screen's buttons, which is pinned so the main action is always on screen.
 *
 * Subclasses create their objects in `build()` and place them in `layout(m)`. `m` comes from `measure()` in
 * playerMetrics.js ({cls, compact, columns, cx, cy, left, right, top, bottom, panelW, panelH, headerH, pad, type,
 * space, button, ...}). In `layout`, a screen usually calls:
 *  - `this.frame(m, {extra})`: the content and footer boxes (`extra` is footer room for the screen's own inputs),
 *  - `this.stack(items, content)`: stacks texts and cards in the content box, centred, scrolling if they overflow,
 *  - and the footer actions registered in `build()` with `this.setActions([...])` are placed for it.
 */
export class PlayerStage extends Scene {
    constructor(key, {escapeLeaves = true} = {}) {
        super(key);
        // False on screens with a text box, where typing ESC should not drop you out of the game.
        this.escapeLeaves = escapeLeaves;
    }

    create() {
        enterFullWindow(this.scale);

        this.session = getSession(this);
        if (this.session?.role !== 'player') {
            this.scene.start('MainMenu');
            return;
        }

        this.background = this.add.image(0, 0, 'background');
        this.panel = this.add.graphics();
        this.youRing = this.add.graphics();

        const you = this.session.you;
        this.youAvatar = you ? createAvatar(this, 0, 0, 72, you) : null;
        this.youText = this.add.text(0, 0, you?.alias ?? '', textStyle('name', {color: COLORS.text}))
            .setOrigin(0, 0.5).setResolution(textResolution());
        this.timerText = this.add.text(0, 0, '', textStyle('timer', {stroke: undefined, strokeThickness: 0}))
            .setOrigin(1, 0.5).setResolution(textResolution());
        // Above everything else: masked scroll content still takes input, and must never take a tap meant for Quit.
        this.quitBtn = createTextButton(this, 0, 0, 'Quit', () => leaveToMenu(this), {width: 84, height: 44, fontSize: '18px', variant: 'ghost'})
            .setDepth(10);

        if (this.escapeLeaves) this.input.keyboard.on('keydown-ESC', () => leaveToMenu(this));
        this.timerColor = this.timerText.style.color;
        attachCountdown(this, this.session, this.timerText, {onTick: ms => this.tickTimer(ms)});

        this.scroller = new ScrollArea(this);
        // Scene objects are reused, so forget the last visit's layout until this one is laid out.
        this.metrics = null;
        // This visit's token, so a hub call that ends after the screen moved on can tell (see isCurrent).
        this.visit = beginVisit(this);
        this.secretPill = null;
        this.actions = [];
        this.actionsRow = false;

        this.build();
        this.buildSecret();
        this.relayout();
        this.scale.on('resize', this.relayout, this);
        // iPhones keep the page size when the keyboard opens and only shrink what is visible.
        const unwatch = watchViewport(() => this.relayout());
        this.events.once('shutdown', () => {
            this.scale.off('resize', this.relayout, this);
            unwatch();
        });
    }

    /** Create this screen's objects. */
    build() {}

    /** Position this screen's objects. Called on every resize. */
    layout() {}

    /**
     * The buttons pinned to the bottom of the card, in order. With `row`, they sit side by side (Back / Next);
     * otherwise the first is full width and any others stack above it on a phone or beside it on a wide screen.
     * Hidden buttons take no room.
     */
    setActions(buttons, {row = false} = {}) {
        this.actions = buttons.filter(Boolean);
        this.actionsRow = row;
    }

    /** Each second, as on the TV: gold with 30 s left, pink with 10 s left, and a pulse each second in the last 10 s. */
    tickTimer(ms) {
        const level = urgency(ms);
        this.timerText.setColor(level === 'urgent' ? COLORS.pink : level === 'soon' ? COLORS.gold : this.timerColor);
        if (level === 'urgent' && ms > 0) pulse(this, this.timerText, {scale: 1.15, duration: 140});
    }

    /** Whether `visit` (this.visit when a call started) is still the screen on show. */
    isCurrent(visit) {
        return visit === this.visit && visit.live && this.sys.isActive();
    }

    relayout() {
        // A late viewport event can arrive after the scene has gone.
        if (this.sys.settings.status >= Phaser.Scenes.SHUTDOWN) return;
        const {width, height} = this.scale;
        // With an iPhone keyboard up, lay the card out in the band that is still visible.
        const view = visibleArea(height);
        const m = measure({width, height: view.keyboard > 0 ? view.height : height, top: view.keyboard > 0 ? view.top : 0, safe: safeInsets()});
        m.keyboard = view.keyboard;
        this.metrics = m;

        this.background.setPosition(width / 2, height / 2)
            .setScale(Math.max(width / this.background.width, height / this.background.height));

        drawPanel(this.panel, m.left, m.top, m.panelW, m.panelH, m.u, {headerH: m.headerH});
        this.layoutHeader(m);
        this.layout(m);
        this.layoutSecret(m);
    }

    // The header: portrait with a ring in the player's color, the alias, the countdown and Quit.
    layoutHeader(m) {
        const hy = m.top + m.headerH / 2;
        const avatarSize = Math.min(m.compact ? 38 : 48, m.headerH - 14);
        const ax = m.left + m.pad * 0.8 + avatarSize / 2;
        this.youAvatar?.setPosition(ax, hy).setScale(avatarSize / 72);
        this.youRing.clear();
        if (this.session.you) {
            this.youRing.lineStyle(3, Phaser.Display.Color.HexStringToColor(this.session.you.color).color, 1)
                .strokeCircle(ax, hy, avatarSize / 2 + 2);
        }
        const quitW = Math.max(64, Math.round(68 * m.u));
        const quitH = Math.min(44, m.headerH - 8);
        this.quitBtn.resize(quitW, quitH, m.type.small);
        const quitX = m.right - m.pad * 0.8 - quitW / 2;
        this.quitBtn.setPosition(quitX, hy);
        this.timerText.setFontSize(m.type.timer).setPosition(quitX - quitW / 2 - m.space.md, hy);
        const timerW = this.timerText.visible && this.timerText.text ? this.timerText.width + m.space.md : 0;
        const nameLeft = ax + avatarSize / 2 + m.space.md;
        this.fitText(this.youText, m.type.name, quitX - quitW / 2 - m.space.md - timerW - nameLeft, 13);
        this.youText.setPosition(nameLeft, hy);
    }

    /**
     * The content and footer boxes for this screen. `extra` is footer room (px) the screen needs for its own things
     * above the actions (a text box). The actions registered with `setActions` are placed in the footer here.
     */
    frame(m, {extra = 0} = {}) {
        const actions = this.actions.filter(b => b.visible);
        const gap = m.space.md;
        // Side by side on a wide or short screen (and for Back / Next pairs); stacked on a portrait phone, with the
        // first (main) action at the bottom, under the thumb.
        const sideBySide = this.actionsRow || m.cls !== 'phone';
        const rows = !actions.length ? [] : sideBySide ? [actions] : actions.map(b => [b]).reverse();
        const actionsH = rows.length ? rows.length * m.button.height + (rows.length - 1) * gap : 0;
        const pillH = this.secretPill?.visible ? m.type.small + m.space.sm : 0;
        const footerH = extra + actionsH + (extra && actionsH ? gap : 0);
        const {content, footer} = regions(m, footerH);
        content.h -= pillH;
        this.secretBottom = content.y + content.h + pillH / 2 + m.space.xs;

        let y = footer.y + footer.h - actionsH + m.button.height / 2;
        for (const row of rows) {
            // A lone action on a wide card does not need to stretch edge to edge.
            const cap = row.length === 1 && m.cls !== 'phone' ? 420 : Infinity;
            const w = Math.min(cap, (footer.w - (row.length - 1) * gap) / row.length);
            const start = footer.x + (footer.w - (row.length * w + (row.length - 1) * gap)) / 2;
            row.forEach((btn, i) => btn.resize(w, m.button.height, m.type.button).setPosition(start + w / 2 + i * (w + gap), y));
            y += m.button.height + gap;
        }
        footer.extraH = extra;
        // Where the pinned actions sit (nothing else may cover them; tools/UiAudit checks this).
        this.actionsBox = {x: footer.x, y: footer.y + footer.h - actionsH, w: footer.w, h: actionsH};
        return {content, footer};
    }

    /** Stacks items in the content box (centred, scrolling when they overflow). See ScrollArea.layout. */
    stack(items, box, opts = {}) {
        const m = this.metrics;
        this.scroller.add(items.map(item => item?.obj ?? item));
        return this.scroller.layout(items, box, {gap: m.space.lg, ...opts});
    }

    /** Sets a text's size and wrap width (long words break instead of running off the card). */
    fitBlock(text, fontSize, width) {
        text.setFontSize(fontSize);
        // Phaser redraws the text on every wrap call, even an unchanged one, and layout runs on every viewport step.
        if (text.style.wordWrapWidth !== width || !text.style.wordWrapUseAdvanced) text.setWordWrapWidth(width, true);
        return text;
    }

    /**
     * A secret role (the night's Saboteur): a card the first time this phone learns it (only this phone ever does), then a
     * small gold reminder at the bottom of every screen it belongs to. Nothing appears on anyone else's phone.
     */
    buildSecret() {
        this.secretPill = this.addText('', {fontStyle: 'bold'}).setColor(COLORS.gold).setDepth(30);
        this.secretCard = null;
        this.listen(this.session, 'secret', () => {
            this.showSecret();
            this.relayout();
        });
        this.showSecret();
    }

    showSecret() {
        const secret = this.session.secret;
        const state = this.session.state;
        // A game's secret shows only in that game; the night's (the Saboteur) in every game. Its owner decides where the
        // card is put away (its showsSecret hook).
        const night = secret?.gameId === NIGHT_ID;
        const here = secret && state && (night || state.gameId === secret.gameId) && (gameFor(secret.gameId)?.showsSecret?.(state) ?? true);
        this.secretPill.setText(here ? `★ ${secret.title}` : '').setVisible(!!here && this.session.secretSeen);
        if (!here || this.session.secretSeen || this.secretCard) return;

        const shade = this.add.rectangle(0, 0, 10, 10, HEX.bgDeep, 0.85).setOrigin(0).setInteractive().setDepth(40);
        const plate = this.add.graphics().setDepth(41);
        const title = this.addText(secret.title, {fontStyle: 'bold', align: 'center'}).setColor(COLORS.gold).setDepth(42);
        const text = this.addText(secret.text, {align: 'center'}).setDepth(42);
        const ok = createTextButton(this, 0, 0, 'Got it', () => {
            this.session.secretSeen = true;
            [shade, plate, title, text, ok].forEach(item => item.destroy());
            this.secretCard = null;
            this.showSecret();
            this.relayout();
        }, {width: 240, height: 64, fontSize: '28px', variant: 'primary'}).setDepth(42);
        this.secretCard = {shade, plate, title, text, ok};
    }

    layoutSecret(m) {
        if (this.secretPill?.visible) {
            this.secretPill.setFontSize(m.type.small).setPosition(m.cx, this.secretBottom ?? m.bottom - m.pad);
        }
        const card = this.secretCard;
        if (!card) return;
        const w = Math.min(m.panelW - 2 * m.space.md, 520);
        const inner = w - 2 * m.pad;
        card.shade.setSize(m.width, m.height);
        this.fitBlock(card.title, m.type.title, inner);
        this.fitBlock(card.text, m.type.body, inner);
        card.ok.resize(Math.min(inner, 300), m.button.height, m.type.button);
        // Never taller than the screen: the text shrinks a step on a short screen.
        const maxH = m.panelH - 2 * m.space.md;
        let h = card.title.height + card.text.height + m.button.height + 2 * m.pad + 2 * m.space.lg;
        if (h > maxH) {
            this.fitBlock(card.text, m.type.small, inner);
            h = Math.min(maxH, card.title.height + card.text.height + m.button.height + 2 * m.pad + 2 * m.space.lg);
        }
        const top = m.cy - h / 2;
        card.plate.clear().fillStyle(HEX.surface, 1).fillRoundedRect(m.cx - w / 2, top, w, h, 22)
            .lineStyle(4, HEX.gold, 1).strokeRoundedRect(m.cx - w / 2, top, w, h, 22);
        card.title.setPosition(m.cx, top + m.pad + card.title.height / 2);
        card.text.setPosition(m.cx, card.title.y + card.title.height / 2 + m.space.lg + card.text.height / 2);
        card.ok.setPosition(m.cx, top + h - m.pad - m.button.height / 2);
    }

    /** Shrinks a single-line text to fit `maxWidth`, down to `min` px, then cuts it with an ellipsis. */
    fitText(text, fontSize, maxWidth, min = 13) {
        const full = text.getData('full') ?? text.text;
        text.setData('full', full).setText(full);
        // Every size tried redraws the text, so guess from one measurement (width grows with the font size) and only
        // step down from there, rather than trying each size from the top.
        text.setFontSize(fontSize);
        if (text.width <= maxWidth) return;
        let size = Math.max(min, Math.min(fontSize - 1, Math.floor(fontSize * maxWidth / text.width)));
        text.setFontSize(size);
        while (text.width > maxWidth && size > min) text.setFontSize(--size);
        if (text.width <= maxWidth) return;
        // Still too wide at the smallest size: the longest start of the text that fits with an ellipsis (binary search).
        const cutAt = n => text.setText(`${full.slice(0, n).trimEnd()}…`);
        let lo = 1, hi = full.length - 1, best = 1;
        while (lo <= hi) {
            const mid = (lo + hi) >> 1;
            cutAt(mid);
            if (text.width <= maxWidth) { best = mid; lo = mid + 1; } else hi = mid - 1;
        }
        cutAt(best);
    }

    /** Subscribe to an emitter for as long as this scene is running. */
    listen(emitter, event, handler) {
        listen(this, emitter, event, handler);
    }

    /** A text object that stays sharp on high-DPI phones, and whose long words wrap instead of spilling out. */
    addText(text = '', style = {}) {
        return this.add.text(0, 0, text, textStyle('body', {color: COLORS.text, wordWrap: {width: 300, useAdvancedWrap: true}, ...style}))
            .setOrigin(0.5).setResolution(textResolution());
    }

    /**
     * Puts a message on the screen's status line (`this.statusText`, which the screen makes and places itself). Its
     * height can change, so the screen lays out again.
     */
    setStatus(text, color = COLORS.text) {
        this.statusText.setText(text).setColor(color);
        if (this.metrics) this.relayout();
    }

    /**
     * Sends something to the server and reports on the status line: `sending` while it goes, `sent` (in green) once
     * the server took it, and the server's own words (in red) if it refused. `call` returns the hub call's promise. A
     * reply that comes after the screen has moved on touches nothing. Resolves true only when the server took it and
     * this screen is still showing.
     */
    async send(call, {sending = '', sent = ''} = {}) {
        const visit = this.visit;
        if (sending) this.setStatus(sending);
        try {
            await call();
        } catch (err) {
            if (this.isCurrent(visit)) this.setStatus(hubErrorMessage(err), COLORS.danger);
            return false;
        }
        if (!this.isCurrent(visit)) return false;
        if (sent) this.setStatus(sent, COLORS.green);
        return true;
    }
}
