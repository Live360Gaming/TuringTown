import {createTextButton} from '../../../../core/ui/Button.js';
import {hubErrorMessage} from '../../../../core/gameHub.js';
import {PlayerStage} from '../../../../core/stage/PlayerStage.js';
import {COLORS} from '../../../../core/theme.js';
import {submitHotTopic} from '../../api.js';
import {buzz as vibrate} from '../../../../core/haptics.js';

// One short answer to the hot topic. It stays hidden unless it is the one shown on the hot seat.
export class TuringTownPlayerHotTopic extends PlayerStage {
    constructor() {
        super('TuringTownPlayerHotTopic', {escapeLeaves: false});
    }

    build() {
        this.sending = false;
        this.title = this.addText('One more question', {fontStyle: '800'});
        this.promptText = this.addText(this.session.state.data?.topic ?? '', {align: 'center', fontStyle: '800'}).setColor(COLORS.gold);
        this.statusText = this.addText('Nobody sees this yet. It may come back.', {align: 'center'}).setColor(COLORS.textMuted);

        // A real HTML input so phones bring up their keyboard.
        const input = document.createElement('input');
        input.placeholder = 'Your answer';
        input.className = 'tt-input';
        input.maxLength = 200;
        input.autocomplete = 'off';
        input.addEventListener('keydown', e => {
            if (e.key === 'Enter') this.send();
        });
        this.inputEl = input;
        this.answerInput = this.add.dom(0, 0, input);
        this.sendBtn = createTextButton(this, 0, 0, 'Send', () => this.send(), {variant: 'primary'});
        // Back after a reconnect or a refresh: the answer already sent, which can still be changed.
        const sent = this.session.yours()?.answers?.[0];
        if (sent) {
            input.value = sent;
            this.statusText.setText('Locked in. You can change it until time is up.').setColor(COLORS.green);
        }
    }

    async send() {
        const text = this.inputEl.value.trim();
        if (!text || this.sending) return;
        this.sending = true;
        const visit = this.visit;
        try {
            await submitHotTopic(this.session, text);
            if (this.isCurrent(visit)) {
                vibrate(30);
                this.statusText.setText('Locked in. You can change it until time is up.').setColor(COLORS.green);
            }
        } catch (err) {
            if (this.isCurrent(visit)) this.statusText.setText(hubErrorMessage(err)).setColor(COLORS.danger);
        } finally {
            if (this.isCurrent(visit)) {
                this.relayout();
                this.sending = false;
            }
        }
    }

    layout(m) {
        const rowH = m.button.height;
        const {content, footer} = this.frame(m, {extra: rowH});
        this.fitBlock(this.title, m.type.title, content.w);
        this.fitBlock(this.promptText, m.type.heading + 2, content.w);
        this.fitBlock(this.statusText, m.type.small + 1, content.w);
        this.stack([this.title, this.promptText, this.statusText], content);

        // The answer box and Send share the footer row, so the keyboard never hides Send.
        const gap = m.space.md;
        const sendW = Math.max(100, Math.round(110 * m.u));
        const inputW = footer.w - sendW - gap;
        const rowY = footer.y + rowH / 2;
        this.inputEl.style.width = `${inputW}px`;
        this.inputEl.style.height = `${rowH}px`;
        this.inputEl.style.fontSize = `${Math.max(16, m.type.body)}px`;
        this.answerInput.updateSize();
        this.answerInput.setOrigin(0, 0).setPosition(footer.x, rowY - rowH / 2);
        this.sendBtn.resize(sendW, rowH, m.type.button).setPosition(footer.x + footer.w - sendW / 2, rowY);
    }
}
