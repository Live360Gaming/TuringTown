import {hubErrorMessage} from '../../../../core/gameHub.js';
import {PlayerStage} from '../../../../core/stage/PlayerStage.js';
import {createTextButton} from '../../../../core/ui/Button.js';
import {roundTitle} from '../../rounds.js';
import {COLORS} from '../../../../core/theme.js';
import {submitRapidAnswer} from '../../api.js';

// How long typing must pause before the answer is sent, and how long to wait before the one retry of a failed send.
const SEND_AFTER_MS = 400;
const RETRY_AFTER_MS = 1500;

// The five public questions, one at a time. Each answer is sent as it is typed, so nothing is lost when time runs out.
export class TuringTownPlayerRapidFire extends PlayerStage {
    constructor() {
        super('TuringTownPlayerRapidFire', {escapeLeaves: false});
    }

    build() {
        this.questions = this.session.state.data?.questions ?? [];
        // Back after a reconnect or a refresh: the answers already sent are filled in again.
        const mine = this.session.yours()?.answers ?? [];
        this.answers = this.questions.map((_, i) => mine[i] ?? '');
        this.sent = this.questions.map((_, i) => mine[i] ?? '');
        this.index = 0;

        this.title = this.addText(roundTitle(this.session.state), {fontStyle: '800'});
        this.countText = this.addText('', {align: 'center', fontFamily: '"Space Mono", monospace'}).setColor(COLORS.cyan);
        this.questionText = this.addText('', {align: 'center', fontStyle: '800'}).setColor(COLORS.gold);
        this.statusText = this.addText('Everyone will see these answers.', {align: 'center'}).setColor(COLORS.textMuted);

        const input = document.createElement('input');
        input.placeholder = 'Your answer';
        input.className = 'tt-input';
        input.maxLength = 200;
        input.autocomplete = 'off';
        input.addEventListener('input', () => {
            const index = this.index;
            this.answers[index] = input.value;
            this.pending?.remove();
            this.pending = this.time.delayedCall(SEND_AFTER_MS, () => this.sendAnswer(index));
        });
        // Leaving the box (the keyboard closes, the phone locks) sends at once, and so does the screen closing.
        input.addEventListener('blur', () => this.flush());
        this.events.once('shutdown', () => this.flush());
        input.addEventListener('keydown', e => {
            if (e.key === 'Enter') this.move(1);
        });
        this.inputEl = input;
        this.answerInput = this.add.dom(0, 0, input);
        this.backBtn = createTextButton(this, 0, 0, 'Back', () => this.move(-1), {variant: 'ghost'});
        this.nextBtn = createTextButton(this, 0, 0, 'Next', () => this.move(1), {variant: 'primary'});
        this.setActions([this.backBtn, this.nextBtn], {row: true});
        this.show();
    }

    show() {
        this.countText.setText(`Question ${this.index + 1} of ${this.questions.length}`);
        this.questionText.setText(this.questions[this.index] ?? '');
        this.inputEl.value = this.answers[this.index];
        this.backBtn.setEnabled(this.index > 0);
        this.nextBtn.setLabel(this.index === this.questions.length - 1 ? 'Done' : 'Next');
        if (this.metrics) this.relayout();
    }

    /** Sends the answer being typed now instead of waiting for the pause after the last keystroke. */
    flush() {
        this.pending?.remove();
        this.pending = null;
        if (this.answers) this.sendAnswer(this.index);
    }

    move(step) {
        this.flush();
        const next = this.index + step;
        if (next >= 0 && next < this.questions.length) {
            this.index = next;
            this.show();
        } else if (step > 0) {
            const missing = this.answers.filter(a => !a.trim()).length;
            this.statusText.setText(missing ? `${missing} still blank. Use Back to fill them in.` : 'All five are in. Watch the TV.')
                .setColor(missing ? COLORS.gold : COLORS.green);
            this.relayout();
        }
    }

    async sendAnswer(index) {
        const text = (this.answers[index] ?? '').trim();
        if (!text || text === this.sent[index]) return;
        this.sent[index] = text;
        const visit = this.visit;
        // One quiet retry: a send that failed on a flaky connection usually goes through a moment later.
        for (let attempt = 0; ; attempt++) {
            try {
                await submitRapidAnswer(this.session, `q${index + 1}`, text);
                return;
            } catch (err) {
                if (!this.isCurrent(visit)) return;
                if (attempt === 0) {
                    await new Promise(resolve => setTimeout(resolve, RETRY_AFTER_MS));
                    if (!this.isCurrent(visit)) return;
                    // A newer answer for the same question replaced this one while waiting: that one is sent instead.
                    if (this.sent[index] !== text) return;
                    continue;
                }
                if (this.sent[index] === text) this.sent[index] = '';
                this.statusText.setText(`Question ${index + 1}: ${hubErrorMessage(err)}`).setColor(COLORS.danger);
                this.relayout();
                return;
            }
        }
    }

    layout(m) {
        const rowH = m.button.height;
        // The answer box sits right above Back / Next, pinned to the bottom with them.
        const {content, footer} = this.frame(m, {extra: rowH});
        this.fitBlock(this.title, m.type.title, content.w);
        this.fitBlock(this.countText, m.type.small, content.w);
        this.fitBlock(this.questionText, m.type.heading + 2, content.w);
        this.fitBlock(this.statusText, m.type.small + 1, content.w);
        this.stack([this.title, this.countText, this.questionText, this.statusText], content);

        this.inputEl.style.width = `${footer.w}px`;
        this.inputEl.style.height = `${rowH}px`;
        this.inputEl.style.fontSize = `${Math.max(16, m.type.body)}px`;
        this.answerInput.updateSize();
        this.answerInput.setOrigin(0, 0).setPosition(footer.x, footer.y);
    }
}
