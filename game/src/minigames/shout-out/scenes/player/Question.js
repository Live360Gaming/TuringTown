import {PlayerStage} from '../../../../core/stage/PlayerStage.js';
import {hubErrorMessage} from '../../../../core/gameHub.js';
import {createChoiceCard, layoutCardGrid} from '../../../../core/ui/ChoiceCard.js';
import {COLORS, textStyle, textResolution} from '../../../../core/theme.js';
import {answer, buzz} from '../../api.js';
import {BUZZER, buzzerHint, buzzerState} from '../../buzzer.js';
import {buzz as vibrate} from '../../../../core/haptics.js';
import {animate, pulse} from '../../../../core/ui/motion.js';

const BUZZ_READY = 0xff2d6f;
const BUZZ_WAIT = 0x55597d;
const BUZZ_FROZEN = 0x2f7fb8;

// The buzzer. Grey while the room reads the question, red once it is open. A press while it is grey freezes it (blue)
// until a moment after it opens. You cannot buzz again on a question you already got wrong.
export class ShoutOutPlayerQuestion extends PlayerStage {
    constructor() {
        super('ShoutOutPlayerQuestion');
    }

    build() {
        const data = this.session.state.data ?? {};
        // The scene object is reused for every question, so nothing carries over from the last one.
        this.sent = false;
        this.locked = false;
        this.early = false;
        this.out = (data.out ?? []).includes(this.session.you?.id);
        this.questionText = this.addText(data.text ?? '', {fontStyle: '800', align: 'center'}).setColor(COLORS.gold);
        this.statusText = this.addText('', {align: 'center'});

        // A ring that keeps swelling out of the buzzer while it is open: "now!". It sits in a box the layout moves and
        // sizes, so the ring's own scale is free for the swell. None under reduced motion.
        const ring = this.add.circle(0, 0, 150).setStrokeStyle(10, BUZZ_READY);
        this.ringBox = this.add.container(0, 0, [ring]).setVisible(false);
        this.ringSwell = animate(this, {targets: ring, scale: 1.3, alpha: 0, duration: 900, repeat: -1, ease: 'Sine.easeOut'}, {loop: true}).tween;
        this.button = this.add.circle(0, 0, 150, BUZZ_WAIT).setStrokeStyle(8, 0xffffff).setInteractive({useHandCursor: true});
        this.buttonLabel = this.add.text(0, 0, 'BUZZ', textStyle('button', {fontSize: '64px', color: COLORS.text})).setOrigin(0.5).setResolution(textResolution());
        this.button.on('pointerdown', () => this.buzz());
        this.input.keyboard.on('keydown-SPACE', () => this.buzz());

        if (this.out) {
            this.button.disableInteractive().setAlpha(0.35);
            this.buttonLabel.setAlpha(0.35);
            this.statusText.setText('You had your go on this one.');
        }

        this.time.addEvent({delay: 100, loop: true, callback: () => this.tick()});
        this.tick();
    }

    tick() {
        const live = !this.out && !this.sent;
        const data = this.session.state.data ?? {};
        const state = buzzerState(data, this.session.serverNow(), this.early);
        const open = state === BUZZER.OPEN;
        this.ringBox.setVisible(live && open && !!this.ringSwell);
        if (!live) return;
        this.button.setFillStyle(open ? BUZZ_READY : state === BUZZER.FROZEN ? BUZZ_FROZEN : BUZZ_WAIT);
        if (!this.locked) this.statusText.setText(buzzerHint(state, data));
    }

    buzz() {
        if (this.out || this.sent) return;
        const state = buzzerState(this.session.state.data, this.session.serverNow(), this.early);
        // Frozen: more presses do nothing, here or on the server.
        if (state === BUZZER.FROZEN) return;
        if (state === BUZZER.WAIT) {
            // The one early press goes to the server, which keeps the freeze; its refusal says nothing new.
            this.early = true;
            vibrate([30, 40, 30]);
            this.tick();
            buzz(this.session).catch(() => {});
            return;
        }
        this.sent = true;
        vibrate(60);
        // Pressed in: a quick squash of the buzzer and its word (the buzz itself goes at once).
        pulse(this, this.button, {scale: 0.9, duration: 90});
        pulse(this, this.buttonLabel, {scale: 0.9, duration: 90});
        this.ringBox.setVisible(false);
        const visit = this.visit;
        buzz(this.session)
            .then(() => { if (this.isCurrent(visit)) this.statusText.setText('You buzzed first!'); })
            .catch(err => {
                if (!this.isCurrent(visit)) return;
                this.sent = false;
                this.locked = true;
                this.statusText.setText(hubErrorMessage(err));
                this.time.delayedCall(1000, () => { this.locked = false; });
            });
    }

    layout(m) {
        const {content} = this.frame(m);
        const gap = m.space.lg;
        // A short, wide screen: the question on the left, the buzzer on the right.
        const twoCol = m.columns === 2;
        const qW = twoCol ? Math.round(content.w * 0.55) : content.w;
        this.fitBlock(this.questionText, m.type.heading + 2, qW);
        if (this.questionText.height > content.h * (twoCol ? 0.9 : 0.42)) this.fitBlock(this.questionText, m.type.body, qW);
        const area = twoCol
            ? {x: content.x + qW + gap, y: content.y, w: content.w - qW - gap, h: content.h}
            : {x: content.x, y: content.y + this.questionText.height + gap, w: content.w, h: content.h - this.questionText.height - gap};
        this.fitBlock(this.statusText, m.type.body, area.w);

        if (twoCol) this.questionText.setPosition(content.x + qW / 2, content.y + content.h / 2);
        else this.questionText.setPosition(content.cx, content.y + this.questionText.height / 2);

        // The buzzer takes the room that is left, above the status line.
        const statusH = this.statusText.height + m.space.md;
        const radius = Math.max(48, Math.min(area.w * 0.42, (area.h - statusH) / 2 - m.space.sm, 170));
        const y = area.y + (area.h - statusH) / 2;
        // Scaled rather than resized, so the tap area grows with it.
        this.button.ttMotionHandle?.snap();
        this.button.setPosition(area.x + area.w / 2, y).setScale(radius / 150);
        this.ringBox.setPosition(area.x + area.w / 2, y).setScale(radius / 150);
        this.buttonLabel.setPosition(area.x + area.w / 2, y).setFontSize(Math.max(24, Math.round(radius * 0.4)));
        this.statusText.setPosition(area.x + area.w / 2, y + radius + m.space.md + this.statusText.height / 2);
    }
}

// Someone buzzed. The buzzer gets the four answers; everyone else waits.
export class ShoutOutPlayerBuzzed extends PlayerStage {
    constructor() {
        super('ShoutOutPlayerBuzzed');
    }

    build() {
        const data = this.session.state.data ?? {};
        this.answered = false;
        this.mine = data.buzzerId === this.session.you?.id;
        this.questionText = this.addText(data.text ?? '', {fontStyle: '800', align: 'center'}).setColor(COLORS.gold);
        this.statusText = this.addText(this.mine ? 'Your answer?' : `${data.buzzerAlias ?? 'Someone'} buzzed in!`, {align: 'center'});
        this.cards = this.mine ? (data.options ?? []).map(option => this.createCard(option)) : [];
        if (this.mine) vibrate([40, 40, 40]);
    }

    createCard(option) {
        const card = createChoiceCard(this, `${option.id.toUpperCase()}   ${option.text}`, () => this.answer(option.id, card));
        return card;
    }

    answer(id, card) {
        if (this.answered) return;
        this.answered = true;
        card.setPicked(true);
        const visit = this.visit;
        this.send(() => answer(this.session, id), {sent: 'Locked in! Look at the TV.'}).then(taken => {
            if (taken || !this.isCurrent(visit)) return;
            this.answered = false;
            card.setPicked(false);
        });
    }

    layout(m) {
        const {content} = this.frame(m);
        this.fitBlock(this.questionText, m.type.heading, content.w);
        this.fitBlock(this.statusText, this.cards.length ? m.type.body : m.type.title, content.w);
        if (this.cards.length === 0) {
            this.stack([this.questionText, this.statusText], content);
            return;
        }
        // The four answers: one column on a phone, two across on a wider or shorter screen.
        const cols = content.w >= 520 ? 2 : 1;
        layoutCardGrid(this, this.cards, content, cols, m, {before: [this.questionText, this.statusText]});
    }
}
