import {PlayerStage} from '../../../../core/stage/PlayerStage.js';
import {hubErrorMessage} from '../../../../core/gameHub.js';
import {sendChat, submitAnswer} from '../../api.js';
import {buzz as vibrate} from '../../../../core/haptics.js';
import {PhoneChat, splitForChat} from '../../../../core/ui/PhoneChat.js';

const MAX_LENGTH = 80;

/** How the server tidies an answer (trimmed, single spaces), so the phone can recognise its own answer later. */
export const tidy = text => (text ?? '').replace(/\s+/g, ' ').trim();

/** The answers this phone wrote this game, so a matchup can mark the player's own answer. */
export function myAnswers(session) {
    session.wittyAnswers ??= new Set();
    return session.wittyAnswers;
}

// Write the answers to your prompts. Each answer is sent on its own, so a slow writer still gets the first one in.
export class WittyBitsPlayerWriting extends PlayerStage {
    constructor() {
        // The form has text boxes, so ESC must not drop the player out.
        super('WittyBitsPlayerWriting', {escapeLeaves: false});
    }

    build() {
        const {lastBit, round, assignments = []} = this.session.state.data ?? {};
        // A new game starts with a clean slate.
        if (round === 1) this.session.wittyAnswers = new Set();

        const me = this.session.you?.id;
        this.prompts = assignments.filter(a => a.playerIds.includes(me));
        this.sent = new Set();
        this.sending = false;
        this.chat = null;

        this.title = this.addText(lastBit ? 'The Last Bit' : 'Be funny!', {fontStyle: '800'});
        this.statusText = this.addText('', {align: 'center'});

        if (this.prompts.length === 0) {
            this.openChat();
            this.setStatus('Sit back: the others are writing.');
            return;
        }

        this.buildForm();
        this.listen(this.session, 'progress', () => this.showWaiting());

        // Back after a reconnect or a refresh: answers already sent (in the order of this player's prompts) are done.
        const mine = this.session.yours()?.answers ?? [];
        this.fields.forEach((field, i) => {
            if (mine[i] == null) return;
            this.sent.add(field.prompt.promptId);
            myAnswers(this.session).add(tidy(mine[i]));
            field.box.remove();
        });
        if (this.sent.size === this.fields.length) {
            this.form.destroy();
            this.showWaiting();
        }
    }

    // A real HTML form, so phones bring up their keyboard and scroll to the field being typed in.
    buildForm() {
        // The prompts scroll and Send stays below them (Phaser sets display: block on the element it holds, so the
        // flex layout lives on an inner element).
        this.form = this.add.dom(0, 0, 'div');
        const wrap = this.form.node;
        wrap.className = 'tt-formwrap';
        const root = document.createElement('div');
        root.className = 'tt-form';
        wrap.append(root);
        root.addEventListener('focusin', e => e.target.scrollIntoView?.({block: 'nearest'}));

        this.fields = this.prompts.map((prompt, index) => {
            const box = document.createElement('fieldset');
            box.className = 'tt-q';

            // textContent only: the prompt text comes from the server.
            const legend = document.createElement('legend');
            const eyebrow = document.createElement('span');
            eyebrow.className = 'tt-eyebrow';
            eyebrow.textContent = this.prompts.length > 1 ? `Prompt ${index + 1} / ${this.prompts.length}` : 'Prompt';
            const text = document.createElement('span');
            text.className = 'tt-q-text';
            text.textContent = prompt.text;
            legend.append(eyebrow, text);

            const input = document.createElement('textarea');
            input.rows = 2;
            input.maxLength = MAX_LENGTH;
            input.autocomplete = 'off';
            input.placeholder = 'Your funniest answer';
            input.className = 'tt-input';

            box.append(legend, input);
            root.append(box);
            return {prompt, input, box};
        });

        const send = document.createElement('button');
        send.textContent = 'Send';
        send.className = 'tt-submit';
        send.addEventListener('click', () => this.submit());
        wrap.append(send);
    }

    async submit() {
        if (this.sending) return;
        const todo = this.fields.filter(f => !this.sent.has(f.prompt.promptId) && tidy(f.input.value));
        if (todo.length === 0) {
            this.setStatus('Write an answer first.');
            return;
        }

        this.sending = true;
        this.setStatus('Sending...');
        const visit = this.visit;
        try {
            for (const field of todo) {
                const text = tidy(field.input.value);
                await submitAnswer(this.session, field.prompt.promptId, text);
                // The screen moved on while this was sent: stop, and touch nothing.
                if (!this.isCurrent(visit)) return;
                this.sent.add(field.prompt.promptId);
                myAnswers(this.session).add(text);
                field.box.remove();
            }
            vibrate(30);

            if (this.sent.size === this.fields.length) {
                this.form.destroy();
                this.showWaiting();
                this.relayout();
            } else {
                this.setStatus('Sent! Now the other one.');
            }
        } catch (err) {
            if (this.isCurrent(visit)) this.setStatus(hubErrorMessage(err));
        } finally {
            if (this.isCurrent(visit)) this.sending = false;
        }
    }

    showWaiting() {
        if (!this.fields || this.sent.size < this.fields.length) return;
        const {done, total} = this.session.progress;
        this.openChat();
        this.setStatus(`All sent!\nWaiting for everyone${total > 0 ? ` (${done}/${total})` : ''}`);
    }

    /** Once this player has nothing left to write, the room's chat opens under the message. */
    openChat() {
        if (this.chat) return;
        // A refusal ("Slow down a little.") shows in the message line until the next count update.
        this.chat = new PhoneChat(this, {send: text => sendChat(this.session, text), onStatus: text => this.setStatus(text)});
    }

    /** A message under the form, or in the middle once it is done. Its height can change, so lay out again. */
    setStatus(text) {
        this.statusText.setText(text);
        if (this.metrics) this.relayout();
    }

    layout(m) {
        const {content, footer} = this.frame(m, {extra: this.chat ? this.chat.rowHeight(m) : 0});
        const formOpen = this.form?.active;
        if (!formOpen) {
            // Done writing: the message on top and the room's chat under it.
            const {main, feed} = this.chat ? splitForChat(m, content, false) : {main: content};
            this.fitBlock(this.title, m.type.title, main.w);
            this.fitBlock(this.statusText, m.type.heading, main.w);
            this.stack([this.title, this.statusText], main);
            this.chat?.layout(m, feed, footer);
            return;
        }
        this.fitBlock(this.title, m.type.title, content.w);
        this.fitBlock(this.statusText, m.type.small + 1, content.w);

        // The title on top, any message at the bottom, and the form (which scrolls, with its button pinned) between.
        const gap = m.space.md;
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
