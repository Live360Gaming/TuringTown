import {HOST_CENTER_X, HOST_HEIGHT} from '../../../../constants.js';
import {HostStage} from '../../../../core/stage/HostStage.js';
import {createAvatar} from '../../../../core/characters.js';
import {addNameplate} from '../../../../core/ui/Nameplate.js';
import {COLORS, textStyle} from '../../../../core/theme.js';
import {drawOptions, drawQuestion, showQuestionHeader} from './board.js';
import {fadeIn, popIn} from '../../../../core/ui/motion.js';
import {playSpeech} from '../../../../core/narration/index.js';

// A question on the TV: the question, then the four answers. "Get ready..." until buzzing opens, then "BUZZ IN!".
export class ShoutOutHostQuestion extends HostStage {
    constructor() {
        super('ShoutOutHostQuestion');
    }

    build() {
        const data = this.session.state.data ?? {};
        showQuestionHeader(this, data);
        const bottom = drawQuestion(this, data.text ?? '');
        drawOptions(this, data.options ?? [], bottom + 24);
        // The question read aloud, when the server made a clip; buzzing opens as the reading ends. Leaving the screen stops it.
        this.events.once('shutdown', playSpeech(this.game, data.speech));

        const out = new Set(data.out ?? []);
        this.status = this.platedText(HOST_CENTER_X, HOST_HEIGHT - 76, '', textStyle('title', {fontSize: '40px'}), {padX: 28});
        this.outText = this.platedText(HOST_CENTER_X, HOST_HEIGHT - 26, '', textStyle('name', {
            fontSize: '20px', color: COLORS.textMuted, align: 'center', wordWrap: {width: 1080, useAdvancedWrap: true},
        }), {padY: 5});
        if (out.size) {
            const names = this.session.roster.filter(p => out.has(p.id)).map(p => p.alias);
            this.outText.setText(`Wrong costs points. Already tried: ${names.join(', ')}`);
        } else if (data.index === 0) {
            this.outText.setText('Press too early and you freeze!');
        }

        this.time.addEvent({delay: 100, loop: true, callback: () => this.tick()});
        this.tick();
    }

    tick() {
        const opensAt = this.session.state.data?.buzzOpensAtUtcMs ?? 0;
        const open = this.session.serverNow() >= opensAt;
        // The first question teaches the buzzer, in writing: the question itself is being read aloud.
        const {index, out = []} = this.session.state.data ?? {};
        const label = open ? 'BUZZ IN!' : index === 0 && !out.length ? 'Wait for red, then buzz'
            : this.session.state.data?.speech ? 'Listen...' : 'Get ready...';
        // Ticks ten times a second; only a change of words redraws the text and its plate.
        if (this.status.text === label) return;
        const opening = open && this.status.text !== '';
        this.status.setColor(open ? COLORS.green : COLORS.gold).setText(label);
        // The moment buzzing opens is the moment to look up, so it flashes in.
        if (opening) fadeIn(this, this.status, {duration: 180});
    }
}

// Someone buzzed: their avatar and name, while they pick an answer on their phone.
export class ShoutOutHostBuzzed extends HostStage {
    constructor() {
        super('ShoutOutHostBuzzed');
    }

    build() {
        const data = this.session.state.data ?? {};
        showQuestionHeader(this, data);
        const bottom = drawQuestion(this, data.text ?? '');
        drawOptions(this, data.options ?? [], bottom + 20);

        const player = this.session.roster.find(p => p.id === data.buzzerId);
        const y = HOST_HEIGHT - 70;
        // Whoever buzzed pops up, the same for everyone.
        if (player) {
            popIn(this, createAvatar(this, HOST_CENTER_X - 230, y, 100, player), {duration: 280});
            addNameplate(this, HOST_CENTER_X - 230, y + 56, player, {maxWidth: 200, fontSize: 18});
        }
        const buzzed = this.platedText(HOST_CENTER_X + 60, y, `${data.buzzerAlias ?? 'Someone'} buzzed in!`,
            textStyle('title', {fontSize: '36px', color: COLORS.pink}), {padX: 24, padY: 10});
        // A long name shrinks to fit beside the avatar.
        if (buzzed.width > 640) buzzed.setFontSize(Math.max(22, Math.floor(36 * 640 / buzzed.width)));
        this.playSound('message_sfx2');
    }
}
