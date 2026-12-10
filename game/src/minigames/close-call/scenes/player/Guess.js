import {PlayerStage} from '../../../../core/stage/PlayerStage.js';
import {hubErrorMessage} from '../../../../core/gameHub.js';
import {guess} from '../../api.js';
import {formatNumber, parseGuess, withUnit} from '../../format.js';
import {buzz as vibrate} from '../../../../core/haptics.js';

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
        this.form = this.add.dom(0, 0, 'div');
        const wrap = this.form.node;
        wrap.className = 'tt-formwrap';
        const root = document.createElement('div');
        root.className = 'tt-form';
        wrap.append(root);

        const box = document.createElement('fieldset');
        box.className = 'tt-q';
        // textContent only: the question comes from the server.
        const legend = document.createElement('legend');
        const eyebrow = document.createElement('span');
        eyebrow.className = 'tt-eyebrow';
        eyebrow.textContent = unit === 'year' ? 'Guess the year' : `Your guess, in ${unit}`;
        const text = document.createElement('span');
        text.className = 'tt-q-text';
        text.textContent = question;
        legend.append(eyebrow, text);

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

        box.append(legend, this.inputEl);
        root.append(box);

        const send = document.createElement('button');
        send.textContent = 'Send';
        send.className = 'tt-submit';
        send.addEventListener('click', () => this.submit());
        wrap.append(send);
    }

    async submit() {
        if (this.sending) return;
        const value = parseGuess(this.inputEl.value);
        if (value == null) {
            this.setStatus('Type a number.');
            return;
        }

        this.sending = true;
        this.setStatus('Sending...');
        const visit = this.visit;
        try {
            await guess(this.session, value);
            if (!this.isCurrent(visit)) return;
            vibrate(30);
            this.sent = value;
            this.showSent();
        } catch (err) {
            if (this.isCurrent(visit)) this.setStatus(hubErrorMessage(err));
        } finally {
            if (this.isCurrent(visit)) this.sending = false;
        }
    }

    showSent() {
        if (this.sent == null) return;
        const {done, total} = this.session.progress;
        this.setStatus(`Sent: ${withUnit(this.sent, this.unit)}\nYou can change it until time runs out${total > 0 ? ` (${done}/${total})` : ''}`);
    }

    /** A message under the form. Its height can change, so lay out again. */
    setStatus(text) {
        this.statusText.setText(text);
        if (this.metrics) this.relayout();
    }

    layout(m) {
        const {content} = this.frame(m);
        const gap = m.space.md;
        this.fitBlock(this.title, m.type.title, content.w);
        this.fitBlock(this.statusText, m.type.small + 1, content.w);

        // The title on top, any message at the bottom, and the form between.
        this.title.setPosition(content.cx, content.y + this.title.height / 2);
        const statusH = this.statusText.text ? this.statusText.height + gap : 0;
        this.statusText.setPosition(content.cx, content.y + content.h - this.statusText.height / 2);
        const formTop = content.y + this.title.height + gap;
        const formH = Math.max(120, content.y + content.h - statusH - formTop);
        // Placed by its top-left corner: Phaser's cached size (used to centre an element) can lag behind the CSS.
        this.form.setOrigin(0, 0).setPosition(content.x, formTop);
        this.form.node.style.width = `${content.w}px`;
        this.form.node.style.height = `${formH}px`;
        this.form.node.style.maxHeight = `${formH}px`;
        this.form.updateSize();
    }
}
