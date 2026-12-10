import {addHoverFill, BTN} from '../../../../core/ui/Button.js';
import {createAvatar} from '../../../../core/characters.js';
import {hubErrorMessage} from '../../../../core/gameHub.js';
import {COLORS, HEX, readableOn, textStyle} from '../../../../core/theme.js';
import {PlayerStage} from '../../../../core/stage/PlayerStage.js';
import {roundTitle} from '../../rounds.js';
import {castVote} from '../../api.js';

const SELECTED = HEX.green;

// Tap the player you think is a bot. You can change your vote until time is up.
export class TuringTownPlayerVoting extends PlayerStage {
    constructor() {
        super('TuringTownPlayerVoting');
    }

    build() {
        this.title = this.addText(roundTitle(this.session.state), {fontStyle: '800'});
        this.statusText = this.addText('', {align: 'center'});
        this.cards = [];
        // The screen object is reused, so the last vote's list (now destroyed) must be forgotten.
        this.answerList = null;

        if (this.session.spectating) {
            this.statusText.setText('You were voted out. You can only watch now.');
            return;
        }

        this.statusText.setText(this.session.state.data?.kind === 'Final'
            ? 'Final vote. Tap who you think is a bot.' : 'Tap who you suspect. Nobody leaves yet.');
        const me = this.session.you;
        if (this.session.state.data?.kind === 'RapidFire') {
            this.showAnswerList(this.session.state.data);
            return;
        }
        this.session.roster
            .filter(player => player.alive && player.id !== me.id)
            .forEach(player => this.cards.push(this.createCard(player)));
        // Back after a reconnect or a refresh: show the vote already cast (it still counts once).
        const voted = this.cards.find(card => card.player.id === this.session.yours()?.choice);
        if (voted) this.markVote(voted.player, voted.bg);
    }

    /**
     * Everyone else's five answers as a scrolling list; tapping a player's block suspects them. The block is a card,
     * not one big button: five long answers can be taller than a short screen, so the control is the "Suspect" bar
     * across its top, which always fits, and a tap anywhere else on the card does the same.
     */
    showAnswerList({answers = []}) {
        this.statusText.setText('Tap who seems off. Nobody leaves yet.');
        const list = document.createElement('div');
        list.className = 'tt-answers';

        answers.filter(entry => entry.playerId !== this.session.you.id).forEach(entry => {
            const player = this.session.roster.find(p => p.id === entry.playerId);
            const block = document.createElement('div');
            block.className = 'tt-input tt-answer';
            const pick = document.createElement('button');
            pick.type = 'button';
            pick.className = 'tt-answer-pick';
            // textContent only: aliases and answers are player text.
            const name = document.createElement('strong');
            name.textContent = entry.alias;
            name.style.color = readableOn(player?.color ?? '#ffffff');
            const label = document.createElement('span');
            label.textContent = 'Suspect';
            pick.append(name, label);
            block.append(pick, ...entry.answers.map((answer, i) => {
                const line = document.createElement('div');
                line.textContent = `${i + 1}. ${answer ?? '...'}`;
                return line;
            }));
            const mark = () => {
                [...list.children].forEach(child => {
                    child.classList.remove('on');
                    child.querySelector('.tt-answer-pick span').textContent = 'Suspect';
                });
                block.classList.add('on');
                label.textContent = 'Suspected ✓';
                this.statusText.setText(`You suspect ${entry.alias}. Tap another to change.`);
            };
            block.addEventListener('click', async () => {
                const visit = this.visit;
                try {
                    await castVote(this.session, entry.playerId);
                    if (!this.isCurrent(visit)) return;
                    mark();
                } catch (err) {
                    if (!this.isCurrent(visit)) return;
                    this.statusText.setText(hubErrorMessage(err));
                }
                this.relayout();
            });
            list.append(block);
            if (this.session.yours()?.choice === entry.playerId) mark();
        });

        this.listEl = list;
        this.answerList = this.add.dom(0, 0, list);
    }

    createCard(player) {
        const bg = this.add.rectangle(0, 0, 10, 10, BTN).setStrokeStyle(3, 0xffffff).setInteractive({useHandCursor: true});
        const avatar = createAvatar(this, 0, 0, 64, player);
        const percent = this.session.state.data?.meter?.find(level => level.playerId === player.id)?.percent;
        const name = this.add.text(0, 0, player.alias, textStyle('name', {color: readableOn(player.color, COLORS.blue)}))
            .setOrigin(0, 0.5).setResolution(window.devicePixelRatio);
        const meta = this.add.text(0, 0, percent ? `${percent}% suspected` : '', textStyle('body', {color: COLORS.text}))
            .setOrigin(0, 0.5).setResolution(window.devicePixelRatio);
        const container = this.add.container(0, 0, [bg, avatar, name, meta]);

        addHoverFill(bg);
        this.scroller.tap(bg, () => this.vote(player, bg));
        return {container, bg, avatar, name, meta, player};
    }

    async vote(player, bg) {
        const visit = this.visit;
        try {
            await castVote(this.session, player.id);
            if (!this.isCurrent(visit)) return;
            this.markVote(player, bg);
        } catch (err) {
            if (!this.isCurrent(visit)) return;
            this.statusText.setText(hubErrorMessage(err));
        }
        this.relayout();
    }

    markVote(player, bg) {
        this.cards.forEach(card => card.bg.setStrokeStyle(3, 0xffffff));
        bg.setStrokeStyle(6, SELECTED);
        this.statusText.setText(`You voted for ${player.alias}.\nYou can change it until time is up.`);
    }

    /** Sizes a card: avatar on the left, the name and the suspicion under it, at least a thumb tall. */
    sizeCard(card, w, m) {
        const h = Math.max(m.button.height + 12, Math.round(72 * m.u));
        const avatar = h - 16;
        card.bg.setSize(w, h).setDisplayOrigin(w / 2, h / 2);
        card.bg.input.hitArea.setTo(0, 0, w, h);
        card.avatar.setPosition(-w / 2 + 10 + avatar / 2, 0).setScale(avatar / 64);
        const textX = -w / 2 + 20 + avatar;
        const room = w - avatar - 32;
        card.name.setPosition(textX, card.meta.text ? -h * 0.17 : 0);
        this.fitText(card.name, m.type.heading, room, 14);
        card.meta.setFontSize(m.type.small).setPosition(textX, h * 0.22);
        card.container.setSize(w, h);
        card.container.layoutHeight = h;
    }

    layout(m) {
        const {content} = this.frame(m);
        const gap = m.space.md;
        this.fitBlock(this.title, m.type.title, content.w);
        this.fitBlock(this.statusText, m.type.body, content.w);
        // The title and the line under it stay put; the cards or the answers fill the rest.
        this.title.setPosition(content.cx, content.y + this.title.height / 2);
        this.statusText.setPosition(content.cx, this.title.y + this.title.height / 2 + gap + this.statusText.height / 2);
        const top = this.statusText.y + this.statusText.height / 2 + m.space.lg;
        const rest = {x: content.x, y: top, w: content.w, h: content.y + content.h - top};

        if (this.answerList) {
            this.listEl.style.width = `${rest.w}px`;
            this.listEl.style.height = `${rest.h}px`;
            this.answerList.updateSize();
            this.answerList.setOrigin(0, 0).setPosition(rest.x, rest.y);
        }
        if (this.cards.length === 0) return;

        // One column on a phone, two on a wider screen; the rows scroll if there are many players.
        const cols = rest.w >= 520 && this.cards.length > 1 ? 2 : 1;
        const cardW = (rest.w - (cols - 1) * gap) / cols;
        this.cards.forEach(card => this.sizeCard(card, cardW, m));
        const cardH = this.cards[0].container.layoutHeight;
        const rows = [];
        for (let i = 0; i < this.cards.length; i += cols) {
            const row = this.add.zone(0, 0, 1, 1);
            row.layoutHeight = cardH;
            row.cards = this.cards.slice(i, i + cols);
            rows.push(row);
        }
        this.stack(rows.map(row => ({obj: row, height: cardH})), rest, {gap, align: 'top'});
        rows.forEach(row => {
            row.cards.forEach((card, i) => {
                const x = rest.x + cardW / 2 + i * (cardW + gap);
                card.container.setPosition(x, row.y);
                this.scroller.add(card.container);
            });
            row.destroy();
        });
    }
}
