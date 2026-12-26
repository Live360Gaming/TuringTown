import {hapticsEnabled, hapticsSupported, buzz, setHapticsEnabled} from '../../../../core/haptics.js';
import {CAN_CHANGE, PlayerStage} from '../../../../core/stage/PlayerStage.js';
import {createTextButton} from '../../../../core/ui/Button.js';
import {addFormQuestion, createDomForm, layoutFormScreen} from '../../../../core/ui/DomForm.js';
import {submitAnswer} from '../../api.js';
import {draftToSend, writingTitle} from '../../rounds.js';

const MAX_LENGTH = 80;

// Answer the round's prompt in one short box. The answer can be changed until everyone is done,
// and what is typed but not sent goes in as time runs out.
export class TuringTownPlayerWriting extends PlayerStage {
    constructor() {
        // The form has a text box, so ESC must not drop the player out.
        super('TuringTownPlayerWriting', {escapeLeaves: false});
    }

    build() {
        const {data} = this.session.state;
        this.prompt = data?.prompt ?? '';
        this.sending = false;
        this.form = null;
        this.title = this.addText(writingTitle(data ?? undefined), {fontStyle: '800', align: 'center'});
        this.statusText = this.addText('', {align: 'center'});

        this.changeBtn = createTextButton(this, 0, 0, 'Change my answer', () => this.write(), {variant: 'ghost'});
        // Each phone can turn its own buzz off. Hidden where the browser cannot vibrate at all (iPhones).
        this.buzzBtn = null;
        if (hapticsSupported()) {
            const label = () => `Buzz: ${hapticsEnabled() ? 'On' : 'Off'}`;
            this.buzzBtn = createTextButton(this, 0, 0, label(), () => {
                const on = setHapticsEnabled(!hapticsEnabled());
                this.buzzBtn.setLabel(label());
                if (on) buzz(40);
            }, {variant: 'ghost'});
        }
        this.setActions([this.changeBtn, this.buzzBtn]);
        this.listen(this.session, 'progress', () => this.showProgress());

        // Back after a refresh: an answer already sent is still in.
        this.answer = this.session.yours()?.answers?.[0] ?? null;
        this.submitted = this.answer !== null;
        if (this.submitted) this.showSent();
        else this.write();
    }

    /** Opens the form, with the answer already sent (if any) in the box. */
    write() {
        this.submitted = false;
        [this.changeBtn, this.buzzBtn].forEach(btn => btn?.setVisible(false));
        // A real HTML form, so phones bring up their keyboard.
        const {dom, root} = createDomForm(this, {submitLabel: 'Send', onSubmit: () => this.submit()});
        this.form = dom;
        const box = addFormQuestion(root, 'Everyone answers this', this.prompt);
        this.answerInput = document.createElement('textarea');
        this.answerInput.rows = 2;
        this.answerInput.maxLength = MAX_LENGTH;
        this.answerInput.autocomplete = 'off';
        this.answerInput.placeholder = 'A few words is plenty';
        this.answerInput.className = 'tt-input';
        this.answerInput.value = this.answer ?? '';
        // One short line: Enter sends it.
        this.answerInput.addEventListener('keydown', e => {
            if (e.key !== 'Enter' || e.isComposing) return;
            e.preventDefault();
            this.submit();
        });
        box.append(this.answerInput);
        this.setStatus('Nobody sees it is yours until the end. No real names.');
    }

    /** A slow typist still gets a card: with the last seconds running, the words in the box are sent as they are. */
    tickTimer(ms) {
        super.tickTimer(ms);
        // The first tick comes before build(), when the form can still be the last visit's (destroyed) one.
        if (this.form?.active && draftToSend(ms, this.answerInput.value, this.answer)) this.submit();
    }

    async submit() {
        if (this.sending || !this.form) return;
        const text = this.answerInput.value.trim();
        if (!text) {
            this.setStatus('Write an answer first.');
            return;
        }
        this.sending = true;
        const visit = this.visit;
        const taken = await this.send(() => submitAnswer(this.session, text), {sending: 'Sending...'});
        if (!this.isCurrent(visit)) return;
        this.sending = false;
        if (!taken) return;
        buzz(30);
        this.answer = text;
        this.submitted = true;
        this.form.destroy();
        this.form = null;
        this.showSent();
    }

    showSent() {
        [this.changeBtn, this.buzzBtn].forEach(btn => btn?.setVisible(true));
        this.showProgress();
    }

    showProgress() {
        if (!this.submitted) return;
        const {done, total} = this.session.progress;
        this.setStatus(`"${this.answer}"\n\nSent! ${CAN_CHANGE}${total > 0 ? `\nAnswers in: ${done} of ${total}` : ''}`);
    }

    layout(m) {
        const {content} = this.frame(m);
        this.fitBlock(this.title, m.type.title, content.w);
        if (this.form) {
            this.fitBlock(this.statusText, m.type.small + 1, content.w);
            layoutFormScreen(this.form, {title: this.title, status: this.statusText}, content, m.space.md);
            return;
        }
        this.fitBlock(this.statusText, m.type.body, content.w);
        this.stack([this.title, this.statusText], content);
    }
}
