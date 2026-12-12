import {CAN_CHANGE, PlayerStage} from '../../../../core/stage/PlayerStage.js';
import {guess} from '../../api.js';
import {formatNumber, parseGuess, withUnit} from '../../format.js';
import {buzz as vibrate} from '../../../../core/haptics.js';
import {addFormQuestion, createDomForm, layoutFormScreen} from '../../../../core/ui/DomForm.js';

// Type a number for the question on the TV. The guess can be changed until time runs out.
export class CloseCallPlayerGuess extends PlayerStage {
    constructor() {
        // The form has a text box, so ESC must not drop the player out.
        super('CloseCallPlayerGuess', {escapeLeaves: false});
    }

    build() {
        const {question = '', unit = ''} = this.session.state.data ?? {};
        this.unit = unit;
        this.sending = false;
        // Phaser reuses the scene object, so the last question's guess must not show on this one.
        this.sent = null;
        this.title = this.addText('Close Call', {fontStyle: '800'});
        this.statusText = this.addText('', {align: 'center'});
        this.buildForm(question, unit);
        this.listen(this.session, 'progress', () => this.showSent());

        // Back after a reconnect or a refresh: show the guess already sent.
        const sent = this.session.yours()?.choice;
        if (sent != null) {
            this.sent = Number(sent);
            this.inputEl.value = formatNumber(this.sent);
            this.showSent();
        }
    }

    // A real HTML form, so phones bring up their keyboard (the number pad, through inputmode).
    buildForm(question, unit) {
        const {dom, root} = createDomForm(this, {submitLabel: 'Send', onSubmit: () => this.submit()});
        this.form = dom;
        const box = addFormQuestion(root, unit === 'year' ? 'Guess the year' : `Your guess, in ${unit}`, question);

        this.inputEl = document.createElement('input');
        this.inputEl.type = 'text';
        this.inputEl.inputMode = 'decimal';
        this.inputEl.maxLength = 20;
        this.inputEl.autocomplete = 'off';
        this.inputEl.placeholder = 'A number';
        this.inputEl.className = 'tt-input';
        this.inputEl.addEventListener('keydown', e => {
            if (e.key === 'Enter') this.submit();
        });

        box.append(this.inputEl);
    }

    async submit() {
        if (this.sending) return;
        const value = parseGuess(this.inputEl.value);
        if (value == null) {
            this.setStatus('Type a number.');
            return;
        }

        this.sending = true;
        const visit = this.visit;
        const taken = await this.send(() => guess(this.session, value), {sending: 'Sending...'});
        if (!this.isCurrent(visit)) return;
        this.sending = false;
        if (!taken) return;
        vibrate(30);
        this.sent = value;
        this.showSent();
    }

    showSent() {
        if (this.sent == null) return;
        const {done, total} = this.session.progress;
        this.setStatus(`Sent: ${withUnit(this.sent, this.unit)}${total > 0 ? ` (${done}/${total})` : ''}\n${CAN_CHANGE}`);
    }

    layout(m) {
        const {content} = this.frame(m);
        const gap = m.space.md;
        this.fitBlock(this.title, m.type.title, content.w);
        this.fitBlock(this.statusText, m.type.small + 1, content.w);

        layoutFormScreen(this.form, {title: this.title, status: this.statusText}, content, gap);
    }
}
