import {PlayerStage} from '../../../../core/stage/PlayerStage.js';
import {sendChat, submitAnswer} from '../../api.js';
import {buzz as vibrate} from '../../../../core/haptics.js';
import {PhoneChat, splitForChat} from '../../../../core/ui/PhoneChat.js';
import {addFormQuestion, createDomForm, layoutFormScreen} from '../../../../core/ui/DomForm.js';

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

        this.title = this.addText(lastBit ? 'The Last Bit' : round === 2 ? 'Double points!' : 'Write something funny', {fontStyle: '800'});
        this.statusText = this.addText('', {align: 'center'});

        if (this.prompts.length === 0) {
            this.openChat();
            this.setStatus('Sit back: the others are writing.');
            return;
        }

        this.buildForm();
        this.setStatus('No real names or personal details.');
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
        const {dom, root} = createDomForm(this, {submitLabel: 'Send', onSubmit: () => this.submit()});
        this.form = dom;

        this.fields = this.prompts.map((prompt, index) => {
            const eyebrow = this.prompts.length > 1 ? `Prompt ${index + 1} / ${this.prompts.length}` : 'Prompt';
            const box = addFormQuestion(root, eyebrow, prompt.text);

            const input = document.createElement('textarea');
            input.rows = 2;
            input.maxLength = MAX_LENGTH;
            input.autocomplete = 'off';
            input.placeholder = 'Your funniest answer';
            input.className = 'tt-input';

            box.append(input);
            return {prompt, input, box};
        });
    }

    async submit() {
        if (this.sending) return;
        const todo = this.fields.filter(f => !this.sent.has(f.prompt.promptId) && tidy(f.input.value));
        if (todo.length === 0) {
            this.setStatus('Write an answer first.');
            return;
        }

        this.sending = true;
        const visit = this.visit;
        const taken = await this.send(async () => {
            for (const field of todo) {
                const text = tidy(field.input.value);
                await submitAnswer(this.session, field.prompt.promptId, text);
                // The screen moved on while this was sent: stop, and touch nothing.
                if (!this.isCurrent(visit)) return;
                this.sent.add(field.prompt.promptId);
                myAnswers(this.session).add(text);
                field.box.remove();
            }
        }, {sending: 'Sending...'});
        if (!this.isCurrent(visit)) return;
        this.sending = false;
        if (!taken) return;
        vibrate(30);

        if (this.sent.size === this.fields.length) {
            this.form.destroy();
            this.showWaiting();
            this.relayout();
        } else {
            this.setStatus('Sent! Now the other one.');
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

        layoutFormScreen(this.form, {title: this.title, status: this.statusText}, content, m.space.md);
    }
}
