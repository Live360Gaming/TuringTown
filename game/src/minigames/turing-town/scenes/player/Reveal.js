import {createAvatar} from '../../../../core/characters.js';
import {COLORS, readableOn} from '../../../../core/theme.js';
import {PlayerStage} from '../../../../core/stage/PlayerStage.js';
import {meterLine} from '../../rounds.js';

// The result of the vote, on the phone.
export class TuringTownPlayerReveal extends PlayerStage {
    constructor() {
        super('TuringTownPlayerReveal');
    }

    build() {
        // The screen object is reused, so the last reveal's avatar (now destroyed) must be forgotten.
        this.avatar = null;
        const {eliminated, wasBot, final, meter} = this.session.state.data ?? {};
        this.title = this.addText(`Round ${this.session.state.round}`, {fontStyle: 'bold'});

        if (!final) {
            const mine = meter?.find(level => level.playerId === this.session.you?.id)?.percent ?? 0;
            this.verdictText = this.addText(`You are ${mine}% suspected.\n\n${meterLine(meter).split('   ').join('\n')}`, {align: 'center', fontStyle: 'bold'});
        } else if (eliminated) {
            this.avatar = createAvatar(this, 0, 0, 200, eliminated);
            this.nameText = this.addText(eliminated.alias, {color: readableOn(eliminated.color)});
            this.verdictText = this.addText(wasBot ? 'was an AI BOT!' : 'was a human...', {color: wasBot ? COLORS.green : '#ff4d4d', fontStyle: 'bold'});
            this.meText = this.addText(eliminated.id === this.session.you?.id ? 'That was you.' : '', {align: 'center'});
        } else {
            this.verdictText = this.addText('No verdict!\nThe bots slip away.', {align: 'center', fontStyle: 'bold'});
        }
    }

    layout(m) {
        const {content} = this.frame(m);
        this.fitBlock(this.title, m.type.title, content.w);
        const items = [this.title];
        if (this.avatar) {
            // The avatar takes what height is left after the words, within reason.
            const size = Math.max(72, Math.min(200, content.h * 0.38, content.w * 0.5));
            this.avatar.setScale(size / 200);
            this.avatar.layoutHeight = size;
            this.fitBlock(this.nameText, m.type.title + 2, content.w);
            this.fitBlock(this.verdictText, m.type.title, content.w);
            this.fitBlock(this.meText, m.type.body, content.w);
            items.push(this.avatar, this.nameText, this.verdictText, this.meText);
        } else {
            this.fitBlock(this.verdictText, m.type.heading, content.w);
            items.push(this.verdictText);
        }
        this.stack(items, content);
    }
}
